using Runic.Core.Models;

namespace Runic.Core.Contracts;

public sealed record ConfigSnapshotSummary(
    string ConfigFilePath,
    BarAnchorMode AnchorMode,
    MonitorTargetMode MonitorTarget,
    bool HideInFullscreen,
    bool IsValid);

public sealed class ConfigReloadEventArgs(ConfigSnapshotSummary summary, string? warningMessage = null) : EventArgs
{
    public ConfigSnapshotSummary Summary { get; } = summary;
    public string? WarningMessage { get; } = warningMessage;
}

public interface IConfigService
{
    string ConfigFilePath { get; }
    string ConfigDirectoryPath { get; }
    ConfigSnapshotSummary Summary { get; }

    event EventHandler<ConfigReloadEventArgs>? Changed;

    Task<ConfigSnapshotSummary> ReloadAsync(CancellationToken cancellationToken = default);
    Task<ConfigSnapshotSummary> SaveJsonAsync(string configJson, CancellationToken cancellationToken = default);
    Task ResetToDefaultsAsync(CancellationToken cancellationToken = default);
}

public interface IThemeProvider
{
    ThemeTokens ActiveTokens { get; }
    event EventHandler<ThemeTokens>? ThemeChanged;
    void ApplySystemTheme(bool isDarkMode, bool isHighContrast);
}

public interface IMonitorProvider
{
    IReadOnlyList<MonitorSnapshot> GetMonitors();
    MonitorSnapshot GetPrimaryMonitor();
    MonitorSnapshot GetCursorMonitor();
    IReadOnlyList<MonitorSnapshot> ResolveTargets(MonitorTargetMode mode);
}

public interface ITrayIconService : IDisposable
{
    void Initialize(string tooltip);
    void SetPaused(bool isPaused);
    void SetAnchorMode(BarAnchorMode mode);
    void SetTooltip(string tooltip);

    event Action? CustomizeRequested;
    event Action? TogglePauseRequested;
    event Action? SwitchAnchorModeRequested;
    event Action? TriggerTestAlertRequested;
    event Action? TestPopoverRequested;
    event Action? ReloadConfigRequested;
    event Action? OpenConfigFolderRequested;
    event Action? OpenPluginsFolderRequested;
    event Action? ExitRequested;
}

/// <summary>
/// Central hook invoked on normal exit and fatal crash paths so any active
/// SHAppBarMessage reservation is guaranteed to be removed.
/// </summary>
public interface IAppBarCleanupGuard
{
    void UnregisterAllSafe();
}
