using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;
using Runic.Core.Models;

namespace Runic.Config.Schema;

public sealed record RunicConfig
{
    public int SchemaVersion { get; init; } = 1;
    public GeneralConfig General { get; init; } = new();
    public AppearanceConfig Appearance { get; init; } = new();
    public TypographyConfig Typography { get; init; } = new();
    public AnimationConfig Animation { get; init; } = new();
    public RenderingConfig Rendering { get; init; } = new();
    public LayoutConfig Layout { get; init; } = new();
    public PopoverConfig Popover { get; init; } = new();
    public ModulesConfig Modules { get; init; } = new();
}

public sealed record GeneralConfig
{
    [JsonConverter(typeof(JsonStringEnumConverter<BarAnchorMode>))]
    public BarAnchorMode AnchorMode { get; init; } = BarAnchorMode.FloatingPill;

    [JsonConverter(typeof(JsonStringEnumConverter<BarShapeMode>))]
    public BarShapeMode ShapeMode { get; init; } = BarShapeMode.FloatingPill;

    [JsonConverter(typeof(JsonStringEnumConverter<MonitorTargetMode>))]
    public MonitorTargetMode MonitorTarget { get; init; } = MonitorTargetMode.Primary;

    public float BarHeightDip { get; init; } = 34f;
    public float TopOffsetDip { get; init; } = 8f;
    public float HorizontalPaddingDip { get; init; } = 16f;
    public float ZoneGapDip { get; init; } = 12f;
    public float IslandGapDip { get; init; } = 10f;
    public bool StartWithWindows { get; init; }
    public bool PauseOnBatterySaver { get; init; } = true;
    public bool HideInFullscreen { get; init; } = true;
    public OledHoverOnlyConfig OledHoverOnly { get; init; } = new();
}

public sealed record OledHoverOnlyConfig
{
    public bool Enabled { get; init; }
    public int TriggerHeightPx { get; init; } = 4;
    public int RevealDelayMs { get; init; } = 120;
    public int HideDelayMs { get; init; } = 1500;
}

public sealed record AppearanceConfig
{
    public string ThemePreset { get; init; } = "Dark";
    public string ThemePresetId { get; init; } = "dark";
    public bool FollowSystemTheme { get; init; } = true;
    public bool FollowWallpaperAccent { get; init; }
    public bool FollowWindowsAccent { get; init; }

    [JsonConverter(typeof(JsonStringEnumConverter<BackdropMode>))]
    public BackdropMode BackdropMode { get; init; } = BackdropMode.FrostedNoise;

    public float PillCornerRadiusDip { get; init; } = 17f;
    public string SurfaceTintHex { get; init; } = "#14161B";
    public float SurfaceOpacity { get; init; } = 0.78f;
    public string BorderColorHex { get; init; } = "#FFFFFF";
    public float BorderOpacity { get; init; } = 0.14f;
    public float BorderWidthDip { get; init; } = 1.0f;
    public bool SpecularSheenEnabled { get; init; } = true;
    public float ShadowOpacity { get; init; } = 0.24f;
    public string SubPillTintHex { get; init; } = "#FFFFFF";
    public float SubPillOpacity { get; init; } = 0.08f;
    public float SubPillRadiusDip { get; init; } = 10f;
    public GradientConfig SurfaceGradient { get; init; } = new();
    public GradientConfig SubPillGradient { get; init; } = new();
    public string TextPrimaryHex { get; init; } = "#F4F6FA";
    public string TextSecondaryHex { get; init; } = "#A3ADBF";
    public string AccentHex { get; init; } = "#6CA6FF";
    public string AlertWarningHex { get; init; } = "#F5A524";
    public string AlertCriticalHex { get; init; } = "#F31260";
    public float BlurSigma { get; init; }
}

public sealed record GradientStopConfig
{
    public float Offset { get; init; }
    public string ColorHex { get; init; } = "#1E222D";
}

public sealed record GradientConfig
{
    public bool Enabled { get; init; }
    public float AngleDegrees { get; init; } = 135f;
    public IReadOnlyList<GradientStopConfig> Stops { get; init; } =
    [
        new() { Offset = 0f, ColorHex = "#1A1F2C" },
        new() { Offset = 0.5f, ColorHex = "#141822" },
        new() { Offset = 1f, ColorHex = "#1D2434" },
    ];
}

public sealed record TypographyConfig
{
    public string FontFamily { get; init; } = "Segoe UI Variable Text";
    public string? CustomFontPath { get; init; }
    public float BaseFontSizeDip { get; init; } = 12.5f;
    public int FontWeight { get; init; } = 500;
    public bool UseTabularNumerals { get; init; } = true;
}

public sealed record AnimationConfig
{
    public bool RespectSystemReducedMotion { get; init; } = true;
    public int MaxRefreshHz { get; init; } = 120;
    public float SpringStiffness { get; init; } = 380f;
    public float SpringDamping { get; init; } = 30f;
    public float SpringMass { get; init; } = 1.0f;
    public int OpenDelayMs { get; init; } = 80;
    public int HideDelayMs { get; init; } = 400;
    public int HoverExpandDurationMs { get; init; } = 180;
    public int PopoverTransitionMs { get; init; } = 180;
}

public sealed record RenderingConfig
{
    [JsonConverter(typeof(JsonStringEnumConverter<RenderBackendMode>))]
    public RenderBackendMode Backend { get; init; } = RenderBackendMode.SoftwareLayered;

    public bool AllowD3DFallback { get; init; }
}

