using LaptopedWM.Core;
using Xunit;

namespace LaptopedWM.Tests;

public class UpdateCheckerTests
{
    private const string HashA = "1c33c52a6f074b2afde064f1e7631dfd1fc388872d98c296b7659e77bb77e69a";
    private const string HashB = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    private static string SampleReleaseJson(
        string tag = "v1.6.0",
        bool includeExe = true,
        bool includeSums = true,
        string? body = "## Changes\n- Faster updates")
    {
        var assets = new List<string>();
        if (includeExe)
            assets.Add($$"""{"name":"LaptopedWM.exe","browser_download_url":"https://github.com/snassyyyVLR/LaptopedWM/releases/download/{{tag}}/LaptopedWM.exe"}""");
        if (includeSums)
            assets.Add($$"""{"name":"SHA256SUMS.txt","browser_download_url":"https://github.com/snassyyyVLR/LaptopedWM/releases/download/{{tag}}/SHA256SUMS.txt"}""");
        assets.Add($$"""{"name":"LaptopedWM-{{tag}}-win-x64.zip","browser_download_url":"https://github.com/snassyyyVLR/LaptopedWM/releases/download/{{tag}}/LaptopedWM-{{tag}}-win-x64.zip"}""");

        string bodyJson = body == null ? "null" : System.Text.Json.JsonSerializer.Serialize(body);
        return $$"""
        {
          "tag_name": "{{tag}}",
          "name": "LaptopedWM {{tag}}",
          "html_url": "https://github.com/snassyyyVLR/LaptopedWM/releases/tag/{{tag}}",
          "body": {{bodyJson}},
          "draft": false,
          "prerelease": false,
          "assets": [ {{string.Join(",", assets)}} ]
        }
        """;
    }

    // ---------- SHA256SUMS parsing ----------

    [Fact]
    public void ParseChecksumHandlesTwoSpacesFormat()
    {
        string sums = $"{HashA}  LaptopedWM.exe\n{HashB}  LaptopedWM-v1.6.0-win-x64.zip\n";
        Assert.Equal(HashA, UpdateChecker.ParseChecksumForFile(sums, "LaptopedWM.exe"));
    }

    [Fact]
    public void ParseChecksumHandlesAsteriskBinaryMarker()
    {
        string sums = $"{HashB} *LaptopedWM.exe\r\n{HashA} *LaptopedWM-v1.5.0-win-x64.zip\r\n";
        Assert.Equal(HashB, UpdateChecker.ParseChecksumForFile(sums, "LaptopedWM.exe"));
    }

    [Fact]
    public void ParseChecksumMatchesFileNameCaseInsensitively()
    {
        string sums = $"{HashA} *laptopedwm.EXE\n";
        Assert.Equal(HashA, UpdateChecker.ParseChecksumForFile(sums, "LaptopedWM.exe"));
    }

    [Fact]
    public void ParseChecksumReturnsNullWhenExeEntryMissing()
    {
        string sums = $"{HashB}  LaptopedWM-v1.6.0-win-x64.zip\n";
        Assert.Null(UpdateChecker.ParseChecksumForFile(sums, "LaptopedWM.exe"));
        Assert.Null(UpdateChecker.ParseChecksumForFile("", "LaptopedWM.exe"));
        Assert.Null(UpdateChecker.ParseChecksumForFile("# comment only\n", "LaptopedWM.exe"));
    }

    [Fact]
    public void ParseChecksumHandlesBomAndTabs()
    {
        string sums = $"\uFEFF{HashA}\tLaptopedWM.exe\r\n";
        Assert.Equal(HashA, UpdateChecker.ParseChecksumForFile(sums, "LaptopedWM.exe"));
    }

    // ---------- Checksum verification of real files ----------

