using LaptopedWM.Core;
using Xunit;

namespace LaptopedWM.Tests;

public class CanvasPhasesTests
{
    [Fact]
    public void At_StepsThroughSixteenPhasesEvery3Seconds()
    {
        CanvasPhases.At(0, out int p, out float b);
        Assert.Equal(0, p);
        Assert.Equal(0f, b, 4);

        CanvasPhases.At(1.5, out p, out b);
        Assert.Equal(0, p);
        Assert.Equal(0.5f, b, 4);

        CanvasPhases.At(3, out p, out b);
        Assert.Equal(1, p);
        Assert.Equal(0f, b, 4);

        CanvasPhases.At(45, out p, out b);
        Assert.Equal(15, p);
        Assert.Equal(0f, b, 4);

        CanvasPhases.At(46.5, out p, out b);
        Assert.Equal(15, p);
        Assert.Equal(0.5f, b, 4);

        // 48 s loop wraps back to phase 0.
        CanvasPhases.At(48, out p, out b);
        Assert.Equal(0, p);
        Assert.Equal(0f, b, 4);

        CanvasPhases.At(-3, out p, out b);
        Assert.Equal(15, p);
        Assert.Equal(0f, b, 4);
    }

    [Fact]
    public void Angle_Is2PiPeriodicOverTheLoop()
    {
        Assert.Equal(0f, CanvasPhases.Angle(0), 5);
        Assert.Equal(2f * MathF.PI / 16f, CanvasPhases.Angle(1), 5);
        Assert.Equal(2f * MathF.PI * 15f / 16f, CanvasPhases.Angle(15), 5);
        Assert.Equal(15, CanvasPhases.Next(14));
        Assert.Equal(0, CanvasPhases.Next(15));
    }
}
