using System.Text.Json;

namespace LaptopedWM.Core;

internal static class WidgetStore
{
    private static readonly string Dir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LaptopedWM");
    private static readonly string FilePath = Path.Combine(Dir, "widgets.json");

    public static List<Widget> Load()
    {
        try
        {
            string? json = AtomicFile.ReadAllTextOrBackup(FilePath);
            if (json == null) return new();
            var list = JsonSerializer.Deserialize<List<Widget>>(json);
            if (list == null) return new();
            foreach (var w in list)
            {
                w.Checklist ??= new();
                w.QuickLaunch ??= new();
                if (string.IsNullOrEmpty(w.Id)) w.Id = Guid.NewGuid().ToString("N");
                w.W = MathF.Max(WidgetLayout.MinWidth, w.W);
                w.H = MathF.Max(WidgetLayout.MinHeight, w.H);
            }
            return list;
        }
        catch (Exception ex)
        {
            Log.Ex("WidgetStore.Load", ex);
            return new();
        }
    }

    public static void Save(List<Widget> widgets)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            AtomicFile.WriteAllText(FilePath, JsonSerializer.Serialize(widgets));
        }
        catch (Exception ex) { Log.Ex("WidgetStore.Save", ex); }
    }
}
