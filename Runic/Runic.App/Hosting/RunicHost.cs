using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Extensions.Logging;
using Runic.Config;
using Runic.Core.Contracts;
using Runic.Core.Models;
using Runic.Core.State;

namespace Runic.App.Hosting;

/// <summary>
/// Phase 4 coordinator: loads and hot-watches config.json, wires IThemeProvider,
/// native tray icon (including Trigger Test Alert), layered overlay module host,
/// off-UI SetWinEventHook fullscreen detector, and session/power/battery-saver watcher.
/// </summary>
public sealed class RunicHost : IDisposable
{
    private readonly ILogger<RunicHost> _logger;
    private readonly RunicConfigService _configService;
    private readonly IThemeProvider _themeProvider;
    private readonly PriorityAlertQueue _alertQueue;
    private readonly ITrayIconService _trayIconService;
    private readonly IAppBarCleanupGuard _appBarCleanupGuard;
    private readonly OverlayManager _overlayManager;
    private readonly IFullscreenDetector _fullscreenDetector;
    private readonly ISystemLifecycleWatcher _lifecycleWatcher;
    private readonly Application _application;

    private int _testAlertCounter;
    private bool _isPaused;
    private bool _disposed;

    public RunicHost(
        ILogger<RunicHost> logger,
        RunicConfigService configService,
        IThemeProvider themeProvider,
        PriorityAlertQueue alertQueue,
        ITrayIconService trayIconService,
        IAppBarCleanupGuard appBarCleanupGuard,
        OverlayManager overlayManager,
        IFullscreenDetector fullscreenDetector,
        ISystemLifecycleWatcher lifecycleWatcher,
        Application application)
    {
        _logger = logger;
        _configService = configService;
        _themeProvider = themeProvider;
        _alertQueue = alertQueue;
        _trayIconService = trayIconService;
        _appBarCleanupGuard = appBarCleanupGuard;
        _overlayManager = overlayManager;
        _fullscreenDetector = fullscreenDetector;
        _lifecycleWatcher = lifecycleWatcher;
        _application = application;
    }

    public async Task StartAsync()
    {
        _logger.LogInformation("Runic host starting.");

        _themeProvider.ApplySystemTheme(isDarkMode: true, isHighContrast: SystemParameters.HighContrast);

        // Initialize native Win32 tray and lifecycle windows synchronously on the WPF UI thread.
        _trayIconService.TogglePauseRequested += OnTogglePauseRequested;
        _trayIconService.SwitchAnchorModeRequested += OnSwitchAnchorModeRequested;
        _trayIconService.TriggerTestAlertRequested += OnTriggerTestAlertRequested;
        _trayIconService.ReloadConfigRequested += OnReloadConfigRequested;
        _trayIconService.OpenConfigFolderRequested += OnOpenConfigFolderRequested;
        _trayIconService.ExitRequested += OnExitRequested;
        _trayIconService.Initialize("Runic");

        _lifecycleWatcher.PowerStateChanged += OnPowerStateChanged;
        _lifecycleWatcher.EnvironmentChanged += OnEnvironmentChanged;
        _lifecycleWatcher.Start();

        _fullscreenDetector.FullscreenChanged += OnFullscreenChanged;

        ConfigSnapshotSummary summary = await _configService.ReloadAsync().ConfigureAwait(true);
        _configService.Changed += OnConfigChanged;
        _configService.StartWatching();

        _logger.LogInformation(
            "Configuration loaded and watching {Path} (AnchorMode={AnchorMode}, MonitorTarget={MonitorTarget}, HideInFullscreen={HideInFullscreen}, Valid={IsValid}).",
            summary.ConfigFilePath,
            summary.AnchorMode,
            summary.MonitorTarget,
            summary.HideInFullscreen,
            summary.IsValid);

        _trayIconService.SetAnchorMode(summary.AnchorMode);
        _overlayManager.SetPowerState(_lifecycleWatcher.PowerState);
        _overlayManager.Start();

        _fullscreenDetector.Start();
        _logger.LogInformation(
            "OS hooks and module host started (BatterySaver={BatterySaver}).",
            _lifecycleWatcher.PowerState.IsBatterySaverActive);
    }

    private void OnFullscreenChanged(object? sender, FullscreenState state)
    {
        _logger.LogInformation(
            "Fullscreen state changed: IsFullscreen={IsFullscreen}, Reason={Reason}, Monitor={MonitorHandle}, Hwnd={Hwnd}.",
            state.IsFullscreen,
            state.Reason,
            state.MonitorHandle,
            state.ForegroundHwnd);
        _overlayManager.SetFullscreenState(state);
    }

