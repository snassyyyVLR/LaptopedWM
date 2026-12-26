using System.Drawing;
using LaptopedWM.Core;
using Xunit;

namespace LaptopedWM.Tests;

public class MonitorGeometryTests
{
    private static readonly Rectangle Primary = new(0, 0, 1920, 1080);
    private static readonly Rectangle LeftOfPrimary = new(-1920, 0, 1920, 1080);
    private static readonly Rectangle Above = new(0, -1200, 1600, 1200);
    private static readonly Rectangle RightStaggered = new(1920, 300, 2560, 1440);

    [Fact]
    public void PickMonitor_PrefersTheMonitorWithTheLargestWindowIntersection()
    {
        // A window fully on the left monitor must pick the left monitor, not the primary.
        var monitors = new[] { Primary, LeftOfPrimary };
        Rectangle picked = MonitorGeometry.PickMonitor(
            monitors, new Rectangle(-1500, 300, 800, 600), new Point(100, 100), Primary);
        Assert.Equal(LeftOfPrimary, picked);
    }

    [Fact]
    public void PickMonitor_SplitWindowPicksTheMonitorWithMoreArea()
    {
        var monitors = new[] { Primary, RightStaggered };
        Rectangle picked = MonitorGeometry.PickMonitor(
            monitors, new Rectangle(1600, 200, 400, 500), new Point(0, 0), Primary);
        Assert.Equal(Primary, picked);
    }

    [Fact]
    public void PickMonitor_NoWindow_UsesTheMonitorContainingTheCursor()
    {
        var monitors = new[] { Primary, LeftOfPrimary, Above };
        Assert.Equal(LeftOfPrimary, MonitorGeometry.PickMonitor(monitors, null, new Point(-900, 400), Primary));
        Assert.Equal(Above, MonitorGeometry.PickMonitor(monitors, null, new Point(600, -800), Primary));
        Assert.Equal(Primary, MonitorGeometry.PickMonitor(monitors, null, new Point(1800, 900), Primary));
    }

    [Fact]
    public void PickMonitor_StaggeredNegativeOrigin_MapsCorrectly()
    {
        var monitors = new[] { Primary, LeftOfPrimary, Above };
        // Off-monitor cursor falls back to the nearest monitor center (Above is closest to -100, -1200).
        Rectangle picked = MonitorGeometry.PickMonitor(monitors, null, new Point(-100, -1200), Primary);
        Assert.Equal(Above, picked);
    }

    [Fact]
    public void PickMonitor_EmptyList_ReturnsFallback()
    {
        var fallback = new Rectangle(5, 6, 700, 500);
        Assert.Equal(fallback, MonitorGeometry.PickMonitor(Array.Empty<Rectangle>(), null, new Point(0, 0), fallback));
    }

    [Fact]
    public void SafeAreaInsets_UsesOnlyTheOverlayMonitorTaskbar()
    {
        var monitorAbove = new Rectangle(0, -1080, 1920, 1080);
        var workAbove = new Rectangle(0, -1080, 1920, 1040); // 40px taskbar at the bottom of that monitor
        Assert.Equal((0f, 40f), MonitorGeometry.SafeAreaInsets(monitorAbove, workAbove));

        var monitorBelow = new Rectangle(0, 1080, 1920, 1080);
        var workBelow = new Rectangle(0, 1080, 1920, 1040);
        Assert.Equal((0f, 40f), MonitorGeometry.SafeAreaInsets(monitorBelow, workBelow));

        var topTaskbar = new Rectangle(-1920, 0, 1920, 1080);
        var topWork = new Rectangle(-1920, 40, 1920, 1040);
        Assert.Equal((40f, 0f), MonitorGeometry.SafeAreaInsets(topTaskbar, topWork));

        Assert.Equal((0f, 0f), MonitorGeometry.SafeAreaInsets(Primary, Primary));
    }

    [Fact]
    public void RetainOverlayMonitorBounds_IgnoresDpiSuggestedRectOnAnotherMonitor()
    {
        // Laptop primary at 125% (1920x1080 physical) with a 100% external monitor to the right.
        // After ShowCanvas moves the overlay to the external monitor, WinForms handles
        // WM_DPICHANGED by adopting the suggested rect scaled for the new DPI, which can land on
        // the laptop; the overlay must keep the monitor bounds chosen for this open.
        var external = new Rectangle(1920, 0, 2560, 1440);
        var suggestedOnLaptop = new Rectangle(1536, 0, 2048, 1152);
        Assert.Equal(external, MonitorGeometry.RetainOverlayMonitorBounds(external, suggestedOnLaptop));
    }

    [Fact]
    public void RetainOverlayMonitorBounds_NoChosenMonitor_KeepsSuggestedBounds()
    {
        var suggested = new Rectangle(10, 20, 300, 200);
        Assert.Equal(suggested, MonitorGeometry.RetainOverlayMonitorBounds(Rectangle.Empty, suggested));
    }

    [Fact]
    public void PanelSlide_StartsAtAndRestsAgainstTheWorkingAreaRightEdge()
    {
        var work = new Rectangle(1920, 0, 1920, 1040);
        var (start, target) = MonitorGeometry.PanelSlide(work, 348);
        Assert.Equal(3840, start);
        Assert.Equal(3840 - 348, target);

        var negative = new Rectangle(-1920, 40, 1920, 1040);
        var (nStart, nTarget) = MonitorGeometry.PanelSlide(negative, 348);
        Assert.Equal(0, nStart);
        Assert.Equal(-348, nTarget);
    }

    [Fact]
    public void WindowCenterInClient_HandlesNegativeClientOrigins()
    {
        var window = new Rectangle(-1000, 100, 800, 600);
        var origin = new Point(-1920, 0);
        var (x, y) = MonitorGeometry.WindowCenterInClient(window, origin);
        Assert.Equal((-1000 - -1920) + 400f, x);
        Assert.Equal(100 + 300f, y);
    }
}
