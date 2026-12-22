using System.Globalization;
using Runic.Core.Contracts;
using Runic.Core.Models;

namespace Runic.Modules.ActiveWindowModule;

/// <summary>
/// Pure event-driven Active Window Rune displaying the focused application name
/// and optionally the truncated window title. Collapses to zero width when the
/// desktop, shell, or Runic itself has focus. Zero polling.
/// </summary>
public sealed class ActiveWindowModule : IRunicModule
{
    public const string ModuleId = "runic.activewindow";

    private readonly IActiveWindowService _activeWindowService;
    private IModuleContext? _context;
    private ActiveWindowSnapshot _snapshot = ActiveWindowSnapshot.Empty;
    private float _maxWidthDip = 240f;
    private bool _showAppNameOnly;
    private float _baseFontSizeDip = 12.5f;
    private bool _suspended;

    public string Id => ModuleId;
    public LayoutZone Zone => LayoutZone.Left;
    public int Order => 0;

    public ActiveWindowModule(IActiveWindowService activeWindowService)
    {
        ArgumentNullException.ThrowIfNull(activeWindowService);
        _activeWindowService = activeWindowService;
    }

    public void Initialize(IModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;

        if (context.Settings.TryGetValue("maxWidthDip", out string? rawMax)
            && float.TryParse(rawMax, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsedMax))
        {
            _maxWidthDip = Math.Clamp(parsedMax, 80f, 600f);
        }

        if (context.Settings.TryGetValue("showAppNameOnly", out string? rawAppOnly)
            && bool.TryParse(rawAppOnly, out bool parsedAppOnly))
        {
            _showAppNameOnly = parsedAppOnly;
        }

        if (context.Settings.TryGetValue("baseFontSizeDip", out string? rawFont)
            && float.TryParse(rawFont, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsedFont))
        {
            _baseFontSizeDip = Math.Clamp(parsedFont, 9f, 24f);
        }

        _snapshot = _activeWindowService.Current;
        _activeWindowService.Changed += OnActiveWindowChanged;
    }

    public void OnSuspended() => _suspended = true;

    public void OnResumed()
    {
        _suspended = false;
        ActiveWindowSnapshot latest = _activeWindowService.Current;
        if (latest != _snapshot)
        {
            _snapshot = latest;
            _context?.RequestInvalidate();
        }
    }

    public ModuleSize Measure(float maxWidth, float maxHeight, float dpiScale)
    {
        _ = dpiScale;

        if (!_snapshot.HasWindow || _snapshot.IsDesktopOrShell)
        {
            return new ModuleSize(0f, 0f);
        }

        string display = BuildDisplayText(_snapshot, _showAppNameOnly);
        if (string.IsNullOrEmpty(display))
        {
            return new ModuleSize(0f, 0f);
        }

        float estimatedCharDip = _baseFontSizeDip * 0.56f;
        float desiredWidthDip = 10f + (display.Length * estimatedCharDip);
        float clampedWidthDip = Math.Min(Math.Min(_maxWidthDip, Math.Max(0f, maxWidth)), Math.Max(48f, desiredWidthDip));
        return new ModuleSize(clampedWidthDip, Math.Min(maxHeight, 26f));
    }

    public void Render(IRenderContext context, RectF bounds)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!_snapshot.HasWindow || _snapshot.IsDesktopOrShell || bounds.Width <= 1f)
        {
            return;
        }

        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float midY = bounds.Y + (bounds.Height * 0.5f);
        float fontDip = _baseFontSizeDip;

        // Subtle leading indicator dot
        float dotR = 2.6f * dpi;
        float dotX = bounds.X + dotR + (1f * dpi);
        context.DrawCircle(dotX, midY, dotR, tokens.AccentHex, 0.85f);

        float textX = dotX + dotR + (6f * dpi);
        float availableW = Math.Max(0f, bounds.Right - textX);
        if (availableW <= 4f)
        {
            return;
        }

        string app = _snapshot.AppName;
        string title = _snapshot.Title;

        if (_showAppNameOnly || string.IsNullOrWhiteSpace(title) || string.Equals(app, title, StringComparison.OrdinalIgnoreCase))
        {
            string onlyText = string.IsNullOrWhiteSpace(app) ? title : app;
            string clipped = ClipText(context, onlyText, availableW, fontDip, 600);
            context.DrawText(clipped, textX, midY, tokens.TextPrimaryHex, 0.96f, fontDip, 600, tabularNumerals: false);
            return;
        }

        // Render focused app name in bold, followed by muted separator + truncated window title.
        float appW = context.MeasureTextWidth(app, fontDip, 600, false);
        if (appW + (18f * dpi) >= availableW)
        {
            string clippedApp = ClipText(context, app, availableW, fontDip, 600);
            context.DrawText(clippedApp, textX, midY, tokens.TextPrimaryHex, 0.96f, fontDip, 600, tabularNumerals: false);
            return;
        }

        context.DrawText(app, textX, midY, tokens.TextPrimaryHex, 0.98f, fontDip, 600, tabularNumerals: false);

        const string separator = " · ";
        float sepX = textX + appW;
        float sepW = context.MeasureTextWidth(separator, fontDip, tokens.FontWeight, false);
        context.DrawText(separator, sepX, midY, tokens.TextSecondaryHex, 0.60f, fontDip, tokens.FontWeight, tabularNumerals: false);

        float titleX = sepX + sepW;
        float remainingW = Math.Max(0f, bounds.Right - titleX);
        if (remainingW > 12f * dpi)
        {
            string clippedTitle = ClipText(context, title, remainingW, fontDip, tokens.FontWeight);
            context.DrawText(clippedTitle, titleX, midY, tokens.TextSecondaryHex, 0.90f, fontDip, tokens.FontWeight, tabularNumerals: false);
        }
    }

    public PointerResult OnPointerEvent(PointerInput input)
    {
        _ = input;
        return default;
    }

    private void OnActiveWindowChanged(object? sender, ActiveWindowSnapshot next)
    {
        _snapshot = next;
        if (!_suspended)
        {
            _context?.RequestInvalidate();
        }
    }

    private static string BuildDisplayText(ActiveWindowSnapshot snapshot, bool appNameOnly)
    {
        if (appNameOnly || string.IsNullOrWhiteSpace(snapshot.Title))
        {
            return snapshot.AppName;
        }

        if (string.IsNullOrWhiteSpace(snapshot.AppName)
            || string.Equals(snapshot.AppName, snapshot.Title, StringComparison.OrdinalIgnoreCase))
        {
            return snapshot.Title;
        }

        return $"{snapshot.AppName} · {snapshot.Title}";
    }

    private static string ClipText(IRenderContext context, string text, float maxWidthPx, float fontSizeDip, int weight)
    {
        if (context.MeasureTextWidth(text, fontSizeDip, weight, false) <= maxWidthPx || text.Length <= 3)
        {
            return text;
        }

        const string ellipsis = "...";
        int len = text.Length - 1;
        while (len > 1)
        {
            string candidate = string.Concat(text.AsSpan(0, len), ellipsis);
            if (context.MeasureTextWidth(candidate, fontSizeDip, weight, false) <= maxWidthPx)
            {
                return candidate;
            }

            len--;
        }

        return ellipsis;
    }

    public ValueTask DisposeAsync()
    {
        _activeWindowService.Changed -= OnActiveWindowChanged;
        return ValueTask.CompletedTask;
    }
}
