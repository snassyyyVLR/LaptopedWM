using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace LaptopedWM.Native;

/// <summary>
/// Temporarily takes over Windows' shell touchpad gestures while LaptopedWM is running:
///   ThreeFingerSlideEnabled -> 0  (no native 3-finger switcher/desktop overlap)
///   FourFingerSlideEnabled  -> 0  (no native 4-finger desktop switch; 4-finger swipes are ours)
///   FourFingerTapEnabled    -> 0  (4-finger tap no longer opens the notification center)
/// Only those HKCU DWORDs are touched. Their original values (including "was not present") are
/// backed up in %APPDATA%\LaptopedWM\touchpad-gesture-backup.txt and restored on exit or when
/// takeover is turned off. A tiny watchdog process (this exe with --touchpad-watchdog &lt;pid&gt;)
/// waits for this process and restores the backup if it dies without restoring (crash, kill);
/// a backup left over from a power loss is restored at the next start.
///
/// Windows 11 25H2 caches these settings in Explorer, so a registry write alone only takes
/// effect after Explorer restarts. On build 26200+ we also notify the undocumented
/// ImmersiveSettingsCache service (IID_IImmersiveSettingsCache, setting ids 0x11, 0x12, 0x10) to
/// apply changes live. The notification is best-effort and guarded; the registry value still
/// applies on the next Explorer restart/sign-in if it is unavailable.
/// </summary>
internal static class SystemTouchpadSettings
{
    private const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad";
    private const string ThreeFingerSlide = "ThreeFingerSlideEnabled";
    private const string FourFingerSlide = "FourFingerSlideEnabled";
    private const string FourFingerTap = "FourFingerTapEnabled";
    private static readonly string[] ManagedValues = { ThreeFingerSlide, FourFingerSlide, FourFingerTap };
    private const int SettingIdFourFingerTap = 0x10;
    private const int SettingIdThreeFingerSlide = 0x11;
    private const int SettingIdFourFingerSlide = 0x12;

    private static readonly string Dir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LaptopedWM");
    private static readonly string BackupPath = Path.Combine(Dir, "touchpad-gesture-backup.txt");
    // PID of the process that wrote BackupPath: a watchdog only restores a backup its own parent
    // wrote (not one a newer instance created after the parent died).
    private static readonly string OwnerPidPath = Path.Combine(Dir, "touchpad-gesture-owner.txt");

    public static bool TakeoverActive { get; private set; }

    public static void ApplyTakeover(bool enabled)
    {
        try
        {
            if (enabled)
            {
                if (TakeoverActive) return;
                EnsureBackup();
                using RegistryKey? key = Registry.CurrentUser.OpenSubKey(KeyPath, writable: true);
                if (key == null) return;
                foreach (string value in ManagedValues)
                    key.SetValue(value, 0, RegistryValueKind.DWord);
                TakeoverActive = true;
                Core.Log.Write("Touchpad: disabled Windows 3-finger slides, 4-finger slides and 4-finger tap while running (restores on exit)");
                NotifyShellSettingsChanged();
                StartWatchdog();
            }
            else
            {
                Restore();
            }
        }
        catch (Exception ex)
        {
            Core.Log.Ex("SystemTouchpadSettings.ApplyTakeover", ex);
        }
    }

    public static void Restore()
    {
        try
        {
            RestoreBackup(staleRecovery: false);
        }
        catch (Exception ex)
        {
            Core.Log.Ex("SystemTouchpadSettings.Restore", ex);
        }
    }

    /// <summary>
    /// Startup self-heal for a crashed/force-killed/power-loss run that left the takeover backup
    /// behind: restores the backed-up registry values and deletes the backup, before the normal
    /// startup takeover captures a fresh backup of the true original values. Safe to call on every
    /// startup: returns false and does nothing when no backup exists. Returns true when a stale
    /// backup was restored.
    /// </summary>
    public static bool RecoverStaleTakeover()
    {
        try
        {
            return RestoreBackup(staleRecovery: true);
        }
        catch (Exception ex)
        {
            Core.Log.Ex("SystemTouchpadSettings.RecoverStaleTakeover", ex);
            return false;
        }
    }

    /// <summary>Watchdog entry: after the owner PID exited, restore the backup it left behind —
    /// unless a newer instance already wrote its own takeover (owner file names another PID).</summary>
    public static bool RestoreIfOwnedBy(int ownerPid)
    {
        try
        {
            if (!File.Exists(BackupPath)) return false;
            if (File.Exists(OwnerPidPath))
            {
                string text = File.ReadAllText(OwnerPidPath).Trim();
                if (int.TryParse(text, out int owner) && owner != ownerPid) return false;
            }
            return RestoreBackup(staleRecovery: true);
        }
        catch (Exception ex)
        {
            Core.Log.Ex("SystemTouchpadSettings.RestoreIfOwnedBy", ex);
            return false;
        }
    }

