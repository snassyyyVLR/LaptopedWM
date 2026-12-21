using System.Numerics;

namespace LaptopedWM.Core;

internal static class Collision
{
    public static bool Overlaps(Vector2 ap, Vector2 asz, Vector2 bp, Vector2 bsz, float gap)
        => ap.X < bp.X + bsz.X + gap && ap.X + asz.X + gap > bp.X &&
           ap.Y < bp.Y + bsz.Y + gap && ap.Y + asz.Y + gap > bp.Y;

    private static bool OverlapsAny(Vector2 pos, Vector2 size, List<(Vector2 pos, Vector2 size)> obstacles, float gap)
    {
        foreach (var (op, os) in obstacles)
            if (Overlaps(pos, size, op, os, gap)) return true;
        return false;
    }

    public static Vector2 Resolve(Vector2 pos, Vector2 size, List<(Vector2 pos, Vector2 size)> obstacles, float gap)
    {
        if (!OverlapsAny(pos, size, obstacles, gap)) return pos;

        float step = MathF.Max(24f, MathF.Min(size.X, size.Y) * 0.35f);
        for (int ring = 1; ring <= 80; ring++)
        {
            float rad = ring * step;
            Vector2 best = default;
            float bestDist = float.MaxValue;

            for (int a = 0; a < 24; a++)
            {
                float ang = a / 24f * MathF.Tau;
                Vector2 cand = pos + new Vector2(MathF.Cos(ang), MathF.Sin(ang)) * rad;
                if (OverlapsAny(cand, size, obstacles, gap)) continue;
                float d = Vector2.DistanceSquared(cand, pos);
                if (d < bestDist) { bestDist = d; best = cand; }
            }
            if (bestDist < float.MaxValue) return best;
        }
        return pos;
    }

    /// <summary>
    /// Finds the smallest translation that moves a group of tiles (for example a Shift-dragged
    /// cluster) clear of every obstacle. Returns the zero vector when the group is already clear.
    /// </summary>
    public static Vector2 ResolveGroup(IReadOnlyList<(Vector2 pos, Vector2 size)> group,
        List<(Vector2 pos, Vector2 size)> obstacles, float gap)
    {
        if (group.Count == 0) return Vector2.Zero;

        static bool GroupOverlaps(IReadOnlyList<(Vector2 pos, Vector2 size)> g,
            List<(Vector2 pos, Vector2 size)> obs, float gap, Vector2 delta)
        {
            foreach (var (gp, gs) in g)
                if (OverlapsAny(gp + delta, gs, obs, gap)) return true;
            return false;
        }

        if (!GroupOverlaps(group, obstacles, gap, Vector2.Zero)) return Vector2.Zero;

        float minDim = float.MaxValue;
        foreach (var (_, gs) in group) minDim = MathF.Min(minDim, MathF.Min(gs.X, gs.Y));
        float step = MathF.Max(24f, minDim * 0.35f);

        for (int ring = 1; ring <= 80; ring++)
        {
            float rad = ring * step;
            Vector2 best = default;
            float bestDist = float.MaxValue;
            for (int a = 0; a < 24; a++)
            {
                float ang = a / 24f * MathF.Tau;
                Vector2 delta = new Vector2(MathF.Cos(ang), MathF.Sin(ang)) * rad;
                if (GroupOverlaps(group, obstacles, gap, delta)) continue;
                float d = delta.LengthSquared();
                if (d < bestDist) { bestDist = d; best = delta; }
            }
            if (bestDist < float.MaxValue) return best;
        }
        return Vector2.Zero;
    }
}
