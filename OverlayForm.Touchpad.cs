// LaptopedWM - OverlayForm.Touchpad.cs
//
// Partial of OverlayForm: laptop / Precision Touchpad support, driftwm-style navigation
// gestures, wheel handling, bookmarks, and pan momentum.
//
// Gesture map (all handlers no-op unless the overlay is open and not committing):
//   Touchpad (Windows 11 24H2+, Precision Touchpad, when AppTheme.TrackpadEnabled):
//     2-finger scroll on the canvas -> pan canvas (over an app window the app scrolls itself)
//     3-finger drag                 -> free canvas pan anywhere (RawTouchpad + OverlayForm.cs)
//     3-finger pinch                -> zoom at pointer    (TrackpadZoomSpeed)
//     3-finger tap                  -> centre the selected window
//     4-finger swipe L/R/U/D        -> snap to the nearest window in the pan direction and focus it
//     4-finger pinch in (<0.85)     -> ToggleOverview    (zoom-to-fit toggle)
//     4-finger pinch out (>1.15)    -> ToggleHome        (driftwm-style home toggle)
//     4-finger tap                  -> ToggleOverview
//   Mouse wheel / 2-finger touchpad scroll (WM_MOUSEWHEEL):
//     plain                     -> pan canvas vertically (or zoom at cursor if WheelZooms)
//     Ctrl + wheel              -> zoom at cursor
//   Tilt wheel (WM_MOUSEHWHEEL) -> pan canvas horizontally
//   Keyboard (wired in OverlayForm.cs OnKeyDown):
//     W -> ToggleOverview, Home/H -> ToggleHome, 1..4 -> JumpBookmark, Shift+1..4 -> SaveBookmark
//
// Momentum: every pan input (wheel or tilt wheel) updates a smoothed content velocity in
// screen px/s. When no new pan input arrives for ~55 ms and AppTheme.TrackpadMomentum is on, a
// single _camera.Flick() is issued (scaled down by PanMomentumScale) and never repeated for the
// same burst. Any new pan input, zoom, or overlay close cancels/disarms it.
//
// Zoom: TouchpadGestures.Zoom reports PointerPoint.Position as the anchor (physical/touchpad
// coordinates, not necessarily client pixels); ResolveZoomAnchor clamps it, or falls back to the
// viewport centre when it is zero/NaN/implausible. Zoom speed is scaled by TrackpadZoomSpeed.
//
using System.Diagnostics;
using System.Numerics;
using LaptopedWM.Core;
using LaptopedWM.Native;

namespace LaptopedWM;

internal sealed partial class OverlayForm
{
    // ---------------------------------------------------------------------------------------
    // Calibration / tuning constants
    // ---------------------------------------------------------------------------------------

    // Plain-wheel pan: pixels per raw wheel delta unit at TrackpadPanSpeed = 100. A classic wheel
    // notch is 120 units; touchpad two-finger scroll arrives as many small deltas, so this is
    // per unit rather than per notch (120 units => 144 px at speed 100).
    private const float WheelPanPxPerUnit = 1.2f;

    // Ctrl+wheel zoom: factor = WheelZoomBase ^ ((delta / 120) * TrackpadZoomSpeed / 100).
    private const float WheelZoomBase = 1.12f;

    // Pan momentum.
    private const float PanMomentumDelay = 0.055f;      // seconds of quiet before coasting starts
    private const float PanMomentumMinSpeed = 120f;     // px/s minimum content velocity to flick
    private const float PanMomentumScale = 0.85f;       // multiplies tracked velocity before flick
    private const float PanMaxTrackedSpeed = 8000f;     // px/s clamp for velocity spikes
    private const float PanBurstGap = 0.12f;            // seconds; a longer gap starts a new burst

    private const int WM_MOUSEWHEEL = 0x020A;
    private const int WM_MOUSEHWHEEL = 0x020E;

    // ---------------------------------------------------------------------------------------
    // State
    // ---------------------------------------------------------------------------------------

    private TouchpadGestures? _touchpad;
    private bool _touchpadInitTried;
    private bool _touchpadActive;

    // Pan momentum (content velocity in screen px/s).
    private Vector2 _panVel;
    private long _lastPanTicks;
    private float _panIdle;
    private bool _panMomentumArmed;
    private bool _panMomentumFired;
    private long _panBurstStartTicks;
    private long _panBurstLastTicks;
    private bool _panBurstActive;
    private Vector2 _panBurstTotal;

    // Home toggle (driftwm-style): view to return to when leaving home.
    private bool _homeActive;
    private bool _hasHomeReturn;
    private Vector2 _homeReturnCenter;
    private float _homeReturnZoom = 1f;

    // Overview (zoom-to-fit) toggle.
    private bool _overviewActive;
    private bool _hasOverviewReturn;
    private Vector2 _overviewReturnCenter;
    private float _overviewReturnZoom = 1f;

    // Persisted bookmarks ("1".."4" -> world point, plus the focused app/window metadata).
    private ViewStateData _viewState = ViewStateStore.Load();

    // A bookmark whose focused window is not among the current desktop's tiles (e.g. another
    // virtual desktop). Enter commits this handle; FinalizeCommit switches desktop and activates it.
    private IntPtr _bookmarkTargetHwnd;

