using System.Diagnostics;

namespace LaptopedWM.Core;

/// <summary>
/// Slow drift of the baked canvas-shader background, mirroring LaptopedUI's wallpaper animation:
/// the 112%-overscanned canvas (6% per side) runs translate3d(-2.6%,-1.6%,0) scale(1) &lt;-&gt;
/// translate3d(2.6%,1.6%,0) scale(1.05) over 36 s ease-in-out, alternating (72 s full cycle).
/// The percentages are relative to the overscanned canvas, hence ±2.912% / ±1.792% of the
/// screen. Phase is anchored to the wall clock, like the shell's Web Animation. Only a screen
/// transform on the cached chunk bitmaps — no shader re-run per frame.
/// </summary>
internal static class CanvasDrift
{
    public const double HalfPeriodSeconds = 36.0;
    public const double PeriodSeconds = HalfPeriodSeconds * 2.0;
    // 2.6% / 1.6% of the 112%-wide overscanned canvas, as a fraction of the screen.
    public const float OffsetXFrac = 2.6f / 100f * 1.12f;
    public const float OffsetYFrac = 1.6f / 100f * 1.12f;
    public const float MinScale = 1f;
    public const float MaxScale = 1.05f;

    public static double NowSeconds => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    /// <summary>0 at the start keyframe (t=0), 1 at the far keyframe (t=36 s), 0 again at 72 s.</summary>
    public static float Phase(double seconds)
    {
        double t = seconds % PeriodSeconds;
        if (t < 0) t += PeriodSeconds;
        return t <= HalfPeriodSeconds
            ? (float)(t / HalfPeriodSeconds)
            : (float)((PeriodSeconds - t) / HalfPeriodSeconds);
    }

    /// <summary>CSS ease-in-out = cubic-bezier(0.42, 0, 0.58, 1).</summary>
    public static float EaseInOut(float x)
    {
        x = Math.Clamp(x, 0f, 1f);
        float u = x;
        for (int i = 0; i < 8; i++)
        {
            float err = Bezier(u, 0.42f, 0.58f) - x;
            if (MathF.Abs(err) < 1e-5f) break;
            float slope = BezierSlope(u, 0.42f, 0.58f);
            if (MathF.Abs(slope) < 1e-5f) break;
            u = Math.Clamp(u - err / slope, 0f, 1f);
        }
        return Bezier(u, 0f, 1f);
    }

    public static void Sample(double seconds, out float offsetXFraction, out float offsetYFraction, out float scale)
    {
        float p = EaseInOut(Phase(seconds));
        float span = 2f * p - 1f;
        offsetXFraction = OffsetXFrac * span;
        offsetYFraction = OffsetYFrac * span;
        scale = MinScale + (MaxScale - MinScale) * p;
    }

    private static float Bezier(float u, float a, float b)
    {
        float v = 1f - u;
        return 3f * v * v * u * a + 3f * v * u * u * b + u * u * u;
    }

    private static float BezierSlope(float u, float a, float b)
    {
        float v = 1f - u;
        return 3f * v * v * a + 6f * v * u * (b - a) + 3f * u * u * (1f - b);
    }
}
