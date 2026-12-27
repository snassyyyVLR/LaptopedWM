using System.Text.Json.Nodes;
using LaptopedWM.Native;

namespace LaptopedWM.Core;

internal enum CloakAction { None, Cloak, Uncloak }

/// <summary>Pure decisions for workspace cloaking (unit-tested without real windows).</summary>
internal static class CloakPlanner
{
    /// <summary>Decides whether the WM layer should cloak or uncloak a window for the active
    /// workspace. Only windows we cloaked ourselves are ever uncloaked; windows cloaked by Windows
    /// or another owner are left alone. Windows on another Win32 virtual desktop and ineligible
    /// windows are never touched.</summary>
    public static CloakAction Decide(bool eligible, bool onCurrentDesktop, bool cloakedByUs,
        bool cloakedByOther, bool shouldShow)
    {
        if (!eligible || !onCurrentDesktop) return CloakAction.None;
        if (shouldShow) return cloakedByUs ? CloakAction.Uncloak : CloakAction.None;
        if (cloakedByUs || cloakedByOther) return CloakAction.None;
        return CloakAction.Cloak;
    }

    /// <summary>True when a persisted recovery entry still refers to the same window we cloaked
    /// (same HWND and process, and the window is cloaked). Stale/reused HWNDs are discarded.</summary>
    public static bool ShouldRecoverCloak(bool isWindow, int savedPid, int currentPid, int cloakedFlags) =>
        isWindow && savedPid != 0 && savedPid == currentPid && cloakedFlags != 0;
}

/// <summary>OS boundary for the workspace cloak manager, injectable so tests never touch real
/// windows.</summary>
internal interface ICloakBackend
{
    IReadOnlyList<WindowScanner.RawWindow> EnumerateTopLevel();
    bool IsWindow(IntPtr hwnd);
    int GetCloakedFlags(IntPtr hwnd);
    int GetProcessId(IntPtr hwnd);
    bool SetCloak(IntPtr hwnd, bool cloak);
}

internal sealed class Win32CloakBackend : ICloakBackend
{
    public IReadOnlyList<WindowScanner.RawWindow> EnumerateTopLevel() => WindowScanner.EnumerateTopLevel();

    public bool IsWindow(IntPtr hwnd) => NativeMethods.IsWindow(hwnd);

    public int GetCloakedFlags(IntPtr hwnd)
    {
        int cloaked = 0;
        NativeMethods.DwmGetWindowAttribute(hwnd, NativeMethods.DWMWA_CLOAKED, out cloaked, sizeof(int));
        return cloaked;
    }

    public int GetProcessId(IntPtr hwnd)
    {
        NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
        return (int)pid;
    }

    public bool SetCloak(IntPtr hwnd, bool cloak) => WindowCloak.SetCloaked(hwnd, cloak);
}

/// <summary>Owns workspace membership and hides windows of inactive workspaces with
/// DwmSetWindowAttribute(DWMWA_CLOAK). Only windows this manager cloaked are ever uncloaked;
/// windows cloaked by Windows (other Win32 virtual desktop) or another owner are left untouched.
/// The currently-cloaked HWNDs are persisted to %APPDATA%\LaptopedWM\workspaces-cloak.json so a
/// crash/restart can uncloak leftovers at startup (RecoverAtStartup) and on exit (UncloakAll).
/// Safe-start disables cloaking entirely.</summary>
internal sealed class WorkspaceCloakManager
{
    public sealed record WorkspaceInfo(string Id, string Monitor, string Name);

    private readonly List<WorkspaceInfo> _workspaces = new();
    private readonly Dictionary<IntPtr, string> _assignment = new();
    private readonly HashSet<IntPtr> _explicitAssignments = new();
    private readonly HashSet<IntPtr> _ourCloaks = new();
    private readonly string _recoveryPath;
    private readonly ICloakBackend _backend;
    private string _active = "default";
    private bool _cloakingEnabled = true;

