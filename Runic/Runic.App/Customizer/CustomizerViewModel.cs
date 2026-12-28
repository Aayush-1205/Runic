using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;
using Microsoft.Extensions.Logging;
using Runic.Config;
using Runic.Config.Defaults;
using Runic.Config.Schema;
using Runic.Core.Contracts;
using Runic.Core.Models;
using Runic.Core.Plugins;
using Runic.Platform.Win32.Hooks;
using Runic.Rendering.Painting;

namespace Runic.App.Customizer;

internal sealed record RuneDescriptor(
    string Id,
    string DisplayName,
    string Description,
    LayoutZone DefaultZone,
    string Category,
    string BadgeHex,
    bool IsExternal = false,
    string? Version = null,
    string? Author = null,
    PluginLoadStatus Status = PluginLoadStatus.Loaded,
    string? ErrorMessage = null,
    IReadOnlyList<PluginSettingDescriptor>? SettingsSchema = null);

internal sealed record EngineStatusEntry(string DisplayName, string EngineId, string BackendName, bool IsAvailable);

internal sealed record StagedChangeItem(
    string Key,
    string Category,
    string Label,
    string Summary,
    bool IsSelected,
    Func<RunicConfig, RunicConfig, RunicConfig> ApplyToCommitted);

internal sealed record HotkeyBindingEntry(
    string ModuleId,
    string DisplayName,
    string ActionLabel,
    string Gesture,
    string? ConflictReason);

/// <summary>
/// Explicit staged-draft ViewModel for Runic Customizer.
/// Mutations update Draft only; nothing writes to config.json or reloads the live bar
/// until the user commits selected changes via ApplySelectedAsync().
/// </summary>
internal sealed class CustomizerViewModel
{
    public static readonly IReadOnlyList<RuneDescriptor> KnownRunes =
    [
        new("runic.activewindow", "Active Window", "Focused app name and truncated title with zero polling.", LayoutZone.Left, "Shell", "#38BDF8"),
        new("runic.clock", "Clock & Calendar", "Tabular clock with minute-boundary wakes, world clocks, and month-grid popover.", LayoutZone.Right, "System", "#6CA6FF"),
        new("runic.volume", "Volume", "Standalone speaker icon with live % or Muted readout, wheel scroll, and audio flyout.", LayoutZone.Right, "System", "#38BDF8"),
        new("runic.battery", "Battery", "Semantic-colored battery icon with live % readout (auto-hidden on desktops).", LayoutZone.Right, "System", "#22C55E"),
        new("runic.system", "System Status", "Network/Wi-Fi icon, muted mic indicator, privacy dot, and Quick Controls panel.", LayoutZone.Right, "System", "#84CC16"),
        new("runic.media", "Live Media Pill", "SMTC now-playing pill with lazy album art, lyrics, visualizer, and transport popover.", LayoutZone.Center, "Media", "#FB923C"),
        new("runic.clipboard", "Clipboard History", "Privacy-aware clipboard history with text, images, files, and hex color swatches.", LayoutZone.Right, "Productivity", "#65A30D"),
        new("runic.fileshelf", "File Shelf", "Path-only drop zone for quick Open, Reveal in Explorer, and Add File.", LayoutZone.Right, "Productivity", "#FBBF24"),
        new("runic.cpu", "CPU Usage", "Standalone CPU pill with pinnable utilization area graph and freq/core cards.", LayoutZone.Left, "Telemetry", "#F59E0B"),
        new("runic.ram", "Memory Usage", "Standalone RAM pill with pinnable area graph and used/cached/swap cards.", LayoutZone.Left, "Telemetry", "#65A30D"),
        new("runic.gpu", "GPU Usage", "Standalone GPU pill with pinnable area graph and VRAM/shared memory cards.", LayoutZone.Left, "Telemetry", "#EA580C"),
        new("runic.traffic", "Network Traffic", "Live ↓/↑ rate pill with persistent Session/Today/All-Time totals popover.", LayoutZone.Left, "Telemetry", "#A3AAA2"),
        new("runic.stats", "System Stats (Grouped)", "Combined telemetry pill opening a tabbed CPU, RAM, GPU, and Traffic dialog.", LayoutZone.Left, "Telemetry", "#84CC16"),
        new("runic.weather", "Weather", "Open-Meteo current conditions with vector icons and 3-day forecast.", LayoutZone.Left, "Telemetry", "#FDE047"),
        new("runic.timer", "Timer & Pomodoro", "Zero-drift countdown timer with Pomodoro presets and completion alert.", LayoutZone.Center, "Productivity", "#FB923C"),
        new("runic.tasks", "Tasks & Reminders", "Quick task list with +15m/+1h due chips, reminders, and snooze.", LayoutZone.Right, "Productivity", "#D97706"),
        new("runic.notes", "Quick Notes", "Debounced scratchpad saved automatically to %APPDATA%\\Runic\\notes.md.", LayoutZone.Right, "Productivity", "#FDE047"),
        new("runic.aiagent", "AI Agent Status", "Hybrid task card feed combining agent-status.json watcher + IDE/CLI detection.", LayoutZone.Left, "Developer", "#F59E0B"),
        new("runic.servers", "Dev Servers", "Running localhost server cards with HTTP probing, runtime badges, Copy URL, and guarded Stop.", LayoutZone.Left, "Developer", "#65A30D"),
        new("runic.capture", "Screen Capture", "Screenshot snipping and recording toggle with active recording dot.", LayoutZone.Right, "Media", "#EA580C"),
        new("runic.notifications", "Notifications Inbox", "Captured alert inbox with unread badge, snooze, dismiss, and clear.", LayoutZone.Right, "System", "#F59E0B"),
        new("runic.webdrawer", "Web Drawer", "Horizontal tinted site tile grid with cached favicons, filters, and inline Add/Edit.", LayoutZone.Right, "Shell", "#A3AAA2"),
        new("runic.launcher", "App Launcher", "Preset-based 2-column quick app and URL launcher grid.", LayoutZone.Left, "Shell", "#84CC16"),
        new("runic.power", "Power Pill", "Lock, Sleep, Hibernate, Sign Out, Restart, and Shut Down with confirm guard.", LayoutZone.Right, "System", "#DC2626"),
        new("debug.status", "Debug Status", "Diagnostic proof-of-life status rune with RAM/FPS hover readout.", LayoutZone.Left, "Developer", "#8C958E"),
    ];

    private readonly RunicConfigService _configService;
    private readonly IThemeProvider _themeProvider;
    private readonly IPluginLoader _pluginLoader;
    private readonly IFontLibraryService _fontLibraryService;
    private readonly IWallpaperAccentService _wallpaperAccentService;
    private readonly GlobalHotkeyManager _hotkeyManager;
    private readonly IReadOnlyList<INativeEngine> _nativeEngines;
    private readonly Dispatcher _dispatcher;
    private readonly ILogger? _logger;
    private readonly HashSet<string> _skippedKeys = new(StringComparer.Ordinal);

    private RunicConfig _committed;
    private RunicConfig _draft;
    private CustomizerPreferences _prefs;
    private bool _suppressExternalReload;
    private bool _isApplying;
    private bool _closed;

    public event Action<string, bool>? StatusChanged;
    public event Action<RunicConfig>? ExternalConfigSynced;
    public event Action<ThemeTokens>? ThemeUpdated;
    public event Action? PluginsUpdated;
    public event Action? DraftChanged;
    public event Action<CustomizerPreferences>? PreferencesChanged;
    public event Action? HotkeyConflictsUpdated;

    public RunicConfig Committed => _committed;
    public RunicConfig Draft => _draft;
    public CustomizerPreferences Preferences => _prefs;
    public bool IsDarkMode => _themeProvider.ActiveTokens.IsDarkMode;
    public string ConfigDirectoryPath => _configService.ConfigDirectoryPath;
    public string ConfigFilePath => _configService.ConfigFilePath;
    public string PluginsDirectoryPath => _pluginLoader.PluginsDirectoryPath;
    public string LogsFilePath => Path.Combine(_configService.ConfigDirectoryPath, "logs", "runic.log");
    public string FontsDirectoryPath => Path.Combine(_configService.ConfigDirectoryPath, "fonts");

    public CustomizerViewModel(
        RunicConfigService configService,
        IThemeProvider themeProvider,
        IPluginLoader pluginLoader,
        IFontLibraryService fontLibraryService,
        IWallpaperAccentService wallpaperAccentService,
        Dispatcher dispatcher,
        IAudioSpectrumProvider audioSpectrumProvider,
        IScreenCaptureProvider screenCaptureProvider,
        IHardwareSensorProvider hardwareSensorProvider,
        IFileConversionProvider fileConversionProvider,
        GlobalHotkeyManager hotkeyManager,
        ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(configService);
        ArgumentNullException.ThrowIfNull(themeProvider);
        ArgumentNullException.ThrowIfNull(pluginLoader);
        ArgumentNullException.ThrowIfNull(fontLibraryService);
        ArgumentNullException.ThrowIfNull(wallpaperAccentService);
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(hotkeyManager);

        _configService = configService;
        _themeProvider = themeProvider;
        _pluginLoader = pluginLoader;
        _fontLibraryService = fontLibraryService;
        _wallpaperAccentService = wallpaperAccentService;
        _dispatcher = dispatcher;
        _hotkeyManager = hotkeyManager;
        _logger = logger;
        _committed = configService.Current;
        _draft = configService.Current;
        _prefs = CustomizerPreferencesStore.Load();
        _nativeEngines = [audioSpectrumProvider, screenCaptureProvider, hardwareSensorProvider, fileConversionProvider];

        _configService.Changed += OnExternalConfigChanged;
        _themeProvider.ThemeChanged += OnThemeChanged;
        _pluginLoader.PluginsChanged += OnPluginsChanged;
        _hotkeyManager.ConflictsChanged += OnHotkeyConflictsChanged;
    }

