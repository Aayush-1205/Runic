using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using Runic.Config;
using Runic.Config.Defaults;
using Runic.Config.Schema;
using Runic.Core.Contracts;
using Runic.Core.Models;
using Runic.Core.Plugins;
using Runic.Rendering.Painting;

namespace Runic.App.Customizer;

internal sealed record RuneDescriptor(
    string Id,
    string DisplayName,
    string Description,
    LayoutZone DefaultZone,
    bool IsExternal = false,
    string? Version = null,
    string? Author = null,
    PluginLoadStatus Status = PluginLoadStatus.Loaded,
    string? ErrorMessage = null,
    IReadOnlyList<PluginSettingDescriptor>? SettingsSchema = null);

internal sealed record EngineStatusEntry(string DisplayName, string EngineId, string BackendName, bool IsAvailable);

/// <summary>
/// Manages Customizer draft state, zone reordering, 150 ms debounced atomic saves,
/// preset import/export, and read-only native engine status without third-party UI dependencies.
/// </summary>
internal sealed class CustomizerViewModel
{
    private static readonly TimeSpan SaveDebounceInterval = TimeSpan.FromMilliseconds(150);

    public static readonly IReadOnlyList<RuneDescriptor> KnownRunes =
    [
        new("runic.activewindow", "Active Window", "Focused app name and truncated title with zero polling.", LayoutZone.Left),
        new("runic.clock", "Clock & Calendar", "Tabular clock with minute-boundary wakes, world clocks, and month-grid popover.", LayoutZone.Right),
        new("runic.system", "System Status", "Audio wheel, network, battery (laptops), privacy dot, and quick controls.", LayoutZone.Right),
        new("runic.media", "Live Media Pill", "SMTC now-playing pill with lazy album art and transport popover.", LayoutZone.Center),
        new("runic.clipboard", "Clipboard History", "Privacy-aware in-memory clipboard snippets with hex color swatches.", LayoutZone.Right),
        new("runic.fileshelf", "File Shelf", "Path-only drop zone for quick Open, Reveal in Explorer, and Add File.", LayoutZone.Right),
        new("runic.stats", "System Stats", "Live CPU, RAM, disk, network, and optional GPU/temp sparklines.", LayoutZone.Left),
        new("runic.weather", "Weather", "Open-Meteo current conditions with vector icons and 3-day forecast.", LayoutZone.Left),
        new("runic.timer", "Timer & Pomodoro", "Zero-drift countdown timer with Pomodoro presets and completion alert.", LayoutZone.Center),
        new("runic.tasks", "Tasks & Reminders", "Quick task list with +15m/+1h due chips, reminders, and snooze.", LayoutZone.Right),
        new("runic.notes", "Quick Notes", "Debounced scratchpad saved automatically to %APPDATA%\\Runic\\notes.md.", LayoutZone.Right),
        new("runic.search", "Universal Search", "Quick launcher with Start Menu apps, actions, and Alt+Space hotkey.", LayoutZone.Center),
        new("runic.aiagent", "AI Agent Status", "Zero-polling file-watch indicator for %APPDATA%\\Runic\\agent-status.json.", LayoutZone.Left),
        new("runic.servers", "Dev Servers", "Listening localhost port scanner with Open in Browser and guarded Stop.", LayoutZone.Left),
        new("runic.capture", "Screen Capture", "Screenshot snipping and recording toggle with active recording dot.", LayoutZone.Right),
        new("runic.notifications", "Notifications Inbox", "Captured alert inbox with unread badge, snooze, dismiss, and clear.", LayoutZone.Right),
        new("runic.webdrawer", "Web Drawer", "Pinned bookmarks popover with lazy-loaded Web Drawer mini window.", LayoutZone.Right),
        new("runic.launcher", "App Launcher", "Preset-based 2-column quick app and URL launcher grid.", LayoutZone.Left),
        new("runic.power", "Power Pill", "Lock, Sleep, Hibernate, Sign Out, Restart, and Shut Down with confirm guard.", LayoutZone.Right),
        new("debug.status", "Debug Status", "Diagnostic proof-of-life status rune with RAM/FPS hover readout.", LayoutZone.Left),
    ];