    // Cached bookmark-bar cards (preview/title/hwnd per saved slot) and hover state.
    private readonly List<BookmarkCard> _bookmarkCards = new();
    private int _hoverBookmarkSlot = -1;

    // ---------------------------------------------------------------------------------------
    // Touchpad lifecycle
    // ---------------------------------------------------------------------------------------

    /// <summary>Called once from the OverlayForm constructor. Safe to call more than once.</summary>
    private void InitializeTouchpad()
    {
        if (_touchpadInitTried || _touchpad != null) return;
        _touchpadInitTried = true;

        if (!AppTheme.TrackpadEnabled)
        {
            TouchpadDebug.Write("InitializeTouchpad: skipped (TrackpadEnabled=false)");
            return;
        }

        try
        {
            var tp = new TouchpadGestures();
            _touchpad = tp;
            TouchpadDebug.Write($"InitializeTouchpad: available={tp.IsAvailable}");
            if (!tp.IsAvailable) return;

            tp.Zoom += OnTouchpadZoom;
            tp.Swipe += OnTouchpadSwipe;
            tp.PinchIn += OnTouchpadPinchIn;
            tp.PinchOut += OnTouchpadPinchOut;
            tp.Tap += OnTouchpadTap;
        }
        catch (Exception ex)
        {
            Log.Ex("InitializeTouchpad", ex);
            TouchpadDebug.Write($"InitializeTouchpad failed: {ex.GetType().Name}: {ex.Message}");
            try { _touchpad?.Dispose(); } catch { }
            _touchpad = null;
        }
    }

    /// <summary>Called from ShowCanvas (true) and HideOverlay (false). Safe to call repeatedly.</summary>
    private void SetTouchpadActive(bool active)
    {
        try
        {
            bool want = active && AppTheme.TrackpadEnabled;
            if (_touchpadActive != want)
                TouchpadDebug.Write($"SetTouchpadActive({active}) -> controller={want} (have={_touchpad != null})");
            _touchpadActive = want;

            if (!want)
            {
                // Overlay closing: drop momentum and per-session navigation state.
                CancelPanMomentum();
                _homeActive = false;
                _hasHomeReturn = false;
                _overviewActive = false;
                _hasOverviewReturn = false;
            }

            if (_touchpad != null) _touchpad.SetActive(want);
        }
        catch (Exception ex)
        {
            Log.Ex("SetTouchpadActive", ex);
        }
    }

    /// <summary>Called from Dispose. Safe to call more than once.</summary>
    private void DisposeTouchpad()
    {
        var tp = _touchpad;
        _touchpad = null;
        _touchpadInitTried = false;
        _touchpadActive = false;
        CancelPanMomentum();
        if (tp == null) return;

        try
        {
            tp.Zoom -= OnTouchpadZoom;
            tp.Swipe -= OnTouchpadSwipe;
            tp.PinchIn -= OnTouchpadPinchIn;
            tp.PinchOut -= OnTouchpadPinchOut;
            tp.Tap -= OnTouchpadTap;
            tp.Dispose();
            TouchpadDebug.Write("DisposeTouchpad: disposed");
        }
        catch (Exception ex)
        {
            Log.Ex("DisposeTouchpad", ex);
        }
    }

    // ---------------------------------------------------------------------------------------
    // Window procedure: mouse wheel / tilt wheel
    // ---------------------------------------------------------------------------------------

    protected override void WndProc(ref Message m)
    {
        const int WM_DISPLAYCHANGE = 0x007E;
        const int WM_DPICHANGED = 0x02E0;
        if (m.Msg == WM_DPICHANGED && (_open || _overlayMonitorBounds != Rectangle.Empty))
        {
            try
            {
                // WinForms handles WM_DPICHANGED by adopting Windows' suggested rect, which on
                // mixed-DPI displays can be scaled onto another monitor. This also fires while
                // ShowCanvas is positioning the form (before _open is set), so re-assert the
                // chosen monitor bounds for that phase too.
                base.WndProc(ref m);
                ReassertOverlayBounds();
                return;
            }
            catch (Exception ex) { Log.Ex("OverlayForm.WndProc(DPICHANGED)", ex); }
        }
        else if (_open && m.Msg == WM_DISPLAYCHANGE)
        {
            try
            {
                base.WndProc(ref m);
                HandleDisplayTopologyChange();
                return;
            }
            catch (Exception ex) { Log.Ex("OverlayForm.WndProc(DISPLAYCHANGE)", ex); }
        }

        if (_open && !_committing && (m.Msg == WM_MOUSEWHEEL || m.Msg == WM_MOUSEHWHEEL))
        {
            try
            {
                if (HandleWheelMessage(m.Msg, m.WParam, m.LParam)) return; // handled: do not call base
            }
            catch (Exception ex)
            {
                Log.Ex("OverlayForm.WndProc(Wheel)", ex);
            }
        }
        base.WndProc(ref m);
    }

