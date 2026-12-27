using System.Drawing;
using LaptopedWM.Core;
using Xunit;

namespace LaptopedWM.Tests;

public class WorkspaceCloakTests
{
    private sealed class FakeWindow
    {
        public IntPtr Hwnd;
        public int Pid = 42;
        public bool Visible = true;
        public bool Tool;
        public int Cloaked;
        public bool OnCurrent = true;
        public string Title = "win";
    }

    private sealed class FakeBackend : ICloakBackend
    {
        public readonly Dictionary<IntPtr, FakeWindow> Windows = new();
        public readonly List<(IntPtr Hwnd, bool Cloak)> Calls = new();
        public bool AllowCloak = true;

        public FakeWindow Add(long hwnd, int pid = 42, int cloaked = 0, bool onCurrent = true)
        {
            var w = new FakeWindow { Hwnd = (IntPtr)hwnd, Pid = pid, Cloaked = cloaked, OnCurrent = onCurrent };
            Windows[w.Hwnd] = w;
            return w;
        }

        public IReadOnlyList<WindowScanner.RawWindow> EnumerateTopLevel() =>
            Windows.Values.Select(w => new WindowScanner.RawWindow(
                w.Hwnd, w.Title, "Class", "app", w.Pid, w.Visible, w.Tool, true, w.Cloaked, w.OnCurrent)).ToList();

        public bool IsWindow(IntPtr hwnd) => Windows.ContainsKey(hwnd);
        public int GetCloakedFlags(IntPtr hwnd) => Windows.TryGetValue(hwnd, out var w) ? w.Cloaked : 0;
        public int GetProcessId(IntPtr hwnd) => Windows.TryGetValue(hwnd, out var w) ? w.Pid : 0;

        public bool SetCloak(IntPtr hwnd, bool cloak)
        {
            Calls.Add((hwnd, cloak));
            if (!AllowCloak) return false;
            if (Windows.TryGetValue(hwnd, out var w))
            {
                if (cloak) w.Cloaked = 1;
                else if (w.Cloaked == 1) w.Cloaked = 0;
            }
            return true;
        }
    }

    private static string TempPath() =>
        Path.Combine(Path.GetTempPath(), "lwm-cloak-" + Guid.NewGuid().ToString("N") + ".json");

    [Fact]
    public void Decide_FollowsTheOwnershipRules()
    {
        // Active workspace window not cloaked: leave alone.
        Assert.Equal(CloakAction.None, CloakPlanner.Decide(true, true, false, false, true));
        // Inactive workspace window not cloaked: cloak.
        Assert.Equal(CloakAction.Cloak, CloakPlanner.Decide(true, true, false, false, false));
        // Inactive window already hidden (ours or Windows'): leave.
        Assert.Equal(CloakAction.None, CloakPlanner.Decide(true, true, true, false, false));
        Assert.Equal(CloakAction.None, CloakPlanner.Decide(true, true, false, true, false));
        // Active window we cloaked: uncloak.
        Assert.Equal(CloakAction.Uncloak, CloakPlanner.Decide(true, true, true, false, true));
        // Active window cloaked by Windows/another owner: NEVER uncloak.
        Assert.Equal(CloakAction.None, CloakPlanner.Decide(true, true, false, true, true));
        // Other Win32 virtual desktop or hidden windows: never touch.
        Assert.Equal(CloakAction.None, CloakPlanner.Decide(true, false, false, false, false));
        Assert.Equal(CloakAction.None, CloakPlanner.Decide(false, true, true, false, true));
    }

    [Fact]
    public void ShouldRecoverCloak_RequiresSamePidAndCloakedWindow()
    {
        Assert.True(CloakPlanner.ShouldRecoverCloak(true, 42, 42, 1));
        Assert.False(CloakPlanner.ShouldRecoverCloak(false, 42, 42, 1));
        Assert.False(CloakPlanner.ShouldRecoverCloak(true, 42, 43, 1));
        Assert.False(CloakPlanner.ShouldRecoverCloak(true, 0, 42, 1));
        Assert.False(CloakPlanner.ShouldRecoverCloak(true, 42, 42, 0));
    }

