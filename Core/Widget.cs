using System.Numerics;
using System.Text.Json.Serialization;

namespace LaptopedWM.Core;

internal enum WidgetKind
{
    ClockBattery,
    Media,
    Checklist,
    QuickLaunch,
}

internal sealed class ChecklistEntry
{
    public string Text { get; set; } = "";
    public bool Done { get; set; }
}

internal sealed class Widget
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public WidgetKind Kind { get; set; }
    public string DesktopId { get; set; } = "";
    public string Title { get; set; } = "";
    public float X { get; set; }
    public float Y { get; set; }
    public float W { get; set; }
    public float H { get; set; }
    public bool Locked { get; set; }
    public List<ChecklistEntry> Checklist { get; set; } = new();
    public List<string> QuickLaunch { get; set; } = new();

    [JsonIgnore] public Vector2 Pos => new(X, Y);
    [JsonIgnore] public Vector2 SizeV => new(W, H);
    [JsonIgnore] public Vector2 Center => new(X + W * 0.5f, Y + H * 0.5f);

    public bool Contains(Vector2 p) =>
        p.X >= X && p.Y >= Y && p.X <= X + W && p.Y <= Y + H;
}

/// <summary>Shared widget geometry so Renderer and OverlayForm hit-testing stay in sync.</summary>
internal static class WidgetLayout
{
    public const float MinWidth = 200f;
    public const float MinHeight = 140f;
    public const float HeaderHeight = 38f;
    public const float ChecklistRowHeight = 28f;
    public const float QuickRowHeight = 30f;
    public const float ContentPadding = 12f;

    /// <summary>
    /// Uniform content scale relative to the widget's default size. The smaller axis ratio wins so
    /// content never overflows the widget while it is being resized.
    /// </summary>
    public static float Scale(Widget w)
    {
        var (dw, dh) = DefaultSize(w.Kind);
        float sx = w.W / dw;
        float sy = w.H / dh;
        return Math.Clamp(MathF.Min(sx, sy), 0.55f, 5f);
    }

    public static float HeaderHeightFor(Widget w) => HeaderHeight * Scale(w);

    public static float PaddingFor(Widget w) => ContentPadding * Scale(w);

    public static (Vector2 pos, Vector2 size) CloseButton(Widget w)
    {
        float s = Scale(w);
        float size = 24f * s;
        float y = w.Y + MathF.Max(0f, (HeaderHeightFor(w) - size) * 0.5f);
        return (new Vector2(w.X + w.W - size - 10f * s, y), new Vector2(size, size));
    }

    public static (Vector2 pos, Vector2 size) ResizeHandle(Widget w)
    {
        float s = Scale(w);
        float size = 34f * s;
        return (new Vector2(w.X + w.W - size, w.Y + w.H - size), new Vector2(size, size));
    }

    public static (Vector2 pos, Vector2 size) MediaButton(Widget w, int index)
    {
        float s = Scale(w);
        float bw = 46f * s, bh = 30f * s, gap = 10f * s;
        float total = bw * 3f + gap * 2f;
        float x0 = w.X + (w.W - total) * 0.5f;
        float y = w.Y + w.H - bh - 12f * s;
        return (new Vector2(x0 + index * (bw + gap), y), new Vector2(bw, bh));
    }

    public static float ChecklistRowHeightFor(Widget w) => ChecklistRowHeight * Scale(w);

    public static int ChecklistVisibleRows(Widget w)
    {
        float content = w.H - HeaderHeightFor(w) - PaddingFor(w);
        return Math.Max(1, (int)(content / ChecklistRowHeightFor(w)));
    }

    public static (Vector2 pos, Vector2 size) ChecklistRow(Widget w, int index)
    {
        float s = Scale(w);
        float rowH = ChecklistRowHeightFor(w);
        float pad = PaddingFor(w);
        float y = w.Y + HeaderHeightFor(w) + index * rowH;
        return (new Vector2(w.X + pad, y), new Vector2(MathF.Max(10f, w.W - pad * 2f), rowH - 2f * s));
    }

    public static int ChecklistRowAt(Widget w, Vector2 world)
    {
        int rows = Math.Min(w.Checklist.Count, ChecklistVisibleRows(w));
        for (int i = 0; i < rows; i++)
        {
            var (pos, size) = ChecklistRow(w, i);
            if (world.X >= pos.X && world.X <= pos.X + size.X && world.Y >= pos.Y && world.Y <= pos.Y + size.Y)
                return i;
        }
        return -1;
    }

    public static float QuickRowHeightFor(Widget w) => QuickRowHeight * Scale(w);

    public static int QuickVisibleRows(Widget w)
    {
        float content = w.H - HeaderHeightFor(w) - PaddingFor(w);
        return Math.Max(1, (int)(content / QuickRowHeightFor(w)));
    }

    public static (Vector2 pos, Vector2 size) QuickRow(Widget w, int index)
    {
        float s = Scale(w);
        float rowH = QuickRowHeightFor(w);
        float pad = PaddingFor(w);
        float y = w.Y + HeaderHeightFor(w) + index * rowH;
        return (new Vector2(w.X + pad, y), new Vector2(MathF.Max(10f, w.W - pad * 2f), rowH - 2f * s));
    }

    public static int QuickRowAt(Widget w, Vector2 world)
    {
        int rows = Math.Min(w.QuickLaunch.Count, QuickVisibleRows(w));
        for (int i = 0; i < rows; i++)
        {
            var (pos, size) = QuickRow(w, i);
            if (world.X >= pos.X && world.X <= pos.X + size.X && world.Y >= pos.Y && world.Y <= pos.Y + size.Y)
                return i;
        }
        return -1;
    }

    public static bool InRect((Vector2 pos, Vector2 size) rect, Vector2 p) =>
        p.X >= rect.pos.X && p.X <= rect.pos.X + rect.size.X &&
        p.Y >= rect.pos.Y && p.Y <= rect.pos.Y + rect.size.Y;

    public static (float W, float H) DefaultSize(WidgetKind kind) => kind switch
    {
        WidgetKind.ClockBattery => (300f, 170f),
        WidgetKind.Media => (380f, 190f),
        WidgetKind.Checklist => (330f, 250f),
        WidgetKind.QuickLaunch => (330f, 220f),
        _ => (300f, 200f),
    };

    public static string DefaultTitle(WidgetKind kind) => kind switch
    {
        WidgetKind.ClockBattery => "Clock & battery",
        WidgetKind.Media => "Now playing",
        WidgetKind.Checklist => "Checklist",
        WidgetKind.QuickLaunch => "Quick launch",
        _ => "Widget",
    };
}
