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
    private bool _promotedKeepOnHide;
    private NativeMethods.WINDOWPLACEMENT _promotedPlacement;
    private bool _hasPromotedPlacement;
    // Windows we made topmost ourselves (promoted window, raised dialogs, drag-drop target).
    // Persisted so a crash/kill cannot leave app windows permanently topmost ("stacked" above
    // the canvas and each other); startup clears the flagged windows and drops the file.
    private readonly HashSet<IntPtr> _weMadeTopMost = new();
    private static string TopmostOwnedPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LaptopedWM", "topmost-owned.txt");

    private void LoadOwnedTopMostAndRecover()
    {
        try
        {
            if (!File.Exists(TopmostOwnedPath)) return;
            foreach (string line in File.ReadAllLines(TopmostOwnedPath))
            {
                if (!long.TryParse(line.Trim(), System.Globalization.NumberStyles.HexNumber,
                        System.Globalization.CultureInfo.InvariantCulture, out long raw) || raw == 0) continue;
                IntPtr h = new IntPtr(raw);
                if (!NativeMethods.IsWindow(h)) continue;
                long ex = NativeMethods.GetWindowLongPtr(h, NativeMethods.GWL_EXSTYLE).ToInt64();
                if ((ex & NativeMethods.WS_EX_TOPMOST) != 0)
                    NativeMethods.SetWindowPos(h, NativeMethods.HWND_NOTOPMOST, 0, 0, 0, 0,
                        NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
            }
            File.Delete(TopmostOwnedPath);
        }
        catch (Exception ex) { Log.Ex("TopmostRecovery", ex); }
    }

    private void SaveOwnedTopMost()
    {
        try
        {
            string? dir = Path.GetDirectoryName(TopmostOwnedPath);
            if (dir != null) Directory.CreateDirectory(dir);
            if (_weMadeTopMost.Count == 0)
            {
                if (File.Exists(TopmostOwnedPath)) File.Delete(TopmostOwnedPath);
                return;
            }
            var lines = new List<string>(_weMadeTopMost.Count);
            foreach (IntPtr h in _weMadeTopMost) lines.Add(h.ToInt64().ToString("X"));
            File.WriteAllLines(TopmostOwnedPath, lines);
        }
        catch { }
    }

    /// <summary>Raises a window above the always-open canvas, remembering that we did so (only
    /// when it was not already topmost — a user's own always-on-top window stays theirs).</summary>
    private bool RaiseTopMost(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !NativeMethods.IsWindow(hwnd)) return false;
        try
        {
            long ex = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
            if ((ex & NativeMethods.WS_EX_TOPMOST) != 0) return false; // already topmost: not ours
            bool added = _weMadeTopMost.Add(hwnd);
            if (added) SaveOwnedTopMost();
            NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
            return true;
        }
        catch { return false; }
    }

    /// <summary>Removes the topmost flag only if we were the ones who set it.</summary>
    private void DropTopMost(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        if (!_weMadeTopMost.Remove(hwnd)) return;
        SaveOwnedTopMost();
        try
        {
            if (NativeMethods.IsWindow(hwnd))
                NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_NOTOPMOST, 0, 0, 0, 0,
                    NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
        }
        catch { }
    }
    // No global mouse hook here: a WH_MOUSE_LL hook installed by this UI thread is starved while
    // the render loop is busy/sleeping, which made the whole system cursor lag and stutter whenever
    // a promoted window was focused. Ctrl+wheel over the canvas (not over the promoted window)
    // still zooms.

    private Vector2 _promotedTileCenter; // client-space tile centre when promoted (motion check)
    // Settled zoom of the last canvas open: promotion requires zooming in beyond it, so opening
    // Alt+Tab on a large window (whose focus zoom is already >= 0.8) does not pop the real window
    // up by itself.
    private float _promoteZoomBaseline;
    // Zoom-in promotion is armed by an explicit zoom-in action, so a window that was restored by
    // clicking the canvas does not pop straight back over the canvas while the zoom stays high.
    private bool _promoteArmed;
    // A foreground window that is not a canvas tile (dialog/popup) is lifted above the always-open
    // canvas while it has focus; remembered so its topmost flag can be removed afterwards.
    private IntPtr _canvasRaisedHwnd;

    private const float PromoteZoomMin = 0.80f;
    private const float PromoteMoveTolerance = 4f;

    private void ArmPromotion()
    {
        if (_open && !_committing) _promoteArmed = true;
    }

    /// <summary>Runs every frame before rendering: promotes the selected tile's real window once
    /// the canvas is zoomed in on it and at rest, keeps it only while nothing moves, and demotes it
    /// (restoring its placement) as soon as the canvas, selection, zoom or pointer interaction
    /// changes.</summary>
    private void UpdatePromotedWindow()
    {
        UpdatePromotedKeyRouting();
        AlwaysOpenFollowForeground();
        PollDragDropTarget();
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
                              !_draw.Active && _editingPin == null && _settings == null &&
                              IsPromotable(current!, allowPromotedMaximized: true);
            if (stillValid)
            {
                if (_fileDragActive) return; // canvas may edge-pan under the focused window while dragging a file
                Vector2 center = TileScreenCenter(current!);
                if ((center - _promotedTileCenter).Length() <= PromoteMoveTolerance) return;
            }
            // The canvas/selection/zoom moved or the user started interacting with the canvas:
            // restore the real window BEFORE anything else moves, so it never follows the cursor.
            Log.Write($"demote-reason: hwnd=0x{_promotedHwnd:X} cur={current?.Hwnd == _promotedHwnd} drilled={Drilled} opening={_opening} settle={_camera.IsSettling} mouse={_mouseDown} tdr={_tileDrag} trs={_tileResize} draw={_draw.Active} pin={_editingPin != null} settings={_settings != null} promotable={(current != null && IsPromotable(current, allowPromotedMaximized: true))} centerDist={(current != null ? (TileScreenCenter(current) - _promotedTileCenter).Length() : -1f):0.0}");
            DemotePromotedWindow(restore: true);
            return;
        }

        if (_selected < 0 || _selected >= _items.Count || Drilled || _opening || _camera.IsSettling ||
            _mouseDown || _tileDrag >= 0 || _tileResize >= 0 || _standInDrag >= 0 || _widgetDrag >= 0 ||
            _draw.Active || _editingPin != null || _settings != null || _showCheatsheet)
            return;

        WindowItem it = _items[_selected];
        // Zoomed in beyond the opening zoom (so opening the canvas on a large window does not
        // promote by itself), at least PromoteZoomMin, and armed by a zoom-in action.
        float minZoom = MathF.Max(PromoteZoomMin, _promoteZoomBaseline * 1.06f);
        if (!_promoteArmed || _camera.Zoom < minZoom || !IsPromotable(it, allowMaximized: true)) return;

        var view = new Rectangle(0, 0, Math.Max(1, ClientSize.Width), Math.Max(1, ClientSize.Height));
        Vector2 c = TileScreenCenter(it);
        if (c.X < 0 || c.Y < 0 || c.X > view.Width || c.Y > view.Height) return; // tile off-screen
        _promoteArmed = false;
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
        if (it.IsOtherDesktop && !_committing)
        {
            // Preview from another desktop: switch there first, then focus that app in place like
            // a normal preview click (animated re-zoom onto its tile, centred, with the real
            // window replacing the preview).
            IntPtr targetHwnd = it.Hwnd;
            CompleteTutorialStep(TutorialStep.SwitchWindow);
            try
            {
                if (VirtualDesktop.IsWindowOnCurrentDesktop(targetHwnd) == false)
                {
                    bool switched = VirtualDesktop.EnsureOnCurrentDesktop(targetHwnd);
                    Log.Write($"focus desktop-switch target=0x{targetHwnd:X} switched={switched}");
                    if (switched) Thread.Sleep(90);
                }
            }
            catch (Exception ex) { Log.Ex("FocusTileInPlace.DesktopSwitch", ex); }
            _lastDesktopKey = CurrentDesktopKey(); // our own switch: don't let the watcher refit
            RefreshItems();
            int ni = _items.FindIndex(i => !i.IsOtherDesktop && i.Hwnd == targetHwnd);
            // Right after a virtual-desktop switch the target window can still be DWM-cloaked
            // for a few frames, so the fresh scan does not list it yet. Waiting for it keeps the
            // click on the focus-in-place path (zoom + promote); falling through to the fallback
            // below fitted the camera to the overview first and only then popped the window.
            for (int attempt = 0; ni < 0 && attempt < 10; attempt++)
            {
                Thread.Sleep(40);
                RefreshItems();
                ni = _items.FindIndex(i => !i.IsOtherDesktop && i.Hwnd == targetHwnd);
            }
            if (ni < 0)
            {
                try { ActivateVerified(targetHwnd); } catch { }
                Log.Write($"focus-other-fallback: target=0x{targetHwnd:X}");
                _renderDirty = true;
                return;
            }
            FocusTileInPlace(ni);
            return;
        }
        if (Drilled || it.IsOtherDesktop || it.IsMinimized || !IsPromotable(it, allowMaximized: true) || _committing)
        {
            if (!Drilled && !it.IsOtherDesktop && !it.IsMinimized && !_committing &&
                it.Hwnd != IntPtr.Zero && NativeMethods.IsWindow(it.Hwnd) &&
                !IsPromotable(it, allowMaximized: true))
            {
                // A window that fills the monitor (fullscreen game, borderless app) cannot sit
                // on its tile: bring it to the foreground above the canvas as it is, without
                // zooming into its tile and unzooming to the overview again.
                Log.Write($"focus-asis: hwnd=0x{it.Hwnd:X} max={NativeMethods.IsZoomed(it.Hwnd)}");
                _selected = idx;
                ClearHoverState();
                ActivateVerified(it.Hwnd);
                _lastDesktopKey = CurrentDesktopKey();
                EnsureForegroundWindowAboveCanvas(it.Hwnd);
                UpdatePromotedKeyRouting();
                _renderDirty = true;
                return;
            }
            Log.Write($"focus-fallback: hwnd=0x{it.Hwnd:X} drilled={Drilled} other={it.IsOtherDesktop} min={it.IsMinimized} promotable={IsPromotable(it, allowMaximized: true)} committing={_committing} max={NativeMethods.IsZoomed(it.Hwnd)}");
            BeginCommitCore(idx);
            return;
        }
        if (_promotedHwnd == it.Hwnd)
        {
            _promotedKeepOnHide = false;
            ClearHoverState();
            ActivateVerified(it.Hwnd);
            UpdatePromotedKeyRouting();
            _renderDirty = true;
            return;
        }
        // Smooth hand-off: zoom/pan the camera so the tile ends up exactly the size the real
        // window will occupy, then FinalizeCommit promotes the real window in place (canvas stays
        // open behind it) and hands over keyboard focus.
        CompleteTutorialStep(TutorialStep.SwitchWindow);
        if (_promotedHwnd != IntPtr.Zero) DemotePromotedWindow(restore: true);
        _savedZoom = _camera.Zoom;
        _commitKeepOpen = true;
        _commitTargetHwnd = it.Hwnd;
        _committing = true;
        _commitElapsed = 0f;
        _promoteArmed = false;
        // Center the tile on the viewport (not at the window's old desktop position): the real
        // window is promoted centred on the tile, so apps positioned anywhere on the desktop end
        // up properly centred when focused in place.
        if (TryFramePerfect(it, out _, out float zoom))
            _camera.TweenTo(it.WorldCenter, zoom, CommitDuration, easeOut: true);
        else
            _camera.FocusFill(it, CommitDuration);
        _renderDirty = true;
    }

    /// <summary>
    /// Nav keys (Esc/Enter/arrows) are only overlay shortcuts while the overlay canvas itself has
    /// focus. Any other foreground window — a promoted app, a newly opened app, a dialog, our
    /// settings form or a context menu — receives Enter/Esc/arrows itself.
    /// </summary>
    private void UpdatePromotedKeyRouting(IntPtr foregroundRoot = default)
    {
        if (_hook == null) return;
        IntPtr fg = foregroundRoot != IntPtr.Zero ? foregroundRoot : NativeMethods.GetForegroundWindow();
        _hook.NavKeysPassThrough = fg != IntPtr.Zero && fg != Handle;
    }

    /// <summary>
    /// Always-open desktop (LaptopedUI): whenever another app activates one of its windows (links
    /// opened from Discord to the browser, Explorer windows, etc.) that window is brought into
    /// view over its canvas tile, because the canvas overlay would otherwise stay on top of it.
    /// Foreground dialogs/popups that are not canvas tiles are lifted above the canvas while they
    /// have focus and released again once focus moves on.
    /// </summary>
    private void AlwaysOpenFollowForeground()
    {
        if (!_open || !_alwaysOpen || _exitRequested != 0) { ClearCanvasRaised(); return; }
        IntPtr fg = NativeMethods.GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == Handle)
        {
            ClearCanvasRaised();
            return;
        }
        IntPtr root = NativeMethods.GetAncestor(fg, NativeMethods.GA_ROOT);
        if (root == IntPtr.Zero) root = fg;
        if (root == Handle) { ClearCanvasRaised(); return; }
        if (WindowScanner.ProcessIdOf(root) == Environment.ProcessId) { ClearCanvasRaised(); return; }

        int fgIdx = _items.FindIndex(i => i.Hwnd == root && !i.IsOtherDesktop && !i.IsMinimized);
        if (fgIdx < 0)
        {
            // Dialog / popup / window not on the canvas yet: show it above the canvas while it
            // owns the foreground.
            EnsureForegroundWindowAboveCanvas(root);
            return;
        }

        WindowItem it = _items[fgIdx];
        if (_committing)
        {
            ClearCanvasRaised();
            // A focus-in-place animation owns the selection while it runs; any other commit
            // (desktop switch) tracks the window that just became foreground.
            if (!_commitKeepOpen) _selected = fgIdx;
            return;
        }
        if (it.Hwnd == _promotedHwnd && fgIdx == _selected) { ClearCanvasRaised(); return; } // already shown in place
        if (Drilled || _opening || _camera.IsSettling || _mouseDown ||
            _tileDrag >= 0 || _tileResize >= 0 || _draw.Active || _editingPin != null ||
            _settings != null || _showCheatsheet)
        {
            ClearCanvasRaised();
            return;
        }
        if (!IsPromotable(it))
        {
            // A fullscreen / monitor-covering window cannot be moved onto its tile; keep it above
            // the canvas while it owns the foreground. Its topmost flag must NOT be dropped and
            // re-applied every frame (that flipped the window and the canvas over each other).
            if (_promotedHwnd != IntPtr.Zero && _promotedHwnd != it.Hwnd)
                DemotePromotedWindow(restore: true);
            _selected = fgIdx;
            if (_canvasRaisedHwnd != it.Hwnd)
            {
                Log.Write($"follow-raise: hwnd=0x{it.Hwnd:X} max={NativeMethods.IsZoomed(it.Hwnd)}");
                EnsureForegroundWindowAboveCanvas(it.Hwnd);
                _renderDirty = true;
            }
            return;
        }
        ClearCanvasRaised();
        if (_promotedHwnd != IntPtr.Zero && _promotedHwnd != it.Hwnd)
            DemotePromotedWindow(restore: true);
        _selected = fgIdx;
        // Bring the tile the app switched to into the middle of the canvas and show the real
        // window over it (centred, zoomed to the window's native size like focus-in-place).
        float followZoom = _camera.Zoom;
        if (TryFramePerfect(it, out _, out float z) && float.IsFinite(z) && z > 0.05f) followZoom = z;
        _camera.SnapTo(it.WorldCenter, followZoom);
        _promoteZoomBaseline = _camera.Zoom;
        PromoteWindow(it, TileScreenCenter(it));
        UpdatePromotedKeyRouting();
        _renderDirty = true;
        Log.Write($"follow-foreground: hwnd=0x{it.Hwnd:X}");
    }

    /// <summary>
    /// The user panned/zoomed the canvas while an app window still owns the foreground (the
    /// overlay receives wheel input under the hovering pointer). Bring keyboard focus back to the
    /// canvas so the focused app reverts to its tile preview instead of being followed (and popped
    /// forward again) by AlwaysOpenFollowForeground.
    /// </summary>
    private void ReturnFocusToOverlayForCanvasInput()
    {
        if (!_open || _committing) return;
        if (NativeMethods.GetForegroundWindow() == Handle) return;
        ClearCanvasRaised();
        try { WindowScanner.Activate(Handle); } catch { }
        UpdatePromotedKeyRouting();
    }

    private IntPtr _dragDropTargetHwnd;
    private bool _fileDragActive;
    private long _dragPanLastTicks;

    /// <summary>
    /// File/folder drag-and-drop between windows: while a drag starts in the focused real window
    /// and the pointer moves over another window's canvas tile, that window is lifted above the
    /// always-open canvas so it becomes the drop target under the cursor. Released (topmost flag
    /// removed) as soon as the drag ends or the pointer moves off the tile.
    /// </summary>
    private void PollDragDropTarget()
    {
        if (!_open || _promotedHwnd == IntPtr.Zero || _exitRequested != 0)
        {
            ClearDragDropTarget();
            return;
        }
        bool leftDown = (NativeMethods.GetAsyncKeyState(0x01) & 0x8000) != 0;
        IntPtr fg = NativeMethods.GetForegroundWindow();
        IntPtr fgRoot = fg != IntPtr.Zero ? NativeMethods.GetAncestor(fg, NativeMethods.GA_ROOT) : IntPtr.Zero;
        if (fgRoot == IntPtr.Zero) fgRoot = fg;
        bool sourceActive = leftDown && (fg == _promotedHwnd || fgRoot == _promotedHwnd ||
            (fg != IntPtr.Zero && WindowScanner.ProcessIdOf(fg) == WindowScanner.ProcessIdOf(_promotedHwnd)));
        _fileDragActive = sourceActive;
        if (!sourceActive) { _dragPanLastTicks = 0; ClearDragDropTarget(); return; }

        Point screen = Cursor.Position;
        // Once a target is raised, keep it while the pointer is anywhere over its window so a
        // drop on any part of it (not just the small canvas tile) lands there.
        if (_dragDropTargetHwnd != IntPtr.Zero &&
            NativeMethods.GetWindowRect(_dragDropTargetHwnd, out NativeMethods.RECT tgtRect) &&
            screen.X >= tgtRect.Left && screen.X < tgtRect.Right &&
            screen.Y >= tgtRect.Top && screen.Y < tgtRect.Bottom)
            return;
        // Holding the mouse button inside the source window (selecting text, dragging inside an
        // app, ...) is not a file drag: never edge-pan the canvas from there.
        if (NativeMethods.GetWindowRect(_promotedHwnd, out NativeMethods.RECT srcRect) &&
            screen.X >= srcRect.Left && screen.X < srcRect.Right &&
            screen.Y >= srcRect.Top && screen.Y < srcRect.Bottom)
        {
            _dragPanLastTicks = 0;
            ClearDragDropTarget(); // still dragging inside the source window
            return;
        }
        // Edge-pan the canvas once the drag has left the source window and reaches the screen
        // edge, so a file can be carried across to a tile that is off-screen.
        Point client = PointToClient(screen);
        Vector2 vel = EdgePanMath.ScreenVelocity(new Vector2(client.X, client.Y),
            new Vector2(Math.Max(1, ClientSize.Width), Math.Max(1, ClientSize.Height)),
            EdgePanMath.DefaultZone, EdgePanMath.DefaultMaxSpeed, _safeTopPx, _safeBottomPx);
        long nowTicks = _clock.ElapsedTicks;
        double dt = _dragPanLastTicks == 0 ? 0.0 : (nowTicks - _dragPanLastTicks) / (double)System.Diagnostics.Stopwatch.Frequency;
        _dragPanLastTicks = nowTicks;
        if (vel.LengthSquared() > 1f && dt > 0.0 && dt <= 0.1)
        {
            _camera.PanImmediate(vel * (float)dt);
            _renderDirty = true;
        }
        Point client2 = PointToClient(screen);
        int idx = HitTest(client2);
        IntPtr want = IntPtr.Zero;
        if (idx >= 0 && idx < _items.Count)
        {
            WindowItem it = _items[idx];
            if (!it.IsOtherDesktop && !it.IsMinimized && it.Hwnd != IntPtr.Zero && it.Hwnd != _promotedHwnd &&
                NativeMethods.IsWindow(it.Hwnd) && NativeMethods.IsWindowVisible(it.Hwnd))
                want = it.Hwnd;
        }
        if (want == _dragDropTargetHwnd) return;
        ClearDragDropTarget();
        if (want == IntPtr.Zero) return;
        try
        {
            if (!RaiseTopMost(want)) return;
            _dragDropTargetHwnd = want;
            Log.Write($"drag-drop-target: hwnd=0x{want:X}");
        }
        catch { }
    }

    private void ClearDragDropTarget()
    {
        if (_dragDropTargetHwnd == IntPtr.Zero) return;
        IntPtr h = _dragDropTargetHwnd;
        _dragDropTargetHwnd = IntPtr.Zero;
        DropTopMost(h);
    }

    private NativeMethods.RECT _lastPromotedFrameRect;
    private bool _hasLastPromotedRect;

    /// <summary>
    /// While the focused real window is moved or resized by the user, its canvas tile follows the
    /// window (world position/size mapped from the live screen rect) and the saved placement is
    /// updated, so the canvas preview never lags behind or duplicates the real window.
    /// </summary>
    private void SyncPromotedWindowGeometry()
    {
        if (!_open || _promotedHwnd == IntPtr.Zero || _committing || _opening || _settings != null) return;
        IntPtr hwnd = _promotedHwnd;
        if (!NativeMethods.IsWindow(hwnd) || NativeMethods.IsIconic(hwnd) || NativeMethods.IsZoomed(hwnd)) return;
        NativeMethods.RECT frame;
        if (NativeMethods.GetExtendedFrameBounds(hwnd, out NativeMethods.RECT efb) && efb.Width > 0 && efb.Height > 0)
            frame = efb;
        else if (!NativeMethods.GetWindowRect(hwnd, out frame)) return;
        if (frame.Width <= 0 || frame.Height <= 0) return;
        if (_hasLastPromotedRect && frame.Left == _lastPromotedFrameRect.Left && frame.Top == _lastPromotedFrameRect.Top &&
            frame.Right == _lastPromotedFrameRect.Right && frame.Bottom == _lastPromotedFrameRect.Bottom)
            return;
        bool firstSample = !_hasLastPromotedRect;
        _lastPromotedFrameRect = frame;
        _hasLastPromotedRect = true;
        if (firstSample) return;

        int idx = _selected >= 0 && _selected < _items.Count && _items[_selected].Hwnd == hwnd
            ? _selected
            : _items.FindIndex(i => !i.IsOtherDesktop && i.Hwnd == hwnd);
        if (idx < 0) return;
        WindowItem it = _items[idx];
        Point origin = PointToScreen(Point.Empty);
        Vector2 wtl = _camera.ScreenToWorld(new Vector2(frame.Left - origin.X, frame.Top - origin.Y));
        Vector2 wbr = _camera.ScreenToWorld(new Vector2(frame.Right - origin.X, frame.Bottom - origin.Y));
        it.WorldPos = wtl;
        it.WorldSize = new Vector2(MathF.Max(64f, wbr.X - wtl.X), MathF.Max(64f, wbr.Y - wtl.Y));
        SavedSizes[it.AppKey] = new Vector2(frame.Width, frame.Height);
        Remember(it);
        _promotedTileCenter = TileScreenCenter(it);
        // Keep the moved/resized placement so demoting leaves the window where the user put it
        // (no snap back, no duplicated old position).
        try
        {
            var wp = new NativeMethods.WINDOWPLACEMENT { length = Marshal.SizeOf<NativeMethods.WINDOWPLACEMENT>() };
            if (NativeMethods.GetWindowPlacement(hwnd, ref wp)) { _promotedPlacement = wp; _hasPromotedPlacement = true; }
        }
        catch { }
        _renderDirty = true;
        Log.Write($"follow-window: hwnd=0x{hwnd:X} rect={frame.Left},{frame.Top},{frame.Width}x{frame.Height}");
    }

    private void EnsureForegroundWindowAboveCanvas(IntPtr root)
    {
        if (root == IntPtr.Zero || root == Handle) { ClearCanvasRaised(); return; }
        string cls = NativeMethods.WindowClass(root);
        if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or
            "MultitaskingViewFrame" or "Windows.UI.Core.CoreWindow" or "Tauri Window")
        {
            ClearCanvasRaised();
            return;
        }
        string proc = WindowScanner.ProcessNameForWindow(root);
        if (proc is "seelen-ui")
        {
            ClearCanvasRaised();
            return;
        }
        if (_canvasRaisedHwnd == root) return;
        ClearCanvasRaised();
        try
        {
            if (!RaiseTopMost(root))
            {
                // Already topmost on its own (e.g. a fullscreen game): nothing to change, but
                // remember it as the raised window so callers do not retry every frame.
                if (NativeMethods.IsWindow(root))
                {
                    long ex = NativeMethods.GetWindowLongPtr(root, NativeMethods.GWL_EXSTYLE).ToInt64();
                    if ((ex & NativeMethods.WS_EX_TOPMOST) != 0) _canvasRaisedHwnd = root;
                }
                return;
            }
            _canvasRaisedHwnd = root;
        }
        catch { }
    }

    private void ClearCanvasRaised()
    {
        if (_canvasRaisedHwnd == IntPtr.Zero) return;
        IntPtr h = _canvasRaisedHwnd;
        _canvasRaisedHwnd = IntPtr.Zero;
        DropTopMost(h);
    }

    private bool IsPromotable(WindowItem it, bool allowPromotedMaximized = false, bool allowMaximized = false)
    {
        if (it.Hwnd == IntPtr.Zero || it.IsOtherDesktop || it.IsMinimized) return false;
        if (!NativeMethods.IsWindow(it.Hwnd)) return false;
        if (NativeMethods.IsIconic(it.Hwnd)) return false;
        if (WindowScanner.ProcessIdOf(it.Hwnd) == Environment.ProcessId) return false;
        try
        {
            // A window that is already promoted stays promoted even when it covers the whole
            // monitor (maximized, or a promoted app going fullscreen): it was placed over its
            // tile on purpose and must not bounce between promoted and demoted.
            bool promotedFull = allowPromotedMaximized && it.Hwnd == _promotedHwnd;
            if (!promotedFull)
            {
                if (IsFullscreenWindow(it.Hwnd)) return false;
                // Borderless-fullscreen games and windows sized like the screen (e.g. Minecraft's
                // windowed 1904x1072) are never tiles: promoting them moves a monitor-covering
                // window to the tile centre and zooms the camera onto a screen-sized tile.
                // A maximized window is only promoted on an explicit user action (clicking its
                // tile, zooming into it); the automatic follow-foreground just raises it above
                // the canvas as it is instead of un-maximizing and moving it.
                if (NativeMethods.IsZoomed(it.Hwnd))
                {
                    if (!allowMaximized) return false;
                }
                else if (CoversMostOfMonitor(it.Hwnd))
                {
                    return false;
                }
            }
        }
        catch { }
        int cloaked = 0;
        NativeMethods.DwmGetWindowAttribute(it.Hwnd, NativeMethods.DWMWA_CLOAKED, out cloaked, sizeof(int));
        if (cloaked != 0) return false; // hidden workspace / other virtual desktop
        return true;
    }

    /// <summary>True for windows covering (almost) the whole monitor: borderless-fullscreen
    /// games/apps and windows sized like the screen. Normal large windows (e.g. 1857x1004 on a
    /// 1920x1080 monitor) stay below this bound and are still promoted normally.</summary>
    private static bool CoversMostOfMonitor(IntPtr hwnd)
    {
        if (!NativeMethods.GetWindowRect(hwnd, out NativeMethods.RECT r)) return false;
        int w = r.Right - r.Left, h = r.Bottom - r.Top;
        if (w <= 0 || h <= 0) return false;
        IntPtr mon = NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
        if (mon == IntPtr.Zero) return false;
        var mi = new NativeMethods.MONITORINFO { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>() };
        if (!NativeMethods.GetMonitorInfo(mon, ref mi)) return false;
        NativeMethods.RECT m = mi.rcMonitor;
        int mw = m.Right - m.Left, mh = m.Bottom - m.Top;
        if (mw <= 0 || mh <= 0) return false;
        return w >= mw * 95 / 100 && h >= mh * 95 / 100;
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
            if (hwnd != _promotedHwnd) RaiseTopMost(hwnd);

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
            _hasLastPromotedRect = false;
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
        _hasLastPromotedRect = false;
        ClearDragDropTarget();
        if (_hook != null) _hook.NavKeysPassThrough = false;
        Log.Write($"demote: hwnd=0x{hwnd:X} restore={restore}");
        try
        {
            if (!NativeMethods.IsWindow(hwnd)) { _hasPromotedPlacement = false; return; }
            if (restore && _hasPromotedPlacement)
            {
                var wp = _promotedPlacement;
                bool minimized = NativeMethods.IsIconic(hwnd);
                if (minimized)
                {
                    // The user minimized the promoted window: restore its original placement
                    // rect/state without un-minimizing it (SetWindowPlacement with SW_SHOWNORMAL
                    // used to pop it right back up, making minimize look impossible).
                    wp.showCmd = 7; // SW_SHOWMINNOACTIVE
                }
                else if (!NativeMethods.IsZoomed(hwnd) &&
                         NativeMethods.GetWindowRect(hwnd, out NativeMethods.RECT cur) &&
                         cur.Width > 0 && cur.Height > 0)
                {
                    // Preserve a resize done while the window was focused; only its original
                    // desktop position is restored.
                    var nr = wp.rcNormalPosition;
                    nr.Right = nr.Left + cur.Width;
                    nr.Bottom = nr.Top + cur.Height;
                    wp.rcNormalPosition = nr;
                }
                DropTopMost(hwnd);
                NativeMethods.SetWindowPlacement(hwnd, ref wp);
            }
            else
            {
                DropTopMost(hwnd);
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
