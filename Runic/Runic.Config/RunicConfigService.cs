using System.Globalization;
using System.Text.Json;
using Runic.Config.Defaults;
using Runic.Config.Schema;
using Runic.Core.Contracts;

namespace Runic.Config;

/// <summary>
/// Manages %APPDATA%\Runic\config.json loading, default generation, validation clamping,
/// hex color verification, and a 200 ms debounced FileSystemWatcher handling atomic editor saves
/// with 3x sharing-violation retries and graceful fallback on corrupt JSON.
/// </summary>
public sealed class RunicConfigService : IConfigService, IDisposable
{
    private const int WatcherDebounceMs = 200;
    private const int MaxReadRetries = 3;
    private const int RetryDelayMs = 40;

    private readonly Lock _gate = new();
    private readonly Timer _debounceTimer;
    private FileSystemWatcher? _watcher;

    private RunicConfig _current = RunicConfigDefaults.CreateDarkDefault();
    private ConfigSnapshotSummary _summary;
    private const int WatcherCooldownMs = 600;
    private int _suppressWatcherCount;
    private long _suppressWatcherUntilUtcTicks;
    private bool _disposed;

    public string ConfigDirectoryPath { get; }
    public string ConfigFilePath { get; }

    public event EventHandler<ConfigReloadEventArgs>? Changed;

    public RunicConfigService()
        : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Runic"))
    {
    }

    public RunicConfigService(string configDirectoryPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configDirectoryPath);

