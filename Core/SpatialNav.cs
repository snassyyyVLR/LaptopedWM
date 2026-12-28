using System.Numerics;

namespace LaptopedWM.Core;

/// <summary>
/// Spatial window selection: the nearest candidate in a direction (an axis for keyboard arrows,
/// or an arbitrary pan vector for 4-finger swipes). Candidates are scored by their distance along
/// the direction plus twice their off-axis offset, so a tile closer to the direction line wins
/// over a slightly nearer but far-off-axis one.
/// </summary>
internal static class SpatialNav
{
    public const float MinAlong = 1f;

    /// <summary>Index of the best candidate in <paramref name="direction"/> from item
    /// <paramref name="from"/> (world-space centers), or -1 when nothing lies that way.
    /// <paramref name="allow"/> optionally restricts which indices may be picked (e.g. only
    /// windows on the current virtual desktop).</summary>
    public static int PickInDirection(IReadOnlyList<Vector2> centers, int from, Vector2 direction,
        Func<int, bool>? allow = null)
    {
        if (from < 0 || from >= centers.Count) return -1;
        float len = direction.Length();
        if (!float.IsFinite(len) || len <= 1e-4f) return -1;
        Vector2 u = direction / len;
        Vector2 origin = centers[from];
        int best = -1;
        float bestScore = float.MaxValue;
        for (int i = 0; i < centers.Count; i++)
        {
            if (i == from || (allow != null && !allow(i))) continue;
            Vector2 d = centers[i] - origin;
            float along = Vector2.Dot(d, u);
            if (along < MinAlong) continue;
            float perp = (d - u * along).Length();
            float score = along + 2f * perp;
            if (score < bestScore) { bestScore = score; best = i; }
        }
        return best;
    }

    /// <summary>Wrap-around for cycling (Alt+Tab): when no candidate lies ahead, return the one
    /// furthest behind (for Right that is the leftmost window), so repeated presses visit all.</summary>
    public static int PickWrapAround(IReadOnlyList<Vector2> centers, int from, Vector2 direction,
        Func<int, bool>? allow = null)
    {
        if (centers.Count <= 1) return -1;
        float len = direction.Length();
        if (!float.IsFinite(len) || len <= 1e-4f) return -1;
        Vector2 u = direction / len;
        Vector2 origin = from >= 0 && from < centers.Count ? centers[from] : Vector2.Zero;
        int best = -1;
        float bestAlong = float.PositiveInfinity;
        for (int i = 0; i < centers.Count; i++)
        {
            if (i == from || (allow != null && !allow(i))) continue;
            float along = Vector2.Dot(centers[i] - origin, u);
            if (along < bestAlong) { bestAlong = along; best = i; }
        }
        return best;
    }
}
