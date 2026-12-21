using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using Runic.Core.Contracts;
using Windows.Networking.Connectivity;

namespace Runic.Platform.Win32.Services;

/// <summary>
/// Event-driven network connectivity service using Windows.Networking.Connectivity.NetworkInformation
/// (with graceful System.Net.NetworkInformation fallback if WinRT profile access is unavailable).
/// </summary>
public sealed class Win32NetworkService : INetworkService
{
    private readonly Lock _gate = new();
    private NetworkSnapshot _current = NetworkSnapshot.Disconnected;
    private bool _started;
    private bool _disposed;

    public NetworkSnapshot Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    public event EventHandler<NetworkSnapshot>? Changed;

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_gate)
        {
            if (_started)
            {
                return;
            }

            _started = true;
        }

        try
        {
            Windows.Networking.Connectivity.NetworkInformation.NetworkStatusChanged += OnNetworkStatusChanged;
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException)
        {
            // Fall back to System.Net notification below.
        }

        NetworkChange.NetworkAddressChanged += OnFallbackNetworkChanged;
        NetworkChange.NetworkAvailabilityChanged += OnFallbackAvailabilityChanged;
        Refresh();
    }

    public void Refresh()
    {
        if (_disposed)
        {
            return;
        }

        NetworkSnapshot next = ReadWinRtSnapshot() ?? ReadManagedFallbackSnapshot();
        bool changed;

        lock (_gate)
        {
            changed = next != _current;
            _current = next;
        }

        if (changed)
        {
            Changed?.Invoke(this, next);
        }
    }

    private void OnNetworkStatusChanged(object? sender) => Refresh();

    private void OnFallbackNetworkChanged(object? sender, EventArgs e) => Refresh();

    private void OnFallbackAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e) => Refresh();

    private static NetworkSnapshot? ReadWinRtSnapshot()
    {
        try
        {
            ConnectionProfile? profile = Windows.Networking.Connectivity.NetworkInformation.GetInternetConnectionProfile();
            if (profile is null)
            {
                return NetworkSnapshot.Disconnected;
            }

            NetworkConnectivityLevel level = profile.GetNetworkConnectivityLevel();
            bool hasInternet = level == NetworkConnectivityLevel.InternetAccess;
            string name = profile.ProfileName ?? string.Empty;

            if (profile.IsWlanConnectionProfile)
            {
                string? ssid = profile.WlanConnectionProfileDetails?.GetConnectedSsid();
                byte? bars = profile.GetSignalBars();
                int? signalPercent = bars.HasValue ? Math.Clamp(bars.Value * 20, 0, 100) : null;

                return new NetworkSnapshot(
                    State: NetworkConnectionState.Wifi,
                    HasInternetAccess: hasInternet,
                    InterfaceName: name,
                    Ssid: string.IsNullOrWhiteSpace(ssid) ? null : ssid,
                    SignalStrength: signalPercent);
            }

            uint ianaType = profile.NetworkAdapter?.IanaInterfaceType ?? 0;
            NetworkConnectionState state = ianaType switch
            {
                6 => NetworkConnectionState.Ethernet,
                71 => NetworkConnectionState.Wifi,
                _ => level == NetworkConnectivityLevel.None ? NetworkConnectionState.Disconnected : NetworkConnectionState.Other,
            };

            return new NetworkSnapshot(
                State: state,
                HasInternetAccess: hasInternet,
                InterfaceName: name,
                Ssid: null,
                SignalStrength: null);
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or InvalidOperationException)
        {
            return null;
        }
    }

    private static NetworkSnapshot ReadManagedFallbackSnapshot()
    {
        try
        {
            NetworkInterface[] interfaces = NetworkInterface.GetAllNetworkInterfaces();
            for (int i = 0; i < interfaces.Length; i++)
            {
                NetworkInterface nic = interfaces[i];
                if (nic.OperationalStatus != OperationalStatus.Up
                    || nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                {
                    continue;
                }

                NetworkConnectionState state = nic.NetworkInterfaceType switch
                {
                    NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT => NetworkConnectionState.Ethernet,
                    NetworkInterfaceType.Wireless80211 => NetworkConnectionState.Wifi,
                    _ => NetworkConnectionState.Other,
                };

                return new NetworkSnapshot(
                    State: state,
                    HasInternetAccess: NetworkInterface.GetIsNetworkAvailable(),
                    InterfaceName: nic.Name,
                    Ssid: null,
                    SignalStrength: null);
            }
        }
        catch (NetworkInformationException)
        {
            return NetworkSnapshot.Disconnected;
        }

        return NetworkSnapshot.Disconnected;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            Windows.Networking.Connectivity.NetworkInformation.NetworkStatusChanged -= OnNetworkStatusChanged;
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException)
        {
            // Ignore teardown failure.
        }

        NetworkChange.NetworkAddressChanged -= OnFallbackNetworkChanged;
        NetworkChange.NetworkAvailabilityChanged -= OnFallbackAvailabilityChanged;
    }
}
