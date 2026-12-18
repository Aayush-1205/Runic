using Runic.Config.Schema;

namespace Runic.Config.Defaults;

public static class RunicConfigDefaults
{
    public static RunicConfig CreateDarkDefault() => new();

    public static RunicConfig CreateLightPreset() => new()
    {
        Appearance = new AppearanceConfig
        {
            ThemePreset = "Light",
            SurfaceTintHex = "#F5F7FA",
            SurfaceOpacity = 0.84f,
            BorderColorHex = "#0F172A",
            BorderOpacity = 0.12f,
            TextPrimaryHex = "#0F172A",
            TextSecondaryHex = "#475569",
            AccentHex = "#2563EB",
        },
    };
}
