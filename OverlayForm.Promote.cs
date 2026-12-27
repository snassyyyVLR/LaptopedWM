using System.Drawing;
using System.Numerics;
using System.Runtime.InteropServices;
using LaptopedWM.Core;
using LaptopedWM.Native;

namespace LaptopedWM;

// Focused/zoomed tile = the real window: when the canvas settles at ~1:1 on the selected tile,
// the real HWND is moved once onto the tile (topmost over the overlay, no activation) so the
// tile becomes the actual app — fields clickable, live updates, all of it. It never follows the
// canvas: as soon as the camera moves (pan/zoom), the user starts dragging, selection changes or
// the zoom leaves ~1:1, the window is restored to its saved placement and the DWM thumbnail
// preview returns. Committing (Enter or clicking the promoted window) keeps the window where the
// user sees it; cancelling restores its placement.
internal sealed partial class OverlayForm
{
    private IntPtr _promotedHwnd;
    private bool _promotedWasTopMost;
    private bool _promotedKeepOnHide;
    private NativeMethods.WINDOWPLACEMENT _promotedPlacement;
    private bool _hasPromotedPlacement;
    private Rectangle _promotedTileRect;

    private const float PromoteZoomMin = 0.97f;
    private const float PromoteZoomMax = 1.03f;
    private const int PromoteRectTolerance = 3;

