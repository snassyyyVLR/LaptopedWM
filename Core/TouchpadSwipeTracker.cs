namespace LaptopedWM.Core;

/// <summary>What a touchpad frame asks the host app to do.</summary>
internal enum TouchpadActionKind
{
    /// <summary>First sideways crossing: open the app switcher (<c>Back == true</c> = previous window, false = next).</summary>
    SwitchApps,

    /// <summary>Another step of sideways travel while switching (<c>Back == true</c> = previous).</summary>
    Step,

    /// <summary>All fingers lifted while switching: activate the selected window.</summary>
    Commit,

    /// <summary>A fourth finger appeared while switching: close the switcher without switching.</summary>
    Cancel,

    /// <summary>Three-finger swipe up (only emitted when the desktop swipe is allowed).</summary>
    SwipeUp,

    /// <summary>Three-finger swipe down (only emitted when the desktop swipe is allowed).</summary>
    SwipeDown,

    /// <summary>Four-finger swipe up (centroid crossed the threshold).</summary>
    FourSwipeUp,

    /// <summary>Four-finger swipe down.</summary>
    FourSwipeDown,

    /// <summary>Four-finger swipe left.</summary>
    FourSwipeLeft,

    /// <summary>Four-finger swipe right.</summary>
    FourSwipeRight,

    /// <summary>Four fingers touched down and lifted without travelling.</summary>
    FourTap,
}

/// <summary>A gesture action with its direction flag (meaningful for <see cref="TouchpadActionKind.SwitchApps"/> and <see cref="TouchpadActionKind.Step"/>).</summary>
internal readonly record struct TouchpadAction(TouchpadActionKind Kind, bool Back = false)
{
    public static TouchpadAction SwitchApps(bool back) => new(TouchpadActionKind.SwitchApps, back);
    public static TouchpadAction Step(bool back) => new(TouchpadActionKind.Step, back);
    public static TouchpadAction Commit => new(TouchpadActionKind.Commit);
    public static TouchpadAction Cancel => new(TouchpadActionKind.Cancel);
    public static TouchpadAction SwipeUp => new(TouchpadActionKind.SwipeUp);
    public static TouchpadAction SwipeDown => new(TouchpadActionKind.SwipeDown);
    public static TouchpadAction FourSwipeUp => new(TouchpadActionKind.FourSwipeUp);
    public static TouchpadAction FourSwipeDown => new(TouchpadActionKind.FourSwipeDown);
    public static TouchpadAction FourSwipeLeft => new(TouchpadActionKind.FourSwipeLeft);
    public static TouchpadAction FourSwipeRight => new(TouchpadActionKind.FourSwipeRight);
    public static TouchpadAction FourTap => new(TouchpadActionKind.FourTap);
}

/// <summary>
/// Which three-finger gestures Windows' Precision Touchpad setting still leaves to us, derived from
/// <c>HKCU\Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad\ThreeFingerSlideEnabled</c>.
/// </summary>
internal readonly record struct TouchpadAllow
{
    public bool AllowSwitch { get; }
    public bool AllowDesktop { get; }

    public TouchpadAllow(bool allowSwitch, bool allowDesktop)
    {
        AllowSwitch = allowSwitch;
        AllowDesktop = allowDesktop;
    }

    /// <summary>Neither gesture is ours (Windows runs its own custom/off gesture set).</summary>
    public static TouchpadAllow None => default;

    /// <summary>Both gestures are ours (setting missing or 1).</summary>
    public static TouchpadAllow All => new(true, true);

    /// <summary>
    /// Windows setting semantics for <c>ThreeFingerSlideEnabled</c>:
    /// <list type="bullet">
    /// <item><description>missing or 1: "Switch apps and show desktop" (the default) — both gestures are ours.</description></item>
    /// <item><description>2: "Switch desktops and show desktop" — horizontal swipes stay Windows' (do NOT claim them); vertical down is still ours.</description></item>
    /// <item><description>0, 3 or any other value: custom/off — claim neither.</description></item>
    /// </list>
    /// </summary>
    public static TouchpadAllow FromSlideSetting(int? value) =>
        value switch
        {
            null => new TouchpadAllow(true, true),
            1 => new TouchpadAllow(true, true),
            2 => new TouchpadAllow(false, true),
            _ => new TouchpadAllow(false, false),
        };
}

