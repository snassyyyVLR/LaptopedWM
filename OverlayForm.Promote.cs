using System.Drawing;
using System.Numerics;
using System.Runtime.InteropServices;
using LaptopedWM.Core;
using LaptopedWM.Native;

namespace LaptopedWM;

// Focused/zoomed tile = the real window: once the canvas is zoomed in on the selected tile
// (zoom >= PromoteZoomMin, no upper bound — it does not have to be exactly 1:1) and at rest, the
// real HWND is shown over the tile at its native size, centred on the tile, topmost above the
// overlay without activation. It never follows the canvas: any pan/zoom/drag/selection change
// restores its saved placement first. Clicking the real window simply uses the app (the overlay
// stays open behind it; Esc/Enter/Alt+Tab still work via the global hook); Enter keeps it where
// the user sees it, Esc/cancel restores its original placement.
internal sealed partial class OverlayForm
{
    private IntPtr _promotedHwnd;
    private bool _promotedWasTopMost;
    private bool _promotedKeepOnHide;
    private NativeMethods.WINDOWPLACEMENT _promotedPlacement;
    private bool _hasPromotedPlacement;
    // No global mouse hook here: a WH_MOUSE_LL hook installed by this UI thread is starved while
    // the render loop is busy/sleeping, which made the whole system cursor lag and stutter whenever
    // a promoted window was focused. Ctrl+wheel over the canvas (not over the promoted window)
    // still zooms.

    private Vector2 _promotedTileCenter; // client-space tile centre when promoted (motion check)
    // Settled zoom of the last canvas open: promotion requires zooming in beyond it, so opening
    // Alt+Tab on a large window (whose focus zoom is already >= 0.8) does not pop the real window
    // up by itself.
    private float _promoteZoomBaseline;

    private const float PromoteZoomMin = 0.80f;
    private const float PromoteMoveTolerance = 4f;

    /// <summary>Runs every frame before rendering: promotes the selected tile's real window once
    /// the canvas is zoomed in on it and at rest, keeps it only while nothing moves, and demotes it
    /// (restoring its placement) as soon as the canvas, selection, zoom or pointer interaction
    /// changes.</summary>
    private void UpdatePromotedWindow()
    {
        UpdatePromotedKeyRouting();
        if (!_open || _items.Count == 0 || _committing)
        {
            if (!_committing) DemotePromotedWindow(restore: true);
            return;
        }

        if (_promotedHwnd != IntPtr.Zero)
        {
            WindowItem? current = _selected >= 0 && _selected < _items.Count ? _items[_selected] : null;
            // IsSettling (not just tweening) covers the exponential pan/zoom settle: during a wheel
            // zoom the camera keeps moving for many frames without a tween, which used to toggle
            // promote/demote every frame (windows flashing in and out).
            bool stillValid = current != null && current.Hwnd == _promotedHwnd && !Drilled && !_opening &&
                              !_camera.IsSettling && !_mouseDown && _tileDrag < 0 && _tileResize < 0 &&
                              !_draw.Active && _editingPin == null && _settings == null && IsPromotable(current!);
            if (stillValid)
            {
                Vector2 center = TileScreenCenter(current!);
                if ((center - _promotedTileCenter).Length() <= PromoteMoveTolerance) return;
            }
            // The canvas/selection/zoom moved or the user started interacting with the canvas:
            // restore the real window BEFORE anything else moves, so it never follows the cursor.
            DemotePromotedWindow(restore: true);
            return;
        }

        if (_selected < 0 || _selected >= _items.Count || Drilled || _opening || _camera.IsSettling ||
            _mouseDown || _tileDrag >= 0 || _tileResize >= 0 || _standInDrag >= 0 || _widgetDrag >= 0 ||
            _draw.Active || _editingPin != null || _settings != null || _showCheatsheet)
            return;

        WindowItem it = _items[_selected];
        // Zoomed in beyond the opening zoom (so opening the canvas on a large window does not
        // promote by itself) and at least PromoteZoomMin.
        float minZoom = MathF.Max(PromoteZoomMin, _promoteZoomBaseline * 1.06f);
        if (_camera.Zoom < minZoom || !IsPromotable(it)) return;

        var view = new Rectangle(0, 0, Math.Max(1, ClientSize.Width), Math.Max(1, ClientSize.Height));
        Vector2 c = TileScreenCenter(it);
        if (c.X < 0 || c.Y < 0 || c.X > view.Width || c.Y > view.Height) return; // tile off-screen
        PromoteWindow(it, c);
    }