    /// <summary>Returns true when the wheel message was handled (caller must not call base).</summary>
    private bool HandleWheelMessage(int msg, IntPtr wParam, IntPtr lParam)
    {
        long wp = wParam.ToInt64();
        int delta = unchecked((short)((wp >> 16) & 0xFFFF)); // high word, signed
        if (delta == 0) return false;
        // Wheel pan/zoom over the canvas counts as canvas interaction: take keyboard focus back
        // from a focused app so it reverts to its preview instead of staying promoted.
        ReturnFocusToOverlayForCanvasInput();

        // lParam: screen coordinates as signed 16-bit x/y.
        long lp = lParam.ToInt64();
        int screenX = unchecked((short)(lp & 0xFFFF));
        int screenY = unchecked((short)((lp >> 16) & 0xFFFF));
        Point client = PointToClient(new Point(screenX, screenY));

        int panSpeed = Math.Clamp(AppTheme.TrackpadPanSpeed, 50, 200);
        int zoomSpeed = Math.Clamp(AppTheme.TrackpadZoomSpeed, 50, 200);
        bool ctrl = (ModifierKeys & Keys.Control) == Keys.Control;
        // WinForms' own wheel handling would otherwise fire OnMouseWheel; we own the message.

        if (msg == WM_MOUSEWHEEL)
        {
            if (ctrl || AppTheme.WheelZooms)
            {
                // Ctrl+wheel (or plain wheel when WheelZooms) always zooms at the cursor.
                float factor = MathF.Pow(WheelZoomBase, (delta / 120f) * zoomSpeed / 100f);
                _camera.ZoomAt(new Vector2(client.X, client.Y), factor);
                if (factor > 1.0001f) ArmPromotion();
                CancelPanMomentum();
                TouchpadDebug.WriteZoom($"wheel zoom delta={delta} ctrl={ctrl} factor={factor:0.####} at=({client.X},{client.Y})");
                return true;
            }

            // Plain vertical wheel / two-finger touchpad scroll: pan the viewport.
            // Positive delta (wheel forward) moves content down.
            float dy = delta * WheelPanPxPerUnit * panSpeed / 100f;
            TouchpadDebug.WritePan($"wheel pan delta={delta} px=(0,{dy:0.##})");
            ApplyPan(new Vector2(0f, dy));
            return true;
        }

        // Horizontal wheel (tilt): positive delta (tilt right) scrolls content left.
        float dx = -delta * WheelPanPxPerUnit * panSpeed / 100f;
        TouchpadDebug.WritePan($"hwheel pan delta={delta} px=({dx:0.##},0)");
        ApplyPan(new Vector2(dx, 0f));
        return true;
    }

    // ---------------------------------------------------------------------------------------
    // Pan + momentum
    // ---------------------------------------------------------------------------------------

    /// <summary>Applies a screen-pixel pan delta and updates the smoothed content velocity.</summary>
    private void ApplyPan(Vector2 screenDelta)
    {
        if (!_open || _committing) return;
        if (!float.IsFinite(screenDelta.X) || !float.IsFinite(screenDelta.Y)) return;
        if (screenDelta.LengthSquared() < 1e-6f) return;

        ReturnFocusToOverlayForCanvasInput();
        _camera.PanByScreen(screenDelta); // also clears any camera pan velocity in progress

        long now = Stopwatch.GetTimestamp();
        double dt = _lastPanTicks == 0 ? double.MaxValue : (now - _lastPanTicks) / (double)Stopwatch.Frequency;
        if (!_panBurstActive || dt > PanBurstGap)
        {
            _panBurstStartTicks = now;
            _panBurstTotal = Vector2.Zero;
        }
        _panBurstLastTicks = now;
        _panBurstTotal += screenDelta;
        _panBurstActive = true;
        _lastPanTicks = now;

        if (dt > 0.001 && dt < PanBurstGap)
        {
            Vector2 inst = screenDelta / (float)dt;
            float sp = inst.Length();
            if (sp > PanMaxTrackedSpeed) inst *= PanMaxTrackedSpeed / sp;
            _panVel = Vector2.Lerp(_panVel, inst, 0.4f);
        }
        else
        {
            _panVel = Vector2.Zero;
        }

        _panIdle = 0f;
        _panMomentumFired = false;
        _panMomentumArmed = true;
    }

    private void CancelPanMomentum()
    {
        _panVel = Vector2.Zero;
        _lastPanTicks = 0;
        _panIdle = 0f;
        _panMomentumArmed = false;
        _panMomentumFired = false;
        _panBurstActive = false;
        _panBurstTotal = Vector2.Zero;
        _panBurstStartTicks = 0;
    }