    private readonly RunicConfigService _configService;
    private readonly IThemeProvider _themeProvider;
    private readonly IPluginLoader _pluginLoader;
    private readonly IFontLibraryService _fontLibraryService;
    private readonly IWallpaperAccentService _wallpaperAccentService;
    private readonly DispatcherTimer _saveDebounceTimer;
    private readonly IReadOnlyList<INativeEngine> _nativeEngines;

    private RunicConfig _draft;
    private bool _hasPendingSave;
    private bool _isSaving;
    private bool _suppressExternalReload;
    private bool _closed;

    public event Action<string, bool>? StatusChanged;
    public event Action<RunicConfig>? ExternalConfigSynced;
    public event Action<ThemeTokens>? ThemeUpdated;
    public event Action? PluginsUpdated;

    public RunicConfig Draft => _draft;
    public bool IsDarkMode => _themeProvider.ActiveTokens.IsDarkMode;
    public string ConfigFilePath => _configService.ConfigFilePath;
    public string PluginsDirectoryPath => _pluginLoader.PluginsDirectoryPath;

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
        IFileConversionProvider fileConversionProvider)
    {
        ArgumentNullException.ThrowIfNull(configService);
        ArgumentNullException.ThrowIfNull(themeProvider);
        ArgumentNullException.ThrowIfNull(pluginLoader);
        ArgumentNullException.ThrowIfNull(fontLibraryService);
        ArgumentNullException.ThrowIfNull(wallpaperAccentService);
        ArgumentNullException.ThrowIfNull(dispatcher);

        _configService = configService;
        _themeProvider = themeProvider;
        _pluginLoader = pluginLoader;
        _fontLibraryService = fontLibraryService;
        _wallpaperAccentService = wallpaperAccentService;
        _draft = configService.Current;
        _nativeEngines = [audioSpectrumProvider, screenCaptureProvider, hardwareSensorProvider, fileConversionProvider];

        _saveDebounceTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = SaveDebounceInterval,
        };
        _saveDebounceTimer.Tick += OnSaveDebounceTick;

        _configService.Changed += OnExternalConfigChanged;
        _themeProvider.ThemeChanged += OnThemeChanged;
        _pluginLoader.PluginsChanged += OnPluginsChanged;
    }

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
                    IsExternal: true,
                    Version: p.Manifest.Version,
                    Author: p.Manifest.Author,
                    Status: p.Status,
                    ErrorMessage: p.ErrorMessage,
                    SettingsSchema: p.Manifest.SettingsSchema);
            }
        }

        return new RuneDescriptor(runeId, runeId, "Custom installed Rune.", LayoutZone.Right);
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

    public void SetPluginSettingValue(string pluginId, string key, string value, bool saveImmediately = false)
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
                Modules = cfg.Modules with
                {
                    Settings = cfg.Modules.Settings with
                    {
                        Plugins = pluginsCopy,
                    },
                },
            };
        }, saveImmediately);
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

    public void UpdateDraft(Func<RunicConfig, RunicConfig> mutator, bool saveImmediately = false)
    {
        ArgumentNullException.ThrowIfNull(mutator);
        if (_closed)
        {
            return;
        }

        _draft = mutator(_draft);
        _hasPendingSave = true;

        if (saveImmediately)
        {
            _saveDebounceTimer.Stop();
            _ = PersistPendingAsync();
        }
        else
        {
            _saveDebounceTimer.Stop();
            _saveDebounceTimer.Start();
            StatusChanged?.Invoke("Saving changes...", false);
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
        }, saveImmediately: true);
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
        }, saveImmediately: true);
    }

    public void MoveRuneOrder(string runeId, int delta)
    {
        LayoutZone? currentZone = FindRuneZone(runeId);
        if (currentZone is not LayoutZone zone)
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
        }, saveImmediately: true);
    }

    public void ApplyThemePreset(string presetMode)
    {
        UpdateDraft(cfg =>
        {
            if (string.Equals(presetMode, "Light", StringComparison.OrdinalIgnoreCase))
            {
                RunicConfig light = RunicConfigDefaults.CreateLightPreset();
                return cfg with
                {
                    Appearance = cfg.Appearance with
                    {
                        ThemePreset = "Light",
                        FollowSystemTheme = false,
                        SurfaceTintHex = light.Appearance.SurfaceTintHex,
                        SurfaceOpacity = light.Appearance.SurfaceOpacity,
                        BorderColorHex = light.Appearance.BorderColorHex,
                        BorderOpacity = light.Appearance.BorderOpacity,
                        TextPrimaryHex = light.Appearance.TextPrimaryHex,
                        TextSecondaryHex = light.Appearance.TextSecondaryHex,
                        AccentHex = light.Appearance.AccentHex,
                    },
                };
            }

            if (string.Equals(presetMode, "FollowSystem", StringComparison.OrdinalIgnoreCase))
            {
                return cfg with
                {
                    Appearance = cfg.Appearance with
                    {
                        FollowSystemTheme = true,
                    },
                };
            }

            RunicConfig dark = RunicConfigDefaults.CreateDarkDefault();
            return cfg with
            {
                Appearance = cfg.Appearance with
                {
                    ThemePreset = "Dark",
                    ThemePresetId = "dark",
                    FollowSystemTheme = false,
                    SurfaceTintHex = dark.Appearance.SurfaceTintHex,
                    SurfaceOpacity = dark.Appearance.SurfaceOpacity,
                    BorderColorHex = dark.Appearance.BorderColorHex,
                    BorderOpacity = dark.Appearance.BorderOpacity,
                    TextPrimaryHex = dark.Appearance.TextPrimaryHex,
                    TextSecondaryHex = dark.Appearance.TextSecondaryHex,
                    AccentHex = dark.Appearance.AccentHex,
                },
            };
        }, saveImmediately: true);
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
        }, saveImmediately: true);
        StatusChanged?.Invoke($"Applied theme '{theme.Name}'.", false);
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
                    AnchorMode = preset.ShapeMode == BarShapeMode.DockedBar
                        ? BarAnchorMode.DockedAppBar
                        : BarAnchorMode.FloatingPill,
                    ShapeMode = preset.ShapeMode,
                },
                Layout = LayoutPresetCatalog.ApplyPreset(cfg.Layout, preset),
                Modules = cfg.Modules with { Enabled = [.. enabled.Distinct(StringComparer.OrdinalIgnoreCase)] },
            };
        }, saveImmediately: true);
        StatusChanged?.Invoke($"Applied layout preset '{preset.Name}'.", false);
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
        }, saveImmediately: true);
        StatusChanged?.Invoke($"Saved custom preset '{trimmed}'.", false);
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
                    AnchorMode = preset.ShapeMode == BarShapeMode.DockedBar
                        ? BarAnchorMode.DockedAppBar
                        : BarAnchorMode.FloatingPill,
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
        }, saveImmediately: true);
        StatusChanged?.Invoke($"Applied saved preset '{preset.Name}'.", false);
    }

    public void DeleteSavedLayoutPreset(string presetId)
    {
        UpdateDraft(cfg => cfg with
        {
            Layout = cfg.Layout with
            {
                SavedPresets = [.. cfg.Layout.SavedPresets.Where(p => !string.Equals(p.Id, presetId, StringComparison.OrdinalIgnoreCase))],
            },
        }, saveImmediately: true);
        StatusChanged?.Invoke("Deleted saved layout preset.", false);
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
            string zoneKey = zone switch
            {
                LayoutZone.Left => "left.group",
                LayoutZone.Center => "center.group",
                _ => "right.group",
            };

            List<PillGroupConfig> existing = zone switch
            {
                LayoutZone.Left => [.. groups.Left],
                LayoutZone.Center => [.. groups.Center],
                _ => [.. groups.Right],
            };

            if (existing.Count == 0 && ids.Count > 0)
            {
                existing.Add(new PillGroupConfig
                {
                    Id = zoneKey,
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
        }, saveImmediately: true);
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

    public void RefreshAdaptiveAccent()
    {
        _wallpaperAccentService.Refresh();
        StatusChanged?.Invoke("Refreshing wallpaper & Windows accent colors...", false);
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
        }, saveImmediately: true);
        StatusChanged?.Invoke($"Loaded custom font '{imported.DisplayName}'.", false);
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
        }, saveImmediately: true);
        StatusChanged?.Invoke($"Selected font '{entry.DisplayName}'.", false);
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
                }, saveImmediately: true);
            }

            StatusChanged?.Invoke($"Deleted custom font '{fileName}'.", false);
        }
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
                    new GradientStopConfig { Offset = 0f, ColorHex = "#1A1F2C" },
                    new GradientStopConfig { Offset = 1f, ColorHex = "#0F1219" },
                ],
            };
        }

        List<GradientStopConfig> stops = new(spec.Stops.Count);
        for (int i = 0; i < spec.Stops.Count; i++)
        {
            stops.Add(new GradientStopConfig
            {
                Offset = spec.Stops[i].Offset,
                ColorHex = spec.Stops[i].ColorHex,
            });
        }

        return new GradientConfig
        {
            Enabled = true,
            AngleDegrees = spec.AngleDegrees,
            Stops = stops,
        };
    }

    public async Task ResetToDefaultsAsync()
    {
        if (_closed)
        {
            return;
        }

        _saveDebounceTimer.Stop();
        _hasPendingSave = false;
        _suppressExternalReload = true;
        try
        {
            await _configService.ResetToDefaultsAsync().ConfigureAwait(true);
            _draft = _configService.Current;
            ExternalConfigSynced?.Invoke(_draft);
            StatusChanged?.Invoke("Reset to defaults.", false);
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
            _saveDebounceTimer.Stop();
            _hasPendingSave = false;
            _draft = imported;
            _suppressExternalReload = true;
            try
            {
                _ = await _configService.SaveAsync(imported).ConfigureAwait(true);
                _draft = _configService.Current;
            }
            finally
            {
                _suppressExternalReload = false;
            }

            ExternalConfigSynced?.Invoke(_draft);
            StatusChanged?.Invoke($"Imported preset from {Path.GetFileName(filePath)}.", false);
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

    public void CloseAndFlush()
    {
        if (_closed)
        {
            return;
        }

        _saveDebounceTimer.Stop();
        bool flush = _hasPendingSave;
        RunicConfig finalDraft = _draft;
        _hasPendingSave = false;
        _closed = true;

        _configService.Changed -= OnExternalConfigChanged;
        _themeProvider.ThemeChanged -= OnThemeChanged;
        _pluginLoader.PluginsChanged -= OnPluginsChanged;

        if (flush)
        {
            _ = FlushFinalSaveAsync(finalDraft);
        }
    }

    private async Task FlushFinalSaveAsync(RunicConfig snapshot)
    {
        try
        {
            _ = await _configService.SaveAsync(snapshot).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            // Ignore shutdown/transient write error on window close.
        }
    }

    private void OnSaveDebounceTick(object? sender, EventArgs e)
    {
        _saveDebounceTimer.Stop();
        _ = PersistPendingAsync();
    }

    private async Task PersistPendingAsync()
    {
        if (_closed || _isSaving || !_hasPendingSave)
        {
            return;
        }

        _isSaving = true;
        _hasPendingSave = false;
        RunicConfig snapshot = _draft;
        _suppressExternalReload = true;

        try
        {
            _ = await _configService.SaveAsync(snapshot).ConfigureAwait(true);
            StatusChanged?.Invoke("Saved atomically to config.json", false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusChanged?.Invoke($"Save failed: {ex.Message}", true);
        }
        finally
        {
            _suppressExternalReload = false;
            _isSaving = false;
        }

        if (_hasPendingSave && !_closed)
        {
            _saveDebounceTimer.Stop();
            _saveDebounceTimer.Start();
        }
    }

    private void OnExternalConfigChanged(object? sender, ConfigReloadEventArgs e)
    {
        if (_closed || _suppressExternalReload || e.WarningMessage is not null)
        {
            return;
        }

        _draft = _configService.Current;
        ExternalConfigSynced?.Invoke(_draft);
    }

    private void OnThemeChanged(object? sender, ThemeTokens tokens)
    {
        if (!_closed)
        {
            ThemeUpdated?.Invoke(tokens);
        }
    }

    private void OnPluginsChanged(object? sender, EventArgs e)
    {
        if (!_closed)
        {
            PluginsUpdated?.Invoke();
        }
    }

    private static List<string> GetListForZone(List<string> left, List<string> center, List<string> right, LayoutZone zone) =>
        zone switch
        {
            LayoutZone.Left => left,
            LayoutZone.Center => center,
            _ => right,
        };

    private static bool ContainsId(IReadOnlyList<string> list, string runeId) =>
        FindIndex(list, runeId) >= 0;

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

        return new LayoutGroupsConfig
        {
            Left = syncedLeft,
            Center = syncedCenter,
            Right = syncedRight,
        };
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
