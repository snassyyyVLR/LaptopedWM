using System.Numerics;

namespace LaptopedWM.Core;

internal sealed class WindowItem
{
    public required IntPtr Hwnd { get; init; }
    public required string Title { get; set; }

    public string Key { get; set; } = "";

    public string AppKey { get; set; } = "";

    public Vector2 WorldPos;
    public Vector2 WorldSize;

    public bool IsMinimized { get; set; }

    // Virtual-desktop grouping. Windows on other desktops are display-only previews (they have
    // no live capture session); committing one switches desktop and activates the real window.
    public bool IsOtherDesktop { get; set; }
    public Guid? DesktopId { get; set; }
    public string? DesktopLabel { get; set; }
    public int DesktopIndex { get; set; } = -1;

    /// <summary>Persisted-layout key: per desktop, so identical apps on different virtual desktops
    /// keep independent positions (legacy entries used the bare AppKey).</summary>
    public string LayoutKey => DesktopId.HasValue ? $"{DesktopId.Value:N}|{AppKey}|{Hwnd.ToInt64():X}" : $"{AppKey}|{Hwnd.ToInt64():X}";

    /// <summary>Per desktop+app layout key without the HWND: a reopened window of the same app
    /// on the same desktop inherits the position its previous window had instead of being placed
    /// at a new free spot (which used to push the canvas layout further apart every restart).</summary>
    public string StableKey => DesktopId.HasValue ? $"{DesktopId.Value:N}|{AppKey}" : AppKey;

    public int StackCount { get; set; } = 1;

    public List<IntPtr> StackHwnds { get; set; } = new();

    public Vector2 WorldCenter => WorldPos + WorldSize * 0.5f;

    public bool Sliding;
    public Vector2 SlideTarget;

    public bool ContainsWorldPoint(Vector2 p) =>
        p.X >= WorldPos.X && p.Y >= WorldPos.Y &&
        p.X <= WorldPos.X + WorldSize.X && p.Y <= WorldPos.Y + WorldSize.Y;
}