    [Fact]
    public void Manager_CloaksInactiveWorkspaceWindows_AndUncloaksOnSwitch()
    {
        var backend = new FakeBackend();
        var w1 = backend.Add(0x100);
        var w2 = backend.Add(0x200);
        var manager = new WorkspaceCloakManager(TempPath(), backend);

        manager.SetWorkspaces(new[]
        {
            new WorkspaceCloakManager.WorkspaceInfo("ws1", "DISPLAY1", "One"),
            new WorkspaceCloakManager.WorkspaceInfo("ws2", "DISPLAY1", "Two"),
        }, "ws1");
        Assert.Empty(backend.Calls); // both auto-assigned to active ws1

        manager.AssignWindow(w2.Hwnd, "ws2");
        Assert.Equal(1, w2.Cloaked);
        Assert.Equal(0, w1.Cloaked);
        Assert.Contains((w2.Hwnd, true), backend.Calls);

        manager.SwitchWorkspace("ws2");
        Assert.Equal(0, w2.Cloaked);
        Assert.Equal(1, w1.Cloaked);
        Assert.Equal("ws2", manager.ActiveWorkspace);
        Assert.Equal(1, manager.CloakedCount);
    }

    [Fact]
    public void Manager_NeverTouchesWindowsCloakedByWindows()
    {
        var backend = new FakeBackend();
        var other = backend.Add(0x300, cloaked: 2, onCurrent: false); // cloaked by Windows, other virtual desktop
        var visibleForeign = backend.Add(0x400, cloaked: 2);         // cloaked by someone else on this desktop
        var manager = new WorkspaceCloakManager(TempPath(), backend);

        manager.SetWorkspaces(new[]
        {
            new WorkspaceCloakManager.WorkspaceInfo("ws1", "", "One"),
            new WorkspaceCloakManager.WorkspaceInfo("ws2", "", "Two"),
        }, "ws1");
        manager.SwitchWorkspace("ws2");

        Assert.Equal(2, other.Cloaked);
        Assert.Equal(2, visibleForeign.Cloaked);
        Assert.DoesNotContain(backend.Calls, c => c.Hwnd == other.Hwnd);
        Assert.DoesNotContain(backend.Calls, c => c.Hwnd == visibleForeign.Hwnd);
    }

    [Fact]
    public void Manager_UncloakAll_OnlyRestoresOurCloaks()
    {
        var backend = new FakeBackend();
        var ours = backend.Add(0x500);
        var foreign = backend.Add(0x600, cloaked: 2);
        var manager = new WorkspaceCloakManager(TempPath(), backend);

        manager.SetWorkspaces(new[]
        {
            new WorkspaceCloakManager.WorkspaceInfo("ws1", "", "One"),
            new WorkspaceCloakManager.WorkspaceInfo("ws2", "", "Two"),
        }, "ws1");
        manager.AssignWindow(ours.Hwnd, "ws2");
        Assert.Equal(1, ours.Cloaked);

        int restored = manager.UncloakAll();
        Assert.Equal(1, restored);
        Assert.Equal(0, ours.Cloaked);
        Assert.Equal(2, foreign.Cloaked);
        Assert.DoesNotContain(backend.Calls, c => c.Hwnd == foreign.Hwnd && !c.Cloak);
    }