    /// <summary>
    /// Single left click on a tile: focus that app in place while the overview stays open — the
    /// real window is promoted over the tile and takes keyboard focus; Esc/Enter/arrows then go to
    /// the app (NavKeysPassThrough). Clicking the canvas restores the window to its desktop
    /// placement and returns focus to the overview. Windows that cannot be promoted in place
    /// (another virtual desktop, minimized/not promotable, drilled stack) keep the old behaviour
    /// of committing to the desktop.
    /// </summary>
    private void FocusTileInPlace(int idx)
    {
        if (idx < 0 || idx >= _items.Count) return;
        WindowItem it = _items[idx];
        _selected = idx;
        if (Drilled || it.IsOtherDesktop || it.IsMinimized || !IsPromotable(it) || _committing)
        {
            BeginCommit(idx);
            return;
        }
        // Promotion needs the canvas at rest; finish an open/settle animation immediately so the
        // next UpdatePromotedWindow does not demote the just-promoted window.
        if (_opening || _camera.IsSettling)
        {
            _opening = false;
            _camera.SnapTo(_camera.TargetCenter, _camera.TargetZoom);
        }
        if (_promotedHwnd != IntPtr.Zero && _promotedHwnd != it.Hwnd)
            DemotePromotedWindow(restore: true);
        if (_promotedHwnd != it.Hwnd)
            PromoteWindow(it, TileScreenCenter(it));
        if (_promotedHwnd == it.Hwnd)
        {
            _promotedKeepOnHide = false;
            ActivateVerified(it.Hwnd);
            Log.Write($"focus-in-place: hwnd=0x{it.Hwnd:X}");
        }
        UpdatePromotedKeyRouting();
        _renderDirty = true;
    }

    /// <summary>
    /// Nav keys (Esc/Enter/arrows) are only overlay shortcuts while the overlay itself has focus.
    /// Once a promoted real window owns the foreground (clicking it or FocusTileInPlace) they pass
    /// through to the app so typing/Enter/Esc in the app no longer commits or moves the overlay.
    /// </summary>
    private void UpdatePromotedKeyRouting(IntPtr foregroundRoot = default)
    {
        if (_hook == null) return;
        bool pass = false;
        if (_promotedHwnd != IntPtr.Zero)
        {
            IntPtr fg = foregroundRoot != IntPtr.Zero ? foregroundRoot : NativeMethods.GetForegroundWindow();
            if (fg != IntPtr.Zero && fg != Handle)
            {
                if (fg == _promotedHwnd || NativeMethods.GetAncestor(fg, NativeMethods.GA_ROOT) == _promotedHwnd)
                    pass = true;
                else
                {
                    int fgPid = WindowScanner.ProcessIdOf(fg);
                    pass = fgPid != 0 && fgPid == WindowScanner.ProcessIdOf(_promotedHwnd);
                }
            }
        }
        _hook.NavKeysPassThrough = pass;
    }

    private bool IsPromotable(WindowItem it)
    {
        if (it.Hwnd == IntPtr.Zero || it.IsOtherDesktop || it.IsMinimized) return false;
        if (!NativeMethods.IsWindow(it.Hwnd)) return false;
        if (NativeMethods.IsIconic(it.Hwnd)) return false;
        if (WindowScanner.ProcessIdOf(it.Hwnd) == Environment.ProcessId) return false;
        try { if (IsFullscreenWindow(it.Hwnd)) return false; } catch { }
        int cloaked = 0;
        NativeMethods.DwmGetWindowAttribute(it.Hwnd, NativeMethods.DWMWA_CLOAKED, out cloaked, sizeof(int));
        if (cloaked != 0) return false; // hidden workspace / other virtual desktop
        return true;
    }

    private Vector2 TileScreenCenter(WindowItem it) =>
        _camera.WorldToScreen(it.WorldPos + it.WorldSize * 0.5f);

