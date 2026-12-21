using System.Reflection;
using System.Runtime.InteropServices;

namespace LaptopedWM.Core;

internal static class ShortcutHelper
{
    /// <summary>Creates/overwrites LaptopedWM.lnk on the user's Desktop; returns a short status line.</summary>
    public static string CreateDesktopShortcut()
    {
        try
        {
            string? exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return "Could not determine the app executable path.";

            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            string lnk = Path.Combine(desktop, "LaptopedWM.lnk");

            Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return "Windows shortcut helper (WScript.Shell) is unavailable.";
            object? shell = Activator.CreateInstance(shellType);
            if (shell == null) return "Could not start the Windows shortcut helper.";

            try
            {
                object? shortcut = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod,
                    null, shell, new object[] { lnk });
                if (shortcut == null) return "Could not create the shortcut file.";
                try
                {
                    Type st = shortcut.GetType();
                    st.InvokeMember("TargetPath", BindingFlags.SetProperty, null, shortcut, new object[] { exe });
                    st.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, shortcut,
                        new object[] { Path.GetDirectoryName(exe) ?? "" });
                    st.InvokeMember("IconLocation", BindingFlags.SetProperty, null, shortcut,
                        new object[] { exe + ",0" });
                    st.InvokeMember("Description", BindingFlags.SetProperty, null, shortcut,
                        new object[] { "LaptopedWM - Alt+Tab canvas" });
                    st.InvokeMember("Save", BindingFlags.InvokeMethod, null, shortcut, Array.Empty<object>());
                }
                finally
                {
                    if (Marshal.IsComObject(shortcut)) Marshal.FinalReleaseComObject(shortcut);
                }
            }
            finally
            {
                if (Marshal.IsComObject(shell)) Marshal.FinalReleaseComObject(shell);
            }

            Log.Write($"Desktop shortcut created: {lnk}");
            return $"Shortcut created: {lnk}";
        }
        catch (Exception ex)
        {
            Log.Ex("ShortcutHelper.CreateDesktopShortcut", ex);
            return "Could not create shortcut: " + ex.Message;
        }
    }
}
