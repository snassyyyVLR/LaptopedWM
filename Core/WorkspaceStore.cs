using System.Text.Json;

namespace LaptopedWM.Core;

internal static class WorkspaceStore
{
    private static readonly string Dir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LaptopedWM", "workspaces");

    public static List<Workspace> Load()
    {
        var list = new List<Workspace>();
        try
        {
            if (!Directory.Exists(Dir)) return list;
            void LoadFile(string file)
            {
                try
                {
                    string? json = AtomicFile.ReadAllTextOrBackup(file);
                    if (json == null) return;
                    var ws = JsonSerializer.Deserialize<Workspace>(json);
                    if (ws != null && ws.Members.Count >= 1) list.Add(ws);
                }
                catch (Exception ex) { Log.Ex("WorkspaceStore.Load.file", ex); }
            }
            foreach (var file in Directory.GetFiles(Dir, "*.json")) LoadFile(file);
            // Orphaned backups whose live workspace file is missing.
            foreach (var bak in Directory.GetFiles(Dir, "*.json.bak"))
            {
                string main = bak[..^4];
                if (!File.Exists(main)) LoadFile(main);
            }
        }
        catch (Exception ex) { Log.Ex("WorkspaceStore.Load", ex); }
        return list;
    }

    public static void SaveAll(List<Workspace> workspaces)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            var keep = new HashSet<string>();
            foreach (var ws in workspaces)
            {
                keep.Add(ws.Id);
                AtomicFile.WriteAllText(Path.Combine(Dir, ws.Id + ".json"), JsonSerializer.Serialize(ws));
            }
            foreach (var file in Directory.GetFiles(Dir, "*.json"))
            {
                string id = Path.GetFileNameWithoutExtension(file);
                if (!keep.Contains(id)) { try { File.Delete(file); } catch { } }
            }
        }
        catch (Exception ex) { Log.Ex("WorkspaceStore.SaveAll", ex); }
    }
}
