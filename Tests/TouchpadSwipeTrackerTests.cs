using LaptopedWM.Core;
using Xunit;

namespace LaptopedWM.Tests;

public class TouchpadSwipeTrackerTests
{
    private static (float X, float Y)[] Three(float x, float y) =>
        new[] { (x - 0.1f, y), (x, y + 0.02f), (x + 0.1f, y) };

    private static List<TouchpadAction> Swipe(TouchpadSwipeTracker tracker, (float X, float Y) to,
        TouchpadAllow allow)
    {
        var actions = new List<TouchpadAction>();
        for (int i = 0; i <= 10; i++)
        {
            float f = i / 10f;
            var a = tracker.Frame(Three(0.5f + to.X * f, 0.4f + to.Y * f), allow);
            if (a is { } act) actions.Add(act);
        }
        var tail = tracker.Frame(Array.Empty<(float, float)>(), allow);
        if (tail is { } end) actions.Add(end);
        return actions;
    }

    [Fact]
    public void SidewaysSwipeOpensStepsAndCommits()
    {
        var tracker = new TouchpadSwipeTracker();
        var actions = Swipe(tracker, (0.35f, 0f), TouchpadAllow.All);

        Assert.Equal(new[]
        {
            TouchpadAction.SwitchApps(back: false),
            TouchpadAction.Step(back: false),
            TouchpadAction.Commit,
        }, actions);
    }

    [Fact]
    public void BackwardSwipeIsBack()
    {
        var tracker = new TouchpadSwipeTracker();
        var actions = Swipe(tracker, (-0.15f, 0f), TouchpadAllow.All);

        Assert.Equal(new[]
        {
            TouchpadAction.SwitchApps(back: true),
            TouchpadAction.Commit,
        }, actions);
    }

    [Fact]
    public void MovingBackWhileSwitchingStepsBack()
    {
        var tracker = new TouchpadSwipeTracker();
        Assert.Null(tracker.Frame(Three(0.5f, 0.4f), TouchpadAllow.All));
        Assert.Equal(TouchpadAction.SwitchApps(false), tracker.Frame(Three(0.65f, 0.4f), TouchpadAllow.All));
        Assert.Equal(TouchpadAction.Step(false), tracker.Frame(Three(0.81f, 0.4f), TouchpadAllow.All));
        Assert.Null(tracker.Frame(Three(0.74f, 0.4f), TouchpadAllow.All));
        Assert.Equal(TouchpadAction.Step(true), tracker.Frame(Three(0.64f, 0.4f), TouchpadAllow.All));
        Assert.Null(tracker.Frame(new[] { (0.6f, 0.4f) }, TouchpadAllow.All));
        Assert.Equal(TouchpadAction.Commit, tracker.Frame(Array.Empty<(float, float)>(), TouchpadAllow.All));
    }

    [Fact]
    public void FourthFingerCancelsWhileSwitching()
    {
        var tracker = new TouchpadSwipeTracker();
        tracker.Frame(Three(0.5f, 0.4f), TouchpadAllow.All);
        Assert.Equal(TouchpadAction.SwitchApps(false), tracker.Frame(Three(0.7f, 0.4f), TouchpadAllow.All));
        Assert.Equal(TouchpadAction.Cancel, tracker.Frame(
            new[] { (0.1f, 0.4f), (0.3f, 0.4f), (0.5f, 0.4f), (0.7f, 0.4f) }, TouchpadAllow.All));
        Assert.Null(tracker.Frame(Array.Empty<(float, float)>(), TouchpadAllow.All));
    }

    [Fact]
    public void TwoFingerScrollIsIgnored()
    {
        var tracker = new TouchpadSwipeTracker();
        for (int i = 0; i < 10; i++)
        {
            float y = 0.3f + i * 0.05f;
            Assert.Null(tracker.Frame(new[] { (0.4f, y), (0.6f, y) }, TouchpadAllow.All));
        }
    }

    [Fact]
    public void FourFingerSwipeReportsDirectionOnceAndWaitsForLift()
    {
        var tracker = new TouchpadSwipeTracker();
        TouchpadAction?[] frame = new TouchpadAction?[12];
        for (int i = 0; i < 12; i++)
        {
            float y = 0.4f - i * 0.02f;
            frame[i] = tracker.Frame(new[] { (0.2f, y), (0.4f, y), (0.6f, y), (0.8f, y) }, TouchpadAllow.All);
        }

        Assert.Contains(TouchpadAction.FourSwipeUp, frame);
        Assert.Equal(1, frame.Count(a => a is { Kind: TouchpadActionKind.FourSwipeUp }));
        Assert.Null(tracker.Frame(new[] { (0.2f, 0.2f), (0.4f, 0.2f), (0.6f, 0.2f) }, TouchpadAllow.All));
        Assert.Null(tracker.Frame(Array.Empty<(float, float)>(), TouchpadAllow.All));
        Assert.Null(tracker.Frame(new[] { (0.2f, 0.4f), (0.4f, 0.4f), (0.6f, 0.4f), (0.8f, 0.4f) }, TouchpadAllow.All));
    }