/// <summary>
/// Pure state machine that recognizes three-finger touchpad swipes from frames of touching contacts
/// normalized to 0..1 of the pad. Ported from WinRust's <c>gesture.rs</c> (<c>Tracker</c>), with
/// vertical output adapted to our app (WinRust only emitted swipe-down as "show desktop"; here both
/// vertical directions are emitted, gated by <see cref="TouchpadAllow.AllowDesktop"/>).
///
/// Rules (kept identical to WinRust for horizontal swipes):
/// <list type="bullet">
/// <item><description>Four or more fingers are Windows' own (desktops, Task View): ignore until all fingers lift.</description></item>
/// <item><description>Two-finger contact (scrolling) is ignored.</description></item>
/// <item><description>One-frame contact blips mid-gesture (finger lifted/landed for a frame) keep the original start point.</description></item>
/// <item><description>While switching, a fourth finger cancels; vertical motion is ignored once switching has begun.</description></item>
/// <item><description>Horizontal crossing threshold is 0.12 of the pad; each further step is 0.15 of the pad measured from where the previous step fired.</description></item>
/// </list>
///
/// A single instance can be reused across gestures: after <see cref="TouchpadActionKind.Commit"/>,
/// <see cref="TouchpadActionKind.Cancel"/>, a vertical swipe or an ignored/settled horizontal swipe, the
/// next all-lifted frame returns the machine to Idle.
/// </summary>
internal sealed class TouchpadSwipeTracker
{
    /// <summary>Travel (in pad widths/heights) needed before a swipe is recognized.</summary>
    public const float SwipeThreshold = 0.12f;

    /// <summary>Additional sideways travel (in pad widths) needed for each further card while switching.</summary>
    public const float StepThreshold = 0.15f;

    /// <summary>Travel in pad widths/heights before a four-finger swipe is recognized.</summary>
    public const float FourSwipeThreshold = 0.12f;

    /// <summary>Maximum centroid travel for a stationary four-finger contact to count as a tap.</summary>
    public const float FourTapMaxTravel = 0.04f;

    private enum StateKind : byte
    {
        Idle,
        /// <summary>Three fingers down with centroid at (<see cref="_a"/>, <see cref="_b"/>); no direction yet.</summary>
        Armed,
        /// <summary>Switching apps; <see cref="_a"/> is the x where the last card was selected.</summary>
        Switching,
        /// <summary>The three-finger gesture is decided (or is not ours): nothing more until every finger is lifted.</summary>
        Done,
        /// <summary>Four fingers down with centroid at (<see cref="_a"/>, <see cref="_b"/>); watching for a swipe.</summary>
        FourArmed,
        /// <summary>Four-finger swipe already emitted; wait for every finger to lift.</summary>
        FourDone,
    }

    private StateKind _kind = StateKind.Idle;
    private float _a;
    private float _b;
    private float _fourLastX;
    private float _fourLastY;

    /// <summary>Convenience forwarder for <see cref="TouchpadAllow.FromSlideSetting"/>.</summary>
    public static TouchpadAllow FromSlideSetting(int? value) => TouchpadAllow.FromSlideSetting(value);

