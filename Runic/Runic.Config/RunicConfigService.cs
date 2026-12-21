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
    private int _suppressWatcherCount;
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

    public async Task<ConfigSnapshotSummary> SaveJsonAsync(string configJson, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configJson);

        RunicConfig parsed = JsonSerializer.Deserialize(configJson, RunicConfigJsonContext.Default.RunicConfig)
            ?? throw new InvalidDataException("Configuration JSON deserialized to null.");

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
        if (_disposed || Volatile.Read(ref _suppressWatcherCount) > 0)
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

    private static RunicConfig ClampAndValidate(RunicConfig cfg)
    {
        RunicConfig defaults = RunicConfigDefaults.CreateDarkDefault();

        return cfg with
        {
            General = cfg.General with
            {
                BarHeightDip = Math.Clamp(cfg.General.BarHeightDip, 24f, 64f),
                TopOffsetDip = Math.Clamp(cfg.General.TopOffsetDip, 0f, 64f),
                HorizontalPaddingDip = Math.Clamp(cfg.General.HorizontalPaddingDip, 0f, 64f),
                ZoneGapDip = Math.Clamp(cfg.General.ZoneGapDip, 0f, 48f),
                OledHoverOnly = cfg.General.OledHoverOnly with
                {
                    TriggerHeightPx = Math.Clamp(cfg.General.OledHoverOnly.TriggerHeightPx, 2, 12),
                    RevealDelayMs = Math.Clamp(cfg.General.OledHoverOnly.RevealDelayMs, 0, 2000),
                    HideDelayMs = Math.Clamp(cfg.General.OledHoverOnly.HideDelayMs, 200, 10000),
                },
            },
            Appearance = cfg.Appearance with
            {
                SurfaceTintHex = SanitizeHex(cfg.Appearance.SurfaceTintHex, defaults.Appearance.SurfaceTintHex),
                BorderColorHex = SanitizeHex(cfg.Appearance.BorderColorHex, defaults.Appearance.BorderColorHex),
                TextPrimaryHex = SanitizeHex(cfg.Appearance.TextPrimaryHex, defaults.Appearance.TextPrimaryHex),
                TextSecondaryHex = SanitizeHex(cfg.Appearance.TextSecondaryHex, defaults.Appearance.TextSecondaryHex),
                AccentHex = SanitizeHex(cfg.Appearance.AccentHex, defaults.Appearance.AccentHex),
                AlertWarningHex = SanitizeHex(cfg.Appearance.AlertWarningHex, defaults.Appearance.AlertWarningHex),
                AlertCriticalHex = SanitizeHex(cfg.Appearance.AlertCriticalHex, defaults.Appearance.AlertCriticalHex),
                SurfaceOpacity = Math.Clamp(cfg.Appearance.SurfaceOpacity, 0.1f, 1.0f),
                BorderOpacity = Math.Clamp(cfg.Appearance.BorderOpacity, 0f, 1.0f),
                BorderWidthDip = Math.Clamp(cfg.Appearance.BorderWidthDip, 0f, 4f),
                PillCornerRadiusDip = Math.Clamp(cfg.Appearance.PillCornerRadiusDip, 0f, 32f),
                BlurSigma = Math.Clamp(cfg.Appearance.BlurSigma, 0f, 40f),
            },
            Typography = cfg.Typography with
            {
                BaseFontSizeDip = Math.Clamp(cfg.Typography.BaseFontSizeDip, 9f, 24f),
                FontWeight = Math.Clamp(cfg.Typography.FontWeight, 100, 900),
            },
            Animation = cfg.Animation with
            {
                MaxRefreshHz = Math.Clamp(cfg.Animation.MaxRefreshHz, 30, 360),
                SpringStiffness = Math.Clamp(cfg.Animation.SpringStiffness, 50f, 1500f),
                SpringDamping = Math.Clamp(cfg.Animation.SpringDamping, 5f, 120f),
                SpringMass = Math.Clamp(cfg.Animation.SpringMass, 0.1f, 10f),
                HoverExpandDurationMs = Math.Clamp(cfg.Animation.HoverExpandDurationMs, 0, 1000),
            },
            Layout = (cfg.Layout ?? new LayoutConfig()) with
            {
                Left = cfg.Layout?.Left ?? [],
                Center = cfg.Layout?.Center ?? [],
                Right = cfg.Layout?.Right ?? [],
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
                Enabled = cfg.Modules.Enabled ?? [],
                Settings = (cfg.Modules.Settings ?? new ModuleSettingsCollection()) with
                {
                    DebugStatus = (cfg.Modules.Settings?.DebugStatus ?? new DebugStatusSettings()) with
                    {
                        SampleIntervalMs = Math.Clamp(cfg.Modules.Settings?.DebugStatus.SampleIntervalMs ?? 1000, 250, 10000),
                    },
                    Clock = cfg.Modules.Settings?.Clock ?? new ClockSettings(),
                    System = (cfg.Modules.Settings?.System ?? new SystemSettings()) with
                    {
                        VolumeScrollStepPercent = Math.Clamp(cfg.Modules.Settings?.System.VolumeScrollStepPercent ?? 2, 1, 20),
                    },
                    Media = (cfg.Modules.Settings?.Media ?? new MediaSettings()) with
                    {
                        MaxWidthDip = Math.Clamp(cfg.Modules.Settings?.Media.MaxWidthDip ?? 220f, 100f, 480f),
                    },
                    Plugins = SanitizePluginSettings(cfg.Modules.Settings?.Plugins),
                },
            },
        };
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
