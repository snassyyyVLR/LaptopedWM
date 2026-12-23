using LaptopedWM.Core;
using Xunit;

namespace LaptopedWM.Tests;

public class TutorialStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "LaptopedWM-tutorial-tests-" + Guid.NewGuid().ToString("N"));
    private string FilePath => Path.Combine(_dir, "tutorial.json");

    public TutorialStoreTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    [Fact]
    public void MissingFileStartsAtStepZero()
    {
        Assert.Equal(0, TutorialStore.LoadStep(FilePath));
    }

    [Fact]
    public void StepRoundTripsAndPersists()
    {
        TutorialStore.SaveStep(FilePath, (int)TutorialStep.PanCanvas);
        Assert.Equal((int)TutorialStep.PanCanvas, TutorialStore.LoadStep(FilePath));

        TutorialStore.SaveStep(FilePath, (int)TutorialStep.CloseOverlay);
        Assert.Equal((int)TutorialStep.CloseOverlay, TutorialStore.LoadStep(FilePath));
    }

    [Fact]
    public void MarkDoneStaysDoneEvenIfStepIsLower()
    {
        TutorialStore.MarkDone(FilePath);
        Assert.Equal(TutorialStore.Done, TutorialStore.LoadStep(FilePath));
        TutorialStore.SaveStep(FilePath, 1);
        Assert.Equal(1, TutorialStore.LoadStep(FilePath));
    }

    [Fact]
    public void OutOfRangeStepsAreClamped()
    {
        TutorialStore.SaveStep(FilePath, 999);
        Assert.Equal(TutorialStore.Done, TutorialStore.LoadStep(FilePath));
        TutorialStore.SaveStep(FilePath, -5);
        Assert.Equal(0, TutorialStore.LoadStep(FilePath));
    }

    [Fact]
    public void CorruptFileFallsBackToStepZero()
    {
        File.WriteAllText(FilePath, "{not json");
        Assert.Equal(0, TutorialStore.LoadStep(FilePath));
    }
}
