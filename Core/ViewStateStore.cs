using System.Numerics;
using System.Text.Json;

namespace LaptopedWM.Core;

/// <summary>
/// Persisted canvas view state (bookmarked camera positions). Stored in
/// %APPDATA%\LaptopedWM\viewstate.json, same pattern as ThemeStore / LayoutStore.
/// </summary>
internal sealed class ViewStateData
{
    public Dictionary<string, Vector2> Bookmarks { get; set; } = new();
}

internal static class ViewStateStore
{
    private static readonly string Dir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LaptopedWM");
    private static readonly string FilePath = Path.Combine(Dir, "viewstate.json");

    // System.Numerics.Vector2 exposes X/Y as public fields (not properties), so IncludeFields is
    // required; without it every bookmark would serialize as {}.
    private static readonly JsonSerializerOptions Options = new()
    {
        IncludeFields = true,
        WriteIndented = true,
    };

    public static ViewStateData Load(string? path = null)
    {
        try
        {
            string file = path ?? FilePath;
            if (!File.Exists(file)) return new ViewStateData();
            string json = File.ReadAllText(file);
            var data = JsonSerializer.Deserialize<ViewStateData>(json, Options);
            if (data == null) return new ViewStateData();
            data.Bookmarks ??= new Dictionary<string, Vector2>();
            return data;
        }
        catch (Exception ex)
        {
            Log.Ex("ViewStateStore.Load", ex);
            return new ViewStateData();
        }
    }

    public static void Save(ViewStateData data, string? path = null)
    {
        try
        {
            string file = path ?? FilePath;
            string? dir = Path.GetDirectoryName(file);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(file, JsonSerializer.Serialize(data, Options));
        }
        catch (Exception ex)
        {
            Log.Ex("ViewStateStore.Save", ex);
        }
    }
}
