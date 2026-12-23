using Runic.Config.Schema;
using Runic.Core.Contracts;
using Runic.Core.Models;

namespace Runic.Config;

/// <summary>
/// Resolves semantic ThemeTokens from RunicConfig overrides and system theme posture,
/// updating automatically on hot-reload config changes.
/// </summary>
public sealed class RunicThemeProvider : IThemeProvider, IDisposable
{
    private readonly RunicConfigService _configService;
    private readonly Lock _gate = new();

    private ThemeTokens _activeTokens;
    private bool _isSystemDark = true;
    private bool _isHighContrast;
    private string? _wallpaperAccentHex;
    private string? _wallpaperSurfaceTintHex;
    private string? _windowsAccentHex;
    private bool _disposed;

    public event EventHandler<ThemeTokens>? ThemeChanged;

    public ThemeTokens ActiveTokens
    {
        get
        {
            lock (_gate)
            {
                return _activeTokens;
            }
        }
    }

    public RunicThemeProvider(RunicConfigService configService)
    {
        ArgumentNullException.ThrowIfNull(configService);
        _configService = configService;
        _activeTokens = BuildTokens(_configService.Current, _isSystemDark, _isHighContrast, null, null, null);
        _configService.Changed += OnConfigChanged;
    }

    public void ApplySystemTheme(bool isDarkMode, bool isHighContrast)
    {
        ThemeTokens next;
        bool changed;

        lock (_gate)
        {
            _isSystemDark = isDarkMode;
            _isHighContrast = isHighContrast;
            next = BuildTokens(_configService.Current, _isSystemDark, _isHighContrast, _wallpaperAccentHex, _wallpaperSurfaceTintHex, _windowsAccentHex);
            changed = next != _activeTokens;
            _activeTokens = next;
        }

        if (changed)
        {
            ThemeChanged?.Invoke(this, next);
        }
    }

    public void ApplyAdaptiveAccent(string? wallpaperAccentHex, string? wallpaperSurfaceTintHex, string? windowsAccentHex)
    {
        ThemeTokens next;
        bool changed;

        lock (_gate)
        {
            _wallpaperAccentHex = wallpaperAccentHex;
            _wallpaperSurfaceTintHex = wallpaperSurfaceTintHex;
            _windowsAccentHex = windowsAccentHex;
            next = BuildTokens(_configService.Current, _isSystemDark, _isHighContrast, _wallpaperAccentHex, _wallpaperSurfaceTintHex, _windowsAccentHex);
            changed = next != _activeTokens;
            _activeTokens = next;
        }

        if (changed)
        {
            ThemeChanged?.Invoke(this, next);
        }
    }

    private void OnConfigChanged(object? sender, ConfigReloadEventArgs e)
    {
        ThemeTokens next;
        bool changed;

        lock (_gate)
        {
            next = BuildTokens(_configService.Current, _isSystemDark, _isHighContrast, _wallpaperAccentHex, _wallpaperSurfaceTintHex, _windowsAccentHex);
            changed = next != _activeTokens;
            _activeTokens = next;
        }

        if (changed)
        {
            ThemeChanged?.Invoke(this, next);
        }
    }

    private static ThemeTokens BuildTokens(
        RunicConfig config,
        bool isSystemDark,
        bool isHighContrast,
        string? wallpaperAccentHex,
        string? wallpaperSurfaceTintHex,
        string? windowsAccentHex)
    {
        AppearanceConfig a = config.Appearance;
        TypographyConfig t = config.Typography;
        bool isDark = a.FollowSystemTheme
            ? isSystemDark
            : !IsLightPreset(a.ThemePreset, a.ThemePresetId, a.SurfaceTintHex);

        string resolvedAccent = a.AccentHex;
        string resolvedSurfaceTint = a.SurfaceTintHex;
        bool appliedWallpaperTint = false;

        if (a.FollowWallpaperAccent && !string.IsNullOrWhiteSpace(wallpaperSurfaceTintHex))
        {
            resolvedSurfaceTint = wallpaperSurfaceTintHex;
            appliedWallpaperTint = true;
        }

        if (a.FollowWindowsAccent && !string.IsNullOrWhiteSpace(windowsAccentHex))
        {
            resolvedAccent = windowsAccentHex;
        }
        else if (a.FollowWallpaperAccent && !string.IsNullOrWhiteSpace(wallpaperAccentHex))
        {
            resolvedAccent = wallpaperAccentHex;
        }

        // Prevent a theme preset gradient from silently painting over the live wallpaper tint.
        GradientSpec? surfaceGrad = appliedWallpaperTint ? null : ToGradientSpec(a.SurfaceGradient);
        GradientSpec? subPillGrad = ToGradientSpec(a.SubPillGradient);

        return new ThemeTokens(
            resolvedSurfaceTint,
            a.SurfaceOpacity,
            a.BorderColorHex,
            a.BorderOpacity,
            a.BorderWidthDip,
            a.PillCornerRadiusDip,
            a.TextPrimaryHex,
            a.TextSecondaryHex,
            resolvedAccent,
            a.AlertWarningHex,
            a.AlertCriticalHex,
            a.BlurSigma,
            t.FontFamily,
            t.BaseFontSizeDip,
            t.FontWeight,
            t.UseTabularNumerals,
            isDark,
            isHighContrast,
            a.ThemePresetId,
            a.BackdropMode,
            surfaceGrad,
            subPillGrad,
            a.SpecularSheenEnabled,
            a.ShadowOpacity,
            a.SubPillTintHex,
            a.SubPillOpacity,
            a.SubPillRadiusDip,
            t.CustomFontPath);
    }

    private static GradientSpec? ToGradientSpec(GradientConfig? cfg)
    {
        if (cfg is null || !cfg.Enabled || cfg.Stops is null || cfg.Stops.Count < 2)
        {
            return null;
        }

        List<GradientStop> stops = new(cfg.Stops.Count);
        for (int i = 0; i < cfg.Stops.Count; i++)
        {
            stops.Add(new GradientStop(cfg.Stops[i].Offset, cfg.Stops[i].ColorHex));
        }

        return new GradientSpec(true, cfg.AngleDegrees, stops);
    }

    private static bool IsLightPreset(string? presetName, string? presetId, string? surfaceTintHex)
    {
        if (string.Equals(presetName, "Light", StringComparison.OrdinalIgnoreCase)
            || string.Equals(presetId, "light", StringComparison.OrdinalIgnoreCase)
            || string.Equals(presetId, "acrylic-light", StringComparison.OrdinalIgnoreCase)
            || string.Equals(presetId, "catppuccin-latte", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Infer perceived luminance from hex surface tint when available.
        if (!string.IsNullOrWhiteSpace(surfaceTintHex) && surfaceTintHex.Length == 7 && surfaceTintHex[0] == '#')
        {
            if (int.TryParse(surfaceTintHex.AsSpan(1, 2), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out int r)
                && int.TryParse(surfaceTintHex.AsSpan(3, 2), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out int g)
                && int.TryParse(surfaceTintHex.AsSpan(5, 2), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out int b))
            {
                return (0.299 * r) + (0.587 * g) + (0.114 * b) > 160.0;
            }
        }

        return false;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _configService.Changed -= OnConfigChanged;
    }
}