    // ------------------------------------------------------------------
    // Customizer UI Preferences (zero bar reload / zero pending changes)
    // ------------------------------------------------------------------
    public void SetCustomizerTheme(string themeName)
    {
        string normalized = themeName switch
        {
            "Light Parchment-Stone" => "Light Parchment-Stone",
            "Follow Bar Theme" => "Follow Bar Theme",
            _ => "Stone Core",
        };
        if (string.Equals(_prefs.CustomizerTheme, normalized, StringComparison.Ordinal))
        {
            return;
        }

        _prefs = _prefs with { CustomizerTheme = normalized };
        CustomizerPreferencesStore.Save(_prefs);
        PreferencesChanged?.Invoke(_prefs);
    }

    public void SetModuleSettingsView(string viewMode)
    {
        string normalized = string.Equals(viewMode, "Inline", StringComparison.OrdinalIgnoreCase) ? "Inline" : "Drawer";
        if (string.Equals(_prefs.ModuleSettingsView, normalized, StringComparison.Ordinal))
        {
            return;
        }

        _prefs = _prefs with { ModuleSettingsView = normalized };
        CustomizerPreferencesStore.Save(_prefs);
        PreferencesChanged?.Invoke(_prefs);
    }

    public void SetLivePreviewExpanded(bool expanded)
    {
        if (_prefs.LivePreviewExpanded == expanded)
        {
            return;
        }

        _prefs = _prefs with { LivePreviewExpanded = expanded };
        CustomizerPreferencesStore.Save(_prefs);
        PreferencesChanged?.Invoke(_prefs);
    }

    // ------------------------------------------------------------------
    // Draft Mutation & Selective Staging
    // ------------------------------------------------------------------
    public void UpdateDraft(Func<RunicConfig, RunicConfig> mutator)
    {
        ArgumentNullException.ThrowIfNull(mutator);
        if (_closed)
        {
            return;
        }

        _draft = mutator(_draft);
        PruneSkippedKeys();
        DraftChanged?.Invoke();
    }

    public void SetChangeSelected(string key, bool selected)
    {
        if (selected)
        {
            _ = _skippedKeys.Remove(key);
        }
        else
        {
            _ = _skippedKeys.Add(key);
        }

        DraftChanged?.Invoke();
    }

    public void DiscardAll()
    {
        _draft = _committed;
        _skippedKeys.Clear();
        DraftChanged?.Invoke();
        StatusChanged?.Invoke("Discarded all staged changes.", false);
    }

    public async Task<int> ApplySelectedAsync()
    {
        if (_closed || _isApplying)
        {
            return 0;
        }

        IReadOnlyList<StagedChangeItem> changes = GetStagedChanges();
        List<StagedChangeItem> selected = [.. changes.Where(c => c.IsSelected)];
        if (selected.Count == 0)
        {
            return 0;
        }

        _isApplying = true;
        _suppressExternalReload = true;
        try
        {
            RunicConfig merged = _committed;
            for (int i = 0; i < selected.Count; i++)
            {
                merged = selected[i].ApplyToCommitted(merged, _draft);
            }

            _ = await _configService.SaveAsync(merged).ConfigureAwait(true);
            _committed = _configService.Current;

            if (selected.Count == changes.Count)
            {
                _draft = _committed;
                _skippedKeys.Clear();
            }
            else
            {
                // Keep unselected draft values intact while advancing committed baseline.
                RunicConfig nextDraft = _committed;
                for (int i = 0; i < changes.Count; i++)
                {
                    if (!changes[i].IsSelected)
                    {
                        nextDraft = changes[i].ApplyToCommitted(nextDraft, _draft);
                    }
                }

                _draft = nextDraft;
            }

            DraftChanged?.Invoke();
            StatusChanged?.Invoke(
                string.Create(CultureInfo.InvariantCulture, $"Applied {selected.Count} change(s) to Runic bar."),
                false);
            return selected.Count;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            _logger?.LogError(ex, "Stage=CustomizerViewModel.ApplySelectedAsync failed while committing {Count} staged change(s).", selected.Count);
            StatusChanged?.Invoke($"Apply failed: {ex.Message}", true);
            return 0;
        }
        finally
        {
            _suppressExternalReload = false;
            _isApplying = false;
        }
    }

    public static BarShapeMode GetEffectiveShapeMode(RunicConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return config.General.ShapeMode;
    }

    public static string GetShapeDisplayName(BarShapeMode mode) => mode switch
    {
        BarShapeMode.FloatingPill => "Floating Pill",
        BarShapeMode.TopNotch => "Top Notch",
        BarShapeMode.DockedBar => "Docked Bar",
        BarShapeMode.SegmentedIslands => "Segmented Islands",
        _ => mode.ToString(),
    };