    /// <summary>Called from Frame() right after _camera.Step(dt).</summary>
    private void StepTouchpad(float dt)
    {
        if (!_open || _committing || !_panMomentumArmed) return;

        _panIdle += dt;
        if (_panIdle < PanMomentumDelay) return;

        if (_panBurstActive)
        {
            _panBurstActive = false;
            double burstMs = (_panBurstLastTicks - _panBurstStartTicks) * 1000.0 / Stopwatch.Frequency;
            NavKey? dir = AdaptivePanMath.Classify(_panBurstTotal, burstMs, AppTheme.AdaptivePanMs);
            if (AppTheme.AdaptivePan && dir is NavKey key && TryMoveSelection(key))
            {
                _panMomentumArmed = false;
                _panVel = Vector2.Zero;
                TouchpadDebug.Write($"adaptive pan jump dir={key} ms={burstMs:0}");
                return;
            }
        }

        if (!_panMomentumFired)
        {
            float speed = _panVel.Length();
            if (AppTheme.TrackpadMomentum && speed >= PanMomentumMinSpeed)
            {
                Vector2 v = _panVel * PanMomentumScale;
                _camera.Flick(v);
                _panMomentumFired = true;
                TouchpadDebug.Write($"momentum flick v=({v.X:0},{v.Y:0}) speed={speed:0}");
            }
            else
            {
                // Too slow, disabled, or single isolated notch: no coast.
                _panMomentumArmed = false;
                _panVel = Vector2.Zero;
                return;
            }
        }

        // Disarm once the coast has been handed to the camera so stale velocity is never reused.
        if (_panIdle >= PanMomentumDelay + 0.25f)
        {
            _panMomentumArmed = false;
            _panVel = Vector2.Zero;
        }
    }

    // ---------------------------------------------------------------------------------------
    // Touchpad event handlers
    // ---------------------------------------------------------------------------------------

    private void OnTouchpadZoom(Vector2 anchor, float scale)
    {
        if (!_open || _committing) return;
        try
        {
            if (!AppTheme.TrackpadEnabled) return;
            if (!AppTheme.GestureThreeFingerPinch) return;
            if (!float.IsFinite(scale) || scale <= 0.01f || scale > 100f) return;
            float speed = Math.Clamp(AppTheme.TrackpadZoomSpeed, 50, 200) / 100f;
            float factor = MathF.Pow(scale, speed);
            if (!float.IsFinite(factor) || factor <= 0f) return;
            Vector2 a = ResolveZoomAnchor(anchor);
            TouchpadDebug.WriteZoom($"zoom anchor=({anchor.X:0.#},{anchor.Y:0.#})->({a.X:0.#},{a.Y:0.#}) scale={scale:0.####} factor={factor:0.####}");
            ReturnFocusToOverlayForCanvasInput();
            _camera.ZoomAt(a, factor);
            if (factor > 1.0001f) ArmPromotion();
            CancelPanMomentum();
        }
        catch (Exception ex) { Log.Ex("OnTouchpadZoom", ex); }
    }

    /// <summary>
    /// Probe finding: PointerPoint.Position for touchpad pointer events is the mouse pointer's
    /// screen position in DIPs at gesture start, not the contact coordinate and not client-local.
    /// Convert screen -> client (trying the current DPI scale too) and fall back to the viewport
    /// centre if the value is zero/NaN/outside every plausible coordinate space.
    /// </summary>
    private Vector2 ResolveZoomAnchor(Vector2 anchor)
    {
        Vector2 vp = _camera.Viewport;
        if (vp.X <= 1f || vp.Y <= 1f)
            vp = new Vector2(MathF.Max(1f, ClientSize.Width), MathF.Max(1f, ClientSize.Height));
        Vector2 center = vp * 0.5f;

        if (!float.IsFinite(anchor.X) || !float.IsFinite(anchor.Y)) return center;
        if (anchor.X == 0f && anchor.Y == 0f) return center;

        static bool InClient(Point c, Vector2 size) =>
            c.X >= 0f && c.Y >= 0f && c.X <= size.X && c.Y <= size.Y;

        int dpi = DeviceDpi > 0 ? DeviceDpi : 96;
        float scale = dpi / 96f;
        foreach (float s in scale == 1f ? new[] { 1f } : new[] { 1f, scale, 1f / scale })
        {
            var screen = new Point(
                (int)MathF.Round(anchor.X * s),
                (int)MathF.Round(anchor.Y * s));
            if (SystemInformation.VirtualScreen.Contains(screen))
            {
                Point c = PointToClient(screen);
                if (InClient(c, vp)) return new Vector2(c.X, c.Y);
            }
        }

        // Fallback: some drivers report client coordinates directly.
        if (anchor.X >= 0f && anchor.Y >= 0f && anchor.X <= vp.X && anchor.Y <= vp.Y)
            return anchor;

        return center;
    }

    private void OnTouchpadSwipe(NavKey dir, Vector2 pan)
    {
        if (!_open || _committing) return;
        try
        {
            if (!AppTheme.TrackpadEnabled) return;
            if (!AppTheme.GestureFourFingerSwipes) return;
            // The raw contact tracker is the four-finger source whenever it is available (it
            // handles staggered finger placement and fires once per gesture); this OS gesture
            // completion event is only a fallback when raw input is unavailable.
            if (_touchpadRaw != null && _touchpadRaw.IsAvailable) return;
            TouchpadDebug.Write($"swipe {dir} pan=({pan.X:0.#},{pan.Y:0.#})");
            // Fingers moving left pan the canvas left -> windows to the right come into view.
            Vector2 direction = pan.LengthSquared() > 1e-4f ? -pan : -DirectionVector(dir);
            SwitchWindowInDirection(direction);
        }
        catch (Exception ex) { Log.Ex("OnTouchpadSwipe", ex); }
    }

