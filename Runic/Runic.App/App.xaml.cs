using System.Diagnostics.CodeAnalysis;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Runic.App.Diagnostics;
using Runic.App.Hosting;
using Runic.App.Plugins;
using Runic.Config;
using Runic.Core.Contracts;
using Runic.Core.Events;
using Runic.Core.Plugins;
using Runic.Core.State;
using Runic.Platform.Win32.AppBar;
using Runic.Platform.Win32.Diagnostics;
using Runic.Platform.Win32.Hooks;
using Runic.Platform.Win32.Monitors;
using Runic.Platform.Win32.NativeBridge;
using Runic.Platform.Win32.Services;
using Runic.Platform.Win32.Tray;
using Runic.Rendering.Painting;

namespace Runic.App;

[SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable",
    Justification = "_singleInstanceMutex is explicitly disposed in OnExit.")]

public partial class App : Application
{
    private const string SingleInstanceMutexName = @"Local\Runic.SingleInstance.Mutex";

    private Mutex? _singleInstanceMutex;
    private bool _ownsMutex;
    private ServiceProvider? _serviceProvider;
    private CrashGuards? _crashGuards;
    private RunicHost? _host;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        NativeFaultLog.RegisterSink(static (stage, message, ex) =>
            RollingFileLoggerProvider.WriteImmediate("Error", stage, message, ex));
        RollingFileLoggerProvider.WriteImmediate(
            "Information",
            "App",
            $"Runic starting (PID={Environment.ProcessId}, Args='{string.Join(" ", e.Args)}', ShutdownMode={ShutdownMode}).");

