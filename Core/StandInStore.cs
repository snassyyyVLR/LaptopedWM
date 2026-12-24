using System.Text.Json;

namespace LaptopedWM.Core;

internal static class StandInStore
{
    private static readonly string Dir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LaptopedWM");
    private static readonly string FilePath = Path.Combine(Dir, "standins.json");

    public static List<StandIn> Load() => Load(FilePath);

    public static void Save(List<StandIn> standIns) => Save(standIns, FilePath);

    internal static List<StandIn> Load(string path)
    {
        try
        {
            string? json = AtomicFile.ReadAllTextOrBackup(path);
            if (json == null) return new();
            var list = JsonSerializer.Deserialize<List<StandIn>>(json);
            if (list == null) return new();
            list.RemoveAll(s => s == null);
            foreach (var s in list)
            {
                s.AppKey ??= "";
                s.Title ??= "";
                s.ExePath ??= "";
                s.DesktopId ??= "";
                if (string.IsNullOrEmpty(s.Id)) s.Id = Guid.NewGuid().ToString("N");
                s.W = MathF.Max(StandIn.MinWidth, s.W);
                s.H = MathF.Max(StandIn.MinHeight, s.H);
            }
            return list;
        }
        catch (Exception ex)
        {
            Log.Ex("StandInStore.Load", ex);
            return new();
        }
    }

    internal static void Save(List<StandIn> standIns, string path)
    {
        try
        {
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            AtomicFile.WriteAllText(path, JsonSerializer.Serialize(standIns ?? new List<StandIn>()));
        }
        catch (Exception ex) { Log.Ex("StandInStore.Save", ex); }
    }
}
