using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace LaptopedWM.Native;

/// <summary>
/// Temporarily disables Windows' own three-finger slide gestures while LaptopedWM is running, so
/// the shell's task switcher / virtual-desktop swipe cannot overlap LaptopedWM's Raw Input
/// gestures. LaptopedWM's own gesture tracker ignores this registry value while takeover is on.
///
/// Only one HKCU DWORD is touched:
///   HKCU\Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad\ThreeFingerSlideEnabled
/// The original value (including "was not present") is backed up under
/// %APPDATA%\LaptopedWM and restored when LaptopedWM exits or takeover is turned off.
///
/// Windows 11 25H2 caches touchpad gesture settings in Explorer, so a registry write alone only
/// takes effect after Explorer restarts. On build 26200+ we also notify the undocumented
/// ImmersiveSettingsCache service (IID_IImmersiveSettingsCache, setting id 0x11) to apply the
/// change live. That notification is best-effort and fully guarded; if it is unavailable the
/// registry value still applies on the next Explorer restart/sign-in.
/// </summary>
internal static class SystemTouchpadSettings
{
    private const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad";
    private const string ValueName = "ThreeFingerSlideEnabled";

    private static readonly string Dir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LaptopedWM");
    private static readonly string BackupPath = Path.Combine(Dir, "touchpad-gesture-backup.txt");

    public static bool TakeoverActive { get; private set; }

    /// <summary>
    /// Applies the desired takeover state. Idempotent and failure-tolerant. When disabling
    /// takeover, restores the value saved before takeover began (if one was saved).
    /// </summary>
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
                key.SetValue(ValueName, 0, RegistryValueKind.DWord);
                TakeoverActive = true;
                Core.Log.Write("Touchpad: disabled Windows 3-finger slides while running (restores on exit)");
                NotifyShellSettingChanged();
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

    /// <summary>Restores the saved Windows value and removes the backup marker.</summary>
    public static void Restore()
    {
        try
        {
            if (!File.Exists(BackupPath))
            {
                TakeoverActive = false;
                return;
            }

            string saved = File.ReadAllText(BackupPath).Trim();
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(KeyPath, writable: true);
            if (key != null)
            {
                if (saved.Equals("missing", StringComparison.OrdinalIgnoreCase))
                    key.DeleteValue(ValueName, throwOnMissingValue: false);
                else if (int.TryParse(saved, out int value))
                    key.SetValue(ValueName, value, RegistryValueKind.DWord);
                else
                    key.DeleteValue(ValueName, throwOnMissingValue: false);
            }

            File.Delete(BackupPath);
            TakeoverActive = false;
            Core.Log.Write($"Touchpad: restored Windows 3-finger setting ({saved})");
            NotifyShellSettingChanged();
        }
        catch (Exception ex)
        {
            Core.Log.Ex("SystemTouchpadSettings.Restore", ex);
        }
    }

    private static void EnsureBackup()
    {
        if (File.Exists(BackupPath)) return; // keep the original across crashes/restarts

        string saved = "missing";
        bool currentIsZero = false;
        using (RegistryKey? key = Registry.CurrentUser.OpenSubKey(KeyPath, writable: false))
        {
            object? current = key?.GetValue(ValueName);
            if (current is int i) { saved = i.ToString(); currentIsZero = i == 0; }
            else if (current is long l && l >= int.MinValue && l <= int.MaxValue)
            {
                int value = (int)l;
                saved = value.ToString();
                currentIsZero = value == 0;
            }
            else if (current != null) saved = "missing";
        }

        // If the registry is already 0, a previous PrinceWM/dev run may have taken it over and
        // left the real original value in the old data folder. Prefer that over saving "0".
        if (currentIsZero)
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
                        Directory.CreateDirectory(Dir);
                        File.WriteAllText(BackupPath, legacyValue);
                        File.Delete(legacyBackup);
                        return;
                    }
                }
            }
            catch (Exception ex)
            {
                Core.Log.Ex("SystemTouchpadSettings.EnsureBackup(legacy)", ex);
            }
        }

        Directory.CreateDirectory(Dir);
        File.WriteAllText(BackupPath, saved);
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
    private const int SettingIdThreeFingerSlideEnabled = 0x11;

    [ComImport]
    [Guid("6d5140c1-7436-11ce-8034-00aa006009fa")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IServiceProvider
    {
        [PreserveSig]
        int QueryService(ref Guid guidService, ref Guid riid,
            [MarshalAs(UnmanagedType.Interface)] out IImmersiveSettingsCache? ppvObject);
    }

    // Method order matters: IUnknown (3 slots), then OnSettingChanged is slot 3 (index 0 here).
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

    private static void NotifyShellSettingChanged()
    {
        // The cached setting lives in the Windows 11 25H2 shell. Only attempt the undocumented
        // COM notification there; older builds simply pick the registry value up on restart.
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
                    hr = cache.OnSettingChanged(SettingIdThreeFingerSlideEnabled);
                    Core.Log.Write($"Touchpad: notified shell of 3-finger slide change hr=0x{hr:X8}");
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
            Core.Log.Ex("SystemTouchpadSettings.NotifyShellSettingChanged", ex);
        }
    }
}
