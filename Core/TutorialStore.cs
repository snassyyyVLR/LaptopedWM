using System.Text.Json;

namespace LaptopedWM.Core;

internal enum TutorialStep
{
    DragTile = 0,
    PanCanvas = 1,
    SwitchWindow = 2,
    CloseOverlay = 3,
}

/// <summary>
/// Persisted progress for the first-run interactive tutorial. A missing file means "not started";
/// once every step (or Skip) is done the file stores Done=true so the tutorial never returns.
/// </summary>
internal static class TutorialStore
{
    public const int StepCount = (int)TutorialStep.CloseOverlay + 1;
    public const int Done = StepCount;

    private static readonly string Dir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LaptopedWM");
    private static readonly string FilePath = Path.Combine(Dir, "tutorial.json");

    private sealed class Data
    {
        public int Step { get; set; }
        public bool Done { get; set; }
    }

    public static int LoadStep() => LoadStep(FilePath);

    internal static int LoadStep(string path)
    {
        try
        {
            string? json = AtomicFile.ReadAllTextOrBackup(path);
            if (json == null) return 0;
            var data = JsonSerializer.Deserialize<Data>(json);
            if (data == null || data.Done) return Done;
            return Math.Clamp(data.Step, 0, Done);
        }
        catch (Exception ex)
        {
            Log.Ex("TutorialStore.Load", ex);
            return 0;
        }
    }

    public static void SaveStep(int step) => SaveStep(FilePath, step);

    internal static void SaveStep(string path, int step)
    {
        step = Math.Clamp(step, 0, Done);
        try
        {
            AtomicFile.WriteAllText(path, JsonSerializer.Serialize(new Data { Step = step, Done = step >= Done }));
        }
        catch (Exception ex) { Log.Ex("TutorialStore.Save", ex); }
    }

    public static void MarkDone() => SaveStep(Done);

    internal static void MarkDone(string path) => SaveStep(path, Done);
}
