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
        _activeTokens = BuildTokens(_configService.Current, _isSystemDark, _isHighContrast);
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
            next = BuildTokens(_configService.Current, _isSystemDark, _isHighContrast);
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
            next = BuildTokens(_configService.Current, _isSystemDark, _isHighContrast);
            changed = next != _activeTokens;
            _activeTokens = next;
        }

        if (changed)
        {
            ThemeChanged?.Invoke(this, next);
        }
    }

    private static ThemeTokens BuildTokens(RunicConfig config, bool isSystemDark, bool isHighContrast)
    {
        AppearanceConfig a = config.Appearance;
        TypographyConfig t = config.Typography;
        bool isDark = a.FollowSystemTheme
            ? isSystemDark
            : !string.Equals(a.ThemePreset, "Light", StringComparison.OrdinalIgnoreCase);

        return new ThemeTokens(
            a.SurfaceTintHex,
            a.SurfaceOpacity,
            a.BorderColorHex,
            a.BorderOpacity,
            a.BorderWidthDip,
            a.PillCornerRadiusDip,
            a.TextPrimaryHex,
            a.TextSecondaryHex,
            a.AccentHex,
            a.AlertWarningHex,
            a.AlertCriticalHex,
            a.BlurSigma,
            t.FontFamily,
            t.BaseFontSizeDip,
            t.FontWeight,
            t.UseTabularNumerals,
            isDark,
            isHighContrast);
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
