using LaptopedWM.Core;
using Xunit;

namespace LaptopedWM.Tests;

public class CanvasPhasesTests
{
    [Fact]
    public void At_StepsThroughTenPhasesEvery5Seconds()
    {
        CanvasPhases.At(0, out int p, out float b);
        Assert.Equal(0, p);
        Assert.Equal(0f, b, 4);

        CanvasPhases.At(2.5, out p, out b);
        Assert.Equal(0, p);
        Assert.Equal(0.5f, b, 4);

        CanvasPhases.At(5, out p, out b);
        Assert.Equal(1, p);
        Assert.Equal(0f, b, 4);

        CanvasPhases.At(45, out p, out b);
        Assert.Equal(9, p);
        Assert.Equal(0f, b, 4);

        CanvasPhases.At(47.5, out p, out b);
        Assert.Equal(9, p);
        Assert.Equal(0.5f, b, 4);

        // 50 s loop wraps back to phase 0.
        CanvasPhases.At(50, out p, out b);
        Assert.Equal(0, p);
        Assert.Equal(0f, b, 4);

        CanvasPhases.At(-5, out p, out b);
        Assert.Equal(9, p);
        Assert.Equal(0f, b, 4);
    }

    [Fact]
    public void Angle_Is2PiPeriodicOverTheLoop()
    {
        Assert.Equal(0f, CanvasPhases.Angle(0), 5);
        Assert.Equal(MathF.PI / 5f, CanvasPhases.Angle(1), 5);
        Assert.Equal(2f * MathF.PI * 9f / 10f, CanvasPhases.Angle(9), 5);
        Assert.Equal(9, CanvasPhases.Next(8));
        Assert.Equal(0, CanvasPhases.Next(9));
    }
}
