using System.Text.Json;
using Runic.Config.Defaults;
using Runic.Config.Schema;
using Runic.Core.Contracts;

namespace Runic.Config;

/// <summary>
/// Manages %APPDATA%\Runic\config.json loading, default generation, validation, and safe fallback.
/// Phase 4 attaches the debounced FileSystemWatcher for live hot-reload.
/// </summary>
public sealed class RunicConfigService : IConfigService
{
    private readonly Lock _gate = new();
    private RunicConfig _current = RunicConfigDefaults.CreateDarkDefault();
    private ConfigSnapshotSummary _summary;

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
            string json = await File.ReadAllTextAsync(ConfigFilePath, cancellationToken).ConfigureAwait(false);
            parsed = JsonSerializer.Deserialize(json, RunicConfigJsonContext.Default.RunicConfig);
            if (parsed is null)
            {
                warning = "config.json deserialized to null; retaining previous configuration.";
            }
            else
            {
                parsed = ClampConfig(parsed);
            }
        }
        catch (JsonException ex)
        {
            warning = $"Invalid JSON in config.json ({ex.Message}); retaining previous configuration.";
        }
        catch (IOException ex)
        {
            warning = $"Failed reading config.json ({ex.Message}); retaining previous configuration.";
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

    public async Task ResetToDefaultsAsync(CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(ConfigDirectoryPath);

        RunicConfig defaults = RunicConfigDefaults.CreateDarkDefault();
        string json = JsonSerializer.Serialize(defaults, RunicConfigJsonContext.Default.RunicConfig);
        await File.WriteAllTextAsync(ConfigFilePath, json, cancellationToken).ConfigureAwait(false);

        ConfigSnapshotSummary nextSummary;
        lock (_gate)
        {
            _current = defaults;
            _summary = BuildSummary(defaults, isValid: true);
            nextSummary = _summary;
        }

        Changed?.Invoke(this, new ConfigReloadEventArgs(nextSummary));
    }

    private static RunicConfig ClampConfig(RunicConfig cfg) => cfg with
    {
        General = cfg.General with
        {
            BarHeightDip = Math.Clamp(cfg.General.BarHeightDip, 24f, 64f),
            TopOffsetDip = Math.Clamp(cfg.General.TopOffsetDip, 0f, 64f),
            HorizontalPaddingDip = Math.Clamp(cfg.General.HorizontalPaddingDip, 0f, 64f),
            ZoneGapDip = Math.Clamp(cfg.General.ZoneGapDip, 0f, 48f),
        },
        Appearance = cfg.Appearance with
        {
            SurfaceOpacity = Math.Clamp(cfg.Appearance.SurfaceOpacity, 0.1f, 1.0f),
            BorderOpacity = Math.Clamp(cfg.Appearance.BorderOpacity, 0f, 1.0f),
            BorderWidthDip = Math.Clamp(cfg.Appearance.BorderWidthDip, 0f, 4f),
            PillCornerRadiusDip = Math.Clamp(cfg.Appearance.PillCornerRadiusDip, 0f, 32f),
            BlurSigma = Math.Clamp(cfg.Appearance.BlurSigma, 0f, 40f),
        },
        Animation = cfg.Animation with
        {
            MaxRefreshHz = Math.Clamp(cfg.Animation.MaxRefreshHz, 30, 360),
            SpringStiffness = Math.Clamp(cfg.Animation.SpringStiffness, 50f, 1500f),
            SpringDamping = Math.Clamp(cfg.Animation.SpringDamping, 5f, 120f),
            SpringMass = Math.Clamp(cfg.Animation.SpringMass, 0.1f, 10f),
        },
    };

    private ConfigSnapshotSummary BuildSummary(RunicConfig config, bool isValid) =>
        new(
            ConfigFilePath,
            config.General.AnchorMode,
            config.General.MonitorTarget,
            config.General.HideInFullscreen,
            isValid);
}
