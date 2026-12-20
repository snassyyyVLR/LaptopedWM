using System.Numerics;
using LaptopedWM.Core;
using Xunit;

namespace LaptopedWM.Tests;

public class CameraTests
{
    [Fact]
    public void PanByScreenMovesContentWithThePointer()
    {
        var camera = new Camera { Viewport = new Vector2(1000, 800) };
        camera.SnapTo(Vector2.Zero, 1f);

        camera.PanByScreen(new Vector2(50, -25));

        Assert.Equal(new Vector2(-50, 25), camera.TargetCenter);
        camera.SnapTo(camera.TargetCenter, 1f);
        Assert.Equal(new Vector2(50, -25), camera.WorldToScreen(Vector2.Zero) - camera.Viewport * 0.5f);
    }

    [Fact]
    public void ZoomAtKeepsTheAnchoredWorldPointUnderTheCursor()
    {
        var camera = new Camera { Viewport = new Vector2(1000, 800) };
        camera.SnapTo(new Vector2(100, 200), 1f);
        var anchor = new Vector2(700, 500);
        Vector2 before = camera.ScreenToWorld(anchor);

        camera.ZoomAt(anchor, 2f);
        camera.SnapTo(camera.TargetCenter, camera.TargetZoom);
        Vector2 after = camera.ScreenToWorld(anchor);

        Assert.InRange(Vector2.Distance(before, after), 0f, 0.001f);
    }

    [Fact]
    public void FlickCoastsThenStops()
    {
        var camera = new Camera { Viewport = new Vector2(1000, 800) };
        camera.SnapTo(Vector2.Zero, 1f);
        camera.Flick(new Vector2(1200, 0));

        for (int i = 0; i < 200; i++) camera.Step(1f / 60f);

        Assert.True(camera.TargetCenter.X < -200f);
        camera.SnapTo(camera.TargetCenter, camera.TargetZoom);
        Vector2 resting = camera.Center;
        camera.Step(1f / 60f);
        Assert.Equal(resting, camera.Center);
    }

    [Fact]
    public void FitAllFramesEveryItem()
    {
        var camera = new Camera { Viewport = new Vector2(1000, 800) };
        var items = new[]
        {
            new WindowItem { Hwnd = (IntPtr)1, Title = "a", WorldPos = new Vector2(0, 0), WorldSize = new Vector2(800, 600) },
            new WindowItem { Hwnd = (IntPtr)2, Title = "b", WorldPos = new Vector2(1800, 0), WorldSize = new Vector2(800, 600) },
        };

        camera.FitAll(items);

        foreach (var item in items)
        {
            Vector2 topLeft = camera.WorldToScreen(item.WorldPos);
            Vector2 bottomRight = camera.WorldToScreen(item.WorldPos + item.WorldSize);
            Assert.InRange(topLeft.X, 0f, camera.Viewport.X);
            Assert.InRange(topLeft.Y, 0f, camera.Viewport.Y);
            Assert.InRange(bottomRight.X, 0f, camera.Viewport.X);
            Assert.InRange(bottomRight.Y, 0f, camera.Viewport.Y);
        }
    }
}
