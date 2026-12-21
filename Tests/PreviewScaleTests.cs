using LaptopedWM.Capture;
using Xunit;

namespace LaptopedWM.Tests;

public class PreviewScaleTests
{
    [Fact]
    public void ScaleSize_One_ReturnsSameSize()
    {
        Assert.Equal((1920, 1080), WindowCapture.ScaleSize(1920, 1080, 1f));
        Assert.Equal((1, 1), WindowCapture.ScaleSize(1, 1, 1f));
    }

    [Fact]
    public void ScaleSize_Half_HalvesBothDimensions()
    {
        Assert.Equal((960, 540), WindowCapture.ScaleSize(1920, 1080, 0.5f));
        Assert.Equal((640, 360), WindowCapture.ScaleSize(1280, 720, 0.5f));
    }

    [Fact]
    public void ScaleSize_RoundsHalfAwayFromZero()
    {
        // 101 * 0.5 = 50.5 -> 51, 51 * 0.5 = 25.5 -> 26
        Assert.Equal((51, 26), WindowCapture.ScaleSize(101, 51, 0.5f));
        // 15 * 0.25 = 3.75 -> 4, 14 * 0.25 = 3.5 -> 4
        Assert.Equal((4, 4), WindowCapture.ScaleSize(15, 14, 0.25f));
        // 9 * 0.25 = 2.25 -> 2, 7 * 0.25 = 1.75 -> 2
        Assert.Equal((2, 2), WindowCapture.ScaleSize(9, 7, 0.25f));
    }

    [Fact]
    public void ScaleSize_ClampsToMinimumOnePixel()
    {
        Assert.Equal((1, 1), WindowCapture.ScaleSize(1, 1, 0.25f));
        Assert.Equal((1, 1), WindowCapture.ScaleSize(3, 3, 0.25f));
        Assert.Equal((1, 1), WindowCapture.ScaleSize(2, 2, 0.25f));
        Assert.Equal((1, 1), WindowCapture.ScaleSize(0, 0, 1f));
    }

    [Fact]
    public void ScaleSize_NonPositiveOrNaNScale_ReturnsOneByOne()
    {
        Assert.Equal((1, 1), WindowCapture.ScaleSize(100, 100, 0f));
        Assert.Equal((1, 1), WindowCapture.ScaleSize(100, 100, -0.5f));
        Assert.Equal((1, 1), WindowCapture.ScaleSize(100, 100, float.NaN));
    }

    [Fact]
    public void ClampPreviewScale_ClampsToQuarterAndOne()
    {
        Assert.Equal(1f, WindowCapture.ClampPreviewScale(2f));
        Assert.Equal(1f, WindowCapture.ClampPreviewScale(1f));
        Assert.Equal(0.75f, WindowCapture.ClampPreviewScale(0.75f));
        Assert.Equal(0.5f, WindowCapture.ClampPreviewScale(0.5f));
        Assert.Equal(0.25f, WindowCapture.ClampPreviewScale(0.25f));
        Assert.Equal(0.25f, WindowCapture.ClampPreviewScale(0.1f));
        Assert.Equal(0.25f, WindowCapture.ClampPreviewScale(0f));
        Assert.Equal(0.25f, WindowCapture.ClampPreviewScale(-3f));
        Assert.Equal(1f, WindowCapture.ClampPreviewScale(float.NaN));
        Assert.Equal(1f, WindowCapture.ClampPreviewScale(float.PositiveInfinity));
        Assert.Equal(0.25f, WindowCapture.ClampPreviewScale(float.NegativeInfinity));
    }
}
