using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using Microsoft.Win32;

namespace Klyro.Core.Security;

/// <summary>
/// Interface abstracting Windows Registry read/write operations so system lockdown
/// backup and restoration logic can be thoroughly unit-tested without mutating live OS hives.
/// </summary>
public interface ISystemRegistryAccessor
{
    bool SubKeyExists(string hive, string subKey);
    bool TryGetValue(string hive, string subKey, string valueName, out object? value, out RegistryValueKind kind);
    void SetValue(string hive, string subKey, string valueName, object value, RegistryValueKind kind);
    void DeleteValue(string hive, string subKey, string valueName);
    void DeleteSubKeyTree(string hive, string subKey);
    bool IsSubKeyEmpty(string hive, string subKey);
}

public sealed class WindowsRegistryAccessor : ISystemRegistryAccessor
{
    public bool SubKeyExists(string hive, string subKey)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return false;
        using var root = OpenHive(hive);
        using var key = root?.OpenSubKey(subKey, writable: false);
        return key != null;
    }

    public bool TryGetValue(string hive, string subKey, string valueName, out object? value, out RegistryValueKind kind)
    {
        value = null;
        kind = RegistryValueKind.Unknown;
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return false;

        using var root = OpenHive(hive);
        using var key = root?.OpenSubKey(subKey, writable: false);
        if (key == null) return false;

        value = key.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (value == null) return false;

        try
        {
            kind = key.GetValueKind(valueName);
        }
        catch
        {
            kind = value is int ? RegistryValueKind.DWord : RegistryValueKind.String;
        }
        return true;
    }

    public void SetValue(string hive, string subKey, string valueName, object value, RegistryValueKind kind)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return;
        using var root = OpenHive(hive);
        using var key = root?.CreateSubKey(subKey, writable: true);
        key?.SetValue(valueName, value, kind);
    }

    public void DeleteValue(string hive, string subKey, string valueName)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return;
        using var root = OpenHive(hive);
        using var key = root?.OpenSubKey(subKey, writable: true);
        key?.DeleteValue(valueName, throwOnMissingValue: false);
    }

    public void DeleteSubKeyTree(string hive, string subKey)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return;
        using var root = OpenHive(hive);
        root?.DeleteSubKeyTree(subKey, throwOnMissingSubKey: false);
    }

    public bool IsSubKeyEmpty(string hive, string subKey)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return false;
        using var root = OpenHive(hive);
        using var key = root?.OpenSubKey(subKey, writable: false);
        if (key == null) return true;
        return key.SubKeyCount == 0 && key.ValueCount == 0;
    }

    private static RegistryKey? OpenHive(string hive)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return null;
        return hive.ToUpperInvariant() switch
        {
            "HKCU" => Registry.CurrentUser,
            "HKLM" => Registry.LocalMachine,
            _ => null
        };
    }
}

public sealed class RegistryValueSnapshot
{
    public string Group { get; set; } = string.Empty; // "GameDvr" or "Touchpad"
    public string Hive { get; set; } = "HKCU";
    public string SubKey { get; set; } = string.Empty;
    public string ValueName { get; set; } = string.Empty;
    public bool KeyExisted { get; set; }
    public bool ValueExisted { get; set; }
    public string Kind { get; set; } = nameof(RegistryValueKind.DWord);
    public int? DwordValue { get; set; }
    public string? StringValue { get; set; }

    public string EntryKey => $"{Hive}\\{SubKey}\\{ValueName}";
}

public sealed class TouchpadParametersSnapshot
{
    public bool Captured { get; set; }
    public uint VersionNumber { get; set; }
    public uint MaxSupportedContacts { get; set; }
    public uint LegacyTouchpadFeatures { get; set; }
    public uint Flags1 { get; set; }
    public uint Flags2 { get; set; }
    public uint SensitivityLevel { get; set; }
    public uint CursorSpeed { get; set; }
    public uint FeedbackIntensity { get; set; }
    public uint ClickForceSensitivity { get; set; }
    public uint RightClickZoneWidth { get; set; }
    public uint RightClickZoneHeight { get; set; }
}

public sealed class SystemLockdownBackupState
{
    public bool GameDvrApplied { get; set; }
    public bool TouchpadApplied { get; set; }
    public List<RegistryValueSnapshot> Entries { get; set; } = new();
    public List<string> CreatedSubKeysToCleanupIfEmpty { get; set; } = new();
    public TouchpadParametersSnapshot? TouchpadParameters { get; set; }
}

/// <summary>
/// Interface abstracting live shell cache notification (Windows 11 IImmersiveSettingsCache)
/// so Precision Touchpad updates take effect immediately and can be verified in unit tests.
/// </summary>
public interface IShellSettingsNotifier
{
    bool NotifyTouchpadSettingsChanged(IReadOnlyList<uint> settingIds);
}

/// <summary>
/// Invokes Windows 11's native Immersive Shell IImmersiveSettingsCache COM service
/// (the same API used by Windows SettingsHandlers_nt.dll) so twinui.dll flushes its
/// Precision Touchpad 3-finger / 4-finger gesture cache immediately without restarting explorer.exe.
/// </summary>
public sealed class ImmersiveSettingsCacheNotifier : IShellSettingsNotifier
{
    public static ImmersiveSettingsCacheNotifier Instance { get; } = new();

