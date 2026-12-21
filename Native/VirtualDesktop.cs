using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using LaptopedWM.Core;

namespace LaptopedWM.Native;

/// <summary>
/// Helpers around the documented <c>IVirtualDesktopManager</c> COM interface. It can tell us
/// whether a window lives on the current virtual desktop and which desktop ID it belongs to,
/// but it has no Switch method. To switch we read the desktop order + current desktop from
/// HKCU\...\Explorer\VirtualDesktops, walk in the shortest direction with Win+Ctrl+Left/Right
/// (tagged so our own hook ignores it), and poll until the target reports itself current.
/// Everything is best-effort and guarded.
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
    /// Switches to the target window's virtual desktop when needed, choosing the shorter
    /// direction from the Windows desktop order. Polls in 20 ms steps so a single desktop hop
    /// finishes as soon as Windows reports it current (typically well under a second).
    /// Returns true when the target is current or no answer is available.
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

    private static (List<Guid> order, Guid? current) ReadDesktopOrder()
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