    private void OnTouchpadPinchIn()
    {
        if (!_open || _committing) return;
        try
        {
            if (!AppTheme.TrackpadEnabled) return;
            if (!AppTheme.GestureFourFingerPinch) return;
            TouchpadDebug.Write("pinch in -> ToggleOverview");
            ToggleOverview();
        }
        catch (Exception ex) { Log.Ex("OnTouchpadPinchIn", ex); }
    }

    private void OnTouchpadPinchOut()
    {
        if (!_open || _committing) return;
        try
        {
            if (!AppTheme.TrackpadEnabled) return;
            if (!AppTheme.GestureFourFingerPinch) return;
            TouchpadDebug.Write("pinch out -> ToggleHome");
            ToggleHome();
        }
        catch (Exception ex) { Log.Ex("OnTouchpadPinchOut", ex); }
    }

    private void OnTouchpadTap(int fingers)
    {
        if (!_open || _committing) return;
        try
        {
            if (!AppTheme.TrackpadEnabled) return;
            TouchpadDebug.Write($"tap fingers={fingers}");
            if (fingers == 3 && AppTheme.GestureThreeFingerTap) CenterSelected();
            else if (fingers == 4 && AppTheme.GestureFourFingerTap) ToggleOverview();
        }
        catch (Exception ex) { Log.Ex("OnTouchpadTap", ex); }
    }

    // ---------------------------------------------------------------------------------------
    // Navigation: home / overview / bookmarks / centre selected
    // ---------------------------------------------------------------------------------------

    /// <summary>
    /// driftwm-style home toggle. Not at home -> remember the target view and go to the fit-all
    /// view (or origin zoom 1 when there are no items). At home -> restore the remembered view.
    /// </summary>
    private void ToggleHome()
    {
        if (!_open || _committing) return;
        try
        {
            bool haveFit = TryFitAllView(out Vector2 fitCenter, out float fitZoom);
            Vector2 homeCenter = haveFit ? fitCenter : Vector2.Zero;
            float homeZoom = haveFit ? fitZoom : 1f;

            bool atHome = _homeActive || IsAtView(homeCenter, homeZoom);
            if (atHome)
            {
                if (_hasHomeReturn)
                {
                    _camera.TweenTo(_homeReturnCenter, _homeReturnZoom, 0.38f, easeOut: true);
                    _hasHomeReturn = false;
                }
                else if (haveFit)
                {
                    _camera.FitAll(_items, animate: true);
                }
                else
                {
                    _camera.TweenTo(Vector2.Zero, 1f, 0.4f, easeOut: true);
                }
                _homeActive = false;
                TouchpadDebug.Write("ToggleHome: restore previous view");
            }
            else
            {
                _homeReturnCenter = _camera.TargetCenter;
                _homeReturnZoom = _camera.TargetZoom;
                _hasHomeReturn = true;
                if (haveFit) _camera.TweenTo(fitCenter, fitZoom, 0.38f, easeOut: true);
                else _camera.TweenTo(Vector2.Zero, 1f, 0.4f, easeOut: true);
                _homeActive = true;
                TouchpadDebug.Write($"ToggleHome: go home center=({homeCenter.X:0.#},{homeCenter.Y:0.#}) zoom={homeZoom:0.###}");
            }
        }
        catch (Exception ex) { Log.Ex("ToggleHome", ex); }
    }

    /// <summary>
    /// Zoom-to-fit toggle. Not at fit-all -> remember the target view and FitAll. At fit-all ->
    /// restore the remembered view when there is one, else FitAll again.
    /// </summary>
    private void ToggleOverview()
    {
        if (!_open || _committing) return;
        try
        {
            if (!TryFitAllView(out Vector2 fitCenter, out float fitZoom))
            {
                _camera.FitAll(_items, animate: true);
                _overviewActive = true;
                return;
            }

            bool atFit = _overviewActive || IsAtView(fitCenter, fitZoom);
            if (atFit)
            {
                if (_hasOverviewReturn)
                {
                    _camera.TweenTo(_overviewReturnCenter, _overviewReturnZoom, 0.38f, easeOut: true);
                    _hasOverviewReturn = false;
                    TouchpadDebug.Write("ToggleOverview: restore previous view");
                }
                else
                {
                    _camera.FitAll(_items, animate: true);
                }
                _overviewActive = false;
            }
            else
            {
                _overviewReturnCenter = _camera.TargetCenter;
                _overviewReturnZoom = _camera.TargetZoom;
                _hasOverviewReturn = true;
                _camera.FitAll(_items, animate: true);
                _overviewActive = true;
                TouchpadDebug.Write("ToggleOverview: fit all");
            }
        }
        catch (Exception ex) { Log.Ex("ToggleOverview", ex); }
    }