    private const uint CLSCTX_LOCAL_SERVER = 0x0004;
    private const uint CLSCTX_NO_CODE_DOWNLOAD = 0x0400;
    private const uint COINIT_APARTMENTTHREADED = 0x2;
    private const int S_OK = 0;
    private const int S_FALSE = 1;

    private static readonly Guid ClsidImmersiveShell = new("C2F03A33-21F5-47FA-B4BB-156362A2F239");
    private static readonly Guid IidServiceProvider = new("6D5140C1-7436-11CE-8034-00AA006009FA");
    private static readonly Guid SidImmersiveSettingsCache = new("53660488-8855-460B-A9AB-5CFC6B5012CA");
    private static readonly Guid IidImmersiveSettingsCache = new("4214F6FA-EB36-4E2F-9CA2-23FDC1832DF7");

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IServiceProviderCom
    {
        [PreserveSig]
        int QueryService(ref Guid guidService, ref Guid riid, out IntPtr ppvObject);
    }

    [ComImport, Guid("4214F6FA-EB36-4E2F-9CA2-23FDC1832DF7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IImmersiveSettingsCacheCom
    {
        [PreserveSig]
        int NotifySettingChanged(uint settingId);
    }

    [DllImport("ole32.dll")]
    private static extern int CoInitializeEx(IntPtr pvReserved, uint dwCoInit);

    [DllImport("ole32.dll")]
    private static extern void CoUninitialize();

    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(
        ref Guid rclsid,
        IntPtr pUnkOuter,
        uint dwClsContext,
        ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IServiceProviderCom? ppv);

    public bool NotifyTouchpadSettingsChanged(IReadOnlyList<uint> settingIds)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows) || settingIds.Count == 0)
            return false;

        int coInitHr = CoInitializeEx(IntPtr.Zero, COINIT_APARTMENTTHREADED);
        bool mustUninit = coInitHr == S_OK || coInitHr == S_FALSE;

        try
        {
            var clsid = ClsidImmersiveShell;
            var iidSp = IidServiceProvider;
            int hr = CoCreateInstance(ref clsid, IntPtr.Zero, CLSCTX_LOCAL_SERVER | CLSCTX_NO_CODE_DOWNLOAD, ref iidSp, out var sp);
            if (hr < 0 || sp == null)
            {
                LogBoot($"IImmersiveSettingsCache CoCreateInstance failed: HR=0x{hr:X8}");
                return false;
            }

            try
            {
                var sid = SidImmersiveSettingsCache;
                var iidCache = IidImmersiveSettingsCache;
                hr = sp.QueryService(ref sid, ref iidCache, out IntPtr pCache);
                if (hr < 0 || pCache == IntPtr.Zero)
                {
                    LogBoot($"IImmersiveSettingsCache QueryService failed: HR=0x{hr:X8}");
                    return false;
                }

                try
                {
                    var cache = (IImmersiveSettingsCacheCom)Marshal.GetObjectForIUnknown(pCache);
                    try
                    {
                        int succeeded = 0;
                        int lastHr = S_OK;
                        foreach (uint id in settingIds)
                        {
                            int notifyHr = cache.NotifySettingChanged(id);
                            if (notifyHr >= 0)
                            {
                                succeeded++;
                            }
                            else
                            {
                                lastHr = notifyHr;
                            }
                        }

                        LogBoot($"IImmersiveSettingsCache flushed {succeeded}/{settingIds.Count} PrecisionTouchPad IDs (lastErrHR=0x{lastHr:X8}).");
                        return succeeded == settingIds.Count;
                    }
                    finally
                    {
                        try { Marshal.ReleaseComObject(cache); } catch { }
                    }
                }
                finally
                {
                    try { Marshal.Release(pCache); } catch { }
                }
            }
            finally
            {
                try { Marshal.ReleaseComObject(sp); } catch { }
            }
        }
        catch (Exception ex)
        {
            LogBoot($"IImmersiveSettingsCache exception: {ex.Message}");
            return false;
        }
        finally
        {
            if (mustUninit)
            {
                try { CoUninitialize(); } catch { }
            }
        }
    }

    private static void LogBoot(string message)
    {
        try
        {
            var logPath = Path.Combine(AppContext.BaseDirectory, "boot.log");
            File.AppendAllText(logPath, $"[{DateTime.UtcNow:O}] [WindowsSystemStateGuard] {message}\n");
        }
        catch { }
    }
}

/// <summary>
/// Single authoritative, crash-safe, idempotent guard that snapshots Windows Registry
/// and Precision Touchpad parameters to disk before mutating them, and guarantees
/// complete, exact restoration when Klyro exits.
/// </summary>
public sealed class WindowsSystemStateGuard
{
    public const string GroupGameDvr = "GameDvr";
    public const string GroupTouchpad = "Touchpad";

    /// <summary>
    /// Exact Windows 11 SettingsHandlers_nt.dll / twinui.dll IImmersiveSettingsCache
    /// setting IDs governing 3-finger and 4-finger Precision Touchpad slides, taps, and custom actions.
    /// </summary>
    public static readonly uint[] PrecisionTouchPadSettingIds =
    [
        15, // 0x0F ThreeFingerTapEnabled
        16, // 0x10 FourFingerTapEnabled
        17, // 0x11 ThreeFingerSlideEnabled
        18, // 0x12 FourFingerSlideEnabled
        20, // 0x14 ThreeFingerLeft
        22, // 0x16 ThreeFingerUp
        24, // 0x18 ThreeFingerRight
        26, // 0x1A ThreeFingerDown
        28, // 0x1C FourFingerLeft
        30, // 0x1E FourFingerRight
        32, // 0x20 FourFingerUp
        34, // 0x22 FourFingerDown
        36, // 0x24 CustomThreeFingerTap
        38  // 0x26 CustomFourFingerTap
    ];