    private static bool RestoreBackup(bool staleRecovery)
    {
        bool restored = RestoreFromFile(BackupPath, ApplyBackupToRegistry, NotifyShellSettingsChanged,
            message => Core.Log.Write(message), staleRecovery);
        if (restored)
        {
            try { if (File.Exists(OwnerPidPath)) File.Delete(OwnerPidPath); } catch { }
        }
        return restored;
    }

    /// <summary>
    /// Restores the backup at <paramref name="backupPath"/> through <paramref name="applyBackup"/>,
    /// then deletes it. Returns false (and logs nothing) when there is no backup. Internal so tests
    /// can exercise the file lifecycle without touching the real registry or %APPDATA% backup.
    /// </summary>
    internal static bool RestoreFromFile(
        string backupPath,
        Action<IReadOnlyDictionary<string, string>> applyBackup,
        Action notify,
        Action<string> log,
        bool staleRecovery)
    {
        if (!File.Exists(backupPath))
        {
            TakeoverActive = false;
            return false;
        }

        Dictionary<string, string> backup = LoadBackup(backupPath);
        applyBackup(backup);
        File.Delete(backupPath);
        TakeoverActive = false;
        string values = string.Join(", ", backup.Select(kv => $"{kv.Key}={kv.Value}"));
        log(staleRecovery
            ? $"Touchpad: recovered stale touchpad settings backup from a previous run ({values})"
            : $"Touchpad: restored Windows touchpad settings ({values})");
        notify();
        return true;
    }