    public IReadOnlyList<StagedChangeItem> GetStagedChanges()
    {
        List<StagedChangeItem> list = [];
        RunicConfig c = _committed;
        RunicConfig d = _draft;

        void AddIfDiff(bool different, string key, string category, string label, string summary, Func<RunicConfig, RunicConfig, RunicConfig> apply)
        {
            if (different)
            {
                list.Add(new StagedChangeItem(key, category, label, summary, !_skippedKeys.Contains(key), apply));
            }
        }

        // General & Geometry
        AddIfDiff(c.General.ShapeMode != d.General.ShapeMode, "gen.shape", "Layout", "Bar Shape", $"{c.General.ShapeMode} -> {d.General.ShapeMode}",
            static (b, src) => b with { General = b.General with { ShapeMode = src.General.ShapeMode } });
        AddIfDiff(c.General.AnchorMode != d.General.AnchorMode, "gen.anchor", "Behavior", "Screen Space",
            d.General.AnchorMode == BarAnchorMode.DockedAppBar ? "Reserve top space (push windows down)" : "Float over windows",
            static (b, src) => b with { General = b.General with { AnchorMode = src.General.AnchorMode } });
        AddIfDiff(c.General.MonitorTarget != d.General.MonitorTarget, "gen.monitor", "Behavior", "Monitor Target", $"{c.General.MonitorTarget} -> {d.General.MonitorTarget}",
            static (b, src) => b with { General = b.General with { MonitorTarget = src.General.MonitorTarget } });
        AddIfDiff(c.General.AlwaysOnTop != d.General.AlwaysOnTop, "gen.top", "Behavior", "Always On Top", d.General.AlwaysOnTop ? "Overlay every window" : "Normal z-order",
            static (b, src) => b with { General = b.General with { AlwaysOnTop = src.General.AlwaysOnTop } });
        AddIfDiff(c.General.HideInFullscreen != d.General.HideInFullscreen, "gen.fs", "Behavior", "Hide in Fullscreen", BoolSummary(d.General.HideInFullscreen),
            static (b, src) => b with { General = b.General with { HideInFullscreen = src.General.HideInFullscreen } });
        AddIfDiff(c.General.PauseOnBatterySaver != d.General.PauseOnBatterySaver, "gen.bat", "Behavior", "Pause on Battery Saver", BoolSummary(d.General.PauseOnBatterySaver),
            static (b, src) => b with { General = b.General with { PauseOnBatterySaver = src.General.PauseOnBatterySaver } });
        AddIfDiff(c.General.StartWithWindows != d.General.StartWithWindows, "gen.startup", "Advanced", "Launch at Startup", BoolSummary(d.General.StartWithWindows),
            static (b, src) => b with { General = b.General with { StartWithWindows = src.General.StartWithWindows } });
        AddIfDiff(c.General.ShowTrayIcon != d.General.ShowTrayIcon, "gen.tray", "Advanced", "Show Tray Icon", BoolSummary(d.General.ShowTrayIcon),
            static (b, src) => b with { General = b.General with { ShowTrayIcon = src.General.ShowTrayIcon } });
        AddIfDiff(!string.Equals(c.General.LogLevel, d.General.LogLevel, StringComparison.OrdinalIgnoreCase), "gen.log", "Advanced", "Log Level", $"{c.General.LogLevel} -> {d.General.LogLevel}",
            static (b, src) => b with { General = b.General with { LogLevel = src.General.LogLevel } });

        AddIfDiff(FloatDiff(c.General.BarHeightDip, d.General.BarHeightDip), "geo.h", "Layout", "Bar Height", $"{FormatFloat(c.General.BarHeightDip)} -> {FormatFloat(d.General.BarHeightDip)} dp",
            static (b, src) => b with { General = b.General with { BarHeightDip = src.General.BarHeightDip } });
        AddIfDiff(FloatDiff(c.General.TopOffsetDip, d.General.TopOffsetDip), "geo.top", "Layout", "Top Offset", $"{FormatFloat(c.General.TopOffsetDip)} -> {FormatFloat(d.General.TopOffsetDip)} dp",
            static (b, src) => b with { General = b.General with { TopOffsetDip = src.General.TopOffsetDip } });
        AddIfDiff(FloatDiff(c.General.BottomGapDip, d.General.BottomGapDip), "geo.bgap", "Layout", "Bottom Gap", $"{FormatFloat(c.General.BottomGapDip)} -> {FormatFloat(d.General.BottomGapDip)} dp",
            static (b, src) => b with { General = b.General with { BottomGapDip = src.General.BottomGapDip } });
        AddIfDiff(FloatDiff(c.General.HorizontalPaddingDip, d.General.HorizontalPaddingDip), "geo.pad", "Layout", "Horizontal Padding", $"{FormatFloat(c.General.HorizontalPaddingDip)} -> {FormatFloat(d.General.HorizontalPaddingDip)} dp",
            static (b, src) => b with { General = b.General with { HorizontalPaddingDip = src.General.HorizontalPaddingDip } });
        AddIfDiff(FloatDiff(c.General.IslandGapDip, d.General.IslandGapDip), "geo.igap", "Layout", "Island Gap", $"{FormatFloat(c.General.IslandGapDip)} -> {FormatFloat(d.General.IslandGapDip)} dp",
            static (b, src) => b with { General = b.General with { IslandGapDip = src.General.IslandGapDip } });
        AddIfDiff(FloatDiff(c.General.ItemGapDip, d.General.ItemGapDip), "geo.itemgap", "Layout", "Plugin Spacing", $"{FormatFloat(c.General.ItemGapDip)} -> {FormatFloat(d.General.ItemGapDip)} dp",
            static (b, src) => b with { General = b.General with { ItemGapDip = src.General.ItemGapDip } });
        AddIfDiff(FloatDiff(c.General.ZoneGapDip, d.General.ZoneGapDip), "geo.zgap", "Layout", "Zone Gap", $"{FormatFloat(c.General.ZoneGapDip)} -> {FormatFloat(d.General.ZoneGapDip)} dp",
            static (b, src) => b with { General = b.General with { ZoneGapDip = src.General.ZoneGapDip } });
        AddIfDiff(c.General.ShowZoneSeparators != d.General.ShowZoneSeparators, "geo.zsep", "Layout", "Zone Separators", BoolSummary(d.General.ShowZoneSeparators),
            static (b, src) => b with { General = b.General with { ShowZoneSeparators = src.General.ShowZoneSeparators } });
        AddIfDiff(c.General.OledHoverOnly != d.General.OledHoverOnly, "beh.oled", "Behavior", "OLED Hover-Only", d.General.OledHoverOnly.Enabled ? $"Enabled ({d.General.OledHoverOnly.TriggerHeightPx}px)" : "Disabled",
            static (b, src) => b with { General = b.General with { OledHoverOnly = src.General.OledHoverOnly } });

        // Appearance
        AddIfDiff(!string.Equals(c.Appearance.ThemePresetId, d.Appearance.ThemePresetId, StringComparison.OrdinalIgnoreCase), "app.preset", "Theme", "Theme Preset", $"{c.Appearance.ThemePresetId} -> {d.Appearance.ThemePresetId}",
            static (b, src) => b with { Appearance = b.Appearance with { ThemePresetId = src.Appearance.ThemePresetId, ThemePreset = src.Appearance.ThemePreset } });
        AddIfDiff(c.Appearance.BackdropMode != d.Appearance.BackdropMode, "app.backdrop", "Theme", "Backdrop Mode", $"{c.Appearance.BackdropMode} -> {d.Appearance.BackdropMode}",
            static (b, src) => b with { Appearance = b.Appearance with { BackdropMode = src.Appearance.BackdropMode } });
        AddIfDiff(FloatDiff(c.Appearance.SurfaceOpacity, d.Appearance.SurfaceOpacity), "app.opacity", "Theme", "Surface Opacity", $"{FormatInt((int)Math.Round(d.Appearance.SurfaceOpacity * 100))}%",
            static (b, src) => b with { Appearance = b.Appearance with { SurfaceOpacity = src.Appearance.SurfaceOpacity } });
        AddIfDiff(FloatDiff(c.Appearance.PillCornerRadiusDip, d.Appearance.PillCornerRadiusDip), "app.radius", "Theme", "Corner Radius", $"{FormatFloat(c.Appearance.PillCornerRadiusDip)} -> {FormatFloat(d.Appearance.PillCornerRadiusDip)} dp",
            static (b, src) => b with { Appearance = b.Appearance with { PillCornerRadiusDip = src.Appearance.PillCornerRadiusDip } });
        AddIfDiff(FloatDiff(c.Appearance.BorderWidthDip, d.Appearance.BorderWidthDip), "app.bw", "Theme", "Border Width", $"{FormatFloat(d.Appearance.BorderWidthDip)} dp",
            static (b, src) => b with { Appearance = b.Appearance with { BorderWidthDip = src.Appearance.BorderWidthDip } });
        AddIfDiff(FloatDiff(c.Appearance.BorderOpacity, d.Appearance.BorderOpacity), "app.bo", "Theme", "Border Opacity", $"{FormatInt((int)Math.Round(d.Appearance.BorderOpacity * 100))}%",
            static (b, src) => b with { Appearance = b.Appearance with { BorderOpacity = src.Appearance.BorderOpacity } });
        AddIfDiff(FloatDiff(c.Appearance.ShadowOpacity, d.Appearance.ShadowOpacity), "app.shadow", "Theme", "Shadow Strength", $"{FormatInt((int)Math.Round(d.Appearance.ShadowOpacity * 100))}%",
            static (b, src) => b with { Appearance = b.Appearance with { ShadowOpacity = src.Appearance.ShadowOpacity } });
        AddIfDiff(c.Appearance.SpecularSheenEnabled != d.Appearance.SpecularSheenEnabled, "app.sheen", "Theme", "Specular Sheen", BoolSummary(d.Appearance.SpecularSheenEnabled),
            static (b, src) => b with { Appearance = b.Appearance with { SpecularSheenEnabled = src.Appearance.SpecularSheenEnabled } });
        AddIfDiff(!string.Equals(c.Appearance.SurfaceTintHex, d.Appearance.SurfaceTintHex, StringComparison.OrdinalIgnoreCase), "app.tint", "Theme", "Surface Tint", $"{c.Appearance.SurfaceTintHex} -> {d.Appearance.SurfaceTintHex}",
            static (b, src) => b with { Appearance = b.Appearance with { SurfaceTintHex = src.Appearance.SurfaceTintHex } });
        AddIfDiff(!string.Equals(c.Appearance.AccentHex, d.Appearance.AccentHex, StringComparison.OrdinalIgnoreCase), "app.accent", "Theme", "Accent Color", $"{c.Appearance.AccentHex} -> {d.Appearance.AccentHex}",
            static (b, src) => b with { Appearance = b.Appearance with { AccentHex = src.Appearance.AccentHex } });
        AddIfDiff(!string.Equals(c.Appearance.BorderColorHex, d.Appearance.BorderColorHex, StringComparison.OrdinalIgnoreCase), "app.bcol", "Theme", "Border Color", $"{c.Appearance.BorderColorHex} -> {d.Appearance.BorderColorHex}",
            static (b, src) => b with { Appearance = b.Appearance with { BorderColorHex = src.Appearance.BorderColorHex } });
        AddIfDiff(!string.Equals(c.Appearance.TextPrimaryHex, d.Appearance.TextPrimaryHex, StringComparison.OrdinalIgnoreCase), "app.tx1", "Theme", "Primary Text Color", d.Appearance.TextPrimaryHex,
            static (b, src) => b with { Appearance = b.Appearance with { TextPrimaryHex = src.Appearance.TextPrimaryHex } });
        AddIfDiff(!string.Equals(c.Appearance.TextSecondaryHex, d.Appearance.TextSecondaryHex, StringComparison.OrdinalIgnoreCase), "app.tx2", "Theme", "Secondary Text Color", d.Appearance.TextSecondaryHex,
            static (b, src) => b with { Appearance = b.Appearance with { TextSecondaryHex = src.Appearance.TextSecondaryHex } });
        AddIfDiff(c.Appearance.FollowSystemTheme != d.Appearance.FollowSystemTheme, "app.fsys", "Theme", "Follow System Theme", BoolSummary(d.Appearance.FollowSystemTheme),
            static (b, src) => b with { Appearance = b.Appearance with { FollowSystemTheme = src.Appearance.FollowSystemTheme } });
        AddIfDiff(c.Appearance.FollowWallpaperAccent != d.Appearance.FollowWallpaperAccent, "app.fwall", "Theme", "Follow Wallpaper Accent", BoolSummary(d.Appearance.FollowWallpaperAccent),
            static (b, src) => b with { Appearance = b.Appearance with { FollowWallpaperAccent = src.Appearance.FollowWallpaperAccent } });
        AddIfDiff(c.Appearance.FollowWindowsAccent != d.Appearance.FollowWindowsAccent, "app.fwin", "Theme", "Follow Windows Accent", BoolSummary(d.Appearance.FollowWindowsAccent),
            static (b, src) => b with { Appearance = b.Appearance with { FollowWindowsAccent = src.Appearance.FollowWindowsAccent } });
        AddIfDiff(!GradientEquals(c.Appearance.SurfaceGradient, d.Appearance.SurfaceGradient), "app.sgrad", "Theme", "Surface Gradient", d.Appearance.SurfaceGradient.Enabled ? $"Enabled ({FormatInt((int)d.Appearance.SurfaceGradient.AngleDegrees)}°)" : "Disabled",
            static (b, src) => b with { Appearance = b.Appearance with { SurfaceGradient = src.Appearance.SurfaceGradient } });
        AddIfDiff(FloatDiff(c.Appearance.SubPillOpacity, d.Appearance.SubPillOpacity) || FloatDiff(c.Appearance.SubPillRadiusDip, d.Appearance.SubPillRadiusDip), "app.subpill", "Theme", "Sub-Pill Styling", $"{FormatInt((int)Math.Round(d.Appearance.SubPillOpacity * 100))}% · {FormatFloat(d.Appearance.SubPillRadiusDip)}dp",
            static (b, src) => b with { Appearance = b.Appearance with { SubPillOpacity = src.Appearance.SubPillOpacity, SubPillRadiusDip = src.Appearance.SubPillRadiusDip } });

        // Typography
        AddIfDiff(!string.Equals(c.Typography.FontFamily, d.Typography.FontFamily, StringComparison.Ordinal) || !string.Equals(c.Typography.CustomFontPath, d.Typography.CustomFontPath, StringComparison.Ordinal), "typ.font", "Theme", "Font Family", d.Typography.FontFamily,
            static (b, src) => b with { Typography = b.Typography with { FontFamily = src.Typography.FontFamily, CustomFontPath = src.Typography.CustomFontPath } });
        AddIfDiff(FloatDiff(c.Typography.BaseFontSizeDip, d.Typography.BaseFontSizeDip), "typ.size", "Theme", "Font Size", $"{FormatFloat(d.Typography.BaseFontSizeDip)} dp",
            static (b, src) => b with { Typography = b.Typography with { BaseFontSizeDip = src.Typography.BaseFontSizeDip } });
        AddIfDiff(c.Typography.UseTabularNumerals != d.Typography.UseTabularNumerals, "typ.tab", "Theme", "Tabular Numerals", BoolSummary(d.Typography.UseTabularNumerals),
            static (b, src) => b with { Typography = b.Typography with { UseTabularNumerals = src.Typography.UseTabularNumerals } });

        // Motion
        AddIfDiff(FloatDiff(c.Animation.SpringStiffness, d.Animation.SpringStiffness), "mot.stiff", "Motion", "Spring Stiffness", FormatFloat(d.Animation.SpringStiffness, "0"),
            static (b, src) => b with { Animation = b.Animation with { SpringStiffness = src.Animation.SpringStiffness } });
        AddIfDiff(FloatDiff(c.Animation.SpringDamping, d.Animation.SpringDamping), "mot.damp", "Motion", "Spring Damping", FormatFloat(d.Animation.SpringDamping, "0"),
            static (b, src) => b with { Animation = b.Animation with { SpringDamping = src.Animation.SpringDamping } });
        AddIfDiff(FloatDiff(c.Animation.SpringMass, d.Animation.SpringMass), "mot.mass", "Motion", "Spring Mass", FormatFloat(d.Animation.SpringMass, "0.0"),
            static (b, src) => b with { Animation = b.Animation with { SpringMass = src.Animation.SpringMass } });
        AddIfDiff(c.Animation.MaxRefreshHz != d.Animation.MaxRefreshHz, "mot.hz", "Motion", "Max Refresh Rate", $"{FormatInt(d.Animation.MaxRefreshHz)} Hz",
            static (b, src) => b with { Animation = b.Animation with { MaxRefreshHz = src.Animation.MaxRefreshHz } });
        AddIfDiff(c.Animation.HoverExpandDurationMs != d.Animation.HoverExpandDurationMs, "mot.hover", "Motion", "Hover Expand", $"{FormatInt(d.Animation.HoverExpandDurationMs)} ms",
            static (b, src) => b with { Animation = b.Animation with { HoverExpandDurationMs = src.Animation.HoverExpandDurationMs } });
        AddIfDiff(c.Animation.PopoverTransitionMs != d.Animation.PopoverTransitionMs, "mot.pop", "Motion", "Popover Transition", $"{FormatInt(d.Animation.PopoverTransitionMs)} ms",
            static (b, src) => b with { Animation = b.Animation with { PopoverTransitionMs = src.Animation.PopoverTransitionMs } });
        AddIfDiff(c.Animation.RespectSystemReducedMotion != d.Animation.RespectSystemReducedMotion, "mot.red", "Motion", "Respect Reduced Motion", BoolSummary(d.Animation.RespectSystemReducedMotion),
            static (b, src) => b with { Animation = b.Animation with { RespectSystemReducedMotion = src.Animation.RespectSystemReducedMotion } });

        // Layout zones / groups / presets
        bool layoutDiff = !SeqEqual(c.Layout.Left, d.Layout.Left)
            || !SeqEqual(c.Layout.Center, d.Layout.Center)
            || !SeqEqual(c.Layout.Right, d.Layout.Right)
            || !SerializedEqual(c.Layout.LayoutGroups, d.Layout.LayoutGroups, CustomizerCompareJsonContext.Default.LayoutGroupsConfig)
            || !SerializedEqual(c.Layout.SavedPresets, d.Layout.SavedPresets, CustomizerCompareJsonContext.Default.IReadOnlyListSavedLayoutPreset);
        AddIfDiff(layoutDiff, "lay.zones", "Layout", "Bar Zones & Groups",
            string.Create(CultureInfo.InvariantCulture, $"L:{d.Layout.Left.Count} · C:{d.Layout.Center.Count} · R:{d.Layout.Right.Count}"),
            static (b, src) => b with { Layout = src.Layout });

        // Modules Enabled
        AddIfDiff(!SeqEqual(c.Modules.Enabled, d.Modules.Enabled), "mod.enabled", "Modules", "Enabled Runes",
            string.Create(CultureInfo.InvariantCulture, $"{c.Modules.Enabled.Count} -> {d.Modules.Enabled.Count} active"),
            static (b, src) => b with { Modules = b.Modules with { Enabled = [.. src.Modules.Enabled] } });

        // Individual module hotkeys
        AddIfDiff(!string.Equals(c.Modules.Settings.System.MicMuteHotkey, d.Modules.Settings.System.MicMuteHotkey, StringComparison.OrdinalIgnoreCase), "hk.system", "Hotkeys", "Mic Mute Hotkey", d.Modules.Settings.System.MicMuteHotkey,
            static (b, src) => b with { Modules = b.Modules with { Settings = b.Modules.Settings with { System = b.Modules.Settings.System with { MicMuteHotkey = src.Modules.Settings.System.MicMuteHotkey } } } });
        AddIfDiff(!string.Equals(c.Modules.Settings.Clipboard.Hotkey, d.Modules.Settings.Clipboard.Hotkey, StringComparison.OrdinalIgnoreCase), "hk.clipboard", "Hotkeys", "Clipboard Hotkey", d.Modules.Settings.Clipboard.Hotkey,
            static (b, src) => b with { Modules = b.Modules with { Settings = b.Modules.Settings with { Clipboard = b.Modules.Settings.Clipboard with { Hotkey = src.Modules.Settings.Clipboard.Hotkey } } } });
        AddIfDiff(!string.Equals(c.Modules.Settings.FileShelf.Hotkey, d.Modules.Settings.FileShelf.Hotkey, StringComparison.OrdinalIgnoreCase), "hk.fileshelf", "Hotkeys", "File Shelf Hotkey", d.Modules.Settings.FileShelf.Hotkey,
            static (b, src) => b with { Modules = b.Modules with { Settings = b.Modules.Settings with { FileShelf = b.Modules.Settings.FileShelf with { Hotkey = src.Modules.Settings.FileShelf.Hotkey } } } });
        AddIfDiff(!string.Equals(c.Modules.Settings.Timer.Hotkey, d.Modules.Settings.Timer.Hotkey, StringComparison.OrdinalIgnoreCase), "hk.timer", "Hotkeys", "Timer Hotkey", d.Modules.Settings.Timer.Hotkey,
            static (b, src) => b with { Modules = b.Modules with { Settings = b.Modules.Settings with { Timer = b.Modules.Settings.Timer with { Hotkey = src.Modules.Settings.Timer.Hotkey } } } });
        AddIfDiff(!string.Equals(c.Modules.Settings.Notes.Hotkey, d.Modules.Settings.Notes.Hotkey, StringComparison.OrdinalIgnoreCase), "hk.notes", "Hotkeys", "Notes Hotkey", d.Modules.Settings.Notes.Hotkey,
            static (b, src) => b with { Modules = b.Modules with { Settings = b.Modules.Settings with { Notes = b.Modules.Settings.Notes with { Hotkey = src.Modules.Settings.Notes.Hotkey } } } });
        AddIfDiff(!string.Equals(c.Modules.Settings.Launcher.Hotkey, d.Modules.Settings.Launcher.Hotkey, StringComparison.OrdinalIgnoreCase), "hk.launcher", "Hotkeys", "Launcher Hotkey", d.Modules.Settings.Launcher.Hotkey,
            static (b, src) => b with { Modules = b.Modules with { Settings = b.Modules.Settings with { Launcher = b.Modules.Settings.Launcher with { Hotkey = src.Modules.Settings.Launcher.Hotkey } } } });
        AddIfDiff(!string.Equals(c.Modules.Settings.Capture.RecordHotkey, d.Modules.Settings.Capture.RecordHotkey, StringComparison.OrdinalIgnoreCase), "hk.capture", "Hotkeys", "Capture Hotkey", d.Modules.Settings.Capture.RecordHotkey,
            static (b, src) => b with { Modules = b.Modules with { Settings = b.Modules.Settings with { Capture = b.Modules.Settings.Capture with { RecordHotkey = src.Modules.Settings.Capture.RecordHotkey } } } });

        // Other module settings (compare normalized copy with hotkeys cleared so hotkeys stay individually stageable)
        ModuleSettingsCollection cNorm = ClearHotkeys(c.Modules.Settings);
        ModuleSettingsCollection dNorm = ClearHotkeys(d.Modules.Settings);
        bool otherModDiff = !SerializedEqual(cNorm, dNorm, CustomizerCompareJsonContext.Default.ModuleSettingsCollection);

        AddIfDiff(otherModDiff, "mod.settings", "Modules", "Rune Settings", "Updated module options",
            static (b, src) => b with
            {
                Modules = b.Modules with
                {
                    Settings = src.Modules.Settings with
                    {
                        System = src.Modules.Settings.System with { MicMuteHotkey = b.Modules.Settings.System.MicMuteHotkey },
                        Clipboard = src.Modules.Settings.Clipboard with { Hotkey = b.Modules.Settings.Clipboard.Hotkey },
                        FileShelf = src.Modules.Settings.FileShelf with { Hotkey = b.Modules.Settings.FileShelf.Hotkey },
                        Timer = src.Modules.Settings.Timer with { Hotkey = b.Modules.Settings.Timer.Hotkey },
                        Notes = src.Modules.Settings.Notes with { Hotkey = b.Modules.Settings.Notes.Hotkey },
                        Launcher = src.Modules.Settings.Launcher with { Hotkey = b.Modules.Settings.Launcher.Hotkey },
                        Capture = src.Modules.Settings.Capture with { RecordHotkey = b.Modules.Settings.Capture.RecordHotkey },
                    },
                },
            });

        return list;
    }

