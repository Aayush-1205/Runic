using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using Runic.Core.Contracts;
using Windows.Devices.Enumeration;
using Windows.Devices.Radios;

namespace Runic.Platform.Win32.Services;

/// <summary>
/// Event/on-demand Windows 11 Control Center backend for Wi-Fi, Bluetooth, Night Light,
/// Battery Saver / Power Mode, Cast, and Project. Performs zero background polling when popovers
/// are closed — radio/network/device queries execute only when opened or refreshed.
/// Reuses <see cref="INetworkService"/>, <see cref="IBluetoothBatteryService"/>, and
/// <see cref="IBatteryService"/> with safe ms-settings / DisplaySwitch.exe fallbacks.
/// </summary>
public sealed class Win32ControlCenterService : IControlCenterService
{
    private const string PowerSaverGuid = "a1841308-3541-4fab-bc81-f71556f20b4a";
    private const string BalancedGuid = "381b4222-f694-41f0-9685-ff5bb260df2e";
    private const string HighPerfGuid = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";

    private readonly Lock _gate = new();
    private readonly INetworkService _networkService;
    private readonly IBluetoothBatteryService _bluetoothBatteryService;
    private readonly IBatteryService _batteryService;

    private ControlCenterSnapshot _current = ControlCenterSnapshot.Empty;
    private bool _nightLightEnabled;
    private int _nightLightWarmth = 45;
    private bool _batterySaverEnabled;
    private PowerModeKind _powerMode = PowerModeKind.Balanced;
    private ProjectModeKind _projectMode = ProjectModeKind.PcScreenOnly;
    private bool _wifiEnabled;
    private bool _bluetoothEnabled;
    private IReadOnlyList<WifiNetworkInfo> _wifiNetworks = [];
    private List<BluetoothDeviceInfo> _bluetoothDevices = [];
    private IReadOnlyList<CastTargetInfo> _castTargets = [];
    private string? _statusMessage;
    private bool _disposed;

    public ControlCenterSnapshot Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    public event EventHandler<ControlCenterSnapshot>? Changed;

    public Win32ControlCenterService(
        INetworkService networkService,
        IBluetoothBatteryService bluetoothBatteryService,
        IBatteryService batteryService)
    {
        ArgumentNullException.ThrowIfNull(networkService);
        ArgumentNullException.ThrowIfNull(bluetoothBatteryService);
        ArgumentNullException.ThrowIfNull(batteryService);

        _networkService = networkService;
        _bluetoothBatteryService = bluetoothBatteryService;
        _batteryService = batteryService;

        _wifiEnabled = networkService.Current.State == NetworkConnectionState.Wifi;
        _bluetoothEnabled = bluetoothBatteryService.Current.Devices.Count > 0;
        _current = BuildSnapshotUnsafe();

        _networkService.Changed += OnNetworkChanged;
        _bluetoothBatteryService.Changed += OnBluetoothBatteryChanged;
        _batteryService.Changed += OnBatteryChanged;
    }

