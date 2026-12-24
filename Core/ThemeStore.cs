using System.Text.Json;

namespace LaptopedWM.Core;

internal static class ThemeStore
{
    private static readonly string Dir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LaptopedWM");
    private static readonly string FilePath = Path.Combine(Dir, "theme.json");

    public static Theme Load()
    {
        try
        {
            string? json = AtomicFile.ReadAllTextOrBackup(FilePath);
            if (json != null)
            {
                var theme = JsonSerializer.Deserialize<Theme>(json) ?? new Theme();
                theme.EnsureShortcuts();
                theme.NormalizeFullRateApps();
                return theme;
            }
        }
        catch (Exception ex)
        {
            Log.Ex("ThemeStore.Load", ex);
        }
        return new Theme();
    }

    public static void Save(Theme theme)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            AtomicFile.WriteAllText(FilePath, JsonSerializer.Serialize(theme));
        }
        catch (Exception ex)
        {
            Log.Ex("ThemeStore.Save", ex);
        }
    }
}
