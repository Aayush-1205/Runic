using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using Runic.App.Customizer;
using Runic.App.WebDrawer;
using Runic.Config;
using Runic.Core.Contracts;
using Runic.Core.Models;
using Runic.Core.Plugins;
using Runic.Core.State;
using Runic.Modules.AiAgentModule;
using Runic.Modules.ClipboardModule;
using Runic.Modules.ClockModule;
using Runic.Modules.DebugStatusModule;
using Runic.Modules.FileShelfModule;
using Runic.Modules.LauncherModule;
using Runic.Modules.NotesModule;
using Runic.Modules.NotificationsModule;
using Runic.Modules.ServersModule;
using Runic.Modules.StatsModule;
using Runic.Modules.SystemModule;
using Runic.Modules.TasksModule;
using Runic.Modules.WeatherModule;
using Runic.Modules.WebDrawerModule;
using Runic.Platform.Win32.Hooks;
using Runic.Platform.Win32.Services;

namespace Runic.App.Hosting;

/// <summary>
/// Phase 5 coordinator: loads and hot-watches config.json (including layout &amp; popover),
/// wires IThemeProvider, event-driven OS services (Media/Audio/Battery/Network/Privacy),
/// native tray icon (Trigger Test Alert + Test Popover), layered overlay module host,
/// native popover host, off-UI SetWinEventHook fullscreen detector, and lifecycle watcher.
/// </summary>
public sealed class RunicHost : IDisposable
{
    private const string SnapshotPopoverOwnerId = "debug.status.popover";
    private const string SystemPopoverOwnerId = "runic.system.quickcontrols";
    private const string MediaPopoverOwnerId = "runic.media.nowplaying";

    private readonly ILogger<RunicHost> _logger;
    private readonly RunicConfigService _configService;
    private readonly IThemeProvider _themeProvider;
    private readonly PriorityAlertQueue _alertQueue;
    private readonly ITrayIconService _trayIconService;
    private readonly IAppBarCleanupGuard _appBarCleanupGuard;
    private readonly OverlayManager _overlayManager;
    private readonly PopoverManager _popoverManager;
    private readonly IFullscreenDetector _fullscreenDetector;
    private readonly ISystemLifecycleWatcher _lifecycleWatcher;
    private readonly GlobalHotkeyManager _hotkeyManager;
    private readonly IMediaService _mediaService;
    private readonly IAudioService _audioService;
    private readonly IBatteryService _batteryService;
    private readonly INetworkService _networkService;
    private readonly IPrivacyIndicatorService _privacyService;
    private readonly IActiveWindowService _activeWindowService;
    private readonly IClipboardService _clipboardService;
    private readonly IFileShelfService _fileShelfService;
    private readonly IBrightnessService _brightnessService;
    private readonly IMicService _micService;
    private readonly IBluetoothBatteryService _bluetoothBatteryService;
    private readonly IPowerActionService _powerActionService;
    private readonly ISystemInfoService _systemInfoService;
    private readonly IControlCenterService _controlCenterService;
    private readonly IAudioEffectsService _audioEffectsService;
    private readonly ILyricsService _lyricsService;
    private readonly IWallpaperAccentService _wallpaperAccentService;
    private readonly IFontLibraryService _fontLibraryService;
    private readonly IAudioSpectrumProvider _audioSpectrumProvider;
    private readonly IScreenCaptureProvider _screenCaptureProvider;
    private readonly IHardwareSensorProvider _hardwareSensorProvider;
    private readonly IFileConversionProvider _fileConversionProvider;
    private readonly ISystemStatsService _statsService;
    private readonly IWeatherService _weatherService;
    private readonly ITaskStoreService _taskStoreService;
    private readonly INotesService _notesService;
    private readonly IAiAgentStatusService _aiAgentStatusService;
    private readonly ILocalServerService _localServerService;
    private readonly ICaptureController _captureController;
    private readonly INotificationInboxService _notificationInboxService;
    private readonly IWebDrawerService _webDrawerService;
    private readonly IAppLauncherService _appLauncherService;
    private readonly IPluginLoader _pluginLoader;
    private readonly Application _application;
    private readonly SystemSnapshotPopoverContent _snapshotPopover;

