using LaptopedWM.Native;
using Xunit;

namespace LaptopedWM.Tests;

public class TouchpadBackupTests
{
    [Fact]
    public void ParseBackupText_ParsesKeyValueLines()
    {
        var parsed = SystemTouchpadSettings.ParseBackupText(
            "ThreeFingerSlideEnabled=1\r\nFourFingerTapEnabled=missing\r\n");

        Assert.Equal(2, parsed.Count);
        Assert.Equal("1", parsed["ThreeFingerSlideEnabled"]);
        Assert.Equal("missing", parsed["fourfingertapenabled"]); // case-insensitive, like the registry names
    }

    [Fact]
    public void ParseBackupText_ParsesLegacySingleValueFormat()
    {
        var parsed = SystemTouchpadSettings.ParseBackupText("1\r\n");

        Assert.Single(parsed);
        Assert.Equal("1", parsed["ThreeFingerSlideEnabled"]);
    }

    [Fact]
    public void ParseBackupText_EmptyAndMalformedInput_YieldsNothing()
    {
        Assert.Empty(SystemTouchpadSettings.ParseBackupText(""));
        Assert.Empty(SystemTouchpadSettings.ParseBackupText("   \r\n"));
        Assert.Empty(SystemTouchpadSettings.ParseBackupText("=1\r\nNoEquals\r\n=missing\r\n"));
    }

    [Fact]
    public void FormatBackupText_RoundTripsThroughParser()
    {
        var backup = new Dictionary<string, string>
        {
            ["ThreeFingerSlideEnabled"] = "0",
            ["FourFingerTapEnabled"] = "missing",
        };

        string text = SystemTouchpadSettings.FormatBackupText(backup);
        var parsed = SystemTouchpadSettings.ParseBackupText(text);

        Assert.Equal(backup, parsed);
        Assert.EndsWith(Environment.NewLine, text);
    }

    [Fact]
    public void RestoreFromFile_NoBackup_DoesNothing()
    {
        string dir = Path.Combine(Path.GetTempPath(), "LaptopedWM-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "touchpad-gesture-backup.txt");
            bool applied = false, notified = false, logged = false;

            bool restored = SystemTouchpadSettings.RestoreFromFile(
                path,
                _ => applied = true,
                () => notified = true,
                _ => logged = true,
                staleRecovery: true);

            Assert.False(restored);
            Assert.False(applied);
            Assert.False(notified);
            Assert.False(logged);
            Assert.False(File.Exists(path));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void RestoreFromFile_StaleBackup_AppliesOriginalValuesAndDeletesBackup()
    {
        string dir = Path.Combine(Path.GetTempPath(), "LaptopedWM-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "touchpad-gesture-backup.txt");
            File.WriteAllText(path,
                "ThreeFingerSlideEnabled=1" + Environment.NewLine +
                "FourFingerTapEnabled=missing" + Environment.NewLine);
            IReadOnlyDictionary<string, string>? applied = null;
            string? logMessage = null;
            bool notified = false;

            bool restored = SystemTouchpadSettings.RestoreFromFile(
                path,
                backup => applied = backup,
                () => notified = true,
                message => logMessage = message,
                staleRecovery: true);

            Assert.True(restored);
            Assert.NotNull(applied);
            Assert.Equal("1", applied!["ThreeFingerSlideEnabled"]);
            Assert.Equal("missing", applied["FourFingerTapEnabled"]);
            Assert.False(File.Exists(path));
            Assert.True(notified);
            Assert.Contains("recovered stale touchpad", logMessage);
            Assert.Contains("ThreeFingerSlideEnabled=1", logMessage);
            Assert.False(SystemTouchpadSettings.TakeoverActive);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void RestoreFromFile_NormalRestore_LogsRestoreNotRecovery()
    {
        string dir = Path.Combine(Path.GetTempPath(), "LaptopedWM-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "touchpad-gesture-backup.txt");
            File.WriteAllText(path, "ThreeFingerSlideEnabled=1" + Environment.NewLine);
            string? logMessage = null;

            bool restored = SystemTouchpadSettings.RestoreFromFile(
                path,
                _ => { },
                () => { },
                message => logMessage = message,
                staleRecovery: false);

            Assert.True(restored);
            Assert.False(File.Exists(path));
            Assert.Contains("restored Windows touchpad settings", logMessage);
            Assert.DoesNotContain("recovered stale", logMessage);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
