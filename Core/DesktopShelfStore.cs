using System.Numerics;
using System.Text.Json;

namespace LaptopedWM.Core;

/// <summary>Remembers where the user dragged each "other virtual desktop" shelf group (keyed by
/// desktop id) so the group stays where it was placed instead of snapping back to the right of
/// the current canvas.</summary>
internal static class DesktopShelfStore
{
    private static readonly string Dir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LaptopedWM");
    private static readonly string FilePath = Path.Combine(Dir, "desktop-shelf.json");

    public static Dictionary<string, Vector2> Load()
    {
        try
        {
            string? json = AtomicFile.ReadAllTextOrBackup(FilePath);
            if (json == null) return new();
            var raw = JsonSerializer.Deserialize<Dictionary<string, float[]>>(json);
            if (raw == null) return new();
            var dict = new Dictionary<string, Vector2>();
            foreach (var (k, v) in raw)
                if (v.Length == 2) dict[k] = new Vector2(v[0], v[1]);
            return dict;
        }
        catch (Exception ex)
        {
            Log.Ex("DesktopShelfStore.Load", ex);
            return new();
        }
    }

    public static void Save(Dictionary<string, Vector2> positions)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            var raw = new Dictionary<string, float[]>();
            foreach (var (k, v) in positions)
                raw[k] = new[] { v.X, v.Y };
            AtomicFile.WriteAllText(FilePath, JsonSerializer.Serialize(raw));
        }
        catch (Exception ex)
        {
            Log.Ex("DesktopShelfStore.Save", ex);
        }
    }
}
