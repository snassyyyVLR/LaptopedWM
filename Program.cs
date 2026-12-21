using System.Threading;
using System.Windows.Forms;
using LaptopedWM.Core;

namespace LaptopedWM;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        // One resident instance only: duplicate launchers would fight over hooks, raw input,
        // and the touchpad gesture controller.
        using var singleInstance = new Mutex(true, @"Local\LaptopedWM.SingleInstance", out bool isNew);
        if (!isNew) return;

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
            Application.Run(new ApplicationContext());
        }

        // Some WinRT/GraphicsCapture plumbing can leave foreground threads alive briefly after
        // the message loop ends; disposal (including touchpad-setting restore) already ran.
        Environment.Exit(0);
    }
}
