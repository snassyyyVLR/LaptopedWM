using System.Drawing;
using System.Numerics;
using LaptopedWM.Native;

namespace LaptopedWM.Core;

[Flags]
internal enum ResizeEdge
{
    None = 0,
    Left = 1,
    Top = 2,
    Right = 4,
    Bottom = 8,
}

/// <summary>Pure hit-test/resize math for tile-edge dragging plus the Win32 window resize call.</summary>
internal static class WindowResizer
{
    public const int MinWindowDim = 64;
    public const int MaxWindowDim = 32000;

    /// <summary>Returns the edges of <paramref name="tileScreenRect"/> under <paramref name="p"/>.
    /// The hit area extends <paramref name="zonePx"/> outside/inside the rect so thin tile borders stay grabbable.</summary>
    public static ResizeEdge HitTest(RectangleF tileScreenRect, Point p, float zonePx = 9f,
        RectangleF? excludeRect = null)
    {
        if (!float.IsFinite(zonePx) || zonePx < 0f) zonePx = 0f;
        if (excludeRect is RectangleF ex && ex.Contains(p)) return ResizeEdge.None;

        // Inflate so points slightly outside the visual tile still count as being on its border.
        RectangleF expanded = RectangleF.Inflate(tileScreenRect, zonePx, zonePx);
        if (!expanded.Contains(p)) return ResizeEdge.None;

        ResizeEdge edge = ResizeEdge.None;
        if (p.X <= tileScreenRect.Left + zonePx) edge |= ResizeEdge.Left;
        if (p.X >= tileScreenRect.Right - zonePx) edge |= ResizeEdge.Right;
        if (p.Y <= tileScreenRect.Top + zonePx) edge |= ResizeEdge.Top;
        if (p.Y >= tileScreenRect.Bottom - zonePx) edge |= ResizeEdge.Bottom;
        return edge;
    }

    /// <summary>Applies a world-space drag delta to a tile rect. Dragging Left/Top moves the origin and
    /// keeps the opposite edge fixed; Right/Bottom only change the size. Min size never pushes the fixed edge.</summary>
    public static (Vector2 pos, Vector2 size) ApplyResize(Vector2 startPos, Vector2 startSize, ResizeEdge edge,
        Vector2 worldDelta, float minWidth = 260f, float minHeight = 160f)
    {
        if (!IsFinite(startPos) || !IsFinite(startSize) || !IsFinite(worldDelta))
            return (startPos, startSize);
        if (!float.IsFinite(minWidth) || minWidth < 1f) minWidth = 1f;
        if (!float.IsFinite(minHeight) || minHeight < 1f) minHeight = 1f;

        Vector2 pos = startPos;
        Vector2 size = startSize;

        if (edge.HasFlag(ResizeEdge.Left))
        {
            float w = Math.Max(minWidth, startSize.X - worldDelta.X);
            size.X = w;
            pos.X = startPos.X + (startSize.X - w); // right edge stays put
        }
        else if (edge.HasFlag(ResizeEdge.Right))
        {
            size.X = Math.Max(minWidth, startSize.X + worldDelta.X);
        }

        if (edge.HasFlag(ResizeEdge.Top))
        {
            float h = Math.Max(minHeight, startSize.Y - worldDelta.Y);
            size.Y = h;
            pos.Y = startPos.Y + (startSize.Y - h); // bottom edge stays put
        }
        else if (edge.HasFlag(ResizeEdge.Bottom))
        {
            size.Y = Math.Max(minHeight, startSize.Y + worldDelta.Y);
        }

        return (pos, size);
    }

    /// <summary>Resizes the real top-level window's outer frame without moving it on the desktop.
    /// Returns the actual outer frame size read back from DWM, or the clamped request on failure.</summary>
    public static (int width, int height) ResizeWindow(IntPtr hwnd, int width, int height)
    {
        int w = ClampDim(width);
        int h = ClampDim(height);
        if (hwnd == IntPtr.Zero) return (w, h);

        try
        {
            // SetWindowPos on a zoomed/minimized window would not establish a new normal size.
            if (NativeMethods.IsZoomed(hwnd) || NativeMethods.IsIconic(hwnd))
                NativeMethods.ShowWindow(hwnd, NativeMethods.SW_RESTORE);

            bool ok = NativeMethods.SetWindowPos(hwnd, IntPtr.Zero, 0, 0, w, h,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
            if (!ok) return (w, h);

            if (NativeMethods.GetExtendedFrameBounds(hwnd, out NativeMethods.RECT r))
            {
                int fw = r.Width, fh = r.Height;
                if (fw > 0 && fh > 0) return (fw, fh);
            }
            return (w, h);
        }
        catch (Exception ex)
        {
            Log.Ex("WindowResizer.ResizeWindow", ex);
            return (w, h);
        }
    }

    private static int ClampDim(int v)
    {
        if (v < MinWindowDim) return MinWindowDim; // also catches non-positive values
        if (v > MaxWindowDim) return MaxWindowDim;
        return v;
    }

    private static bool IsFinite(Vector2 v) => float.IsFinite(v.X) && float.IsFinite(v.Y);
}
