namespace Runic.Core.Contracts;

public enum ControlCenterPageKind
{
    Home = 0,
    Wifi = 1,
    Bluetooth = 2,
    NightLight = 3,
    BatterySaver = 4,
    Cast = 5,
    Project = 6,
}

public enum PowerModeKind
{
    Battery = 0,
    Balanced = 1,
    Performance = 2,
}

public enum ProjectModeKind
{
    PcScreenOnly = 0,
    Duplicate = 1,
    Extend = 2,
    SecondScreenOnly = 3,
}

public sealed record WifiNetworkInfo(
    string Ssid,
    int SignalStrength,
    bool IsSecured,
    bool IsConnected);

public sealed record BluetoothDeviceInfo(
    string Id,
    string Name,
    string Category,
    bool IsConnected,
    int? BatteryPercent);

public sealed record CastTargetInfo(
    string Id,
    string Name,
    string Kind,
    bool IsConnected);

public sealed record ControlCenterSnapshot(
    bool WifiEnabled,
    string? ConnectedWifiSsid,
    bool BluetoothEnabled,
    int ConnectedBluetoothCount,
    bool NightLightEnabled,
    int NightLightWarmthPercent,
    bool BatterySaverEnabled,
    PowerModeKind PowerMode,
    ProjectModeKind ProjectMode,
    IReadOnlyList<WifiNetworkInfo> WifiNetworks,
    IReadOnlyList<BluetoothDeviceInfo> BluetoothDevices,
    IReadOnlyList<CastTargetInfo> CastTargets,
    string? StatusMessage,
    DateTimeOffset UpdatedAtUtc)
{
    public static readonly ControlCenterSnapshot Empty = new(
        WifiEnabled: false,
        ConnectedWifiSsid: null,
        BluetoothEnabled: false,
        ConnectedBluetoothCount: 0,
        NightLightEnabled: false,
        NightLightWarmthPercent: 45,
        BatterySaverEnabled: false,
        PowerMode: PowerModeKind.Balanced,
        ProjectMode: ProjectModeKind.PcScreenOnly,
        WifiNetworks: [],
        BluetoothDevices: [],
        CastTargets: [],
        StatusMessage: null,
        UpdatedAtUtc: DateTimeOffset.MinValue);
}

public interface IControlCenterService : IDisposable
{
    ControlCenterSnapshot Current { get; }
    event EventHandler<ControlCenterSnapshot>? Changed;

    Task RefreshAsync(ControlCenterPageKind page = ControlCenterPageKind.Home, CancellationToken cancellationToken = default);
    Task<bool> SetWifiEnabledAsync(bool enabled, CancellationToken cancellationToken = default);
    Task<bool> ConnectWifiAsync(string ssid, CancellationToken cancellationToken = default);
    bool DisconnectWifi(out string? errorMessage);
    Task<bool> SetBluetoothEnabledAsync(bool enabled, CancellationToken cancellationToken = default);
    bool ToggleBluetoothDevice(string deviceId, bool currentlyConnected, out string? errorMessage);
    bool SetNightLightEnabled(bool enabled, out string? errorMessage);
    void SetNightLightWarmth(int warmthPercent);
    bool OpenNightLightSchedule(out string? errorMessage);
    bool SetBatterySaverEnabled(bool enabled, out string? errorMessage);
    bool SetPowerMode(PowerModeKind mode, out string? errorMessage);
    bool SetProjectMode(ProjectModeKind mode, out string? errorMessage);
    bool ConnectCastTarget(string targetId, out string? errorMessage);
    bool OpenSettingsPage(ControlCenterPageKind page, out string? errorMessage);
}
