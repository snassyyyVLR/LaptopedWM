using System.Security.AccessControl;
using System.Security.Principal;

namespace LaptopedWM.Core;

/// <summary>
/// Security helpers for the self-updater. LaptopedWM runs elevated, so an update payload must
/// live in an admin-only directory (never %TEMP% or another user-writable folder) and portable
/// copies outside Program Files must not replace themselves.
/// </summary>
internal static class UpdateSecurity
{
    private const string UpdateSubDir = "LaptopedWM";
    private const string DownloadsSubDir = "updates";

    public static string UpdateRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            UpdateSubDir, DownloadsSubDir);

    /// <summary>Creates the admin-only update directory if needed, verifies no component is a
    /// junction/symlink, applies an explicit protected ACL (Administrators + SYSTEM only), and
    /// returns its full path. Throws on any unsafe or unexpected state.</summary>
    public static string EnsureSecureUpdateRoot() => EnsureSecureUpdateRoot(UpdateRoot);

    internal static string EnsureSecureUpdateRoot(string root)
    {
        string full = Path.GetFullPath(root);
        string? parent = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(parent)) SecureDirectory(parent);
        SecureDirectory(full);
        return full;
    }

    private static void SecureDirectory(string dir)
    {
        if (!Path.IsPathFullyQualified(dir))
            throw new InvalidOperationException("The update directory path is not absolute.");
        var info = new DirectoryInfo(dir);
        if (info.Exists)
        {
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException(
                    $"Refusing to use '{dir}' for updates: the directory is a junction or symbolic link.");
        }
        else
        {
            Directory.CreateDirectory(dir);
            info.Refresh();
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException(
                    $"Refusing to use '{dir}' for updates: the directory became a junction or symbolic link.");
        }

        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        const InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        security.AddAccessRule(new FileSystemAccessRule(admins, FileSystemRights.FullControl,
            inherit, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(system, FileSystemRights.FullControl,
            inherit, PropagationFlags.None, AccessControlType.Allow));
        info.SetAccessControl(security);
    }

    /// <summary>Fresh destination path inside the admin-only update directory.</summary>
    public static string NewPayloadPath(string prefix)
    {
        string root = EnsureSecureUpdateRoot();
        return Path.Combine(root, $"{prefix}{Guid.NewGuid():N}.exe");
    }

    /// <summary>Fresh startup-confirmation marker inside the admin-only update directory.</summary>
    public static string NewMarkerPath()
    {
        string root = EnsureSecureUpdateRoot();
        return Path.Combine(root, $"LaptopedWM-update-ok-{Guid.NewGuid():N}.txt");
    }

    internal static bool IsPathInUpdateRoot(string? path, string? root = null)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            string fullRoot = Path.GetFullPath(root ?? UpdateRoot)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string full = Path.GetFullPath(path);
            return full.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    public static bool IsReparsePoint(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return true;
        try
        {
            if (!File.Exists(path) && !Directory.Exists(path)) return false;
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch { return true; }
    }

    /// <summary>True only for copies installed under Program Files (where the Inno installer
    /// places LaptopedWM). Portable copies elsewhere are user-writable and must update via the
    /// release page instead of self-replacing.</summary>
    public static bool IsSelfUpdateAllowed() => IsSelfUpdateAllowedFor(Environment.ProcessPath);

    internal static bool IsSelfUpdateAllowedFor(string? exePath, string? programFiles = null,
        string? programFilesX86 = null)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return false;
        string full;
        try { full = Path.GetFullPath(exePath); } catch { return false; }
        string[] roots =
        {
            programFiles ?? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            programFilesX86 ?? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        };
        foreach (string root in roots)
        {
            if (string.IsNullOrWhiteSpace(root)) continue;
            string r = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            if (full.StartsWith(r, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }
}
