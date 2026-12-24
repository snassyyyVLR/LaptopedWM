using System.Text.Json;

namespace LaptopedWM.Core;

internal static class DrawStore
{
    private static readonly string Dir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LaptopedWM");
    private static readonly string FilePath = Path.Combine(Dir, "drawings.json");

    public static List<Stroke> Load()
    {
        try
        {
            string? json = AtomicFile.ReadAllTextOrBackup(FilePath);
            if (json == null) return new();
            return JsonSerializer.Deserialize<List<Stroke>>(json) ?? new();
        }
        catch (Exception ex) { Log.Ex("DrawStore.Load", ex); return new(); }
    }

    public static void Save(List<Stroke> strokes)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            AtomicFile.WriteAllText(FilePath, JsonSerializer.Serialize(strokes));
        }
        catch (Exception ex) { Log.Ex("DrawStore.Save", ex); }
    }
}