    [Fact]
    public void ComputeSha256MatchesKnownVector()
    {
        string path = Path.Combine(Path.GetTempPath(), $"LaptopedWM-sha-{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(path, "abc");
            Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", UpdateChecker.ComputeSha256(path));
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public void VerifyChecksumPassesForMatchingHash()
    {
        string path = Path.Combine(Path.GetTempPath(), $"LaptopedWM-verify-{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllBytes(path, new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 });
            string hash = UpdateChecker.ComputeSha256(path);
            UpdateChecker.VerifyChecksum(path, hash);
            UpdateChecker.VerifyChecksum(path, hash.ToUpperInvariant());
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public void VerifyChecksumThrowsInvalidDataExceptionOnMismatch()
    {
        string path = Path.Combine(Path.GetTempPath(), $"LaptopedWM-verify-{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllBytes(path, new byte[] { 9, 8, 7 });
            Assert.Throws<InvalidDataException>(() => UpdateChecker.VerifyChecksum(path, HashA));
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    // ---------- Release JSON parsing / asset selection ----------

    [Fact]
    public void ParseLatestReleaseSelectsExeAndChecksumAssets()
    {
        UpdateInfo? info = UpdateChecker.ParseLatestRelease(SampleReleaseJson(), new Version(1, 5, 0));

        Assert.NotNull(info);
        Assert.Equal("v1.6.0", info!.Tag);
        Assert.Equal(new Version(1, 6, 0), info.Version);
        Assert.Equal("https://github.com/snassyyyVLR/LaptopedWM/releases/download/v1.6.0/LaptopedWM.exe", info.ExeUrl);
        Assert.Equal("https://github.com/snassyyyVLR/LaptopedWM/releases/download/v1.6.0/SHA256SUMS.txt", info.Sha256Url);
        Assert.Equal("https://github.com/snassyyyVLR/LaptopedWM/releases/tag/v1.6.0", info.ReleaseUrl);
        Assert.Contains("Faster updates", info.Notes);
    }

    [Fact]
    public void ParseLatestReleaseHandlesMissingChecksumsAsset()
    {
        UpdateInfo? info = UpdateChecker.ParseLatestRelease(
            SampleReleaseJson(includeSums: false), new Version(1, 5, 0));

        Assert.NotNull(info);
        Assert.Null(info!.Sha256Url);
        Assert.Equal(
            "https://github.com/snassyyyVLR/LaptopedWM/releases/download/v1.6.0/SHA256SUMS.txt",
            UpdateChecker.ChecksumsUrlFor(info));
    }

    [Fact]
    public void ParseLatestReleaseReturnsNullWhenExeAssetMissing()
    {
        Assert.Null(UpdateChecker.ParseLatestRelease(
            SampleReleaseJson(includeExe: false), new Version(1, 5, 0)));
    }

    [Fact]
    public void ParseLatestReleaseReturnsNullWhenNotNewerOrInvalid()
    {
        Assert.Null(UpdateChecker.ParseLatestRelease(SampleReleaseJson("v1.5.0"), new Version(1, 5, 0)));
        Assert.Null(UpdateChecker.ParseLatestRelease(SampleReleaseJson("v1.4.9"), new Version(1, 5, 0)));
        Assert.Null(UpdateChecker.ParseLatestRelease(SampleReleaseJson("not-a-version"), new Version(1, 5, 0)));
        Assert.Null(UpdateChecker.ParseLatestRelease("{}", new Version(1, 5, 0)));
        Assert.Null(UpdateChecker.ParseLatestRelease("[]", new Version(1, 5, 0)));
    }

    // ---------- Version comparison ----------

    [Theory]
    [InlineData("1.6.0", "1.5.0", true)]
    [InlineData("v1.6.0", "1.5.0", true)]
    [InlineData("V2.0.0", "1.9.9", true)]
    [InlineData("1.10.0", "1.9.0", true)]
    [InlineData("1.5.1", "1.5.0", true)]
    [InlineData("1.5.0", "1.5.0", false)]
    [InlineData("1.4.9", "1.5.0", false)]
    [InlineData("1.5", "1.5.0", false)]
    [InlineData("1.5.1-beta.2", "1.5.0", true)]
    public void TagVersionComparison(string tag, string current, bool expectedNewer)
    {
        Assert.True(UpdateChecker.TryParseTagVersion(tag, out Version latest));
        Assert.Equal(expectedNewer, UpdateChecker.IsNewer(latest, Version.Parse(current)));
    }

    [Fact]
    public void InvalidTagDoesNotParse()
    {
        Assert.False(UpdateChecker.TryParseTagVersion("release", out _));
        Assert.False(UpdateChecker.TryParseTagVersion("", out _));
    }

    [Fact]
    public void NewerTagReleaseIsReturnedForOlderCurrent()
    {
        UpdateInfo? info = UpdateChecker.ParseLatestRelease(SampleReleaseJson("v1.10.0"), new Version(1, 9, 0));
        Assert.NotNull(info);
        Assert.Equal(new Version(1, 10, 0), info!.Version);
    }

    // ---------- Skipped-version persistence (temp paths only; never touches %APPDATA%) ----------

    private static string NewTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"LaptopedWM-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void SkippedTagRoundTripsThroughFile()
    {
        string dir = NewTempDir();
        string path = Path.Combine(dir, "skipped-update.txt");
        try
        {
            Assert.Null(UpdateChecker.ReadSkippedTag(path));

            UpdateChecker.WriteSkippedTag(path, "v1.6.0");
            string? stored = UpdateChecker.ReadSkippedTag(path);
            Assert.Equal("v1.6.0", stored);
            Assert.True(UpdateChecker.IsSkippedTag(stored, "v1.6.0"));
            Assert.True(UpdateChecker.IsSkippedTag(stored, " V1.6.0 "));
            Assert.False(UpdateChecker.IsSkippedTag(stored, "v1.6.1"));
            Assert.False(UpdateChecker.IsSkippedTag(stored, null));
            Assert.False(UpdateChecker.IsSkippedTag(null, "v1.6.0"));
        }
        finally { try { Directory.Delete(dir, recursive: true); } catch { } }
    }

    [Fact]
    public void SkippedTagOverwriteAndClear()
    {
        string dir = NewTempDir();
        string path = Path.Combine(dir, "nested", "skipped-update.txt");
        try
        {
            UpdateChecker.WriteSkippedTag(path, "v1.6.0");
            UpdateChecker.WriteSkippedTag(path, "  v1.7.0  ");
            Assert.Equal("v1.7.0", UpdateChecker.ReadSkippedTag(path));

            UpdateChecker.WriteSkippedTag(path, "   ");
            Assert.False(File.Exists(path));
            Assert.Null(UpdateChecker.ReadSkippedTag(path));

            UpdateChecker.WriteSkippedTag(path, "v1.8.0");
            Assert.True(File.Exists(path));
            UpdateChecker.WriteSkippedTag(path, null);
            Assert.False(File.Exists(path));
            Assert.Null(UpdateChecker.ReadSkippedTag(path));
        }
        finally { try { Directory.Delete(dir, recursive: true); } catch { } }
    }

    [Fact]
    public void SkippedTagReadTrimsWhitespaceAndBom()
    {
        string dir = NewTempDir();
        string path = Path.Combine(dir, "skipped-update.txt");
        try
        {
            File.WriteAllText(path, "\uFEFFv1.6.0\r\n");
            Assert.Equal("v1.6.0", UpdateChecker.ReadSkippedTag(path));

            File.WriteAllText(path, "  \r\n\t");
            Assert.Null(UpdateChecker.ReadSkippedTag(path));
        }
        finally { try { Directory.Delete(dir, recursive: true); } catch { } }
    }

    [Fact]
    public void IsSkippedTagHandlesMissingOrEmptyValues()
    {
        Assert.False(UpdateChecker.IsSkippedTag(null, "v1.6.0"));
        Assert.False(UpdateChecker.IsSkippedTag("   ", "v1.6.0"));
        Assert.False(UpdateChecker.IsSkippedTag("v1.6.0", ""));
        Assert.False(UpdateChecker.IsSkippedTag("v1.6.0", null));
    }
}

public class UpdateInstallerTests
{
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
}
