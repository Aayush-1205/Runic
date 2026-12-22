using Runic.Core.Models;

namespace Runic.Core.Contracts;

public sealed record FullscreenState(
    bool IsFullscreen,
    nint MonitorHandle,
    nint ForegroundHwnd,
    string Reason);

public interface IFullscreenDetector : IDisposable
{
    FullscreenState CurrentState { get; }
    void Start();
    event EventHandler<FullscreenState>? FullscreenChanged;
    event Action? ForegroundActivityDetected;
}

public sealed record SystemPowerState(
    bool IsSessionLocked,
    bool IsSystemSuspended,
    bool IsBatterySaverActive);

public interface ISystemLifecycleWatcher : IDisposable
{
    SystemPowerState PowerState { get; }
    void Start();
    event EventHandler<SystemPowerState>? PowerStateChanged;
    event Action<OverlaySystemEventKind>? EnvironmentChanged;
    event Action? BatteryStatusChanged;
    event Action? WallpaperChanged;
}