    public WorkspaceCloakManager(string? recoveryPath = null, ICloakBackend? backend = null)
    {
        _backend = backend ?? new Win32CloakBackend();
        _recoveryPath = recoveryPath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LaptopedWM", "workspaces-cloak.json");
    }

    public string ActiveWorkspace => _active;
    public IReadOnlyList<WorkspaceInfo> Workspaces => _workspaces;
    public int CloakedCount => _ourCloaks.Count;
    public bool CloakingEnabled => _cloakingEnabled;

    public string? WorkspaceOf(IntPtr hwnd) =>
        _assignment.TryGetValue(hwnd, out string? ws) ? ws : null;

    public void DisableCloaking() => _cloakingEnabled = false;

    public void SetWorkspaces(IEnumerable<WorkspaceInfo> workspaces, string? active)
    {
        _workspaces.Clear();
        _workspaces.AddRange(workspaces);
        if (!string.IsNullOrWhiteSpace(active)) _active = active.Trim();
        _cloakingEnabled = true;
        Reconcile();
    }

    public void SwitchWorkspace(string id)
    {
        id = id.Trim();
        if (id.Length == 0) throw new InvalidOperationException("workspace id is empty");
        _active = id;
        _cloakingEnabled = true;
        Reconcile();
    }

    public void AssignWindow(IntPtr hwnd, string workspace)
    {
        workspace = workspace.Trim();
        if (workspace.Length == 0) throw new InvalidOperationException("workspace id is empty");
        _assignment[hwnd] = workspace;
        _explicitAssignments.Add(hwnd);
        Reconcile();
    }