        _singleInstanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out _ownsMutex);
        if (!_ownsMutex)
        {
            RollingFileLoggerProvider.WriteImmediate(
                "Warning",
                "App",
                "Another Runic instance already owns the single-instance mutex; exiting with code 0.");
            Shutdown(0);
            return;
        }

        SessionEnding += OnAppSessionEnding;

        ServiceCollection services = new();
        ConfigureServices(services);
        _serviceProvider = services.BuildServiceProvider();

        _crashGuards = _serviceProvider.GetRequiredService<CrashGuards>();
        _crashGuards.Install(this);

        _host = _serviceProvider.GetRequiredService<RunicHost>();
        _ = StartHostSafeAsync(_host, _serviceProvider.GetRequiredService<ILogger<App>>());
    }

    private static void OnAppSessionEnding(object sender, SessionEndingCancelEventArgs e)
    {
        _ = sender;
        RollingFileLoggerProvider.WriteImmediate(
            "Warning",
            "App",
            $"Windows SessionEnding received (Reason={e.ReasonSessionEnding}).");
    }

    private async Task StartHostSafeAsync(RunicHost host, ILogger<App> logger)
    {
        try
        {
            await host.StartAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            RollingFileLoggerProvider.WriteImmediate("Critical", "App.StartHost", "Fatal error during Runic host startup.", ex);
            logger.LogCritical(ex, "Fatal error during Runic host startup.");
            _serviceProvider?.GetService<IAppBarCleanupGuard>()?.UnregisterAllSafe();
            Shutdown(1);
        }
    }

    private void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<ILoggerProvider, RollingFileLoggerProvider>();
        services.AddLogging(builder =>
        {
            builder.ClearProviders();
            builder.SetMinimumLevel(LogLevel.Information);
        });

        services.AddSingleton<Application>(this);

        // Core services
        services.AddSingleton<IEventBus, EventBus>();
        services.AddSingleton<PriorityAlertQueue>();

        // Config & theme
        services.AddSingleton<RunicConfigService>();
        services.AddSingleton<IConfigService>(sp => sp.GetRequiredService<RunicConfigService>());
        services.AddSingleton<RunicThemeProvider>();
        services.AddSingleton<IThemeProvider>(sp => sp.GetRequiredService<RunicThemeProvider>());

        // Win32 platform & Rust-ready INativeEngine stubs
        services.AddSingleton<ITrayIconService, NativeTrayIconService>();
        services.AddSingleton<IMonitorProvider, Win32MonitorProvider>();
        services.AddSingleton<AppBarController>();
        services.AddSingleton<IAppBarCleanupGuard>(sp => sp.GetRequiredService<AppBarController>());
        services.AddSingleton<IFullscreenDetector, FullscreenDetectorService>();
        services.AddSingleton<ISystemLifecycleWatcher, SystemLifecycleWatcher>();
        services.AddSingleton<GlobalHotkeyManager>();
        services.AddSingleton<IAudioSpectrumProvider, StubAudioSpectrumProvider>();
        services.AddSingleton<IScreenCaptureProvider, StubScreenCaptureProvider>();
        services.AddSingleton<IHardwareSensorProvider, StubHardwareSensorProvider>();
        services.AddSingleton<IFileConversionProvider, StubFileConversionProvider>();

        // Shared event-driven OS services
        services.AddSingleton<IMediaService, Win32MediaService>();
        services.AddSingleton<IAudioService, Win32AudioService>();
        services.AddSingleton<IBatteryService, Win32BatteryService>();
        services.AddSingleton<INetworkService, Win32NetworkService>();
        services.AddSingleton<IPrivacyIndicatorService, Win32PrivacyIndicatorService>();
        services.AddSingleton<IActiveWindowService, Win32ActiveWindowService>();
        services.AddSingleton<IClipboardService, Win32ClipboardService>();
        services.AddSingleton<FileShelfService>();
        services.AddSingleton<IFileShelfService>(sp => sp.GetRequiredService<FileShelfService>());
        services.AddSingleton<IBrightnessService, Win32BrightnessService>();
        services.AddSingleton<IMicService, Win32MicService>();
        services.AddSingleton<IBluetoothBatteryService, Win32BluetoothBatteryService>();
        services.AddSingleton<IPowerActionService, Win32PowerActionService>();
        services.AddSingleton<ISystemInfoService, Win32SystemInfoService>();
        services.AddSingleton<IAudioEffectsService, ManagedAudioEffectsStub>();
        services.AddSingleton<ILyricsService, Win32LyricsService>();
        services.AddSingleton<IWallpaperAccentService>(_ =>
            new Win32WallpaperAccentService(WallpaperAccentExtractor.ExtractFromFile));

        // Track C services
        services.AddSingleton<ISystemStatsService, Win32SystemStatsService>();
        services.AddSingleton<IWeatherService, OpenMeteoWeatherService>();
        services.AddSingleton<ITaskStoreService, JsonTaskStoreService>();
        services.AddSingleton<INotesService, JsonNotesService>();
        services.AddSingleton<IAiAgentStatusService, FileWatchAiAgentStatusService>();
        services.AddSingleton<ILocalServerService, Win32LocalServerService>();
        services.AddSingleton<ICaptureController, Win32ScreenCaptureService>();
        services.AddSingleton<INotificationInboxService, NotificationInboxService>();
        services.AddSingleton<IWebDrawerService, Win32WebDrawerService>();
        services.AddSingleton<IAppLauncherService, Win32AppLauncherService>();
        services.AddSingleton<ISearchService>(sp => new Win32SearchService(
            sp.GetRequiredService<IFileShelfService>(),
            sp.GetRequiredService<IClipboardService>(),
            sp.GetRequiredService<IPowerActionService>(),
            sp.GetRequiredService<ICaptureController>(),
            () => sp.GetRequiredService<RunicHost>().OpenCustomizer()));

        // Rendering & fonts
        services.AddSingleton<CustomFontCache>();
        services.AddSingleton<IFontLibraryService>(sp => sp.GetRequiredService<CustomFontCache>());
        services.AddSingleton<ThemePainter>(sp => new ThemePainter(sp.GetRequiredService<CustomFontCache>()));

        // App orchestration, plugins & diagnostics
        services.AddSingleton<IPluginLoader, PluginLoaderService>();
        services.AddSingleton<PopoverManager>();
        services.AddSingleton<IPopoverHost>(sp => sp.GetRequiredService<PopoverManager>());
        services.AddSingleton<OverlayManager>();
        services.AddSingleton<CrashGuards>();
        services.AddSingleton<RunicHost>();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        RollingFileLoggerProvider.WriteImmediate(
            "Information",
            "App",
            $"Runic OnExit invoked (ExitCode={e.ApplicationExitCode}, OwnsMutex={_ownsMutex}).");

        SessionEnding -= OnAppSessionEnding;
        _host?.Dispose();
        _crashGuards?.Dispose();
        _serviceProvider?.Dispose();
        NativeFaultLog.RegisterSink(null);

        if (_ownsMutex && _singleInstanceMutex is not null)
        {
            _singleInstanceMutex.ReleaseMutex();
        }

        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }
}