public sealed record PillGroupConfig
{
    public string Id { get; init; } = "default";
    public string Label { get; init; } = "Group";
    public IReadOnlyList<string> ModuleIds { get; init; } = [];
    public bool UseSubPills { get; init; }
    public string? SubPillTintHex { get; init; }
}

public sealed record LayoutGroupsConfig
{
    public IReadOnlyList<PillGroupConfig> Left { get; init; } = [];
    public IReadOnlyList<PillGroupConfig> Center { get; init; } = [];
    public IReadOnlyList<PillGroupConfig> Right { get; init; } = [];
}

public sealed record SavedLayoutPreset
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;

    [JsonConverter(typeof(JsonStringEnumConverter<BarShapeMode>))]
    public BarShapeMode ShapeMode { get; init; } = BarShapeMode.FloatingPill;

    public IReadOnlyList<string> Left { get; init; } = [];
    public IReadOnlyList<string> Center { get; init; } = [];
    public IReadOnlyList<string> Right { get; init; } = [];
    public LayoutGroupsConfig? LayoutGroups { get; init; }
}

public sealed record LayoutConfig
{
    public IReadOnlyList<string> Left { get; init; } = [];
    public IReadOnlyList<string> Center { get; init; } = ["runic.media"];
    public IReadOnlyList<string> Right { get; init; } = ["runic.system", "runic.clock"];
    public LayoutGroupsConfig? LayoutGroups { get; init; }
    public IReadOnlyList<SavedLayoutPreset> SavedPresets { get; init; } = [];
}

public sealed record PopoverConfig
{
    public float GapDip { get; init; } = 6f;
    public float CornerRadiusDip { get; init; } = 14f;
    public float PaddingDip { get; init; } = 14f;
    public float MaxWidthDip { get; init; } = 360f;
    public float MaxHeightDip { get; init; } = 480f;
    public bool CloseOnOutsideClick { get; init; } = true;
}

public sealed record ModulesConfig
{
    public IReadOnlyList<string> Enabled { get; init; } = ["runic.media", "runic.system", "runic.clock"];
    public ModuleSettingsCollection Settings { get; init; } = new();
}

[SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix",
    Justification = "Represents the typed module settings container matching config.json schema.")]
public sealed record ModuleSettingsCollection
{
    [JsonPropertyName("debug.status")]
    public DebugStatusSettings DebugStatus { get; init; } = new();

    [JsonPropertyName("runic.clock")]
    public ClockSettings Clock { get; init; } = new();

    [JsonPropertyName("runic.system")]
    public SystemSettings System { get; init; } = new();

    [JsonPropertyName("runic.media")]
    public MediaSettings Media { get; init; } = new();

    [JsonPropertyName("runic.activewindow")]
    public ActiveWindowSettings ActiveWindow { get; init; } = new();

    [JsonPropertyName("runic.clipboard")]
    public ClipboardSettings Clipboard { get; init; } = new();

    [JsonPropertyName("runic.fileshelf")]
    public FileShelfSettings FileShelf { get; init; } = new();

    [JsonPropertyName("plugins")]
    public Dictionary<string, Dictionary<string, string>> Plugins { get; init; } = [];
}

public sealed record DebugStatusSettings
{
    public bool ShowSeconds { get; init; }
    public bool ShowRamOnHover { get; init; } = true;
    public bool ShowFpsOnHover { get; init; } = true;
    public int SampleIntervalMs { get; init; } = 1000;
}

public sealed record ClockSettings
{
    public bool ShowSeconds { get; init; }
    public bool Use24Hour { get; init; } = true;
    public bool ShowDate { get; init; }
}

public sealed record SystemSettings
{
    public int VolumeScrollStepPercent { get; init; } = 2;
    public string MicMuteHotkey { get; init; } = "Ctrl+Alt+M";
    public bool ShowBrightnessControl { get; init; } = true;
    public bool ShowBluetoothBattery { get; init; } = true;
    public int LowBatteryAlertPercent { get; init; } = 20;
    public bool ShowSystemDetails { get; init; } = true;
    public bool ShowPowerActions { get; init; } = true;
}

public sealed record MediaSettings
{
    public float MaxWidthDip { get; init; } = 220f;
    public bool NotifyOnTrackChange { get; init; }
    public bool EnableCoverGlow { get; init; } = true;
    public bool ShowProgressHairline { get; init; } = true;
    public bool EnableLyrics { get; init; } = true;
    public bool EnableVisualizer { get; init; } = true;
    public bool ShowCallTimer { get; init; } = true;
    public string AudioEffectPreset { get; init; } = "Flat";
}

public sealed record ActiveWindowSettings
{
    public float MaxWidthDip { get; init; } = 240f;
    public bool ShowAppNameOnly { get; init; }
}

public sealed record ClipboardSettings
{
    public int MaxItems { get; init; } = 20;
    public bool PersistToDisk { get; init; }
    public bool CaptureImages { get; init; } = true;
    public bool CaptureFiles { get; init; } = true;
    public int MaxImageEntries { get; init; } = 5;
    public int MaxImageBytes { get; init; } = 2_097_152;
}

public sealed record FileShelfSettings
{
    public int MaxItems { get; init; } = 25;
    public bool EnableHoverPreview { get; init; } = true;
    public bool ShowThumbnails { get; init; } = true;
    public string DefaultSort { get; init; } = "DateAdded";
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    WriteIndented = true,
    ReadCommentHandling = System.Text.Json.JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.Never)]
[JsonSerializable(typeof(RunicConfig))]
internal sealed partial class RunicConfigJsonContext : JsonSerializerContext;
