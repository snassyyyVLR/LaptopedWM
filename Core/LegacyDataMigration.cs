namespace LaptopedWM.Core;

/// <summary>
/// One-time, best-effort copy of settings from PrinceWM's %APPDATA% folder into LaptopedWM's
/// folder on first launch, so an existing layout/pins/workspaces setup carries over.
/// </summary>
internal static class LegacyDataMigration
{
    public static void Run()
    {
        try
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string oldDir = Path.Combine(appData, "PrinceWM");
            string newDir = Path.Combine(appData, "LaptopedWM");
            if (!Directory.Exists(oldDir) || Directory.Exists(newDir)) return;

            CopyDirectory(oldDir, newDir);
            Log.Write("Migrated settings from %APPDATA%\\PrinceWM");
        }
        catch (Exception ex)
        {
            Log.Ex("LegacyDataMigration", ex);
        }
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (string file in Directory.EnumerateFiles(source))
        {
            string name = Path.GetFileName(file);
            if (name.Equals("PrinceWM.log", StringComparison.OrdinalIgnoreCase)) continue;
            File.Copy(file, Path.Combine(destination, name), overwrite: false);
        }
        foreach (string dir in Directory.EnumerateDirectories(source))
        {
            CopyDirectory(dir, Path.Combine(destination, Path.GetFileName(dir)));
        }
    }
}
