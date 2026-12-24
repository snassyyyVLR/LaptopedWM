using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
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
    private const string AppExeFileName = "LaptopedWM.exe";
    private const string AppProductName = "LaptopedWM";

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
        => StartHelper(downloadedExePath, targetExePath, currentPid, expectedSha256Hex: null);

    /// <summary>
    /// Hardened overload. <paramref name="expectedSha256Hex"/> is the checksum verified at
    /// download time; it is re-checked here and passed to the helper so the helper can re-verify
    /// its own payload before touching the target. The payload is held open with FileShare.Read
    /// across the verify/launch window so a same-user process cannot swap it in between.
    /// </summary>
    public static bool StartHelper(string downloadedExePath, string targetExePath, int currentPid, string? expectedSha256Hex)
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
            if (string.IsNullOrWhiteSpace(expectedSha256Hex) || !UpdateChecker.IsSha256Hex(expectedSha256Hex))
            {
                Log.Write("UpdateInstaller.StartHelper: missing or invalid expected SHA-256; refusing to launch helper");
                return false;
            }
            string expectedHash = expectedSha256Hex.Trim().ToLowerInvariant();
            string targetFull = Path.GetFullPath(targetExePath);
            string? targetError = ValidateApplyTarget(targetExePath);
            if (targetError != null)
            {
                Log.Write($"UpdateInstaller.StartHelper: rejected target {targetFull}: {targetError}");
                return false;
            }
            if (!UpdateSecurity.IsSelfUpdateAllowedFor(targetFull))
            {
                Log.Write($"UpdateInstaller.StartHelper: self-update is disabled for portable copy {targetFull}");
                return false;
            }
            if (!UpdateSecurity.IsPathInUpdateRoot(downloadedExePath) ||
                UpdateSecurity.IsReparsePoint(downloadedExePath))
            {
                Log.Write($"UpdateInstaller.StartHelper: helper payload is not in the admin-only update directory: {downloadedExePath}");
                return false;
            }
            // The app may only update itself; OverlayForm passes Environment.ProcessPath.
            string? processPath = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(processPath) &&
                !string.Equals(Path.GetFullPath(processPath), targetFull, StringComparison.OrdinalIgnoreCase))
            {
                Log.Write($"UpdateInstaller.StartHelper: target {targetFull} is not the running app");
                return false;
            }
            string targetDir = Path.GetDirectoryName(targetFull)!;
            if (currentPid <= 0)
            {
                Log.Write("UpdateInstaller.StartHelper: invalid current pid");
                return false;
            }

            UpdateChecker.CleanupStaleUpdateFiles();

            string actualHash;
            using (var payload = new FileStream(downloadedExePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                actualHash = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
                if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
                {
                    Log.Write($"UpdateInstaller.StartHelper: downloaded payload checksum mismatch (expected {expectedHash}, got {actualHash}); aborting");
                    return false;
                }

                var psi = new ProcessStartInfo
                {
                    FileName = downloadedExePath,
                    Arguments = $"--apply-update \"{targetFull}\" {currentPid.ToString(CultureInfo.InvariantCulture)} {expectedHash}",
                    UseShellExecute = false,
                    WorkingDirectory = targetDir,
                };
                Process? p = Process.Start(psi);
                if (p == null)
                {
                    Log.Write("UpdateInstaller.StartHelper: Process.Start returned null");
                    return false;
                }
                Log.Write($"UpdateInstaller.StartHelper: launched update helper pid {p.Id} for target {targetFull}");
                return true;
            }
        }
        catch (Exception ex)
        {
            Log.Ex("UpdateInstaller.StartHelper", ex);
            return false;
        }
    }

    /// <summary>
    /// Returns null when <paramref name="targetExePath"/> is an acceptable update target,
    /// otherwise a short rejection reason. The helper runs elevated from %TEMP% with a target
    /// taken from its command line, so the target must be a full path to LaptopedWM.exe outside
    /// temp/Windows/System32, whose existing file identifies itself as LaptopedWM. Portable
    /// installs anywhere else (e.g. D:\Apps\LaptopedWM.exe) are allowed. The optional arguments
    /// exist so tests can inject roots and a product-name reader without a real PE binary.
    /// </summary>
    internal static string? ValidateApplyTarget(string? targetExePath)
        => ValidateApplyTarget(targetExePath, null, null, null, null);

    internal static string? ValidateApplyTarget(
        string? targetExePath,
        string? tempRoot,
        string? windowsRoot,
        string? systemRoot,
        Func<string, string?>? productNameReader)
    {
        if (string.IsNullOrWhiteSpace(targetExePath)) return "The update target path is missing.";
        string trimmed = targetExePath.Trim();
        if (!Path.IsPathFullyQualified(trimmed)) return "The update target path is not a full path.";
        string full;
        try { full = Path.GetFullPath(trimmed); }
        catch (Exception ex) { return $"The update target path is invalid: {ex.Message}"; }
        if (!string.Equals(Path.GetFileName(full), AppExeFileName, StringComparison.OrdinalIgnoreCase))
            return "The update target file name must be LaptopedWM.exe.";
        if (!IsAllowedTargetLocation(full, tempRoot, windowsRoot, systemRoot))
            return "The update target is in a temporary or system directory.";
        string? dir = Path.GetDirectoryName(full);
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            return "The update target directory does not exist.";
        if (!File.Exists(full))
            return "The update target file does not exist.";
        string? product;
        try { product = productNameReader != null ? productNameReader(full) : ReadProductName(full); }
        catch (Exception ex) { return $"The update target could not be inspected: {ex.Message}"; }
        if (!string.Equals(product?.Trim(), AppProductName, StringComparison.Ordinal))
            return "The update target is not a LaptopedWM executable.";
        return null;
    }

    internal static bool IsAllowedTargetLocation(string fullPath, string? tempRoot, string? windowsRoot, string? systemRoot)
    {
        string temp = Path.GetFullPath(tempRoot ?? Path.GetTempPath());
        string windows = Path.GetFullPath(windowsRoot ?? Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        string system = Path.GetFullPath(systemRoot ?? Environment.SystemDirectory);
        return !IsUnderDirectory(fullPath, temp)
            && !IsUnderDirectory(fullPath, windows)
            && !IsUnderDirectory(fullPath, system);
    }

    private static bool IsUnderDirectory(string fullPath, string dir)
    {
        string prefix = dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private static string? ReadProductName(string filePath)
    {
        FileVersionInfo info = FileVersionInfo.GetVersionInfo(filePath);
        return info.ProductName?.Trim();
    }

    private static string NormalizeExpectedSha256(string? expectedSha256Hex)
    {
        if (string.IsNullOrWhiteSpace(expectedSha256Hex))
            throw new InvalidOperationException("The update helper was started without an expected SHA-256 checksum; update aborted.");
        string trimmed = expectedSha256Hex.Trim();
        if (!UpdateChecker.IsSha256Hex(trimmed))
            throw new InvalidOperationException("The expected update checksum is not a valid SHA-256 hex digest; update aborted.");
        return trimmed.ToLowerInvariant();
    }

    /// <summary>
    /// Runs inside the downloaded helper exe. Waits for the old instance to exit, backs up the
    /// current target to <c>targetExe + ".bak"</c>, copies the running helper over
    /// <paramref name="targetExePath"/>, then relaunches the app and waits for it to confirm
    /// startup. If the new app exits or never confirms within ~15 s, it is killed and the backup
    /// is restored over the target. The target path is validated and the helper's own payload is
    /// re-hashed against <paramref name="expectedSha256Hex"/> before anything on disk changes.
    /// </summary>
    public static void ApplyUpdate(string targetExePath, int oldPid)
        => ApplyUpdate(targetExePath, oldPid, expectedSha256Hex: null);

    public static void ApplyUpdate(string targetExePath, int oldPid, string? expectedSha256Hex)
    {
        string? targetDir = null;
        string? targetFull = null;
        string bakPath = "";
        string markerPath = "";
        bool previousBackedUp = false;
        bool replacementAttempted = false;
        try
        {
            string? targetError = ValidateApplyTarget(targetExePath);
            if (targetError != null)
                throw new InvalidOperationException(targetError);
            targetFull = Path.GetFullPath(targetExePath);
            targetDir = Path.GetDirectoryName(targetFull);
            if (string.IsNullOrEmpty(targetDir))
                throw new InvalidOperationException("The update target directory is missing.");

            string expectedHash = NormalizeExpectedSha256(expectedSha256Hex);

            string? helperExe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(helperExe) || !File.Exists(helperExe))
                throw new InvalidOperationException("The update helper could not locate its own executable.");
            if (string.Equals(Path.GetFullPath(helperExe), targetFull, StringComparison.OrdinalIgnoreCase))
            {
                // Already running from the target location: nothing to replace, just relaunch.
                LaunchApp(targetFull, targetDir);
                return;
            }
            if (!UpdateSecurity.IsPathInUpdateRoot(helperExe) || UpdateSecurity.IsReparsePoint(helperExe))
                throw new InvalidOperationException(
                    "The update helper is not running from the admin-only update directory.");

            // The payload is this running helper exe. Re-hash it before touching the target so a
            // swapped/replaced helper file never gets installed on the expected hash's authority.
            string helperHash = UpdateChecker.ComputeSha256(helperExe);
            if (!string.Equals(helperHash, expectedHash, StringComparison.OrdinalIgnoreCase))
            {
                Log.Write($"UpdateInstaller.ApplyUpdate: helper checksum mismatch (expected {expectedHash}, got {helperHash}); aborting without modifying target");
                throw new InvalidDataException("The update helper failed its integrity check, so the update was not installed.");
            }

            WaitForOldProcessExit(oldPid);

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
                // Verify the staged copy before it replaces the target, so a corrupt or swapped
                // helper never becomes the live app.
                UpdateChecker.VerifyChecksum(tmp, expectedHash);
                replacementAttempted = true;
                ReplaceWithRetry(tmp, targetFull);
            }
            catch
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                throw;
            }
            UpdateChecker.VerifyChecksum(targetFull, expectedHash);

            Log.Write($"UpdateInstaller.ApplyUpdate: replaced {targetFull}");

            markerPath = UpdateSecurity.NewMarkerPath();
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
