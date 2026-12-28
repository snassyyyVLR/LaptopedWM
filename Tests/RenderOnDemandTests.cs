using Xunit;

namespace LaptopedWM.Tests;

public class RenderOnDemandTests
{
    [Fact]
    public void StaticFullRateCanvas_DoesNotRenderWithoutNewFrames()
    {
        // Full-rate polling must not force redraws; only a new capture frame / input / animation /
        // the 250 ms fallback requests a render.
        Assert.False(OverlayForm.ShouldRenderFrame(captureChanged: false, renderDirty: false,
            animating: false, sinceRenderMs: 100.0));
    }

    [Fact]
    public void RenderRequested_ByEachTrigger()
    {
        Assert.True(OverlayForm.ShouldRenderFrame(true, false, false, 0));
        Assert.True(OverlayForm.ShouldRenderFrame(false, true, false, 0));
        Assert.True(OverlayForm.ShouldRenderFrame(false, false, true, 0));
        Assert.True(OverlayForm.ShouldRenderFrame(false, false, false, 250.0));
        Assert.False(OverlayForm.ShouldRenderFrame(false, false, false, 249.9));
    }

    [Fact]
    public void IdleFrameInterval_MatchesCaptureCadence()
    {
        Assert.Equal(33.0, OverlayForm.IdleFrameIntervalMs(batterySaver: false));
        Assert.Equal(100.0, OverlayForm.IdleFrameIntervalMs(batterySaver: true));
    }

    [Fact]
    public void IdleRenderInterval_AnimatesAt10FpsUnlessReduced()
    {
        Assert.Equal(100.0, OverlayForm.IdleRenderIntervalMs(shaderDriftActive: true, batterySaverOrFullscreen: false));
        Assert.Equal(250.0, OverlayForm.IdleRenderIntervalMs(shaderDriftActive: false, batterySaverOrFullscreen: false));
        Assert.Equal(250.0, OverlayForm.IdleRenderIntervalMs(shaderDriftActive: true, batterySaverOrFullscreen: true));
        Assert.True(OverlayForm.ShouldRenderFrame(false, false, false, sinceRenderMs: 100.0, idleIntervalMs: 100.0));
        Assert.False(OverlayForm.ShouldRenderFrame(false, false, false, sinceRenderMs: 99.9, idleIntervalMs: 100.0));
    }
}
