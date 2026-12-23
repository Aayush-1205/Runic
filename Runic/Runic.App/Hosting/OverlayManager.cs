using System.Globalization;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.Logging;
using Runic.Config;
using Runic.Config.Defaults;
using Runic.Config.Schema;
using Runic.Core.Contracts;
using Runic.Core.Models;
using Runic.Core.Plugins;
using Runic.Core.State;
using Runic.Modules.ActiveWindowModule;
using Runic.Modules.AiAgentModule;
using Runic.Modules.CaptureModule;
using Runic.Modules.ClipboardModule;
using Runic.Modules.ClockModule;
using Runic.Modules.DebugStatusModule;
using Runic.Modules.FileShelfModule;
using Runic.Modules.LauncherModule;
using Runic.Modules.MediaModule;
using Runic.Modules.NotesModule;
using Runic.Modules.NotificationsModule;
using Runic.Modules.PowerModule;
using Runic.Modules.ServersModule;
using Runic.Modules.StatsModule;
using Runic.Modules.SystemModule;
using Runic.Modules.TasksModule;
using Runic.Modules.TimerModule;
using Runic.Modules.WeatherModule;
using Runic.Modules.WebDrawerModule;
using Runic.Platform.Win32.AppBar;
using Runic.Platform.Win32.Windowing;
using Runic.Rendering.Animation;
using Runic.Rendering.Layout;
using Runic.Rendering.Painting;
using Runic.Rendering.Scheduler;
using Runic.Rendering.Surface;

namespace Runic.App.Hosting;

/// <summary>
/// Manages one or more native Win32 LayeredOverlayWindow instances powered by:
/// - ZeroIdleRenderScheduler (Suspended / Idle 0 FPS / Animating at monitor Hz)
/// - SkiaOverlaySurfaceRenderer (premultiplied BGRA, dirty-rect union, per-frame hit-region sync)
/// - Pure IRunicModule hosting via ZoneLayoutEngine + SkiaRenderContext
/// - PriorityAlertQueue center-zone preemption with TTL expiry auto-restore
/// - OLED hover-only auto-hide with top-edge wake strip, revealDelayMs, and hideDelayMs
/// - Phase 2 lifecycle gating (fullscreen, session lock, sleep/wake 500 ms settle, battery saver, 150 ms display debounce)
/// </summary>
public sealed class OverlayManager : IDisposable
{
    private static readonly TimeSpan EnvironmentDebounceDelay = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan WakeSettleDelay = TimeSpan.FromMilliseconds(500);

    private readonly ILogger<OverlayManager> _logger;
    private readonly IMonitorProvider _monitorProvider;
    private readonly AppBarController _appBarController;
    private readonly RunicConfigService _configService;
    private readonly IThemeProvider _themeProvider;
    private readonly PriorityAlertQueue _alertQueue;
    private readonly ThemePainter _themePainter;
    private readonly IMediaService _mediaService;
    private readonly IAudioService _audioService;
    private readonly INetworkService _networkService;
    private readonly IBatteryService _batteryService;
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
    private readonly IAudioSpectrumProvider _spectrumProvider;
    private readonly IAudioEffectsService _audioEffectsService;
    private readonly ILyricsService _lyricsService;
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
    private readonly Dispatcher _dispatcher;

    private readonly DispatcherTimer _envDebounceTimer;
    private readonly DispatcherTimer _wakeSettleTimer;
    private readonly DispatcherTimer _alertExpiryTimer;
    private readonly DispatcherTimer _fileShelfPeekTimer;
    private readonly DispatcherTimer _topmostGuardTimer;
    private readonly ZeroIdleRenderScheduler _scheduler;
    private readonly List<OverlayInstance> _instances = [];

    private (OverlayInstance Instance, FileShelfModule Module)? _pendingPeek;

    public event Action<MonitorSnapshot, RectI>? DebugModuleClicked;
    public event Action<IPopoverModule, MonitorSnapshot, RectI>? PopoverModuleRequested;
    public event Action? MediaPopoverInvalidateRequested;
    public event Action? SystemPopoverInvalidateRequested;
    public event Action? FileShelfPopoverInvalidateRequested;
    public event Action? ClockPopoverInvalidateRequested;
    public event Action? ClipboardPopoverInvalidateRequested;
    public event Action? PopoverRelayoutRequested;
    public event Action<bool, bool, bool>? ClockPreferencesChanged;
    public event Action<IReadOnlyList<(string Label, string TimeZoneId)>>? WorldClocksChanged;
    public event Action? RequestCloseActivePopover;
    public event Action<string>? OpenUrlRequested;
    public event Action<string>? FileShelfOpenRequested;
    public event Action<bool>? PopoverPinRequested;
    public event Action<IReadOnlyList<BookmarkEntry>>? WebDrawerBookmarksPersisted;
    public event Action<string>? CopyTextRequested;
    public Func<bool>? IsPopoverPinnedProvider { get; set; }
    public event Action<string>? FileShelfRevealRequested;
    public event Action? FileShelfAddFileRequested;
    public event Action? FileShelfAddFolderRequested;
    public event Action<string>? BeginTextDragRequested;
    public event Action<string[]>? BeginFileDragRequested;
    public event Action<MonitorSnapshot, RectI, IPopoverContent>? FileShelfPeekRequested;
    public event Action? FileShelfPeekDismissRequested;
    public event Action<IReadOnlyList<string>>? FilesDropped;

    private BarAnchorMode _activeAnchorMode;
    private bool _isPaused;
    private bool _isWakeSettling;
    private FullscreenState _fullscreenState = new(false, 0, 0, "Initial");
    private SystemPowerState _powerState = new(false, false, false);
    private bool _disposed;

    public BarAnchorMode ActiveAnchorMode => _activeAnchorMode;
    public RenderSchedulerState SchedulerState => _scheduler.State;
    public float CurrentFps => _scheduler.CurrentFps;

    public OverlayManager(
        ILogger<OverlayManager> logger,
        IMonitorProvider monitorProvider,
        AppBarController appBarController,
        RunicConfigService configService,
        IThemeProvider themeProvider,
        PriorityAlertQueue alertQueue,
        ThemePainter themePainter,
        IMediaService mediaService,
        IAudioService audioService,
        INetworkService networkService,
        IBatteryService batteryService,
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
        IAudioSpectrumProvider spectrumProvider,
        IAudioEffectsService audioEffectsService,
        ILyricsService lyricsService,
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
        _monitorProvider = monitorProvider;
        _appBarController = appBarController;
        _configService = configService;
        _themeProvider = themeProvider;
        _alertQueue = alertQueue;
        _themePainter = themePainter;
        _mediaService = mediaService;
        _audioService = audioService;
        _networkService = networkService;
        _batteryService = batteryService;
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
        _spectrumProvider = spectrumProvider;
        _audioEffectsService = audioEffectsService;
        _lyricsService = lyricsService;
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
        _dispatcher = application.Dispatcher;

        _scheduler = new ZeroIdleRenderScheduler(new WpfFrameClock(), OnRenderFrame);
        _scheduler.StateChanged += OnSchedulerStateChanged;
        _scheduler.SetMaxRefreshHz(_configService.Current.Animation.MaxRefreshHz);

        _envDebounceTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = EnvironmentDebounceDelay,
        };
        _envDebounceTimer.Tick += OnEnvironmentDebounceTick;

