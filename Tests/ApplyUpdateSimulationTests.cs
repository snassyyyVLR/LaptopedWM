using System.Reflection;
using LaptopedWM.Core;
using Xunit;

namespace LaptopedWM.Tests;

/// <summary>
/// Pure seams of <see cref="UpdateInstaller"/> that do not launch processes, show message boxes or
/// write to disk. ApplyUpdate / StartHelper themselves log, touch the filesystem, spawn processes
/// or show WinForms dialogs, so they are not invoked here.
/// </summary>
public class ApplyUpdateSimulationTests
{
    private static readonly MethodInfo NormalizeMethod =
        typeof(UpdateInstaller).GetMethod("NormalizeExpectedSha256", BindingFlags.NonPublic | BindingFlags.Static)
        ?? throw new InvalidOperationException("UpdateInstaller.NormalizeExpectedSha256 not found");

    private static string Normalize(string? value)
    {
        try
        {
            return (string)NormalizeMethod.Invoke(null, new object?[] { value })!;
        }
        catch (TargetInvocationException ex) when (ex.InnerException != null)
        {
            throw ex.InnerException;
        }
    }

    // ---------- NormalizeExpectedSha256 (pure, private) ----------

    [Fact]
    public void NormalizeExpectedSha256_TrimsAndLowercasesValidDigest()
    {
        string upper = new string('A', 64);

        Assert.Equal(new string('a', 64), Normalize(upper));
        Assert.Equal(new string('a', 64), Normalize("  \t" + upper + "\r\n"));
        string mixed = "0123456789ABCDEF" + new string('f', 48);
        Assert.Equal("0123456789abcdef" + new string('f', 48), Normalize(mixed));
    }

    [Fact]
    public void NormalizeExpectedSha256_RejectsMissingDigest()
    {
        foreach (string? value in new[] { null, "", "   ", "\t\r\n" })
        {
            InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => Normalize(value));
            Assert.Contains("without an expected SHA-256", ex.Message);
        }
    }

    [Fact]
    public void NormalizeExpectedSha256_RejectsMalformedDigest()
    {
        string[] malformed =
        {
            new string('a', 63),
            new string('a', 65),
            new string('g', 64),
            new string('a', 32) + " " + new string('a', 31),
        };

        foreach (string value in malformed)
        {
            InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => Normalize(value));
            Assert.Contains("not a valid SHA-256", ex.Message);
        }
    }

    // ---------- ValidateApplyTarget location helper edge cases ----------

    [Fact]
    public void IsAllowedTargetLocation_RejectsChildrenOfInjectedRootsCaseInsensitively()
    {
        const string tempRoot = @"C:\Root\Temp";
        const string windowsRoot = @"C:\Root\Windows";
        const string systemRoot = @"C:\Root\Windows\System32";

        Assert.False(UpdateInstaller.IsAllowedTargetLocation(
            @"C:\Root\Temp\LaptopedWM.exe", tempRoot, windowsRoot, systemRoot));
        Assert.False(UpdateInstaller.IsAllowedTargetLocation(
            @"c:\root\temp\sub\LaptopedWM.exe", tempRoot, windowsRoot, systemRoot));
        Assert.False(UpdateInstaller.IsAllowedTargetLocation(
            @"C:\Root\Windows\LaptopedWM.exe", tempRoot, windowsRoot, systemRoot));
        Assert.False(UpdateInstaller.IsAllowedTargetLocation(
            @"C:\Root\Windows\System32\LaptopedWM.exe", tempRoot, windowsRoot, systemRoot));
        // Trailing separators on the injected roots must not change the decision.
        Assert.False(UpdateInstaller.IsAllowedTargetLocation(
            @"C:\Root\Temp\LaptopedWM.exe", tempRoot + @"\", windowsRoot + @"\", systemRoot + @"\"));
    }

    [Fact]
    public void IsAllowedTargetLocation_AllowsSiblingDirectoriesWithSharedPrefix()
    {
        const string tempRoot = @"C:\Root\Temp";
        const string windowsRoot = @"C:\Root\Windows";
        const string systemRoot = @"C:\Root\Windows\System32";

        Assert.True(UpdateInstaller.IsAllowedTargetLocation(
            @"C:\Root\TempX\LaptopedWM.exe", tempRoot, windowsRoot, systemRoot));
        Assert.True(UpdateInstaller.IsAllowedTargetLocation(
            @"C:\Root\WindowsApps\LaptopedWM.exe", tempRoot, windowsRoot, systemRoot));
        Assert.True(UpdateInstaller.IsAllowedTargetLocation(
            @"D:\Apps\LaptopedWM.exe", tempRoot, windowsRoot, systemRoot));
    }
}
