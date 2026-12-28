using System.Diagnostics;

namespace LaptopedWM.Core;

/// <summary>
/// Phase timing for the animated canvas-shader background, matching LaptopedUI's shell playback:
/// the u_time loop is sampled at 16 phases (u_time = 2*PI*phase/16, one phase every 3 s, 48 s
/// full cycle) and adjacent phases are crossfaded linearly. Wall-clock anchored (no drift: the
/// shell's phase animation replaced the earlier translate/scale drift).
/// </summary>
internal static class CanvasPhases
{
    public const int Count = 16;
    public const double PhaseSeconds = 3.0;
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
