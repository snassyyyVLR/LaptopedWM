using System.Runtime.InteropServices;

namespace LaptopedWM.Core;

/// <summary>
/// Launches apps, files, folders and URLs through the running desktop shell (explorer.exe) so
/// they start unelevated even though LaptopedWM itself runs elevated. Microsoft's documented
/// ShellWindows recipe is used; if it fails the caller must report an error and never fall back
/// to a direct Process.Start (which would inherit the elevated token).
/// </summary>
internal static class ShellLauncher
{
    private const int CSIDL_Desktop = 0;
    private const int SWC_DESKTOP = 8;
    private const int SWFO_NEEDDISPATCH = 1;
    private const int SW_SHOWNORMAL = 1;
    private const int SVGIO_BACKGROUND = 0;
    private static readonly Guid SID_STopLevelBrowser = new("4C96BE40-915C-11CF-99D3-00AA004AE837");

    /// <summary>Launches through the desktop shell. Returns false (and logs) on failure.</summary>
    public static bool TryLaunch(string file, string? arguments = null,
        string? workingDirectory = null, string verb = "open")
    {
        if (string.IsNullOrWhiteSpace(file)) return false;
        try
        {
            var shellWindows = (IShellWindows)new CShellWindows();
            object loc = CSIDL_Desktop;
            object unused = new object();
            int hwnd;
            var serviceProvider = (IServiceProvider)shellWindows.FindWindowSW(
                ref loc, ref unused, SWC_DESKTOP, out hwnd, SWFO_NEEDDISPATCH);
            var serviceGuid = SID_STopLevelBrowser;
            var interfaceGuid = typeof(IShellBrowser).GUID;
            var shellBrowser = (IShellBrowser)serviceProvider.QueryService(ref serviceGuid, ref interfaceGuid);
            var dispatch = typeof(IDispatch).GUID;
            var folderView = (IShellFolderViewDual)shellBrowser.QueryActiveShellView()
                .GetItemObject(SVGIO_BACKGROUND, ref dispatch);
            var shellDispatch = (IShellDispatch2)folderView.Application;
            shellDispatch.ShellExecute(file, arguments ?? string.Empty,
                workingDirectory ?? string.Empty, verb, SW_SHOWNORMAL);
            return true;
        }
        catch (Exception ex)
        {
            Log.Ex($"ShellLauncher.TryLaunch({file}, verb={verb})", ex);
            return false;
        }
    }

    [ComImport]
    [Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39")]
    [ClassInterface(ClassInterfaceType.None)]
    private class CShellWindows
    {
    }

    [ComImport]
    [Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85")]
    [InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
    private interface IShellWindows
    {
        [return: MarshalAs(UnmanagedType.IDispatch)]
        object FindWindowSW([MarshalAs(UnmanagedType.Struct)] ref object pvarloc,
            [MarshalAs(UnmanagedType.Struct)] ref object pvarlocRoot, int swClass,
            out int pHWND, int swfwOptions);
    }

    [ComImport]
    [Guid("6d5140c1-7436-11ce-8034-00aa006009fa")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IServiceProvider
    {
        [return: MarshalAs(UnmanagedType.Interface)]
        object QueryService(ref Guid guidService, ref Guid riid);
    }

    [ComImport]
    [Guid("000214E2-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellBrowser
    {
        void VTableGap01(); void VTableGap02(); void VTableGap03(); void VTableGap04();
        void VTableGap05(); void VTableGap06(); void VTableGap07(); void VTableGap08();
        void VTableGap09(); void VTableGap10(); void VTableGap11(); void VTableGap12();
        IShellView QueryActiveShellView();
    }

    [ComImport]
    [Guid("000214E3-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellView
    {
        void VTableGap01(); void VTableGap02(); void VTableGap03(); void VTableGap04();
        void VTableGap05(); void VTableGap06(); void VTableGap07(); void VTableGap08();
        void VTableGap09(); void VTableGap10(); void VTableGap11(); void VTableGap12();
        [return: MarshalAs(UnmanagedType.Interface)]
        object GetItemObject(uint aspectOfView, ref Guid riid);
    }

    [ComImport]
    [Guid("00020400-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
    private interface IDispatch
    {
    }

    [ComImport]
    [Guid("E7A1AF80-4D96-11CF-960C-0080C7F4EE85")]
    [InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
    private interface IShellFolderViewDual
    {
        object Application { [return: MarshalAs(UnmanagedType.IDispatch)] get; }
    }

    [ComImport]
    [Guid("A4C6892C-3BA9-11D2-9DEA-00C04FB16162")]
    [InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
    public interface IShellDispatch2
    {
        [DispId(0x60030001)]
        void ShellExecute([MarshalAs(UnmanagedType.BStr)] string File,
            [MarshalAs(UnmanagedType.Struct)] object vArgs,
            [MarshalAs(UnmanagedType.Struct)] object vDir,
            [MarshalAs(UnmanagedType.Struct)] object vOperation,
            [MarshalAs(UnmanagedType.Struct)] object vShow);
    }
}