    private void PromoteWindow(WindowItem it, Vector2 clientCenter)
    {
        IntPtr hwnd = it.Hwnd;
        try
        {
            var wp = new NativeMethods.WINDOWPLACEMENT { length = Marshal.SizeOf<NativeMethods.WINDOWPLACEMENT>() };
            _hasPromotedPlacement = NativeMethods.GetWindowPlacement(hwnd, ref wp);
            _promotedPlacement = wp;
            long ex = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
            _promotedWasTopMost = (ex & NativeMethods.WS_EX_TOPMOST) != 0;

            if (NativeMethods.IsZoomed(hwnd))
                NativeMethods.ShowWindow(hwnd, NativeMethods.SW_RESTORE);

            // Native visible frame size: keep the real window at its own size (never resize it) and
            // centre it on the tile, so the zoom level does not have to match 1:1 exactly.
            NativeMethods.RECT wr, efb;
            Rectangle frame;
            if (NativeMethods.GetExtendedFrameBounds(hwnd, out efb) && efb.Width > 0 && efb.Height > 0)
                frame = Rectangle.FromLTRB(efb.Left, efb.Top, efb.Right, efb.Bottom);
            else if (NativeMethods.GetWindowRect(hwnd, out wr))
                frame = new Rectangle(wr.Left, wr.Top, wr.Width, wr.Height);
            else { _hasPromotedPlacement = false; return; }

            Point screenCenter = PointToScreen(new Point(
                (int)MathF.Round(clientCenter.X), (int)MathF.Round(clientCenter.Y)));
            var area = Screen.FromPoint(screenCenter).WorkingArea;
            int x = screenCenter.X - frame.Width / 2;
            int y = screenCenter.Y - frame.Height / 2;
            if (area.Width >= frame.Width) x = Math.Clamp(x, area.Left, area.Right - frame.Width);
            else x = area.Left;
            if (area.Height >= frame.Height) y = Math.Clamp(y, area.Top, area.Bottom - frame.Height);
            else y = area.Top;

            // SetWindowPos positions the full window rect (with invisible resize borders on
            // Win10/11); apply the delta to the extended frame so the visible frame lands on target.
            int padL = 0, padT = 0, padR = 0, padB = 0;
            if (NativeMethods.GetWindowRect(hwnd, out wr) &&
                NativeMethods.GetExtendedFrameBounds(hwnd, out efb) && efb.Width > 0 && efb.Height > 0)
            {
                padL = efb.Left - wr.Left;
                padT = efb.Top - wr.Top;
                padR = wr.Right - efb.Right;
                padB = wr.Bottom - efb.Bottom;
            }

            _promotedHwnd = hwnd;
            _promotedTileCenter = clientCenter;
            Log.Write($"promote: hwnd=0x{hwnd:X} zoom={_camera.Zoom:0.###}");
            NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_TOPMOST, x - padL, y - padT,
                Math.Max(1, frame.Width + padL + padR), Math.Max(1, frame.Height + padT + padB),
                NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
        }
        catch (Exception ex)
        {
            Log.Ex("PromoteWindow", ex);
            _promotedHwnd = IntPtr.Zero;
            _hasPromotedPlacement = false;
        }
    }

    /// <summary>Drops the promotion. restore=true puts the window back at its saved placement
    /// (including maximized state); restore=false keeps it where the user sees it (commit) but
    /// removes our topmost flag when it was not topmost before.</summary>
    private void DemotePromotedWindow(bool restore)
    {
        IntPtr hwnd = _promotedHwnd;
        if (hwnd == IntPtr.Zero) return;
        _promotedHwnd = IntPtr.Zero;
        if (_hook != null) _hook.NavKeysPassThrough = false;
        Log.Write($"demote: hwnd=0x{hwnd:X} restore={restore}");
        try
        {
            if (!NativeMethods.IsWindow(hwnd)) { _hasPromotedPlacement = false; return; }
            if (restore && _hasPromotedPlacement)
            {
                if (!_promotedWasTopMost)
                    NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_NOTOPMOST, 0, 0, 0, 0,
                        NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
                var wp = _promotedPlacement;
                NativeMethods.SetWindowPlacement(hwnd, ref wp);
            }
            else if (!_promotedWasTopMost)
            {
                NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_NOTOPMOST, 0, 0, 0, 0,
                    NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
            }
        }
        catch (Exception ex) { Log.Ex("DemotePromotedWindow", ex); }
        _hasPromotedPlacement = false;
    }

    /// <summary>Called from HideOverlay and ExitApplication: restores the promoted window unless
    /// the overlay is closing into it (commit).</summary>
    private void HandlePromotionOnHide()
    {
        if (_promotedHwnd == IntPtr.Zero) return;
        bool keep = _promotedKeepOnHide;
        _promotedKeepOnHide = false;
        DemotePromotedWindow(restore: !keep);
    }
}
