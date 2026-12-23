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
        try { Directory.CreateDirectory(destination); }
        catch (Exception ex) { Log.Ex("LegacyDataMigration.CopyDirectory", ex); return; }

        foreach (string file in Directory.EnumerateFiles(source))
        {
            string name = Path.GetFileName(file);
            if (name.Equals("PrinceWM.log", StringComparison.OrdinalIgnoreCase)) continue;
            // Per-file isolation: one unreadable/locked file must not abort the whole migration
            // and leave a half-migrated folder that later startup skips because it now exists.
            try
            {
                File.Copy(file, Path.Combine(destination, name), overwrite: false);
            }
            catch (IOException) when (File.Exists(Path.Combine(destination, name)))
            {
                // Already migrated in an earlier partial run.
            }
            catch (Exception ex) { Log.Ex("LegacyDataMigration.CopyFile", ex); }
        }
        foreach (string dir in Directory.EnumerateDirectories(source))
        {
            try { CopyDirectory(dir, Path.Combine(destination, Path.GetFileName(dir))); }
            catch (Exception ex) { Log.Ex("LegacyDataMigration.CopySubdirectory", ex); }
        }
    }
}
