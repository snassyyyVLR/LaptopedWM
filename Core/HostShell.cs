using System.Diagnostics;

namespace LaptopedWM.Core;

/// <summary>Detects whether the session is running under the LaptopedUI shell (Seelen-UI fork).
/// Under that shell LaptopedWM is the desktop canvas: it stays open and leaves the shell's top
/// bar uncovered.</summary>
internal static class HostShell
{
    private static long _checkedTicks;
    private static bool _laptopedUi;
    private const double CacheSeconds = 3.0;

    public static bool IsLaptopedUiRunning()
    {
        long now = Environment.TickCount64;
        if (_checkedTicks != 0 && (now - _checkedTicks) / 1000.0 < CacheSeconds) return _laptopedUi;
        _checkedTicks = now;
        bool found = false;
        try
        {
            foreach (Process p in Process.GetProcessesByName("seelen-ui"))
            {
                found = true;
                try { p.Dispose(); } catch { }
                break;
            }
        }
        catch { }
        _laptopedUi = found;
        return found;
    }
}