    [Fact]
    public void Manager_PersistsCloaks_AndRecoversAtStartup()
    {
        string path = TempPath();
        var backend = new FakeBackend();
        var w = backend.Add(0x700, pid: 77);
        var manager = new WorkspaceCloakManager(path, backend);
        manager.SetWorkspaces(new[]
        {
            new WorkspaceCloakManager.WorkspaceInfo("ws1", "", "One"),
            new WorkspaceCloakManager.WorkspaceInfo("ws2", "", "Two"),
        }, "ws1");
        manager.AssignWindow(w.Hwnd, "ws2");
        Assert.Equal(1, w.Cloaked);
        Assert.True(File.Exists(path));
        Assert.Contains(((long)w.Hwnd).ToString(), File.ReadAllText(path));

        // Simulate a fresh process after a crash: the window is still cloaked by us.
        var backend2 = new FakeBackend();
        var w2 = backend2.Add(0x700, pid: 77, cloaked: 1);
        var manager2 = new WorkspaceCloakManager(path, backend2);
        Assert.Equal(1, manager2.RecoverAtStartup());
        Assert.Equal(0, w2.Cloaked);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void Manager_RecoverDiscardsStalePid()
    {
        string path = TempPath();
        File.WriteAllText(path, "[{\"hwnd\":2048,\"pid\":77}]");
        var backend = new FakeBackend();
        var w = backend.Add(0x800, pid: 99, cloaked: 1); // HWND reused by another process
        var manager = new WorkspaceCloakManager(path, backend);
        Assert.Equal(0, manager.RecoverAtStartup());
        Assert.Equal(1, w.Cloaked);
        Assert.Empty(backend.Calls);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void Manager_DestroyedCloakedWindow_IsDroppedSafely()
    {
        var backend = new FakeBackend();
        var w = backend.Add(0x900);
        var manager = new WorkspaceCloakManager(TempPath(), backend);
        manager.SetWorkspaces(new[]
        {
            new WorkspaceCloakManager.WorkspaceInfo("ws1", "", "One"),
            new WorkspaceCloakManager.WorkspaceInfo("ws2", "", "Two"),
        }, "ws1");
        manager.AssignWindow(w.Hwnd, "ws2");
        Assert.Equal(1, manager.CloakedCount);

        backend.Windows.Remove(w.Hwnd); // window destroyed
        manager.Reconcile();
        Assert.Equal(0, manager.CloakedCount);
    }

    [Fact]
    public void Manager_ShellRegistryReplacesDefaultWorkspace_WithoutCloakingEverything()
    {
        var backend = new FakeBackend();
        var w1 = backend.Add(0xB00);
        var w2 = backend.Add(0xB01);
        var manager = new WorkspaceCloakManager(TempPath(), backend);

        // Startup (before the shell connects): windows auto-assign to the "default" workspace.
        manager.Reconcile();
        Assert.Equal("default", manager.WorkspaceOf(w1.Hwnd));
        Assert.Equal(0, w1.Cloaked);

        // The shell registers its own workspace ids and makes ws1 active; existing windows must
        // migrate to ws1 instead of being cloaked as members of the vanished "default" workspace.
        manager.SetWorkspaces(new[]
        {
            new WorkspaceCloakManager.WorkspaceInfo("ws1", "DISPLAY1", "One"),
            new WorkspaceCloakManager.WorkspaceInfo("ws2", "DISPLAY1", "Two"),
        }, "ws1");
        Assert.Equal(0, w1.Cloaked);
        Assert.Equal(0, w2.Cloaked);
        Assert.Equal("ws1", manager.WorkspaceOf(w1.Hwnd));
        Assert.Equal("ws1", manager.WorkspaceOf(w2.Hwnd));
        Assert.DoesNotContain(backend.Calls, c => c.Cloak);
    }

    [Fact]
    public void Manager_SafeStartDisablesCloaking()
    {
        var backend = new FakeBackend();
        var w = backend.Add(0xA00);
        var manager = new WorkspaceCloakManager(TempPath(), backend);
        manager.DisableCloaking();
        manager.AssignWindow(w.Hwnd, "ws2");
        Assert.Equal(0, w.Cloaked);
        Assert.Empty(backend.Calls);
        Assert.False(manager.CloakingEnabled);
    }
}
