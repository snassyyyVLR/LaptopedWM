using System.Text.Json;

namespace LaptopedWM.Core;

/// <summary>
/// Infinite-canvas shader backgrounds shared with LaptopedUI's shader wallpapers
/// (laptoped-rose-quartz / laptoped-midnight-violet). The field is a pure function of canvas
/// position, so it covers the whole canvas without repeating. The theme can pick one explicitly
/// or follow LaptopedUI's active virtual-desktop wallpaper.
/// </summary>
internal static class CanvasShaders
{
    public const string FollowShell = "laptopedui";
    public const string RoseQuartz = "rose-quartz";
    public const string MidnightViolet = "midnight-violet";
    public const string Default = FollowShell;

    public static readonly (string Value, string Label)[] Options =
    {
        (FollowShell, "Follow LaptopedUI"),
        (RoseQuartz, "Rose Quartz"),
        (MidnightViolet, "Midnight Violet"),
        ("", "Off"),
    };

    private static readonly object _lock = new();
    private static string _shellCache = "";
    private static long _shellCacheTicks;
    private static bool _shellErrorLogged;
    private const double ShellCacheSeconds = 2.0;

    /// <summary>Palette to render, or "" when the canvas keeps its normal solid/desktop wallpaper
    /// background.</summary>
    public static string Resolve(Theme theme)
    {
        string pick = (theme.CanvasShader ?? "").Trim();
        if (pick.Length == 0) return "";
        if (pick.Equals(FollowShell, StringComparison.OrdinalIgnoreCase) ||
            pick.Equals("auto", StringComparison.OrdinalIgnoreCase))
            return FromShellWallpaper();
        if (pick.Equals(RoseQuartz, StringComparison.OrdinalIgnoreCase)) return RoseQuartz;
        if (pick.Equals(MidnightViolet, StringComparison.OrdinalIgnoreCase)) return MidnightViolet;
        return "";
    }

    public static bool IsActive(Theme theme) => Resolve(theme).Length > 0;

    /// <summary>Maps LaptopedUI's active workspace wallpaper id
    /// (%LOCALAPPDATA%\com.laptoped.ui\workspaces2.json) to one of the two canvas shaders.</summary>
    public static string FromShellWallpaper()
    {
        lock (_lock)
        {
            double age = (Environment.TickCount64 - _shellCacheTicks) / 1000.0;
            if (_shellCacheTicks != 0 && age < ShellCacheSeconds) return _shellCache;
            _shellCacheTicks = Environment.TickCount64;
            _shellCache = "";
            try
            {
                string path = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "com.laptoped.ui", "workspaces2.json");
                if (!File.Exists(path)) return _shellCache;
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                string? found = FindWallpaper(doc.RootElement);
                if (found != null)
                {
                    if (found.Contains("midnight-violet", StringComparison.OrdinalIgnoreCase)) _shellCache = MidnightViolet;
                    else if (found.Contains("rose-quartz", StringComparison.OrdinalIgnoreCase)) _shellCache = RoseQuartz;
                }
            }
            catch (Exception ex)
            {
                if (!_shellErrorLogged) { _shellErrorLogged = true; Log.Ex("CanvasShaders.FromShellWallpaper", ex); }
            }
            return _shellCache;
        }
    }

    private static string? FindWallpaper(JsonElement e)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var p in e.EnumerateObject())
                {
                    if (p.NameEquals("wallpaper") && p.Value.ValueKind == JsonValueKind.String)
                        return p.Value.GetString();
                    string? nested = FindWallpaper(p.Value);
                    if (nested != null) return nested;
                }
                break;
            case JsonValueKind.Array:
                foreach (var item in e.EnumerateArray())
                {
                    string? nested = FindWallpaper(item);
                    if (nested != null) return nested;
                }
                break;
        }
        return null;
    }
}
