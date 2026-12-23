using System.Drawing;
using System.Numerics;
using LaptopedWM.Core;
using Xunit;

namespace LaptopedWM.Tests;

public class WindowResizerTests
{
    private static readonly RectangleF Tile = new(100, 100, 400, 300);

    [Fact]
    public void HitTest_CenterIsNone()
    {
        Assert.Equal(ResizeEdge.None, WindowResizer.HitTest(Tile, new Point(300, 250)));
    }

    [Theory]
    [InlineData(102, 250, 1)]
    [InlineData(498, 250, 4)]
    [InlineData(300, 102, 2)]
    [InlineData(300, 398, 8)]
    [InlineData(102, 102, 3)]
    [InlineData(498, 102, 6)]
    [InlineData(498, 398, 12)]
    [InlineData(102, 398, 9)]
    [InlineData(300, 498, 0)] // 98px below the bottom edge is outside the zone
    public void HitTest_EdgesAndCorners(int x, int y, int expected)
    {
        Assert.Equal((ResizeEdge)expected, WindowResizer.HitTest(Tile, new Point(x, y)));
    }

    [Fact]
    public void HitTest_ZoneExtendsSlightlyOutsideRect()
    {
        // 5px outside the left edge is still a left-edge grab; 20px outside is not.
        Assert.Equal(ResizeEdge.Left, WindowResizer.HitTest(Tile, new Point(95, 250)));
        Assert.Equal(ResizeEdge.None, WindowResizer.HitTest(Tile, new Point(80, 250)));
        Assert.Equal(ResizeEdge.Left | ResizeEdge.Top,
            WindowResizer.HitTest(Tile, new Point(95, 95)));
        // Outside the right and bottom edges.
        Assert.Equal(ResizeEdge.None, WindowResizer.HitTest(Tile, new Point(520, 250)));
        Assert.Equal(ResizeEdge.None, WindowResizer.HitTest(Tile, new Point(300, 420)));
    }

    [Fact]
    public void HitTest_ExcludeRectReturnsNone()
    {
        var close = new RectangleF(480, 100, 24, 24);
        // Inside both the tile corner zone and the close button.
        Assert.Equal(ResizeEdge.Right | ResizeEdge.Top, WindowResizer.HitTest(Tile, new Point(495, 104)));
        Assert.Equal(ResizeEdge.None, WindowResizer.HitTest(Tile, new Point(495, 104), 9f, close));
        // Outside the exclusion rect still hits the right edge.
        Assert.Equal(ResizeEdge.Right, WindowResizer.HitTest(Tile, new Point(495, 130), 9f, close));
    }

    [Fact]
    public void ApplyResize_LeftMovesPosAndKeepsRightEdgeAnchored()
    {
        var (pos, size) = WindowResizer.ApplyResize(new Vector2(100, 50), new Vector2(400, 300),
            ResizeEdge.Left, new Vector2(-60, 0));
        Assert.Equal(new Vector2(40, 50), pos);
        Assert.Equal(new Vector2(460, 300), size);
        Assert.Equal(500f, pos.X + size.X); // right edge fixed
    }

    [Fact]
    public void ApplyResize_TopMovesPosAndKeepsBottomEdgeAnchored()
    {
        var (pos, size) = WindowResizer.ApplyResize(new Vector2(100, 50), new Vector2(400, 300),
            ResizeEdge.Top, new Vector2(0, -40));
        Assert.Equal(new Vector2(100, 10), pos);
        Assert.Equal(new Vector2(400, 340), size);
        Assert.Equal(350f, pos.Y + size.Y); // bottom edge fixed
    }

    [Fact]
    public void ApplyResize_RightAndBottomOnlyChangeSize()
    {
        var start = new Vector2(100, 50);
        var (pos, size) = WindowResizer.ApplyResize(start, new Vector2(400, 300),
            ResizeEdge.Right | ResizeEdge.Bottom, new Vector2(50, 70));
        Assert.Equal(start, pos);
        Assert.Equal(new Vector2(450, 370), size);
    }

    [Fact]
    public void ApplyResize_NoneIsNoOp()
    {
        var startPos = new Vector2(100, 50);
        var startSize = new Vector2(400, 300);
        Assert.Equal((startPos, startSize), WindowResizer.ApplyResize(startPos, startSize, ResizeEdge.None,
            new Vector2(80, 80)));
    }

    [Fact]
    public void ApplyResize_MinSizeClampsWithoutMovingFixedEdge()
    {
        var startPos = new Vector2(100, 50);
        var startSize = new Vector2(400, 300);
        var (pos, size) = WindowResizer.ApplyResize(startPos, startSize, ResizeEdge.Left | ResizeEdge.Top,
            new Vector2(1000, 1000), 260f, 160f);
        Assert.Equal(new Vector2(260, 160), size);
        // Right edge (500) and bottom edge (350) must not move past the min.
        Assert.Equal(500f, pos.X + size.X);
        Assert.Equal(350f, pos.Y + size.Y);

        var (pos2, size2) = WindowResizer.ApplyResize(startPos, startSize, ResizeEdge.Right | ResizeEdge.Bottom,
            new Vector2(-1000, -1000), 260f, 160f);
        Assert.Equal(startPos, pos2);
        Assert.Equal(new Vector2(260, 160), size2);
    }

    [Fact]
    public void ApplyResize_NonFiniteInputIsNoOp()
    {
        var startPos = new Vector2(100, 50);
        var startSize = new Vector2(400, 300);
        Assert.Equal((startPos, startSize),
            WindowResizer.ApplyResize(startPos, startSize, ResizeEdge.Right, new Vector2(float.NaN, 0)));
        Assert.Equal((startPos, startSize),
            WindowResizer.ApplyResize(startPos, startSize, ResizeEdge.Bottom, new Vector2(0, float.PositiveInfinity)));
        // Non-finite start state is returned untouched (caller discards/ignores it).
        var nanPos = new Vector2(float.NaN, 0);
        var (p, s) = WindowResizer.ApplyResize(nanPos, startSize, ResizeEdge.Left, new Vector2(10, 10));
        Assert.True(float.IsNaN(p.X));
        Assert.Equal(0f, p.Y);
        Assert.Equal(startSize, s);
    }

    [Fact]
    public void ResizeWindow_ZeroHandleReturnsClampedRequestWithoutWin32Calls()
    {
        Assert.Equal((400, 300), WindowResizer.ResizeWindow(IntPtr.Zero, 400, 300));
        Assert.Equal((64, 64), WindowResizer.ResizeWindow(IntPtr.Zero, 0, -5));
        Assert.Equal((32000, 32000), WindowResizer.ResizeWindow(IntPtr.Zero, 99999, 99999));
    }
}
