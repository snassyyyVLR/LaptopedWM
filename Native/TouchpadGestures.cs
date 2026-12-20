using System.Diagnostics;
using System.Numerics;
using System.Runtime.Versioning;
using LaptopedWM.Core;
using Windows.UI.Core;
using Windows.UI.Input;

namespace LaptopedWM.Native;

/// <summary>
/// Opt-in diagnostic logging for the touchpad stack. Enabled only when the environment variable
/// LaptopedWM_TRACKPAD_DEBUG=1 (read once at startup). Writes short lines prefixed "TP " to
/// LaptopedWM.log via Core.Log.Write.
/// </summary>
internal static class TouchpadDebug
{
    public static readonly bool Enabled =
        string.Equals(Environment.GetEnvironmentVariable("LaptopedWM_TRACKPAD_DEBUG"), "1", StringComparison.Ordinal);

    private static long _lastPanTicks;
    private static long _lastZoomTicks;

    public static void Write(string msg)
    {
        if (!Enabled) return;
        try { Log.Write("TP " + msg); } catch { }
    }

    /// <summary>Pan logging, throttled to one line per 100 ms so continuous gestures stay short.</summary>
    public static void WritePan(string msg)
    {
        if (!Enabled) return;
        long now = Stopwatch.GetTimestamp();
        if (now - _lastPanTicks < Stopwatch.Frequency / 10) return;
        _lastPanTicks = now;
        Write(msg);
    }

    /// <summary>Zoom logging, throttled to one line per 100 ms.</summary>
    public static void WriteZoom(string msg)
    {
        if (!Enabled) return;
        long now = Stopwatch.GetTimestamp();
        if (now - _lastZoomTicks < Stopwatch.Frequency / 10) return;
        _lastZoomTicks = now;
        Write(msg);
    }
}

/// <summary>
/// Wrapper around the Windows 11 (build 26100+) Precision Touchpad global gesture API
/// (Windows.UI.Input.TouchpadGesturesController + PhysicalGestureRecognizer).
///
/// Controller events are delivered on the UI thread. PhysicalGestureRecognizer reports
/// translation in screen DIPs (probe: ~128 DIPs for a 20 mm synthetic pan) and scale as a
/// multiplicative ratio; Position is screen-pointer coordinates, not touchpad-local ones.
///
/// All WinRT type references live in the nested <see cref="WinRtBackend"/> class, which is only
/// constructed after an OS-version check and inside try/catch. Windows 10 (min 19041) and older
/// Windows 11 builds therefore never touch the WinRT activation factory: IsAvailable stays false
/// and every method is a no-op.
///
/// Events report RAW physical-gesture values; the subscriber (OverlayForm.Touchpad.cs) applies
/// calibration and the TrackpadPanSpeed / TrackpadZoomSpeed multipliers:
///   Pan      : reserved for continuous pan events. The controller currently claims 3-finger
///              manipulations only to keep the shell from acting on them while the overlay is
///              open; 3-finger swipes themselves are recognised by TouchpadRawInput so they can
///              open, step and commit LaptopedWM's switcher. (No Pan events are raised today.)
///   Zoom     : (anchor, scale). anchor is PointerPoint.Position as reported for the touchpad
///              pointer (may be device-local rather than client pixels; Vector2.Zero when
///              unknown - the caller falls back to the viewport centre). scale is a
///              multiplicative factor for this event (1.0 = no change, &gt;1 = fingers apart).
///              Raised for 3-finger pinch only.
///   Swipe    : 4-finger threshold swipe completed. Direction is the physical finger direction
///              (fingers moving left =&gt; NavKey.Left, up =&gt; NavKey.Up, ...).
///   PinchIn  : 4-finger pinch completed with cumulative scale &lt;= PinchInThreshold.
///   PinchOut : 4-finger pinch completed with cumulative scale &gt;= PinchOutThreshold.
///   Tap      : 3 or 4 finger tap from TouchpadGlobalAction.ThreeFingerTap/FourFingerTap.
/// </summary>
internal sealed class TouchpadGestures : IDisposable
{
    // ---------------------------------------------------------------------------------------
    // Physical thresholds (device-relative units). See the class summary for unit assumptions.
    // ---------------------------------------------------------------------------------------