    // ------------------------------------------------------------------
    // Global Hotkeys & Conflicts
    // ------------------------------------------------------------------
    public IReadOnlyList<HotkeyBindingEntry> GetAllHotkeyEntries()
    {
        ModuleSettingsCollection s = _draft.Modules.Settings;
        (string Id, string Name, string Action, string Gesture)[] items =
        [
            ("runic.system", "System Status", "Toggle Mic Mute", s.System.MicMuteHotkey),
            ("runic.clipboard", "Clipboard History", "Open Clipboard", s.Clipboard.Hotkey),
            ("runic.fileshelf", "File Shelf", "Open File Shelf", s.FileShelf.Hotkey),
            ("runic.timer", "Timer & Pomodoro", "Open Timer", s.Timer.Hotkey),
            ("runic.notes", "Quick Notes", "Open Notes", s.Notes.Hotkey),
            ("runic.launcher", "App Launcher", "Open Launcher", s.Launcher.Hotkey),
            ("runic.capture", "Screen Capture", "Snip / Capture", s.Capture.RecordHotkey),
        ];

        Dictionary<string, string> dupCount = new(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < items.Length; i++)
        {
            string g = items[i].Gesture.Trim();
            if (g.Length == 0)
            {
                continue;
            }

            if (dupCount.TryGetValue(g, out string? existing))
            {
                dupCount[g] = $"{existing}, {items[i].Name}";
            }
            else
            {
                dupCount[g] = items[i].Name;
            }
        }

        IReadOnlyDictionary<string, string> osConflicts = _hotkeyManager.CurrentConflicts;
        List<HotkeyBindingEntry> entries = new(items.Length);
        for (int i = 0; i < items.Length; i++)
        {
            (string id, string name, string action, string gesture) = items[i];
            string trimmed = gesture.Trim();
            string? conflict = null;
            if (trimmed.Length > 0 && dupCount.TryGetValue(trimmed, out string? owners) && owners.Contains(',', StringComparison.Ordinal))
            {
                conflict = $"Duplicate shortcut ({owners})";
            }
            else if (osConflicts.TryGetValue(id, out string? osReason))
            {
                conflict = osReason;
            }

            entries.Add(new HotkeyBindingEntry(id, name, action, trimmed, conflict));
        }

        return entries;
    }

