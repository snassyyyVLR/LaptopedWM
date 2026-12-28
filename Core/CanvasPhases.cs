using System.Diagnostics;

namespace LaptopedWM.Core;

/// <summary>
/// Phase timing for the animated canvas-shader background, matching LaptopedUI's shell playback:
/// the u_time loop is sampled at 10 phases (u_time = 2*PI*phase/10, one phase every 5 s, 50 s
/// full cycle) and adjacent phases are crossfaded linearly. Wall-clock anchored (not drift: the
/// shell's phase animation replaced the earlier translate/scale drift).
/// </summary>
internal static class CanvasPhases
{
    public const int Count = 10;
    public const double PhaseSeconds = 5.0;
    public const double PeriodSeconds = Count * PhaseSeconds;

    public static double NowSeconds => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    /// <summary>Phase index (0..Count-1) and blend fraction toward the next phase at
    /// <paramref name="seconds"/> on the monotonic clock.</summary>
    public static void At(double seconds, out int phase, out float blend)
    {
        double t = seconds % PeriodSeconds;
        if (t < 0) t += PeriodSeconds;
        double p = t / PhaseSeconds;
        int index = (int)Math.Floor(p);
        if (index >= Count) index = Count - 1;
        phase = index;
        blend = (float)(p - index);
        if (blend < 0f) blend = 0f;
        if (blend > 1f) blend = 1f;
    }

    public static int Next(int phase) => (phase + 1) % Count;

    /// <summary>u_time for a phase, in radians: everything in the shader is 2*PI-periodic.</summary>
    public static float Angle(int phase) => (float)(2.0 * Math.PI * (phase % Count) / Count);
}
