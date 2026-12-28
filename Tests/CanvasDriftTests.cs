using LaptopedWM.Core;
using Xunit;

namespace LaptopedWM.Tests;

public class CanvasDriftTests
{
    [Fact]
    public void Phase_TrianglesOver72Seconds()
    {
        Assert.Equal(0f, CanvasDrift.Phase(0), 4);
        Assert.Equal(0.5f, CanvasDrift.Phase(18), 4);
        Assert.Equal(1f, CanvasDrift.Phase(36), 4);
        Assert.Equal(0.5f, CanvasDrift.Phase(54), 4);
        Assert.Equal(0f, CanvasDrift.Phase(72), 4);
        Assert.Equal(0.5f, CanvasDrift.Phase(-18), 4);
        Assert.Equal(0.25f, CanvasDrift.Phase(0.25 * 36), 4);
    }

    [Fact]
    public void EaseInOut_MatchesCssCubicBezier()
    {
        Assert.Equal(0f, CanvasDrift.EaseInOut(0f), 4);
        Assert.Equal(0.5f, CanvasDrift.EaseInOut(0.5f), 4);
        Assert.Equal(1f, CanvasDrift.EaseInOut(1f), 4);
        // CSS cubic-bezier(0.42, 0, 0.58, 1) is symmetric around (0.5, 0.5).
        for (int i = 1; i < 50; i++)
        {
            float x = i / 100f;
            Assert.Equal(1f, CanvasDrift.EaseInOut(x) + CanvasDrift.EaseInOut(1f - x), 3);
        }
        // Monotonic.
        float prev = 0f;
        for (int i = 1; i <= 100; i++)
        {
            float y = CanvasDrift.EaseInOut(i / 100f);
            Assert.True(y >= prev - 1e-4f);
            prev = y;
        }
        // Slow start: the curve is far below linear near the ends.
        Assert.True(CanvasDrift.EaseInOut(0.1f) < 0.05f);
        Assert.True(CanvasDrift.EaseInOut(0.9f) > 0.95f);
    }

    [Fact]
    public void Sample_HitsTheKeyframes()
    {
        // LaptopedUI: translate -2.6%/-1.6% of the 112% canvas = -2.912%/-1.792% of the screen.
        Assert.Equal(0.02912f, CanvasDrift.OffsetXFrac, 5);
        Assert.Equal(0.01792f, CanvasDrift.OffsetYFrac, 5);

        CanvasDrift.Sample(0, out float x0, out float y0, out float s0);
        Assert.Equal(-CanvasDrift.OffsetXFrac, x0, 5);
        Assert.Equal(-CanvasDrift.OffsetYFrac, y0, 5);
        Assert.Equal(1f, s0, 4);

        CanvasDrift.Sample(36, out float x1, out float y1, out float s1);
        Assert.Equal(CanvasDrift.OffsetXFrac, x1, 5);
        Assert.Equal(CanvasDrift.OffsetYFrac, y1, 5);
        Assert.Equal(1.05f, s1, 4);

        CanvasDrift.Sample(18, out float xm, out float ym, out float sm);
        Assert.Equal(0f, xm, 5);
        Assert.Equal(0f, ym, 5);
        Assert.Equal(1.025f, sm, 4);

        CanvasDrift.Sample(72, out float x2, out float y2, out float s2);
        Assert.Equal(x0, x2, 5);
        Assert.Equal(y0, y2, 5);
        Assert.Equal(s0, s2, 4);
    }

    [Fact]
    public void Sample_StaysInsideCoverageMargin()
    {
        for (int i = 0; i <= 400; i++)
        {
            CanvasDrift.Sample(i * 0.3, out float x, out float y, out float s);
            Assert.InRange(MathF.Abs(x), 0f, CanvasDrift.OffsetXFrac + 1e-5f);
            Assert.InRange(MathF.Abs(y), 0f, CanvasDrift.OffsetYFrac + 1e-5f);
            Assert.InRange(s, CanvasDrift.MinScale, CanvasDrift.MaxScale + 1e-5f);
        }
    }
}