    private const uint SPI_GETTOUCHPADPARAMETERS = 0x00AE;
    private const uint SPI_SETTOUCHPADPARAMETERS = 0x00AF;
    private const uint SPIF_UPDATEINIFILE = 0x01;
    private const uint SPIF_SENDCHANGE = 0x02;
    private const uint TOUCHPAD_ZOOM_BIT = 0x00000100u;

    private const int HWND_BROADCAST = 0xffff;
    private const uint WM_SETTINGCHANGE = 0x001A;

    private const uint TOKEN_QUERY = 0x0008;
    private const int TokenElevation = 20;

    [StructLayout(LayoutKind.Sequential)]
    private struct TOKEN_ELEVATION
    {
        public uint TokenIsElevated;
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr ProcessHandle, uint DesiredAccess, out IntPtr TokenHandle);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(
        IntPtr TokenHandle,
        int TokenInformationClass,
        out TOKEN_ELEVATION TokenInformation,
        int TokenInformationLength,
        out int ReturnLength);

    [StructLayout(LayoutKind.Sequential)]
    private struct TOUCHPAD_PARAMETERS_V1
    {
        public uint versionNumber;
        public uint maxSupportedContacts;
        public uint legacyTouchpadFeatures;
        public uint flags1;
        public uint flags2;
        public uint sensitivityLevel;
        public uint cursorSpeed;
        public uint feedbackIntensity;
        public uint clickForceSensitivity;
        public uint rightClickZoneWidth;
        public uint rightClickZoneHeight;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(
        uint uiAction,
        uint uiParam,
        ref TOUCHPAD_PARAMETERS_V1 pvParam,
        uint fWinIni);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Auto)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SendNotifyMessage(
        IntPtr hWnd,
        uint Msg,
        UIntPtr wParam,
        string? lParam);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private static readonly Lazy<bool> CachedIsElevated = new(DetectIsRunningElevated);

    private static readonly string[] PrecisionTouchPadValues =
    [
        "ThreeFingerSlideEnabled",
        "FourFingerSlideEnabled",
        "ThreeFingerTapEnabled",
        "FourFingerTapEnabled",
        "ThreeFingerLeft",
        "ThreeFingerUp",
        "ThreeFingerRight",
        "ThreeFingerDown",
        "FourFingerLeft",
        "FourFingerUp",
        "FourFingerRight",
        "FourFingerDown",
        "CustomThreeFingerTap",
        "CustomFourFingerTap",
        "EnableEdgy",
        "ThreeFingerSlideUp",
        "ThreeFingerSlideDown",
        "ThreeFingerSlideLeft",
        "ThreeFingerSlideRight",
        "FourFingerSlideUp",
        "FourFingerSlideDown",
        "FourFingerSlideLeft",
        "FourFingerSlideRight",
        "ThreeFingerSlides",
        "FourFingerSlides",
        "ThreeFingerTaps",
        "FourFingerTaps",
        "ZoomEnabled"
    ];

    private static readonly string[] GameBarProtocols =
    [
        "ms-gamebar",
        "ms-gamingoverlay",
        "ms-gamebarservices"
    ];

    public static WindowsSystemStateGuard Default { get; } = new WindowsSystemStateGuard();

    private readonly ISystemRegistryAccessor _registry;
    private readonly string _backupFilePath;
    private readonly bool _enableNativeBroadcasts;
    private readonly IShellSettingsNotifier? _shellNotifier;
    private readonly object _sync = new();
    private SystemLockdownBackupState? _cachedState;
    private bool _touchpadShellSynced;