    public void SetHotkey(string moduleId, string gesture)
    {
        string clean = (gesture ?? string.Empty).Trim();
        UpdateDraft(cfg =>
        {
            ModuleSettingsCollection s = cfg.Modules.Settings;
            ModuleSettingsCollection next = moduleId.ToLowerInvariant() switch
            {
                "runic.system" => s with { System = s.System with { MicMuteHotkey = clean } },
                "runic.clipboard" => s with { Clipboard = s.Clipboard with { Hotkey = clean } },
                "runic.fileshelf" => s with { FileShelf = s.FileShelf with { Hotkey = clean } },
                "runic.timer" => s with { Timer = s.Timer with { Hotkey = clean } },
                "runic.notes" => s with { Notes = s.Notes with { Hotkey = clean } },
                "runic.launcher" => s with { Launcher = s.Launcher with { Hotkey = clean } },
                "runic.capture" => s with { Capture = s.Capture with { RecordHotkey = clean } },
                _ => s,
            };

            return cfg with { Modules = cfg.Modules with { Settings = next } };
        });
    }

    // ------------------------------------------------------------------
    // Runes, Plugins & Layout helpers
    // ------------------------------------------------------------------
    public IReadOnlyList<EngineStatusEntry> GetEngineStatuses()
    {
        List<EngineStatusEntry> rows = new(_nativeEngines.Count);
        string[] labels = ["Audio Spectrum", "Screen Capture", "Hardware Sensors", "File Conversion"];
        for (int i = 0; i < _nativeEngines.Count; i++)
        {
            INativeEngine engine = _nativeEngines[i];
            rows.Add(new EngineStatusEntry(labels[i], engine.EngineId, engine.Backend.ToString(), engine.IsAvailable));
        }

        return rows;
    }

    public IReadOnlyList<RuneDescriptor> GetAllRunes()
    {
        List<RuneDescriptor> all = [.. KnownRunes];
        IReadOnlyList<PluginInfo> plugins = _pluginLoader.DiscoveredPlugins;
        for (int i = 0; i < plugins.Count; i++)
        {
            PluginInfo p = plugins[i];
            all.Add(new RuneDescriptor(
                p.Manifest.Id,
                p.Manifest.Name,
                p.Manifest.Description,
                p.Manifest.DefaultZone,
                "Plugins",
                "#65A30D",
                IsExternal: true,
                Version: p.Manifest.Version,
                Author: p.Manifest.Author,
                Status: p.Status,
                ErrorMessage: p.ErrorMessage,
                SettingsSchema: p.Manifest.SettingsSchema));
        }

        return all;
    }

    public RuneDescriptor GetDescriptor(string runeId)
    {
        for (int i = 0; i < KnownRunes.Count; i++)
        {
            if (string.Equals(KnownRunes[i].Id, runeId, StringComparison.OrdinalIgnoreCase))
            {
                return KnownRunes[i];
            }
        }

        IReadOnlyList<PluginInfo> plugins = _pluginLoader.DiscoveredPlugins;
        for (int i = 0; i < plugins.Count; i++)
        {
            PluginInfo p = plugins[i];
            if (string.Equals(p.Manifest.Id, runeId, StringComparison.OrdinalIgnoreCase))
            {
                return new RuneDescriptor(
                    p.Manifest.Id,
                    p.Manifest.Name,
                    p.Manifest.Description,
                    p.Manifest.DefaultZone,
                    "Plugins",
                    "#65A30D",
                    IsExternal: true,
                    Version: p.Manifest.Version,
                    Author: p.Manifest.Author,
                    Status: p.Status,
                    ErrorMessage: p.ErrorMessage,
                    SettingsSchema: p.Manifest.SettingsSchema);
            }
        }

        return new RuneDescriptor(runeId, runeId, "Custom installed Rune.", LayoutZone.Right, "Plugins", "#94A3B8");
    }

    public string GetPluginSettingValue(string pluginId, PluginSettingDescriptor setting)
    {
        if (_draft.Modules.Settings.Plugins.TryGetValue(pluginId, out Dictionary<string, string>? dict)
            && dict.TryGetValue(setting.Key, out string? value))
        {
            return value;
        }

        return setting.DefaultValue ?? string.Empty;
    }

    public void SetPluginSettingValue(string pluginId, string key, string value)
    {
        UpdateDraft(cfg =>
        {
            Dictionary<string, Dictionary<string, string>> pluginsCopy = new(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, Dictionary<string, string>> entry in cfg.Modules.Settings.Plugins)
            {
                pluginsCopy[entry.Key] = new Dictionary<string, string>(entry.Value, StringComparer.OrdinalIgnoreCase);
            }

            if (!pluginsCopy.TryGetValue(pluginId, out Dictionary<string, string>? settings))
            {
                settings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                pluginsCopy[pluginId] = settings;
            }

            settings[key] = value;
            return cfg with
            {
                Modules = cfg.Modules with { Settings = cfg.Modules.Settings with { Plugins = pluginsCopy } },
            };
        });
    }

    public async Task RescanPluginsAsync()
    {
        if (_closed)
        {
            return;
        }

        try
        {
            IReadOnlyList<PluginInfo> plugins = await _pluginLoader.ScanAndLoadAsync().ConfigureAwait(true);
            int loaded = plugins.Count(p => p.Status == PluginLoadStatus.Loaded);
            int faulted = plugins.Count(p => p.Status is PluginLoadStatus.Faulted or PluginLoadStatus.Incompatible);
            StatusChanged?.Invoke(
                string.Create(CultureInfo.InvariantCulture, $"Scanned {plugins.Count} plugin(s): {loaded} loaded, {faulted} faulted."),
                faulted > 0);
            PluginsUpdated?.Invoke();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusChanged?.Invoke($"Plugin rescan failed: {ex.Message}", true);
        }
    }