    [Fact]
    public void FourFingerSwipeWorksWhenTheFourthFingerLandsAfterThree()
    {
        var tracker = new TouchpadSwipeTracker();
        // Staggered placement: three fingers touch down first, then the fourth arrives before
        // any real motion — the gesture must still be treated as a four-finger swipe.
        Assert.Null(tracker.Frame(Three(0.5f, 0.4f), TouchpadAllow.All));
        Assert.Null(tracker.Frame(new[] { (0.2f, 0.4f), (0.4f, 0.4f), (0.6f, 0.4f), (0.8f, 0.4f) }, TouchpadAllow.All));
        TouchpadAction? swiped = null;
        for (int i = 1; i <= 10 && swiped == null; i++)
        {
            float x = 0.5f - 0.03f * i;
            swiped = tracker.Frame(
                new[] { (x - 0.3f, 0.4f), (x - 0.1f, 0.4f), (x + 0.1f, 0.4f), (x + 0.3f, 0.4f) },
                TouchpadAllow.All);
        }
        Assert.Equal(TouchpadAction.FourSwipeLeft, swiped);
    }

    [Fact]
    public void FourFingerSwipeDirectionsAndTap()
    {
        var left = new TouchpadSwipeTracker();
        Assert.Contains(TouchpadAction.FourSwipeLeft, SwipeFour(left, -0.3f, 0f));
        var right = new TouchpadSwipeTracker();
        Assert.Contains(TouchpadAction.FourSwipeRight, SwipeFour(right, 0.3f, 0f));
        var down = new TouchpadSwipeTracker();
        Assert.Contains(TouchpadAction.FourSwipeDown, SwipeFour(down, 0f, 0.3f));

        var tap = new TouchpadSwipeTracker();
        Assert.Null(tap.Frame(new[] { (0.2f, 0.4f), (0.4f, 0.4f), (0.6f, 0.4f), (0.8f, 0.4f) }, TouchpadAllow.All));
        var end = tap.Frame(Array.Empty<(float, float)>(), TouchpadAllow.All);
        Assert.Equal(TouchpadAction.FourTap, end);
    }

    private static List<TouchpadAction> SwipeFour(TouchpadSwipeTracker tracker, float dx, float dy)
    {
        var actions = new List<TouchpadAction>();
        for (int i = 0; i <= 10; i++)
        {
            float f = i / 10f;
            float x = 0.5f + dx * f;
            float y = 0.4f + dy * f;
            var a = tracker.Frame(new[] { (x - 0.3f, y), (x - 0.1f, y), (x + 0.1f, y), (x + 0.3f, y) }, TouchpadAllow.All);
            if (a is { } act) actions.Add(act);
        }
        return actions;
    }

    [Fact]
    public void OneFrameContactBlipKeepsTheStartPoint()
    {
        var tracker = new TouchpadSwipeTracker();
        tracker.Frame(Three(0.5f, 0.3f), TouchpadAllow.All);
        tracker.Frame(new[] { (0.4f, 0.35f), (0.5f, 0.35f) }, TouchpadAllow.All);
        Assert.Equal(TouchpadAction.SwipeDown, tracker.Frame(Three(0.5f, 0.5f), TouchpadAllow.All));
    }

    [Theory]
    [InlineData(null, true, true)]
    [InlineData(1, true, true)]
    [InlineData(2, false, true)]
    [InlineData(0, false, false)]
    [InlineData(3, false, false)]
    [InlineData(99, false, false)]
    public void SlideSettingDecidesOwnership(int? value, bool switchApps, bool desktop)
    {
        var allow = TouchpadAllow.FromSlideSetting(value);
        Assert.Equal(switchApps, allow.AllowSwitch);
        Assert.Equal(desktop, allow.AllowDesktop);
    }

    [Fact]
    public void DisabledSettingIgnoresHorizontalAndVertical()
    {
        var tracker = new TouchpadSwipeTracker();
        Assert.Empty(Swipe(tracker, (0.4f, 0f), TouchpadAllow.None));
        Assert.Empty(Swipe(tracker, (0f, 0.4f), TouchpadAllow.None));
    }

    [Fact]
    public void VerticalSwipesRespectDesktopAllowance()
    {
        var up = new TouchpadSwipeTracker();
        Assert.Equal(new[] { TouchpadAction.SwipeUp },
            Swipe(up, (0f, -0.4f), TouchpadAllow.All));
        Assert.Empty(Swipe(up, (0f, -0.4f), TouchpadAllow.None));

        var down = new TouchpadSwipeTracker();
        Assert.Equal(new[] { TouchpadAction.SwipeDown },
            Swipe(down, (0f, 0.4f), new TouchpadAllow(allowSwitch: false, allowDesktop: true)));
    }
}