    public WindowsSystemStateGuard(
        ISystemRegistryAccessor? registry = null,
        string? backupFilePath = null,
        bool enableNativeBroadcasts = true,
        IShellSettingsNotifier? shellNotifier = null)
    {
        _registry = registry ?? new WindowsRegistryAccessor();
        _backupFilePath = backupFilePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Klyro",
            "system_lockdown_backup.json");
        _enableNativeBroadcasts = enableNativeBroadcasts;
        _shellNotifier = shellNotifier ?? (enableNativeBroadcasts ? ImmersiveSettingsCacheNotifier.Instance : null);
    }

    public string BackupFilePath => _backupFilePath;

    public void ApplyGameDvrRestrictions()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows) && _registry is WindowsRegistryAccessor)
            return;

        lock (_sync)
        {
            var state = LoadOrCreateBackupState();

            // 1. Snapshot all values we are about to modify ONLY if not already captured
            CaptureValueIfMissing(state, GroupGameDvr, "HKCU", @"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled");
            CaptureValueIfMissing(state, GroupGameDvr, "HKCU", @"Software\Microsoft\Windows\CurrentVersion\GameDVR", "HistoricalCaptureEnabled");
            CaptureValueIfMissing(state, GroupGameDvr, "HKCU", @"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AllowHotkeys");

            CaptureValueIfMissing(state, GroupGameDvr, "HKCU", @"System\GameConfigStore", "GameDVR_Enabled");
            CaptureValueIfMissing(state, GroupGameDvr, "HKCU", @"System\GameConfigStore", "GameDVR_FSEBehaviorMode");
            CaptureValueIfMissing(state, GroupGameDvr, "HKCU", @"System\GameConfigStore", "GameDVR_HonorUserFSEBehaviorMode");
            CaptureValueIfMissing(state, GroupGameDvr, "HKCU", @"System\GameConfigStore", "GameDVR_DXGIHonorFSEWindowsCompatible");
            CaptureValueIfMissing(state, GroupGameDvr, "HKCU", @"System\GameConfigStore", "GameDVR_EFSEFeatureFlags");

            CaptureValueIfMissing(state, GroupGameDvr, "HKCU", @"Software\Microsoft\GameBar", "AllowAutoGameMode");
            CaptureValueIfMissing(state, GroupGameDvr, "HKCU", @"Software\Microsoft\GameBar", "AutoGameModeEnabled");
            CaptureValueIfMissing(state, GroupGameDvr, "HKCU", @"Software\Microsoft\GameBar", "UseNexusForGameBarEnabled");
            CaptureValueIfMissing(state, GroupGameDvr, "HKCU", @"Software\Microsoft\GameBar", "ShowStartupPanel");

            CaptureValueIfMissing(state, GroupGameDvr, "HKCU", @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "DisabledHotkeys");

            bool canWritePolicies = CanWriteProtectedPolicyKeys();
            if (canWritePolicies)
            {
                CaptureValueIfMissing(state, GroupGameDvr, "HKCU", @"SOFTWARE\Policies\Microsoft\Windows\GameDVR", "AllowGameDVR");
                CaptureValueIfMissing(state, GroupGameDvr, "HKLM", @"SOFTWARE\Policies\Microsoft\Windows\GameDVR", "AllowGameDVR");
                CaptureValueIfMissing(state, GroupGameDvr, "HKCU", @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer", "NoWinKeys");
            }

            foreach (var proto in GameBarProtocols)
            {
                string rootKey = $@"Software\Classes\{proto}";
                string cmdKey = $@"{rootKey}\shell\open\command";
                CaptureValueIfMissing(state, GroupGameDvr, "HKCU", rootKey, "");
                CaptureValueIfMissing(state, GroupGameDvr, "HKCU", rootKey, "URL Protocol");
                CaptureValueIfMissing(state, GroupGameDvr, "HKCU", rootKey, "NoOpenWith");
                CaptureValueIfMissing(state, GroupGameDvr, "HKCU", cmdKey, "");
                TrackSubKeyIfMissing(state, "HKCU", cmdKey);
                TrackSubKeyIfMissing(state, "HKCU", $@"{rootKey}\shell\open");
                TrackSubKeyIfMissing(state, "HKCU", $@"{rootKey}\shell");
                TrackSubKeyIfMissing(state, "HKCU", rootKey);
            }

            if (canWritePolicies)
            {
                TrackSubKeyIfMissing(state, "HKCU", @"SOFTWARE\Policies\Microsoft\Windows\GameDVR");
                TrackSubKeyIfMissing(state, "HKLM", @"SOFTWARE\Policies\Microsoft\Windows\GameDVR");
                TrackSubKeyIfMissing(state, "HKCU", @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer");
            }

            state.GameDvrApplied = true;
            SaveBackupState(state);

            // 2. Apply restrictions
            TrySetDword("HKCU", @"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", 0);
            TrySetDword("HKCU", @"Software\Microsoft\Windows\CurrentVersion\GameDVR", "HistoricalCaptureEnabled", 0);
            TrySetDword("HKCU", @"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AllowHotkeys", 0);

            TrySetDword("HKCU", @"System\GameConfigStore", "GameDVR_Enabled", 0);
            TrySetDword("HKCU", @"System\GameConfigStore", "GameDVR_FSEBehaviorMode", 2);
            TrySetDword("HKCU", @"System\GameConfigStore", "GameDVR_HonorUserFSEBehaviorMode", 0);
            TrySetDword("HKCU", @"System\GameConfigStore", "GameDVR_DXGIHonorFSEWindowsCompatible", 0);
            TrySetDword("HKCU", @"System\GameConfigStore", "GameDVR_EFSEFeatureFlags", 0);

            TrySetDword("HKCU", @"Software\Microsoft\GameBar", "AllowAutoGameMode", 0);
            TrySetDword("HKCU", @"Software\Microsoft\GameBar", "AutoGameModeEnabled", 0);
            TrySetDword("HKCU", @"Software\Microsoft\GameBar", "UseNexusForGameBarEnabled", 0);
            TrySetDword("HKCU", @"Software\Microsoft\GameBar", "ShowStartupPanel", 0);

            if (canWritePolicies)
            {
                TrySetDword("HKCU", @"SOFTWARE\Policies\Microsoft\Windows\GameDVR", "AllowGameDVR", 0);
                TrySetDword("HKLM", @"SOFTWARE\Policies\Microsoft\Windows\GameDVR", "AllowGameDVR", 0);
            }

            foreach (var proto in GameBarProtocols)
            {
                try
                {
                    _registry.SetValue("HKCU", $@"Software\Classes\{proto}", "", $"URL:{proto}", RegistryValueKind.String);
                    _registry.SetValue("HKCU", $@"Software\Classes\{proto}", "URL Protocol", "", RegistryValueKind.String);
                    _registry.SetValue("HKCU", $@"Software\Classes\{proto}", "NoOpenWith", "", RegistryValueKind.String);
                    _registry.SetValue("HKCU", $@"Software\Classes\{proto}\shell\open\command", "", "rundll32.exe", RegistryValueKind.String);
                }
                catch { }
            }

            try
            {
                string currentDisabled = string.Empty;
                if (_registry.TryGetValue("HKCU", @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "DisabledHotkeys", out var existingDisabled, out _))
                {
                    currentDisabled = existingDisabled as string ?? string.Empty;
                }

                if (!currentDisabled.Contains('G', StringComparison.OrdinalIgnoreCase))
                {
                    _registry.SetValue("HKCU", @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "DisabledHotkeys", currentDisabled + "G", RegistryValueKind.String);
                }
            }
            catch { }

            if (canWritePolicies)
            {
                TrySetDword("HKCU", @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer", "NoWinKeys", 1);
            }

            if (_enableNativeBroadcasts)
            {
                BroadcastSettingsChange("Policy");
            }
        }
    }

    public void ApplyTouchpadRestrictions(bool refreshShell = false)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows) && _registry is WindowsRegistryAccessor)
            return;

        lock (_sync)
        {
            var state = LoadOrCreateBackupState();

            // Capture Touchpad SPI parameters before mutating
            if (_enableNativeBroadcasts && (state.TouchpadParameters == null || !state.TouchpadParameters.Captured))
            {
                state.TouchpadParameters = CaptureTouchpadParameters();
            }

            const string ptpSubKey = @"Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad";
            foreach (var valName in PrecisionTouchPadValues)
            {
                CaptureValueIfMissing(state, GroupTouchpad, "HKCU", ptpSubKey, valName);
            }

            const string desktopSubKey = @"Control Panel\Desktop";
            CaptureValueIfMissing(state, GroupTouchpad, "HKCU", desktopSubKey, "TouchGestureSetting");

            bool canWritePolicies = CanWriteProtectedPolicyKeys();
            const string edgeUiSubKey = @"Software\Policies\Microsoft\Windows\EdgeUI";
            if (canWritePolicies)
            {
                CaptureValueIfMissing(state, GroupTouchpad, "HKCU", edgeUiSubKey, "AllowEdgeSwipe");
                CaptureValueIfMissing(state, GroupTouchpad, "HKLM", edgeUiSubKey, "AllowEdgeSwipe");
                TrackSubKeyIfMissing(state, "HKCU", edgeUiSubKey);
                TrackSubKeyIfMissing(state, "HKLM", edgeUiSubKey);
            }

            state.TouchpadApplied = true;
            SaveBackupState(state);

            // Apply Touchpad registry lockdown
            foreach (var valName in PrecisionTouchPadValues)
            {
                TrySetDword("HKCU", ptpSubKey, valName, 0);
            }

            TrySetDword("HKCU", desktopSubKey, "TouchGestureSetting", 0);
            if (canWritePolicies)
            {
                TrySetDword("HKCU", edgeUiSubKey, "AllowEdgeSwipe", 0);
                TrySetDword("HKLM", edgeUiSubKey, "AllowEdgeSwipe", 0);
            }

            // Flush Windows 11 twinui.dll Precision Touchpad cache immediately via IImmersiveSettingsCache
            bool comFlushed = false;
            try
            {
                comFlushed = _shellNotifier?.NotifyTouchpadSettingsChanged(PrecisionTouchPadSettingIds) == true;
            }
            catch { }

            if (_enableNativeBroadcasts)
            {
                // Disable Zoom at the Windows 11 Input Stack level if supported
                if (state.TouchpadParameters != null && state.TouchpadParameters.Captured)
                {
                    ApplyTouchpadParametersZoom(state.TouchpadParameters, zoomEnabled: false);
                }

                BroadcastSettingsChange("PrecisionTouchPad");
                BroadcastSettingsChange("Control Panel\\Desktop");
                BroadcastSettingsChange("Policy");

                // Only fall back to restarting Explorer when IImmersiveSettingsCache COM flush did NOT succeed
                if (comFlushed)
                {
                    _touchpadShellSynced = true;
                }
                else if (refreshShell && !_touchpadShellSynced)
                {
                    RefreshExplorerIfInteractive();
                    _touchpadShellSynced = true;
                }
            }
        }
    }

    /// <summary>
    /// Re-writes locked Precision Touchpad registry values (without overwriting the original backup snapshot)
    /// and immediately flushes Windows 11 twinui.dll's cache. Safe to call when entering the logged-in browser screen.
    /// </summary>
    public void ReassertTouchpadRestrictions()
    {
        ApplyTouchpadRestrictions(refreshShell: true);
    }

    public void RestoreGameDvrRestrictions(bool refreshShell = false)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows) && _registry is WindowsRegistryAccessor)
            return;

        lock (_sync)
        {
            var state = LoadExistingBackupState();
            if (state != null)
            {
                RestoreEntriesForGroup(state, GroupGameDvr);

                // Ensure any ms-gamebar protocol trees we created are removed if originally absent
                foreach (var proto in GameBarProtocols)
                {
                    string rootKey = $@"Software\Classes\{proto}";
                    bool existedOriginally = state.Entries.Any(e =>
                        string.Equals(e.Hive, "HKCU", StringComparison.OrdinalIgnoreCase) &&
                        e.SubKey.StartsWith(rootKey, StringComparison.OrdinalIgnoreCase) &&
                        e.KeyExisted);

                    if (!existedOriginally)
                    {
                        try { _registry.DeleteSubKeyTree("HKCU", rootKey); } catch { }
                    }
                }

                CleanupCreatedEmptySubKeys(state);
                state.GameDvrApplied = false;
                PersistOrDeleteBackupState(state);
            }

            if (_enableNativeBroadcasts)
            {
                BroadcastSettingsChange("Policy");
                BroadcastSettingsChange("Software\\Microsoft\\Windows\\CurrentVersion\\GameDVR");
                if (refreshShell)
                {
                    RefreshExplorerIfInteractive();
                }
            }
        }
    }

    public void RestoreTouchpadRestrictions(bool refreshShell = false)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows) && _registry is WindowsRegistryAccessor)
            return;

        lock (_sync)
        {
            var state = LoadExistingBackupState();
            if (state != null)
            {
                RestoreEntriesForGroup(state, GroupTouchpad);
                CleanupCreatedEmptySubKeys(state);

                if (_enableNativeBroadcasts && state.TouchpadParameters != null && state.TouchpadParameters.Captured)
                {
                    RestoreTouchpadParameters(state.TouchpadParameters);
                    state.TouchpadParameters = null;
                }

                state.TouchpadApplied = false;
                _touchpadShellSynced = false;
                PersistOrDeleteBackupState(state);
            }

            bool comFlushed = false;
            try
            {
                comFlushed = _shellNotifier?.NotifyTouchpadSettingsChanged(PrecisionTouchPadSettingIds) == true;
            }
            catch { }

            if (_enableNativeBroadcasts)
            {
                BroadcastSettingsChange("PrecisionTouchPad");
                BroadcastSettingsChange("Control Panel\\Desktop");
                BroadcastSettingsChange("Policy");

                if (refreshShell && !comFlushed)
                {
                    RefreshExplorerIfInteractive();
                }
            }
        }
    }

    public void RestoreAllRestrictions(bool refreshShell = true)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows) && _registry is WindowsRegistryAccessor)
            return;

        lock (_sync)
        {
            var state = LoadExistingBackupState();
            if (state == null)
            {
                return;
            }

            RestoreEntriesForGroup(state, GroupGameDvr);
            RestoreEntriesForGroup(state, GroupTouchpad);

            foreach (var proto in GameBarProtocols)
            {
                string rootKey = $@"Software\Classes\{proto}";
                bool existedOriginally = state.Entries.Any(e =>
                    string.Equals(e.Hive, "HKCU", StringComparison.OrdinalIgnoreCase) &&
                    e.SubKey.StartsWith(rootKey, StringComparison.OrdinalIgnoreCase) &&
                    e.KeyExisted);

                if (!existedOriginally)
                {
                    try { _registry.DeleteSubKeyTree("HKCU", rootKey); } catch { }
                }
            }

            CleanupCreatedEmptySubKeys(state);

            if (_enableNativeBroadcasts && state.TouchpadParameters != null && state.TouchpadParameters.Captured)
            {
                RestoreTouchpadParameters(state.TouchpadParameters);
                state.TouchpadParameters = null;
            }

            state.GameDvrApplied = false;
            state.TouchpadApplied = false;
            _touchpadShellSynced = false;
            PersistOrDeleteBackupState(state);

            bool comFlushed = false;
            try
            {
                comFlushed = _shellNotifier?.NotifyTouchpadSettingsChanged(PrecisionTouchPadSettingIds) == true;
            }
            catch { }

            if (_enableNativeBroadcasts)
            {
                BroadcastSettingsChange("PrecisionTouchPad");
                BroadcastSettingsChange("Control Panel\\Desktop");
                BroadcastSettingsChange("Policy");
                BroadcastSettingsChange("Software\\Microsoft\\Windows\\CurrentVersion\\GameDVR");

                if (refreshShell && !comFlushed)
                {
                    RefreshExplorerIfInteractive();
                }
            }
        }
    }

    public bool HasPendingBackup()
    {
        lock (_sync)
        {
            return _cachedState != null || File.Exists(_backupFilePath);
        }
    }

    private SystemLockdownBackupState LoadOrCreateBackupState()
    {
        if (_cachedState != null) return _cachedState;

        var existing = LoadFromDisk();
        if (existing != null)
        {
            _cachedState = existing;
            return existing;
        }

        _cachedState = new SystemLockdownBackupState();
        return _cachedState;
    }

    private SystemLockdownBackupState? LoadExistingBackupState()
    {
        if (_cachedState != null) return _cachedState;
        _cachedState = LoadFromDisk();
        return _cachedState;
    }

    private SystemLockdownBackupState? LoadFromDisk()
    {
        try
        {
            if (!File.Exists(_backupFilePath)) return null;
            string json = File.ReadAllText(_backupFilePath);
            return JsonSerializer.Deserialize<SystemLockdownBackupState>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    private void SaveBackupState(SystemLockdownBackupState state)
    {
        _cachedState = state;
        try
        {
            string? dir = Path.GetDirectoryName(_backupFilePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string tmpPath = _backupFilePath + ".tmp";
            string json = JsonSerializer.Serialize(state, JsonOptions);
            File.WriteAllText(tmpPath, json);
            File.Move(tmpPath, _backupFilePath, overwrite: true);
        }
        catch { }
    }

    private void PersistOrDeleteBackupState(SystemLockdownBackupState state)
    {
        if (!state.GameDvrApplied && !state.TouchpadApplied)
        {
            _cachedState = null;
            try
            {
                if (File.Exists(_backupFilePath))
                {
                    File.Delete(_backupFilePath);
                }
            }
            catch { }
        }
        else
        {
            SaveBackupState(state);
        }
    }

    private void CaptureValueIfMissing(SystemLockdownBackupState state, string group, string hive, string subKey, string valueName)
    {
        string entryKey = $"{hive}\\{subKey}\\{valueName}";
        if (state.Entries.Any(e => string.Equals(e.EntryKey, entryKey, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        bool keyExisted = false;
        bool valExisted = false;
        object? val = null;
        RegistryValueKind kind = RegistryValueKind.DWord;

        try
        {
            keyExisted = _registry.SubKeyExists(hive, subKey);
            if (keyExisted)
            {
                valExisted = _registry.TryGetValue(hive, subKey, valueName, out val, out kind);
            }
        }
        catch { }

        var snap = new RegistryValueSnapshot
        {
            Group = group,
            Hive = hive,
            SubKey = subKey,
            ValueName = valueName,
            KeyExisted = keyExisted,
            ValueExisted = valExisted,
            Kind = kind.ToString()
        };

        if (valExisted && val != null)
        {
            if (val is int intVal)
            {
                snap.DwordValue = intVal;
                snap.Kind = nameof(RegistryValueKind.DWord);
            }
            else if (val is long longVal)
            {
                snap.DwordValue = unchecked((int)longVal);
                snap.Kind = nameof(RegistryValueKind.DWord);
            }
            else
            {
                snap.StringValue = val.ToString();
                if (kind != RegistryValueKind.ExpandString)
                {
                    snap.Kind = nameof(RegistryValueKind.String);
                }
            }
        }

        state.Entries.Add(snap);
    }

    private void TrackSubKeyIfMissing(SystemLockdownBackupState state, string hive, string subKey)
    {
        try
        {
            if (_registry.SubKeyExists(hive, subKey)) return;
            string token = $"{hive}\\{subKey}";
            if (!state.CreatedSubKeysToCleanupIfEmpty.Contains(token, StringComparer.OrdinalIgnoreCase))
            {
                state.CreatedSubKeysToCleanupIfEmpty.Add(token);
            }
        }
        catch { }
    }

    private void RestoreEntriesForGroup(SystemLockdownBackupState state, string group)
    {
        foreach (var entry in state.Entries.Where(e => string.Equals(e.Group, group, StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                if (!entry.ValueExisted)
                {
                    _registry.DeleteValue(entry.Hive, entry.SubKey, entry.ValueName);
                }
                else
                {
                    var kind = Enum.TryParse<RegistryValueKind>(entry.Kind, out var parsed)
                        ? parsed
                        : RegistryValueKind.DWord;

                    if (kind == RegistryValueKind.DWord && entry.DwordValue.HasValue)
                    {
                        _registry.SetValue(entry.Hive, entry.SubKey, entry.ValueName, entry.DwordValue.Value, RegistryValueKind.DWord);
                    }
                    else if (entry.StringValue != null)
                    {
                        _registry.SetValue(entry.Hive, entry.SubKey, entry.ValueName, entry.StringValue, kind);
                    }
                }
            }
            catch { }
        }
    }

    private void CleanupCreatedEmptySubKeys(SystemLockdownBackupState state)
    {
        foreach (var token in state.CreatedSubKeysToCleanupIfEmpty.OrderByDescending(s => s.Length).ToList())
        {
            try
            {
                int sep = token.IndexOf('\\');
                if (sep <= 0) continue;
                string hive = token[..sep];
                string subKey = token[(sep + 1)..];
                if (_registry.IsSubKeyEmpty(hive, subKey))
                {
                    _registry.DeleteSubKeyTree(hive, subKey);
                }
            }
            catch { }
        }
    }

    private void TrySetDword(string hive, string subKey, string valueName, int value)
    {
        try
        {
            _registry.SetValue(hive, subKey, valueName, value, RegistryValueKind.DWord);
        }
        catch { }
    }

    private bool CanWriteProtectedPolicyKeys()
    {
        // In unit tests with mock/in-memory registry accessors, always exercise full policy logic.
        if (_registry is not WindowsRegistryAccessor)
        {
            return true;
        }
        return CachedIsElevated.Value;
    }

    private static bool DetectIsRunningElevated()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            return false;

        IntPtr tokenHandle = IntPtr.Zero;
        try
        {
            if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, out tokenHandle))
                return false;

            if (GetTokenInformation(tokenHandle, TokenElevation, out var elevation, Marshal.SizeOf<TOKEN_ELEVATION>(), out _))
            {
                return elevation.TokenIsElevated != 0;
            }
        }
        catch { }
        finally
        {
            if (tokenHandle != IntPtr.Zero)
            {
                try { CloseHandle(tokenHandle); } catch { }
            }
        }
        return false;
    }

    private static TouchpadParametersSnapshot? CaptureTouchpadParameters()
    {
        try
        {
            var p = new TOUCHPAD_PARAMETERS_V1 { versionNumber = 1 };
            uint size = (uint)Marshal.SizeOf<TOUCHPAD_PARAMETERS_V1>();
            if (SystemParametersInfo(SPI_GETTOUCHPADPARAMETERS, size, ref p, 0))
            {
                return new TouchpadParametersSnapshot
                {
                    Captured = true,
                    VersionNumber = p.versionNumber,
                    MaxSupportedContacts = p.maxSupportedContacts,
                    LegacyTouchpadFeatures = p.legacyTouchpadFeatures,
                    Flags1 = p.flags1,
                    Flags2 = p.flags2,
                    SensitivityLevel = p.sensitivityLevel,
                    CursorSpeed = p.cursorSpeed,
                    FeedbackIntensity = p.feedbackIntensity,
                    ClickForceSensitivity = p.clickForceSensitivity,
                    RightClickZoneWidth = p.rightClickZoneWidth,
                    RightClickZoneHeight = p.rightClickZoneHeight
                };
            }
        }
        catch { }
        return null;
    }

    private static void ApplyTouchpadParametersZoom(TouchpadParametersSnapshot original, bool zoomEnabled)
    {
        try
        {
            var p = new TOUCHPAD_PARAMETERS_V1
            {
                versionNumber = original.VersionNumber == 0 ? 1 : original.VersionNumber,
                maxSupportedContacts = original.MaxSupportedContacts,
                legacyTouchpadFeatures = original.LegacyTouchpadFeatures,
                flags1 = original.Flags1,
                flags2 = zoomEnabled ? (original.Flags2 | TOUCHPAD_ZOOM_BIT) : (original.Flags2 & ~TOUCHPAD_ZOOM_BIT),
                sensitivityLevel = original.SensitivityLevel,
                cursorSpeed = original.CursorSpeed,
                feedbackIntensity = original.FeedbackIntensity,
                clickForceSensitivity = original.ClickForceSensitivity,
                rightClickZoneWidth = original.RightClickZoneWidth,
                rightClickZoneHeight = original.RightClickZoneHeight
            };
            uint size = (uint)Marshal.SizeOf<TOUCHPAD_PARAMETERS_V1>();
            SystemParametersInfo(SPI_SETTOUCHPADPARAMETERS, size, ref p, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE);
        }
        catch { }
    }

    private static void RestoreTouchpadParameters(TouchpadParametersSnapshot original)
    {
        try
        {
            var p = new TOUCHPAD_PARAMETERS_V1
            {
                versionNumber = original.VersionNumber == 0 ? 1 : original.VersionNumber,
                maxSupportedContacts = original.MaxSupportedContacts,
                legacyTouchpadFeatures = original.LegacyTouchpadFeatures,
                flags1 = original.Flags1,
                flags2 = original.Flags2,
                sensitivityLevel = original.SensitivityLevel,
                cursorSpeed = original.CursorSpeed,
                feedbackIntensity = original.FeedbackIntensity,
                clickForceSensitivity = original.ClickForceSensitivity,
                rightClickZoneWidth = original.RightClickZoneWidth,
                rightClickZoneHeight = original.RightClickZoneHeight
            };
            uint size = (uint)Marshal.SizeOf<TOUCHPAD_PARAMETERS_V1>();
            SystemParametersInfo(SPI_SETTOUCHPADPARAMETERS, size, ref p, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE);
        }
        catch { }
    }

    private static void BroadcastSettingsChange(string? section)
    {
        try
        {
            SendNotifyMessage(
                (IntPtr)HWND_BROADCAST,
                WM_SETTINGCHANGE,
                UIntPtr.Zero,
                section);
        }
        catch { }
    }

    /// <summary>
    /// Safely restarts Windows Explorer ONLY when Explorer was already running in an interactive desktop session,
    /// ensuring Explorer returns cleanly so cached gesture & policy settings reload immediately.
    /// Skipped in kiosk Shell Launcher v2 sessions where explorer.exe is intentionally absent.
    /// </summary>
    public static void RefreshExplorerIfInteractive()
    {
        try
        {
            var explorerProcesses = Process.GetProcessesByName("explorer");
            if (explorerProcesses.Length == 0)
            {
                return;
            }

            foreach (var p in explorerProcesses)
            {
                try
                {
                    p.Kill();
                    p.WaitForExit(1500);
                }
                catch { }
                finally
                {
                    p.Dispose();
                }
            }

            // Wait briefly for Winlogon AutoRestartShell; start explorer.exe explicitly if needed
            for (int i = 0; i < 6; i++)
            {
                Thread.Sleep(150);
                var running = Process.GetProcessesByName("explorer");
                bool alive = running.Length > 0;
                foreach (var r in running) r.Dispose();
                if (alive) return;
            }

            try
            {
                string explorerExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                Process.Start(new ProcessStartInfo(File.Exists(explorerExe) ? explorerExe : "explorer.exe")
                {
                    UseShellExecute = true
                });
            }
            catch { }
        }
        catch { }
    }
}
