using System.Runtime.InteropServices;
using LaptopedWM.Core;

namespace LaptopedWM.Native;

/// <summary>
/// Helpers around the documented <c>IVirtualDesktopManager</c> COM interface. It can tell us
/// whether a window lives on the current virtual desktop, but it has no Switch method, so
/// switching is done by sending Win+Ctrl+Right (tagged so our own hook ignores it) and polling
/// until the target window reports itself current. Everything is best-effort and guarded.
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

    /// <summary>
    /// True/false when the Windows API answers; null when no answer is available (unsupported,
    /// COM failure, etc.). Callers treat null as "don't switch anything".
    /// </summary>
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

    /// <summary>
    /// If the window is on another virtual desktop, cycles Win+Ctrl+Right until it reports current.
    /// Blocks the UI thread briefly (each step waits for the desktop animation); returns true when
    /// the window is current or no answer is available.
    /// </summary>
    public static bool EnsureOnCurrentDesktop(IntPtr hwnd, int maxSteps = 12)
    {
        bool? initial = IsWindowOnCurrentDesktop(hwnd);
        if (initial != false) return true;

        for (int i = 0; i < maxSteps; i++)
        {
            SendWinCtrlRight();
            Thread.Sleep(360);
            if (IsWindowOnCurrentDesktop(hwnd) == true) return true;
        }
        return false;
    }

    private static void SendWinCtrlRight()
    {
        try
        {
            var tag = (UIntPtr)NativeMethods.OwnInjectedTag;
            NativeMethods.keybd_event((byte)NativeMethods.VK_LWIN, 0, 0, tag);
            NativeMethods.keybd_event((byte)NativeMethods.VK_CONTROL, 0, 0, tag);
            NativeMethods.keybd_event((byte)NativeMethods.VK_RIGHT, 0, 0, tag);
            NativeMethods.keybd_event((byte)NativeMethods.VK_RIGHT, 0, NativeMethods.KEYEVENTF_KEYUP, tag);
            NativeMethods.keybd_event((byte)NativeMethods.VK_CONTROL, 0, NativeMethods.KEYEVENTF_KEYUP, tag);
            NativeMethods.keybd_event((byte)NativeMethods.VK_LWIN, 0, NativeMethods.KEYEVENTF_KEYUP, tag);
        }
        catch (Exception ex) { Log.Ex("VirtualDesktop.SendSwitch", ex); }
    }
}