    public IReadOnlyList<string> GetZoneIds(LayoutZone zone) => zone switch
    {
        LayoutZone.Left => _draft.Layout.Left,
        LayoutZone.Center => _draft.Layout.Center,
        _ => _draft.Layout.Right,
    };

    public bool IsRuneEnabled(string runeId) =>
        _draft.Modules.Enabled.Any(id => string.Equals(id, runeId, StringComparison.OrdinalIgnoreCase));

    public LayoutZone? FindRuneZone(string runeId)
    {
        if (ContainsId(_draft.Layout.Left, runeId))
        {
            return LayoutZone.Left;
        }

        if (ContainsId(_draft.Layout.Center, runeId))
        {
            return LayoutZone.Center;
        }

        if (ContainsId(_draft.Layout.Right, runeId))
        {
            return LayoutZone.Right;
        }

        return null;
    }

    public void SetRuneEnabled(string runeId, bool enabled)
    {
        UpdateDraft(cfg =>
        {
            List<string> left = RemoveId(cfg.Layout.Left, runeId);
            List<string> center = RemoveId(cfg.Layout.Center, runeId);
            List<string> right = RemoveId(cfg.Layout.Right, runeId);
            List<string> enabledList = RemoveId(cfg.Modules.Enabled, runeId);

            if (enabled)
            {
                enabledList.Add(runeId);
                LayoutZone targetZone = FindRuneZone(runeId) ?? GetDescriptor(runeId).DefaultZone;
                GetListForZone(left, center, right, targetZone).Add(runeId);
            }

            return cfg with
            {
                Layout = cfg.Layout with
                {
                    Left = left,
                    Center = center,
                    Right = right,
                    LayoutGroups = SyncLayoutGroups(cfg.Layout.LayoutGroups, left, center, right),
                },
                Modules = cfg.Modules with { Enabled = enabledList },
            };
        });
    }

    public void MoveRuneToZone(string runeId, LayoutZone targetZone, int targetIndex = -1)
    {
        UpdateDraft(cfg =>
        {
            List<string> left = RemoveId(cfg.Layout.Left, runeId);
            List<string> center = RemoveId(cfg.Layout.Center, runeId);
            List<string> right = RemoveId(cfg.Layout.Right, runeId);
            List<string> enabledList = [.. cfg.Modules.Enabled];
            if (!ContainsId(enabledList, runeId))
            {
                enabledList.Add(runeId);
            }

            List<string> dest = GetListForZone(left, center, right, targetZone);
            if (targetIndex < 0 || targetIndex >= dest.Count)
            {
                dest.Add(runeId);
            }
            else
            {
                dest.Insert(targetIndex, runeId);
            }

            return cfg with
            {
                Layout = cfg.Layout with
                {
                    Left = left,
                    Center = center,
                    Right = right,
                    LayoutGroups = SyncLayoutGroups(cfg.Layout.LayoutGroups, left, center, right),
                },
                Modules = cfg.Modules with { Enabled = enabledList },
            };
        });
    }

    public void MoveRuneOrder(string runeId, int delta)
    {
        if (FindRuneZone(runeId) is not LayoutZone zone)
        {
            return;
        }

        UpdateDraft(cfg =>
        {
            List<string> left = [.. cfg.Layout.Left];
            List<string> center = [.. cfg.Layout.Center];
            List<string> right = [.. cfg.Layout.Right];
            List<string> list = GetListForZone(left, center, right, zone);

            int index = FindIndex(list, runeId);
            if (index < 0)
            {
                return cfg;
            }

            int nextIndex = Math.Clamp(index + delta, 0, list.Count - 1);
            if (nextIndex == index)
            {
                return cfg;
            }

            string item = list[index];
            list.RemoveAt(index);
            list.Insert(nextIndex, item);

            return cfg with
            {
                Layout = cfg.Layout with
                {
                    Left = left,
                    Center = center,
                    Right = right,
                    LayoutGroups = SyncLayoutGroups(cfg.Layout.LayoutGroups, left, center, right),
                },
            };
        });
    }

    public void MoveRuneToNewIsland(string runeId, LayoutZone targetZone)
    {
        UpdateDraft(cfg =>
        {
            List<string> left = RemoveId(cfg.Layout.Left, runeId);
            List<string> center = RemoveId(cfg.Layout.Center, runeId);
            List<string> right = RemoveId(cfg.Layout.Right, runeId);
            List<string> enabledList = [.. cfg.Modules.Enabled];
            if (!ContainsId(enabledList, runeId))
            {
                enabledList.Add(runeId);
            }

            GetListForZone(left, center, right, targetZone).Add(runeId);
            LayoutGroupsConfig groups = SyncLayoutGroups(cfg.Layout.LayoutGroups, left, center, right) ?? new LayoutGroupsConfig();
            List<PillGroupConfig> zoneGroups = [.. GetGroupConfigsForZone(groups, targetZone)];
            zoneGroups.Add(new PillGroupConfig
            {
                Id = string.Create(CultureInfo.InvariantCulture, $"island.{Guid.NewGuid():N}"),
                Label = GetDescriptor(runeId).DisplayName,
                ModuleIds = [runeId],
                UseSubPills = false,
            });

            LayoutGroupsConfig nextGroups = targetZone switch
            {
                LayoutZone.Left => groups with { Left = zoneGroups },
                LayoutZone.Center => groups with { Center = zoneGroups },
                _ => groups with { Right = zoneGroups },
            };

            return cfg with
            {
                Layout = cfg.Layout with { Left = left, Center = center, Right = right, LayoutGroups = nextGroups },
                Modules = cfg.Modules with { Enabled = enabledList },
            };
        });
    }

    public void SetZoneSubPills(LayoutZone zone, bool useSubPills)
    {
        UpdateDraft(cfg =>
        {
            IReadOnlyList<string> ids = zone switch
            {
                LayoutZone.Left => cfg.Layout.Left,
                LayoutZone.Center => cfg.Layout.Center,
                _ => cfg.Layout.Right,
            };

            LayoutGroupsConfig groups = cfg.Layout.LayoutGroups ?? new LayoutGroupsConfig();
            List<PillGroupConfig> existing = [.. GetGroupConfigsForZone(groups, zone)];
            if (existing.Count == 0 && ids.Count > 0)
            {
                existing.Add(new PillGroupConfig
                {
                    Id = $"{zone.ToString().ToLowerInvariant()}.group",
                    Label = $"{zone} Group",
                    ModuleIds = [.. ids],
                    UseSubPills = useSubPills,
                });
            }
            else
            {
                for (int i = 0; i < existing.Count; i++)
                {
                    existing[i] = existing[i] with { UseSubPills = useSubPills };
                }
            }

            LayoutGroupsConfig nextGroups = zone switch
            {
                LayoutZone.Left => groups with { Left = existing },
                LayoutZone.Center => groups with { Center = existing },
                _ => groups with { Right = existing },
            };

            return cfg with { Layout = cfg.Layout with { LayoutGroups = nextGroups } };
        });
    }

    public bool IsZoneUsingSubPills(LayoutZone zone)
    {
        IReadOnlyList<PillGroup> resolved = LayoutPresetCatalog.ResolveZoneGroups(_draft.Layout, zone);
        for (int i = 0; i < resolved.Count; i++)
        {
            if (resolved[i].UseSubPills)
            {
                return true;
            }
        }

        return false;
    }

    public void ApplyThemeDefinition(ThemeDefinition theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        UpdateDraft(cfg => cfg with
        {
            Appearance = cfg.Appearance with
            {
                ThemePreset = theme.IsDarkMode ? "Dark" : "Light",
                ThemePresetId = theme.Id,
                FollowSystemTheme = false,
                SurfaceTintHex = theme.SurfaceTintHex,
                SurfaceOpacity = theme.SurfaceOpacity,
                BorderColorHex = theme.BorderColorHex,
                BorderOpacity = theme.BorderOpacity,
                BorderWidthDip = theme.BorderWidthDip,
                PillCornerRadiusDip = theme.PillCornerRadiusDip,
                TextPrimaryHex = theme.TextPrimaryHex,
                TextSecondaryHex = theme.TextSecondaryHex,
                AccentHex = theme.AccentHex,
                AlertWarningHex = theme.AlertWarningHex,
                AlertCriticalHex = theme.AlertCriticalHex,
                BackdropMode = theme.BackdropMode,
                SpecularSheenEnabled = theme.SpecularSheenEnabled,
                ShadowOpacity = theme.ShadowOpacity,
                SubPillTintHex = theme.SubPillTintHex,
                SubPillOpacity = theme.SubPillOpacity,
                SubPillRadiusDip = theme.SubPillRadiusDip,
                SurfaceGradient = ToGradientConfig(theme.SurfaceGradient),
                SubPillGradient = ToGradientConfig(theme.SubPillGradient),
            },
        });
    }

    public void ApplyBuiltInLayoutPreset(LayoutPreset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        UpdateDraft(cfg =>
        {
            List<string> enabled = [.. preset.Left, .. preset.Center, .. preset.Right];
            return cfg with
            {
                General = cfg.General with
                {
                    ShapeMode = preset.ShapeMode,
                },
                Layout = LayoutPresetCatalog.ApplyPreset(cfg.Layout, preset),
                Modules = cfg.Modules with { Enabled = [.. enabled.Distinct(StringComparer.OrdinalIgnoreCase)] },
            };
        });
    }