    /// <summary>
    /// Restores a bookmarked view. Desktop-specific bookmarks point at that desktop's shelf
    /// preview on the current canvas (instead of applying the stored world coordinates of a
    /// different desktop's layout); pressing Enter on the preview switches desktop and activates it.
    /// </summary>
    private void JumpBookmark(int n)
    {
        if (!_open || _committing) return;
        try
        {
            string key = n.ToString();
            bool hasPos = _viewState.Bookmarks.TryGetValue(key, out Vector2 pos) &&
                          float.IsFinite(pos.X) && float.IsFinite(pos.Y);
            if (!hasPos)
            {
                TouchpadDebug.Write($"JumpBookmark({n}): not set");
                return;
            }

            Guid? savedDesktop = BookmarkDesktop(key);
            _viewState.Focus.TryGetValue(key, out string? appKey);
            _viewState.FocusExe.TryGetValue(key, out string? exe);
            _viewState.FocusTitle.TryGetValue(key, out string? title);
            IntPtr probeHwnd = string.IsNullOrEmpty(appKey) && string.IsNullOrEmpty(exe)
                ? IntPtr.Zero
                : WindowScanner.FindWindowForBookmark(exe, appKey, title);
            // Older bookmarks have no FocusDesktop; infer it from the real window so same-app
            // windows on the current desktop are not confused with the bookmarked one.
            if (!savedDesktop.HasValue && probeHwnd != IntPtr.Zero)
                savedDesktop = VirtualDesktop.GetWindowDesktopId(probeHwnd);
            Guid? currentDesktop = VirtualDesktop.ReadDesktopOrder().current;
            bool targetOtherDesktop = savedDesktop.HasValue && currentDesktop.HasValue &&
                                      savedDesktop.Value != currentDesktop.Value;
            _viewState.FocusShelf.TryGetValue(key, out bool focusWasShelf);

            int idx = BookmarkResolver.FindItem(_items, savedDesktop, appKey, title);
            if (idx >= 0)
            {
                WindowItem target = _items[idx];
                _bookmarkTargetHwnd = IntPtr.Zero;
                _selected = idx;
                // Trust the found tile's own IsOtherDesktop flag. Comparing savedDesktop with
                // the registry's "current" desktop is racy right after a desktop switch.
                bool hasOffset = _viewState.BookmarkOffset.TryGetValue(key, out Vector2 offset);
                Vector2 dest = BookmarkResolver.ResolveDestination(target, focusWasShelf, hasOffset, offset);
                _camera.TweenTo(dest, _camera.TargetZoom, 0.34f, easeOut: true);
                TouchpadDebug.Write(target.IsOtherDesktop
                    ? $"JumpBookmark({n}): other-desktop shelf preview idx={idx} ({target.DesktopLabel})"
                    : $"JumpBookmark({n}) -> ({dest.X:0.#},{dest.Y:0.#}) selected={_selected} (tile-relative)");
                return;
            }

            // No matching tile is visible: fall back to the real window (may be on another desktop).
            IntPtr hwnd = probeHwnd;
            if (hwnd != IntPtr.Zero)
            {
                _bookmarkTargetHwnd = hwnd;
                _selected = -1;
                Guid? hwndDesktop = VirtualDesktop.GetWindowDesktopId(hwnd);
                if (hwndDesktop.HasValue && currentDesktop.HasValue && hwndDesktop.Value != currentDesktop.Value)
                {
                    int shelfIdx = _items.FindIndex(it => it.IsOtherDesktop && it.DesktopId == hwndDesktop);
                    if (shelfIdx >= 0)
                        _camera.TweenTo(_items[shelfIdx].WorldCenter, _camera.TargetZoom, 0.34f, easeOut: true);
                }
                else if (hasPos)
                {
                    _camera.TweenTo(pos, _camera.TargetZoom, 0.34f, easeOut: true);
                }
                TouchpadDebug.Write($"JumpBookmark({n}): cross-desktop target 0x{hwnd.ToInt64():X}");
                return;
            }

            if (hasPos && !targetOtherDesktop)
            {
                _camera.TweenTo(pos, _camera.TargetZoom, 0.34f, easeOut: true);
                int near = NearestItemToWorld(pos);
                if (near >= 0) _selected = near;
            }
            TouchpadDebug.Write($"JumpBookmark({n}): no matching tile or window");
        }
        catch (Exception ex) { Log.Ex("JumpBookmark", ex); }
    }

    private Guid? BookmarkDesktop(string key) =>
        _viewState.FocusDesktop.TryGetValue(key, out string? value)
            ? BookmarkResolver.ParseDesktop(value)
            : null;

    private int NearestItemToWorld(Vector2 p)
    {
        int best = -1;
        float bestDist = float.MaxValue;
        for (int i = 0; i < _items.Count; i++)
        {
            WindowItem it = _items[i];
            float dx = MathF.Max(MathF.Max(it.WorldPos.X - p.X, 0f), p.X - (it.WorldPos.X + it.WorldSize.X));
            float dy = MathF.Max(MathF.Max(it.WorldPos.Y - p.Y, 0f), p.Y - (it.WorldPos.Y + it.WorldSize.Y));
            float dist = dx * dx + dy * dy;
            if (dist < bestDist - 0.01f)
            {
                bestDist = dist;
                best = i;
            }
            else if (MathF.Abs(dist - bestDist) <= 0.01f && best >= 0 &&
                     Vector2.DistanceSquared(it.WorldCenter, p) < Vector2.DistanceSquared(_items[best].WorldCenter, p))
            {
                best = i;
            }
        }
        return best;
    }

    private List<int> GetBookmarkSlots()
    {
        var slots = new List<int>(4);
        for (int i = 1; i <= 4; i++)
            if (_viewState.Bookmarks.ContainsKey(i.ToString())) slots.Add(i);
        return slots;
    }