        ConfigDirectoryPath = configDirectoryPath;
        ConfigFilePath = Path.Combine(configDirectoryPath, "config.json");
        _summary = BuildSummary(_current, isValid: true);
        _debounceTimer = new Timer(OnDebounceTimerElapsed, null, Timeout.Infinite, Timeout.Infinite);
    }

    public RunicConfig Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    public ConfigSnapshotSummary Summary
    {
        get
        {
            lock (_gate)
            {
                return _summary;
            }
        }
    }

    public void StartWatching()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_watcher is not null)
        {
            return;
        }

        Directory.CreateDirectory(ConfigDirectoryPath);

        _watcher = new FileSystemWatcher(ConfigDirectoryPath)
        {
            Filter = "*.*",
            IncludeSubdirectories = false,
            NotifyFilter = NotifyFilters.LastWrite
                         | NotifyFilters.FileName
                         | NotifyFilters.CreationTime
                         | NotifyFilters.Size,
        };

        _watcher.Changed += OnWatcherEvent;
        _watcher.Created += OnWatcherEvent;
        _watcher.Renamed += OnWatcherRenamed;
        _watcher.EnableRaisingEvents = true;
    }

    public async Task<ConfigSnapshotSummary> ReloadAsync(CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(ConfigDirectoryPath);

        if (!File.Exists(ConfigFilePath))
        {
            await ResetToDefaultsAsync(cancellationToken).ConfigureAwait(false);
            return Summary;
        }

        string? warning = null;
        RunicConfig? parsed = null;
        bool migratedSchema = false;

        try
        {
            string json = await ReadFileWithRetryAsync(ConfigFilePath, cancellationToken).ConfigureAwait(false);
            parsed = JsonSerializer.Deserialize(json, RunicConfigJsonContext.Default.RunicConfig);
            if (parsed is null)
            {
                warning = "config.json deserialized to null; retaining previous valid configuration.";
            }
            else
            {
                parsed = MigrateSchemaIfNeeded(parsed, out migratedSchema);
                parsed = ClampAndValidate(parsed);
            }
        }
        catch (JsonException ex)
        {
            warning = $"Invalid JSON in config.json ({ex.Message}); retaining previous valid configuration.";
        }
        catch (IOException ex)
        {
            warning = $"Failed reading config.json after {MaxReadRetries} retries ({ex.Message}); retaining previous valid configuration.";
        }

        if (migratedSchema && parsed is not null)
        {
            try
            {
                return await SaveAsync(parsed, cancellationToken).ConfigureAwait(false);
            }
            catch (IOException)
            {
                // Keep migrated config in memory even if disk write fails transiently.
            }
            catch (UnauthorizedAccessException)
            {
                // Keep migrated config in memory even if disk write fails transiently.
            }
        }

        ConfigSnapshotSummary nextSummary;
        lock (_gate)
        {
            if (parsed is not null)
            {
                _current = parsed;
            }

            _summary = BuildSummary(_current, isValid: warning is null);
            nextSummary = _summary;
        }

        Changed?.Invoke(this, new ConfigReloadEventArgs(nextSummary, warning));
        return nextSummary;
    }

    public async Task<ConfigSnapshotSummary> SaveAsync(RunicConfig updated, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(updated);
        ObjectDisposedException.ThrowIf(_disposed, this);

        Directory.CreateDirectory(ConfigDirectoryPath);
        RunicConfig validated = ClampAndValidate(updated);
        string json = JsonSerializer.Serialize(validated, RunicConfigJsonContext.Default.RunicConfig);

        _ = Interlocked.Increment(ref _suppressWatcherCount);
        try
        {
            await WriteAtomicAsync(ConfigFilePath, json, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            // Keep watcher suppressed briefly after File.Move so async OS rename/change events
            // from our own save never bounce back as a second concurrent reload.
            long untilTicks = DateTime.UtcNow.AddMilliseconds(WatcherCooldownMs).Ticks;
            _ = Interlocked.Exchange(ref _suppressWatcherUntilUtcTicks, untilTicks);
            _ = Interlocked.Decrement(ref _suppressWatcherCount);
        }

        ConfigSnapshotSummary nextSummary;
        lock (_gate)
        {
            _current = validated;
            _summary = BuildSummary(validated, isValid: true);
            nextSummary = _summary;
        }

        Changed?.Invoke(this, new ConfigReloadEventArgs(nextSummary));
        return nextSummary;
    }

    public static string SerializeConfig(RunicConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        RunicConfig validated = ClampAndValidate(config);
        return JsonSerializer.Serialize(validated, RunicConfigJsonContext.Default.RunicConfig);
    }

    public async Task<ConfigSnapshotSummary> SaveJsonAsync(string configJson, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configJson);

        RunicConfig parsed = JsonSerializer.Deserialize(configJson, RunicConfigJsonContext.Default.RunicConfig)
            ?? throw new InvalidDataException("Configuration JSON deserialized to null.");

        parsed = MigrateSchemaIfNeeded(parsed, out _);
        return await SaveAsync(parsed, cancellationToken).ConfigureAwait(false);
    }

    public static async Task ExportPresetAsync(RunicConfig config, string destinationPath, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);

        string? directory = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        RunicConfig validated = ClampAndValidate(config);
        string json = JsonSerializer.Serialize(validated, RunicConfigJsonContext.Default.RunicConfig);
        await WriteAtomicAsync(destinationPath, json, cancellationToken).ConfigureAwait(false);
    }

    public static async Task<RunicConfig> ImportPresetAsync(string sourcePath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);

        string json = await ReadFileWithRetryAsync(sourcePath, cancellationToken).ConfigureAwait(false);
        RunicConfig parsed = JsonSerializer.Deserialize(json, RunicConfigJsonContext.Default.RunicConfig)
            ?? throw new InvalidDataException("Preset JSON deserialized to null.");

        parsed = MigrateSchemaIfNeeded(parsed, out _);
        return ClampAndValidate(parsed);
    }

    public async Task ResetToDefaultsAsync(CancellationToken cancellationToken = default)
    {
        RunicConfig defaults = RunicConfigDefaults.CreateDarkDefault();
        _ = await SaveAsync(defaults, cancellationToken).ConfigureAwait(false);
    }

    private static async Task WriteAtomicAsync(string destinationPath, string contents, CancellationToken cancellationToken)
    {
        string directory = Path.GetDirectoryName(destinationPath)
            ?? throw new InvalidOperationException("Destination path must include a directory.");
        Directory.CreateDirectory(directory);

        string tempPath = Path.Combine(directory, $".runic.{Guid.NewGuid():N}.tmp");
        try
        {
            await using (FileStream stream = new(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 4096,
                useAsync: true))
            await using (StreamWriter writer = new(stream))
            {
                await writer.WriteAsync(contents.AsMemory(), cancellationToken).ConfigureAwait(false);
                await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            File.Move(tempPath, destinationPath, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch (IOException)
            {
                // Best-effort temp cleanup.
            }
            catch (UnauthorizedAccessException)
            {
                // Best-effort temp cleanup.
            }

            throw;
        }
    }

    private static async Task<string> ReadFileWithRetryAsync(string path, CancellationToken cancellationToken)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                await using FileStream stream = new(
                    path,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);
                using StreamReader reader = new(stream);
                return await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (IOException) when (attempt < MaxReadRetries)
            {
                await Task.Delay(RetryDelayMs * attempt, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private void OnWatcherEvent(object sender, FileSystemEventArgs e)
    {
        if (MatchesConfigFile(e.FullPath))
        {
            ScheduleDebouncedReload();
        }
    }

    private void OnWatcherRenamed(object sender, RenamedEventArgs e)
    {
        if (MatchesConfigFile(e.FullPath) || MatchesConfigFile(e.OldFullPath))
        {
            ScheduleDebouncedReload();
        }
    }

    private static bool MatchesConfigFile(string path) =>
        string.Equals(Path.GetFileName(path), "config.json", StringComparison.OrdinalIgnoreCase);

    private void ScheduleDebouncedReload()
    {
        if (_disposed
            || Volatile.Read(ref _suppressWatcherCount) > 0
            || DateTime.UtcNow.Ticks < Interlocked.Read(ref _suppressWatcherUntilUtcTicks))
        {
            return;
        }

        _ = _debounceTimer.Change(WatcherDebounceMs, Timeout.Infinite);
    }

    private void OnDebounceTimerElapsed(object? state)
    {
        if (_disposed)
        {
            return;
        }

        _ = ReloadFromWatcherSafeAsync();
    }

    private async Task ReloadFromWatcherSafeAsync()
    {
        try
        {
            _ = await ReloadAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Ignore cancellation during shutdown.
        }
        catch (ObjectDisposedException)
        {
            // Ignore race on shutdown.
        }
    }

    private static RunicConfig MigrateSchemaIfNeeded(RunicConfig parsed, out bool migrated)
    {
        migrated = false;
        if (parsed.SchemaVersion < 2)
        {
            parsed = parsed with
            {
                SchemaVersion = 2,
                General = parsed.General with { AnchorMode = Runic.Core.Models.BarAnchorMode.DockedAppBar },
            };
            migrated = true;
        }

        if (parsed.SchemaVersion < 3)
        {
            parsed = MigrateSplitSystemModules(parsed);
            migrated = true;
        }

        return parsed;
    }

    private static RunicConfig MigrateSplitSystemModules(RunicConfig cfg)
    {
        List<string> enabled = ExpandSystemEntry(cfg.Modules.Enabled, hasExistingVolume: false, hasExistingBattery: false);

        bool layoutHasVolume = ContainsId(cfg.Layout.Left, "runic.volume")
            || ContainsId(cfg.Layout.Center, "runic.volume")
            || ContainsId(cfg.Layout.Right, "runic.volume");
        bool layoutHasBattery = ContainsId(cfg.Layout.Left, "runic.battery")
            || ContainsId(cfg.Layout.Center, "runic.battery")
            || ContainsId(cfg.Layout.Right, "runic.battery");

        LayoutConfig layout = cfg.Layout with
        {
            Left = ExpandSystemEntry(cfg.Layout.Left, layoutHasVolume, layoutHasBattery),
            Center = ExpandSystemEntry(cfg.Layout.Center, layoutHasVolume, layoutHasBattery),
            Right = ExpandSystemEntry(cfg.Layout.Right, layoutHasVolume, layoutHasBattery),
            LayoutGroups = cfg.Layout.LayoutGroups is null ? null : ExpandGroups(cfg.Layout.LayoutGroups),
            SavedPresets = ExpandPresets(cfg.Layout.SavedPresets),
        };

        return cfg with
        {
            SchemaVersion = 3,
            Layout = layout,
            Modules = cfg.Modules with { Enabled = enabled },
        };
    }

    private static bool ContainsId(IReadOnlyList<string>? source, string targetId)
    {
        if (source is null)
        {
            return false;
        }

        for (int i = 0; i < source.Count; i++)
        {
            if (string.Equals(source[i], targetId, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static List<string> ExpandSystemEntry(
        IReadOnlyList<string>? source,
        bool hasExistingVolume,
        bool hasExistingBattery)
    {
        if (source is null || source.Count == 0)
        {
            return [];
        }

        bool hasSystem = false;
        bool hasVolume = hasExistingVolume;
        bool hasBattery = hasExistingBattery;
        for (int i = 0; i < source.Count; i++)
        {
            string id = source[i];
            if (string.Equals(id, "runic.system", StringComparison.OrdinalIgnoreCase)) hasSystem = true;
            else if (string.Equals(id, "runic.volume", StringComparison.OrdinalIgnoreCase)) hasVolume = true;
            else if (string.Equals(id, "runic.battery", StringComparison.OrdinalIgnoreCase)) hasBattery = true;
        }

        if (!hasSystem)
        {
            return [.. source];
        }

        List<string> result = new(source.Count + 2);
        for (int i = 0; i < source.Count; i++)
        {
            string id = source[i];
            if (string.Equals(id, "runic.system", StringComparison.OrdinalIgnoreCase))
            {
                if (!hasVolume)
                {
                    result.Add("runic.volume");
                    hasVolume = true;
                }

                if (!hasBattery)
                {
                    result.Add("runic.battery");
                    hasBattery = true;
                }

                result.Add(id);
            }
            else
            {
                result.Add(id);
            }
        }

        return result;
    }

    private static LayoutGroupsConfig ExpandGroups(LayoutGroupsConfig groups)
    {
        bool hasVol = GroupsContainId(groups.Left, "runic.volume")
            || GroupsContainId(groups.Center, "runic.volume")
            || GroupsContainId(groups.Right, "runic.volume");
        bool hasBat = GroupsContainId(groups.Left, "runic.battery")
            || GroupsContainId(groups.Center, "runic.battery")
            || GroupsContainId(groups.Right, "runic.battery");

        return new LayoutGroupsConfig
        {
            Left = ExpandGroupList(groups.Left, hasVol, hasBat),
            Center = ExpandGroupList(groups.Center, hasVol, hasBat),
            Right = ExpandGroupList(groups.Right, hasVol, hasBat),
        };
    }

    private static bool GroupsContainId(IReadOnlyList<PillGroupConfig>? groups, string targetId)
    {
        if (groups is null)
        {
            return false;
        }

        for (int i = 0; i < groups.Count; i++)
        {
            if (ContainsId(groups[i].ModuleIds, targetId))
            {
                return true;
            }
        }

        return false;
    }

    private static List<PillGroupConfig> ExpandGroupList(
        IReadOnlyList<PillGroupConfig>? groups,
        bool hasExistingVolume,
        bool hasExistingBattery)
    {
        if (groups is null || groups.Count == 0)
        {
            return [];
        }

        List<PillGroupConfig> result = new(groups.Count);
        for (int i = 0; i < groups.Count; i++)
        {
            PillGroupConfig g = groups[i];
            result.Add(g with { ModuleIds = ExpandSystemEntry(g.ModuleIds, hasExistingVolume, hasExistingBattery) });
        }

        return result;
    }

    private static List<SavedLayoutPreset> ExpandPresets(IReadOnlyList<SavedLayoutPreset>? presets)
    {
        if (presets is null || presets.Count == 0)
        {
            return [];
        }

        List<SavedLayoutPreset> result = new(presets.Count);
        for (int i = 0; i < presets.Count; i++)
        {
            SavedLayoutPreset p = presets[i];
            bool pHasVol = ContainsId(p.Left, "runic.volume") || ContainsId(p.Center, "runic.volume") || ContainsId(p.Right, "runic.volume");
            bool pHasBat = ContainsId(p.Left, "runic.battery") || ContainsId(p.Center, "runic.battery") || ContainsId(p.Right, "runic.battery");
            result.Add(p with
            {
                Left = ExpandSystemEntry(p.Left, pHasVol, pHasBat),
                Center = ExpandSystemEntry(p.Center, pHasVol, pHasBat),
                Right = ExpandSystemEntry(p.Right, pHasVol, pHasBat),
                LayoutGroups = p.LayoutGroups is null ? null : ExpandGroups(p.LayoutGroups),
            });
        }

        return result;
    }

    private static RunicConfig ClampAndValidate(RunicConfig cfg)
    {
        RunicConfig defaults = RunicConfigDefaults.CreateDarkDefault();

        return cfg with
        {
            General = cfg.General with
            {
                BarHeightDip = Math.Clamp(cfg.General.BarHeightDip, 24f, 64f),
                TopOffsetDip = Math.Clamp(cfg.General.TopOffsetDip, 0f, 64f),
                BottomGapDip = Math.Clamp(cfg.General.BottomGapDip, 0f, 24f),
                HorizontalPaddingDip = Math.Clamp(cfg.General.HorizontalPaddingDip, 0f, 64f),
                ZoneGapDip = Math.Clamp(cfg.General.ZoneGapDip, 0f, 48f),
                ItemGapDip = Math.Clamp(cfg.General.ItemGapDip, 0f, 24f),
                IslandGapDip = Math.Clamp(cfg.General.IslandGapDip, 4f, 32f),
                LogLevel = string.Equals(cfg.General.LogLevel, "Debug", StringComparison.OrdinalIgnoreCase) ? "Debug" : "Info",
                OledHoverOnly = cfg.General.OledHoverOnly with
                {
                    TriggerHeightPx = Math.Clamp(cfg.General.OledHoverOnly.TriggerHeightPx, 2, 12),
                    RevealDelayMs = Math.Clamp(cfg.General.OledHoverOnly.RevealDelayMs, 0, 2000),
                    HideDelayMs = Math.Clamp(cfg.General.OledHoverOnly.HideDelayMs, 200, 10000),
                },
            },
            Appearance = cfg.Appearance with
            {
                ThemePresetId = string.IsNullOrWhiteSpace(cfg.Appearance.ThemePresetId)
                    ? defaults.Appearance.ThemePresetId
                    : cfg.Appearance.ThemePresetId.Trim(),
                SurfaceTintHex = SanitizeHex(cfg.Appearance.SurfaceTintHex, defaults.Appearance.SurfaceTintHex),
                BorderColorHex = SanitizeHex(cfg.Appearance.BorderColorHex, defaults.Appearance.BorderColorHex),
                SubPillTintHex = SanitizeHex(cfg.Appearance.SubPillTintHex, defaults.Appearance.SubPillTintHex),
                TextPrimaryHex = SanitizeHex(cfg.Appearance.TextPrimaryHex, defaults.Appearance.TextPrimaryHex),
                TextSecondaryHex = SanitizeHex(cfg.Appearance.TextSecondaryHex, defaults.Appearance.TextSecondaryHex),
                AccentHex = SanitizeHex(cfg.Appearance.AccentHex, defaults.Appearance.AccentHex),
                AlertWarningHex = SanitizeHex(cfg.Appearance.AlertWarningHex, defaults.Appearance.AlertWarningHex),
                AlertCriticalHex = SanitizeHex(cfg.Appearance.AlertCriticalHex, defaults.Appearance.AlertCriticalHex),
                SurfaceOpacity = Math.Clamp(cfg.Appearance.SurfaceOpacity, 0.1f, 1.0f),
                BorderOpacity = Math.Clamp(cfg.Appearance.BorderOpacity, 0f, 1.0f),
                BorderWidthDip = Math.Clamp(cfg.Appearance.BorderWidthDip, 0f, 4f),
                ShadowOpacity = Math.Clamp(cfg.Appearance.ShadowOpacity, 0f, 0.8f),
                SubPillOpacity = Math.Clamp(cfg.Appearance.SubPillOpacity, 0f, 0.6f),
                SubPillRadiusDip = Math.Clamp(cfg.Appearance.SubPillRadiusDip, 0f, 24f),
                PillCornerRadiusDip = Math.Clamp(cfg.Appearance.PillCornerRadiusDip, 0f, 32f),
                BlurSigma = Math.Clamp(cfg.Appearance.BlurSigma, 0f, 40f),
                SurfaceGradient = SanitizeGradient(cfg.Appearance.SurfaceGradient, defaults.Appearance.SurfaceGradient),
                SubPillGradient = SanitizeGradient(cfg.Appearance.SubPillGradient, defaults.Appearance.SubPillGradient),
            },
            Typography = cfg.Typography with
            {
                BaseFontSizeDip = Math.Clamp(cfg.Typography.BaseFontSizeDip, 9f, 24f),
                FontWeight = Math.Clamp(cfg.Typography.FontWeight, 100, 900),
                CustomFontPath = string.IsNullOrWhiteSpace(cfg.Typography.CustomFontPath) ? null : cfg.Typography.CustomFontPath.Trim(),
            },
            Animation = cfg.Animation with
            {
                MaxRefreshHz = Math.Clamp(cfg.Animation.MaxRefreshHz, 30, 360),
                SpringStiffness = Math.Clamp(cfg.Animation.SpringStiffness, 50f, 1500f),
                SpringDamping = Math.Clamp(cfg.Animation.SpringDamping, 5f, 120f),
                SpringMass = Math.Clamp(cfg.Animation.SpringMass, 0.1f, 10f),
                OpenDelayMs = Math.Clamp(cfg.Animation.OpenDelayMs, 0, 1000),
                HideDelayMs = Math.Clamp(cfg.Animation.HideDelayMs, 0, 5000),
                HoverExpandDurationMs = Math.Clamp(cfg.Animation.HoverExpandDurationMs, 0, 1000),
                PopoverTransitionMs = Math.Clamp(cfg.Animation.PopoverTransitionMs, 0, 1000),
            },
            Layout = (cfg.Layout ?? new LayoutConfig()) with
            {
                Left = PruneRemovedModules(cfg.Layout?.Left),
                Center = PruneRemovedModules(cfg.Layout?.Center),
                Right = PruneRemovedModules(cfg.Layout?.Right),
                LayoutGroups = SanitizeLayoutGroups(cfg.Layout?.LayoutGroups),
                SavedPresets = SanitizeSavedPresets(cfg.Layout?.SavedPresets),
            },
            Popover = (cfg.Popover ?? new PopoverConfig()) with
            {
                GapDip = Math.Clamp(cfg.Popover?.GapDip ?? 6f, 0f, 32f),
                CornerRadiusDip = Math.Clamp(cfg.Popover?.CornerRadiusDip ?? 14f, 0f, 32f),
                PaddingDip = Math.Clamp(cfg.Popover?.PaddingDip ?? 14f, 0f, 48f),
                MaxWidthDip = Math.Clamp(cfg.Popover?.MaxWidthDip ?? 360f, 180f, 960f),
                MaxHeightDip = Math.Clamp(cfg.Popover?.MaxHeightDip ?? 480f, 120f, 960f),
                CloseOnOutsideClick = cfg.Popover?.CloseOnOutsideClick ?? true,
            },
            Modules = cfg.Modules with
            {
                Enabled = PruneRemovedModules(cfg.Modules.Enabled),
                Settings = (cfg.Modules.Settings ?? new ModuleSettingsCollection()) with
                {
                    DebugStatus = (cfg.Modules.Settings?.DebugStatus ?? new DebugStatusSettings()) with
                    {
                        SampleIntervalMs = Math.Clamp(cfg.Modules.Settings?.DebugStatus.SampleIntervalMs ?? 1000, 250, 10000),
                    },
                    Clock = (cfg.Modules.Settings?.Clock ?? new ClockSettings()) with
                    {
                        WorldClocks = SanitizeWorldClocks(cfg.Modules.Settings?.Clock.WorldClocks),
                    },
                    System = (cfg.Modules.Settings?.System ?? new SystemSettings()) with
                    {
                        VolumeScrollStepPercent = Math.Clamp(cfg.Modules.Settings?.System.VolumeScrollStepPercent ?? 2, 1, 20),
                        MicMuteHotkey = string.IsNullOrWhiteSpace(cfg.Modules.Settings?.System.MicMuteHotkey)
                            ? "Ctrl+Alt+M"
                            : cfg.Modules.Settings!.System.MicMuteHotkey.Trim(),
                        LowBatteryAlertPercent = Math.Clamp(cfg.Modules.Settings?.System.LowBatteryAlertPercent ?? 20, 5, 50),
                    },
                    Media = (cfg.Modules.Settings?.Media ?? new MediaSettings()) with
                    {
                        MaxWidthDip = Math.Clamp(cfg.Modules.Settings?.Media.MaxWidthDip ?? 220f, 100f, 480f),
                        AudioEffectPreset = string.IsNullOrWhiteSpace(cfg.Modules.Settings?.Media.AudioEffectPreset)
                            ? "Flat"
                            : cfg.Modules.Settings!.Media.AudioEffectPreset.Trim(),
                    },
                    ActiveWindow = (cfg.Modules.Settings?.ActiveWindow ?? new ActiveWindowSettings()) with
                    {
                        MaxWidthDip = Math.Clamp(cfg.Modules.Settings?.ActiveWindow.MaxWidthDip ?? 240f, 80f, 600f),
                    },
                    Clipboard = (cfg.Modules.Settings?.Clipboard ?? new ClipboardSettings()) with
                    {
                        Hotkey = SanitizeHotkey(cfg.Modules.Settings?.Clipboard.Hotkey),
                        MaxItems = Math.Clamp(cfg.Modules.Settings?.Clipboard.MaxItems ?? 20, 5, 100),
                        MaxImageEntries = Math.Clamp(cfg.Modules.Settings?.Clipboard.MaxImageEntries ?? 5, 0, 20),
                        MaxImageBytes = Math.Clamp(cfg.Modules.Settings?.Clipboard.MaxImageBytes ?? 2_097_152, 65_536, 8_388_608),
                    },
                    FileShelf = (cfg.Modules.Settings?.FileShelf ?? new FileShelfSettings()) with
                    {
                        Hotkey = SanitizeHotkey(cfg.Modules.Settings?.FileShelf.Hotkey),
                        MaxItems = Math.Clamp(cfg.Modules.Settings?.FileShelf.MaxItems ?? 25, 5, 100),
                        DefaultSort = string.IsNullOrWhiteSpace(cfg.Modules.Settings?.FileShelf.DefaultSort)
                            ? "DateAdded"
                            : cfg.Modules.Settings!.FileShelf.DefaultSort.Trim(),
                        DefaultFilter = string.IsNullOrWhiteSpace(cfg.Modules.Settings?.FileShelf.DefaultFilter)
                            ? "All"
                            : cfg.Modules.Settings!.FileShelf.DefaultFilter.Trim(),
                    },
                    Stats = (cfg.Modules.Settings?.Stats ?? new StatsSettings()) with
                    {
                        SampleIntervalMs = Math.Clamp(cfg.Modules.Settings?.Stats.SampleIntervalMs ?? 1500, 1000, 5000),
                    },
                    Weather = (cfg.Modules.Settings?.Weather ?? new WeatherSettings()) with
                    {
                        LocationName = string.IsNullOrWhiteSpace(cfg.Modules.Settings?.Weather.LocationName)
                            ? "London"
                            : cfg.Modules.Settings!.Weather.LocationName.Trim(),
                        Latitude = Math.Clamp(cfg.Modules.Settings?.Weather.Latitude ?? 51.5072, -90d, 90d),
                        Longitude = Math.Clamp(cfg.Modules.Settings?.Weather.Longitude ?? -0.1276, -180d, 180d),
                        RefreshMinutes = Math.Clamp(cfg.Modules.Settings?.Weather.RefreshMinutes ?? 30, 10, 180),
                    },
                    Timer = (cfg.Modules.Settings?.Timer ?? new TimerSettings()) with
                    {
                        Hotkey = SanitizeHotkey(cfg.Modules.Settings?.Timer.Hotkey),
                        FocusMinutes = Math.Clamp(cfg.Modules.Settings?.Timer.FocusMinutes ?? 25, 1, 180),
                        ShortBreakMinutes = Math.Clamp(cfg.Modules.Settings?.Timer.ShortBreakMinutes ?? 5, 1, 60),
                        LongBreakMinutes = Math.Clamp(cfg.Modules.Settings?.Timer.LongBreakMinutes ?? 15, 1, 90),
                    },
                    Tasks = (cfg.Modules.Settings?.Tasks ?? new TasksSettings()) with
                    {
                        DefaultSnoozeMinutes = Math.Clamp(cfg.Modules.Settings?.Tasks.DefaultSnoozeMinutes ?? 10, 1, 120),
                    },
                    Notes = (cfg.Modules.Settings?.Notes ?? new NotesSettings()) with
                    {
                        Hotkey = SanitizeHotkey(cfg.Modules.Settings?.Notes.Hotkey),
                        MaxLength = Math.Clamp(cfg.Modules.Settings?.Notes.MaxLength ?? 8000, 500, 64_000),
                    },
                    AiAgent = (cfg.Modules.Settings?.AiAgent ?? new AiAgentSettings()) with
                    {
                        StatusFilePath = cfg.Modules.Settings?.AiAgent.StatusFilePath?.Trim() ?? string.Empty,
                    },
                    Servers = (cfg.Modules.Settings?.Servers ?? new ServersSettings()) with
                    {
                        PortsCsv = string.IsNullOrWhiteSpace(cfg.Modules.Settings?.Servers.PortsCsv)
                            ? "3000,3001,4200,5000,5173,5174,8000,8080,8443"
                            : cfg.Modules.Settings!.Servers.PortsCsv.Trim(),
                        AutoRefreshSeconds = Math.Clamp(cfg.Modules.Settings?.Servers.AutoRefreshSeconds ?? 0, 0, 120),
                    },
                    Capture = (cfg.Modules.Settings?.Capture ?? new CaptureSettings()) with
                    {
                        RecordHotkey = string.IsNullOrWhiteSpace(cfg.Modules.Settings?.Capture.RecordHotkey)
                            ? "Win+Alt+R"
                            : cfg.Modules.Settings!.Capture.RecordHotkey.Trim(),
                    },
                    Notifications = (cfg.Modules.Settings?.Notifications ?? new NotificationsSettings()) with
                    {
                        MaxItems = Math.Clamp(cfg.Modules.Settings?.Notifications.MaxItems ?? 50, 10, 200),
                    },
                    WebDrawer = (cfg.Modules.Settings?.WebDrawer ?? new WebDrawerSettings()) with
                    {
                        TintMode = string.IsNullOrWhiteSpace(cfg.Modules.Settings?.WebDrawer.TintMode)
                            ? "Auto"
                            : cfg.Modules.Settings!.WebDrawer.TintMode.Trim(),
                        Bookmarks = SanitizeBookmarks(cfg.Modules.Settings?.WebDrawer.Bookmarks),
                    },
                    Launcher = (cfg.Modules.Settings?.Launcher ?? new LauncherSettings()) with
                    {
                        Hotkey = SanitizeHotkey(cfg.Modules.Settings?.Launcher.Hotkey),
                        ActivePresetId = string.IsNullOrWhiteSpace(cfg.Modules.Settings?.Launcher.ActivePresetId)
                            ? "coding"
                            : cfg.Modules.Settings!.Launcher.ActivePresetId.Trim(),
                        Presets = SanitizeLauncherPresets(cfg.Modules.Settings?.Launcher.Presets),
                    },
                    Power = cfg.Modules.Settings?.Power ?? new PowerPillSettings(),
                    Plugins = SanitizePluginSettings(cfg.Modules.Settings?.Plugins),
                },
            },
        };
    }

    private static List<WorldClockPinConfig> SanitizeWorldClocks(IReadOnlyList<WorldClockPinConfig>? source)
    {
        if (source is null || source.Count == 0)
        {
            return [];
        }

        List<WorldClockPinConfig> result = new(Math.Min(source.Count, 8));
        for (int i = 0; i < source.Count && result.Count < 8; i++)
        {
            WorldClockPinConfig item = source[i];
            if (item is null || string.IsNullOrWhiteSpace(item.TimeZoneId))
            {
                continue;
            }

            string label = string.IsNullOrWhiteSpace(item.Label) ? item.TimeZoneId.Trim() : item.Label.Trim();
            result.Add(new WorldClockPinConfig { Label = label, TimeZoneId = item.TimeZoneId.Trim() });
        }

        return result;
    }

    private static List<BookmarkConfig> SanitizeBookmarks(IReadOnlyList<BookmarkConfig>? source)
    {
        if (source is null || source.Count == 0)
        {
            return [.. new WebDrawerSettings().Bookmarks];
        }

        List<BookmarkConfig> result = new(Math.Min(source.Count, 30));
        for (int i = 0; i < source.Count && result.Count < 30; i++)
        {
            BookmarkConfig b = source[i];
            if (b is null || string.IsNullOrWhiteSpace(b.Url))
            {
                continue;
            }

            string id = string.IsNullOrWhiteSpace(b.Id) ? string.Create(CultureInfo.InvariantCulture, $"bm.{i}") : b.Id.Trim();
            string title = string.IsNullOrWhiteSpace(b.Title) ? b.Url.Trim() : b.Title.Trim();
            string category = string.IsNullOrWhiteSpace(b.Category) ? "General" : b.Category.Trim();
            string? colorHex = string.IsNullOrWhiteSpace(b.ColorHex) ? null : b.ColorHex.Trim();
            result.Add(new BookmarkConfig { Id = id, Title = title, Url = b.Url.Trim(), Category = category, ColorHex = colorHex });
        }

        return result.Count > 0 ? result : [.. new WebDrawerSettings().Bookmarks];
    }

    private static List<LauncherPresetConfig> SanitizeLauncherPresets(IReadOnlyList<LauncherPresetConfig>? source)
    {
        if (source is null || source.Count == 0)
        {
            return [.. new LauncherSettings().Presets];
        }

        List<LauncherPresetConfig> result = new(Math.Min(source.Count, 12));
        for (int i = 0; i < source.Count && result.Count < 12; i++)
        {
            LauncherPresetConfig p = source[i];
            if (p is null || string.IsNullOrWhiteSpace(p.Name))
            {
                continue;
            }

            List<LauncherEntryConfig> entries = [];
            if (p.Entries is not null)
            {
                for (int j = 0; j < p.Entries.Count && entries.Count < 16; j++)
                {
                    LauncherEntryConfig e = p.Entries[j];
                    if (e is null || string.IsNullOrWhiteSpace(e.Target))
                    {
                        continue;
                    }

                    entries.Add(new LauncherEntryConfig
                    {
                        Id = string.IsNullOrWhiteSpace(e.Id) ? string.Create(CultureInfo.InvariantCulture, $"entry.{i}.{j}") : e.Id.Trim(),
                        Label = string.IsNullOrWhiteSpace(e.Label) ? e.Target.Trim() : e.Label.Trim(),
                        Target = e.Target.Trim(),
                        Kind = string.IsNullOrWhiteSpace(e.Kind) ? "App" : e.Kind.Trim(),
                    });
                }
            }

            result.Add(new LauncherPresetConfig
            {
                Id = string.IsNullOrWhiteSpace(p.Id) ? string.Create(CultureInfo.InvariantCulture, $"preset.{i}") : p.Id.Trim(),
                Name = p.Name.Trim(),
                Entries = entries,
            });
        }

        return result.Count > 0 ? result : [.. new LauncherSettings().Presets];
    }

    private static Dictionary<string, Dictionary<string, string>> SanitizePluginSettings(
        Dictionary<string, Dictionary<string, string>>? source)
    {
        Dictionary<string, Dictionary<string, string>> result = new(StringComparer.OrdinalIgnoreCase);
        if (source is null)
        {
            return result;
        }

        foreach (KeyValuePair<string, Dictionary<string, string>> pluginEntry in source)
        {
            if (string.IsNullOrWhiteSpace(pluginEntry.Key) || pluginEntry.Value is null)
            {
                continue;
            }

            Dictionary<string, string> settings = new(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, string> kvp in pluginEntry.Value)
            {
                if (!string.IsNullOrWhiteSpace(kvp.Key))
                {
                    settings[kvp.Key] = kvp.Value ?? string.Empty;
                }
            }

            result[pluginEntry.Key] = settings;
        }

        return result;
    }

    private static GradientConfig SanitizeGradient(GradientConfig? source, GradientConfig fallback)
    {
        if (source is null)
        {
            return fallback;
        }

        List<GradientStopConfig> stops = [];
        if (source.Stops is not null)
        {
            for (int i = 0; i < source.Stops.Count && stops.Count < 8; i++)
            {
                GradientStopConfig s = source.Stops[i];
                if (s is null)
                {
                    continue;
                }

                stops.Add(new GradientStopConfig
                {
                    Offset = Math.Clamp(s.Offset, 0f, 1f),
                    ColorHex = SanitizeHex(s.ColorHex, "#1A1F2C"),
                });
            }
        }

        if (stops.Count < 2)
        {
            stops = [.. fallback.Stops];
        }

        stops.Sort(static (a, b) => a.Offset.CompareTo(b.Offset));

        return new GradientConfig
        {
            Enabled = source.Enabled,
            AngleDegrees = Math.Clamp(source.AngleDegrees, 0f, 360f),
            Stops = stops,
        };
    }

    private static LayoutGroupsConfig? SanitizeLayoutGroups(LayoutGroupsConfig? source)
    {
        if (source is null)
        {
            return null;
        }

        List<PillGroupConfig> left = SanitizeGroupList(source.Left);
        List<PillGroupConfig> center = SanitizeGroupList(source.Center);
        List<PillGroupConfig> right = SanitizeGroupList(source.Right);
        if (left.Count == 0 && center.Count == 0 && right.Count == 0)
        {
            return null;
        }

        return new LayoutGroupsConfig { Left = left, Center = center, Right = right };
    }

    private static List<PillGroupConfig> SanitizeGroupList(IReadOnlyList<PillGroupConfig>? groups)
    {
        if (groups is null || groups.Count == 0)
        {
            return [];
        }

        List<PillGroupConfig> result = new(groups.Count);
        for (int i = 0; i < groups.Count; i++)
        {
            PillGroupConfig g = groups[i];
            if (g is null || g.ModuleIds is null || g.ModuleIds.Count == 0)
            {
                continue;
            }

            List<string> prunedIds = PruneRemovedModules(g.ModuleIds);
            if (prunedIds.Count == 0)
            {
                continue;
            }

            result.Add(g with
            {
                Id = string.IsNullOrWhiteSpace(g.Id) ? string.Create(CultureInfo.InvariantCulture, $"group.{i}") : g.Id.Trim(),
                Label = string.IsNullOrWhiteSpace(g.Label) ? "Group" : g.Label.Trim(),
                ModuleIds = prunedIds,
                SubPillTintHex = string.IsNullOrWhiteSpace(g.SubPillTintHex) ? null : SanitizeHex(g.SubPillTintHex, "#FFFFFF"),
            });
        }

        return result;
    }

    private static List<SavedLayoutPreset> SanitizeSavedPresets(IReadOnlyList<SavedLayoutPreset>? source)
    {
        if (source is null || source.Count == 0)
        {
            return [];
        }

        List<SavedLayoutPreset> result = new(Math.Min(source.Count, 24));
        for (int i = 0; i < source.Count && result.Count < 24; i++)
        {
            SavedLayoutPreset p = source[i];
            if (p is null || string.IsNullOrWhiteSpace(p.Name))
            {
                continue;
            }

            result.Add(p with
            {
                Id = string.IsNullOrWhiteSpace(p.Id) ? Guid.NewGuid().ToString("N") : p.Id.Trim(),
                Name = p.Name.Trim(),
                Left = PruneRemovedModules(p.Left),
                Center = PruneRemovedModules(p.Center),
                Right = PruneRemovedModules(p.Right),
                LayoutGroups = SanitizeLayoutGroups(p.LayoutGroups),
            });
        }

        return result;
    }

    private static List<string> PruneRemovedModules(IReadOnlyList<string>? source)
    {
        if (source is null || source.Count == 0)
        {
            return [];
        }

        List<string> result = new(source.Count);
        for (int i = 0; i < source.Count; i++)
        {
            string? id = source[i];
            if (string.IsNullOrWhiteSpace(id))
            {
                continue;
            }

            string trimmed = id.Trim();
            if (string.Equals(trimmed, "runic.search", StringComparison.OrdinalIgnoreCase)
                || string.Equals(trimmed, "hello.rune", StringComparison.OrdinalIgnoreCase)
                || string.Equals(trimmed, "sample.hello", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            result.Add(id);
        }

        return result;
    }

    private static string SanitizeHotkey(string? candidate) =>
        string.IsNullOrWhiteSpace(candidate) ? string.Empty : candidate.Trim();

    private static string SanitizeHex(string? candidate, string fallback)
    {
        if (string.IsNullOrWhiteSpace(candidate))
        {
            return fallback;
        }

        string trimmed = candidate.Trim();
        if (!trimmed.StartsWith('#'))
        {
            return fallback;
        }

        int digits = trimmed.Length - 1;
        if (digits is not (3 or 4 or 6 or 8))
        {
            return fallback;
        }

        for (int i = 1; i < trimmed.Length; i++)
        {
            char c = trimmed[i];
            bool isHex = c is (>= '0' and <= '9') or (>= 'a' and <= 'f') or (>= 'A' and <= 'F');
            if (!isHex)
            {
                return fallback;
            }
        }

        return trimmed;
    }

    private ConfigSnapshotSummary BuildSummary(RunicConfig config, bool isValid) =>
        new(
            ConfigFilePath,
            config.General.AnchorMode,
            config.General.MonitorTarget,
            config.General.HideInFullscreen,
            isValid);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _ = _debounceTimer.Change(Timeout.Infinite, Timeout.Infinite);
        _debounceTimer.Dispose();

        if (_watcher is not null)
        {
            _watcher.EnableRaisingEvents = false;
            _watcher.Changed -= OnWatcherEvent;
            _watcher.Created -= OnWatcherEvent;
            _watcher.Renamed -= OnWatcherRenamed;
            _watcher.Dispose();
            _watcher = null;
        }
    }
}
