using System.Runtime.InteropServices;

namespace LaptopedWM.Core;

/// <summary>Cross-process window cloaking via the shell's undocumented IApplicationView.SetCloak
/// (the same mechanism third-party WMs use). DwmSetWindowAttribute(DWMWA_CLOAK) is denied for
/// windows owned by another process (E_ACCESSDENIED); IApplicationView.SetCloak(1, 2) hides that
/// process's window from the desktop (reported as DWM_CLOAKED_SHELL) and SetCloak(1, 0) restores
/// it. The interface vtables are ordered per the known Windows 10/11 layouts.</summary>
internal static class WindowCloak
{
    private const string ClsidImmersiveShell = "C2F03A33-21F5-47FA-B4BB-156362A2F239";
    private const string IidAppViewCollection = "1841c6d7-4f9d-42c0-af41-8747538f10e5";

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IServiceProvider10
    {
        [PreserveSig] int QueryService(ref Guid guidService, ref Guid riid, out IntPtr ppvObject);
    }

    [ComImport, Guid("1841c6d7-4f9d-42c0-af41-8747538f10e5"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IApplicationViewCollection
    {
        [PreserveSig] int M1();
        [PreserveSig] int M2();
        [PreserveSig] int M3();
        [PreserveSig] int GetViewForHwnd(IntPtr hwnd, out IApplicationView? view);
    }

    [ComImport, Guid("372E1D3B-38D3-42E4-A15B-8AB2B178F513"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IApplicationView
    {
        [PreserveSig] int M1();
        [PreserveSig] int M2();
        [PreserveSig] int M3();
        [PreserveSig] int M4();
        [PreserveSig] int M5();
        [PreserveSig] int M6();
        [PreserveSig] int M7();
        [PreserveSig] int M8();
        [PreserveSig] int M9();
        [PreserveSig] int SetCloak(uint cloakType, int cloakFlag);
    }

    [ThreadStatic] private static IApplicationViewCollection? _collection;

    private static IApplicationViewCollection? GetCollection(bool refresh)
    {
        if (_collection != null && !refresh) return _collection;
        try
        {
            var shellType = Type.GetTypeFromCLSID(new Guid(ClsidImmersiveShell));
            if (shellType == null) return null;
            object shell = Activator.CreateInstance(shellType)!;
            var provider = (IServiceProvider10)shell;
            Guid iid = new Guid(IidAppViewCollection);
            int hr = provider.QueryService(ref iid, ref iid, out IntPtr p);
            if (hr != 0 || p == IntPtr.Zero) return null;
            try { _collection = (IApplicationViewCollection)Marshal.GetObjectForIUnknown(p); }
            finally { Marshal.Release(p); }
            return _collection;
        }
        catch (Exception ex)
        {
            Log.Ex("WindowCloak.Collection", ex);
            return null;
        }
    }

    public static bool SetCloaked(IntPtr hwnd, bool cloaked)
    {
        if (hwnd == IntPtr.Zero) return false;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                IApplicationViewCollection? coll = GetCollection(refresh: attempt > 0);
                if (coll == null) return false;
                int hr = coll.GetViewForHwnd(hwnd, out IApplicationView? view);
                if (hr != 0 || view == null)
                {
                    // Stale shell COM object (e.g. after an explorer restart): refresh and retry.
                    _collection = null;
                    continue;
                }
                int hr2 = view.SetCloak(1, cloaked ? 2 : 0);
                if (hr2 != 0 && attempt == 0) { _collection = null; continue; }
                return hr2 == 0;
            }
            catch (Exception ex)
            {
                if (attempt == 0) { _collection = null; continue; }
                Log.Ex("WindowCloak.SetCloaked", ex);
            }
        }
        return false;
    }
}
