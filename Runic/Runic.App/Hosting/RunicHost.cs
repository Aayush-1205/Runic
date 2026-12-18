using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Extensions.Logging;
using Runic.Core.Contracts;

namespace Runic.App.Hosting;

/// <summary>
/// Phase 0 coordinator: loads config, initializes the native tray icon on the UI thread,
/// and handles Pause/Resume, Reload Config, Open Config Folder, and graceful Exit.
/// </summary>
public sealed class RunicHost : IDisposable
{
    private readonly ILogger<RunicHost> _logger;
    private readonly IConfigService _configService;
    private readonly ITrayIconService _trayIconService;
    private readonly IAppBarCleanupGuard _appBarCleanupGuard;
    private readonly Application _application;

    private bool _isPaused;
    private bool _disposed;

    public RunicHost(
        ILogger<RunicHost> logger,
        IConfigService configService,
        ITrayIconService trayIconService,
        IAppBarCleanupGuard appBarCleanupGuard,
        Application application)
    {
        _logger = logger;
        _configService = configService;
        _trayIconService = trayIconService;
        _appBarCleanupGuard = appBarCleanupGuard;
        _application = application;
    }

    public async Task StartAsync()
    {
        _logger.LogInformation("Runic Phase 0 host starting.");

        // Initialize native Win32 tray window synchronously on the WPF UI thread so messages pump directly.
        _trayIconService.TogglePauseRequested += OnTogglePauseRequested;
        _trayIconService.ReloadConfigRequested += OnReloadConfigRequested;
        _trayIconService.OpenConfigFolderRequested += OnOpenConfigFolderRequested;
        _trayIconService.ExitRequested += OnExitRequested;
        _trayIconService.Initialize("Runic");

        _configService.Changed += OnConfigChanged;

        ConfigSnapshotSummary summary = await _configService.ReloadAsync().ConfigureAwait(true);
        _logger.LogInformation(
            "Configuration loaded from {Path} (AnchorMode={AnchorMode}, MonitorTarget={MonitorTarget}, Valid={IsValid}).",
            summary.ConfigFilePath,
            summary.AnchorMode,
            summary.MonitorTarget,
            summary.IsValid);
    }

    private void OnConfigChanged(object? sender, ConfigReloadEventArgs e)
    {
        if (e.WarningMessage is not null)
        {
            _logger.LogWarning("{Warning}", e.WarningMessage);
        }
        else
        {
            _logger.LogInformation(
                "Configuration updated (AnchorMode={AnchorMode}, MonitorTarget={MonitorTarget}).",
                e.Summary.AnchorMode,
                e.Summary.MonitorTarget);
        }
    }

    private void OnTogglePauseRequested()
    {
        _isPaused = !_isPaused;
        _trayIconService.SetPaused(_isPaused);
        _logger.LogInformation("Runic paused state toggled to {IsPaused}.", _isPaused);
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
        _trayIconService.TogglePauseRequested -= OnTogglePauseRequested;
        _trayIconService.ReloadConfigRequested -= OnReloadConfigRequested;
        _trayIconService.OpenConfigFolderRequested -= OnOpenConfigFolderRequested;
        _trayIconService.ExitRequested -= OnExitRequested;

        _appBarCleanupGuard.UnregisterAllSafe();
        _trayIconService.Dispose();
        _logger.LogInformation("Runic Phase 0 host shut down cleanly.");
    }
}