        _wakeSettleTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = WakeSettleDelay,
        };
        _wakeSettleTimer.Tick += OnWakeSettleTick;

        _alertExpiryTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher);
        _alertExpiryTimer.Tick += OnAlertExpiryTick;

        _fileShelfPeekTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(280),
        };
        _fileShelfPeekTimer.Tick += OnFileShelfPeekTick;

        _topmostGuardTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromSeconds(2),
        };
        _topmostGuardTimer.Tick += OnTopmostGuardTick;

        _themeProvider.ThemeChanged += OnThemeChanged;
        _alertQueue.ActiveAlertChanged += OnActiveAlertChanged;

        _activeAnchorMode = _configService.Current.General.AnchorMode;
    }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _activeAnchorMode = _configService.Current.General.AnchorMode;
        ReconcileOverlays(forceRebuild: true);
        ScheduleAlertExpiryTimer(_alertQueue.ActiveAlert);
    }

    public void ApplyConfig()
    {
        if (_disposed)
        {
            return;
        }

        if (!_dispatcher.CheckAccess())
        {
            _ = _dispatcher.BeginInvoke(ApplyConfig);
            return;
        }

        try
        {
            RunicConfig config = _configService.Current;
            _activeAnchorMode = config.General.AnchorMode;
            _scheduler.SetMaxRefreshHz(config.Animation.MaxRefreshHz);

            // Reuse existing native HWNDs in-place instead of destroying/re-registering the window class
            // on every Apply, eliminating Win32 class churn and mid-reload HWND races.
            ReconcileOverlays(forceRebuild: false, reloadExistingModules: true);
            _logger.LogInformation(
                "Applied hot-reloaded config (BarHeight={BarHeight}, Opacity={Opacity:0.00}, AlwaysOnTop={AlwaysOnTop}, ShapeMode={ShapeMode}, OledHoverOnly={Oled}, ShowSeconds={ShowSeconds}, Modules=[{Modules}]).",
                config.General.BarHeightDip,
                config.Appearance.SurfaceOpacity,
                config.General.AlwaysOnTop,
                config.General.ShapeMode,
                config.General.OledHoverOnly.Enabled,
                config.Modules.Settings.DebugStatus.ShowSeconds,
                string.Join(",", config.Modules.Enabled));
        }
        catch (Exception ex) when (!IsFatalException(ex))
        {
            _logger.LogError(ex, "Stage=OverlayManager.ApplyConfig failed; keeping existing overlays alive.");
        }
    }

    public void AssertTopmostIfVisible() => AssertTopmostIfVisibleInternal(force: false);

    private void OnTopmostGuardTick(object? sender, EventArgs e) => AssertTopmostIfVisibleInternal(force: false);

    private void AssertTopmostIfVisibleInternal(bool force)
    {
        if (_disposed)
        {
            return;
        }

        if (!_dispatcher.CheckAccess())
        {
            _ = _dispatcher.BeginInvoke(() => AssertTopmostIfVisibleInternal(force));
            return;
        }

        RunicConfig config = _configService.Current;
        if (!config.General.AlwaysOnTop
            || _isPaused
            || _isWakeSettling
            || _powerState.IsSessionLocked
            || _powerState.IsSystemSuspended
            || (config.General.PauseOnBatterySaver && _powerState.IsBatterySaverActive))
        {
            return;
        }

        for (int i = 0; i < _instances.Count; i++)
        {
            OverlayInstance instance = _instances[i];
            bool hiddenByFullscreen =
                config.General.HideInFullscreen
                && _fullscreenState.IsFullscreen
                && (_fullscreenState.MonitorHandle == 0 || _fullscreenState.MonitorHandle == instance.Monitor.Handle);

            if (instance.IsVisible == true && !hiddenByFullscreen)
            {
                instance.Window.AssertAlwaysOnTop(force);
            }
        }
    }

    public BarAnchorMode ToggleAnchorMode()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        _activeAnchorMode = _activeAnchorMode == BarAnchorMode.FloatingPill
            ? BarAnchorMode.DockedAppBar
            : BarAnchorMode.FloatingPill;

        ReconcileOverlays(forceRebuild: true);
        return _activeAnchorMode;
    }

    public void SetPaused(bool isPaused)
    {
        if (_disposed)
        {
            return;
        }

        _isPaused = isPaused;
        ApplyVisibilityAndSuspension();
    }

    public void SetFullscreenState(FullscreenState state)
    {
        if (_disposed)
        {
            return;
        }

        _ = _dispatcher.BeginInvoke(() =>
        {
            if (_disposed)
            {
                return;
            }

            _fullscreenState = state;
            ApplyVisibilityAndSuspension();
        });
    }

    public void SetPowerState(SystemPowerState nextState)
    {
        if (_disposed)
        {
            return;
        }

        _ = _dispatcher.BeginInvoke(() =>
        {
            if (_disposed)
            {
                return;
            }

            bool wasSuspended = _powerState.IsSystemSuspended;
            _powerState = nextState;

            if (!wasSuspended && nextState.IsSystemSuspended)
            {
                _wakeSettleTimer.Stop();
                _isWakeSettling = false;
                ApplyVisibilityAndSuspension();
                return;
            }

            if (wasSuspended && !nextState.IsSystemSuspended)
            {
                _isWakeSettling = true;
                _wakeSettleTimer.Stop();
                _wakeSettleTimer.Start();
                ApplyVisibilityAndSuspension();
                _logger.LogInformation(
                    "Power resume detected; waiting {DelayMs} ms before validating overlay handles.",
                    (int)WakeSettleDelay.TotalMilliseconds);
                return;
            }

            ApplyVisibilityAndSuspension();
        });
    }

    public void ScheduleEnvironmentRefresh(OverlaySystemEventKind kind)
    {
        if (_disposed)
        {
            return;
        }

        _ = _dispatcher.BeginInvoke(() =>
        {
            if (_disposed)
            {
                return;
            }

            _envDebounceTimer.Stop();
            _envDebounceTimer.Start();
            _logger.LogDebug("Scheduled debounced environment refresh for {Kind}.", kind);
        });
    }

    private void OnThemeChanged(object? sender, ThemeTokens tokens)
    {
        if (_disposed)
        {
            return;
        }

        _ = _dispatcher.BeginInvoke(() =>
        {
            if (_disposed)
            {
                return;
            }

            RequestPaintAll();
        });
    }

    private void OnActiveAlertChanged(object? sender, AlertItem? activeAlert)
    {
        if (_disposed)
        {
            return;
        }

        _ = _dispatcher.BeginInvoke(() =>
        {
            if (_disposed)
            {
                return;
            }

            ScheduleAlertExpiryTimer(activeAlert);

            if (activeAlert is not null)
            {
                _logger.LogInformation(
                    "Center zone preempted by alert '{Title}' (Priority={Priority}, ReplaceKey={ReplaceKey}).",
                    activeAlert.Title,
                    activeAlert.Priority,
                    activeAlert.ReplaceKey ?? "<none>");
            }
            else
            {
                _logger.LogInformation("Active alert cleared; restoring center-zone modules.");
                foreach (OverlayInstance instance in _instances)
                {
                    if (_configService.Current.General.OledHoverOnly.Enabled && !instance.IsPointerInside)
                    {
                        ScheduleOledHide(instance);
                    }
                }
            }

            RequestPaintAll();
        });
    }

    private void ScheduleAlertExpiryTimer(AlertItem? activeAlert)
    {
        _alertExpiryTimer.Stop();

        if (activeAlert?.ExpiresAt is not DateTimeOffset expiresAt || activeAlert.IsSticky)
        {
            return;
        }

        TimeSpan remaining = expiresAt - DateTimeOffset.UtcNow + TimeSpan.FromMilliseconds(25);
        _alertExpiryTimer.Interval = remaining > TimeSpan.FromMilliseconds(20)
            ? remaining
            : TimeSpan.FromMilliseconds(20);
        _alertExpiryTimer.Start();
    }

    private void OnAlertExpiryTick(object? sender, EventArgs e)
    {
        _alertExpiryTimer.Stop();
        if (_disposed)
        {
            return;
        }

        _alertQueue.ClearExpired(DateTimeOffset.UtcNow);
        ScheduleAlertExpiryTimer(_alertQueue.ActiveAlert);
    }

    private void OnSchedulerStateChanged(RenderSchedulerState previous, RenderSchedulerState next)
    {
        _logger.LogDebug("Render scheduler transition: {Previous} -> {Next}.", previous, next);

        if (previous == RenderSchedulerState.Animating && next == RenderSchedulerState.Idle && !_disposed)
        {
            // Trigger one clean repaint at settled Idle state so live FPS drops visibly back to 0 FPS.
            RequestPaintAll();
        }
    }

    private void OnEnvironmentDebounceTick(object? sender, EventArgs e)
    {
        _envDebounceTimer.Stop();
        if (_disposed)
        {
            return;
        }

        _logger.LogInformation("Applying debounced display/DPI/work-area update.");
        ReconcileOverlays(forceRebuild: false);
    }

    private void OnWakeSettleTick(object? sender, EventArgs e)
    {
        _wakeSettleTimer.Stop();
        if (_disposed)
        {
            return;
        }

        _isWakeSettling = false;
        _logger.LogInformation("Wake settle delay elapsed; validating handles and refreshing monitors.");
        ReconcileOverlays(forceRebuild: true);
    }

    private void ReconcileOverlays(bool forceRebuild, bool reloadExistingModules = false)
    {
        if (forceRebuild)
        {
            DisposeInstances();
        }

        RunicConfig config = _configService.Current;
        bool reducedMotion = ShouldReduceMotion(config);
        IReadOnlyList<MonitorSnapshot> targets = _monitorProvider.ResolveTargets(config.General.MonitorTarget);

        HashSet<string> targetKeys = new(StringComparer.Ordinal);
        for (int i = 0; i < targets.Count; i++)
        {
            _ = targetKeys.Add(targets[i].DeviceName);
        }

        for (int i = _instances.Count - 1; i >= 0; i--)
        {
            OverlayInstance existing = _instances[i];
            if (!targetKeys.Contains(existing.Monitor.DeviceName) || existing.Window.Handle == 0)
            {
                _logger.LogInformation("Removing overlay for vanished/invalid monitor {DeviceName}.", existing.Monitor.DeviceName);
                DetachAndDispose(existing);
                _instances.RemoveAt(i);
            }
        }

        foreach (MonitorSnapshot monitor in targets)
        {
            OverlayInstance? existing = FindByDeviceName(monitor.DeviceName);
            if (existing is not null)
            {
                bool changed = reloadExistingModules
                            || existing.Monitor.MonitorBounds != monitor.MonitorBounds
                            || existing.Monitor.WorkAreaBounds != monitor.WorkAreaBounds
                            || Math.Abs(existing.Monitor.DpiScale - monitor.DpiScale) > 0.001f
                            || existing.Monitor.Handle != monitor.Handle;

                existing.Monitor = monitor;
                existing.Window.UpdateMonitor(monitor);
                existing.Window.SetAlwaysOnTop(config.General.AlwaysOnTop);
                ConfigureInteractionSprings(existing.HoverSpring, existing.PressSpring, config, reducedMotion);

                if (changed)
                {
                    ConfigureWindowBounds(existing, config);
                    if (reloadExistingModules)
                    {
                        DisposeInstanceModulesSafe(existing);
                        existing.IsOledRevealed = !config.General.OledHoverOnly.Enabled;
                        existing.OledRevealTimer.Stop();
                        existing.OledHideTimer.Stop();
                        LoadModulesForInstance(existing, config);
                    }

                    existing.Renderer.ResetDirtyTracking();
                    existing.NeedsPaint = true;
                    _logger.LogInformation(
                        "Overlay updated on {DeviceName} (DPI={Dpi:0.00}x, Mode={Mode}, AlwaysOnTop={AlwaysOnTop}, Bounds={X},{Y} {W}x{H}, Modules={ModuleCount}).",
                        monitor.DeviceName,
                        monitor.DpiScale,
                        _activeAnchorMode,
                        config.General.AlwaysOnTop,
                        existing.Window.WindowBounds.X,
                        existing.Window.WindowBounds.Y,
                        existing.Window.WindowBounds.Width,
                        existing.Window.WindowBounds.Height,
                        existing.Modules.Count);
                }
            }
            else
            {
                OverlayInstance instance = CreateOverlayInstance(monitor, config, reducedMotion);
                _instances.Add(instance);

                _logger.LogInformation(
                    "Overlay created on {DeviceName} (Primary={IsPrimary}, DPI={Dpi:0.00}x, Mode={Mode}, AlwaysOnTop={AlwaysOnTop}, OledHoverOnly={Oled}, Bounds={X},{Y} {W}x{H}, Modules={ModuleCount}).",
                    monitor.DeviceName,
                    monitor.IsPrimary,
                    monitor.DpiScale,
                    _activeAnchorMode,
                    config.General.AlwaysOnTop,
                    config.General.OledHoverOnly.Enabled,
                    instance.Window.WindowBounds.X,
                    instance.Window.WindowBounds.Y,
                    instance.Window.WindowBounds.Width,
                    instance.Window.WindowBounds.Height,
                    instance.Modules.Count);
            }
        }

        ApplyVisibilityAndSuspension();
        AssertTopmostIfVisibleInternal(force: true);
        _scheduler.InvalidateRect(RectI.Empty);
    }

    private OverlayInstance CreateOverlayInstance(MonitorSnapshot monitor, RunicConfig config, bool reducedMotion)
    {
        LayeredOverlayWindow window = new(monitor, _appBarController);
        SkiaOverlaySurfaceRenderer renderer = new(_themePainter);
        (float stiffness, bool instant) = ComputeInteractionSpringParams(config, reducedMotion);
        SpringTrack hoverSpring = new(
            0f,
            stiffness,
            config.Animation.SpringDamping,
            config.Animation.SpringMass,
            instant);
        SpringTrack pressSpring = new(
            0f,
            stiffness,
            config.Animation.SpringDamping,
            config.Animation.SpringMass,
            instant);

        DispatcherTimer oledRevealTimer = new(DispatcherPriority.Background, _dispatcher);
        DispatcherTimer oledHideTimer = new(DispatcherPriority.Background, _dispatcher);

        OverlayInstance instance = new(
            window,
            renderer,
            monitor,
            hoverSpring,
            pressSpring,
            oledRevealTimer,
            oledHideTimer,
            isOledRevealed: !config.General.OledHoverOnly.Enabled);

        oledRevealTimer.Tick += (_, _) => OnOledRevealTick(instance);
        oledHideTimer.Tick += (_, _) => OnOledHideTick(instance);

        _scheduler.TrackSpring(hoverSpring);
        _scheduler.TrackSpring(pressSpring);

        window.PointerEvent += input => OnOverlayPointerEvent(instance, input);
        window.SystemEvent += OnOverlaySystemEvent;
        window.FilesDropped += paths => FilesDropped?.Invoke(paths);

        window.SetAlwaysOnTop(config.General.AlwaysOnTop);
        ConfigureWindowBounds(instance, config);
        LoadModulesForInstance(instance, config);
        instance.NeedsPaint = true;
        return instance;
    }

    private void LoadModulesForInstance(OverlayInstance instance, RunicConfig config)
    {
        LayoutConfig layout = config.Layout;
        bool hasExplicitLayout = layout.Left.Count > 0 || layout.Center.Count > 0 || layout.Right.Count > 0;

        if (hasExplicitLayout)
        {
            LoadZoneList(instance, config, layout.Left, LayoutZone.Left);
            LoadZoneList(instance, config, layout.Center, LayoutZone.Center);
            LoadZoneList(instance, config, layout.Right, LayoutZone.Right);
        }
        else
        {
            IReadOnlyList<string> enabledIds = config.Modules.Enabled;
            for (int i = 0; i < enabledIds.Count; i++)
            {
                TryAddModule(instance, config, enabledIds[i], overrideZone: null, order: i);
            }
        }

        instance.Modules.Sort(static (a, b) => a.Order.CompareTo(b.Order));
    }

    private void LoadZoneList(OverlayInstance instance, RunicConfig config, IReadOnlyList<string> moduleIds, LayoutZone zone)
    {
        for (int i = 0; i < moduleIds.Count; i++)
        {
            TryAddModule(instance, config, moduleIds[i], zone, order: i);
        }
    }

    private void TryAddModule(OverlayInstance instance, RunicConfig config, string id, LayoutZone? overrideZone, int order)
    {
        try
        {
            TryAddModuleCore(instance, config, id, overrideZone, order);
        }
        catch (Exception ex) when (!IsFatalException(ex))
        {
            _logger.LogError(ex, "Stage=OverlayManager.TryAddModule({ModuleId}) failed; skipping module so bar stays alive.", id);
        }
    }

    private void TryAddModuleCore(OverlayInstance instance, RunicConfig config, string id, LayoutZone? overrideZone, int order)
    {
        string baseFont = config.Typography.BaseFontSizeDip.ToString(CultureInfo.InvariantCulture);

        if (string.Equals(id, ClockModule.ModuleId, StringComparison.OrdinalIgnoreCase))
        {
            ClockSettings s = config.Modules.Settings.Clock;
            Dictionary<string, string> settings = new(StringComparer.OrdinalIgnoreCase)
            {
                ["showSeconds"] = s.ShowSeconds ? "true" : "false",
                ["use24Hour"] = s.Use24Hour ? "true" : "false",
                ["showDate"] = s.ShowDate ? "true" : "false",
                ["baseFontSizeDip"] = baseFont,
            };

            List<(string Label, string TimeZoneId)> worldClocks = new(s.WorldClocks.Count);
            for (int i = 0; i < s.WorldClocks.Count; i++)
            {
                WorldClockPinConfig pin = s.WorldClocks[i];
                if (!string.IsNullOrWhiteSpace(pin.TimeZoneId))
                {
                    worldClocks.Add((pin.Label, pin.TimeZoneId));
                }
            }

            ClockModule module = new(
                worldClocks,
                onPreferencesChanged: OnClockPreferencesChanged,
                onWorldClocksChanged: OnWorldClocksChanged,
                onPopoverTick: OnClockPopoverTickRequested,
                onPopoverRelayout: OnPopoverRelayoutRequested);
            module.Initialize(new HostModuleContext(this, instance, settings));
            instance.Modules.Add(new HostedModule(module, overrideZone ?? module.Zone, order));
        }
        else if (string.Equals(id, VolumeModule.ModuleId, StringComparison.OrdinalIgnoreCase))
        {
            SystemSettings s = config.Modules.Settings.System;
            Dictionary<string, string> settings = new(StringComparer.OrdinalIgnoreCase)
            {
                ["volumeScrollStepPercent"] = s.VolumeScrollStepPercent.ToString(CultureInfo.InvariantCulture),
                ["baseFontSizeDip"] = baseFont,
            };

            VolumeModule module = new(_audioService, _micService);
            module.Initialize(new HostModuleContext(this, instance, settings));
            instance.Modules.Add(new HostedModule(module, overrideZone ?? module.Zone, order));
        }
        else if (string.Equals(id, BatteryModule.ModuleId, StringComparison.OrdinalIgnoreCase))
        {
            Dictionary<string, string> settings = new(StringComparer.OrdinalIgnoreCase)
            {
                ["baseFontSizeDip"] = baseFont,
            };

            BatteryModule module = new(_batteryService, _controlCenterService);
            module.Initialize(new HostModuleContext(this, instance, settings));
            instance.Modules.Add(new HostedModule(module, overrideZone ?? module.Zone, order));
        }
        else if (string.Equals(id, SystemStatusModule.ModuleId, StringComparison.OrdinalIgnoreCase))
        {
            SystemSettings s = config.Modules.Settings.System;
            Dictionary<string, string> settings = new(StringComparer.OrdinalIgnoreCase)
            {
                ["showBrightnessControl"] = s.ShowBrightnessControl ? "true" : "false",
                ["showBluetoothBattery"] = s.ShowBluetoothBattery ? "true" : "false",
                ["showSystemDetails"] = s.ShowSystemDetails ? "true" : "false",
                ["showPowerActions"] = s.ShowPowerActions ? "true" : "false",
                ["baseFontSizeDip"] = baseFont,
            };

            SystemStatusModule module = new(
                _audioService,
                _networkService,
                _batteryService,
                _privacyService,
                _brightnessService,
                _micService,
                _bluetoothBatteryService,
                _powerActionService,
                _systemInfoService,
                _controlCenterService,
                OnSystemPopoverInvalidateRequested);
            module.Initialize(new HostModuleContext(this, instance, settings));
            instance.Modules.Add(new HostedModule(module, overrideZone ?? module.Zone, order));
        }
        else if (string.Equals(id, MediaPillModule.ModuleId, StringComparison.OrdinalIgnoreCase))
        {
            MediaSettings s = config.Modules.Settings.Media;
            Dictionary<string, string> settings = new(StringComparer.OrdinalIgnoreCase)
            {
                ["maxWidthDip"] = s.MaxWidthDip.ToString(CultureInfo.InvariantCulture),
                ["notifyOnTrackChange"] = s.NotifyOnTrackChange ? "true" : "false",
                ["enableCoverGlow"] = s.EnableCoverGlow ? "true" : "false",
                ["showProgressHairline"] = s.ShowProgressHairline ? "true" : "false",
                ["enableLyrics"] = s.EnableLyrics ? "true" : "false",
                ["enableVisualizer"] = s.EnableVisualizer ? "true" : "false",
                ["enableArtworkTint"] = s.EnableArtworkTint ? "true" : "false",
                ["showCallTimer"] = s.ShowCallTimer ? "true" : "false",
                ["baseFontSizeDip"] = baseFont,
            };

            MediaPillModule module = new(
                _mediaService,
                OnMediaPopoverTickRequested,
                _audioService,
                _spectrumProvider,
                _audioEffectsService,
                _lyricsService,
                _privacyService,
                _micService,
                WallpaperAccentExtractor.ExtractFromBytes,
                OnPopoverRelayoutRequested);
            module.Initialize(new HostModuleContext(this, instance, settings));
            instance.Modules.Add(new HostedModule(module, overrideZone ?? module.Zone, order));
        }
        else if (string.Equals(id, ActiveWindowModule.ModuleId, StringComparison.OrdinalIgnoreCase))
        {
            ActiveWindowSettings s = config.Modules.Settings.ActiveWindow;
            Dictionary<string, string> settings = new(StringComparer.OrdinalIgnoreCase)
            {
                ["maxWidthDip"] = s.MaxWidthDip.ToString(CultureInfo.InvariantCulture),
                ["showAppNameOnly"] = s.ShowAppNameOnly ? "true" : "false",
                ["baseFontSizeDip"] = baseFont,
            };

            ActiveWindowModule module = new(_activeWindowService);
            module.Initialize(new HostModuleContext(this, instance, settings));
            instance.Modules.Add(new HostedModule(module, overrideZone ?? module.Zone, order));
        }
        else if (string.Equals(id, ClipboardModule.ModuleId, StringComparison.OrdinalIgnoreCase))
        {
            ClipboardSettings s = config.Modules.Settings.Clipboard;
            Dictionary<string, string> settings = new(StringComparer.OrdinalIgnoreCase)
            {
                ["showPreviewPane"] = s.ShowPreviewPane ? "true" : "false",
                ["baseFontSizeDip"] = baseFont,
            };

            ClipboardModule module = new(
                _clipboardService,
                OnRequestCloseActivePopover,
                text => BeginTextDragRequested?.Invoke(text),
                paths => BeginFileDragRequested?.Invoke(paths),
                url => OpenUrlRequested?.Invoke(url),
                path => FileShelfOpenRequested?.Invoke(path),
                path => FileShelfRevealRequested?.Invoke(path),
                OnPopoverRelayoutRequested,
                () => ClipboardPopoverInvalidateRequested?.Invoke());
            module.Initialize(new HostModuleContext(this, instance, settings));
            instance.Modules.Add(new HostedModule(module, overrideZone ?? module.Zone, order));
        }
        else if (string.Equals(id, FileShelfModule.ModuleId, StringComparison.OrdinalIgnoreCase))
        {
            FileShelfSettings s = config.Modules.Settings.FileShelf;
            Dictionary<string, string> settings = new(StringComparer.OrdinalIgnoreCase)
            {
                ["enableHoverPreview"] = s.EnableHoverPreview ? "true" : "false",
                ["showThumbnails"] = s.ShowThumbnails ? "true" : "false",
                ["defaultSort"] = s.DefaultSort,
                ["defaultFilter"] = s.DefaultFilter,
                ["baseFontSizeDip"] = baseFont,
            };

            FileShelfModule? moduleRef = null;
            FileShelfModule module = new(
                _fileShelfService,
                path => FileShelfOpenRequested?.Invoke(path),
                path => FileShelfRevealRequested?.Invoke(path),
                () => FileShelfAddFileRequested?.Invoke(),
                paths => BeginFileDragRequested?.Invoke(paths),
                hovered => OnFileShelfHoverChanged(instance, moduleRef!, hovered),
                OnFileShelfPopoverInvalidateRequested,
                () => FileShelfAddFolderRequested?.Invoke(),
                OnPopoverRelayoutRequested);
            moduleRef = module;
            module.Initialize(new HostModuleContext(this, instance, settings));
            instance.Modules.Add(new HostedModule(module, overrideZone ?? module.Zone, order));
        }
        else if (string.Equals(id, DebugStatusModule.ModuleId, StringComparison.OrdinalIgnoreCase))
        {
            DebugStatusSettings s = config.Modules.Settings.DebugStatus;
            Dictionary<string, string> settings = new(StringComparer.OrdinalIgnoreCase)
            {
                ["showSeconds"] = s.ShowSeconds ? "true" : "false",
                ["showRamOnHover"] = s.ShowRamOnHover ? "true" : "false",
                ["showFpsOnHover"] = s.ShowFpsOnHover ? "true" : "false",
                ["sampleIntervalMs"] = s.SampleIntervalMs.ToString(CultureInfo.InvariantCulture),
                ["baseFontSizeDip"] = baseFont,
            };

            DebugStatusModule module = new();
            module.Initialize(new HostModuleContext(this, instance, settings));
            instance.Modules.Add(new HostedModule(module, overrideZone ?? module.Zone, order));
        }
        else if (string.Equals(id, StatsModule.ModuleId, StringComparison.OrdinalIgnoreCase))
        {
            StatsSettings s = config.Modules.Settings.Stats;
            Dictionary<string, string> settings = new(StringComparer.OrdinalIgnoreCase)
            {
                ["showCpu"] = s.ShowCpu ? "true" : "false",
                ["showRam"] = s.ShowRam ? "true" : "false",
                ["showDisk"] = s.ShowDisk ? "true" : "false",
                ["showNetwork"] = s.ShowNetwork ? "true" : "false",
                ["showGpu"] = s.ShowGpu ? "true" : "false",
                ["showTemps"] = s.ShowTemps ? "true" : "false",
                ["baseFontSizeDip"] = baseFont,
            };

            StatsModule module = new(_statsService, () => IsPopoverPinnedProvider?.Invoke() ?? false, pinned => PopoverPinRequested?.Invoke(pinned));
            module.Initialize(new HostModuleContext(this, instance, settings));
            instance.Modules.Add(new HostedModule(module, overrideZone ?? module.Zone, order));
        }
        else if (string.Equals(id, CpuModule.ModuleId, StringComparison.OrdinalIgnoreCase))
        {
            Dictionary<string, string> settings = new(StringComparer.OrdinalIgnoreCase)
            {
                ["baseFontSizeDip"] = baseFont,
            };

            CpuModule module = new(_statsService, () => IsPopoverPinnedProvider?.Invoke() ?? false, pinned => PopoverPinRequested?.Invoke(pinned));
            module.Initialize(new HostModuleContext(this, instance, settings));
            instance.Modules.Add(new HostedModule(module, overrideZone ?? module.Zone, order));
        }
        else if (string.Equals(id, RamModule.ModuleId, StringComparison.OrdinalIgnoreCase))
        {
            Dictionary<string, string> settings = new(StringComparer.OrdinalIgnoreCase)
            {
                ["baseFontSizeDip"] = baseFont,
            };

            RamModule module = new(_statsService, () => IsPopoverPinnedProvider?.Invoke() ?? false, pinned => PopoverPinRequested?.Invoke(pinned));
            module.Initialize(new HostModuleContext(this, instance, settings));
            instance.Modules.Add(new HostedModule(module, overrideZone ?? module.Zone, order));
        }
        else if (string.Equals(id, GpuModule.ModuleId, StringComparison.OrdinalIgnoreCase))
        {
            Dictionary<string, string> settings = new(StringComparer.OrdinalIgnoreCase)
            {
                ["baseFontSizeDip"] = baseFont,
            };

            GpuModule module = new(_statsService, () => IsPopoverPinnedProvider?.Invoke() ?? false, pinned => PopoverPinRequested?.Invoke(pinned));
            module.Initialize(new HostModuleContext(this, instance, settings));
            instance.Modules.Add(new HostedModule(module, overrideZone ?? module.Zone, order));
        }
        else if (string.Equals(id, TrafficModule.ModuleId, StringComparison.OrdinalIgnoreCase))
        {
            Dictionary<string, string> settings = new(StringComparer.OrdinalIgnoreCase)
            {
                ["baseFontSizeDip"] = baseFont,
            };

            TrafficModule module = new(_statsService, () => IsPopoverPinnedProvider?.Invoke() ?? false, pinned => PopoverPinRequested?.Invoke(pinned));
            module.Initialize(new HostModuleContext(this, instance, settings));
            instance.Modules.Add(new HostedModule(module, overrideZone ?? module.Zone, order));
        }
        else if (string.Equals(id, WeatherModule.ModuleId, StringComparison.OrdinalIgnoreCase))
        {
            Dictionary<string, string> settings = new(StringComparer.OrdinalIgnoreCase)
            {
                ["baseFontSizeDip"] = baseFont,
            };

            WeatherModule module = new(_weatherService);
            module.Initialize(new HostModuleContext(this, instance, settings));
            instance.Modules.Add(new HostedModule(module, overrideZone ?? module.Zone, order));
        }
        else if (string.Equals(id, TimerModule.ModuleId, StringComparison.OrdinalIgnoreCase))
        {
            TimerSettings s = config.Modules.Settings.Timer;
            Dictionary<string, string> settings = new(StringComparer.OrdinalIgnoreCase)
            {
                ["focusMinutes"] = s.FocusMinutes.ToString(CultureInfo.InvariantCulture),
                ["shortBreakMinutes"] = s.ShortBreakMinutes.ToString(CultureInfo.InvariantCulture),
                ["longBreakMinutes"] = s.LongBreakMinutes.ToString(CultureInfo.InvariantCulture),
                ["notifyOnComplete"] = s.NotifyOnComplete ? "true" : "false",
                ["baseFontSizeDip"] = baseFont,
            };

            TimerModule module = new();
            module.Initialize(new HostModuleContext(this, instance, settings));
            instance.Modules.Add(new HostedModule(module, overrideZone ?? module.Zone, order));
        }
        else if (string.Equals(id, TasksModule.ModuleId, StringComparison.OrdinalIgnoreCase))
        {
            TasksSettings s = config.Modules.Settings.Tasks;
            Dictionary<string, string> settings = new(StringComparer.OrdinalIgnoreCase)
            {
                ["defaultSnoozeMinutes"] = s.DefaultSnoozeMinutes.ToString(CultureInfo.InvariantCulture),
                ["baseFontSizeDip"] = baseFont,
            };

            TasksModule module = new(_taskStoreService);
            module.Initialize(new HostModuleContext(this, instance, settings));
            instance.Modules.Add(new HostedModule(module, overrideZone ?? module.Zone, order));
        }
        else if (string.Equals(id, NotesModule.ModuleId, StringComparison.OrdinalIgnoreCase))
        {
            Dictionary<string, string> settings = new(StringComparer.OrdinalIgnoreCase)
            {
                ["baseFontSizeDip"] = baseFont,
            };

            NotesModule module = new(_notesService);
            module.Initialize(new HostModuleContext(this, instance, settings));
            instance.Modules.Add(new HostedModule(module, overrideZone ?? module.Zone, order));
        }
        else if (string.Equals(id, AiAgentModule.ModuleId, StringComparison.OrdinalIgnoreCase))
        {
            AiAgentSettings s = config.Modules.Settings.AiAgent;
            Dictionary<string, string> settings = new(StringComparer.OrdinalIgnoreCase)
            {
                ["showLabel"] = s.ShowLabel ? "true" : "false",
                ["baseFontSizeDip"] = baseFont,
            };

            AiAgentModule module = new(_aiAgentStatusService);
            module.Initialize(new HostModuleContext(this, instance, settings));
            instance.Modules.Add(new HostedModule(module, overrideZone ?? module.Zone, order));
        }
        else if (string.Equals(id, ServersModule.ModuleId, StringComparison.OrdinalIgnoreCase))
        {
            Dictionary<string, string> settings = new(StringComparer.OrdinalIgnoreCase)
            {
                ["baseFontSizeDip"] = baseFont,
            };

            ServersModule module = new(_localServerService, url => CopyTextRequested?.Invoke(url));
            module.Initialize(new HostModuleContext(this, instance, settings));
            instance.Modules.Add(new HostedModule(module, overrideZone ?? module.Zone, order));
        }
        else if (string.Equals(id, CaptureModule.ModuleId, StringComparison.OrdinalIgnoreCase))
        {
            Dictionary<string, string> settings = new(StringComparer.OrdinalIgnoreCase)
            {
                ["baseFontSizeDip"] = baseFont,
            };

            CaptureModule module = new(_captureController);
            module.Initialize(new HostModuleContext(this, instance, settings));
            instance.Modules.Add(new HostedModule(module, overrideZone ?? module.Zone, order));
        }
        else if (string.Equals(id, NotificationsModule.ModuleId, StringComparison.OrdinalIgnoreCase))
        {
            NotificationsSettings s = config.Modules.Settings.Notifications;
            Dictionary<string, string> settings = new(StringComparer.OrdinalIgnoreCase)
            {
                ["showUnreadBadge"] = s.ShowUnreadBadge ? "true" : "false",
                ["baseFontSizeDip"] = baseFont,
            };

            NotificationsModule module = new(_notificationInboxService);
            module.Initialize(new HostModuleContext(this, instance, settings));
            instance.Modules.Add(new HostedModule(module, overrideZone ?? module.Zone, order));
        }
        else if (string.Equals(id, WebDrawerModule.ModuleId, StringComparison.OrdinalIgnoreCase))
        {
            WebDrawerSettings s = config.Modules.Settings.WebDrawer;
            Dictionary<string, string> settings = new(StringComparer.OrdinalIgnoreCase)
            {
                ["tintMode"] = string.IsNullOrWhiteSpace(s.TintMode) ? "Auto" : s.TintMode,
                ["baseFontSizeDip"] = baseFont,
            };

            WebDrawerModule module = new(_webDrawerService, list => WebDrawerBookmarksPersisted?.Invoke(list));
            module.Initialize(new HostModuleContext(this, instance, settings));
            instance.Modules.Add(new HostedModule(module, overrideZone ?? module.Zone, order));
        }
        else if (string.Equals(id, LauncherModule.ModuleId, StringComparison.OrdinalIgnoreCase))
        {
            Dictionary<string, string> settings = new(StringComparer.OrdinalIgnoreCase)
            {
                ["baseFontSizeDip"] = baseFont,
            };

            LauncherModule module = new(_appLauncherService);
            module.Initialize(new HostModuleContext(this, instance, settings));
            instance.Modules.Add(new HostedModule(module, overrideZone ?? module.Zone, order));
        }
        else if (string.Equals(id, PowerModule.ModuleId, StringComparison.OrdinalIgnoreCase))
        {
            PowerPillSettings s = config.Modules.Settings.Power;
            Dictionary<string, string> settings = new(StringComparer.OrdinalIgnoreCase)
            {
                ["showHibernate"] = s.ShowHibernate ? "true" : "false",
                ["showSignOut"] = s.ShowSignOut ? "true" : "false",
                ["baseFontSizeDip"] = baseFont,
            };

            PowerModule module = new(_powerActionService, OnRequestCloseActivePopover);
            module.Initialize(new HostModuleContext(this, instance, settings));
            instance.Modules.Add(new HostedModule(module, overrideZone ?? module.Zone, order));
        }
        else
        {
            PluginInfo? plugin = _pluginLoader.DiscoveredPlugins.FirstOrDefault(p =>
                string.Equals(p.Manifest.Id, id, StringComparison.OrdinalIgnoreCase));

            if (plugin is null)
            {
                _logger.LogWarning("Skipping unrecognized module id '{ModuleId}' from config.json.", id);
                return;
            }

            if (plugin.Status != PluginLoadStatus.Loaded)
            {
                _logger.LogWarning(
                    "Skipping external plugin '{PluginId}' (Status={Status}, Error={Error}).",
                    plugin.Manifest.Id,
                    plugin.Status,
                    plugin.ErrorMessage ?? "none");
                return;
            }

            Dictionary<string, string> settings = new(StringComparer.OrdinalIgnoreCase)
            {
                ["baseFontSizeDip"] = baseFont,
            };

            for (int i = 0; i < plugin.Manifest.SettingsSchema.Count; i++)
            {
                PluginSettingDescriptor descriptor = plugin.Manifest.SettingsSchema[i];
                if (!string.IsNullOrWhiteSpace(descriptor.Key) && descriptor.DefaultValue is not null)
                {
                    settings[descriptor.Key] = descriptor.DefaultValue;
                }
            }

            if (config.Modules.Settings.Plugins.TryGetValue(plugin.Manifest.Id, out Dictionary<string, string>? userSettings))
            {
                foreach (KeyValuePair<string, string> kvp in userSettings)
                {
                    settings[kvp.Key] = kvp.Value;
                }
            }

            IRunicModule? externalModule = _pluginLoader.CreateModuleInstance(plugin.Manifest.Id, out string? errorMessage);
            if (externalModule is null)
            {
                _logger.LogWarning("Failed creating instance of plugin '{PluginId}': {Error}", plugin.Manifest.Id, errorMessage ?? "unknown error");
                return;
            }

            externalModule.Initialize(new HostModuleContext(this, instance, settings));
            instance.Modules.Add(new HostedModule(externalModule, overrideZone ?? plugin.Manifest.DefaultZone, order));
        }
    }

    private void OnMediaPopoverTickRequested()
    {
        if (!_disposed)
        {
            MediaPopoverInvalidateRequested?.Invoke();
        }
    }

    private void OnSystemPopoverInvalidateRequested()
    {
        if (!_disposed)
        {
            SystemPopoverInvalidateRequested?.Invoke();
        }
    }

    private void OnFileShelfPopoverInvalidateRequested()
    {
        if (!_disposed)
        {
            FileShelfPopoverInvalidateRequested?.Invoke();
        }
    }

    private void OnFileShelfHoverChanged(OverlayInstance instance, FileShelfModule module, bool hovered)
    {
        if (_disposed)
        {
            return;
        }

        if (hovered)
        {
            _pendingPeek = (instance, module);
            _fileShelfPeekTimer.Stop();
            _fileShelfPeekTimer.Start();
        }
        else
        {
            _fileShelfPeekTimer.Stop();
            _pendingPeek = null;
            FileShelfPeekDismissRequested?.Invoke();
        }
    }

    private void OnFileShelfPeekTick(object? sender, EventArgs e)
    {
        _fileShelfPeekTimer.Stop();
        if (_disposed || _pendingPeek is not { } pending)
        {
            return;
        }

        if (pending.Instance.IsVisible != true)
        {
            return;
        }

        if (pending.Instance.LastPlacements.TryGetValue(pending.Module.Id, out RectF rect) && !rect.IsEmpty)
        {
            RectI anchor = BuildPopoverAnchor(pending.Instance, rect);
            FileShelfPeekRequested?.Invoke(pending.Instance.Monitor, anchor, pending.Module.CreatePeekPopoverContent());
        }
    }

    private void OnClockPopoverTickRequested()
    {
        if (!_disposed)
        {
            ClockPopoverInvalidateRequested?.Invoke();
        }
    }

    private void OnPopoverRelayoutRequested()
    {
        if (!_disposed)
        {
            PopoverRelayoutRequested?.Invoke();
        }
    }

    private void OnClockPreferencesChanged(bool showSeconds, bool use24Hour, bool showDate)
    {
        if (!_disposed)
        {
            ClockPreferencesChanged?.Invoke(showSeconds, use24Hour, showDate);
        }
    }

    private void OnWorldClocksChanged(IReadOnlyList<(string Label, string TimeZoneId)> clocks)
    {
        if (!_disposed)
        {
            WorldClocksChanged?.Invoke(clocks);
        }
    }

    public MonitorSnapshot GetPrimaryMonitorSnapshot()
    {
        for (int i = 0; i < _instances.Count; i++)
        {
            if (_instances[i].Monitor.IsPrimary)
            {
                return _instances[i].Monitor;
            }
        }

        return _instances.Count > 0 ? _instances[0].Monitor : _monitorProvider.GetPrimaryMonitor();
    }

    private void OnRequestCloseActivePopover()
    {
        if (!_disposed)
        {
            RequestCloseActivePopover?.Invoke();
        }
    }

    public (MonitorSnapshot Monitor, RectI AnchorScreenRect) GetPrimaryAnchor()
    {
        OverlayInstance? target = null;
        for (int i = 0; i < _instances.Count; i++)
        {
            if (_instances[i].Monitor.IsPrimary)
            {
                target = _instances[i];
                break;
            }
        }

        target ??= _instances.Count > 0 ? _instances[0] : null;
        if (target is null)
        {
            MonitorSnapshot primary = _monitorProvider.GetPrimaryMonitor();
            return (primary, RectI.Empty);
        }

        RectI win = target.Window.WindowBounds;
        if (target.IsVisible == true)
        {
            string[] preferred = [ClockModule.ModuleId, SystemStatusModule.ModuleId, DebugStatusModule.ModuleId];
            for (int i = 0; i < preferred.Length; i++)
            {
                if (target.LastPlacements.TryGetValue(preferred[i], out RectF modRect) && !modRect.IsEmpty)
                {
                    return (target.Monitor, BuildPopoverAnchor(target, modRect));
                }
            }

            foreach (KeyValuePair<string, RectF> kvp in target.LastPlacements)
            {
                if (!kvp.Value.IsEmpty)
                {
                    return (target.Monitor, BuildPopoverAnchor(target, kvp.Value));
                }
            }
        }

        RectI fallbackAnchor = target.IsVisible == true
            ? (!target.LastPillHitRect.IsEmpty
                ? new RectI(
                    win.X + target.LastPillHitRect.X,
                    win.Y + target.LastPillHitRect.Y,
                    target.LastPillHitRect.Width,
                    target.LastPillHitRect.Height)
                : win)
            : RectI.Empty;
        return (target.Monitor, fallbackAnchor);
    }

    public (MonitorSnapshot Monitor, RectI AnchorScreenRect) GetModuleAnchor(string moduleId)
    {
        for (int i = 0; i < _instances.Count; i++)
        {
            OverlayInstance inst = _instances[i];
            if (inst.IsVisible == true
                && inst.LastPlacements.TryGetValue(moduleId, out RectF modRect)
                && !modRect.IsEmpty)
            {
                return (inst.Monitor, BuildPopoverAnchor(inst, modRect));
            }
        }

        return GetPrimaryAnchor();
    }

    public bool TryGetModuleForHotkey(
        string moduleId,
        out IPopoverModule? popoverModule,
        out MonitorSnapshot monitor,
        out RectI anchorScreenRect)
    {
        for (int i = 0; i < _instances.Count; i++)
        {
            OverlayInstance inst = _instances[i];
            HostedModule? hosted = FindModuleById(inst, moduleId);
            if (hosted?.Module is IPopoverModule found)
            {
                popoverModule = found;
                monitor = inst.Monitor;
                anchorScreenRect = inst.IsVisible == true
                    && inst.LastPlacements.TryGetValue(moduleId, out RectF modRect)
                    && !modRect.IsEmpty
                        ? BuildPopoverAnchor(inst, modRect)
                        : GetPrimaryAnchor().AnchorScreenRect;
                return true;
            }
        }

        popoverModule = null;
        (monitor, anchorScreenRect) = GetPrimaryAnchor();
        return false;
    }

    /// <summary>
    /// Builds a screen-space anchor rectangle using the triggering module's horizontal span
    /// and the pill's shadow-free physical top/bottom bounds so popovers never overlap the pill.
    /// </summary>
    private static RectI BuildPopoverAnchor(OverlayInstance instance, RectF moduleRectPx)
    {
        RectI win = instance.Window.WindowBounds;
        RectI moduleScreen = ToScreenRect(win, moduleRectPx);

        // Anchor strictly beneath the specific island containing the clicked module in SegmentedIslands mode.
        int modCenterX = (int)MathF.Round(moduleRectPx.X + (moduleRectPx.Width * 0.5f));
        int modCenterY = (int)MathF.Round(moduleRectPx.Y + (moduleRectPx.Height * 0.5f));
        for (int i = 0; i < instance.LastIslandHitRects.Count; i++)
        {
            RectI island = instance.LastIslandHitRects[i];
            if (!island.IsEmpty && island.Contains(modCenterX, modCenterY))
            {
                int islTop = win.Y + island.Y;
                int islBottom = win.Y + island.Bottom;
                return new RectI(moduleScreen.X, islTop, moduleScreen.Width, Math.Max(1, islBottom - islTop));
            }
        }

        RectI pill = instance.LastPillHitRect;
        if (pill.IsEmpty)
        {
            return moduleScreen;
        }

        int top = win.Y + pill.Y;
        int bottom = win.Y + pill.Bottom;
        return new RectI(moduleScreen.X, top, moduleScreen.Width, Math.Max(1, bottom - top));
    }

    private static RectI ToScreenRect(RectI windowBounds, RectF localRectPx) => new(
        windowBounds.X + (int)MathF.Floor(localRectPx.X),
        windowBounds.Y + (int)MathF.Floor(localRectPx.Y),
        (int)MathF.Ceiling(localRectPx.Width),
        (int)MathF.Ceiling(localRectPx.Height));

    private void ApplyVisibilityAndSuspension()
    {
        RunicConfig config = _configService.Current;
        bool globallyHidden =
            _isPaused
            || _isWakeSettling
            || _powerState.IsSessionLocked
            || _powerState.IsSystemSuspended
            || (config.General.PauseOnBatterySaver && _powerState.IsBatterySaverActive);

        bool anyVisible = false;
        foreach (OverlayInstance instance in _instances)
        {
            bool hiddenByFullscreen =
                config.General.HideInFullscreen
                && _fullscreenState.IsFullscreen
                && (_fullscreenState.MonitorHandle == 0 || _fullscreenState.MonitorHandle == instance.Monitor.Handle);

            bool shouldShow = !globallyHidden && !hiddenByFullscreen;
            if (shouldShow)
            {
                anyVisible = true;
            }

            if (instance.IsVisible != shouldShow)
            {
                instance.IsVisible = shouldShow;
                ConfigureWindowBounds(instance, config);
                instance.Window.SetVisibility(shouldShow, allowFocus: false);

                if (shouldShow)
                {
                    for (int i = 0; i < instance.Modules.Count; i++)
                    {
                        instance.Modules[i].Module.OnResumed();
                    }

                    instance.Window.AssertAlwaysOnTop(force: true);
                    instance.NeedsPaint = true;
                }
                else
                {
                    instance.OledRevealTimer.Stop();
                    instance.OledHideTimer.Stop();
                    for (int i = 0; i < instance.Modules.Count; i++)
                    {
                        instance.Modules[i].Module.OnSuspended();
                    }
                }
            }
        }

        bool suspended = globallyHidden || !anyVisible;
        if (!suspended && config.General.AlwaysOnTop && !_disposed)
        {
            if (!_topmostGuardTimer.IsEnabled)
            {
                _topmostGuardTimer.Start();
            }
        }
        else if (_topmostGuardTimer.IsEnabled)
        {
            _topmostGuardTimer.Stop();
        }

        _privacyService.SetSuspended(suspended);
        _scheduler.SetSuspended(suspended);
    }

    private void OnRenderFrame(float dtSeconds, RectI requestedDirty)
    {
        _ = dtSeconds;
        _ = requestedDirty;

        if (_disposed)
        {
            return;
        }

        RunicConfig config = _configService.Current;
        ThemeTokens tokens = _themeProvider.ActiveTokens;
        AlertItem? activeAlert = _alertQueue.ActiveAlert;

        foreach (OverlayInstance instance in _instances)
        {
            if (instance.IsVisible != true)
            {
                continue;
            }

            bool isAnimating = _scheduler.State == RenderSchedulerState.Animating;
            if (!isAnimating && !instance.NeedsPaint)
            {
                continue;
            }

            instance.NeedsPaint = false;
            RenderInstance(instance, config, tokens, activeAlert);
        }
    }

    private void RenderInstance(OverlayInstance instance, RunicConfig config, ThemeTokens tokens, AlertItem? activeAlert)
    {
        RectI bounds = instance.Window.WindowBounds;
        if (bounds.IsEmpty)
        {
            return;
        }

        float dpi = Math.Max(0.5f, instance.Monitor.DpiScale);

        // OLED hover-only tucked state: render imperceptible alpha=1 wake strip at top edge (0 FPS idle).
        if (config.General.OledHoverOnly.Enabled && !instance.IsOledRevealed && activeAlert is null)
        {
            _ = instance.Renderer.RenderWakeStrip(
                instance.Window,
                bounds.Width,
                bounds.Height,
                config.General.OledHoverOnly.TriggerHeightPx,
                dpi);
            instance.LastPlacements.Clear();
            instance.LastPillHitRect = RectI.Empty;
            instance.LastIslandHitRects = [];
            return;
        }

        float hover = Math.Clamp(instance.HoverSpring.Value, 0f, 1.25f);
        float press = Math.Clamp(instance.PressSpring.Value, 0f, 1.25f);
        float maxWidthDip = Math.Max(80f, (bounds.Width / dpi) - (config.General.HorizontalPaddingDip * 2f));
        float maxHeightDip = config.General.BarHeightDip;

        List<ZoneLayoutItem> layoutItems = new(Math.Max(1, instance.Modules.Count));
        Dictionary<string, IRunicModule> moduleMap = new(StringComparer.Ordinal);

        string? alertTitle = null;
        string? alertSubtitle = null;
        float alertDotDip = 7f;
        float alertDotGapDip = 8f;
        float alertSubtitleGapDip = 8f;
        float alertTitleWidthDip = 0f;
        float alertSubtitleWidthDip = 0f;

        if (activeAlert is not null)
        {
            alertTitle = activeAlert.Title;
            alertSubtitle = string.IsNullOrWhiteSpace(activeAlert.Subtitle) ? null : activeAlert.Subtitle;
            float fontSizePx = tokens.BaseFontSizeDip * dpi;

            alertTitleWidthDip = _themePainter.MeasureTextWidth(alertTitle, tokens.FontFamily, 600, fontSizePx, false) / dpi;
            if (alertSubtitle is not null)
            {
                alertSubtitleWidthDip = _themePainter.MeasureTextWidth(alertSubtitle, tokens.FontFamily, tokens.FontWeight, fontSizePx, tokens.UseTabularNumerals) / dpi;
            }

            float alertWidthDip = alertDotDip + alertDotGapDip + alertTitleWidthDip
                + (alertSubtitle is not null ? alertSubtitleGapDip + alertSubtitleWidthDip : 0f);
            layoutItems.Add(new ZoneLayoutItem("system.alert", LayoutZone.Center, new ModuleSize(alertWidthDip, maxHeightDip)));
        }

        for (int i = 0; i < instance.Modules.Count; i++)
        {
            HostedModule hosted = instance.Modules[i];
            if (activeAlert is not null && hosted.Zone == LayoutZone.Center)
            {
                // Center-zone modules are preempted while an alert is active.
                continue;
            }

            ModuleSize measured = hosted.Module.Measure(maxWidthDip, maxHeightDip, dpi);
            layoutItems.Add(new ZoneLayoutItem(hosted.Module.Id, hosted.Zone, measured));
            moduleMap[hosted.Module.Id] = hosted.Module;
        }

        BarShapeMode shapeMode = config.General.ShapeMode;
        float topOffsetPx = ShouldReserveAppBar(instance, config) && shapeMode is BarShapeMode.FloatingPill or BarShapeMode.SegmentedIslands
            ? Math.Max(0f, config.General.TopOffsetDip * dpi)
            : -1f;
        IReadOnlyList<PillGroup> leftGroups = LayoutPresetCatalog.ResolveZoneGroups(config.Layout, LayoutZone.Left);
        IReadOnlyList<PillGroup> centerGroups = LayoutPresetCatalog.ResolveZoneGroups(config.Layout, LayoutZone.Center);
        IReadOnlyList<PillGroup> rightGroups = LayoutPresetCatalog.ResolveZoneGroups(config.Layout, LayoutZone.Right);

        const float extraWidthDip = 0f;

        SurfaceFrameResult frameResult = instance.Renderer.RenderAndPresent(
            instance.Window,
            bounds.Width,
            bounds.Height,
            shapeMode,
            config.General.IslandGapDip,
            tokens,
            config.General.BarHeightDip,
            config.General.HorizontalPaddingDip,
            config.General.ZoneGapDip,
            extraWidthDip,
            Math.Clamp(hover, 0f, 1f),
            Math.Clamp(press, 0f, 1f),
            [.. layoutItems],
            leftGroups,
            centerGroups,
            rightGroups,
            (canvas, layout, scale) =>
            {
                instance.LastPlacements.Clear();
                SkiaRenderContext renderContext = new(canvas, _themePainter, scale, tokens);

                for (int i = 0; i < layout.Items.Count; i++)
                {
                    PlacedZoneItem item = layout.Items[i];
                    instance.LastPlacements[item.Id] = item.BoundsPx;

                    if (activeAlert is not null && string.Equals(item.Id, "system.alert", StringComparison.Ordinal))
                    {
                        float midY = item.BoundsPx.Y + (item.BoundsPx.Height * 0.5f);
                        float dotRadiusPx = (alertDotDip * 0.5f) * scale;
                        string dotHex = activeAlert.Priority switch
                        {
                            AlertPriority.Critical => tokens.AlertCriticalHex,
                            AlertPriority.High => tokens.AlertWarningHex,
                            _ => tokens.AccentHex,
                        };

                        renderContext.DrawCircle(
                            item.BoundsPx.X + dotRadiusPx,
                            midY,
                            dotRadiusPx,
                            dotHex,
                            1f);

                        float textX = item.BoundsPx.X + ((alertDotDip + alertDotGapDip) * scale);
                        renderContext.DrawText(
                            alertTitle!,
                            textX,
                            midY,
                            tokens.TextPrimaryHex,
                            1f,
                            tokens.BaseFontSizeDip,
                            600,
                            tabularNumerals: false);

                        if (alertSubtitle is not null)
                        {
                            float subtitleX = textX + ((alertTitleWidthDip + alertSubtitleGapDip) * scale);
                            renderContext.DrawText(
                                alertSubtitle,
                                subtitleX,
                                midY,
                                tokens.TextSecondaryHex,
                                0.90f,
                                tokens.BaseFontSizeDip,
                                tokens.FontWeight,
                                tokens.UseTabularNumerals);
                        }

                        continue;
                    }

                    if (moduleMap.TryGetValue(item.Id, out IRunicModule? module))
                    {
                        module.Render(renderContext, item.BoundsPx);
                    }
                }
            },
            topOffsetPx,
            config.General.ItemGapDip,
            config.General.ShowZoneSeparators);

        instance.LastPillHitRect = frameResult.HitRectPx;
        instance.LastIslandHitRects = frameResult.HitRectsPx ?? (frameResult.HitRectPx.IsEmpty ? [] : [frameResult.HitRectPx]);
    }

    private void OnOverlayPointerEvent(OverlayInstance instance, PointerInput input)
    {
        if (_disposed)
        {
            return;
        }

        RunicConfig config = _configService.Current;
        OledHoverOnlyConfig oled = config.General.OledHoverOnly;

        if (input.Kind == PointerEventKind.Enter)
        {
            instance.IsPointerInside = true;
            instance.OledHideTimer.Stop();

            if (oled.Enabled && !instance.IsOledRevealed)
            {
                instance.OledRevealTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(0, oled.RevealDelayMs));
                instance.OledRevealTimer.Stop();
                if (oled.RevealDelayMs <= 0)
                {
                    OnOledRevealTick(instance);
                }
                else
                {
                    instance.OledRevealTimer.Start();
                }

                return;
            }

            _ = instance.HoverSpring.SetTarget(1f);
            UpdateHoveredModule(instance, input);
            instance.Window.SetPointerCursor(IsClickableAt(instance, input.X, input.Y));
            instance.NeedsPaint = true;
            _scheduler.NotifyMotionStarted();
            return;
        }

        if (input.Kind == PointerEventKind.Leave)
        {
            instance.IsPointerInside = false;
            instance.OledRevealTimer.Stop();

            _ = instance.HoverSpring.SetTarget(0f);
            _ = instance.PressSpring.SetTarget(0f);
            ClearHoveredModule(instance, input);
            instance.Window.SetPointerCursor(false);
            instance.NeedsPaint = true;
            _scheduler.NotifyMotionStarted();

            if (oled.Enabled && instance.IsOledRevealed && _alertQueue.ActiveAlert is null)
            {
                ScheduleOledHide(instance);
            }

            return;
        }

        if (input.Kind == PointerEventKind.Down)
        {
            AlertItem? activeAlert = _alertQueue.ActiveAlert;
            if (activeAlert is not null)
            {
                _alertQueue.Dismiss(activeAlert.Id);
                return;
            }

            _ = instance.PressSpring.SetTarget(1f);

            if (TryFindHitModule(instance, input.X, input.Y, out HostedModule? hit, out RectF hitRect))
            {
                PointerResult result = hit.Module.OnPointerEvent(input);
                if (result.RequestRepaint)
                {
                    instance.NeedsPaint = true;
                }

                if (input.Button == 0 && _alertQueue.ActiveAlert is null)
                {
                    _fileShelfPeekTimer.Stop();
                    _pendingPeek = null;
                    RectI anchor = BuildPopoverAnchor(instance, hitRect);
                    if (hit.Module is IPopoverModule popoverModule)
                    {
                        PopoverModuleRequested?.Invoke(popoverModule, instance.Monitor, anchor);
                    }
                    else if (hit.Module is DebugStatusModule)
                    {
                        DebugModuleClicked?.Invoke(instance.Monitor, anchor);
                    }
                }
            }

            instance.NeedsPaint = true;
            _scheduler.NotifyMotionStarted();
            return;
        }

        if (input.Kind == PointerEventKind.Wheel)
        {
            if (TryFindHitModule(instance, input.X, input.Y, out HostedModule? hit, out _, padY: 6f))
            {
                PointerResult result = hit.Module.OnPointerEvent(input);
                if (result.RequestRepaint)
                {
                    instance.NeedsPaint = true;
                    _scheduler.InvalidateRect(RectI.Empty);
                }
            }

            return;
        }

        if (input.Kind == PointerEventKind.Up)
        {
            _ = instance.PressSpring.SetTarget(0f);
            ForwardPointerToModules(instance, input);
            instance.NeedsPaint = true;
            _scheduler.NotifyMotionStarted();
            return;
        }

        if (input.Kind == PointerEventKind.Move)
        {
            UpdateHoveredModule(instance, input);
            instance.Window.SetPointerCursor(IsClickableAt(instance, input.X, input.Y));
            return;
        }

        ForwardPointerToModules(instance, input);
    }

    private bool IsClickableAt(OverlayInstance instance, float x, float y)
    {
        if (_alertQueue.ActiveAlert is not null)
        {
            return true;
        }

        return TryFindHitModule(instance, x, y, out HostedModule hit, out _)
            && hit.Module is IPopoverModule or DebugStatusModule;
    }

    private bool TryFindHitModule(
        OverlayInstance instance,
        float x,
        float y,
        out HostedModule hitModule,
        out RectF hitBoundsPx,
        float padX = 4f,
        float padY = 4f)
    {
        for (int i = 0; i < instance.Modules.Count; i++)
        {
            HostedModule hosted = instance.Modules[i];
            if (_alertQueue.ActiveAlert is not null && hosted.Zone == LayoutZone.Center)
            {
                continue;
            }

            if (instance.LastPlacements.TryGetValue(hosted.Module.Id, out RectF rect) && !rect.IsEmpty)
            {
                float minX = rect.X - padX;
                float maxX = rect.Right + padX;
                float minY = rect.Y - padY;
                float maxY = rect.Bottom + padY;
                if (x >= minX && x <= maxX && y >= minY && y <= maxY)
                {
                    hitModule = hosted;
                    hitBoundsPx = rect;
                    return true;
                }
            }
        }

        hitModule = null!;
        hitBoundsPx = RectF.Empty;
        return false;
    }

    private void UpdateHoveredModule(OverlayInstance instance, PointerInput input)
    {
        HostedModule? nextHit = TryFindHitModule(instance, input.X, input.Y, out HostedModule hit, out _)
            ? hit
            : null;
        string? nextHoveredId = nextHit?.Module.Id;
        string? previousHoveredId = instance.HoveredModuleId;

        if (!string.Equals(previousHoveredId, nextHoveredId, StringComparison.Ordinal))
        {
            if (previousHoveredId is not null)
            {
                HostedModule? prev = FindModuleById(instance, previousHoveredId);
                if (prev is not null)
                {
                    PointerResult leaveResult = prev.Module.OnPointerEvent(input with { Kind = PointerEventKind.Leave });
                    if (leaveResult.RequestRepaint)
                    {
                        instance.NeedsPaint = true;
                    }
                }
            }

            instance.HoveredModuleId = nextHoveredId;

            if (nextHit is not null)
            {
                PointerResult enterResult = nextHit.Module.OnPointerEvent(input with { Kind = PointerEventKind.Enter });
                if (enterResult.RequestRepaint)
                {
                    instance.NeedsPaint = true;
                }
            }

            if (instance.NeedsPaint)
            {
                _scheduler.InvalidateRect(RectI.Empty);
            }
        }
        else if (nextHit is not null && input.Kind == PointerEventKind.Move)
        {
            PointerResult moveResult = nextHit.Module.OnPointerEvent(input);
            if (moveResult.RequestRepaint)
            {
                instance.NeedsPaint = true;
                _scheduler.InvalidateRect(RectI.Empty);
            }
        }
    }

    private static void ClearHoveredModule(OverlayInstance instance, PointerInput input)
    {
        string? previousHoveredId = instance.HoveredModuleId;
        if (previousHoveredId is null)
        {
            return;
        }

        instance.HoveredModuleId = null;
        HostedModule? prev = FindModuleById(instance, previousHoveredId);
        if (prev is not null)
        {
            PointerResult result = prev.Module.OnPointerEvent(input with { Kind = PointerEventKind.Leave });
            if (result.RequestRepaint)
            {
                instance.NeedsPaint = true;
            }
        }
    }

    private static HostedModule? FindModuleById(OverlayInstance instance, string moduleId)
    {
        for (int i = 0; i < instance.Modules.Count; i++)
        {
            if (string.Equals(instance.Modules[i].Module.Id, moduleId, StringComparison.Ordinal))
            {
                return instance.Modules[i];
            }
        }

        return null;
    }

    private void ForwardPointerToModules(OverlayInstance instance, PointerInput input)
    {
        for (int i = 0; i < instance.Modules.Count; i++)
        {
            HostedModule hosted = instance.Modules[i];
            if (_alertQueue.ActiveAlert is not null && hosted.Zone == LayoutZone.Center)
            {
                continue;
            }

            PointerResult result = hosted.Module.OnPointerEvent(input);
            if (result.RequestRepaint)
            {
                instance.NeedsPaint = true;
            }
        }
    }

    private void OnOledRevealTick(OverlayInstance instance)
    {
        instance.OledRevealTimer.Stop();
        if (_disposed || !instance.IsPointerInside)
        {
            return;
        }

        instance.IsOledRevealed = true;
        _ = instance.HoverSpring.SetTarget(1f);
        instance.NeedsPaint = true;
        _scheduler.NotifyMotionStarted();
    }

    private void ScheduleOledHide(OverlayInstance instance)
    {
        int delayMs = Math.Max(200, _configService.Current.General.OledHoverOnly.HideDelayMs);
        instance.OledHideTimer.Interval = TimeSpan.FromMilliseconds(delayMs);
        instance.OledHideTimer.Stop();
        instance.OledHideTimer.Start();
    }

    private void OnOledHideTick(OverlayInstance instance)
    {
        instance.OledHideTimer.Stop();
        if (_disposed || instance.IsPointerInside || _alertQueue.ActiveAlert is not null)
        {
            return;
        }

        if (!_configService.Current.General.OledHoverOnly.Enabled)
        {
            return;
        }

        instance.IsOledRevealed = false;
        instance.NeedsPaint = true;
        _scheduler.InvalidateRect(RectI.Empty);
    }

    private void RequestPaintAll()
    {
        if (_disposed)
        {
            return;
        }

        foreach (OverlayInstance instance in _instances)
        {
            if (instance.IsVisible == true)
            {
                instance.NeedsPaint = true;
            }
        }

        _scheduler.InvalidateRect(RectI.Empty);
    }

    private void RequestPaintInstance(OverlayInstance instance)
    {
        if (_disposed)
        {
            return;
        }

        if (!_dispatcher.CheckAccess())
        {
            _ = _dispatcher.BeginInvoke(() => RequestPaintInstance(instance));
            return;
        }

        if (instance.IsVisible == true)
        {
            instance.NeedsPaint = true;
            _scheduler.InvalidateRect(RectI.Empty);
        }
    }

    private void OnOverlaySystemEvent(OverlaySystemEvent evt)
    {
        if (_disposed)
        {
            return;
        }

        if (evt.Kind is OverlaySystemEventKind.DisplayChanged
            or OverlaySystemEventKind.DpiChanged
            or OverlaySystemEventKind.WorkAreaChanged)
        {
            ScheduleEnvironmentRefresh(evt.Kind);
        }
    }

    private bool ShouldReserveAppBar(OverlayInstance instance, RunicConfig config)
    {
        if (_activeAnchorMode != BarAnchorMode.DockedAppBar)
        {
            return false;
        }

        if (config.General.OledHoverOnly.Enabled
            || _isPaused
            || _isWakeSettling
            || _powerState.IsSessionLocked
            || _powerState.IsSystemSuspended
            || (config.General.PauseOnBatterySaver && _powerState.IsBatterySaverActive))
        {
            return false;
        }

        bool hiddenByFullscreen =
            config.General.HideInFullscreen
            && _fullscreenState.IsFullscreen
            && (_fullscreenState.MonitorHandle == 0 || _fullscreenState.MonitorHandle == instance.Monitor.Handle);

        return !hiddenByFullscreen;
    }

    private void ConfigureWindowBounds(OverlayInstance instance, RunicConfig config)
    {
        MonitorSnapshot monitor = instance.Monitor;
        float dpi = monitor.DpiScale;
        BarShapeMode shapeMode = config.General.ShapeMode;
        int barHeightPx = Math.Max(24, (int)Math.Round(config.General.BarHeightDip * dpi));
        int topOffsetPx = shapeMode is BarShapeMode.TopNotch or BarShapeMode.DockedBar
            ? 0
            : Math.Max(0, (int)Math.Round(config.General.TopOffsetDip * dpi));
        int bottomGapPx = shapeMode == BarShapeMode.DockedBar
            ? 0
            : Math.Max(0, (int)Math.Round(config.General.BottomGapDip * dpi));
        int shadowPadPx = shapeMode is BarShapeMode.FloatingPill or BarShapeMode.SegmentedIslands
            ? Math.Max(4, (int)Math.Round(8f * dpi))
            : 0;

        if (ShouldReserveAppBar(instance, config))
        {
            int reservedHeightPx = topOffsetPx + barHeightPx + bottomGapPx;
            instance.Window.ConfigureMode(BarAnchorMode.DockedAppBar, reservedHeightPx);
        }
        else
        {
            instance.Window.ConfigureMode(BarAnchorMode.FloatingPill, barHeightPx);

            // TopNotch and OLED hover-only hug the monitor top edge so ears/wake strip sit at Y=0.
            bool hugTopEdge = config.General.OledHoverOnly.Enabled || shapeMode == BarShapeMode.TopNotch;
            int winY = hugTopEdge ? monitor.MonitorBounds.Y : monitor.MonitorBounds.Y + topOffsetPx;
            int winHeight = hugTopEdge
                ? barHeightPx + topOffsetPx + (shadowPadPx * 2)
                : barHeightPx + (shadowPadPx * 2);

            RectI floatingBounds = new(
                monitor.MonitorBounds.X,
                winY,
                monitor.MonitorBounds.Width,
                winHeight);
            instance.Window.SetWindowBounds(floatingBounds);
        }
    }

    private static bool ShouldReduceMotion(RunicConfig config) =>
        config.Animation.RespectSystemReducedMotion && !SystemParameters.ClientAreaAnimation;

    private static (float Stiffness, bool Instant) ComputeInteractionSpringParams(RunicConfig config, bool reducedMotion)
    {
        int durationMs = config.Animation.HoverExpandDurationMs;
        bool instant = reducedMotion || durationMs <= 0;
        float speedScale = durationMs > 0
            ? Math.Clamp(180f / durationMs, 0.35f, 3.0f)
            : 1f;
        float stiffness = Math.Clamp(config.Animation.SpringStiffness * speedScale, 50f, 1500f);
        return (stiffness, instant);
    }

    private static void ConfigureInteractionSprings(SpringTrack hoverSpring, SpringTrack pressSpring, RunicConfig config, bool reducedMotion)
    {
        (float stiffness, bool instant) = ComputeInteractionSpringParams(config, reducedMotion);
        hoverSpring.Configure(stiffness, config.Animation.SpringDamping, config.Animation.SpringMass, instant);
        pressSpring.Configure(stiffness, config.Animation.SpringDamping, config.Animation.SpringMass, instant);
    }

    private OverlayInstance? FindByDeviceName(string deviceName)
    {
        for (int i = 0; i < _instances.Count; i++)
        {
            if (string.Equals(_instances[i].Monitor.DeviceName, deviceName, StringComparison.Ordinal))
            {
                return _instances[i];
            }
        }

        return null;
    }

    private void DisposeInstanceModulesSafe(OverlayInstance instance)
    {
        for (int i = 0; i < instance.Modules.Count; i++)
        {
            IRunicModule module = instance.Modules[i].Module;
            string modId = module.Id;
            try
            {
                ValueTask disposeTask = module.DisposeAsync();
                if (!disposeTask.IsCompletedSuccessfully)
                {
                    _ = ObserveDisposeFaultAsync(disposeTask, modId);
                }
            }
            catch (Exception ex) when (!IsFatalException(ex))
            {
                _logger.LogError(ex, "Stage=OverlayManager.DisposeModule({ModuleId}) threw synchronously.", modId);
            }
        }

        instance.Modules.Clear();
    }

    private async Task ObserveDisposeFaultAsync(ValueTask disposeTask, string moduleId)
    {
        try
        {
            await disposeTask.ConfigureAwait(false);
        }
        catch (Exception ex) when (!IsFatalException(ex))
        {
            _logger.LogError(ex, "Stage=OverlayManager.DisposeModule({ModuleId}) faulted asynchronously.", moduleId);
        }
    }

    private void DetachAndDispose(OverlayInstance instance)
    {
        instance.OledRevealTimer.Stop();
        instance.OledHideTimer.Stop();

        DisposeInstanceModulesSafe(instance);
        _scheduler.UntrackSpring(instance.HoverSpring);
        _scheduler.UntrackSpring(instance.PressSpring);
        try
        {
            instance.Renderer.Dispose();
        }
        catch (Exception ex) when (!IsFatalException(ex))
        {
            _logger.LogError(ex, "Stage=OverlayManager.DetachAndDispose.Renderer failed.");
        }

        try
        {
            instance.Window.Dispose();
        }
        catch (Exception ex) when (!IsFatalException(ex))
        {
            _logger.LogError(ex, "Stage=OverlayManager.DetachAndDispose.Window failed.");
        }
    }

    private static bool IsFatalException(Exception ex) =>
        ex is OutOfMemoryException or StackOverflowException or AccessViolationException;

    private void DisposeInstances()
    {
        foreach (OverlayInstance instance in _instances)
        {
            DetachAndDispose(instance);
        }

        _instances.Clear();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _themeProvider.ThemeChanged -= OnThemeChanged;
        _alertQueue.ActiveAlertChanged -= OnActiveAlertChanged;

        _envDebounceTimer.Stop();
        _wakeSettleTimer.Stop();
        _alertExpiryTimer.Stop();
        _fileShelfPeekTimer.Stop();
        _topmostGuardTimer.Stop();

        _scheduler.StateChanged -= OnSchedulerStateChanged;
        _scheduler.Dispose();
        DisposeInstances();
        _appBarController.UnregisterAllSafe();
    }

    private sealed class HostModuleContext(
        OverlayManager owner,
        OverlayInstance instance,
        IReadOnlyDictionary<string, string> settings) : IModuleContext
    {
        public string MonitorDeviceName => instance.Monitor.DeviceName;
        public IThemeProvider Theme => owner._themeProvider;
        public IReadOnlyDictionary<string, string> Settings { get; } = settings;
        public float CurrentFps => owner._scheduler.CurrentFps;
        public long WorkingSetBytes => Environment.WorkingSet;

        public void RequestInvalidate() => owner.RequestPaintInstance(instance);

        public IDisposable RequestAnimationLease(string reason) => owner._scheduler.AcquireAnimationLease(reason);

        public IDisposable EnqueueAlert(AlertItem alert) => owner._alertQueue.Enqueue(alert);
    }

    private sealed record HostedModule(IRunicModule Module, LayoutZone Zone, int Order);

    private sealed class OverlayInstance(
        LayeredOverlayWindow window,
        SkiaOverlaySurfaceRenderer renderer,
        MonitorSnapshot monitor,
        SpringTrack hoverSpring,
        SpringTrack pressSpring,
        DispatcherTimer oledRevealTimer,
        DispatcherTimer oledHideTimer,
        bool isOledRevealed)
    {
        public LayeredOverlayWindow Window { get; } = window;
        public SkiaOverlaySurfaceRenderer Renderer { get; } = renderer;
        public MonitorSnapshot Monitor { get; set; } = monitor;
        public SpringTrack HoverSpring { get; } = hoverSpring;
        public SpringTrack PressSpring { get; } = pressSpring;
        public DispatcherTimer OledRevealTimer { get; } = oledRevealTimer;
        public DispatcherTimer OledHideTimer { get; } = oledHideTimer;
        public List<HostedModule> Modules { get; } = [];
        public Dictionary<string, RectF> LastPlacements { get; } = new(StringComparer.Ordinal);
        public RectI LastPillHitRect { get; set; } = RectI.Empty;
        public IReadOnlyList<RectI> LastIslandHitRects { get; set; } = [];
        public bool IsOledRevealed { get; set; } = isOledRevealed;
        public bool IsPointerInside { get; set; }
        public string? HoveredModuleId { get; set; }
        public bool? IsVisible { get; set; }
        public bool NeedsPaint { get; set; }
    }
}
