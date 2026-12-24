using System.Numerics;
using System.Text.Json.Serialization;

namespace LaptopedWM.Core;

/// <summary>
/// Placeholder left on the canvas after an app is suspended. Clicking it relaunches
/// <see cref="ExePath"/> at the same world position and size.
/// </summary>
internal sealed class StandIn
{
    public const float MinWidth = 120f;
    public const float MinHeight = 100f;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string AppKey { get; set; } = "";
    public string Title { get; set; } = "";
    public string ExePath { get; set; } = "";
    public string DesktopId { get; set; } = "";
    public float X { get; set; }
    public float Y { get; set; }
    public float W { get; set; }
    public float H { get; set; }
    /// <summary>True when the suspended window's process was elevated; reopened with the "runas"
    /// verb through the desktop shell so Windows shows its normal UAC consent prompt.</summary>
    public bool Elevated { get; set; }
    public long CreatedUnix { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    [JsonIgnore] public bool Launching { get; set; }
    [JsonIgnore] public Vector2 Pos => new(X, Y);
    [JsonIgnore] public Vector2 SizeV => new(W, H);

    public bool Contains(Vector2 p) =>
        p.X >= X && p.Y >= Y && p.X <= X + W && p.Y <= Y + H;
}