    private static void ApplyBackupToRegistry(IReadOnlyDictionary<string, string> backup)
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(KeyPath, writable: true);
        if (key == null) return;
        foreach ((string name, string saved) in backup)
        {
            if (saved.Equals("missing", StringComparison.OrdinalIgnoreCase))
                key.DeleteValue(name, throwOnMissingValue: false);
            else if (int.TryParse(saved, out int value))
                key.SetValue(name, value, RegistryValueKind.DWord);
            else
                key.DeleteValue(name, throwOnMissingValue: false);
        }
    }

    private static void EnsureBackup()
    {
        Dictionary<string, string> backup = LoadBackup();
        bool legacySingleValue = false;
        if (File.Exists(BackupPath))
        {
            string raw = File.ReadAllText(BackupPath).Trim();
            if (!raw.Contains('=') && raw.Length > 0)
            {
                backup[ThreeFingerSlide] = raw;
                legacySingleValue = true;
            }
        }

        bool changed = legacySingleValue;
        foreach (string value in ManagedValues)
        {
            if (backup.ContainsKey(value)) continue;

            // If a previous PrinceWM/dev run left the old single-value backup, the registry may
            // already be 0 from that takeover; prefer the old backup over saving "0".
            if (value == ThreeFingerSlide && ReadRegistryRaw(value) == "0")
            {
                try
                {
                    string legacyBackup = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                        "PrinceWM", "touchpad-gesture-backup.txt");
                    if (File.Exists(legacyBackup))
                    {
                        string legacyValue = File.ReadAllText(legacyBackup).Trim();
                        if (legacyValue.Length > 0)
                        {
                            backup[value] = legacyValue;
                            File.Delete(legacyBackup);
                            changed = true;
                            continue;
                        }
                    }
                }
                catch (Exception ex)
                {
                    Core.Log.Ex("SystemTouchpadSettings.EnsureBackup(legacy)", ex);
                }
            }

            backup[value] = ReadRegistryRaw(value);
            changed = true;
        }

        if (changed || !File.Exists(BackupPath)) WriteBackup(backup);
    }

    private static string ReadRegistryRaw(string valueName)
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(KeyPath, writable: false);
            object? current = key?.GetValue(valueName);
            return current switch
            {
                int i => i.ToString(),
                long l when l >= int.MinValue && l <= int.MaxValue => ((int)l).ToString(),
                _ => "missing",
            };
        }
        catch
        {
            return "missing";
        }
    }

    internal static Dictionary<string, string> ParseBackupText(string text)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        text = text.Trim();
        if (text.Length == 0) return result;
        // Legacy single-value format: the file held only the three-finger slide value.
        if (!text.Contains('='))
        {
            result[ThreeFingerSlide] = text;
            return result;
        }
        foreach (string line in text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = line.IndexOf('=');
            if (eq <= 0) continue;
            string name = line[..eq].Trim();
            string value = line[(eq + 1)..].Trim();
            if (name.Length > 0 && value.Length > 0) result[name] = value;
        }
        return result;
    }

    internal static string FormatBackupText(IEnumerable<KeyValuePair<string, string>> backup) =>
        string.Join(Environment.NewLine, backup.Select(kv => $"{kv.Key}={kv.Value}")) + Environment.NewLine;

    private static Dictionary<string, string> LoadBackup() => LoadBackup(BackupPath);

    private static Dictionary<string, string> LoadBackup(string path)
    {
        if (!File.Exists(path)) return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            return ParseBackupText(File.ReadAllText(path));
        }
        catch (Exception ex)
        {
            Core.Log.Ex("SystemTouchpadSettings.LoadBackup", ex);
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static void WriteBackup(Dictionary<string, string> backup)
    {
        Directory.CreateDirectory(Dir);
        File.WriteAllText(BackupPath, FormatBackupText(backup));
        try { File.WriteAllText(OwnerPidPath, Environment.ProcessId.ToString()); } catch { }
    }

    // ---------------------------------------------------------------------------------------
    // Windows 11 25H2 live refresh: undocumented ImmersiveSettingsCache notification.
    // ---------------------------------------------------------------------------------------

    private static readonly Guid ClsidImmersiveShell =
        new("c2f03a33-21f5-47fa-b4bb-156362a2f239");
    private static readonly Guid SidImmersiveSettingsCache =
        new("53660488-8855-460b-a9ab-5cfc6b5012ca");
    private static readonly Guid IidImmersiveSettingsCache =
        new("4214f6fa-eb36-4e2f-9ca2-23fdc1832df7");
    private const uint ClsctxLocalServer = 0x4;

    [ComImport]
    [Guid("6d5140c1-7436-11ce-8034-00aa006009fa")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IServiceProvider
    {
        [PreserveSig]
        int QueryService(ref Guid guidService, ref Guid riid,
            [MarshalAs(UnmanagedType.Interface)] out IImmersiveSettingsCache? ppvObject);
    }

    [ComImport]
    [Guid("4214f6fa-eb36-4e2f-9ca2-23fdc1832df7")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IImmersiveSettingsCache
    {
        [PreserveSig]
        int OnSettingChanged(int settingId);
    }

    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(
        ref Guid rclsid, IntPtr pUnkOuter, uint dwClsContext, ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IServiceProvider? ppv);

    [DllImport("ole32.dll")]
    private static extern int CoInitializeEx(IntPtr pvReserved, uint coInit);

    private static bool _watchdogStarted;

    /// <summary>Launches this exe in --touchpad-watchdog mode, waiting on this process: if it
    /// exits without restoring the backup (crash, kill, TerminateProcess), the watchdog puts the
    /// user's touchpad settings back. Started once per process.</summary>
    private static void StartWatchdog()
    {
        if (_watchdogStarted) return;
        _watchdogStarted = true;
        try
        {
            string? exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return;
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = exe,
                Arguments = $"--touchpad-watchdog {Environment.ProcessId}",
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden,
            };
            System.Diagnostics.Process.Start(psi);
        }
        catch (Exception ex)
        {
            Core.Log.Ex("SystemTouchpadSettings.StartWatchdog", ex);
        }
    }

    private static void NotifyShellSettingsChanged()
    {
        int build = Environment.OSVersion.Version.Build;
        if (build < 26200) return;

        try
        {
            CoInitializeEx(IntPtr.Zero, 0x2 /* COINIT_APARTMENTTHREADED */);
            Guid clsid = ClsidImmersiveShell;
            Guid iidProvider = new("6d5140c1-7436-11ce-8034-00aa006009fa");
            int hr = CoCreateInstance(ref clsid, IntPtr.Zero, ClsctxLocalServer, ref iidProvider, out IServiceProvider? provider);
            if (hr < 0 || provider == null)
            {
                Core.Log.Write($"Touchpad: ImmersiveShell unavailable hr=0x{hr:X8} (registry applies on Explorer restart)");
                return;
            }

            try
            {
                Guid sid = SidImmersiveSettingsCache;
                Guid iid = IidImmersiveSettingsCache;
                hr = provider.QueryService(ref sid, ref iid, out IImmersiveSettingsCache? cache);
                if (hr < 0 || cache == null)
                {
                    Core.Log.Write($"Touchpad: settings cache unavailable hr=0x{hr:X8} (registry applies on Explorer restart)");
                    return;
                }

                try
                {
                    int hr3 = cache.OnSettingChanged(SettingIdThreeFingerSlide);
                    int hr5 = cache.OnSettingChanged(SettingIdFourFingerSlide);
                    int hr4 = cache.OnSettingChanged(SettingIdFourFingerTap);
                    Core.Log.Write($"Touchpad: notified shell (3-finger=0x{hr3:X8}, 4-finger-slide=0x{hr5:X8}, 4-finger-tap=0x{hr4:X8})");
                }
                finally
                {
                    if (Marshal.IsComObject(cache)) Marshal.ReleaseComObject(cache);
                }
            }
            finally
            {
                if (Marshal.IsComObject(provider)) Marshal.ReleaseComObject(provider);
            }
        }
        catch (Exception ex)
        {
            Core.Log.Ex("SystemTouchpadSettings.NotifyShellSettingsChanged", ex);
        }
    }
}
