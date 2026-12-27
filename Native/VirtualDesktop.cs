using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using LaptopedWM.Core;

namespace LaptopedWM.Native;

/// <summary>
/// Helpers around the documented <c>IVirtualDesktopManager</c> COM interface. It can tell us
/// whether a window lives on the current virtual desktop and which desktop ID it belongs to,
/// but it has no Switch method. To switch we first ask the shell's internal virtual desktop
/// manager directly (Windows 11 24H2+, no keyboard shortcut involved, so it also works when
/// another shell such as LaptopedUI owns Win+Ctrl+Left/Right). If that interface is unavailable
/// we fall back to reading the desktop order from HKCU\...\Explorer\VirtualDesktops, walking in
/// the shortest direction with Win+Ctrl+Left/Right (tagged so our own hook ignores it), and
/// polling until the target reports itself current. Everything is best-effort and guarded.
/// </summary>
internal static class VirtualDesktop
{
    [ComImport]
    [Guid("AA509086-5CA9-4C25-8F95-589D3C07B48A")]
    private class VirtualDesktopManagerClass
    {
    }

    [ComImport]
    [Guid("A5CD92FF-29BE-454C-8D04-D82879FB3F1B")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IVirtualDesktopManager
    {
        [PreserveSig]
        int IsWindowOnCurrentVirtualDesktop(IntPtr topLevelWindow, out int onCurrentDesktop);

        [PreserveSig]
        int GetWindowDesktopId(IntPtr topLevelWindow, out Guid desktopId);

        [PreserveSig]
        int MoveWindowToDesktop(IntPtr topLevelWindow, ref Guid desktopId);
    }

    // Shell virtual-desktop switch API (Windows 11 24H2/25H2, build 26100+). IIDs and vtable
    // order match the internal interfaces exposed by CLSID_ImmersiveShell.
    [ComImport]
    [Guid("6D5140C1-7436-11CE-8034-00AA006009FA")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IServiceProvider
    {
        [PreserveSig]
        int QueryService(ref Guid guidService, ref Guid riid,
            [MarshalAs(UnmanagedType.Interface)] out object ppvObject);
    }

    [ComImport]
    [Guid("92CA9DCD-5622-4BBA-A805-5E9F541BD8C9")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IObjectArray
    {
        [PreserveSig]
        int GetCount(out uint cObjects);

        [PreserveSig]
        int GetAt(uint iIndex, ref Guid riid,
            [MarshalAs(UnmanagedType.Interface)] out object ppvObject);
    }

    [ComImport]
    [Guid("3F07F4BE-B107-441A-AF0F-39D82529072C")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IVirtualDesktop
    {
        [PreserveSig]
        int IsViewVisible(IntPtr view, out int visible);

        [PreserveSig]
        int GetId(out Guid id);
    }

    [ComImport]
    [Guid("53F5CA0B-158F-4124-900C-057158060B27")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IVirtualDesktopManagerInternal
    {
        [PreserveSig]
        int GetDesktopCount(out uint count);

        [PreserveSig]
        int MoveViewToDesktop(IntPtr view, IntPtr desktop);

        [PreserveSig]
        int CanMoveViewBetweenDesktops(IntPtr view, out int canMove);

        [PreserveSig]
        int GetCurrentDesktop(out IVirtualDesktop? desktop);

        [PreserveSig]
        int GetDesktops(out IObjectArray? desktops);

        [PreserveSig]
        int GetAdjacentDesktop(IntPtr desktop, uint direction, out IntPtr adjacent);

        [PreserveSig]
        int SwitchDesktop(IVirtualDesktop desktop);
    }

    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(ref Guid rclsid, IntPtr pUnkOuter, uint dwClsContext,
        ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object? ppv);

    private static readonly Guid ClsidImmersiveShell = new("C2F03A33-21F5-47FA-B4BB-156362A2F239");
    private static readonly Guid ClsidVirtualDesktopManagerInternal = new("C5E0CDCA-7B6E-41B2-9FC4-D93975CC467B");
    private static readonly Guid IidIServiceProvider = new("6D5140C1-7436-11CE-8034-00AA006009FA");
    private static readonly Guid IidVirtualDesktopManagerInternal = new("53F5CA0B-158F-4124-900C-057158060B27");
    private static readonly Guid IidVirtualDesktop = new("3F07F4BE-B107-441A-AF0F-39D82529072C");
    private const uint ClsCtxLocalServer = 4;

    private static IVirtualDesktopManager? _manager;
    private static bool _tried;

    private static IVirtualDesktopManager? Manager
    {
        get
        {
            if (_tried) return _manager;
            _tried = true;
            try { _manager = (IVirtualDesktopManager)new VirtualDesktopManagerClass(); }
            catch (Exception ex) { Log.Ex("VirtualDesktop.Create", ex); _manager = null; }
            return _manager;
        }
    }

    public static bool? IsWindowOnCurrentDesktop(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return null;
        try
        {
            IVirtualDesktopManager? manager = Manager;
            if (manager == null) return null;
            int hr = manager.IsWindowOnCurrentVirtualDesktop(hwnd, out int onCurrent);
            return hr >= 0 ? onCurrent != 0 : null;
        }
        catch
        {
            return null;
        }
    }

    public static Guid? GetWindowDesktopId(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return null;
        try
        {
            IVirtualDesktopManager? manager = Manager;
            if (manager == null) return null;
            int hr = manager.GetWindowDesktopId(hwnd, out Guid id);
            return hr >= 0 && id != Guid.Empty ? id : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Switches to the target window's virtual desktop when needed. On Windows 11 24H2+ the shell's
    /// internal virtual desktop manager is asked to switch directly; other builds (or if that API
    /// is refused) fall back to choosing the shorter direction from the Windows desktop order and
    /// sending Win+Ctrl+Left/Right. Polls in 20 ms steps so a single desktop hop finishes as soon
    /// as Windows reports it current. Returns true when the target is current or no answer is
    /// available.
    /// </summary>
    public static bool EnsureOnCurrentDesktop(IntPtr hwnd, int maxSteps = 12)
    {
        if (!NativeMethods.IsWindow(hwnd))
        {
            Log.Write($"desktop-switch: target 0x{hwnd.ToInt64():X} is no longer a window");
            return false;
        }

        long started = Stopwatch.GetTimestamp();
        bool? initial = IsWindowOnCurrentDesktop(hwnd);
        if (initial != false) return true;

        Guid? target = GetWindowDesktopId(hwnd);
        if (target.HasValue && SwitchDesktopCom(target.Value))
        {
            if (PollUntilCurrent(hwnd, 1500))
            {
                Log.Write($"desktop-switch: com switch in {ElapsedMs(started):0} ms");
                return true;
            }
            Log.Write($"desktop-switch: com switch did not reach target in {ElapsedMs(started):0} ms; trying keyboard steps");
        }

        (List<Guid> order, Guid? current) = ReadDesktopOrder();
        if (target.HasValue && current.HasValue && order.Count > 1)
        {
            int ci = order.IndexOf(current.Value);
            int ti = order.IndexOf(target.Value);
            if (ci >= 0 && ti >= 0 && ci != ti)
            {
                int dir = ti > ci ? 1 : -1;
                int steps = Math.Abs(ti - ci);
                for (int s = 0; s < steps; s++)
                {
                    SendWinCtrlArrow(dir);
                    if (s < steps - 1) Thread.Sleep(210);
                }
                if (PollUntilCurrent(hwnd, 750))
                {
                    Log.Write($"desktop-switch: {(dir > 0 ? "Right" : "Left")} {steps} step(s) in {ElapsedMs(started):0} ms");
                    return true;
                }
                Log.Write($"desktop-switch: order-aware {(dir > 0 ? "Right" : "Left")} {steps} did not reach target; trying fallback");
            }
        }

        // Fallback without desktop order: try one step left, then walk right. With two desktops
        // (the common case) this still reaches the other desktop in one hop either way.
        SendWinCtrlArrow(-1);
        if (PollUntilCurrent(hwnd, 450))
        {
            Log.Write($"desktop-switch: fallback Left in {ElapsedMs(started):0} ms");
            return true;
        }
        for (int i = 0; i < maxSteps; i++)
        {
            SendWinCtrlArrow(1);
            if (PollUntilCurrent(hwnd, 500))
            {
                Log.Write($"desktop-switch: fallback Right {i + 1} step(s) in {ElapsedMs(started):0} ms");
                return true;
            }
        }

        Log.Write($"desktop-switch: FAILED target=0x{hwnd.ToInt64():X} after {ElapsedMs(started):0} ms");
        return false;
    }

    /// <summary>
    /// Asks the shell (CLSID_ImmersiveShell service CLSID_VirtualDesktopManagerInternal) to switch
    /// to the desktop with the given ID. Independent of keyboard shortcuts, so it works even when
    /// another shell intercepts Win+Ctrl+Left/Right. Returns true when the switch call succeeded.
    /// </summary>
    private static bool SwitchDesktopCom(Guid desktopId)
    {
        if (desktopId == Guid.Empty) return false;
        try
        {
            Guid clsid = ClsidImmersiveShell;
            Guid iidSp = IidIServiceProvider;
            int hr = CoCreateInstance(ref clsid, IntPtr.Zero, ClsCtxLocalServer, ref iidSp, out object? spObj);
            if (hr != 0 || spObj is not IServiceProvider sp)
            {
                Log.Write($"desktop-switch: com unavailable (ImmersiveShell hr=0x{hr:X8})");
                return false;
            }

            Guid service = ClsidVirtualDesktopManagerInternal;
            Guid iidMgr = IidVirtualDesktopManagerInternal;
            hr = sp.QueryService(ref service, ref iidMgr, out object? mgrObj);
            if (hr != 0 || mgrObj is not IVirtualDesktopManagerInternal mgr)
            {
                Log.Write($"desktop-switch: com QueryService failed (hr=0x{hr:X8})");
                return false;
            }

            hr = mgr.GetDesktops(out IObjectArray? desktops);
            if (hr != 0 || desktops == null)
            {
                Log.Write($"desktop-switch: com GetDesktops failed (hr=0x{hr:X8})");
                return false;
            }
            hr = desktops.GetCount(out uint count);
            if (hr != 0)
            {
                Log.Write($"desktop-switch: com GetCount failed (hr=0x{hr:X8})");
                return false;
            }

            for (uint i = 0; i < count; i++)
            {
                Guid vdIid = IidVirtualDesktop;
                hr = desktops.GetAt(i, ref vdIid, out object? vdObj);
                if (hr != 0 || vdObj is not IVirtualDesktop vd) continue;
                if (vd.GetId(out Guid id) != 0 || id != desktopId) continue;
                hr = mgr.SwitchDesktop(vd);
                if (hr != 0)
                {
                    Log.Write($"desktop-switch: com SwitchDesktop failed (hr=0x{hr:X8})");
                    return false;
                }
                return true;
            }
            Log.Write($"desktop-switch: com target {desktopId:N} not among {count} desktop(s)");
            return false;
        }
        catch (Exception ex)
        {
            Log.Ex("VirtualDesktop.SwitchDesktopCom", ex);
            return false;
        }
    }

    private static double ElapsedMs(long started) =>
        (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;

    private static bool PollUntilCurrent(IntPtr hwnd, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (IsWindowOnCurrentDesktop(hwnd) == true) return true;
            Thread.Sleep(20);
        }
        return IsWindowOnCurrentDesktop(hwnd) == true;
    }

    public static (List<Guid> order, Guid? current) ReadDesktopOrder()
    {
        var order = new List<Guid>();
        Guid? current = null;
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops");
            if (key?.GetValue("VirtualDesktopIDs") is byte[] ids && ids.Length >= 16)
            {
                for (int i = 0; i + 16 <= ids.Length; i += 16)
                    order.Add(new Guid(ids.AsSpan(i, 16)));
            }
            if (key?.GetValue("CurrentVirtualDesktop") is byte[] cur && cur.Length >= 16)
                current = new Guid(cur.AsSpan(0, 16));
        }
        catch (Exception ex)
        {
            Log.Ex("VirtualDesktop.ReadDesktopOrder", ex);
        }
        return (order, current);
    }

    private static void SendWinCtrlArrow(int direction)
    {
        try
        {
            byte arrow = direction < 0 ? (byte)NativeMethods.VK_LEFT : (byte)NativeMethods.VK_RIGHT;
            var tag = (UIntPtr)NativeMethods.OwnInjectedTag;
            NativeMethods.keybd_event((byte)NativeMethods.VK_LWIN, 0, 0, tag);
            Thread.Sleep(8);
            NativeMethods.keybd_event((byte)NativeMethods.VK_CONTROL, 0, 0, tag);
            Thread.Sleep(8);
            NativeMethods.keybd_event(arrow, 0, 0, tag);
            Thread.Sleep(8);
            NativeMethods.keybd_event(arrow, 0, NativeMethods.KEYEVENTF_KEYUP, tag);
            Thread.Sleep(8);
            NativeMethods.keybd_event((byte)NativeMethods.VK_CONTROL, 0, NativeMethods.KEYEVENTF_KEYUP, tag);
            NativeMethods.keybd_event((byte)NativeMethods.VK_LWIN, 0, NativeMethods.KEYEVENTF_KEYUP, tag);
        }
        catch (Exception ex) { Log.Ex("VirtualDesktop.SendSwitch", ex); }
    }
}
