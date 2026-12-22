using System.Diagnostics;
using System.Globalization;
using System.Windows.Forms;

namespace LaptopedWM.Core;

internal static class UpdateInstaller
{
    private const int OldProcessWaitMs = 15000;
    private const int ReplaceRetryMs = 10000;
    private const int ReplaceRetryDelayMs = 200;
    private const int NewProcessVerifyMs = 15000;
    private const int MarkerPollMs = 100;
    private const int MarkerAliveRecheckMs = 200;

    /// <summary>
    /// Environment variable through which the helper tells the freshly launched app where to write
    /// its "startup succeeded" marker. Program.Main calls <see cref="SignalStartupSuccess"/> once
    /// the overlay window handle exists.
    /// </summary>
    public const string GuardEnvVar = "LAPTOPEDWM_UPDATE_GUARD";

    /// <summary>
    /// Reads <see cref="GuardEnvVar"/> (set only by the update helper) and writes the marker file.
    /// Best effort: a missing env var is a no-op and failures are logged, never thrown.
    /// </summary>
    public static void SignalStartupSuccess()
    {
        try
        {
            SignalStartupSuccess(Environment.GetEnvironmentVariable(GuardEnvVar));
        }
        catch (Exception ex)
        {
            Log.Ex("UpdateInstaller.SignalStartupSuccess", ex);
        }
    }

    internal static void SignalStartupSuccess(string? markerPath)
    {
        if (string.IsNullOrWhiteSpace(markerPath)) return;
        try
        {
            string full = Path.GetFullPath(markerPath);
            string? dir = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(full, DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        }
        catch (Exception ex)
        {
            Log.Ex("UpdateInstaller.SignalStartupSuccess", ex);
        }
    }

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
    /// Runs inside the downloaded helper exe. Waits for the old instance to exit, backs up the
    /// current target to <c>targetExe + ".bak"</c>, copies the running helper over
    /// <paramref name="targetExePath"/>, then relaunches the app and waits for it to confirm
    /// startup. If the new app exits or never confirms within ~15 s, it is killed and the backup
    /// is restored over the target.
    /// </summary>
    public static void ApplyUpdate(string targetExePath, int oldPid)
    {
        string? targetDir = null;
        string? targetFull = null;
        string bakPath = "";
        string markerPath = "";
        bool previousBackedUp = false;
        bool replacementAttempted = false;
        try
        {
            if (string.IsNullOrWhiteSpace(targetExePath))
                throw new InvalidOperationException("The update target path is missing.");
            targetFull = Path.GetFullPath(targetExePath);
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

            bakPath = targetFull + ".bak";
            if (File.Exists(targetFull))
            {
                BackupTarget(targetFull, bakPath);
                previousBackedUp = true;
                Log.Write($"UpdateInstaller.ApplyUpdate: backed up {targetFull} to {bakPath}");
            }

            string tmp = Path.Combine(targetDir, $"LaptopedWM-update-{Guid.NewGuid():N}.tmp");
            try
            {
                File.Copy(helperExe, tmp, overwrite: true);
                replacementAttempted = true;
                ReplaceWithRetry(tmp, targetFull);
            }
            catch
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                throw;
            }

            Log.Write($"UpdateInstaller.ApplyUpdate: replaced {targetFull}");

            markerPath = Path.Combine(Path.GetTempPath(), $"LaptopedWM-update-ok-{Guid.NewGuid():N}.txt");
            if (LaunchNewAndAwaitConfirmation(targetFull, targetDir, markerPath))
            {
                // Confirmed startup: keep the .bak for manual rollback and remove the marker.
                TryDeleteFile(markerPath);
                return;
            }

            Log.Write($"UpdateInstaller.ApplyUpdate: new version did not confirm startup; rolling back {targetFull}");
            TryDeleteFile(markerPath);
            if (previousBackedUp && File.Exists(bakPath))
            {
                RestoreFromBackup(bakPath, targetFull);
                Log.Write($"UpdateInstaller.ApplyUpdate: restored {targetFull} from {bakPath}");
                TryShowError(
                    "LaptopedWM could not start after installing the update, so the previous version was restored.\n\n" +
                    $"You can download the latest version manually from {UpdateChecker.ReleasesUrl}.");
                if (!string.IsNullOrEmpty(targetDir) && File.Exists(targetFull))
                    LaunchApp(targetFull, targetDir);
            }
            else
            {
                TryShowError(
                    "LaptopedWM could not install the update.\n\n" +
                    $"You can download the latest version from {UpdateChecker.ReleasesUrl}.");
                if (File.Exists(targetFull)) LaunchApp(targetFull, targetDir);
            }
            return;
        }
        catch (Exception ex)
        {
            Log.Ex("UpdateInstaller.ApplyUpdate", ex);
            TryDeleteFile(markerPath);
            // If the replacement had started, the target may hold a partial/new exe that failed
            // to start; put the backup back so the user keeps a working app.
            if (replacementAttempted && previousBackedUp && !string.IsNullOrEmpty(targetFull) && File.Exists(bakPath))
            {
                try
                {
                    RestoreFromBackup(bakPath, targetFull);
                    Log.Write($"UpdateInstaller.ApplyUpdate: restored {targetFull} from {bakPath} after install failure");
                }
                catch (Exception restoreEx)
                {
                    Log.Ex("UpdateInstaller.ApplyUpdate.RestoreOnError", restoreEx);
                }
            }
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

    private static void BackupTarget(string targetPath, string backupPath)
    {
        var sw = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                File.Copy(targetPath, backupPath, overwrite: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (sw.ElapsedMilliseconds >= ReplaceRetryMs)
                    throw new IOException($"Could not back up {targetPath} to {backupPath}: {ex.Message}", ex);
                Thread.Sleep(ReplaceRetryDelayMs);
            }
        }
    }

    private static void RestoreFromBackup(string backupPath, string targetPath)
    {
        var sw = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                // Copy (not move) so the backup remains available if restoring fails later on.
                File.Copy(backupPath, targetPath, overwrite: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (sw.ElapsedMilliseconds >= ReplaceRetryMs)
                    throw new IOException($"Could not restore {targetPath} from {backupPath}: {ex.Message}", ex);
                Thread.Sleep(ReplaceRetryDelayMs);
            }
        }
    }