    private IReadOnlyList<BookmarkCard> GetBookmarkCards() => _bookmarkCards;

    private void RefreshBookmarkCards()
    {
        _bookmarkCards.Clear();
        for (int slot = 1; slot <= 4; slot++)
        {
            string key = slot.ToString();
            if (!_viewState.Bookmarks.ContainsKey(key)) continue;

            string appKey = _viewState.Focus.TryGetValue(key, out string? savedKey) ? savedKey : "";
            string title = _viewState.FocusTitle.TryGetValue(key, out string? savedTitle) ? savedTitle : "";
            _viewState.FocusExe.TryGetValue(key, out string? exe);
            Guid? savedDesktop = BookmarkDesktop(key);
            IntPtr exactHwnd = (!string.IsNullOrEmpty(appKey) || !string.IsNullOrEmpty(exe))
                ? WindowScanner.FindWindowForBookmark(exe, appKey, title)
                : IntPtr.Zero;
            if (!savedDesktop.HasValue && exactHwnd != IntPtr.Zero)
                savedDesktop = VirtualDesktop.GetWindowDesktopId(exactHwnd);
            IntPtr hwnd = IntPtr.Zero;

            int matchIdx = BookmarkResolver.FindItem(_items, savedDesktop, appKey, title);
            if (matchIdx >= 0)
            {
                WindowItem current = _items[matchIdx];
                hwnd = current.Hwnd;
                title = current.Title;
            }
            if (hwnd == IntPtr.Zero && exactHwnd != IntPtr.Zero)
                hwnd = exactHwnd;

            if (string.IsNullOrWhiteSpace(title))
                title = !string.IsNullOrWhiteSpace(appKey) ? appKey : $"Bookmark {slot}";
            Guid? cardDesktop = matchIdx >= 0 ? _items[matchIdx].DesktopId : savedDesktop;
            Guid? currentDesktop = VirtualDesktop.ReadDesktopOrder().current;
            bool cardOther = matchIdx >= 0
                ? _items[matchIdx].IsOtherDesktop
                : cardDesktop.HasValue && currentDesktop.HasValue && cardDesktop.Value != currentDesktop.Value;
            _bookmarkCards.Add(new BookmarkCard(slot, title, hwnd, appKey, cardDesktop, cardOther));
        }
    }

    private void UpdateBookmarkHover(Point p)
    {
        int old = _hoverBookmarkSlot;
        _hoverBookmarkSlot = -1;
        if (_renderer != null)
        {
            if (BookmarkHitTest(p, out int slot)) _hoverBookmarkSlot = slot;
            else if (_renderer.BookmarkAddRect.Width > 0f && _renderer.BookmarkAddRect.Contains(p.X, p.Y))
                _hoverBookmarkSlot = 0;
        }
        if (old != _hoverBookmarkSlot) _renderDirty = true;
    }

    private bool BookmarkHitTest(Point p, out int slot)
    {
        slot = 0;
        if (_renderer == null) return false;
        var rects = _renderer.BookmarkRects;
        for (int i = rects.Count - 1; i >= 0; i--)
            if (rects[i].rect.Contains(p.X, p.Y))
            {
                slot = rects[i].slot;
                return true;
            }
        return false;
    }

    private void ShowBookmarkChipMenu(Point p, int slot)
    {
        var menu = new ContextMenuStrip
        {
            BackColor = Color.FromArgb(28, 30, 36),
            ForeColor = Color.White,
            ShowImageMargin = false,
            Font = new Font("Segoe UI", 9f),
        };
        menu.Items.Add($"Go to bookmark {slot}", null, (_, _) => JumpBookmark(slot));
        menu.Items.Add("Overwrite with current view", null, (_, _) => SaveBookmark(slot));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Remove bookmark", null, (_, _) => RemoveBookmark(slot));
        menu.Show(this, p);
    }

    private void ShowBookmarkSaveMenu(Point p)
    {
        var menu = new ContextMenuStrip
        {
            BackColor = Color.FromArgb(28, 30, 36),
            ForeColor = Color.White,
            ShowImageMargin = false,
            Font = new Font("Segoe UI", 9f),
        };
        AddBookmarkSaveItems(menu);
        menu.Show(this, p);
    }

    private void AddBookmarkSaveItems(ContextMenuStrip menu)
    {
        var save = new ToolStripMenuItem("Bookmark this view");
        for (int i = 1; i <= 4; i++)
        {
            int slot = i;
            bool used = _viewState.Bookmarks.ContainsKey(slot.ToString());
            save.DropDownItems.Add(used ? $"Bookmark {slot} (replace)" : $"Bookmark {slot}",
                null, (_, _) => SaveBookmark(slot));
        }
        menu.Items.Add(save);
        if (_viewState.Bookmarks.Count > 0)
            menu.Items.Add("Clear all bookmarks", null, (_, _) => ClearBookmarks());
    }

