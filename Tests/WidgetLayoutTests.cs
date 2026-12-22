using System.Numerics;
using LaptopedWM.Core;
using Xunit;

namespace LaptopedWM.Tests;

public class WidgetLayoutTests
{
    private static Widget Make(WidgetKind kind, float x, float y) =>
        new() { Kind = kind, X = x, Y = y, W = WidgetLayout.DefaultSize(kind).W, H = WidgetLayout.DefaultSize(kind).H };

    [Fact]
    public void DefaultSizesAreAtLeastTheMinimum()
    {
        foreach (WidgetKind kind in Enum.GetValues(typeof(WidgetKind)))
        {
            var (w, h) = WidgetLayout.DefaultSize(kind);
            Assert.True(w >= WidgetLayout.MinWidth);
            Assert.True(h >= WidgetLayout.MinHeight);
            Assert.False(string.IsNullOrWhiteSpace(WidgetLayout.DefaultTitle(kind)));
        }
    }

    [Fact]
    public void DefaultWidgetsHaveScaleOne()
    {
        foreach (WidgetKind kind in Enum.GetValues(typeof(WidgetKind)))
        {
            var w = Make(kind, 0f, 0f);
            Assert.Equal(1f, WidgetLayout.Scale(w), 3);
        }
    }

    [Fact]
    public void ResizedWidgetsScaleTheirContentProportionally()
    {
        var w = Make(WidgetKind.ClockBattery, 0f, 0f);
        w.W *= 2f;
        w.H *= 2f;

        Assert.Equal(2f, WidgetLayout.Scale(w), 3);
        Assert.Equal(WidgetLayout.HeaderHeight * 2f, WidgetLayout.HeaderHeightFor(w), 3);
        var (closePos, closeSize) = WidgetLayout.CloseButton(w);
        Assert.Equal(24f * 2f, closeSize.X, 3);
        Assert.True(w.Contains(closePos + closeSize * 0.5f));

        var (resizePos, resizeSize) = WidgetLayout.ResizeHandle(w);
        Assert.Equal(34f * 2f, resizeSize.X, 3);
        Assert.True(WidgetLayout.InRect((resizePos, resizeSize), resizePos + resizeSize * 0.5f));
        Assert.True(w.Contains(resizePos + resizeSize * 0.5f));

        var media = Make(WidgetKind.Media, 0f, 0f);
        var (btnPos, btnSize) = WidgetLayout.MediaButton(media, 0);
        media.W *= 2f; media.H *= 2f;
        var (btnPos2, btnSize2) = WidgetLayout.MediaButton(media, 0);
        Assert.Equal(btnSize.X * 2f, btnSize2.X, 3);
        Assert.True(btnPos2.X > btnPos.X);
    }

    [Fact]
    public void NarrowerWidthLimitsScaleSoContentDoesNotOverflow()
    {
        var w = Make(WidgetKind.Checklist, 0f, 0f);
        w.W = 330f;
        w.H = 500f; // height ratio 2, width ratio 1 -> scale stays 1

        Assert.Equal(1f, WidgetLayout.Scale(w), 3);
        Assert.True(WidgetLayout.ChecklistVisibleRows(w) > 10);

        w.W = 660f;
        w.H = 500f; // both ratios >= 2 -> scale 2
        Assert.Equal(2f, WidgetLayout.Scale(w), 3);
    }

    [Fact]
    public void ChecklistRowAtMapsPointerToRowAfterResizing()
    {
        var w = Make(WidgetKind.Checklist, -50f, 40f);
        for (int i = 0; i < 12; i++) w.Checklist.Add(new ChecklistEntry { Text = $"Item {i}" });
        w.W *= 1.5f;
        w.H *= 1.5f;

        Assert.Equal(1.5f, WidgetLayout.Scale(w), 3);

        var (pos0, size0) = WidgetLayout.ChecklistRow(w, 0);
        var (pos1, size1) = WidgetLayout.ChecklistRow(w, 1);
        var (pos2, _) = WidgetLayout.ChecklistRow(w, 2);

        Assert.Equal(0, WidgetLayout.ChecklistRowAt(w, pos0 + size0 * 0.5f));
        Assert.Equal(1, WidgetLayout.ChecklistRowAt(w, pos1 + size1 * 0.5f));
        Assert.Equal(-1, WidgetLayout.ChecklistRowAt(w, new Vector2(w.X - 20f, pos0.Y + 5f)));

        int visible = WidgetLayout.ChecklistVisibleRows(w);
        Assert.True(visible >= 1 && visible <= 7);
        if (visible < 3)
        {
            Assert.Equal(-1, WidgetLayout.ChecklistRowAt(w, pos2 + new Vector2(5f, 5f)));
        }
    }

    [Fact]
    public void QuickRowAtMapsPointerToRow()
    {
        var w = Make(WidgetKind.QuickLaunch, 0f, 0f);
        w.QuickLaunch.Add("a.exe");
        w.QuickLaunch.Add("b.exe");
        w.QuickLaunch.Add("c.exe");

        var (pos, size) = WidgetLayout.QuickRow(w, 2);
        Assert.Equal(2, WidgetLayout.QuickRowAt(w, new Vector2(pos.X + 4f, pos.Y + size.Y * 0.5f)));
        Assert.Equal(-1, WidgetLayout.QuickRowAt(w, new Vector2(w.X + w.W + 10f, w.Y + 60f)));
    }

    [Fact]
    public void MediaButtonsAreThreeEvenlySpacedScaledButtonsNearTheBottom()
    {
        var w = Make(WidgetKind.Media, 10f, 20f);
        var rects = Enumerable.Range(0, 3).Select(i => WidgetLayout.MediaButton(w, i)).ToList();

        for (int i = 0; i < 3; i++)
        {
            var (pos, size) = rects[i];
            Assert.True(size.X > 0f && size.Y > 0f);
            Assert.True(w.Contains(pos));
            Assert.True(w.Contains(pos + size));
            Assert.True(WidgetLayout.InRect(rects[i], pos + size * 0.5f));
        }
        Assert.True(rects[0].pos.X < rects[1].pos.X && rects[1].pos.X < rects[2].pos.X);
        float totalLeft = rects[0].pos.X - w.X;
        float totalRight = (w.X + w.W) - (rects[2].pos.X + rects[2].size.X);
        Assert.InRange(MathF.Abs(totalLeft - totalRight), 0f, 0.01f);
    }
}