    public async Task RefreshAsync(ControlCenterPageKind page = ControlCenterPageKind.Home, CancellationToken cancellationToken = default)
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            await RefreshRadiosAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            // Keep existing radio state when WinRT radio broker is unavailable.
        }

        if (page == ControlCenterPageKind.Wifi)
        {
            List<WifiNetworkInfo> nets = await Task.Run(
                () => QueryWifiNetworks(_networkService.Current.Ssid),
                cancellationToken).ConfigureAwait(false);
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                _wifiNetworks = nets;
                _statusMessage = nets.Count == 0 && _wifiEnabled ? "No Wi-Fi networks found" : null;
            }
        }
        else if (page == ControlCenterPageKind.Bluetooth)
        {
            List<BluetoothDeviceInfo> devices = await QueryBluetoothDevicesAsync().ConfigureAwait(false);
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                _bluetoothDevices = devices;
                _statusMessage = null;
            }
        }
        else if (page == ControlCenterPageKind.Cast)
        {
            List<CastTargetInfo> targets = await QueryCastTargetsAsync().ConfigureAwait(false);
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                _castTargets = targets;
                _statusMessage = null;
            }
        }
        else
        {
            lock (_gate)
            {
                _statusMessage = null;
            }
        }

        PublishSnapshot();
    }

    public async Task<bool> SetWifiEnabledAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        bool updated = await TrySetRadioStateAsync(RadioKind.WiFi, enabled).ConfigureAwait(false);
        lock (_gate)
        {
            if (updated)
            {
                _wifiEnabled = enabled;
                if (!enabled)
                {
                    _wifiNetworks = [];
                }

                _statusMessage = null;
            }
            else
            {
                _statusMessage = "Opened Wi-Fi settings";
            }
        }

        if (!updated)
        {
            _ = LaunchUri("ms-settings:network-wifi", out _);
        }

        PublishSnapshot();
        return updated;
    }

    public async Task<bool> ConnectWifiAsync(string ssid, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(ssid) || ContainsControlOrQuote(ssid))
        {
            lock (_gate)
            {
                _statusMessage = "Invalid network name";
            }

            PublishSnapshot();
            return false;
        }

        string trimmed = ssid.Trim();
        (bool ok, string? err) = await Task.Run(() =>
        {
            try
            {
                ProcessStartInfo psi = new()
                {
                    FileName = "netsh",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                psi.ArgumentList.Add("wlan");
                psi.ArgumentList.Add("connect");
                psi.ArgumentList.Add($"name={trimmed}");

                using Process? proc = Process.Start(psi);
                if (proc is null)
                {
                    return (false, "Could not launch netsh");
                }

                if (!proc.WaitForExit(3500))
                {
                    return (false, "Connection timed out");
                }

                return proc.ExitCode == 0
                    ? (true, (string?)null)
                    : (false, "Connect in Windows Wi-Fi settings");
            }
            catch (Exception ex) when (ex is IOException or Win32Exception or InvalidOperationException)
            {
                return (false, "Connect in Windows Wi-Fi settings");
            }
        }, cancellationToken).ConfigureAwait(false);

        if (!ok)
        {
            _ = LaunchUri("ms-settings:network-wifi", out _);
        }

        lock (_gate)
        {
            _statusMessage = ok ? string.Create(CultureInfo.InvariantCulture, $"Connecting to {trimmed}…") : err;
        }

        PublishSnapshot();
        _networkService.Refresh();
        return ok;
    }

    public bool DisconnectWifi(out string? errorMessage)
    {
        try
        {
            ProcessStartInfo psi = new()
            {
                FileName = "netsh",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            psi.ArgumentList.Add("wlan");
            psi.ArgumentList.Add("disconnect");

            using Process? proc = Process.Start(psi);
            if (proc is null || !proc.WaitForExit(2500) || proc.ExitCode != 0)
            {
                errorMessage = "Could not disconnect Wi-Fi";
                lock (_gate)
                {
                    _statusMessage = errorMessage;
                }

                PublishSnapshot();
                return false;
            }

            errorMessage = null;
            lock (_gate)
            {
                _statusMessage = "Disconnected";
            }

            PublishSnapshot();
            _networkService.Refresh();
            return true;
        }
        catch (Exception ex) when (ex is IOException or Win32Exception or InvalidOperationException)
        {
            errorMessage = ex.Message;
            return false;
        }
    }

    public async Task<bool> SetBluetoothEnabledAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        bool updated = await TrySetRadioStateAsync(RadioKind.Bluetooth, enabled).ConfigureAwait(false);
        lock (_gate)
        {
            if (updated)
            {
                _bluetoothEnabled = enabled;
                _statusMessage = null;
            }
            else
            {
                _statusMessage = "Opened Bluetooth settings";
            }
        }

        if (!updated)
        {
            _ = LaunchUri("ms-settings:bluetooth", out _);
        }

        PublishSnapshot();
        return updated;
    }

    public bool ToggleBluetoothDevice(string deviceId, bool currentlyConnected, out string? errorMessage)
    {
        _ = deviceId;
        _ = currentlyConnected;
        // Windows requires Bluetooth Settings broker for reliable A2DP/HFP profile handoff.
        bool ok = LaunchUri("ms-settings:bluetooth", out errorMessage);
        lock (_gate)
        {
            _statusMessage = ok ? "Manage connection in Bluetooth settings" : errorMessage;
        }

        PublishSnapshot();
        return ok;
    }

    public bool SetNightLightEnabled(bool enabled, out string? errorMessage)
    {
        bool ok = LaunchUri("ms-settings:nightlight", out errorMessage);
        lock (_gate)
        {
            _nightLightEnabled = enabled;
            _statusMessage = ok ? "Manage Night Light in Display settings" : errorMessage;
        }

        PublishSnapshot();
        return ok;
    }

    public void SetNightLightWarmth(int warmthPercent)
    {
        int clamped = Math.Clamp(warmthPercent, 0, 100);
        lock (_gate)
        {
            if (_nightLightWarmth == clamped)
            {
                return;
            }

            _nightLightWarmth = clamped;
        }

        PublishSnapshot();
    }

    public bool OpenNightLightSchedule(out string? errorMessage) =>
        LaunchUri("ms-settings:nightlight", out errorMessage);

    public bool SetBatterySaverEnabled(bool enabled, out string? errorMessage)
    {
        PowerModeKind nextMode = enabled ? PowerModeKind.Battery : PowerModeKind.Balanced;
        bool ok = ApplyPowerScheme(nextMode, out errorMessage);
        lock (_gate)
        {
            _batterySaverEnabled = enabled;
            _powerMode = nextMode;
            _statusMessage = ok ? null : "Opened Battery Saver settings";
        }

        if (!ok)
        {
            _ = LaunchUri("ms-settings:batterysaver", out _);
        }

        PublishSnapshot();
        return ok;
    }

    public bool SetPowerMode(PowerModeKind mode, out string? errorMessage)
    {
        bool ok = ApplyPowerScheme(mode, out errorMessage);
        lock (_gate)
        {
            _powerMode = mode;
            _batterySaverEnabled = mode == PowerModeKind.Battery;
            _statusMessage = ok ? null : "Opened Power settings";
        }

        if (!ok)
        {
            _ = LaunchUri("ms-settings:powersleep", out _);
        }

        PublishSnapshot();
        return ok;
    }

    public bool SetProjectMode(ProjectModeKind mode, out string? errorMessage)
    {
        string flag = mode switch
        {
            ProjectModeKind.PcScreenOnly => "/internal",
            ProjectModeKind.Duplicate => "/clone",
            ProjectModeKind.Extend => "/extend",
            ProjectModeKind.SecondScreenOnly => "/external",
            _ => "/internal",
        };

        try
        {
            ProcessStartInfo psi = new()
            {
                FileName = "DisplaySwitch.exe",
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add(flag);
            _ = Process.Start(psi);

            errorMessage = null;
            lock (_gate)
            {
                _projectMode = mode;
                _statusMessage = null;
            }

            PublishSnapshot();
            return true;
        }
        catch (Exception ex) when (ex is IOException or Win32Exception or InvalidOperationException)
        {
            errorMessage = ex.Message;
            _ = LaunchUri("ms-settings:display", out _);
            lock (_gate)
            {
                _statusMessage = "Opened Display settings";
            }

            PublishSnapshot();
            return false;
        }
    }

    public bool ConnectCastTarget(string targetId, out string? errorMessage)
    {
        _ = targetId;
        bool ok = LaunchUri("ms-settings:connecteddevices", out errorMessage);
        lock (_gate)
        {
            _statusMessage = ok ? "Opened Cast & connected devices" : errorMessage;
        }

        PublishSnapshot();
        return ok;
    }

    public bool OpenSettingsPage(ControlCenterPageKind page, out string? errorMessage)
    {
        string uri = page switch
        {
            ControlCenterPageKind.Wifi => "ms-settings:network-wifi",
            ControlCenterPageKind.Bluetooth => "ms-settings:bluetooth",
            ControlCenterPageKind.NightLight => "ms-settings:nightlight",
            ControlCenterPageKind.BatterySaver => "ms-settings:batterysaver",
            ControlCenterPageKind.Cast => "ms-settings:connecteddevices",
            ControlCenterPageKind.Project => "ms-settings:display",
            _ => "ms-settings:display",
        };

        return LaunchUri(uri, out errorMessage);
    }

    private async Task RefreshRadiosAsync()
    {
        IReadOnlyList<Radio> radios = await Radio.GetRadiosAsync();
        bool? wifi = null;
        bool? bt = null;

        for (int i = 0; i < radios.Count; i++)
        {
            Radio radio = radios[i];
            if (radio.Kind == RadioKind.WiFi)
            {
                wifi = radio.State == RadioState.On;
            }
            else if (radio.Kind == RadioKind.Bluetooth)
            {
                bt = radio.State == RadioState.On;
            }
        }

        lock (_gate)
        {
            if (wifi.HasValue)
            {
                _wifiEnabled = wifi.Value;
            }

            if (bt.HasValue)
            {
                _bluetoothEnabled = bt.Value;
            }
        }
    }

    private static async Task<bool> TrySetRadioStateAsync(RadioKind kind, bool enabled)
    {
        try
        {
            RadioAccessStatus access = await Radio.RequestAccessAsync();
            if (access != RadioAccessStatus.Allowed)
            {
                return false;
            }

            IReadOnlyList<Radio> radios = await Radio.GetRadiosAsync();
            RadioState target = enabled ? RadioState.On : RadioState.Off;
            bool changed = false;

            for (int i = 0; i < radios.Count; i++)
            {
                if (radios[i].Kind == kind)
                {
                    RadioAccessStatus res = await radios[i].SetStateAsync(target);
                    if (res == RadioAccessStatus.Allowed)
                    {
                        changed = true;
                    }
                }
            }

            return changed;
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static List<WifiNetworkInfo> QueryWifiNetworks(string? connectedSsid)
    {
        List<WifiNetworkInfo> result = [];
        try
        {
            ProcessStartInfo psi = new()
            {
                FileName = "netsh",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            psi.ArgumentList.Add("wlan");
            psi.ArgumentList.Add("show");
            psi.ArgumentList.Add("networks");
            psi.ArgumentList.Add("mode=bssid");

            using Process? proc = Process.Start(psi);
            if (proc is null)
            {
                return result;
            }

            string output = proc.StandardOutput.ReadToEnd();
            if (!proc.WaitForExit(3500))
            {
                return result;
            }

            string? currentSsid = null;
            bool currentSecured = true;
            int currentSignal = 0;
            HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);

            void Flush()
            {
                if (string.IsNullOrWhiteSpace(currentSsid) || !seen.Add(currentSsid))
                {
                    return;
                }

                bool isConnected = !string.IsNullOrWhiteSpace(connectedSsid)
                    && string.Equals(currentSsid, connectedSsid, StringComparison.OrdinalIgnoreCase);
                result.Add(new WifiNetworkInfo(currentSsid, Math.Clamp(currentSignal, 0, 100), currentSecured, isConnected));
            }

            using StringReader reader = new(output);
            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                string trimmed = line.Trim();
                if (trimmed.StartsWith("SSID ", StringComparison.OrdinalIgnoreCase))
                {
                    int colon = trimmed.IndexOf(':', StringComparison.Ordinal);
                    if (colon >= 0)
                    {
                        Flush();
                        currentSsid = trimmed[(colon + 1)..].Trim();
                        currentSecured = true;
                        currentSignal = 0;
                    }
                }
                else if (trimmed.StartsWith("Authentication", StringComparison.OrdinalIgnoreCase))
                {
                    int colon = trimmed.IndexOf(':', StringComparison.Ordinal);
                    if (colon >= 0)
                    {
                        string auth = trimmed[(colon + 1)..].Trim();
                        currentSecured = !auth.Equals("Open", StringComparison.OrdinalIgnoreCase);
                    }
                }
                else if (trimmed.StartsWith("Signal", StringComparison.OrdinalIgnoreCase))
                {
                    int colon = trimmed.IndexOf(':', StringComparison.Ordinal);
                    if (colon >= 0)
                    {
                        string pctText = trimmed[(colon + 1)..].Replace("%", string.Empty, StringComparison.Ordinal).Trim();
                        if (int.TryParse(pctText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int pct))
                        {
                            currentSignal = Math.Max(currentSignal, pct);
                        }
                    }
                }
            }

            Flush();

            result.Sort((a, b) =>
            {
                if (a.IsConnected != b.IsConnected)
                {
                    return a.IsConnected ? -1 : 1;
                }

                return b.SignalStrength.CompareTo(a.SignalStrength);
            });

            if (result.Count > 12)
            {
                result.RemoveRange(12, result.Count - 12);
            }
        }
        catch (Exception ex) when (ex is IOException or Win32Exception or InvalidOperationException)
        {
            // Return whatever networks were parsed.
        }

        return result;
    }

    private async Task<List<BluetoothDeviceInfo>> QueryBluetoothDevicesAsync()
    {
        List<BluetoothDeviceInfo> result = [];
        Dictionary<string, BluetoothBatteryDevice> batteryByName = new(StringComparer.OrdinalIgnoreCase);

        IReadOnlyList<BluetoothBatteryDevice> batteryDevices = _bluetoothBatteryService.Current.Devices;
        for (int i = 0; i < batteryDevices.Count; i++)
        {
            batteryByName[batteryDevices[i].Name] = batteryDevices[i];
        }

        try
        {
            string selector = "System.Devices.Aep.ProtocolId:=\"{e0cbf06c-cd8b-4647-bb8a-263b43f0f974}\"";
            DeviceInformationCollection collection = await DeviceInformation.FindAllAsync(selector);
            HashSet<string> seenNames = new(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < collection.Count && result.Count < 14; i++)
            {
                DeviceInformation info = collection[i];
                if (string.IsNullOrWhiteSpace(info.Name) || !seenNames.Add(info.Name))
                {
                    continue;
                }

                int? batteryPct = null;
                bool connected = false;
                string category = InferCategory(info.Name);

                if (batteryByName.TryGetValue(info.Name, out BluetoothBatteryDevice? bat))
                {
                    batteryPct = bat.BatteryPercent;
                    connected = bat.IsConnected;
                    category = bat.Category;
                }

                result.Add(new BluetoothDeviceInfo(info.Id, info.Name, category, connected, batteryPct));
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            // Fall through to battery service list.
        }

        if (result.Count == 0 && batteryDevices.Count > 0)
        {
            for (int i = 0; i < batteryDevices.Count; i++)
            {
                BluetoothBatteryDevice dev = batteryDevices[i];
                result.Add(new BluetoothDeviceInfo(dev.Id, dev.Name, dev.Category, dev.IsConnected, dev.BatteryPercent));
            }
        }

        result.Sort((a, b) =>
        {
            if (a.IsConnected != b.IsConnected)
            {
                return a.IsConnected ? -1 : 1;
            }

            return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        });

        return result;
    }

    private static async Task<List<CastTargetInfo>> QueryCastTargetsAsync()
    {
        List<CastTargetInfo> result = [];
        try
        {
            // Miracast / Wi-Fi Direct displays selector
            const string selector = "System.Devices.InterfaceClassGuid:=\"{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}\"";
            DeviceInformationCollection devices = await DeviceInformation.FindAllAsync(selector);
            for (int i = 0; i < devices.Count && result.Count < 8; i++)
            {
                DeviceInformation d = devices[i];
                if (!string.IsNullOrWhiteSpace(d.Name))
                {
                    result.Add(new CastTargetInfo(d.Id, d.Name, "Display", IsConnected: d.IsEnabled));
                }
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            // Safe empty fallback — UI shows Cast settings action.
        }

        return result;
    }

    private static bool ApplyPowerScheme(PowerModeKind mode, out string? errorMessage)
    {
        string guid = mode switch
        {
            PowerModeKind.Battery => PowerSaverGuid,
            PowerModeKind.Performance => HighPerfGuid,
            _ => BalancedGuid,
        };

        try
        {
            ProcessStartInfo psi = new()
            {
                FileName = "powercfg",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            psi.ArgumentList.Add("/setactive");
            psi.ArgumentList.Add(guid);

            using Process? proc = Process.Start(psi);
            if (proc is null || !proc.WaitForExit(2500) || proc.ExitCode != 0)
            {
                errorMessage = "Power mode unavailable";
                return false;
            }

            errorMessage = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or Win32Exception or InvalidOperationException)
        {
            errorMessage = ex.Message;
            return false;
        }
    }

    private static bool LaunchUri(string uri, out string? errorMessage)
    {
        try
        {
            _ = Process.Start(new ProcessStartInfo(uri)
            {
                UseShellExecute = true,
            });
            errorMessage = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or Win32Exception or InvalidOperationException)
        {
            errorMessage = ex.Message;
            return false;
        }
    }

    private static bool ContainsControlOrQuote(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c is '"' or '\r' or '\n' || char.IsControl(c))
            {
                return true;
            }
        }

        return false;
    }

    private static string InferCategory(string name)
    {
        if (name.Contains("AirPods", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Buds", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Headphone", StringComparison.OrdinalIgnoreCase)
            || name.Contains("WH-", StringComparison.OrdinalIgnoreCase)
            || name.Contains("WF-", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Audio", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Speaker", StringComparison.OrdinalIgnoreCase))
        {
            return "Audio";
        }

        if (name.Contains("Mouse", StringComparison.OrdinalIgnoreCase)
            || name.Contains("MX Master", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Keyboard", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Trackpad", StringComparison.OrdinalIgnoreCase))
        {
            return "Input";
        }

        if (name.Contains("Xbox", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Controller", StringComparison.OrdinalIgnoreCase)
            || name.Contains("DualSense", StringComparison.OrdinalIgnoreCase))
        {
            return "Controller";
        }

        return "Device";
    }

    private void OnNetworkChanged(object? sender, NetworkSnapshot snapshot)
    {
        lock (_gate)
        {
            if (snapshot.State == NetworkConnectionState.Wifi)
            {
                _wifiEnabled = true;
            }
        }

        PublishSnapshot();
    }

    private void OnBluetoothBatteryChanged(object? sender, BluetoothBatterySnapshot snapshot)
    {
        lock (_gate)
        {
            if (snapshot.Devices.Count > 0)
            {
                _bluetoothEnabled = true;
            }
        }

        PublishSnapshot();
    }

    private void OnBatteryChanged(object? sender, BatterySnapshot snapshot)
    {
        _ = snapshot;
        PublishSnapshot();
    }

    private void PublishSnapshot()
    {
        ControlCenterSnapshot snapshot;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            snapshot = BuildSnapshotUnsafe();
            _current = snapshot;
        }

        Changed?.Invoke(this, snapshot);
    }

    private ControlCenterSnapshot BuildSnapshotUnsafe()
    {
        NetworkSnapshot net = _networkService.Current;
        string? ssid = net.State == NetworkConnectionState.Wifi ? net.Ssid : null;
        int btConnected = _bluetoothBatteryService.Current.Devices.Count;

        if (_bluetoothDevices.Count > 0)
        {
            int fromList = 0;
            for (int i = 0; i < _bluetoothDevices.Count; i++)
            {
                if (_bluetoothDevices[i].IsConnected)
                {
                    fromList++;
                }
            }

            if (fromList > btConnected)
            {
                btConnected = fromList;
            }
        }

        return new ControlCenterSnapshot(
            WifiEnabled: _wifiEnabled,
            ConnectedWifiSsid: ssid,
            BluetoothEnabled: _bluetoothEnabled,
            ConnectedBluetoothCount: btConnected,
            NightLightEnabled: _nightLightEnabled,
            NightLightWarmthPercent: _nightLightWarmth,
            BatterySaverEnabled: _batterySaverEnabled,
            PowerMode: _powerMode,
            ProjectMode: _projectMode,
            WifiNetworks: _wifiNetworks,
            BluetoothDevices: _bluetoothDevices,
            CastTargets: _castTargets,
            StatusMessage: _statusMessage,
            UpdatedAtUtc: DateTimeOffset.UtcNow);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        _networkService.Changed -= OnNetworkChanged;
        _bluetoothBatteryService.Changed -= OnBluetoothBatteryChanged;
        _batteryService.Changed -= OnBatteryChanged;
    }
}
