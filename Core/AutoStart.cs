using System.Diagnostics;

namespace LaptopedWM.Core;

internal static class AutoStart
{
    // Must match the /TN name removed by installer.iss [UninstallRun].
    public const string TaskName = "LaptopedWMSwitcher";

    public static bool IsEnabled() => Run($"/Query /TN \"{TaskName}\"") == 0;

    public static void Disable() => SetEnabled(false);

    public static void SetEnabled(bool enabled)
    {
        if (enabled)
        {
            string exe = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule!.FileName!;
            Run($"/Create /TN \"{TaskName}\" /TR \"\\\"{exe}\\\"\" /SC ONLOGON /RL HIGHEST /F");
        }
        else
        {
            Run($"/Delete /TN \"{TaskName}\" /F");
        }
    }

    private static int Run(string args)
    {
        try
        {
            string schtasks = Path.Combine(Environment.SystemDirectory, "schtasks.exe");
            var psi = new ProcessStartInfo(schtasks, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var p = Process.Start(psi);
            if (p == null) return -1;
            p.WaitForExit(4000);
            return p.HasExited ? p.ExitCode : -1;
        }
        catch (Exception ex) { Log.Ex("AutoStart", ex); return -1; }
    }
}
