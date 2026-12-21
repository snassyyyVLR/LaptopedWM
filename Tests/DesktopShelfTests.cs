using System.Numerics;
using LaptopedWM.Core;
using Xunit;

namespace LaptopedWM.Tests;

public class DesktopShelfTests
{
    private static WindowItem Item(int i) => new()
    {
        Hwnd = new IntPtr(i),
        Title = $"Window {i}",
        AppKey = $"app{i}",
        WorldPos = Vector2.Zero,
        WorldSize = new Vector2(1920, 1080),
    };

    [Fact]
    public void SizeTileKeepsAspectAndClampsHeight()
    {
        var wide = Item(1);
        wide.WorldSize = new Vector2(1920, 1080);
        DesktopShelf.SizeTile(wide);
        Assert.Equal(DesktopShelf.TileWidth, wide.WorldSize.X, 3);
        Assert.Equal(236.25f, wide.WorldSize.Y, 2);

        var tall = Item(2);
        tall.WorldSize = new Vector2(800, 2000);
        DesktopShelf.SizeTile(tall);
        Assert.Equal(340f, tall.WorldSize.Y, 3);
    }

    [Fact]
    public void GroupsArePlacedToTheRightWithoutOverlap()
    {
        var current = Item(0);
        current.WorldPos = new Vector2(100, 100);
        current.WorldSize = new Vector2(1000, 700);

        var g1 = new List<WindowItem> { Item(1), Item(2), Item(3), Item(4), Item(5) };
        var g2 = new List<WindowItem> { Item(6), Item(7) };
        foreach (var it in g1) DesktopShelf.SizeTile(it);
        foreach (var it in g2) DesktopShelf.SizeTile(it);

        DesktopShelf.PlaceGroups(new IReadOnlyList<WindowItem>[] { g1, g2 }, new[] { current });

        Assert.True(g1[0].WorldPos.X >= 1100 + DesktopShelf.GroupGap - 0.01f);
        Assert.Equal(100f, g1[0].WorldPos.Y);

        // 5 items -> 3 columns, 2 rows; item 3 is the second row, same column as item 0.
        Assert.Equal(g1[0].WorldPos.X, g1[3].WorldPos.X, 3);
        Assert.True(g1[3].WorldPos.Y > g1[0].WorldPos.Y + g1[0].WorldSize.Y);

        // Group 2 starts to the right of group 1's widest row plus the group gap.
        float group1Right = g1.Max(i => i.WorldPos.X + i.WorldSize.X);
        Assert.True(g2[0].WorldPos.X >= group1Right + DesktopShelf.GroupGap - 0.01f);
    }
}
