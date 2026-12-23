using System.Numerics;
using LaptopedWM.Core;
using LaptopedWM.Native;
using Xunit;

namespace LaptopedWM.Tests;

public class EdgeAndAdaptivePanTests
{
    [Fact]
    public void EdgePanIsZeroInTheMiddleOfTheCanvas()
    {
        Vector2 v = EdgePanMath.ScreenVelocity(new Vector2(500, 400), new Vector2(1000, 800));
        Assert.Equal(Vector2.Zero, v);
    }

    [Fact]
    public void EdgePanPointsIntoTheDirectionTheTileIsDragged()
    {
        Vector2 right = EdgePanMath.ScreenVelocity(new Vector2(1000, 400), new Vector2(1000, 800), zone: 80);
        Assert.True(right.X < 0f); // content moves left, view follows to the right
        Assert.Equal(0f, right.Y);

        Vector2 left = EdgePanMath.ScreenVelocity(new Vector2(0, 400), new Vector2(1000, 800), zone: 80);
        Assert.True(left.X > 0f);

        Vector2 bottom = EdgePanMath.ScreenVelocity(new Vector2(500, 800), new Vector2(1000, 800), zone: 80);
        Assert.True(bottom.Y < 0f);

        Vector2 top = EdgePanMath.ScreenVelocity(new Vector2(500, 0), new Vector2(1000, 800), zone: 80);
        Assert.True(top.Y > 0f);
    }

    [Fact]
    public void EdgePanRespectsSafeAreaAndCapsSpeed()
    {
        Vector2 bottomSafe = EdgePanMath.ScreenVelocity(new Vector2(500, 760), new Vector2(1000, 800),
            zone: 80, maxSpeed: 900, safeBottom: 60);
        Assert.True(bottomSafe.Y < 0f);

        Vector2 corner = EdgePanMath.ScreenVelocity(new Vector2(1000, 800), new Vector2(1000, 800),
            zone: 80, maxSpeed: 900);
        Assert.InRange(corner.Length(), 0f, 900.01f);
    }

    [Fact]
    public void EdgePanIgnoresNonFiniteInput()
    {
        Assert.Equal(Vector2.Zero, EdgePanMath.ScreenVelocity(new Vector2(float.NaN, 0), new Vector2(1000, 800)));
        Assert.Equal(Vector2.Zero, EdgePanMath.ScreenVelocity(new Vector2(0, 0), new Vector2(0, 0)));
    }

    [Fact]
    public void AdaptivePanClassifiesShortGesturesOnly()
    {
        Assert.Equal(NavKey.Right, AdaptivePanMath.Classify(new Vector2(-40, 3), 120, 260));
        Assert.Equal(NavKey.Left, AdaptivePanMath.Classify(new Vector2(40, 3), 120, 260));
        Assert.Equal(NavKey.Down, AdaptivePanMath.Classify(new Vector2(3, -40), 120, 260));
        Assert.Equal(NavKey.Up, AdaptivePanMath.Classify(new Vector2(3, 40), 120, 260));

        Assert.Null(AdaptivePanMath.Classify(new Vector2(-40, 0), 400, 260)); // too slow/long
        Assert.Null(AdaptivePanMath.Classify(new Vector2(-10, 0), 100, 260)); // too small
        Assert.Null(AdaptivePanMath.Classify(new Vector2(float.NaN, 0), 100, 260));
    }

    [Fact]
    public void PanImmediateMovesContentWithoutSmoothing()
    {
        var camera = new Camera { Viewport = new Vector2(1000, 800) };
        camera.SnapTo(Vector2.Zero, 2f);
        Vector2 world = new Vector2(10, 20);
        Vector2 before = camera.WorldToScreen(world);

        camera.PanImmediate(new Vector2(60, -40));

        Vector2 after = camera.WorldToScreen(world);
        Assert.Equal(new Vector2(60, -40), after - before);
        Assert.Equal(camera.Center, camera.TargetCenter);
    }
}
