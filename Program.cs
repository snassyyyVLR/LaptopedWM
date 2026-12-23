using System.Threading;
using System.Windows.Forms;
using LaptopedWM.Core;

namespace LaptopedWM;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        // Uninstall/repair mode: restore Windows touchpad gesture values from an orphaned backup.
        // Handled before the mutex because the app may still be exiting when the uninstaller runs.
        if (args.Length >= 1 && args[0] == "--restore-touchpad")
        {
            Native.SystemTouchpadSettings.RecoverStaleTakeover();
            return;
        }

        // Update helper mode: this process was launched from the downloaded exe as
        // `--apply-update "<targetExePath>" <oldPid> <sha256>`. Handle it before the
        // single-instance mutex (the old instance may still be exiting) and before normal UI
        // initialization.
        if (args.Length >= 2 && args[0] == "--apply-update")
        {
            string targetPath = args[1];
            int oldPid = -1;
            if (args.Length >= 3) int.TryParse(args[2], out oldPid);
            string? expectedSha = args.Length >= 4 ? args[3] : null;
            UpdateInstaller.ApplyUpdate(targetPath, oldPid, expectedSha);
            return;
        }

        // One resident instance only: duplicate launchers would fight over hooks, raw input,
        // and the touchpad gesture controller.
        using var singleInstance = new Mutex(true, @"Local\LaptopedWM.SingleInstance", out bool isNew);
        if (!isNew) return;

        // A backup left behind means a previous run died before restoring the user's gesture
        // settings; repair them now. OverlayForm will re-apply takeover (with a fresh backup) if
        // it is enabled in the theme.
        Native.SystemTouchpadSettings.RecoverStaleTakeover();

        ApplicationConfiguration.Initialize();
        LegacyDataMigration.Run();

        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Log.Ex("UI ThreadException", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Log.Write($"FATAL UnhandledException: {e.ExceptionObject}");
        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, e) =>
            { Log.Ex("UnobservedTask", e.Exception); e.SetObserved(); };

        using (var overlay = new OverlayForm())
        {
            _ = overlay.Handle;
            // Confirm to a waiting update helper that this build started: only once the overlay
            // handle exists, but before the message loop, so a crash/hang in the OverlayForm
            // constructor or handle creation still triggers rollback.
            UpdateInstaller.SignalStartupSuccess();
            Application.Run(new ApplicationContext());
        }

        // Some WinRT/GraphicsCapture plumbing can leave foreground threads alive briefly after
        // the message loop ends; disposal (including touchpad-setting restore) already ran.
        // Use TerminateProcess rather than Environment.Exit: managed shutdown/finalizers can
        // stall on D3D/WGC resources and leave a stray process holding the single-instance lock.
        Native.NativeMethods.TerminateProcess(Native.NativeMethods.GetCurrentProcess(), 0);
    }
}
