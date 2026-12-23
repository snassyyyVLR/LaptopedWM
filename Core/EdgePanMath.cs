using System.Numerics;

namespace LaptopedWM.Core;

/// <summary>
/// Velocity of the canvas drag edge-pan: calculated from the pointer position, so holding a dragged
/// tile at the screen edge keeps the canvas moving under it. Values are screen pixels/second for
/// the content (positive X moves content right, which means the view moves left).
/// </summary>
internal static class EdgePanMath
{
    public const float DefaultZone = 80f;
    public const float DefaultMaxSpeed = 1100f;

    public static Vector2 ScreenVelocity(Vector2 pointer, Vector2 viewport,
        float zone = DefaultZone, float maxSpeed = DefaultMaxSpeed,
        float safeTop = 0f, float safeBottom = 0f)
    {
        if (viewport.X <= 1f || viewport.Y <= 1f) return Vector2.Zero;
        if (!float.IsFinite(pointer.X) || !float.IsFinite(pointer.Y)) return Vector2.Zero;
        zone = MathF.Max(1f, zone);
        maxSpeed = MathF.Max(1f, maxSpeed);

        float top = MathF.Max(0f, safeTop);
        float bottom = viewport.Y - MathF.Max(0f, safeBottom);
        if (bottom <= top + 1f) { top = 0f; bottom = viewport.Y; }

        float vx = 0f, vy = 0f;
        // Near the left edge content moves right (+X); near the right edge content moves left (-X).
        if (pointer.X < zone) vx = (zone - pointer.X) / zone;
        else if (pointer.X > viewport.X - zone) vx = -(pointer.X - (viewport.X - zone)) / zone;
        // Near the top edge content moves down (+Y); near the bottom edge content moves up (-Y).
        if (pointer.Y < top + zone) vy = (top + zone - pointer.Y) / zone;
        else if (pointer.Y > bottom - zone) vy = -(pointer.Y - (bottom - zone)) / zone;

        vx = Math.Clamp(vx, -1f, 1f) * maxSpeed;
        vy = Math.Clamp(vy, -1f, 1f) * maxSpeed;
        var v = new Vector2(vx, vy);
        float len = v.Length();
        if (len > maxSpeed) v *= maxSpeed / len;
        return v;
    }
}