    /// <summary>
    /// Feeds one frame of touching contact points (normalized 0..1 of the pad; non-touching contacts
    /// must already be excluded) and returns the action to perform, or null.
    /// </summary>
    public TouchpadAction? Frame(IReadOnlyList<(float X, float Y)> points, TouchpadAllow allow)
    {
        int n = points.Count;

        // Four-finger modes own the gesture until every finger has lifted. A lift passes through
        // 3/2/1 contacts on the way to 0, so those intermediate frames must not arm a new
        // three-finger gesture or emit anything.
        if (_kind is StateKind.FourArmed or StateKind.FourDone)
        {
            if (n == 0)
            {
                if (_kind == StateKind.FourArmed)
                {
                    float travel = MathF.Sqrt(
                        (_fourLastX - _a) * (_fourLastX - _a) +
                        (_fourLastY - _b) * (_fourLastY - _b));
                    _kind = StateKind.Idle;
                    if (travel <= FourTapMaxTravel) return TouchpadAction.FourTap;
                    return null;
                }
                _kind = StateKind.Idle;
                return null;
            }

            if (n < 4) return null;

            if (n > 4)
            {
                _kind = StateKind.FourDone;
                return null;
            }

            if (_kind == StateKind.FourArmed)
            {
                (float x, float y) = Centroid(points);
                _fourLastX = x;
                _fourLastY = y;
                float dx = x - _a;
                float dy = y - _b;
                if (MathF.Abs(dx) >= FourSwipeThreshold || MathF.Abs(dy) >= FourSwipeThreshold)
                {
                    _kind = StateKind.FourDone;
                    if (MathF.Abs(dx) >= MathF.Abs(dy))
                        return dx < 0f ? TouchpadAction.FourSwipeLeft : TouchpadAction.FourSwipeRight;
                    return dy < 0f ? TouchpadAction.FourSwipeUp : TouchpadAction.FourSwipeDown;
                }
            }
            return null;
        }

        // All fingers lifted while switching: commit the selection.
        if (_kind == StateKind.Switching && n == 0)
        {
            _kind = StateKind.Idle;
            return TouchpadAction.Commit;
        }

        if (n == 0)
        {
            _kind = StateKind.Idle;
            return null;
        }

        // Four or more fingers: a fourth finger landing right after three (fingers rarely touch
        // down simultaneously) still starts the four-finger gesture; a fourth finger appearing
        // mid three-finger swipe cancels the switch.
        if (n > 3)
        {
            if (_kind == StateKind.Switching)
            {
                _kind = StateKind.Done;
                return TouchpadAction.Cancel;
            }
            if ((_kind == StateKind.Idle || _kind == StateKind.Armed) && n == 4)
            {
                (float x, float y) = Centroid(points);
                _kind = StateKind.FourArmed;
                _a = x;
                _b = y;
                _fourLastX = x;
                _fourLastY = y;
                return null;
            }
            _kind = StateKind.Done;
            return null;
        }

        switch (_kind)
        {
            case StateKind.Idle when n == 3:
            {
                (float x, float y) = Centroid(points);
                _kind = StateKind.Armed;
                _a = x;
                _b = y;
                return null;
            }

            case StateKind.Armed when n == 3:
            {
                (float x, float y) = Centroid(points);
                float dx = x - _a;
                float dy = y - _b;

                if (MathF.Abs(dy) >= SwipeThreshold && MathF.Abs(dy) > MathF.Abs(dx))
                {
                    _kind = StateKind.Done;
                    if (allow.AllowDesktop)
                        return dy > 0f ? TouchpadAction.SwipeDown : TouchpadAction.SwipeUp;
                    return null;
                }

                if (MathF.Abs(dx) >= SwipeThreshold && MathF.Abs(dx) > MathF.Abs(dy))
                {
                    if (!allow.AllowSwitch)
                    {
                        _kind = StateKind.Done;
                        return null;
                    }

                    _kind = StateKind.Switching;
                    _a = x;
                    return TouchpadAction.SwitchApps(back: dx < 0f);
                }

                return null;
            }

            case StateKind.Switching when n == 3:
            {
                float dx = Centroid(points).X - _a;
                if (MathF.Abs(dx) >= StepThreshold)
                {
                    // One card per step, from where the last one was picked: going back and forth
                    // stays where the fingers are.
                    _a += StepThreshold * MathF.Sign(dx);
                    return TouchpadAction.Step(back: dx < 0f);
                }
                return null;
            }

            default:
                // A finger lifted or landed for a frame (the pad reports such blips mid-swipe):
                // keep the start point. Done ignores everything until all fingers lift (handled above).
                return null;
        }
    }

    private static (float X, float Y) Centroid(IReadOnlyList<(float X, float Y)> points)
    {
        float sx = 0f, sy = 0f;
        for (int i = 0; i < points.Count; i++)
        {
            sx += points[i].X;
            sy += points[i].Y;
        }
        float inv = 1f / points.Count;
        return (sx * inv, sy * inv);
    }
}