    public void SaveCustomLayoutPreset(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            StatusChanged?.Invoke("Enter a preset name first.", true);
            return;
        }

        string trimmed = name.Trim();
        UpdateDraft(cfg =>
        {
            SavedLayoutPreset saved = new()
            {
                Id = Guid.NewGuid().ToString("N"),
                Name = trimmed,
                ShapeMode = cfg.General.ShapeMode,
                Left = [.. cfg.Layout.Left],
                Center = [.. cfg.Layout.Center],
                Right = [.. cfg.Layout.Right],
                LayoutGroups = cfg.Layout.LayoutGroups,
            };

            List<SavedLayoutPreset> list = [.. cfg.Layout.SavedPresets.Where(p => !string.Equals(p.Name, trimmed, StringComparison.OrdinalIgnoreCase)), saved];
            return cfg with { Layout = cfg.Layout with { SavedPresets = list } };
        });
        StatusChanged?.Invoke($"Staged custom preset '{trimmed}'.", false);
    }

    public void ApplySavedLayoutPreset(SavedLayoutPreset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        UpdateDraft(cfg =>
        {
            List<string> enabled = [.. preset.Left, .. preset.Center, .. preset.Right];
            return cfg with
            {
                General = cfg.General with
                {
                    ShapeMode = preset.ShapeMode,
                },
                Layout = cfg.Layout with
                {
                    Left = [.. preset.Left],
                    Center = [.. preset.Center],
                    Right = [.. preset.Right],
                    LayoutGroups = preset.LayoutGroups,
                },
                Modules = cfg.Modules with { Enabled = [.. enabled.Distinct(StringComparer.OrdinalIgnoreCase)] },
            };
        });
    }

    public void DeleteSavedLayoutPreset(string presetId)
    {
        UpdateDraft(cfg => cfg with
        {
            Layout = cfg.Layout with
            {
                SavedPresets = [.. cfg.Layout.SavedPresets.Where(p => !string.Equals(p.Id, presetId, StringComparison.OrdinalIgnoreCase))],
            },
        });
    }

    public void RefreshAdaptiveAccent()
    {
        _wallpaperAccentService.Refresh();
        StatusChanged?.Invoke("Refreshed wallpaper & Windows accent colors.", false);
    }

    public IReadOnlyList<FontEntry> GetAvailableFonts() => _fontLibraryService.GetAvailableFonts();

    public void UploadCustomFont(string sourceFilePath)
    {
        FontEntry? imported = _fontLibraryService.ImportFont(sourceFilePath, out string? error);
        if (imported is null)
        {
            StatusChanged?.Invoke(error ?? "Failed to import custom font.", true);
            return;
        }

        UpdateDraft(cfg => cfg with
        {
            Typography = cfg.Typography with
            {
                FontFamily = imported.FamilyName,
                CustomFontPath = imported.FilePath,
            },
        });
        StatusChanged?.Invoke($"Loaded font '{imported.DisplayName}' into draft.", false);
    }

    public void SelectFontEntry(FontEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        UpdateDraft(cfg => cfg with
        {
            Typography = cfg.Typography with
            {
                FontFamily = entry.FamilyName,
                CustomFontPath = entry.IsCustom ? entry.FilePath : null,
            },
        });
    }

    public void DeleteCustomFont(FontEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (!entry.IsCustom || string.IsNullOrWhiteSpace(entry.FilePath))
        {
            return;
        }

        string fileName = Path.GetFileName(entry.FilePath);
        if (_fontLibraryService.DeleteCustomFont(fileName))
        {
            if (string.Equals(_draft.Typography.CustomFontPath, entry.FilePath, StringComparison.OrdinalIgnoreCase))
            {
                UpdateDraft(cfg => cfg with
                {
                    Typography = cfg.Typography with
                    {
                        FontFamily = "Segoe UI Variable Text",
                        CustomFontPath = null,
                    },
                });
            }

            StatusChanged?.Invoke($"Deleted custom font '{fileName}'.", false);
        }
    }

    // ------------------------------------------------------------------
    // Advanced: Diagnostics, Cache, Preset Import/Export, JSON Inspector
    // ------------------------------------------------------------------
    public string GetFormattedDraftJson() => RunicConfigService.SerializeConfig(_draft);

    public string BuildDiagnosticReport()
    {
        StringBuilder sb = new();
        _ = sb.AppendLine("Runic Diagnostic Report");
        _ = sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Version: 0.1.0 (x64)"));
        _ = sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Generated: {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}"));
        _ = sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"OS: {Environment.OSVersion}"));
        _ = sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Runtime: {Environment.Version}"));
        _ = sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"ShapeMode: {_draft.General.ShapeMode}"));
        _ = sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"AlwaysOnTop: {_draft.General.AlwaysOnTop}"));
        _ = sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Theme: {_draft.Appearance.ThemePresetId}"));
        _ = sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Backdrop: {_draft.Appearance.BackdropMode}"));
        _ = sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Enabled Runes ({_draft.Modules.Enabled.Count}): {string.Join(", ", _draft.Modules.Enabled)}"));
        _ = sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Log Level: {_draft.General.LogLevel}"));
        _ = sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Cache Size: {FormatBytes(GetCacheSizeBytes())}"));
        _ = sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Config Path: {ConfigFilePath}"));

        IReadOnlyList<HotkeyBindingEntry> hotkeys = GetAllHotkeyEntries();
        _ = sb.AppendLine("Hotkeys:");
        for (int i = 0; i < hotkeys.Count; i++)
        {
            string conflict = hotkeys[i].ConflictReason is null ? "OK" : $"CONFLICT: {hotkeys[i].ConflictReason}";
            _ = sb.AppendLine(CultureInfo.InvariantCulture, $"  - {hotkeys[i].ModuleId}: {hotkeys[i].Gesture} [{conflict}]");
        }

        return sb.ToString();
    }

    public async Task ExportDebugBundleAsync(string destinationPath)
    {
        try
        {
            StringBuilder sb = new();
            _ = sb.AppendLine(BuildDiagnosticReport());
            _ = sb.AppendLine();
            _ = sb.AppendLine("=== config.json (draft) ===");
            _ = sb.AppendLine(GetFormattedDraftJson());
            await File.WriteAllTextAsync(destinationPath, sb.ToString()).ConfigureAwait(true);
            StatusChanged?.Invoke($"Exported debug bundle to {Path.GetFileName(destinationPath)}.", false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusChanged?.Invoke($"Export failed: {ex.Message}", true);
        }
    }

    public long GetCacheSizeBytes()
    {
        string cacheDir = Path.Combine(ConfigDirectoryPath, "cache");
        if (!Directory.Exists(cacheDir))
        {
            return 0;
        }

        long total = 0;
        try
        {
            foreach (string file in Directory.EnumerateFiles(cacheDir, "*", SearchOption.AllDirectories))
            {
                total += new FileInfo(file).Length;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return total;
        }

        return total;
    }

    public void ClearCache()
    {
        string cacheDir = Path.Combine(ConfigDirectoryPath, "cache");
        if (Directory.Exists(cacheDir))
        {
            try
            {
                Directory.Delete(cacheDir, recursive: true);
                StatusChanged?.Invoke("Cleared Runic cache directory.", false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                StatusChanged?.Invoke($"Cache clear failed: {ex.Message}", true);
            }
        }
        else
        {
            StatusChanged?.Invoke("Cache is already empty.", false);
        }
    }

    public async Task ResetToDefaultsAsync()
    {
        if (_closed)
        {
            return;
        }

        _suppressExternalReload = true;
        try
        {
            await _configService.ResetToDefaultsAsync().ConfigureAwait(true);
            _committed = _configService.Current;
            _draft = _committed;
            _skippedKeys.Clear();
            DraftChanged?.Invoke();
            ExternalConfigSynced?.Invoke(_draft);
            StatusChanged?.Invoke("Reset configuration to defaults.", false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusChanged?.Invoke($"Reset failed: {ex.Message}", true);
        }
        finally
        {
            _suppressExternalReload = false;
        }
    }

    public async Task ExportPresetAsync(string filePath)
    {
        try
        {
            await RunicConfigService.ExportPresetAsync(_draft, filePath).ConfigureAwait(true);
            StatusChanged?.Invoke($"Exported preset to {Path.GetFileName(filePath)}.", false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            StatusChanged?.Invoke($"Export failed: {ex.Message}", true);
        }
    }

    public async Task ImportPresetAsync(string filePath)
    {
        try
        {
            RunicConfig imported = await RunicConfigService.ImportPresetAsync(filePath).ConfigureAwait(true);
            _draft = imported;
            _skippedKeys.Clear();
            DraftChanged?.Invoke();
            ExternalConfigSynced?.Invoke(_draft);
            StatusChanged?.Invoke($"Loaded preset '{Path.GetFileName(filePath)}' into draft. Click Apply to Bar to commit.", false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            StatusChanged?.Invoke($"Import failed: {ex.Message}", true);
        }
    }

    public static bool IsValidHex(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string trimmed = text.Trim();
        if (!trimmed.StartsWith('#'))
        {
            return false;
        }

        int len = trimmed.Length - 1;
        if (len is not (3 or 4 or 6 or 8))
        {
            return false;
        }

        for (int i = 1; i < trimmed.Length; i++)
        {
            char c = trimmed[i];
            if (!(c is (>= '0' and <= '9') or (>= 'a' and <= 'f') or (>= 'A' and <= 'F')))
            {
                return false;
            }
        }

        return true;
    }

    public static string FormatFloat(float value, string format = "0.##") =>
        value.ToString(format, CultureInfo.InvariantCulture);

    public static string FormatInt(int value) =>
        value.ToString(CultureInfo.InvariantCulture);

    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bytes} B");
        }

        if (bytes < 1024 * 1024)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024.0:0.0} KB");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024.0 * 1024.0):0.0} MB");
    }

    public void Close()
    {
        if (_closed)
        {
            return;
        }

        _closed = true;
        _configService.Changed -= OnExternalConfigChanged;
        _themeProvider.ThemeChanged -= OnThemeChanged;
        _pluginLoader.PluginsChanged -= OnPluginsChanged;
        _hotkeyManager.ConflictsChanged -= OnHotkeyConflictsChanged;
    }

    private void PruneSkippedKeys()
    {
        if (_skippedKeys.Count == 0)
        {
            return;
        }

        HashSet<string> active = new(StringComparer.Ordinal);
        IReadOnlyList<StagedChangeItem> changes = GetStagedChanges();
        for (int i = 0; i < changes.Count; i++)
        {
            _ = active.Add(changes[i].Key);
        }

        _ = _skippedKeys.RemoveWhere(k => !active.Contains(k));
    }

    private void OnExternalConfigChanged(object? sender, ConfigReloadEventArgs e)
    {
        if (_closed || _suppressExternalReload || e.WarningMessage is not null)
        {
            return;
        }

        _ = _dispatcher.BeginInvoke(() =>
        {
            if (_closed)
            {
                return;
            }

            _committed = _configService.Current;
            if (GetStagedChanges().Count == 0)
            {
                _draft = _committed;
            }

            ExternalConfigSynced?.Invoke(_draft);
            DraftChanged?.Invoke();
        });
    }

    private void OnThemeChanged(object? sender, ThemeTokens tokens)
    {
        if (!_closed)
        {
            _ = _dispatcher.BeginInvoke(() =>
            {
                if (!_closed)
                {
                    ThemeUpdated?.Invoke(tokens);
                }
            });
        }
    }

    private void OnPluginsChanged(object? sender, EventArgs e)
    {
        if (!_closed)
        {
            _ = _dispatcher.BeginInvoke(() =>
            {
                if (!_closed)
                {
                    PluginsUpdated?.Invoke();
                }
            });
        }
    }

    private void OnHotkeyConflictsChanged(IReadOnlyDictionary<string, string> conflicts)
    {
        _ = conflicts;
        if (!_closed)
        {
            _ = _dispatcher.BeginInvoke(() =>
            {
                if (!_closed)
                {
                    HotkeyConflictsUpdated?.Invoke();
                }
            });
        }
    }

    private static string BoolSummary(bool value) => value ? "Enabled" : "Disabled";

    private static bool FloatDiff(float a, float b) => MathF.Abs(a - b) > 0.001f;

    private static bool GradientEquals(GradientConfig a, GradientConfig b) =>
        string.Equals(JsonSerializer.Serialize(a, CustomizerCompareJsonContext.Default.GradientConfig),
            JsonSerializer.Serialize(b, CustomizerCompareJsonContext.Default.GradientConfig),
            StringComparison.Ordinal);

    private static bool SerializedEqual<T>(T? a, T? b, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo)
    {
        if (ReferenceEquals(a, b))
        {
            return true;
        }

        if (a is null || b is null)
        {
            return false;
        }

        return string.Equals(
            JsonSerializer.Serialize(a, typeInfo),
            JsonSerializer.Serialize(b, typeInfo),
            StringComparison.Ordinal);
    }

    private static ModuleSettingsCollection ClearHotkeys(ModuleSettingsCollection s) => s with
    {
        System = s.System with { MicMuteHotkey = string.Empty },
        Clipboard = s.Clipboard with { Hotkey = string.Empty },
        FileShelf = s.FileShelf with { Hotkey = string.Empty },
        Timer = s.Timer with { Hotkey = string.Empty },
        Notes = s.Notes with { Hotkey = string.Empty },
        Launcher = s.Launcher with { Hotkey = string.Empty },
        Capture = s.Capture with { RecordHotkey = string.Empty },
    };

    private static bool SeqEqual(IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        if (a.Count != b.Count)
        {
            return false;
        }

        for (int i = 0; i < a.Count; i++)
        {
            if (!string.Equals(a[i], b[i], StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private static GradientConfig ToGradientConfig(GradientSpec? spec)
    {
        if (spec is null || !spec.Enabled || spec.Stops is null || spec.Stops.Count < 2)
        {
            return new GradientConfig
            {
                Enabled = false,
                AngleDegrees = 135f,
                Stops =
                [
                    new GradientStopConfig { Offset = 0f, ColorHex = "#252A27" },
                    new GradientStopConfig { Offset = 1f, ColorHex = "#111412" },
                ],
            };
        }

        List<GradientStopConfig> stops = new(spec.Stops.Count);
        for (int i = 0; i < spec.Stops.Count; i++)
        {
            stops.Add(new GradientStopConfig { Offset = spec.Stops[i].Offset, ColorHex = spec.Stops[i].ColorHex });
        }

        return new GradientConfig { Enabled = true, AngleDegrees = spec.AngleDegrees, Stops = stops };
    }

    private static List<string> GetListForZone(List<string> left, List<string> center, List<string> right, LayoutZone zone) =>
        zone switch
        {
            LayoutZone.Left => left,
            LayoutZone.Center => center,
            _ => right,
        };

    private static IReadOnlyList<PillGroupConfig> GetGroupConfigsForZone(LayoutGroupsConfig groups, LayoutZone zone) =>
        zone switch
        {
            LayoutZone.Left => groups.Left,
            LayoutZone.Center => groups.Center,
            _ => groups.Right,
        };

    private static bool ContainsId(IReadOnlyList<string> list, string runeId) => FindIndex(list, runeId) >= 0;

    private static int FindIndex(IReadOnlyList<string> list, string runeId)
    {
        for (int i = 0; i < list.Count; i++)
        {
            if (string.Equals(list[i], runeId, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    private static List<string> RemoveId(IReadOnlyList<string> source, string runeId)
    {
        List<string> result = new(source.Count);
        for (int i = 0; i < source.Count; i++)
        {
            if (!string.Equals(source[i], runeId, StringComparison.OrdinalIgnoreCase))
            {
                result.Add(source[i]);
            }
        }

        return result;
    }

    private static LayoutGroupsConfig? SyncLayoutGroups(
        LayoutGroupsConfig? existing,
        IReadOnlyList<string> left,
        IReadOnlyList<string> center,
        IReadOnlyList<string> right)
    {
        if (existing is null)
        {
            return null;
        }

        List<PillGroupConfig> syncedLeft = SyncZoneGroups(existing.Left, left);
        List<PillGroupConfig> syncedCenter = SyncZoneGroups(existing.Center, center);
        List<PillGroupConfig> syncedRight = SyncZoneGroups(existing.Right, right);
        if (syncedLeft.Count == 0 && syncedCenter.Count == 0 && syncedRight.Count == 0)
        {
            return null;
        }

        return new LayoutGroupsConfig { Left = syncedLeft, Center = syncedCenter, Right = syncedRight };
    }

    private static List<PillGroupConfig> SyncZoneGroups(IReadOnlyList<PillGroupConfig> groups, IReadOnlyList<string> zoneOrder)
    {
        if (groups.Count == 0 || zoneOrder.Count == 0)
        {
            return [];
        }

        List<(int FirstIndex, PillGroupConfig Group)> synced = new(groups.Count);
        for (int g = 0; g < groups.Count; g++)
        {
            PillGroupConfig group = groups[g];
            List<(int Index, string Id)> members = [];
            for (int m = 0; m < group.ModuleIds.Count; m++)
            {
                int zoneIdx = FindIndex(zoneOrder, group.ModuleIds[m]);
                if (zoneIdx >= 0)
                {
                    members.Add((zoneIdx, zoneOrder[zoneIdx]));
                }
            }

            if (members.Count == 0)
            {
                continue;
            }

            members.Sort(static (a, b) => a.Index.CompareTo(b.Index));
            List<string> reorderedIds = new(members.Count);
            for (int i = 0; i < members.Count; i++)
            {
                reorderedIds.Add(members[i].Id);
            }

            synced.Add((members[0].Index, group with { ModuleIds = reorderedIds }));
        }

        synced.Sort(static (a, b) => a.FirstIndex.CompareTo(b.FirstIndex));
        List<PillGroupConfig> result = new(synced.Count);
        for (int i = 0; i < synced.Count; i++)
        {
            result.Add(synced[i].Group);
        }

        return result;
    }
}

[System.Text.Json.Serialization.JsonSerializable(typeof(GradientConfig))]
[System.Text.Json.Serialization.JsonSerializable(typeof(LayoutGroupsConfig))]
[System.Text.Json.Serialization.JsonSerializable(typeof(IReadOnlyList<SavedLayoutPreset>))]
[System.Text.Json.Serialization.JsonSerializable(typeof(ModuleSettingsCollection))]
internal sealed partial class CustomizerCompareJsonContext : System.Text.Json.Serialization.JsonSerializerContext;