    private void RemoveBookmark(int slot)
    {
        string key = slot.ToString();
        bool changed = _viewState.Bookmarks.Remove(key);
        changed |= _viewState.Focus.Remove(key);
        changed |= _viewState.FocusExe.Remove(key);
        changed |= _viewState.FocusTitle.Remove(key);
        changed |= _viewState.FocusDesktop.Remove(key);
        changed |= _viewState.FocusShelf.Remove(key);
        changed |= _viewState.BookmarkOffset.Remove(key);
        if (changed)
        {
            ViewStateStore.Save(_viewState);
            RefreshBookmarkCards();
        }
    }

    private void ClearBookmarks()
    {
        _viewState.Bookmarks.Clear();
        _viewState.Focus.Clear();
        _viewState.FocusExe.Clear();
        _viewState.FocusTitle.Clear();
        _viewState.FocusDesktop.Clear();
        _viewState.FocusShelf.Clear();
        _viewState.BookmarkOffset.Clear();
        ViewStateStore.Save(_viewState);
        RefreshBookmarkCards();
    }

    private void SaveBookmark(int n)
    {
        if (!_open || _committing) return;
        try
        {
            Vector2 pos = _camera.TargetCenter;
            string key = n.ToString();
            _viewState.Bookmarks[key] = pos;
            if (_selected >= 0 && _selected < _items.Count)
            {
                WindowItem target = _items[_selected];
                _viewState.Focus[key] = target.AppKey;
                _viewState.FocusExe[key] = NativeMethods.ProcessPath(target.Hwnd);
                _viewState.FocusTitle[key] = target.Title;
                Guid? desktop = target.DesktopId ?? VirtualDesktop.ReadDesktopOrder().current;
                if (desktop.HasValue) _viewState.FocusDesktop[key] = desktop.Value.ToString("N");
                else _viewState.FocusDesktop.Remove(key);
                _viewState.FocusShelf[key] = target.IsOtherDesktop;
                Vector2 offset = pos - target.WorldCenter;
                if (float.IsFinite(offset.X) && float.IsFinite(offset.Y))
                    _viewState.BookmarkOffset[key] = offset;
                else
                    _viewState.BookmarkOffset.Remove(key);
            }
            else
            {
                _viewState.Focus.Remove(key);
                _viewState.FocusExe.Remove(key);
                _viewState.FocusTitle.Remove(key);
                _viewState.FocusDesktop.Remove(key);
                _viewState.FocusShelf.Remove(key);
                _viewState.BookmarkOffset.Remove(key);
            }
            ViewStateStore.Save(_viewState);
            RefreshBookmarkCards();
            TouchpadDebug.Write($"SaveBookmark({n}) -> ({pos.X:0.#},{pos.Y:0.#}) focus={(_selected >= 0 && _selected < _items.Count ? _items[_selected].Title : "")}");
        }
        catch (Exception ex) { Log.Ex("SaveBookmark", ex); }
    }

    private void CenterSelected()
    {
        if (_selected < 0 || _selected >= _items.Count) return;
        try
        {
            _camera.CenterOn(_items[_selected].WorldCenter);
        }
        catch (Exception ex) { Log.Ex("CenterSelected", ex); }
    }

    // ---------------------------------------------------------------------------------------
    // View helpers (mirror Camera.FitAll's geometry so targets can be compared before tweening)
    // ---------------------------------------------------------------------------------------

    /// <summary>Computes the fit-all target exactly like Camera.FitAll (default 0.12 margin).</summary>
    private bool TryFitAllView(out Vector2 center, out float zoom)
    {
        center = Vector2.Zero;
        zoom = 1f;
        if (_items.Count == 0) return false;

        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        foreach (var it in _items)
        {
            minX = MathF.Min(minX, it.WorldPos.X);
            minY = MathF.Min(minY, it.WorldPos.Y);
            maxX = MathF.Max(maxX, it.WorldPos.X + it.WorldSize.X);
            maxY = MathF.Max(maxY, it.WorldPos.Y + it.WorldSize.Y);
        }

        center = new Vector2((minX + maxX) * 0.5f, (minY + maxY) * 0.5f);
        float spanX = MathF.Max(1f, maxX - minX);
        float spanY = MathF.Max(1f, maxY - minY);
        const float marginFraction = 0.12f; // must match Camera.FitAll's default
        float pad = 1f + marginFraction * 2f;

        float vw = _camera.Viewport.X;
        float vh = _camera.Viewport.Y;
        if (vw <= 1f || vh <= 1f)
        {
            vw = MathF.Max(1f, ClientSize.Width);
            vh = MathF.Max(1f, ClientSize.Height);
        }

        zoom = MathF.Min(vw / (spanX * pad), vh / (spanY * pad));
        zoom = Math.Clamp(zoom, Camera.MinZoom, Camera.MaxZoom);
        return true;
    }

    /// <summary>True when the camera target view is within tolerance of (center, zoom).</summary>
    private bool IsAtView(Vector2 center, float zoom)
    {
        Vector2 tc = _camera.TargetCenter;
        float tz = _camera.TargetZoom;
        float distPx = (tc - center).Length() * MathF.Max(tz, 0.01f);
        float zoomTol = MathF.Max(0.002f, MathF.Abs(zoom) * 0.04f);
        return distPx <= 48f && MathF.Abs(tz - zoom) <= zoomTol;
    }
}