    private void OnPowerStateChanged(object? sender, SystemPowerState state)
    {
        _logger.LogInformation(
            "System power/session state changed: Locked={Locked}, Suspended={Suspended}, BatterySaver={BatterySaver}.",
            state.IsSessionLocked,
            state.IsSystemSuspended,
            state.IsBatterySaverActive);
        _overlayManager.SetPowerState(state);
    }

    private void OnEnvironmentChanged(OverlaySystemEventKind kind)
    {
        _overlayManager.ScheduleEnvironmentRefresh(kind);
    }

    private void OnConfigChanged(object? sender, ConfigReloadEventArgs e)
    {
        // FileSystemWatcher callbacks arrive on a thread-pool thread; marshal updates onto the WPF dispatcher.
        _ = _application.Dispatcher.BeginInvoke(() =>
        {
            if (_disposed)
            {
                return;
            }

            if (e.WarningMessage is not null)
            {
                _logger.LogWarning("{Warning}", e.WarningMessage);
                return;
            }

            _logger.LogInformation(
                "Configuration reloaded (AnchorMode={AnchorMode}, MonitorTarget={MonitorTarget}, HideInFullscreen={HideInFullscreen}).",
                e.Summary.AnchorMode,
                e.Summary.MonitorTarget,
                e.Summary.HideInFullscreen);
            _trayIconService.SetAnchorMode(e.Summary.AnchorMode);
            _overlayManager.ApplyConfig();
        });
    }

    private void OnTogglePauseRequested()
    {
        _isPaused = !_isPaused;
        _trayIconService.SetPaused(_isPaused);
        _overlayManager.SetPaused(_isPaused);
        _logger.LogInformation("Runic paused state toggled to {IsPaused}.", _isPaused);
    }

    private void OnSwitchAnchorModeRequested()
    {
        BarAnchorMode nextMode = _overlayManager.ToggleAnchorMode();
        _trayIconService.SetAnchorMode(nextMode);
        _logger.LogInformation("Runic anchor mode switched to {AnchorMode}.", nextMode);
    }

    private void OnTriggerTestAlertRequested()
    {
        int seq = Interlocked.Increment(ref _testAlertCounter);
        AlertItem alert = new(
            Guid.NewGuid(),
            SourceId: "tray.test",
            Title: "Test Alert",
            Subtitle: string.Create(System.Globalization.CultureInfo.InvariantCulture, $"#{seq} · 4s"),
            Priority: AlertPriority.High,
            EnqueuedAt: DateTimeOffset.UtcNow,
            Duration: TimeSpan.FromSeconds(4),
            ReplaceKey: "debug.test.alert");

        _ = _alertQueue.Enqueue(alert);
    }

    private void OnReloadConfigRequested()
    {
        _ = ReloadConfigSafeAsync();
    }

    private async Task ReloadConfigSafeAsync()
    {
        try
        {
            _ = await _configService.ReloadAsync().ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Manual configuration reload failed.");
        }
    }

    private void OnOpenConfigFolderRequested()
    {
        try
        {
            Directory.CreateDirectory(_configService.ConfigDirectoryPath);
            Process.Start(new ProcessStartInfo(_configService.ConfigDirectoryPath)
            {
                UseShellExecute = true,
            });
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            _logger.LogError(ex, "Failed to open config folder: {Path}", _configService.ConfigDirectoryPath);
        }
    }

    private void OnExitRequested()
    {
        _logger.LogInformation("Exit requested from system tray.");
        _application.Shutdown(0);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _configService.Changed -= OnConfigChanged;
        _fullscreenDetector.FullscreenChanged -= OnFullscreenChanged;
        _lifecycleWatcher.PowerStateChanged -= OnPowerStateChanged;
        _lifecycleWatcher.EnvironmentChanged -= OnEnvironmentChanged;

        _trayIconService.TogglePauseRequested -= OnTogglePauseRequested;
        _trayIconService.SwitchAnchorModeRequested -= OnSwitchAnchorModeRequested;
        _trayIconService.TriggerTestAlertRequested -= OnTriggerTestAlertRequested;
        _trayIconService.ReloadConfigRequested -= OnReloadConfigRequested;
        _trayIconService.OpenConfigFolderRequested -= OnOpenConfigFolderRequested;
        _trayIconService.ExitRequested -= OnExitRequested;

        _fullscreenDetector.Dispose();
        _lifecycleWatcher.Dispose();
        _overlayManager.Dispose();
        _appBarCleanupGuard.UnregisterAllSafe();
        _trayIconService.Dispose();
        _logger.LogInformation("Runic host, config watcher, module host, and OS hooks shut down cleanly.");
    }
}
