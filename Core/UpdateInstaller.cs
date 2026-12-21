using System.Diagnostics;
using System.Globalization;
using System.Windows.Forms;

namespace LaptopedWM.Core;

internal static class UpdateInstaller
{
    private const int OldProcessWaitMs = 15000;
    private const int ReplaceRetryMs = 10000;
    private const int ReplaceRetryDelayMs = 200;

    /// <summary>
    /// Launches the downloaded exe as a helper that replaces <paramref name="targetExePath"/>
    /// after the current process (<paramref name="currentPid"/>) exits. UseShellExecute=false
    /// makes the helper inherit this process's (possibly elevated) token.
    /// </summary>
    public static bool StartHelper(string downloadedExePath, string targetExePath, int currentPid)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(downloadedExePath) || !File.Exists(downloadedExePath))
            {
                Log.Write($"UpdateInstaller.StartHelper: helper exe missing: {downloadedExePath}");
                return false;
            }
            if (string.IsNullOrWhiteSpace(targetExePath))
            {
                Log.Write("UpdateInstaller.StartHelper: target exe path is empty");
                return false;
            }
            string targetDir = Path.GetDirectoryName(Path.GetFullPath(targetExePath))!;
            if (!Directory.Exists(targetDir))
            {
                Log.Write($"UpdateInstaller.StartHelper: target directory missing: {targetDir}");
                return false;
            }
            if (currentPid <= 0)
            {
                Log.Write("UpdateInstaller.StartHelper: invalid current pid");
                return false;
            }

            UpdateChecker.CleanupStaleUpdateFiles();

            var psi = new ProcessStartInfo
            {
                FileName = downloadedExePath,
                Arguments = $"--apply-update \"{targetExePath}\" {currentPid.ToString(CultureInfo.InvariantCulture)}",
                UseShellExecute = false,
                WorkingDirectory = targetDir,
            };
            Process? p = Process.Start(psi);
            if (p == null)
            {
                Log.Write("UpdateInstaller.StartHelper: Process.Start returned null");
                return false;
            }
            Log.Write($"UpdateInstaller.StartHelper: launched update helper pid {p.Id} for target {targetExePath}");
            return true;
        }
        catch (Exception ex)
        {
            Log.Ex("UpdateInstaller.StartHelper", ex);
            return false;
        }
    }

    /// <summary>
    /// Runs inside the downloaded helper exe. Waits for the old instance to exit, copies the
    /// running helper over <paramref name="targetExePath"/>, then relaunches the app.
    /// </summary>
    public static void ApplyUpdate(string targetExePath, int oldPid)
    {
        string? targetDir = null;
        try
        {
            if (string.IsNullOrWhiteSpace(targetExePath))
                throw new InvalidOperationException("The update target path is missing.");
            string targetFull = Path.GetFullPath(targetExePath);
            targetDir = Path.GetDirectoryName(targetFull);
            if (string.IsNullOrEmpty(targetDir))
                throw new InvalidOperationException("The update target directory is missing.");

            WaitForOldProcessExit(oldPid);

            string? helperExe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(helperExe) || !File.Exists(helperExe))
                throw new InvalidOperationException("The update helper could not locate its own executable.");
            if (string.Equals(Path.GetFullPath(helperExe), targetFull, StringComparison.OrdinalIgnoreCase))
            {
                // Already running from the target location: nothing to replace, just relaunch.
                LaunchApp(targetFull, targetDir);
                return;
            }

            if (!Directory.Exists(targetDir)) Directory.CreateDirectory(targetDir);

            string tmp = Path.Combine(targetDir, $"LaptopedWM-update-{Guid.NewGuid():N}.tmp");
            try
            {
                File.Copy(helperExe, tmp, overwrite: true);
                ReplaceWithRetry(tmp, targetFull);
            }
            catch
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                throw;
            }

            Log.Write($"UpdateInstaller.ApplyUpdate: replaced {targetFull}");
            LaunchApp(targetFull, targetDir);
        }
        catch (Exception ex)
        {
            Log.Ex("UpdateInstaller.ApplyUpdate", ex);
            TryShowError($"LaptopedWM could not install the update.\n\n{ex.Message}\n\nYou can download the latest version from {UpdateChecker.ReleasesUrl}.");
            // Keep the user with a working app: the original target exe is still in place if
            // the replace failed; launch it if possible.
            if (!string.IsNullOrEmpty(targetDir) && File.Exists(targetExePath))
            {
                try { LaunchApp(Path.GetFullPath(targetExePath), targetDir); }
                catch (Exception launchEx) { Log.Ex("UpdateInstaller.ApplyUpdate.RelaunchOld", launchEx); }
            }
        }
    }

    private static void WaitForOldProcessExit(int oldPid)
    {
        if (oldPid <= 0) return;
        try
        {
            using var old = Process.GetProcessById(oldPid);
            if (!old.WaitForExit(OldProcessWaitMs))
            {
                Log.Write($"UpdateInstaller.ApplyUpdate: old process {oldPid} still running after {OldProcessWaitMs} ms");
            }
        }
        catch (ArgumentException)
        {
            // Process already gone.
        }
        catch (InvalidOperationException)
        {
            // Process exited between lookup and wait.
        }
        catch (Exception ex)
        {
            Log.Ex("UpdateInstaller.WaitForOldProcessExit", ex);
        }
    }

    private static void ReplaceWithRetry(string tmpPath, string targetPath)
    {
        var sw = Stopwatch.StartNew();
        Exception? last = null;
        while (true)
        {
            try
            {
                File.Move(tmpPath, targetPath, overwrite: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                last = ex;
                if (sw.ElapsedMilliseconds >= ReplaceRetryMs)
                    throw new IOException(
                        $"Could not replace {targetPath} (file may still be in use): {ex.Message}", ex);
                Thread.Sleep(ReplaceRetryDelayMs);
            }
        }
    }

    private static void LaunchApp(string exePath, string workingDir)
    {
        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            UseShellExecute = false,
            WorkingDirectory = workingDir,
        };
        if (Process.Start(psi) == null)
            throw new InvalidOperationException($"Failed to start {exePath}.");
    }

    private static void TryShowError(string message)
    {
        try
        {
            MessageBox.Show(message, "LaptopedWM Update", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        catch (Exception ex)
        {
            Log.Ex("UpdateInstaller.TryShowError", ex);
        }
    }
}
