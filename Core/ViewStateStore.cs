using System.Numerics;
using System.Text.Json;

namespace LaptopedWM.Core;

/// <summary>
/// Persisted canvas view state (bookmarked camera positions). Stored in
/// %APPDATA%\LaptopedWM\viewstate.json, same pattern as ThemeStore / LayoutStore.
/// </summary>
/// <summary>One card in the overlay's bookmark bar (preview + title of the bookmarked app).</summary>
internal readonly record struct BookmarkCard(int Slot, string Title, IntPtr Hwnd, string AppKey, Guid? DesktopId, bool IsOtherDesktop);

internal sealed class ViewStateData
{
    public Dictionary<string, Vector2> Bookmarks { get; set; } = new();

    /// <summary>Slot -> focused tile's AppKey at save time, so jumping to a bookmark also selects it.</summary>
    public Dictionary<string, string> Focus { get; set; } = new();

    /// <summary>Slot -> focused window's executable path (lets a bookmark find the app across virtual desktops).</summary>
    public Dictionary<string, string> FocusExe { get; set; } = new();

    /// <summary>Slot -> focused window title (disambiguates multiple windows of the same app).</summary>
    public Dictionary<string, string> FocusTitle { get; set; } = new();

    /// <summary>Slot -> virtual desktop ID where the focused tile lived at save time.</summary>
    public Dictionary<string, string> FocusDesktop { get; set; } = new();

    /// <summary>Slot -> true when the bookmark was saved while focusing a cross-desktop shelf preview.</summary>
    public Dictionary<string, bool> FocusShelf { get; set; } = new();

    /// <summary>Slot -> camera target offset relative to the focused tile center; keeps bookmarks
    /// following a tile when it is moved on the canvas.</summary>
    public Dictionary<string, Vector2> BookmarkOffset { get; set; } = new();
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
            string? json = AtomicFile.ReadAllTextOrBackup(file);
            if (json == null) return new ViewStateData();
            var data = JsonSerializer.Deserialize<ViewStateData>(json, Options);
            if (data == null) return new ViewStateData();
            data.Bookmarks ??= new Dictionary<string, Vector2>();
            data.Focus ??= new Dictionary<string, string>();
            data.FocusExe ??= new Dictionary<string, string>();
            data.FocusTitle ??= new Dictionary<string, string>();
            data.FocusDesktop ??= new Dictionary<string, string>();
            data.FocusShelf ??= new Dictionary<string, bool>();
            data.BookmarkOffset ??= new Dictionary<string, Vector2>();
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
            AtomicFile.WriteAllText(file, JsonSerializer.Serialize(data, Options));
        }
        catch (Exception ex)
        {
            Log.Ex("ViewStateStore.Save", ex);
        }
    }
}
