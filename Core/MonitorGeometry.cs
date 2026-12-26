using System.Drawing;

namespace LaptopedWM.Core;

/// <summary>Pure monitor-geometry helpers so multi-monitor behavior can be unit-tested with
/// synthetic monitor rectangles (no second physical display required).</summary>
internal static class MonitorGeometry
{
    /// <summary>Top/bottom insets covered by a taskbar on the monitor the overlay is on.</summary>
    public static (float Top, float Bottom) SafeAreaInsets(Rectangle monitor, Rectangle workArea)
    {
        float top = Math.Max(0f, workArea.Top - monitor.Top);
        float bottom = Math.Max(0f, monitor.Bottom - workArea.Bottom);
        return (top, bottom);
    }

    /// <summary>Picks the monitor for the overlay: the monitor with the largest intersection with
    /// the foreground window, otherwise the monitor containing the cursor, otherwise the nearest
    /// monitor by center distance, and finally the supplied fallback.</summary>
    public static Rectangle PickMonitor(IReadOnlyList<Rectangle> monitors, Rectangle? window,
        Point cursor, Rectangle fallback)
    {
        if (monitors.Count == 0) return fallback;

        if (window is Rectangle wr && wr.Width > 0 && wr.Height > 0)
        {
            Rectangle best = Rectangle.Empty;
            long bestArea = 0;
            foreach (var m in monitors)
            {
                Rectangle hit = Rectangle.Intersect(m, wr);
                long area = (long)hit.Width * hit.Height;
                if (area > bestArea) { bestArea = area; best = m; }
            }
            if (bestArea > 0) return best;
            return NearestByCenter(monitors, Center(wr));
        }

        foreach (var m in monitors)
            if (m.Contains(cursor)) return m;
        return NearestByCenter(monitors, cursor);
    }

    private static PointF Center(Rectangle r) =>
        new(r.Left + r.Width * 0.5f, r.Top + r.Height * 0.5f);

    private static Rectangle NearestByCenter(IReadOnlyList<Rectangle> monitors, Point p) =>
        NearestByCenter(monitors, new PointF(p.X, p.Y));

    private static Rectangle NearestByCenter(IReadOnlyList<Rectangle> monitors, PointF p)
    {
        Rectangle best = monitors[0];
        double bestD = double.MaxValue;
        foreach (var m in monitors)
        {
            float cx = m.Left + m.Width * 0.5f;
            float cy = m.Top + m.Height * 0.5f;
            double dx = cx - p.X, dy = cy - p.Y;
            double d = dx * dx + dy * dy;
            if (d < bestD) { bestD = d; best = m; }
        }
        return best;
    }

    /// <summary>Bounds the overlay keeps when it processes WM_DPICHANGED. WinForms adopts the
    /// suggested rect Windows provides, which is the old window rect scaled for the new DPI and can
    /// land on another monitor when displays use different scaling; the overlay must stay exactly on
    /// the monitor chosen for the current open. Keeps the suggested bounds when none was chosen.</summary>
    public static Rectangle RetainOverlayMonitorBounds(Rectangle overlayMonitor, Rectangle suggested) =>
        overlayMonitor != Rectangle.Empty ? overlayMonitor : suggested;

    /// <summary>Where the settings panel slides in from and rests inside its working area.</summary>
    public static (int StartLeft, int TargetLeft) PanelSlide(Rectangle workArea, int panelWidth) =>
        (workArea.Right, workArea.Right - panelWidth);

    /// <summary>Client-space centre of a physical-pixel window rect for the TryFramePerfect
    /// commit animation; uses the live client origin instead of form Bounds.</summary>
    public static (float X, float Y) WindowCenterInClient(Rectangle windowRect, Point clientOrigin) =>
        (windowRect.Left - clientOrigin.X + windowRect.Width * 0.5f,
         windowRect.Top - clientOrigin.Y + windowRect.Height * 0.5f);
}
