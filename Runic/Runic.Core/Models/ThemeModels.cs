namespace Runic.Core.Models;

/// <summary>
/// Immutable palette and surface preset definition used by Runic's built-in ThemeCatalog.
/// Pure net10.0 data model with zero rendering or platform dependencies.
/// </summary>
public sealed record ThemeDefinition(
    string Id,
    string Name,
    bool IsDarkMode,
    string SurfaceTintHex,
    float SurfaceOpacity,
    string BorderColorHex,
    float BorderOpacity,
    float BorderWidthDip,
    float PillCornerRadiusDip,
    string TextPrimaryHex,
    string TextSecondaryHex,
    string AccentHex,
    string AlertWarningHex,
    string AlertCriticalHex,
    BackdropMode BackdropMode,
    bool SpecularSheenEnabled,
    float ShadowOpacity,
    string SubPillTintHex,
    float SubPillOpacity,
    float SubPillRadiusDip,
    GradientSpec? SurfaceGradient = null,
    GradientSpec? SubPillGradient = null);
