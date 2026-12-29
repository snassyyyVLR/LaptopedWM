using System.Collections.Concurrent;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using LaptopedWM.Native;
using static LaptopedWM.Native.NativeMethods;

namespace LaptopedWM.Core;

internal static class WindowScanner
{

    private static readonly HashSet<string> ClassBlocklist = new(StringComparer.Ordinal)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "Windows.UI.Core.CoreWindow",
        "XamlExplorerHostIslandWindow",
        "ForegroundStaging",
        "MSCTFIME UI",
        "Default IME",
    };

    // Third-party shell surfaces (LaptopedUI / Seelen) and our own process's windows are never
    // part of the window list. Explorer's shell classes are in ClassBlocklist, so this works both
    // with the stock explorer shell and in an explorer-less session where LaptopedUI is the shell.
    private static readonly HashSet<string> ProcessBlocklist = new(StringComparer.OrdinalIgnoreCase)
    {
        "seelen-ui",
        "LaptopedUI",
        "slu-service",
        "LaptopedWM",
    };

    public static List<WindowItem> Scan(IntPtr selfHwnd, bool includeMinimized = true,
    Dictionary<string, Vector2>? sizeCache = null)
    {
        var results = new List<WindowItem>();
        IntPtr shell = GetShellWindow();
        Guid? currentDesktop = VirtualDesktop.ReadDesktopOrder().current;

        EnumWindows((hWnd, _) =>
        {
            if (hWnd == selfHwnd) return true;
            if (hWnd == shell) return true;
            if (!IsWindowVisible(hWnd)) return true;

            int len = GetWindowTextLength(hWnd);
            if (len == 0) return true;

            long exStyle = GetWindowLongPtr(hWnd, GWL_EXSTYLE).ToInt64();
            bool toolWindow = (exStyle & WS_EX_TOOLWINDOW) != 0;
            bool appWindow = (exStyle & WS_EX_APPWINDOW) != 0;
            if (toolWindow && !appWindow) return true;

            if (!appWindow)
            {
                IntPtr root = GetAncestor(hWnd, GA_ROOTOWNER);
                if (LastVisibleActivePopup(root) != hWnd) return true;
            }

            if (IsCloaked(hWnd)) return true;

            string cls = GetClass(hWnd);
            if (ClassBlocklist.Contains(cls)) return true;

            string title = GetTitle(hWnd, len);
            if (string.IsNullOrWhiteSpace(title)) return true;

            if (ProcessBlocklist.Contains(ProcessNameOf(hWnd))) return true;

            // Only current-desktop windows take part in the canvas layout/collision. Windows on
            // other virtual desktops are listed separately (ScanOtherDesktops) as shelf previews;
            // letting one slip in here used to push new windows far apart.
            // IsWindowOnCurrentVirtualDesktop is authoritative (also true for windows pinned to
            // all desktops); the registry CurrentVirtualDesktop can lag behind shell-initiated
            // desktop switches, so only fall back to it when the COM query has no answer.
            bool? onCurrentDesktop = VirtualDesktop.IsWindowOnCurrentDesktop(hWnd);
            Guid? winDesktop = VirtualDesktop.GetWindowDesktopId(hWnd);
            if (onCurrentDesktop == false) return true;
            if (onCurrentDesktop == null && currentDesktop.HasValue && winDesktop.HasValue &&
                winDesktop.Value != currentDesktop.Value)
                return true;

            bool minimized = IsIconic(hWnd);
            if (minimized && !includeMinimized) return true;

            int x, y, w, h;
            if (minimized)
            {

                var wp = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
                if (GetWindowPlacement(hWnd, ref wp))
                {
                    RECT nr = wp.rcNormalPosition;
                    x = nr.Left; y = nr.Top; w = nr.Width; h = nr.Height;
                }
                else { x = 0; y = 0; w = 960; h = 600; }
            }
            else
            {
                RECT r;
                if (GetExtendedFrameBounds(hWnd, out RECT efb) && efb.Width > 0 && efb.Height > 0)
                    r = efb;
                else if (!GetWindowRect(hWnd, out r)) return true;
                x = r.Left; y = r.Top; w = r.Width; h = r.Height;
            }
            if (w <= 0 || h <= 0) { w = 960; h = 600; }

            string appKey = $"{ProcessNameOf(hWnd)}|{cls}";

            var size = new Vector2(w, h);
            if (sizeCache != null)
            {
                bool sane = w >= 150 && h >= 120 && w <= 16000 && h <= 16000;
                bool hasGood = sizeCache.TryGetValue(appKey, out var good);
                if (!minimized && sane) sizeCache[appKey] = size;
                else if (hasGood) size = good;
                else if (sane) sizeCache[appKey] = size;
            }

            results.Add(new WindowItem
            {
                Hwnd = hWnd,
                Title = title,
                AppKey = appKey,
                Key = $"{appKey}|{title}",
                WorldPos = new Vector2(x, y),
                WorldSize = size,
                IsMinimized = minimized,
                DesktopId = onCurrentDesktop == true && winDesktop.HasValue && currentDesktop.HasValue &&
                            winDesktop.Value != currentDesktop.Value
                    ? currentDesktop // pinned to all desktops: keep it on the desktop being shown
                    : (winDesktop ?? currentDesktop),
            });
            return true;
        }, IntPtr.Zero);

        return results;
    }

    public static string AppKeyForWindow(IntPtr hwnd) => $"{ProcessNameOf(hwnd)}|{GetClass(hwnd)}";

    /// <summary>Executable name without directory or ".exe" (e.g. "chrome", "vlc").</summary>
    public static string ProcessNameForWindow(IntPtr hwnd) => ProcessNameOf(hwnd);

    /// <summary>Current title of a top-level window (empty when it has none / is gone).</summary>
    public static string TitleForWindow(IntPtr hwnd)
    {
        try
        {
            int len = GetWindowTextLength(hwnd);
            return len > 0 ? GetTitle(hwnd, len) : "";
        }
        catch { return ""; }
    }

    public static int ProcessIdOf(IntPtr hwnd)
    {
        try
        {
            if (hwnd == IntPtr.Zero) return 0;
            GetWindowThreadProcessId(hwnd, out uint pid);
            return (int)pid;
        }
        catch { return 0; }
    }

    /// <summary>Per-desktop snapshot key for an arbitrary window (used when refreshing the
    /// foreground window's snapshot after a desktop switch or app focus change).</summary>
    public static string SnapshotKeyForWindow(IntPtr hwnd)
    {
        string appKey = AppKeyForWindow(hwnd);
        Guid? desktop = VirtualDesktop.GetWindowDesktopId(hwnd) ?? VirtualDesktop.ReadDesktopOrder().current;
        return desktop.HasValue ? $"{desktop.Value:N}|{appKey}" : appKey;
    }

    private const int MaxProcessNameCacheEntries = 512;

    // Fallback cache of pid -> executable name (no ".exe"). A cached entry is only used when the
    // live query fails; successful queries always refresh it, so pid reuse cannot return a stale
    // name. Cleared when full to keep memory bounded.
    private static readonly ConcurrentDictionary<uint, string> ProcessNameCache = new();

    private static string ProcessNameOf(IntPtr hWnd)
    {
        uint pid = 0;
        try
        {
            GetWindowThreadProcessId(hWnd, out pid);
            if (pid == 0) return "?";

            string? name = QueryProcessName(pid);
            if (name != null)
            {
                RememberProcessName(pid, name);
                return name;
            }

            if (ProcessNameCache.TryGetValue(pid, out string? cached)) return cached;

            // Fallback for processes we could not open (e.g. elevated/protected): the managed
            // Process wrapper may still resolve the name. Only hit on the failure path.
            using var p = System.Diagnostics.Process.GetProcessById((int)pid);
            name = NormalizeProcessName(p.ProcessName);
            RememberProcessName(pid, name);
            return name;
        }
        catch { return ProcessNameCache.TryGetValue(pid, out string? cached) ? cached : "?"; }
    }

    private static string? QueryProcessName(uint pid)
    {
        IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            uint size = (uint)sb.Capacity;
            if (!QueryFullProcessImageName(h, 0, sb, ref size)) return null;
            return NormalizeProcessName(sb.ToString());
        }
        finally { CloseHandle(h); }
    }

    private static void RememberProcessName(uint pid, string name)
    {
        if (name == "?") return;
        if (ProcessNameCache.Count >= MaxProcessNameCacheEntries) ProcessNameCache.Clear();
        ProcessNameCache[pid] = name;
    }

    /// <summary>Normalizes a full image path or bare executable name to the process name without
    /// a directory or ".exe" suffix (e.g. "C:\Program Files\Brave\brave.exe" -> "brave").</summary>
    internal static string NormalizeProcessName(string? nameOrPath)
    {
        if (string.IsNullOrWhiteSpace(nameOrPath)) return "?";
        string s = nameOrPath.Trim();
        int sep = s.AsSpan().LastIndexOfAny('\\', '/');
        if (sep >= 0) s = s[(sep + 1)..];
        if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) s = s[..^4];
        return s.Length == 0 ? "?" : s;
    }

    private static IntPtr LastVisibleActivePopup(IntPtr window)
    {
        IntPtr cur = window;
        for (int i = 0; i < 32; i++)
        {
            IntPtr popup = GetLastActivePopup(cur);
            if (IsWindowVisible(popup)) return popup;
            if (popup == cur) return IntPtr.Zero;
            cur = popup;
        }
        return IntPtr.Zero;
    }

    private static bool IsCloaked(IntPtr hWnd)
    {
        int cloaked = 0;
        int hr = DwmGetWindowAttribute(hWnd, DWMWA_CLOAKED, out cloaked, sizeof(int));
        return hr == 0 && cloaked != 0;
    }

    private static string GetTitle(IntPtr hWnd, int len)
    {
        var sb = new StringBuilder(len + 1);
        GetWindowText(hWnd, sb, sb.Capacity);
        return sb.ToString();
    }

    private static string GetClass(IntPtr hWnd)
    {
        var sb = new StringBuilder(256);
        GetClassName(hWnd, sb, sb.Capacity);
        return sb.ToString();
    }

    /// <summary>Raw top-level window record for the WM/workspace layer: unlike Scan(), keeps
    /// windows cloaked by us or by Windows so workspace cloaking can be reconciled.</summary>
    internal readonly record struct RawWindow(
        IntPtr Hwnd, string Title, string Class, string ProcessName, int Pid,
        bool Visible, bool IsToolWindow, bool IsAppWindow, int CloakedFlags, bool? OnCurrentDesktop);

    /// <summary>Enumerates top-level application windows for workspace cloaking: keeps cloaked
    /// windows, but still excludes shell surfaces (by class/process), tool windows, our own
    /// process and untitled windows. Works with or without explorer running.</summary>
    public static List<RawWindow> EnumerateTopLevel()
    {
        var results = new List<RawWindow>();
        IntPtr shell = GetShellWindow();
        int selfPid = Environment.ProcessId;
        EnumWindows((hWnd, _) =>
        {
            if (hWnd == shell) return true;
            int len = GetWindowTextLength(hWnd);
            if (len == 0) return true;

            long exStyle = GetWindowLongPtr(hWnd, GWL_EXSTYLE).ToInt64();
            bool toolWindow = (exStyle & WS_EX_TOOLWINDOW) != 0;
            bool appWindow = (exStyle & WS_EX_APPWINDOW) != 0;
            if (toolWindow && !appWindow) return true;

            string cls = GetClass(hWnd);
            if (ClassBlocklist.Contains(cls)) return true;

            string title = GetTitle(hWnd, len);
            if (string.IsNullOrWhiteSpace(title)) return true;

            string proc = ProcessNameOf(hWnd);
            if (ProcessBlocklist.Contains(proc)) return true;

            GetWindowThreadProcessId(hWnd, out uint pid);
            if ((int)pid == selfPid) return true;

            bool visible = IsWindowVisible(hWnd);

            int cloaked = 0;
            DwmGetWindowAttribute(hWnd, DWMWA_CLOAKED, out cloaked, sizeof(int));

            bool? onCurrent = null;
            try { onCurrent = VirtualDesktop.IsWindowOnCurrentDesktop(hWnd); } catch { }

            results.Add(new RawWindow(hWnd, title, cls, proc, (int)pid, visible, toolWindow, appWindow, cloaked, onCurrent));
            return true;
        }, IntPtr.Zero);
        return results;
    }

    /// <summary>Finds a top-level window for a saved bookmark, including windows on other virtual desktops
    /// (they are cloaked, which the normal canvas scan filters out). Matches by exact title,
    /// executable path and app key; returns zero when nothing fits.
    /// </summary>
    /// <summary>
    /// Enumerates windows that live on other virtual desktops. Those windows are visible to
    /// EnumWindows but cloaked by DWM, so the normal Scan skips them. They are returned with
    /// DesktopId/Label/Index filled in and are previewed from saved snapshots/icons (Windows
    /// Graphics Capture cannot capture a cloaked window).
    /// </summary>
    public static List<WindowItem> ScanOtherDesktops(IntPtr selfHwnd)
    {
        var results = new List<WindowItem>();
        (List<Guid> order, Guid? current) = VirtualDesktop.ReadDesktopOrder();
        if (order.Count <= 1 && !current.HasValue) return results;

        IntPtr shell = GetShellWindow();
        EnumWindows((hWnd, _) =>
        {
            if (hWnd == selfHwnd || hWnd == shell) return true;
            if (!IsWindowVisible(hWnd)) return true;
            int len = GetWindowTextLength(hWnd);
            if (len == 0) return true;

            long exStyle = GetWindowLongPtr(hWnd, GWL_EXSTYLE).ToInt64();
            bool toolWindow = (exStyle & WS_EX_TOOLWINDOW) != 0;
            bool appWindow = (exStyle & WS_EX_APPWINDOW) != 0;
            if (toolWindow && !appWindow) return true;
            if (!appWindow)
            {
                IntPtr root = GetAncestor(hWnd, GA_ROOTOWNER);
                if (LastVisibleActivePopup(root) != hWnd) return true;
            }

            bool? onCurrent = VirtualDesktop.IsWindowOnCurrentDesktop(hWnd);
            if (onCurrent == true) return true;
            Guid? desktop = VirtualDesktop.GetWindowDesktopId(hWnd);
            if (!desktop.HasValue) return true;
            // IsWindowOnCurrentVirtualDesktop is authoritative; the registry CurrentVirtualDesktop
            // can lag behind a switch, so only use it when the COM query has no answer.
            if (onCurrent == null && current.HasValue && desktop.Value == current.Value) return true;
            if (onCurrent == null && !IsCloaked(hWnd)) return true;

            string cls = GetClass(hWnd);
            if (ClassBlocklist.Contains(cls)) return true;
            string title = GetTitle(hWnd, len);
            if (string.IsNullOrWhiteSpace(title)) return true;

            if (ProcessBlocklist.Contains(ProcessNameOf(hWnd))) return true;

            bool minimized = IsIconic(hWnd);
            int x, y, w, h;
            if (minimized)
            {
                var wp = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
                if (GetWindowPlacement(hWnd, ref wp))
                {
                    RECT nr = wp.rcNormalPosition;
                    x = nr.Left; y = nr.Top; w = nr.Width; h = nr.Height;
                }
                else { x = 0; y = 0; w = 960; h = 600; }
            }
            else
            {
                RECT r;
                if (GetExtendedFrameBounds(hWnd, out RECT efb) && efb.Width > 0 && efb.Height > 0)
                    r = efb;
                else if (!GetWindowRect(hWnd, out r)) return true;
                x = r.Left; y = r.Top; w = r.Width; h = r.Height;
            }
            if (w <= 0 || h <= 0) { w = 960; h = 600; }

            int index = order.IndexOf(desktop.Value);
            string appKey = $"{ProcessNameOf(hWnd)}|{cls}";
            results.Add(new WindowItem
            {
                Hwnd = hWnd,
                Title = title,
                AppKey = appKey,
                Key = $"{appKey}|{title}",
                WorldPos = new Vector2(x, y),
                WorldSize = new Vector2(w, h),
                IsMinimized = minimized,
                IsOtherDesktop = true,
                DesktopId = desktop,
                DesktopIndex = index,
                DesktopLabel = index >= 0 ? $"Desktop {index + 1}" : "Other desktop",
            });
            return true;
        }, IntPtr.Zero);

        results.Sort((a, b) =>
        {
            int ia = a.DesktopIndex < 0 ? int.MaxValue : a.DesktopIndex;
            int ib = b.DesktopIndex < 0 ? int.MaxValue : b.DesktopIndex;
            int c = ia.CompareTo(ib);
            return c != 0 ? c : string.CompareOrdinal(a.Title, b.Title);
        });
        return results;
    }

    public static IntPtr FindWindowForBookmark(string? exePath, string? appKey, string? title)
    {
        IntPtr best = IntPtr.Zero;
        int bestScore = 0;
        EnumWindows((hWnd, _) =>
        {
            if (!IsWindow(hWnd) || !IsWindowVisible(hWnd)) return true;
            int len = GetWindowTextLength(hWnd);
            if (len == 0) return true;

            long exStyle = GetWindowLongPtr(hWnd, GWL_EXSTYLE).ToInt64();
            bool toolWindow = (exStyle & WS_EX_TOOLWINDOW) != 0;
            bool appWindow = (exStyle & WS_EX_APPWINDOW) != 0;
            if (toolWindow && !appWindow) return true;

            string windowTitle = GetTitle(hWnd, len);
            if (string.IsNullOrWhiteSpace(windowTitle)) return true;
            string cls = GetClass(hWnd);
            string path = ProcessPath(hWnd);
            string app = $"{ProcessNameOf(hWnd)}|{cls}";

            int score = 0;
            if (!string.IsNullOrEmpty(title) && string.Equals(windowTitle, title, StringComparison.Ordinal)) score += 100;
            if (!string.IsNullOrEmpty(exePath) && !string.IsNullOrEmpty(path) &&
                string.Equals(path, exePath, StringComparison.OrdinalIgnoreCase)) score += 60;
            if (!string.IsNullOrEmpty(appKey) && string.Equals(app, appKey, StringComparison.Ordinal)) score += 50;

            if (score > bestScore)
            {
                bestScore = score;
                best = hWnd;
            }
            return true;
        }, IntPtr.Zero);
        return bestScore >= 50 ? best : IntPtr.Zero;
    }

    public static bool Activate(IntPtr hWnd)
    {
        if (IsIconic(hWnd))
            ShowWindow(hWnd, SW_RESTORE);

        // Make SetForegroundWindow take effect immediately and synchronously WITHOUT attaching
        // our input queue to the target's thread. Attaching is what made the switch crisp, but it
        // stalls if the target thread is busy (a game in its render loop) - that was the freeze.
        // Zeroing the foreground-lock timeout for the call grants the foreground change at once,
        // so the target is the foreground window before the overlay hides (no old-window flash),
        // with no thread attach to stall on. The timeout is restored right after.
        uint prevTimeout = 0;
        bool gotTimeout = SystemParametersInfoGet(SPI_GETFOREGROUNDLOCKTIMEOUT, 0, ref prevTimeout, 0);
        SystemParametersInfoSet(SPI_SETFOREGROUNDLOCKTIMEOUT, 0, IntPtr.Zero, 0); // in-memory, no broadcast

        BringWindowToTop(hWnd);
        bool ok = SetForegroundWindow(hWnd);

        if (gotTimeout)
            SystemParametersInfoSet(SPI_SETFOREGROUNDLOCKTIMEOUT, 0, (IntPtr)prevTimeout, 0);

        return ok;
    }

}