    /// <summary>
    /// Minimum cumulative 4-finger translation for a Swipe, in the recognizer's screen-DIP units.
    /// Probe calibration on this laptop: a 20 mm synthetic 3-finger pan reported ~128 DIPs, so
    /// 60 DIPs is roughly a 9 mm 4-finger swipe and well below a full swipe.
    /// </summary>
    public const float SwipeThreshold = 60f;

    /// <summary>4-finger cumulative scale at or below this completes as PinchIn (driftwm: 0.85).</summary>
    public const float PinchInThreshold = 0.85f;

    /// <summary>4-finger cumulative scale at or above this completes as PinchOut (driftwm: 1.15).</summary>
    public const float PinchOutThreshold = 1.15f;

    /// <summary>
    /// Only used if the recognizer never reports a meaningful Delta.Scale (i.e. it stays 1.0 and
    /// only Delta.Expansion changes): approximate finger separation in the same DIP units used
    /// by Expansion (probe: Expansion ~ -14.7 corresponded to Scale ~ 0.80, so span ~ 75).
    /// </summary>
    public const float NominalPinchSpan = 80f;

    public bool IsAvailable { get; private set; }

    public event Action<Vector2, float>? Zoom;
    public event Action<NavKey>? Swipe;
    public event Action? PinchIn;
    public event Action? PinchOut;
    public event Action<int>? Tap;

    private WinRtBackend? _backend;
    private bool _active;
    private bool _disposed;