    /// <summary>Runs every frame before rendering: promotes the selected tile's real window when
    /// the canvas is at rest at ~1:1, keeps it there only while nothing moves, and demotes it
    /// (restoring its placement) the moment the canvas, selection or zoom changes.</summary>
    private void UpdatePromotedWindow()
    {
        if (!_open || _items.Count == 0 || _committing)
        {
            if (!_committing) DemotePromotedWindow(restore: true);
            return;
        }

        if (_promotedHwnd != IntPtr.Zero)
        {
            WindowItem? current = _selected >= 0 && _selected < _items.Count ? _items[_selected] : null;
            bool stillValid = current != null && current.Hwnd == _promotedHwnd && !Drilled && !_opening &&
                              !_camera.IsAnimating && !_mouseDown && _tileDrag < 0 && _tileResize < 0 &&
                              !_draw.Active && _editingPin == null && _settings == null && IsPromotable(current!);
            if (stillValid)
            {
                Rectangle r = PromotedTileScreenRect(current!);
                var viewport = new Rectangle(0, 0, Math.Max(1, ClientSize.Width), Math.Max(1, ClientSize.Height));
                bool sameSpot = Math.Abs(r.X - _promotedTileRect.X) <= PromoteRectTolerance &&
                                Math.Abs(r.Y - _promotedTileRect.Y) <= PromoteRectTolerance &&
                                Math.Abs(r.Width - _promotedTileRect.Width) <= PromoteRectTolerance &&
                                Math.Abs(r.Height - _promotedTileRect.Height) <= PromoteRectTolerance;
                if (viewport.Contains(r) && sameSpot) return; // steady: leave the real window untouched
            }
            // The canvas/selection/zoom moved: restore the real window BEFORE anything else moves,
            // so it never follows the cursor or camera.
            DemotePromotedWindow(restore: true);
            return;
        }

        if (_selected < 0 || _selected >= _items.Count || Drilled || _opening || _camera.IsAnimating ||
            _mouseDown || _tileDrag >= 0 || _tileResize >= 0 || _standInDrag >= 0 || _widgetDrag >= 0 ||
            _draw.Active || _editingPin != null || _settings != null || _showCheatsheet)
            return;

        WindowItem it = _items[_selected];
        float zoom = _camera.Zoom;
        if (zoom < PromoteZoomMin || zoom > PromoteZoomMax || !IsPromotable(it)) return;

        Rectangle tile = PromotedTileScreenRect(it);
        var view = new Rectangle(0, 0, Math.Max(1, ClientSize.Width), Math.Max(1, ClientSize.Height));
        if (!view.Contains(tile) || tile.Width < 160 || tile.Height < 100) return;
        PromoteWindow(it, tile);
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

    /// <summary>Screen-space rectangle of the tile's card at the current camera (client origin +
    /// world→screen), i.e. where the real window's visible frame should sit at 1:1.</summary>
    private Rectangle PromotedTileScreenRect(WindowItem it)
    {
        Vector2 tl = _camera.WorldToScreen(it.WorldPos);
        Vector2 br = _camera.WorldToScreen(it.WorldPos + it.WorldSize);
        Point origin = PointToScreen(Point.Empty);
        int x = origin.X + (int)MathF.Round(tl.X);
        int y = origin.Y + (int)MathF.Round(tl.Y);
        int w = (int)MathF.Round(br.X - tl.X);
        int h = (int)MathF.Round(br.Y - tl.Y);
        return new Rectangle(x, y, w, h);
    }

    private void PromoteWindow(WindowItem it, Rectangle tile)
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

            _promotedHwnd = hwnd;
            _promotedTileRect = tile;
            MovePromotedWindow(tile);
        }
        catch (Exception ex)
        {
            Log.Ex("PromoteWindow", ex);
            _promotedHwnd = IntPtr.Zero;
            _hasPromotedPlacement = false;
        }
    }

    /// <summary>Places the promoted window so its visible (extended) frame matches the tile.
    /// SetWindowPos uses the full window rect, which includes invisible resize borders on
    /// Win10/11, so the delta between extended frame and window rect is applied.</summary>
    private void MovePromotedWindow(Rectangle tile)
    {
        if (_promotedHwnd == IntPtr.Zero || !NativeMethods.IsWindow(_promotedHwnd)) return;
        try
        {
            int padL = 0, padT = 0, padR = 0, padB = 0;
            NativeMethods.RECT wr, efb;
            if (NativeMethods.GetWindowRect(_promotedHwnd, out wr) &&
                NativeMethods.GetExtendedFrameBounds(_promotedHwnd, out efb) && efb.Width > 0 && efb.Height > 0)
            {
                padL = efb.Left - wr.Left;
                padT = efb.Top - wr.Top;
                padR = wr.Right - efb.Right;
                padB = wr.Bottom - efb.Bottom;
            }
            int x = tile.Left - padL, y = tile.Top - padT;
            int w = Math.Max(1, tile.Width + padL + padR);
            int h = Math.Max(1, tile.Height + padT + padB);
            NativeMethods.SetWindowPos(_promotedHwnd, NativeMethods.HWND_TOPMOST, x, y, w, h,
                NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
        }
        catch (Exception ex) { Log.Ex("MovePromotedWindow", ex); }
    }

    /// <summary>Drops the promotion. restore=true puts the window back at its saved placement
    /// (including maximized state); restore=false keeps it where the user sees it (commit/click)
    /// but removes our topmost flag when it was not topmost before.</summary>
    private void DemotePromotedWindow(bool restore)
    {
        IntPtr hwnd = _promotedHwnd;
        if (hwnd == IntPtr.Zero) return;
        _promotedHwnd = IntPtr.Zero;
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

    /// <summary>Called from HideOverlay (and ExitApplication): restores the promoted window unless
    /// the overlay is closing into it (commit/click).</summary>
    private void HandlePromotionOnHide()
    {
        if (_promotedHwnd == IntPtr.Zero) return;
        bool keep = _promotedKeepOnHide;
        _promotedKeepOnHide = false;
        DemotePromotedWindow(restore: !keep);
    }

    /// <summary>Called when the promoted real window becomes foreground while the canvas is open
    /// (user clicked/focused the live window): commit it, leaving it where it is.</summary>
    private void CommitPromotedFromClick()
    {
        if (!_open || _promotedHwnd == IntPtr.Zero) return;
        IntPtr hwnd = _promotedHwnd;
        BumpMru(hwnd);
        _controlActivatedHwnd = hwnd;
        _promotedKeepOnHide = true;
        HideOverlay();
    }
}