    private bool IsKnownWorkspace(string id)
    {
        if (string.Equals(id, _active, StringComparison.OrdinalIgnoreCase)) return true;
        foreach (var w in _workspaces)
            if (string.Equals(w.Id, id, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>Reconciles real top-level windows against the active workspace: cloaks windows
    /// assigned to another workspace, uncloaks windows of the active workspace that we cloaked,
    /// and drops destroyed windows from the tracked sets.</summary>
    public void Reconcile()
    {
        if (!_cloakingEnabled) return;
        try
        {
            var windows = _backend.EnumerateTopLevel();
            var live = new HashSet<IntPtr>();
            bool persistDirty = false;

            foreach (var w in windows)
            {
                live.Add(w.Hwnd);
                bool cloakedByUs = _ourCloaks.Contains(w.Hwnd);
                bool cloakedByOther = w.CloakedFlags != 0 && !cloakedByUs;
                bool onCurrentDesktop = w.OnCurrentDesktop != false;

                // Windows on other Win32 virtual desktops are managed by Windows; wait until they
                // appear on the current desktop before assigning/cloaking them.
                if (!onCurrentDesktop && !cloakedByUs) continue;

                if (!_assignment.TryGetValue(w.Hwnd, out string? ws))
                {
                    ws = _active;
                    _assignment[w.Hwnd] = ws;
                }
                else if (!_explicitAssignments.Contains(w.Hwnd) && !IsKnownWorkspace(ws))
                {
                    // Auto-assigned to a workspace that no longer exists in the shell's registry
                    // (e.g. the pre-shell "default" before set-workspaces arrived, or a renamed
                    // workspace): adopt the active workspace instead of hiding the window.
                    ws = _active;
                    _assignment[w.Hwnd] = ws;
                }

                bool eligible = w.Visible && !w.IsToolWindow;
                bool shouldShow = string.Equals(ws, _active, StringComparison.OrdinalIgnoreCase);
                CloakAction action = CloakPlanner.Decide(eligible, onCurrentDesktop, cloakedByUs, cloakedByOther, shouldShow);
                if (action == CloakAction.Cloak)
                {
                    if (_backend.SetCloak(w.Hwnd, true))
                    {
                        _ourCloaks.Add(w.Hwnd);
                        persistDirty = true;
                    }
                }
                else if (action == CloakAction.Uncloak)
                {
                    _backend.SetCloak(w.Hwnd, false);
                    _ourCloaks.Remove(w.Hwnd);
                    persistDirty = true;
                }
            }

            // Windows we cloaked that no longer pass the enumeration filter: uncloak if still alive
            // (never leave a live window hidden), then drop from the tracking sets.
            foreach (var h in _ourCloaks.Where(h => !live.Contains(h)).ToList())
            {
                if (_backend.IsWindow(h)) _backend.SetCloak(h, false);
                _ourCloaks.Remove(h);
                persistDirty = true;
            }
            foreach (var h in _assignment.Keys.Where(h => !live.Contains(h)).ToList())
                _assignment.Remove(h);
            _explicitAssignments.RemoveWhere(h => !live.Contains(h));

            if (persistDirty) PersistCloaks();
        }
        catch (Exception ex) { Log.Ex("WorkspaceCloak.Reconcile", ex); }
    }

    /// <summary>Uncloaks every window we cloaked and clears the recovery state (used on exit and
    /// by the shell's uncloak-all recovery command). Leaves windows cloaked by others untouched.</summary>
    public int UncloakAll()
    {
        int restored = 0;
        foreach (var h in _ourCloaks.ToList())
        {
            try
            {
                if (_backend.IsWindow(h) && _backend.SetCloak(h, false)) restored++;
            }
            catch { }
            _ourCloaks.Remove(h);
        }
        DeletePersist();
        return restored;
    }

    /// <summary>Startup crash recovery: uncloaks windows recorded in the persisted recovery file
    /// from a previous process that died while windows were cloaked. Returns how many were shown.</summary>
    public int RecoverAtStartup()
    {
        int restored = 0;
        try
        {
            if (!File.Exists(_recoveryPath)) return 0;
            var arr = JsonNode.Parse(File.ReadAllText(_recoveryPath)) as JsonArray;
            if (arr != null)
            {
                foreach (var node in arr)
                {
                    if (node is not JsonObject o) continue;
                    long rawHwnd = JsonLong(o["hwnd"]);
                    int pid = (int)JsonLong(o["pid"]);
                    IntPtr hwnd = (IntPtr)rawHwnd;
                    if (hwnd == IntPtr.Zero) continue;

                    bool isWindow = _backend.IsWindow(hwnd);
                    int cloaked = isWindow ? _backend.GetCloakedFlags(hwnd) : 0;
                    int currentPid = isWindow ? _backend.GetProcessId(hwnd) : 0;
                    if (CloakPlanner.ShouldRecoverCloak(isWindow, pid, currentPid, cloaked) &&
                        _backend.SetCloak(hwnd, false))
                        restored++;
                }
            }
            DeletePersist();
        }
        catch (Exception ex) { Log.Ex("WorkspaceCloak.Recover", ex); }
        return restored;
    }

    private static long JsonLong(JsonNode? node)
    {
        try { return node == null ? 0 : (long)Math.Round(node.GetValue<double>()); }
        catch { return 0; }
    }

    private void PersistCloaks()
    {
        try
        {
            var arr = new JsonArray();
            foreach (var h in _ourCloaks)
            {
                if (!_backend.IsWindow(h)) continue;
                arr.Add(new JsonObject { ["hwnd"] = (long)h, ["pid"] = _backend.GetProcessId(h) });
            }
            if (arr.Count == 0)
            {
                DeletePersist();
                return;
            }
            AtomicFile.WriteAllText(_recoveryPath, arr.ToJsonString());
        }
        catch (Exception ex) { Log.Ex("WorkspaceCloak.Persist", ex); }
    }

    private void DeletePersist()
    {
        try
        {
            if (File.Exists(_recoveryPath)) File.Delete(_recoveryPath);
            string bak = _recoveryPath + ".bak";
            if (File.Exists(bak)) File.Delete(bak);
        }
        catch { }
    }
}