    public TouchpadGestures()
    {
        // Isolate the OS check: the WinRT API is Windows 11 24H2 (build 26100) only.
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100))
        {
            TouchpadDebug.Write($"unavailable: OS build {Environment.OSVersion.Version.Build} < 26100");
            return;
        }

        try
        {
            var backend = new WinRtBackend();
            if (!backend.Created)
            {
                backend.Dispose();
                TouchpadDebug.Write("unavailable: TouchpadGesturesController.IsSupported() == false");
                return;
            }

            _backend = backend;
            backend.ZoomDelta += OnBackendZoom;
            backend.SwipeDone += OnBackendSwipe;
            backend.PinchInDone += OnBackendPinchIn;
            backend.PinchOutDone += OnBackendPinchOut;
            backend.TapDone += OnBackendTap;
            IsAvailable = true;
            TouchpadDebug.Write("init: TouchpadGesturesController created (Enabled=false)");
        }
        catch (Exception ex)
        {
            Log.Ex("TouchpadGestures.Init", ex);
            TouchpadDebug.Write($"unavailable: init failed: {ex.GetType().Name}: {ex.Message}");
            try { _backend?.Dispose(); } catch { }
            _backend = null;
            IsAvailable = false;
        }
    }

    /// <summary>
    /// Enables/disables routing of 3/4-finger global touchpad gestures to this process. The
    /// controller is kept alive (Enabled toggled) to avoid create/destroy churn. Idempotent.
    /// </summary>
    public void SetActive(bool active)
    {
        if (_disposed) return;
        if (_active == active) return;
        _active = active;
        TouchpadDebug.Write($"SetActive({active}) available={IsAvailable}");
        if (_backend == null) return;
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100)) return;
        try { _backend.SetActive(active); }
        catch (Exception ex) { Log.Ex("TouchpadGestures.SetActive", ex); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _active = false;
        if (_backend != null && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100))
        {
            try { _backend.Dispose(); }
            catch (Exception ex) { Log.Ex("TouchpadGestures.Dispose", ex); }
        }
        _backend = null;
        Zoom = null;
        Swipe = null;
        PinchIn = null;
        PinchOut = null;
        Tap = null;
        IsAvailable = false;
        TouchpadDebug.Write("disposed");
    }

    private void OnBackendZoom(Vector2 anchor, float scale)
    {
        if (_disposed || !_active) return;
        Zoom?.Invoke(anchor, scale);
    }

    private void OnBackendSwipe(NavKey dir)
    {
        if (_disposed || !_active) return;
        Swipe?.Invoke(dir);
    }

    private void OnBackendPinchIn()
    {
        if (_disposed || !_active) return;
        PinchIn?.Invoke();
    }

    private void OnBackendPinchOut()
    {
        if (_disposed || !_active) return;
        PinchOut?.Invoke();
    }

    private void OnBackendTap(int fingers)
    {
        if (_disposed || !_active) return;
        Tap?.Invoke(fingers);
    }

    /// <summary>
    /// Every Windows.UI.Input WinRT type reference lives here. Annotated with the platform the
    /// projected types declare so the platform-compatibility analyzer stays quiet; the outer
    /// class only constructs this after OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100)
    /// and inside try/catch. All event callbacks are wrapped so exceptions never escape onto the
    /// UI thread across the WinRT boundary.
    /// </summary>
    [SupportedOSPlatform("windows10.0.26100.0")]
    private sealed class WinRtBackend : IDisposable
    {
        private readonly TouchpadGesturesController? _controller;
        private PhysicalGestureRecognizer? _recognizer;
        private readonly HashSet<uint> _contacts = new();
        private int _gestureContacts;
        private bool _hooked;
        private bool _disposed;

        private Vector2 _lastPointerPos;
        private Vector2 _accTranslation;
        private float _accExpansion;
        private float _accScaleProduct = 1f;
        private bool _accScaleMeaningful;

        public bool Created { get; }

        public event Action<Vector2, float>? ZoomDelta;
        public event Action<NavKey>? SwipeDone;
        public event Action? PinchInDone;
        public event Action? PinchOutDone;
        public event Action<int>? TapDone;

        public WinRtBackend()
        {
            if (!TouchpadGesturesController.IsSupported())
            {
                Created = false;
                return;
            }

            var controller = TouchpadGesturesController.CreateForProcess();
            _controller = controller;

            // A fresh recognizer per gesture avoids COMException 0x80400000 ("non-chronological
            // order") when a previous gesture was left active by a dropped PointerReleased.
            NewRecognizer();

            controller.GlobalActionPerformed += OnGlobalActionPerformed;
            controller.PointerPressed += OnPointerPressed;
            controller.PointerMoved += OnPointerMoved;
            controller.PointerReleased += OnPointerReleased;
            _hooked = true;

            controller.Enabled = false;
            Created = true;
        }

        private PhysicalGestureRecognizer NewRecognizer()
        {
            DetachRecognizer();
            var recognizer = new PhysicalGestureRecognizer();

            // Note: ManipulationTranslateInertia / ManipulationScaleInertia are NOT supported by
            // PhysicalGestureRecognizer - passing them throws ArgumentException "The parameter is
            // incorrect" (verified on Windows 11 26200; the docs list only Translate[Rails][X,Y],
            // Scale, Rotate, Tap, Hold and MultipleFingerPanning as the supported subset).
            recognizer.GestureSettings =
                GestureSettings.ManipulationTranslateX |
                GestureSettings.ManipulationTranslateY |
                GestureSettings.ManipulationTranslateRailsX |
                GestureSettings.ManipulationTranslateRailsY |
                GestureSettings.ManipulationScale;

            try
            {
                // Only 3- and 4-finger manipulations are routed to us; restrict the recognizer to
                // that contact range so it does not wait for a different finger count.
                recognizer.TranslationMinContactCount = 3;
                recognizer.TranslationMaxContactCount = 4;
            }
            catch (Exception ex)
            {
                Log.Ex("TouchpadGestures.RecognizerConfig", ex);
            }

            recognizer.ManipulationStarted += OnManipulationStarted;
            recognizer.ManipulationUpdated += OnManipulationUpdated;
            recognizer.ManipulationCompleted += OnManipulationCompleted;
            _recognizer = recognizer;
            _gestureContacts = 0;
            return recognizer;
        }

        private void DetachRecognizer()
        {
            var rec = _recognizer;
            _recognizer = null;
            if (rec == null) return;
            try
            {
                rec.ManipulationStarted -= OnManipulationStarted;
                rec.ManipulationUpdated -= OnManipulationUpdated;
                rec.ManipulationCompleted -= OnManipulationCompleted;
            }
            catch { }
        }

        public void SetActive(bool active)
        {
            if (_disposed || _controller == null) return;
            try
            {
                if (active)
                {
                    _controller.SupportedGestures =
                        TouchpadGlobalGestureKinds.ThreeFingerManipulations |
                        TouchpadGlobalGestureKinds.FourFingerManipulations |
                        TouchpadGlobalGestureKinds.ThreeFingerActions |
                        TouchpadGlobalGestureKinds.FourFingerActions;
                    _controller.Enabled = true;
                }
                else
                {
                    _controller.Enabled = false;
                    try { if (_recognizer?.IsActive == true) _recognizer.CompleteGesture(); } catch { }
                    _contacts.Clear();
                    _gestureContacts = 0;
                    ResetAccumulators();
                    NewRecognizer();
                }
            }
            catch (Exception ex)
            {
                Log.Ex("TouchpadGestures.Backend.SetActive", ex);
            }
        }

        // ---- controller pointer events -> PhysicalGestureRecognizer -------------------------

        private void OnPointerPressed(TouchpadGesturesController sender, PointerEventArgs args)
        {
            try
            {
                if (_disposed) return;
                PointerPoint pt = args.CurrentPoint;
                _lastPointerPos = ToVector(pt.Position);

                // A fresh recognizer per gesture avoids COMException 0x80400000 when a previous
                // gesture was left active (synthetic input, dropped release, etc.).
                PhysicalGestureRecognizer rec = _contacts.Count == 0 || _recognizer == null
                    ? NewRecognizer()
                    : _recognizer;
                _contacts.Add(pt.PointerId);
                rec.ProcessDownEvent(pt);
            }
            catch (Exception ex)
            {
                Log.Ex("TouchpadGestures.PointerPressed", ex);
                ResetGesture();
            }
        }

        private void OnPointerMoved(TouchpadGesturesController sender, PointerEventArgs args)
        {
            try
            {
                if (_disposed || _recognizer == null) return;
                PointerPoint pt = args.CurrentPoint;
                _lastPointerPos = ToVector(pt.Position);
                var points = args.GetIntermediatePoints();
                if (points != null && points.Count > 0)
                    _recognizer.ProcessMoveEvents(points);
                else
                    _recognizer.ProcessMoveEvents(new List<PointerPoint> { pt });
            }
            catch (Exception ex)
            {
                Log.Ex("TouchpadGestures.PointerMoved", ex);
                ResetGesture();
            }
        }

        private void OnPointerReleased(TouchpadGesturesController sender, PointerEventArgs args)
        {
            try
            {
                if (_disposed) return;
                PointerPoint pt = args.CurrentPoint;
                _lastPointerPos = ToVector(pt.Position);
                var rec = _recognizer;
                if (rec != null) rec.ProcessUpEvent(pt);
                _contacts.Remove(pt.PointerId);
                if (_contacts.Count == 0)
                {
                    try { if (rec?.IsActive == true) rec.CompleteGesture(); } catch { }
                    NewRecognizer();
                }
            }
            catch (Exception ex)
            {
                Log.Ex("TouchpadGestures.PointerReleased", ex);
                ResetGesture();
            }
        }

        private void ResetGesture()
        {
            _contacts.Clear();
            _gestureContacts = 0;
            ResetAccumulators();
            try { if (_recognizer?.IsActive == true) _recognizer.CompleteGesture(); } catch { }
            NewRecognizer();
        }

        // ---- global actions (stationary fingers: taps / presses) ----------------------------

        private void OnGlobalActionPerformed(TouchpadGesturesController sender, TouchpadGlobalActionEventArgs args)
        {
            try
            {
                if (_disposed) return;
                TouchpadGlobalAction action = args.Action;
                int fingers = action switch
                {
                    TouchpadGlobalAction.ThreeFingerTap => 3,
                    TouchpadGlobalAction.FourFingerTap => 4,
                    _ => 0,
                };
                if (fingers == 0)
                {
                    // Press/Release actions are not used for gestures; log only in debug mode.
                    TouchpadDebug.Write($"global action ignored: {action}");
                    return;
                }
                TouchpadDebug.Write($"global action: {action} -> Tap({fingers})");
                TapDone?.Invoke(fingers);
            }
            catch (Exception ex) { Log.Ex("TouchpadGestures.GlobalAction", ex); }
        }

        // ---- recognizer manipulation events -------------------------------------------------

        private void OnManipulationStarted(PhysicalGestureRecognizer sender, ManipulationStartedEventArgs args)
        {
            try
            {
                if (_disposed) return;
                ResetAccumulators();
                _gestureContacts = args.ContactCount > 0 ? (int)args.ContactCount : _contacts.Count;
            }
            catch (Exception ex) { Log.Ex("TouchpadGestures.Started", ex); }
        }

        private void OnManipulationUpdated(PhysicalGestureRecognizer sender, ManipulationUpdatedEventArgs args)
        {
            try
            {
                if (_disposed) return;

                int contacts = (int)args.ContactCount;
                if (contacts <= 0) contacts = (int)args.CurrentContactCount;
                if (contacts <= 0) contacts = _gestureContacts > 0 ? _gestureContacts : _contacts.Count;
                if (contacts > _gestureContacts) _gestureContacts = contacts;

                ManipulationDelta delta = args.Delta;
                Vector2 trans = ToVector(delta.Translation);
                float scale = ResolveDeltaScale(delta);
                bool scaleMeaningful = ScaleMeaningful(delta.Scale);

                _accTranslation += trans;
                if (float.IsFinite(delta.Expansion)) _accExpansion += delta.Expansion;
                if (scaleMeaningful)
                {
                    _accScaleProduct *= delta.Scale;
                    _accScaleMeaningful = true;
                }

                // 4-finger gestures are decided once, on completion (threshold swipe / pinch).
                if (contacts >= 4) return;

                // 3 fingers: the controller claims the manipulation so the shell does not also
                // open its Task View / desktop gesture, but horizontal switching is driven by
                // TouchpadRawInput. Only a pinch changes the scale here, so 3-finger pinch zooms.
                if (MathF.Abs(scale - 1f) > 0.0005f)
                    ZoomDelta?.Invoke(_lastPointerPos, scale);
            }
            catch (Exception ex) { Log.Ex("TouchpadGestures.Updated", ex); }
        }

        private void OnManipulationCompleted(PhysicalGestureRecognizer sender, ManipulationCompletedEventArgs args)
        {
            try
            {
                if (_disposed) return;

                int contacts = (int)args.ContactCount;
                if (contacts <= 0) contacts = (int)args.CurrentContactCount;
                if (contacts <= 0) contacts = _gestureContacts > 0 ? _gestureContacts : _contacts.Count;

                ManipulationDelta cum = args.Cumulative;
                Vector2 trans = ToVector(cum.Translation);
                if (trans.LengthSquared() < 1e-6f) trans = _accTranslation;

                float scale = 1f;
                if (ScaleMeaningful(cum.Scale)) scale = cum.Scale;
                else if (_accScaleMeaningful) scale = _accScaleProduct;
                else if (float.IsFinite(cum.Expansion) && MathF.Abs(cum.Expansion) > 0.01f) scale = 1f + cum.Expansion / NominalPinchSpan;
                else if (MathF.Abs(_accExpansion) > 0.01f) scale = 1f + _accExpansion / NominalPinchSpan;
                if (!float.IsFinite(scale) || scale <= 0f) scale = 1f;

                float transLen = trans.Length();
                TouchpadDebug.Write(
                    $"completed contacts={contacts} trans=({trans.X:0.#},{trans.Y:0.#}) len={transLen:0.#} " +
                    $"scale={scale:0.###} rawScale={cum.Scale:0.###} exp={cum.Expansion:0.#}");

                if (contacts >= 4)
                {
                    bool swipeHit = transLen >= SwipeThreshold;
                    bool pinchInHit = scale <= PinchInThreshold;
                    bool pinchOutHit = scale >= PinchOutThreshold;

                    if (swipeHit || pinchInHit || pinchOutHit)
                    {
                        // Dominance: compare how far past threshold each candidate is. Scale is
                        // compared in log space so pinch-in and pinch-out are symmetric.
                        float swipeScore = swipeHit ? transLen / SwipeThreshold : 0f;
                        float pinchScore = 0f;
                        if (pinchInHit) pinchScore = MathF.Log(PinchInThreshold / scale) / MathF.Abs(MathF.Log(PinchInThreshold));
                        else if (pinchOutHit) pinchScore = MathF.Log(scale / PinchOutThreshold) / MathF.Log(PinchOutThreshold);

                        if (swipeHit && swipeScore >= pinchScore)
                        {
                            NavKey dir = MathF.Abs(trans.X) >= MathF.Abs(trans.Y)
                                ? (trans.X < 0f ? NavKey.Left : NavKey.Right)
                                : (trans.Y < 0f ? NavKey.Up : NavKey.Down);
                            TouchpadDebug.Write($"swipe {dir} (swipeScore={swipeScore:0.##} pinchScore={pinchScore:0.##})");
                            SwipeDone?.Invoke(dir);
                        }
                        else if (pinchInHit)
                        {
                            TouchpadDebug.Write($"pinch in (scale={scale:0.###})");
                            PinchInDone?.Invoke();
                        }
                        else if (pinchOutHit)
                        {
                            TouchpadDebug.Write($"pinch out (scale={scale:0.###})");
                            PinchOutDone?.Invoke();
                        }
                    }
                }

                ResetAccumulators();
            }
            catch (Exception ex) { Log.Ex("TouchpadGestures.Completed", ex); }
        }

        private void ResetAccumulators()
        {
            _accTranslation = Vector2.Zero;
            _accExpansion = 0f;
            _accScaleProduct = 1f;
            _accScaleMeaningful = false;
            _gestureContacts = 0;
        }

        // ---- helpers ------------------------------------------------------------------------

        private static Vector2 ToVector(Windows.Foundation.Point p)
        {
            float x = (float)p.X;
            float y = (float)p.Y;
            return float.IsFinite(x) && float.IsFinite(y) ? new Vector2(x, y) : Vector2.Zero;
        }

        /// <summary>True when a recognizer Scale value is a plausible multiplicative ratio.</summary>
        private static bool ScaleMeaningful(float s) =>
            float.IsFinite(s) && s > 0.05f && s < 20f && MathF.Abs(s - 1f) > 0.0005f;

        /// <summary>
        /// Per-event zoom factor. Prefers Delta.Scale; if the recognizer leaves Scale at 1.0 and
        /// only reports Delta.Expansion (additive change in finger separation, physical units),
        /// converts that to a multiplicative factor against NominalPinchSpan.
        /// </summary>
        private static float ResolveDeltaScale(ManipulationDelta delta)
        {
            if (ScaleMeaningful(delta.Scale)) return delta.Scale;
            float e = delta.Expansion;
            if (float.IsFinite(e) && MathF.Abs(e) > 0.01f)
                return MathF.Max(0.05f, 1f + e / NominalPinchSpan);
            return 1f;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                if (_controller != null)
                {
                    _controller.Enabled = false;
                    if (_hooked)
                    {
                        _controller.GlobalActionPerformed -= OnGlobalActionPerformed;
                        _controller.PointerPressed -= OnPointerPressed;
                        _controller.PointerMoved -= OnPointerMoved;
                        _controller.PointerReleased -= OnPointerReleased;
                        _hooked = false;
                    }
                }
                try { if (_recognizer?.IsActive == true) _recognizer.CompleteGesture(); } catch { }
                DetachRecognizer();
            }
            catch (Exception ex) { Log.Ex("TouchpadGestures.Backend.Dispose", ex); }
        }
    }
}
