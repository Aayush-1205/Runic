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

public sealed record WallpaperAccentSnapshot(
    bool IsAvailable,
    string? WallpaperPath,
    string? AccentHex,
    string? SurfaceTintHex,
    string? WindowsAccentHex)
{
    public static readonly WallpaperAccentSnapshot Empty = new(false, null, null, null, null);
}

public interface IWallpaperAccentService : IDisposable
{
    WallpaperAccentSnapshot Current { get; }
    event EventHandler<WallpaperAccentSnapshot>? Changed;

    void Start();
    void Refresh();
}

public sealed record FontEntry(
    string DisplayName,
    string FamilyName,
    string? FilePath,
    bool IsCustom);

public interface IFontLibraryService
{
    string FontsDirectoryPath { get; }
    IReadOnlyList<FontEntry> GetAvailableFonts();
    FontEntry? ImportFont(string sourceFilePath, out string? errorMessage);
    bool DeleteCustomFont(string fileName);
}
