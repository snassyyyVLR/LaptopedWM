using System.Numerics;
using LaptopedWM.Native;

namespace LaptopedWM.Core;

/// <summary>
/// DriftWM-style adaptive pan: a short drag/scroll becomes a jump to the nearest window in the
/// gesture's direction, while a longer gesture keeps panning. Direction is derived from the
/// content delta (the opposite of the viewport movement).
/// </summary>
internal static class AdaptivePanMath
{
    public const float DefaultMinDistance = 18f;

    public static NavKey? Classify(Vector2 contentDelta, double durationMs, int thresholdMs,
        float minDistance = DefaultMinDistance)
    {
        if (!float.IsFinite(contentDelta.X) || !float.IsFinite(contentDelta.Y)) return null;
        if (!double.IsFinite(durationMs) || durationMs < 0 || durationMs > Math.Max(1, thresholdMs)) return null;
        if (contentDelta.LengthSquared() < minDistance * minDistance) return null;

        if (MathF.Abs(contentDelta.X) >= MathF.Abs(contentDelta.Y))
            return contentDelta.X < 0 ? NavKey.Right : NavKey.Left;
        return contentDelta.Y < 0 ? NavKey.Down : NavKey.Up;
    }
}
