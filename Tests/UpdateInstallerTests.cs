using LaptopedWM.Core;
using Xunit;

namespace LaptopedWM.Tests;

public class UpdateInstallerTests
{
    // ---------- Startup guard marker ----------

    [Fact]
    public void SignalStartupSuccessWritesGuardMarkerFromEnvVar()
    {
        string? previous = Environment.GetEnvironmentVariable(UpdateInstaller.GuardEnvVar);
        string marker = Path.Combine(Path.GetTempPath(), $"LaptopedWM-update-ok-{Guid.NewGuid():N}.txt");
        try
        {
            Assert.False(File.Exists(marker));
            Environment.SetEnvironmentVariable(UpdateInstaller.GuardEnvVar, marker);
            UpdateInstaller.SignalStartupSuccess();
            Assert.True(File.Exists(marker));
        }
        finally
        {
            Environment.SetEnvironmentVariable(UpdateInstaller.GuardEnvVar, previous);
            try { if (File.Exists(marker)) File.Delete(marker); } catch { }
        }
    }

    [Fact]
    public void SignalStartupSuccessCreatesMissingMarkerDirectory()
    {
        string? previous = Environment.GetEnvironmentVariable(UpdateInstaller.GuardEnvVar);
        string dir = Path.Combine(Path.GetTempPath(), $"LaptopedWM-guard-{Guid.NewGuid():N}");
        string marker = Path.Combine(dir, "update-ok.txt");
        try
        {
            Environment.SetEnvironmentVariable(UpdateInstaller.GuardEnvVar, marker);
            UpdateInstaller.SignalStartupSuccess();
            Assert.True(File.Exists(marker));
        }
        finally
        {
            Environment.SetEnvironmentVariable(UpdateInstaller.GuardEnvVar, previous);
            try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void SignalStartupSuccessIsNoOpWithoutEnvVar()
    {
        string? previous = Environment.GetEnvironmentVariable(UpdateInstaller.GuardEnvVar);
        try
        {
            Environment.SetEnvironmentVariable(UpdateInstaller.GuardEnvVar, null);
            UpdateInstaller.SignalStartupSuccess();
            UpdateInstaller.SignalStartupSuccess(null);
            UpdateInstaller.SignalStartupSuccess("   ");
        }
        finally
        {
            Environment.SetEnvironmentVariable(UpdateInstaller.GuardEnvVar, previous);
        }
    }

    [Fact]
    public void SignalStartupSuccessLogsAndDoesNotThrowForInvalidPath()
    {
        string? previous = Environment.GetEnvironmentVariable(UpdateInstaller.GuardEnvVar);
        string dir = Path.Combine(Path.GetTempPath(), $"LaptopedWM-guard-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            // A directory path cannot be written as a file: must be swallowed and logged.
            Environment.SetEnvironmentVariable(UpdateInstaller.GuardEnvVar, dir);
            UpdateInstaller.SignalStartupSuccess();
        }
        finally
        {
            Environment.SetEnvironmentVariable(UpdateInstaller.GuardEnvVar, previous);
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    // ---------- --apply-update target validation ----------

    private static string NewTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"LaptopedWM-installer-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void ValidateApplyTargetRejectsMissingOrRelativePaths()
    {
        Assert.NotNull(UpdateInstaller.ValidateApplyTarget(null));
        Assert.NotNull(UpdateInstaller.ValidateApplyTarget(""));
        Assert.NotNull(UpdateInstaller.ValidateApplyTarget("   "));
        string relative = UpdateInstaller.ValidateApplyTarget("LaptopedWM.exe")!;
        Assert.Contains("full path", relative);
    }

    [Fact]
    public void ValidateApplyTargetRejectsArbitraryFileNames()
    {
        string dir = NewTempDir();
        try
        {
            string evil = Path.Combine(dir, "evil.txt");
            File.WriteAllText(evil, "payload");
            string reason = UpdateInstaller.ValidateApplyTarget(evil)!;
            Assert.Contains("LaptopedWM.exe", reason);

            // Even with the location/product checks relaxed, the file name alone is rejected.
            string? reason2 = UpdateInstaller.ValidateApplyTarget(
                evil, tempRoot: Path.Combine(Path.GetTempPath(), "not-this-root"),
                windowsRoot: Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                systemRoot: Environment.SystemDirectory,
                productNameReader: _ => "LaptopedWM");
            Assert.Contains("LaptopedWM.exe", reason2);
        }
        finally { try { Directory.Delete(dir, recursive: true); } catch { } }
    }

    [Fact]
    public void ValidateApplyTargetRejectsTempAndSystemDirectories()
    {
        string dir = NewTempDir();
        try
        {
            string tempTarget = Path.Combine(dir, "LaptopedWM.exe");
            File.WriteAllText(tempTarget, "dummy");
            // The helper runs from %TEMP%; a target in %TEMP% is never a real install.
            string reason = UpdateInstaller.ValidateApplyTarget(tempTarget)!;
            Assert.Contains("temporary or system", reason);

            string winTarget = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Windows), "LaptopedWM.exe");
            Assert.NotNull(UpdateInstaller.ValidateApplyTarget(winTarget));
            string sysTarget = Path.Combine(Environment.SystemDirectory, "LaptopedWM.exe");
            Assert.NotNull(UpdateInstaller.ValidateApplyTarget(sysTarget));
        }
        finally { try { Directory.Delete(dir, recursive: true); } catch { } }
    }

    [Fact]
    public void ValidateApplyTargetAcceptsPortableInstallLocationShape()
    {
        // Portable installs outside temp/Windows must remain valid targets.
        Assert.True(UpdateInstaller.IsAllowedTargetLocation(
            @"D:\Apps\LaptopedWM.exe", null, null, null));
        Assert.True(UpdateInstaller.IsAllowedTargetLocation(
            @"C:\Program Files\LaptopedWM\LaptopedWM.exe", null, null, null));
        Assert.False(UpdateInstaller.IsAllowedTargetLocation(
            Path.Combine(Path.GetTempPath(), "LaptopedWM.exe"), null, null, null));
    }

    [Fact]
    public void ValidateApplyTargetAcceptsDummyFileWhenProductCheckPasses()
    {
        string dir = NewTempDir();
        try
        {
            string target = Path.Combine(dir, "LaptopedWM.exe");
            File.WriteAllText(target, "dummy");

            // Inject roots that do not cover the test dir, plus a product-name reader, so the
            // accept path is exercised without a real signed PE binary or a real install.
            string? reason = UpdateInstaller.ValidateApplyTarget(
                target,
                tempRoot: Path.Combine(Path.GetTempPath(), "other-temp-root"),
                windowsRoot: Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                systemRoot: Environment.SystemDirectory,
                productNameReader: _ => "LaptopedWM");
            Assert.Null(reason);

            // Name check is case-insensitive, matching Windows file system semantics.
            string mixedCase = Path.Combine(dir, "laptopedwm.EXE");
            File.WriteAllText(mixedCase, "dummy");
            Assert.Null(UpdateInstaller.ValidateApplyTarget(
                mixedCase,
                tempRoot: Path.Combine(Path.GetTempPath(), "other-temp-root"),
                windowsRoot: Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                systemRoot: Environment.SystemDirectory,
                productNameReader: _ => "LaptopedWM"));
        }
        finally { try { Directory.Delete(dir, recursive: true); } catch { } }
    }

    [Fact]
    public void ValidateApplyTargetRejectsNonLaptopedWMFile()
    {
        string dir = NewTempDir();
        try
        {
            string target = Path.Combine(dir, "LaptopedWM.exe");
            File.WriteAllText(target, "not a pe binary");
            string fakeTempRoot = Path.Combine(Path.GetTempPath(), "other-temp-root");

            // Wrong product name is rejected even inside an allowed location.
            string? wrongProduct = UpdateInstaller.ValidateApplyTarget(
                target, fakeTempRoot,
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                Environment.SystemDirectory,
                _ => "Notepad");
            Assert.Contains("not a LaptopedWM executable", wrongProduct);

            // A plain dummy file has no version info, so the real product reader rejects it too.
            string? noProduct = UpdateInstaller.ValidateApplyTarget(
                target, fakeTempRoot,
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                Environment.SystemDirectory,
                null);
            Assert.Contains("not a LaptopedWM executable", noProduct);

            // Missing target file in an allowed directory is rejected.
            string missing = Path.Combine(dir, "Missing", "LaptopedWM.exe");
            Assert.NotNull(UpdateInstaller.ValidateApplyTarget(
                missing, fakeTempRoot,
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                Environment.SystemDirectory,
                _ => "LaptopedWM"));
        }
        finally { try { Directory.Delete(dir, recursive: true); } catch { } }
    }
}
