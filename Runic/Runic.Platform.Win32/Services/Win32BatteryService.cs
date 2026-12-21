using Windows.Win32;
using Windows.Win32.System.Power;
using Runic.Core.Contracts;

namespace Runic.Platform.Win32.Services;

/// <summary>
/// Event-driven battery service combining GetSystemPowerStatus with Phase 2's
/// SystemLifecycleWatcher power setting notifications (AC/DC + battery percentage).
/// </summary>
public sealed class Win32BatteryService : IBatteryService
{
    private const byte BatteryFlagCharging = 0x08;
    private const byte BatteryFlagNoSystemBattery = 0x80;
    private const byte UnknownByte = 0xFF;

    private readonly ISystemLifecycleWatcher _lifecycleWatcher;
    private readonly Lock _gate = new();

    private BatterySnapshot _current = BatterySnapshot.None;
    private bool _started;
    private bool _disposed;

    public BatterySnapshot Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    public event EventHandler<BatterySnapshot>? Changed;

    public Win32BatteryService(ISystemLifecycleWatcher lifecycleWatcher)
    {
        ArgumentNullException.ThrowIfNull(lifecycleWatcher);
        _lifecycleWatcher = lifecycleWatcher;
    }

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

        _lifecycleWatcher.BatteryStatusChanged += OnPowerNotification;
        _lifecycleWatcher.PowerStateChanged += OnPowerStateChanged;
        Refresh();
    }

    public void Refresh()
    {
        if (_disposed)
        {
            return;
        }

        BatterySnapshot next = ReadSnapshot();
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

    private void OnPowerNotification() => Refresh();

    private void OnPowerStateChanged(object? sender, SystemPowerState state) => Refresh();

    private static BatterySnapshot ReadSnapshot()
    {
        unsafe
        {
            SYSTEM_POWER_STATUS sps = default;
            if (!PInvoke.GetSystemPowerStatus(&sps))
            {
                return BatterySnapshot.None;
            }

            bool hasBattery = sps.BatteryFlag != UnknownByte && (sps.BatteryFlag & BatteryFlagNoSystemBattery) == 0;
            bool isOnAc = sps.ACLineStatus == 1;
            if (!hasBattery)
            {
                return new BatterySnapshot(
                    HasBattery: false,
                    Percentage: 0,
                    IsCharging: false,
                    IsOnAcPower: isOnAc,
                    EstimatedRemaining: null);
            }

            int percent = sps.BatteryLifePercent == UnknownByte
                ? 0
                : Math.Clamp((int)sps.BatteryLifePercent, 0, 100);
            bool isCharging = sps.BatteryFlag != UnknownByte && (sps.BatteryFlag & BatteryFlagCharging) != 0;
            TimeSpan? remaining = sps.BatteryLifeTime != uint.MaxValue
                ? TimeSpan.FromSeconds(sps.BatteryLifeTime)
                : null;

            return new BatterySnapshot(
                HasBattery: true,
                Percentage: percent,
                IsCharging: isCharging,
                IsOnAcPower: isOnAc,
                EstimatedRemaining: remaining);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _lifecycleWatcher.BatteryStatusChanged -= OnPowerNotification;
        _lifecycleWatcher.PowerStateChanged -= OnPowerStateChanged;
    }
}