    /// <summary>
    /// Starts the updated app with <see cref="GuardEnvVar"/> pointing at <paramref name="markerPath"/>
    /// and waits up to <see cref="NewProcessVerifyMs"/> for the marker while the process stays alive.
    /// On failure, any still-running process is killed before returning false.
    /// </summary>
    private static bool LaunchNewAndAwaitConfirmation(string targetFull, string targetDir, string markerPath)
    {
        bool confirmed = false;
        Process? proc = null;
        try
        {
            TryDeleteFile(markerPath);
            var psi = new ProcessStartInfo
            {
                FileName = targetFull,
                UseShellExecute = false,
                WorkingDirectory = targetDir,
            };
            psi.Environment[GuardEnvVar] = markerPath;
            proc = Process.Start(psi);
            if (proc == null)
            {
                Log.Write($"UpdateInstaller.ApplyUpdate: failed to start updated {targetFull}");
                return false;
            }

            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < NewProcessVerifyMs)
            {
                if (File.Exists(markerPath))
                {
                    // Give it a brief moment: a process that dies right after writing the marker
                    // is still a failed startup.
                    Thread.Sleep(MarkerAliveRecheckMs);
                    if (!proc.HasExited)
                    {
                        Log.Write($"UpdateInstaller.ApplyUpdate: new version started successfully (pid {proc.Id})");
                        confirmed = true;
                        return true;
                    }
                    Log.Write($"UpdateInstaller.ApplyUpdate: new process wrote the startup marker but exited (exit code {SafeExitCode(proc)})");
                    return false;
                }
                if (proc.HasExited)
                {
                    Log.Write($"UpdateInstaller.ApplyUpdate: new process exited before confirming startup (exit code {SafeExitCode(proc)})");
                    return false;
                }
                Thread.Sleep(MarkerPollMs);
            }
            Log.Write($"UpdateInstaller.ApplyUpdate: new process did not confirm startup within {NewProcessVerifyMs} ms");
            return false;
        }
        catch (Exception ex)
        {
            Log.Ex("UpdateInstaller.ApplyUpdate.LaunchNew", ex);
            return false;
        }
        finally
        {
            if (!confirmed && proc != null)
            {
                try
                {
                    if (!proc.HasExited)
                    {
                        Log.Write($"UpdateInstaller.ApplyUpdate: killing unconfirmed new process pid {proc.Id}");
                        proc.Kill(entireProcessTree: true);
                        proc.WaitForExit(3000);
                    }
                }
                catch (Exception ex) { Log.Ex("UpdateInstaller.ApplyUpdate.KillNew", ex); }
                finally { proc.Dispose(); }
            }
            else
            {
                proc?.Dispose();
            }
        }
    }

    private static string SafeExitCode(Process proc)
    {
        try { return proc.ExitCode.ToString(CultureInfo.InvariantCulture); }
        catch (Exception) { return "unknown"; }
    }

    private static void TryDeleteFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) { Log.Ex("UpdateInstaller.TryDeleteFile", ex); }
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