    private CustomizerWindow? _customizerWindow;
    private WebDrawerWindow? _webDrawerWindow;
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
        PopoverManager popoverManager,
        IFullscreenDetector fullscreenDetector,
        ISystemLifecycleWatcher lifecycleWatcher,
        GlobalHotkeyManager hotkeyManager,
        IMediaService mediaService,
        IAudioService audioService,
        IBatteryService batteryService,
        INetworkService networkService,
        IPrivacyIndicatorService privacyService,
        IActiveWindowService activeWindowService,
        IClipboardService clipboardService,
        IFileShelfService fileShelfService,
        IBrightnessService brightnessService,
        IMicService micService,
        IBluetoothBatteryService bluetoothBatteryService,
        IPowerActionService powerActionService,
        ISystemInfoService systemInfoService,
        IControlCenterService controlCenterService,
        IAudioEffectsService audioEffectsService,
        ILyricsService lyricsService,
        IWallpaperAccentService wallpaperAccentService,
        IFontLibraryService fontLibraryService,
        IAudioSpectrumProvider audioSpectrumProvider,
        IScreenCaptureProvider screenCaptureProvider,
        IHardwareSensorProvider hardwareSensorProvider,
        IFileConversionProvider fileConversionProvider,
        ISystemStatsService statsService,
        IWeatherService weatherService,
        ITaskStoreService taskStoreService,
        INotesService notesService,
        IAiAgentStatusService aiAgentStatusService,
        ILocalServerService localServerService,
        ICaptureController captureController,
        INotificationInboxService notificationInboxService,
        IWebDrawerService webDrawerService,
        IAppLauncherService appLauncherService,
        IPluginLoader pluginLoader,
        Application application)
    {
        _logger = logger;
        _configService = configService;
        _themeProvider = themeProvider;
        _alertQueue = alertQueue;
        _trayIconService = trayIconService;
        _appBarCleanupGuard = appBarCleanupGuard;
        _overlayManager = overlayManager;
        _popoverManager = popoverManager;
        _fullscreenDetector = fullscreenDetector;
        _lifecycleWatcher = lifecycleWatcher;
        _hotkeyManager = hotkeyManager;
        _mediaService = mediaService;
        _audioService = audioService;
        _batteryService = batteryService;
        _networkService = networkService;
        _privacyService = privacyService;
        _activeWindowService = activeWindowService;
        _clipboardService = clipboardService;
        _fileShelfService = fileShelfService;
        _brightnessService = brightnessService;
        _micService = micService;
        _bluetoothBatteryService = bluetoothBatteryService;
        _powerActionService = powerActionService;
        _systemInfoService = systemInfoService;
        _controlCenterService = controlCenterService;
        _audioEffectsService = audioEffectsService;
        _lyricsService = lyricsService;
        _wallpaperAccentService = wallpaperAccentService;
        _fontLibraryService = fontLibraryService;
        _audioSpectrumProvider = audioSpectrumProvider;
        _screenCaptureProvider = screenCaptureProvider;
        _hardwareSensorProvider = hardwareSensorProvider;
        _fileConversionProvider = fileConversionProvider;
        _statsService = statsService;
        _weatherService = weatherService;
        _taskStoreService = taskStoreService;
        _notesService = notesService;
        _aiAgentStatusService = aiAgentStatusService;
        _localServerService = localServerService;
        _captureController = captureController;
        _notificationInboxService = notificationInboxService;
        _webDrawerService = webDrawerService;
        _appLauncherService = appLauncherService;
        _pluginLoader = pluginLoader;
        _application = application;

        _snapshotPopover = new SystemSnapshotPopoverContent(
            GetDebugRuntimeMetrics,
            CopySnapshotToClipboard,
            OpenLogFile,
            TrimGc);
    }

    public async Task StartAsync()
    {
        _logger.LogInformation("Runic host starting.");

        _themeProvider.ApplySystemTheme(isDarkMode: true, isHighContrast: SystemParameters.HighContrast);

        _trayIconService.CustomizeRequested += OnCustomizeRequested;
        _trayIconService.TogglePauseRequested += OnTogglePauseRequested;
        _trayIconService.SwitchAnchorModeRequested += OnSwitchAnchorModeRequested;
        _trayIconService.TriggerTestAlertRequested += OnTriggerTestAlertRequested;
        _trayIconService.TestPopoverRequested += OnTestPopoverRequested;
        _trayIconService.ReloadConfigRequested += OnReloadConfigRequested;
        _trayIconService.OpenConfigFolderRequested += OnOpenConfigFolderRequested;
        _trayIconService.OpenPluginsFolderRequested += OnOpenPluginsFolderRequested;
        _trayIconService.ExitRequested += OnExitRequested;
        _trayIconService.Initialize("Runic");

        _lifecycleWatcher.PowerStateChanged += OnPowerStateChanged;
        _lifecycleWatcher.EnvironmentChanged += OnEnvironmentChanged;
        _lifecycleWatcher.WallpaperChanged += OnWallpaperChanged;
        _lifecycleWatcher.Start();

        _wallpaperAccentService.Changed += OnWallpaperAccentChanged;
        _wallpaperAccentService.Start();

        _mediaService.Changed += OnMediaChanged;
        _audioService.Changed += OnAudioChanged;
        _batteryService.Changed += OnBatteryChanged;
        _networkService.Changed += OnNetworkChanged;
        _privacyService.Changed += OnPrivacyChanged;
        _clipboardService.Changed += OnClipboardChanged;
        _fileShelfService.Changed += OnFileShelfChanged;
        _brightnessService.Changed += OnBrightnessChanged;
        _micService.Changed += OnMicChanged;
        _micService.HotkeyToggled += OnMicHotkeyToggled;
        _bluetoothBatteryService.Changed += OnBluetoothBatteryChanged;
        _bluetoothBatteryService.DeviceAlert += OnBluetoothDeviceAlert;
        _controlCenterService.Changed += OnControlCenterChanged;
        _audioEffectsService.Changed += OnAudioEffectsChanged;

        _alertQueue.ActiveAlertChanged += OnActiveAlertChangedForInbox;
        _weatherService.Changed += OnWeatherChanged;
        _taskStoreService.Changed += OnTasksChanged;
        _taskStoreService.ReminderDue += OnTaskReminderDue;
        _notesService.Changed += OnNotesChanged;
        _hotkeyManager.HotkeyPressed += OnGlobalHotkeyPressed;
        _aiAgentStatusService.Changed += OnAiAgentStatusChanged;
        _localServerService.Changed += OnLocalServersChanged;
        _notificationInboxService.Changed += OnInboxChanged;
        _notificationInboxService.SnoozeExpired += OnInboxSnoozeExpired;
        _statsService.Changed += OnStatsChanged;
        _webDrawerService.Changed += OnWebDrawerBookmarksChanged;
        _webDrawerService.DrawerOpenRequested += OnWebDrawerOpenRequested;
        if (_webDrawerService is Platform.Win32.Services.Win32WebDrawerService win32WebDrawer)
        {
            win32WebDrawer.SetTintExtractor(Rendering.Painting.WallpaperAccentExtractor.ExtractFromBytes);
        }
        _appLauncherService.ActivePresetChanged += OnLauncherPresetChanged;

        _batteryService.Start();
        _networkService.Start();
        _audioService.Start();
        _mediaService.Start();
        _privacyService.Start();
        _brightnessService.Start();
        _micService.Start();
        _bluetoothBatteryService.Start();
        _ = _systemInfoService.Sample();

        _overlayManager.DebugModuleClicked += OnDebugModuleClicked;
        _overlayManager.PopoverModuleRequested += OnPopoverModuleRequested;
        _overlayManager.MediaPopoverInvalidateRequested += OnMediaPopoverInvalidateRequested;
        _overlayManager.SystemPopoverInvalidateRequested += OnSystemPopoverInvalidateRequested;
        _overlayManager.FileShelfPopoverInvalidateRequested += OnFileShelfPopoverInvalidateRequested;
        _overlayManager.ClockPopoverInvalidateRequested += OnClockPopoverInvalidateRequested;
        _overlayManager.ClipboardPopoverInvalidateRequested += OnClipboardPopoverInvalidateRequested;
        _overlayManager.PopoverRelayoutRequested += OnPopoverRelayoutRequested;
        _overlayManager.ClockPreferencesChanged += OnClockPreferencesChanged;
        _overlayManager.WorldClocksChanged += OnWorldClocksChanged;
        _overlayManager.RequestCloseActivePopover += OnRequestCloseActivePopover;
        _overlayManager.IsPopoverPinnedProvider = () => _popoverManager.IsPinned;
        _overlayManager.PopoverPinRequested += OnPopoverPinRequested;
        _overlayManager.WebDrawerBookmarksPersisted += OnWebDrawerBookmarksPersisted;
        _overlayManager.CopyTextRequested += OnCopyTextRequested;
        _overlayManager.OpenUrlRequested += OnOpenUrlRequested;
        _overlayManager.FileShelfOpenRequested += OnFileShelfOpenRequested;
        _overlayManager.FileShelfRevealRequested += OnFileShelfRevealRequested;
        _overlayManager.FileShelfAddFileRequested += OnFileShelfAddFileRequested;
        _overlayManager.FileShelfAddFolderRequested += OnFileShelfAddFolderRequested;
        _overlayManager.BeginTextDragRequested += OnBeginTextDragRequested;
        _overlayManager.BeginFileDragRequested += OnBeginFileDragRequested;
        _overlayManager.FileShelfPeekRequested += OnFileShelfPeekRequested;
        _overlayManager.FileShelfPeekDismissRequested += OnFileShelfPeekDismissRequested;
        _overlayManager.FilesDropped += OnFilesDropped;
        _popoverManager.FilesDropped += OnFilesDropped;
        _popoverManager.PinnedWindowsChanged += OnPinnedWindowsChanged;
        _popoverManager.ActivePopoverChanged += OnActivePopoverChanged;
        _fullscreenDetector.FullscreenChanged += OnFullscreenChanged;
        _fullscreenDetector.ForegroundActivityDetected += OnForegroundActivityDetected;

        ConfigSnapshotSummary summary = await _configService.ReloadAsync().ConfigureAwait(true);
        SyncPhase9ServiceSettings();
        _activeWindowService.Start();
        _clipboardService.Start();
        _statsService.Start();
        _weatherService.Start();
        _taskStoreService.Start();
        _notesService.Start();
        _aiAgentStatusService.Start();
        _hotkeyManager.Start();
        _notificationInboxService.Start();
        _configService.Changed += OnConfigChanged;
        _configService.StartWatching();

        IReadOnlyList<PluginInfo> discovered = await _pluginLoader.ScanAndLoadAsync().ConfigureAwait(true);
        _pluginLoader.PluginsChanged += OnPluginsChanged;

        _logger.LogInformation(
            "Configuration loaded and watching {Path} (AnchorMode={AnchorMode}, MonitorTarget={MonitorTarget}, HideInFullscreen={HideInFullscreen}, Valid={IsValid}, Plugins={PluginCount}).",
            summary.ConfigFilePath,
            summary.AnchorMode,
            summary.MonitorTarget,
            summary.HideInFullscreen,
            summary.IsValid,
            discovered.Count);

        _trayIconService.SetAnchorMode(summary.AnchorMode);
        _overlayManager.SetPowerState(_lifecycleWatcher.PowerState);
        _overlayManager.Start();

        _fullscreenDetector.Start();
        _logger.LogInformation(
            "OS hooks, shared OS services, module host, and popover host started (BatterySaver={BatterySaver}).",
            _lifecycleWatcher.PowerState.IsBatterySaverActive);
    }

    private void OnMediaChanged(object? sender, MediaSnapshot snapshot) =>
        InvalidatePopoverIfOpen(SnapshotPopoverOwnerId, MediaPopoverOwnerId);

    private void OnAudioChanged(object? sender, AudioSnapshot snapshot) =>
        InvalidatePopoverIfOpen(SnapshotPopoverOwnerId, SystemPopoverOwnerId, SystemStatusModule.VolumePopoverId);

    private void OnBatteryChanged(object? sender, BatterySnapshot snapshot) =>
        InvalidatePopoverIfOpen(SnapshotPopoverOwnerId, SystemPopoverOwnerId, SystemStatusModule.BatteryPopoverId);

    private void OnNetworkChanged(object? sender, NetworkSnapshot snapshot) =>
        InvalidatePopoverIfOpen(SnapshotPopoverOwnerId, SystemPopoverOwnerId);

    private void OnPrivacyChanged(object? sender, PrivacySnapshot snapshot) =>
        InvalidatePopoverIfOpen(SnapshotPopoverOwnerId, SystemPopoverOwnerId);

    private void OnClipboardChanged(object? sender, IReadOnlyList<ClipboardEntry> entries) =>
        InvalidatePopoverIfOpen(ClipboardModule.PopoverId);

    private void OnFileShelfChanged(object? sender, IReadOnlyList<FileShelfItem> items) =>
        InvalidatePopoverIfOpen(FileShelfModule.PopoverId, FileShelfModule.PeekPopoverId);

    private void OnBrightnessChanged(object? sender, BrightnessSnapshot snapshot) =>
        InvalidatePopoverIfOpen(SystemPopoverOwnerId);

    private void OnMicChanged(object? sender, MicSnapshot snapshot) =>
        InvalidatePopoverIfOpen(SystemPopoverOwnerId, SystemStatusModule.VolumePopoverId, MediaPopoverOwnerId);

    private void OnBluetoothBatteryChanged(object? sender, BluetoothBatterySnapshot snapshot) =>
        InvalidatePopoverIfOpen(SystemPopoverOwnerId);

    private void OnControlCenterChanged(object? sender, ControlCenterSnapshot snapshot) =>
        InvalidatePopoverIfOpen(SystemPopoverOwnerId, SystemStatusModule.BatteryPopoverId);

    private void OnAudioEffectsChanged(object? sender, AudioEffectsSnapshot snapshot) =>
        InvalidatePopoverIfOpen(MediaPopoverOwnerId);

    private void OnWeatherChanged(object? sender, WeatherSnapshot snapshot) =>
        InvalidatePopoverIfOpen(WeatherModule.PopoverId);

    private void OnTasksChanged(object? sender, IReadOnlyList<TaskEntry> tasks) =>
        InvalidatePopoverIfOpen(TasksModule.PopoverId);

    private void OnNotesChanged(object? sender, string content) =>
        InvalidatePopoverIfOpen(NotesModule.PopoverId);

    private void OnStatsChanged(object? sender, SystemStatsSnapshot snapshot) =>
        InvalidatePopoverIfOpen(
            StatsModule.PopoverId,
            CpuModule.PopoverId,
            RamModule.PopoverId,
            GpuModule.PopoverId,
            TrafficModule.PopoverId);

    private void OnWebDrawerBookmarksChanged(object? sender, IReadOnlyList<BookmarkEntry> bookmarks) =>
        InvalidatePopoverIfOpen(WebDrawerModule.PopoverId);

    private void OnPopoverPinRequested(bool pinned) => _popoverManager.SetPinned(pinned);

    private void OnCopyTextRequested(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        _ = _application.Dispatcher.BeginInvoke(() =>
        {
            try
            {
                Clipboard.SetText(text);
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                // Transient clipboard lock by another process.
            }
        });
    }

    private void OnWebDrawerBookmarksPersisted(IReadOnlyList<BookmarkEntry> entries)
    {
        if (_disposed)
        {
            return;
        }

        List<Config.Schema.BookmarkConfig> cfgList = new(entries.Count);
        for (int i = 0; i < entries.Count; i++)
        {
            BookmarkEntry b = entries[i];
            cfgList.Add(new Config.Schema.BookmarkConfig
            {
                Id = b.Id,
                Title = b.Title,
                Url = b.Url,
                Category = b.Category,
                ColorHex = b.ColorHex,
            });
        }

        Config.Schema.RunicConfig current = _configService.Current;
        Config.Schema.RunicConfig next = current with
        {
            Modules = current.Modules with
            {
                Settings = current.Modules.Settings with
                {
                    WebDrawer = current.Modules.Settings.WebDrawer with
                    {
                        Bookmarks = cfgList,
                    },
                },
            },
        };
        _ = PersistClockConfigAsync(next);
    }

    private void OnAiAgentStatusChanged(object? sender, AiAgentStatusSnapshot snapshot) =>
        InvalidatePopoverIfOpen(AiAgentModule.PopoverId);

    private void OnLocalServersChanged(object? sender, IReadOnlyList<LocalServerInfo> servers) =>
        InvalidatePopoverIfOpen(ServersModule.PopoverId);

    private void OnInboxChanged(object? sender, IReadOnlyList<InboxNotification> items) =>
        InvalidatePopoverIfOpen(NotificationsModule.PopoverId);

    private void OnLauncherPresetChanged(object? sender, string presetId) =>
        InvalidatePopoverIfOpen(LauncherModule.PopoverId);

    private void OnActiveAlertChangedForInbox(object? sender, AlertItem? activeAlert)
    {
        if (activeAlert is null || _disposed)
        {
            return;
        }

        _notificationInboxService.Add(
            activeAlert.Title,
            activeAlert.Subtitle,
            activeAlert.Priority,
            string.IsNullOrWhiteSpace(activeAlert.SourceId) ? "Runic" : activeAlert.SourceId);
    }

    private void OnTaskReminderDue(TaskEntry task)
    {
        if (_disposed)
        {
            return;
        }

        if (_configService.Current.Modules.Settings.Tasks.NotifyDueReminders)
        {
            _ = _alertQueue.Enqueue(new AlertItem(
                Guid.NewGuid(),
                SourceId: "runic.tasks",
                Title: "Task Reminder",
                Subtitle: task.Title,
                Priority: AlertPriority.High,
                EnqueuedAt: DateTimeOffset.UtcNow,
                Duration: TimeSpan.FromSeconds(5),
                ReplaceKey: $"runic.task.{task.Id:N}"));
        }

        InvalidatePopoverIfOpen(TasksModule.PopoverId);
    }

    private void OnInboxSnoozeExpired(InboxNotification item)
    {
        if (_disposed)
        {
            return;
        }

        _ = _alertQueue.Enqueue(new AlertItem(
            Guid.NewGuid(),
            SourceId: item.Source,
            Title: item.Title,
            Subtitle: item.Subtitle,
            Priority: item.Priority,
            EnqueuedAt: DateTimeOffset.UtcNow,
            Duration: TimeSpan.FromSeconds(5),
            ReplaceKey: $"runic.inbox.{item.Id:N}"));
    }

    private void OnGlobalHotkeyPressed(string moduleId)
    {
        if (_disposed)
        {
            return;
        }

        _ = _application.Dispatcher.BeginInvoke(() =>
        {
            if (_disposed)
            {
                return;
            }

            if (string.Equals(moduleId, "runic.capture", StringComparison.OrdinalIgnoreCase))
            {
                if (_overlayManager.TryGetModuleForHotkey(moduleId, out IPopoverModule? captureMod, out MonitorSnapshot capMon, out RectI capAnchor)
                    && captureMod is not null)
                {
                    OnPopoverModuleRequested(captureMod, capMon, capAnchor);
                }
                else
                {
                    _ = _captureController.TriggerScreenshot(out _);
                }

                return;
            }

            if (_overlayManager.TryGetModuleForHotkey(moduleId, out IPopoverModule? mod, out MonitorSnapshot monitor, out RectI anchorRect)
                && mod is not null)
            {
                OnPopoverModuleRequested(mod, monitor, anchorRect);
            }
        });
    }

    private void OnWebDrawerOpenRequested(string? initialUrl)
    {
        if (_disposed)
        {
            return;
        }

        _ = _application.Dispatcher.BeginInvoke(() =>
        {
            if (_disposed)
            {
                return;
            }

            if (_webDrawerWindow is not null)
            {
                _webDrawerWindow.SetUrl(initialUrl);
                if (_webDrawerWindow.WindowState == WindowState.Minimized)
                {
                    _webDrawerWindow.WindowState = WindowState.Normal;
                }

                _ = _webDrawerWindow.Activate();
                return;
            }

            WebDrawerWindow drawer = new(_webDrawerService, _themeProvider, initialUrl);
            drawer.Closed += OnWebDrawerClosed;
            _webDrawerWindow = drawer;
            drawer.Show();
            _logger.LogInformation("Runic Web Drawer opened lazily.");
        });
    }

    private void OnWebDrawerClosed(object? sender, EventArgs e)
    {
        if (sender is WebDrawerWindow drawer)
        {
            drawer.Closed -= OnWebDrawerClosed;
        }

        _webDrawerWindow = null;
        ScheduleLowPriorityReclaim();
        _logger.LogInformation("Runic Web Drawer closed and references released.");
    }

    private void OnMicHotkeyToggled(bool isMuted)
    {
        AlertItem alert = new(
            Guid.NewGuid(),
            SourceId: "runic.mic",
            Title: isMuted ? "Mic Muted" : "Mic Live",
            Subtitle: _configService.Current.Modules.Settings.System.MicMuteHotkey,
            Priority: AlertPriority.High,
            EnqueuedAt: DateTimeOffset.UtcNow,
            Duration: TimeSpan.FromSeconds(2),
            ReplaceKey: "runic.mic.mute");
        _ = _alertQueue.Enqueue(alert);
    }

    private void OnBluetoothDeviceAlert(BluetoothBatteryDevice device, string message)
    {
        AlertItem alert = new(
            Guid.NewGuid(),
            SourceId: "runic.bluetooth",
            Title: device.Name,
            Subtitle: message,
            Priority: device.BatteryPercent <= _bluetoothBatteryService.LowBatteryThresholdPercent ? AlertPriority.High : AlertPriority.Low,
            EnqueuedAt: DateTimeOffset.UtcNow,
            Duration: TimeSpan.FromSeconds(4),
            ReplaceKey: $"runic.bt.{device.Id}");
        _ = _alertQueue.Enqueue(alert);
    }

    private void OnMediaPopoverInvalidateRequested() =>
        InvalidatePopoverIfOpen(MediaPopoverOwnerId);

    private void OnSystemPopoverInvalidateRequested() =>
        InvalidatePopoverIfOpen(SystemPopoverOwnerId, SystemStatusModule.VolumePopoverId, SystemStatusModule.BatteryPopoverId);

    private void OnFileShelfPopoverInvalidateRequested() =>
        InvalidatePopoverIfOpen(FileShelfModule.PopoverId);

    private void OnClockPopoverInvalidateRequested() =>
        InvalidatePopoverIfOpen(ClockModule.PopoverId);

    private void OnClipboardPopoverInvalidateRequested() =>
        InvalidatePopoverIfOpen(ClipboardModule.PopoverId);

    private void OnOpenUrlRequested(string rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl)
            || !Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out Uri? uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            _logger.LogWarning("Ignored OpenUrl request for non-http(s) URL: {Url}", rawUrl);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri)
            {
                UseShellExecute = true,
            });
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            _logger.LogError(ex, "Failed to open URL in browser: {Url}", uri.AbsoluteUri);
        }
    }

    private void OnPopoverRelayoutRequested() =>
        _popoverManager.RefreshLayout();

    private void OnClockPreferencesChanged(bool showSeconds, bool use24Hour, bool showDate)
    {
        if (_disposed)
        {
            return;
        }

        Config.Schema.RunicConfig current = _configService.Current;
        Config.Schema.RunicConfig next = current with
        {
            Modules = current.Modules with
            {
                Settings = current.Modules.Settings with
                {
                    Clock = current.Modules.Settings.Clock with
                    {
                        ShowSeconds = showSeconds,
                        Use24Hour = use24Hour,
                        ShowDate = showDate,
                    },
                },
            },
        };
        _ = PersistClockConfigAsync(next);
    }

    private void OnWorldClocksChanged(IReadOnlyList<(string Label, string TimeZoneId)> clocks)
    {
        if (_disposed)
        {
            return;
        }

        List<Config.Schema.WorldClockPinConfig> pins = new(clocks.Count);
        for (int i = 0; i < clocks.Count; i++)
        {
            pins.Add(new Config.Schema.WorldClockPinConfig { Label = clocks[i].Label, TimeZoneId = clocks[i].TimeZoneId });
        }

        Config.Schema.RunicConfig current = _configService.Current;
        Config.Schema.RunicConfig next = current with
        {
            Modules = current.Modules with
            {
                Settings = current.Modules.Settings with
                {
                    Clock = current.Modules.Settings.Clock with
                    {
                        WorldClocks = pins,
                    },
                },
            },
        };
        _ = PersistClockConfigAsync(next);
    }

    private async Task PersistClockConfigAsync(Config.Schema.RunicConfig next)
    {
        try
        {
            _ = await _configService.SaveAsync(next).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _logger.LogWarning(ex, "Failed to persist runic.clock update to config.json.");
        }
    }

    private DebugRuntimeMetrics GetDebugRuntimeMetrics()
    {
        MonitorSnapshot monitor = _overlayManager.GetPrimaryMonitorSnapshot();
        double wsMb = 0d;
        int threads = 0;
        TimeSpan uptime = TimeSpan.Zero;

        try
        {
            using Process proc = Process.GetCurrentProcess();
            wsMb = proc.WorkingSet64 / (1024d * 1024d);
            threads = proc.Threads.Count;
            uptime = DateTime.UtcNow - proc.StartTime.ToUniversalTime();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            wsMb = Environment.WorkingSet / (1024d * 1024d);
        }

        double gcMb = GC.GetTotalMemory(forceFullCollection: false) / (1024d * 1024d);
        float fps = _overlayManager.CurrentFps;
        bool animating = _overlayManager.SchedulerState == Runic.Rendering.Scheduler.RenderSchedulerState.Animating || fps >= 0.5f;
        string backend = _configService.Current.Rendering.Backend.ToString();

        return new DebugRuntimeMetrics(
            wsMb,
            gcMb,
            fps,
            animating,
            monitor.DpiScale,
            monitor.RefreshRateHz,
            monitor.MonitorBounds.Width,
            monitor.MonitorBounds.Height,
            uptime,
            threads,
            backend);
    }

    private void CopySnapshotToClipboard(string summary)
    {
        _ = _application.Dispatcher.BeginInvoke(() =>
        {
            try
            {
                System.Windows.Clipboard.SetText(summary);
            }
            catch (COMException)
            {
                // Ignore transient clipboard contention.
            }
        });
    }

    private void OpenLogFile()
    {
        string logPath = Path.Combine(_configService.ConfigDirectoryPath, "logs", "runic.log");
        try
        {
            string target = File.Exists(logPath)
                ? logPath
                : (Directory.Exists(Path.GetDirectoryName(logPath)) ? Path.GetDirectoryName(logPath)! : _configService.ConfigDirectoryPath);
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            _logger.LogWarning(ex, "Failed to open log path: {Path}", logPath);
        }
    }

    private static void TrimGc() => GC.Collect(1, GCCollectionMode.Optimized);

    private void OnFileShelfPeekRequested(MonitorSnapshot monitor, RectI anchor, IPopoverContent content)
    {
        if (_disposed || _popoverManager.IsOpen)
        {
            return;
        }

        _popoverManager.Open(new PopoverOpenRequest(
            FileShelfModule.PeekPopoverId,
            anchor,
            monitor,
            content,
            RequestTemporaryFocus: false));
    }

    private void OnFileShelfPeekDismissRequested()
    {
        if (!_disposed && string.Equals(_popoverManager.ActiveOwnerId, FileShelfModule.PeekPopoverId, StringComparison.Ordinal))
        {
            _popoverManager.Close(FileShelfModule.PeekPopoverId);
        }
    }

    private void OnBeginTextDragRequested(string text)
    {
        if (_disposed || string.IsNullOrEmpty(text))
        {
            return;
        }

        _ = _application.Dispatcher.BeginInvoke(() =>
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                DataObject data = new(DataFormats.UnicodeText, text);
                _ = DragDrop.DoDragDrop(new Border(), data, DragDropEffects.Copy);
            }
            catch (COMException)
            {
                // Ignore cancelled or rejected OLE drag-drop targets.
            }
            catch (InvalidOperationException)
            {
                // Ignore drag-drop errors during shutdown.
            }
        });
    }

    private void OnBeginFileDragRequested(string[] paths)
    {
        if (_disposed || paths is null || paths.Length == 0)
        {
            return;
        }

        _ = _application.Dispatcher.BeginInvoke(() =>
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                DataObject data = new(DataFormats.FileDrop, paths);
                _ = DragDrop.DoDragDrop(new Border(), data, DragDropEffects.Copy);
            }
            catch (COMException)
            {
                // Ignore cancelled or rejected OLE drag-drop targets.
            }
            catch (InvalidOperationException)
            {
                // Ignore drag-drop errors during shutdown.
            }
        });
    }

    private void OnRequestCloseActivePopover() =>
        _popoverManager.Close();

    private void OnFilesDropped(IReadOnlyList<string> paths)
    {
        int added = _fileShelfService.AddPaths(paths);
        if (added > 0)
        {
            _logger.LogInformation("Added {Count} path(s) to File Shelf via WM_DROPFILES.", added);
        }
    }

    private void OnFileShelfOpenRequested(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath) || (!File.Exists(fullPath) && !Directory.Exists(fullPath)))
        {
            _logger.LogWarning("Ignored File Shelf Open request for missing path: {Path}", fullPath);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(fullPath)
            {
                UseShellExecute = true,
            });
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            _logger.LogError(ex, "Failed to open File Shelf item: {Path}", fullPath);
        }
    }

    private void OnFileShelfRevealRequested(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath)
            || fullPath.Contains('"', StringComparison.Ordinal)
            || (!File.Exists(fullPath) && !Directory.Exists(fullPath)))
        {
            _logger.LogWarning("Ignored File Shelf Reveal request for invalid or missing path: {Path}", fullPath);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{fullPath}\"",
                UseShellExecute = false,
            });
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            _logger.LogError(ex, "Failed to reveal File Shelf item in Explorer: {Path}", fullPath);
        }
    }

    private void OnFileShelfAddFileRequested()
    {
        _ = _application.Dispatcher.BeginInvoke(() =>
        {
            if (_disposed)
            {
                return;
            }

            OpenFileDialog dialog = new()
            {
                Title = "Add files to Runic File Shelf",
                Multiselect = true,
                CheckFileExists = true,
            };

            if (dialog.ShowDialog() == true && dialog.FileNames.Length > 0)
            {
                int added = _fileShelfService.AddPaths(dialog.FileNames);
                _logger.LogInformation("Added {Count} file(s) to File Shelf via file dialog.", added);
            }
        });
    }

    private void OnFileShelfAddFolderRequested()
    {
        _ = _application.Dispatcher.BeginInvoke(() =>
        {
            if (_disposed)
            {
                return;
            }

            OpenFolderDialog dialog = new()
            {
                Title = "Add folder to Runic File Shelf",
                Multiselect = true,
            };

            if (dialog.ShowDialog() == true && dialog.FolderNames.Length > 0)
            {
                int added = _fileShelfService.AddPaths(dialog.FolderNames);
                _logger.LogInformation("Added {Count} folder(s) to File Shelf via folder dialog.", added);
            }
        });
    }

    private void SyncPhase9ServiceSettings()
    {
        Config.Schema.RunicConfig cfg = _configService.Current;
        _clipboardService.MaxItems = cfg.Modules.Settings.Clipboard.MaxItems;
        _clipboardService.PersistToDisk = cfg.Modules.Settings.Clipboard.PersistToDisk;
        _clipboardService.CaptureImages = cfg.Modules.Settings.Clipboard.CaptureImages;
        _clipboardService.CaptureFiles = cfg.Modules.Settings.Clipboard.CaptureFiles;
        _clipboardService.MaxImageEntries = cfg.Modules.Settings.Clipboard.MaxImageEntries;
        _clipboardService.MaxImageBytes = cfg.Modules.Settings.Clipboard.MaxImageBytes;

        if (_fileShelfService is FileShelfService shelf)
        {
            shelf.MaxItems = cfg.Modules.Settings.FileShelf.MaxItems;
        }

        _bluetoothBatteryService.LowBatteryThresholdPercent = cfg.Modules.Settings.System.LowBatteryAlertPercent;
        _micService.ConfigureHotkey(cfg.Modules.Settings.System.MicMuteHotkey);

        if (Enum.TryParse(cfg.Modules.Settings.Media.AudioEffectPreset, ignoreCase: true, out AudioEffectPreset preset))
        {
            _audioEffectsService.SetPreset(preset);
        }

        bool globallySuspended = _isPaused
            || _lifecycleWatcher.PowerState.IsSessionLocked
            || _lifecycleWatcher.PowerState.IsSystemSuspended
            || (cfg.General.PauseOnBatterySaver && _lifecycleWatcher.PowerState.IsBatterySaverActive);

        _statsService.SampleIntervalMs = cfg.Modules.Settings.Stats.SampleIntervalMs;
        SyncStatsDemand(cfg, globallySuspended);

        Config.Schema.WeatherSettings weather = cfg.Modules.Settings.Weather;
        _weatherService.Configure(weather.LocationName, weather.Latitude, weather.Longitude, weather.UseCelsius, weather.RefreshMinutes);
        _weatherService.SetSuspended(globallySuspended || !IsModuleActive(cfg, WeatherModule.ModuleId));

        _notesService.MaxLength = cfg.Modules.Settings.Notes.MaxLength;

        _aiAgentStatusService.AutoDetectEnabled = cfg.Modules.Settings.AiAgent.AutoDetect;
        _aiAgentStatusService.ConfigurePath(cfg.Modules.Settings.AiAgent.StatusFilePath);
        _localServerService.ConfigurePorts(cfg.Modules.Settings.Servers.PortsCsv);
        _captureController.ConfigureHotkey(cfg.Modules.Settings.Capture.RecordHotkey);
        Dictionary<string, string> globalHotkeys = new(StringComparer.OrdinalIgnoreCase);
        AddIfSet(globalHotkeys, "runic.clipboard", cfg.Modules.Settings.Clipboard.Hotkey);
        AddIfSet(globalHotkeys, "runic.fileshelf", cfg.Modules.Settings.FileShelf.Hotkey);
        AddIfSet(globalHotkeys, "runic.timer", cfg.Modules.Settings.Timer.Hotkey);
        AddIfSet(globalHotkeys, "runic.notes", cfg.Modules.Settings.Notes.Hotkey);
        AddIfSet(globalHotkeys, "runic.launcher", cfg.Modules.Settings.Launcher.Hotkey);
        AddIfSet(globalHotkeys, "runic.capture", cfg.Modules.Settings.Capture.RecordHotkey);
        _hotkeyManager.ConfigureBindings(globalHotkeys);

        _notificationInboxService.MaxItems = cfg.Modules.Settings.Notifications.MaxItems;
        _notificationInboxService.SetSuspended(globallySuspended);

        IReadOnlyList<Config.Schema.BookmarkConfig> cfgBookmarks = cfg.Modules.Settings.WebDrawer.Bookmarks;
        List<BookmarkEntry> bookmarks = new(cfgBookmarks.Count);
        for (int i = 0; i < cfgBookmarks.Count; i++)
        {
            Config.Schema.BookmarkConfig b = cfgBookmarks[i];
            bookmarks.Add(new BookmarkEntry(b.Id, b.Title, b.Url, b.Category, b.ColorHex));
        }

        _webDrawerService.Configure(bookmarks);

        IReadOnlyList<Config.Schema.LauncherPresetConfig> cfgPresets = cfg.Modules.Settings.Launcher.Presets;
        List<LauncherPreset> launcherPresets = new(cfgPresets.Count);
        for (int i = 0; i < cfgPresets.Count; i++)
        {
            Config.Schema.LauncherPresetConfig p = cfgPresets[i];
            List<LauncherEntry> entries = new(p.Entries.Count);
            for (int j = 0; j < p.Entries.Count; j++)
            {
                Config.Schema.LauncherEntryConfig e = p.Entries[j];
                entries.Add(new LauncherEntry(e.Id, e.Label, e.Target, e.Kind));
            }

            launcherPresets.Add(new LauncherPreset(p.Id, p.Name, entries));
        }

        _appLauncherService.Configure(launcherPresets, cfg.Modules.Settings.Launcher.ActivePresetId);
    }

    private void SyncStatsDemand(Config.Schema.RunicConfig cfg, bool globallySuspended)
    {
        bool statsOpen = _popoverManager.IsOwnerOpenOrPinned(StatsModule.PopoverId);
        bool cpuOpen = _popoverManager.IsOwnerOpenOrPinned(CpuModule.PopoverId);
        bool ramOpen = _popoverManager.IsOwnerOpenOrPinned(RamModule.PopoverId);
        bool gpuOpen = _popoverManager.IsOwnerOpenOrPinned(GpuModule.PopoverId);
        bool trafficOpen = _popoverManager.IsOwnerOpenOrPinned(TrafficModule.PopoverId);

        bool sampleCpuRam = IsModuleActive(cfg, StatsModule.ModuleId)
            || IsModuleActive(cfg, CpuModule.ModuleId)
            || IsModuleActive(cfg, RamModule.ModuleId)
            || statsOpen || cpuOpen || ramOpen;
        bool sampleGpu = IsModuleActive(cfg, StatsModule.ModuleId)
            || IsModuleActive(cfg, GpuModule.ModuleId)
            || statsOpen || gpuOpen;
        bool sampleNetwork = IsModuleActive(cfg, StatsModule.ModuleId)
            || IsModuleActive(cfg, TrafficModule.ModuleId)
            || statsOpen || trafficOpen;
        bool sampleDisk = IsModuleActive(cfg, StatsModule.ModuleId)
            || statsOpen;

        bool anyTelemetryNeeded = sampleCpuRam || sampleGpu || sampleNetwork || sampleDisk;
        if (_statsService is Win32SystemStatsService win32Stats)
        {
            win32Stats.SetSamplingDemand(sampleCpuRam, sampleGpu, sampleNetwork, sampleDisk);
        }

        _statsService.SetSuspended(globallySuspended || !anyTelemetryNeeded);
    }

    private void ScheduleLowPriorityReclaim()
    {
        _ = _application.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () =>
        {
            if (!_disposed && _customizerWindow is null && _webDrawerWindow is null)
            {
                GC.Collect(1, GCCollectionMode.Optimized, blocking: false);
            }
        });
    }

    private static bool IsModuleActive(Config.Schema.RunicConfig cfg, string moduleId)
    {
        Config.Schema.LayoutConfig layout = cfg.Layout;
        if (layout.Left.Count > 0 || layout.Center.Count > 0 || layout.Right.Count > 0)
        {
            return ContainsIgnoreCase(layout.Left, moduleId)
                || ContainsIgnoreCase(layout.Center, moduleId)
                || ContainsIgnoreCase(layout.Right, moduleId);
        }

        return ContainsIgnoreCase(cfg.Modules.Enabled, moduleId);
    }

    private static bool ContainsIgnoreCase(IReadOnlyList<string> list, string value)
    {
        for (int i = 0; i < list.Count; i++)
        {
            if (string.Equals(list[i], value, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static void AddIfSet(Dictionary<string, string> map, string id, string? gesture)
    {
        if (!string.IsNullOrWhiteSpace(gesture))
        {
            map[id] = gesture.Trim();
        }
    }

    private void InvalidatePopoverIfOpen(params string[] ownerIds)
    {
        if (_disposed || ownerIds.Length == 0)
        {
            return;
        }

        _popoverManager.InvalidateOwners(ownerIds);
    }

    private void OnPopoverModuleRequested(IPopoverModule module, MonitorSnapshot monitor, RectI anchorScreenRect)
    {
        if (_popoverManager.IsOpen && string.Equals(_popoverManager.ActiveOwnerId, module.PopoverOwnerId, StringComparison.Ordinal))
        {
            _popoverManager.Close(module.PopoverOwnerId);
            return;
        }

        _popoverManager.Open(new PopoverOpenRequest(
            module.PopoverOwnerId,
            anchorScreenRect,
            monitor,
            module.CreatePopoverContent(),
            RequestTemporaryFocus: false));
    }

    private void OnDebugModuleClicked(MonitorSnapshot monitor, RectI anchorScreenRect)
    {
        _popoverManager.Toggle(new PopoverOpenRequest(
            SnapshotPopoverOwnerId,
            anchorScreenRect,
            monitor,
            _snapshotPopover,
            RequestTemporaryFocus: false));
    }

    private void OnTestPopoverRequested()
    {
        (MonitorSnapshot monitor, RectI anchorRect) = _overlayManager.GetPrimaryAnchor();
        _popoverManager.Toggle(new PopoverOpenRequest(
            SnapshotPopoverOwnerId,
            anchorRect,
            monitor,
            _snapshotPopover,
            RequestTemporaryFocus: false));
    }

    private void OnFullscreenChanged(object? sender, FullscreenState state)
    {
        _logger.LogInformation(
            "Fullscreen state changed: IsFullscreen={IsFullscreen}, Reason={Reason}, Monitor={MonitorHandle}, Hwnd={Hwnd}.",
            state.IsFullscreen,
            state.Reason,
            state.MonitorHandle,
            state.ForegroundHwnd);
        if (state.IsFullscreen)
        {
            _popoverManager.Close();
        }

        _overlayManager.SetFullscreenState(state);
    }

    private void OnForegroundActivityDetected()
    {
        if (_disposed)
        {
            return;
        }

        _overlayManager.AssertTopmostIfVisible();
    }

    private void OnPowerStateChanged(object? sender, SystemPowerState state)
    {
        _logger.LogInformation(
            "System power/session state changed: Locked={Locked}, Suspended={Suspended}, BatterySaver={BatterySaver}.",
            state.IsSessionLocked,
            state.IsSystemSuspended,
            state.IsBatterySaverActive);
        if (state.IsSessionLocked || state.IsSystemSuspended)
        {
            _popoverManager.Close();
        }

        Config.Schema.RunicConfig cfg = _configService.Current;
        bool suspended = state.IsSessionLocked
            || state.IsSystemSuspended
            || (cfg.General.PauseOnBatterySaver && state.IsBatterySaverActive);
        _bluetoothBatteryService.SetSuspended(suspended);
        SyncStatsDemand(cfg, suspended || _isPaused);
        _weatherService.SetSuspended(suspended || _isPaused || !IsModuleActive(cfg, WeatherModule.ModuleId));
        _notificationInboxService.SetSuspended(suspended || _isPaused);
        _overlayManager.SetPowerState(state);
    }

    private void OnPinnedWindowsChanged(bool hasPinned)
    {
        _ = hasPinned;
        if (_disposed)
        {
            return;
        }

        Config.Schema.RunicConfig cfg = _configService.Current;
        SystemPowerState state = _lifecycleWatcher.PowerState;
        bool suspended = _isPaused
            || state.IsSessionLocked
            || state.IsSystemSuspended
            || (cfg.General.PauseOnBatterySaver && state.IsBatterySaverActive);
        SyncStatsDemand(cfg, suspended);
    }

    private void OnActivePopoverChanged(object? sender, string? ownerId)
    {
        _ = ownerId;
        if (_disposed)
        {
            return;
        }

        Config.Schema.RunicConfig cfg = _configService.Current;
        SystemPowerState state = _lifecycleWatcher.PowerState;
        bool suspended = _isPaused
            || state.IsSessionLocked
            || state.IsSystemSuspended
            || (cfg.General.PauseOnBatterySaver && state.IsBatterySaverActive);
        SyncStatsDemand(cfg, suspended);
    }

    private void OnEnvironmentChanged(OverlaySystemEventKind kind)
    {
        _overlayManager.ScheduleEnvironmentRefresh(kind);
    }

    private void OnWallpaperChanged()
    {
        _logger.LogInformation("Desktop wallpaper change detected; refreshing adaptive accent colors.");
        _wallpaperAccentService.Refresh();
    }

    private void OnWallpaperAccentChanged(object? sender, WallpaperAccentSnapshot snapshot)
    {
        _logger.LogInformation(
            "Wallpaper accent snapshot (Available={Available}, Path={Path}, Accent={Accent}, SurfaceTint={Tint}, WinAccent={WinAccent}).",
            snapshot.IsAvailable,
            snapshot.WallpaperPath ?? "<none>",
            snapshot.AccentHex ?? "<none>",
            snapshot.SurfaceTintHex ?? "<none>",
            snapshot.WindowsAccentHex ?? "<none>");
        if (_themeProvider is RunicThemeProvider provider)
        {
            provider.ApplyAdaptiveAccent(snapshot.AccentHex, snapshot.SurfaceTintHex, snapshot.WindowsAccentHex);
        }
    }

    private bool _isApplyingConfig;
    private bool _pendingConfigReload;
    private ConfigSnapshotSummary? _pendingConfigSummary;

    private void OnConfigChanged(object? sender, ConfigReloadEventArgs e)
    {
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

            if (_isApplyingConfig)
            {
                _pendingConfigSummary = e.Summary;
                _pendingConfigReload = true;
                return;
            }

            _isApplyingConfig = true;
            try
            {
                ConfigSnapshotSummary summary = e.Summary;
                do
                {
                    _pendingConfigReload = false;
                    ApplyConfigReloadCore(summary);
                    if (_pendingConfigReload && _pendingConfigSummary is not null)
                    {
                        summary = _pendingConfigSummary;
                        _pendingConfigSummary = null;
                    }
                }
                while (_pendingConfigReload && !_disposed);
            }
            finally
            {
                _pendingConfigSummary = null;
                _isApplyingConfig = false;
            }
        });
    }

    private void ApplyConfigReloadCore(ConfigSnapshotSummary summary)
    {
        _logger.LogInformation(
            "Configuration reloaded (AnchorMode={AnchorMode}, MonitorTarget={MonitorTarget}, HideInFullscreen={HideInFullscreen}).",
            summary.AnchorMode,
            summary.MonitorTarget,
            summary.HideInFullscreen);

        try
        {
            SyncPhase9ServiceSettings();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            _logger.LogError(ex, "Stage=RunicHost.SyncPhase9ServiceSettings failed during config reload.");
        }

        try
        {
            _trayIconService.SetAnchorMode(summary.AnchorMode);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            _logger.LogError(ex, "Stage=RunicHost.TrayIcon.SetAnchorMode failed during config reload.");
        }

        try
        {
            _overlayManager.ApplyConfig();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            _logger.LogError(ex, "Stage=RunicHost.OverlayManager.ApplyConfig failed during config reload.");
        }

        try
        {
            _popoverManager.ApplyConfig();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            _logger.LogError(ex, "Stage=RunicHost.PopoverManager.ApplyConfig failed during config reload.");
        }
    }

    public void OpenCustomizer() => OnCustomizeRequested();

    private void OnCustomizeRequested()
    {
        _ = _application.Dispatcher.BeginInvoke(() =>
        {
            if (_disposed)
            {
                return;
            }

            if (_customizerWindow is not null)
            {
                if (_customizerWindow.WindowState == WindowState.Minimized)
                {
                    _customizerWindow.WindowState = WindowState.Normal;
                }

                _ = _customizerWindow.Activate();
                return;
            }

            CustomizerViewModel viewModel = new(
                _configService,
                _themeProvider,
                _pluginLoader,
                _fontLibraryService,
                _wallpaperAccentService,
                _application.Dispatcher,
                _audioSpectrumProvider,
                _screenCaptureProvider,
                _hardwareSensorProvider,
                _fileConversionProvider,
                _hotkeyManager,
                _logger);

            CustomizerWindow window = new(viewModel);
            window.Closed += OnCustomizerClosed;
            _customizerWindow = window;
            window.Show();
            _logger.LogInformation("Runic Customizer opened lazily.");
        });
    }

    private void OnCustomizerClosed(object? sender, EventArgs e)
    {
        if (sender is CustomizerWindow window)
        {
            window.Closed -= OnCustomizerClosed;
        }

        _customizerWindow = null;
        ScheduleLowPriorityReclaim();
        _logger.LogInformation("Runic Customizer closed and references released.");
    }

    private void OnTogglePauseRequested()
    {
        _isPaused = !_isPaused;
        if (_isPaused)
        {
            _popoverManager.Close();
        }

        _trayIconService.SetPaused(_isPaused);
        Config.Schema.RunicConfig cfg = _configService.Current;
        SystemPowerState state = _lifecycleWatcher.PowerState;
        bool powerSuspended = state.IsSessionLocked
            || state.IsSystemSuspended
            || (cfg.General.PauseOnBatterySaver && state.IsBatterySaverActive);
        _bluetoothBatteryService.SetSuspended(_isPaused || powerSuspended);
        SyncStatsDemand(cfg, _isPaused || powerSuspended);
        _weatherService.SetSuspended(_isPaused || powerSuspended || !IsModuleActive(cfg, WeatherModule.ModuleId));
        _notificationInboxService.SetSuspended(_isPaused || powerSuspended);
        _overlayManager.SetPaused(_isPaused);
        _logger.LogInformation("Runic paused state toggled to {IsPaused}.", _isPaused);
    }

    private void OnSwitchAnchorModeRequested()
    {
        _popoverManager.Close();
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
            Subtitle: string.Create(CultureInfo.InvariantCulture, $"#{seq} · 4s"),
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

    private void OnPluginsChanged(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        _ = _application.Dispatcher.BeginInvoke(() =>
        {
            if (!_disposed)
            {
                _overlayManager.ApplyConfig();
            }
        });
    }

    private void OnOpenPluginsFolderRequested()
    {
        try
        {
            Directory.CreateDirectory(_pluginLoader.PluginsDirectoryPath);
            Process.Start(new ProcessStartInfo(_pluginLoader.PluginsDirectoryPath)
            {
                UseShellExecute = true,
            });
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            _logger.LogError(ex, "Failed to open plugins folder: {Path}", _pluginLoader.PluginsDirectoryPath);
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
        _pluginLoader.PluginsChanged -= OnPluginsChanged;
        _overlayManager.DebugModuleClicked -= OnDebugModuleClicked;
        _overlayManager.PopoverModuleRequested -= OnPopoverModuleRequested;
        _overlayManager.MediaPopoverInvalidateRequested -= OnMediaPopoverInvalidateRequested;
        _overlayManager.SystemPopoverInvalidateRequested -= OnSystemPopoverInvalidateRequested;
        _overlayManager.FileShelfPopoverInvalidateRequested -= OnFileShelfPopoverInvalidateRequested;
        _overlayManager.ClockPopoverInvalidateRequested -= OnClockPopoverInvalidateRequested;
        _overlayManager.ClipboardPopoverInvalidateRequested -= OnClipboardPopoverInvalidateRequested;
        _overlayManager.PopoverRelayoutRequested -= OnPopoverRelayoutRequested;
        _overlayManager.ClockPreferencesChanged -= OnClockPreferencesChanged;
        _overlayManager.WorldClocksChanged -= OnWorldClocksChanged;
        _overlayManager.RequestCloseActivePopover -= OnRequestCloseActivePopover;
        _overlayManager.PopoverPinRequested -= OnPopoverPinRequested;
        _overlayManager.WebDrawerBookmarksPersisted -= OnWebDrawerBookmarksPersisted;
        _overlayManager.CopyTextRequested -= OnCopyTextRequested;
        _overlayManager.OpenUrlRequested -= OnOpenUrlRequested;
        _overlayManager.FileShelfOpenRequested -= OnFileShelfOpenRequested;
        _overlayManager.FileShelfRevealRequested -= OnFileShelfRevealRequested;
        _overlayManager.FileShelfAddFileRequested -= OnFileShelfAddFileRequested;
        _overlayManager.FileShelfAddFolderRequested -= OnFileShelfAddFolderRequested;
        _overlayManager.BeginTextDragRequested -= OnBeginTextDragRequested;
        _overlayManager.BeginFileDragRequested -= OnBeginFileDragRequested;
        _overlayManager.FileShelfPeekRequested -= OnFileShelfPeekRequested;
        _overlayManager.FileShelfPeekDismissRequested -= OnFileShelfPeekDismissRequested;
        _overlayManager.FilesDropped -= OnFilesDropped;
        _popoverManager.FilesDropped -= OnFilesDropped;
        _popoverManager.PinnedWindowsChanged -= OnPinnedWindowsChanged;
        _popoverManager.ActivePopoverChanged -= OnActivePopoverChanged;
        _fullscreenDetector.FullscreenChanged -= OnFullscreenChanged;
        _fullscreenDetector.ForegroundActivityDetected -= OnForegroundActivityDetected;
        _lifecycleWatcher.PowerStateChanged -= OnPowerStateChanged;
        _lifecycleWatcher.EnvironmentChanged -= OnEnvironmentChanged;
        _lifecycleWatcher.WallpaperChanged -= OnWallpaperChanged;
        _wallpaperAccentService.Changed -= OnWallpaperAccentChanged;

        _mediaService.Changed -= OnMediaChanged;
        _audioService.Changed -= OnAudioChanged;
        _batteryService.Changed -= OnBatteryChanged;
        _networkService.Changed -= OnNetworkChanged;
        _privacyService.Changed -= OnPrivacyChanged;
        _clipboardService.Changed -= OnClipboardChanged;
        _fileShelfService.Changed -= OnFileShelfChanged;
        _brightnessService.Changed -= OnBrightnessChanged;
        _micService.Changed -= OnMicChanged;
        _micService.HotkeyToggled -= OnMicHotkeyToggled;
        _bluetoothBatteryService.Changed -= OnBluetoothBatteryChanged;
        _bluetoothBatteryService.DeviceAlert -= OnBluetoothDeviceAlert;
        _controlCenterService.Changed -= OnControlCenterChanged;
        _audioEffectsService.Changed -= OnAudioEffectsChanged;

        _alertQueue.ActiveAlertChanged -= OnActiveAlertChangedForInbox;
        _weatherService.Changed -= OnWeatherChanged;
        _taskStoreService.Changed -= OnTasksChanged;
        _taskStoreService.ReminderDue -= OnTaskReminderDue;
        _notesService.Changed -= OnNotesChanged;
        _hotkeyManager.HotkeyPressed -= OnGlobalHotkeyPressed;
        _aiAgentStatusService.Changed -= OnAiAgentStatusChanged;
        _localServerService.Changed -= OnLocalServersChanged;
        _notificationInboxService.Changed -= OnInboxChanged;
        _notificationInboxService.SnoozeExpired -= OnInboxSnoozeExpired;
        _statsService.Changed -= OnStatsChanged;
        _webDrawerService.Changed -= OnWebDrawerBookmarksChanged;
        _webDrawerService.DrawerOpenRequested -= OnWebDrawerOpenRequested;
        _appLauncherService.ActivePresetChanged -= OnLauncherPresetChanged;

        _trayIconService.CustomizeRequested -= OnCustomizeRequested;
        _trayIconService.TogglePauseRequested -= OnTogglePauseRequested;
        _trayIconService.SwitchAnchorModeRequested -= OnSwitchAnchorModeRequested;
        _trayIconService.TriggerTestAlertRequested -= OnTriggerTestAlertRequested;
        _trayIconService.TestPopoverRequested -= OnTestPopoverRequested;
        _trayIconService.ReloadConfigRequested -= OnReloadConfigRequested;
        _trayIconService.OpenConfigFolderRequested -= OnOpenConfigFolderRequested;
        _trayIconService.OpenPluginsFolderRequested -= OnOpenPluginsFolderRequested;
        _trayIconService.ExitRequested -= OnExitRequested;

        if (_customizerWindow is not null)
        {
            _customizerWindow.Closed -= OnCustomizerClosed;
            _customizerWindow.Close();
            _customizerWindow = null;
        }

        if (_webDrawerWindow is not null)
        {
            _webDrawerWindow.Closed -= OnWebDrawerClosed;
            _webDrawerWindow.Close();
            _webDrawerWindow = null;
        }

        _popoverManager.Dispose();
        _fullscreenDetector.Dispose();
        _activeWindowService.Dispose();
        _clipboardService.Dispose();
        _fileShelfService.Dispose();
        _privacyService.Dispose();
        _mediaService.Dispose();
        _audioService.Dispose();
        _networkService.Dispose();
        _batteryService.Dispose();
        _brightnessService.Dispose();
        _micService.Dispose();
        _bluetoothBatteryService.Dispose();
        _systemInfoService.Dispose();
        _controlCenterService.Dispose();
        _lyricsService.Dispose();
        _statsService.Dispose();
        _weatherService.Dispose();
        _taskStoreService.Dispose();
        _notesService.Dispose();
        _hotkeyManager.Dispose();
        _aiAgentStatusService.Dispose();
        _localServerService.Dispose();
        _notificationInboxService.Dispose();
        (_webDrawerService as IDisposable)?.Dispose();
        _wallpaperAccentService.Dispose();
        _lifecycleWatcher.Dispose();
        _overlayManager.Dispose();
        _pluginLoader.Dispose();
        _appBarCleanupGuard.UnregisterAllSafe();
        _trayIconService.Dispose();
        _logger.LogInformation("Runic host, OS services, popover host, config watcher, and hooks shut down cleanly.");
    }
}
