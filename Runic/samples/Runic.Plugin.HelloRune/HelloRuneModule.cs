using System.Globalization;
using Runic.Core.Contracts;
using Runic.Core.Models;

namespace Runic.Plugin.HelloRune;

/// <summary>
/// Minimal pure net10.0 sample Rune plugin displaying a clickable greeting and optional click counter.
/// </summary>
public sealed class HelloRuneModule : IRunicModule
{
    private const float DotSizeDip = 6f;
    private const float DotGapDip = 6f;

    private IModuleContext? _context;
    private string _greeting = "Hello";
    private bool _showCounter = true;
    private float _fontSizeDip = 12f;
    private int _clickCount;

    public string Id => "sample.hello";
    public LayoutZone Zone => LayoutZone.Left;
    public int Order => 0;

    public void Initialize(IModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;

        if (context.Settings.TryGetValue("greeting", out string? greeting) && !string.IsNullOrWhiteSpace(greeting))
        {
            _greeting = greeting.Trim();
        }

        if (context.Settings.TryGetValue("showCounter", out string? rawShowCounter)
            && bool.TryParse(rawShowCounter, out bool showCounter))
        {
            _showCounter = showCounter;
        }

        if (context.Settings.TryGetValue("baseFontSizeDip", out string? rawFont)
            && float.TryParse(rawFont, NumberStyles.Float, CultureInfo.InvariantCulture, out float fontDip))
        {
            _fontSizeDip = Math.Clamp(fontDip, 9f, 22f);
        }
    }

    public void OnSuspended()
    {
        // No background timers or work when suspended.
    }

    public void OnResumed()
    {
        _context?.RequestInvalidate();
    }

    public ModuleSize Measure(float maxWidth, float maxHeight, float dpiScale)
    {
        _ = dpiScale;
        string text = FormatLabel();
        float estimatedTextDip = (text.Length * (_fontSizeDip * 0.56f)) + 6f;
        float width = DotSizeDip + DotGapDip + estimatedTextDip;
        return new ModuleSize(Math.Min(maxWidth, width), Math.Min(maxHeight, 24f));
    }

    public void Render(IRenderContext context, RectF bounds)
    {
        ArgumentNullException.ThrowIfNull(context);

        float dpi = context.DpiScale;
        float midY = bounds.Y + (bounds.Height * 0.5f);
        float dotRadiusPx = (DotSizeDip * 0.5f) * dpi;
        ThemeTokens tokens = context.Tokens;

        context.DrawCircle(bounds.X + dotRadiusPx, midY, dotRadiusPx, tokens.AccentHex, 0.95f);

        float textX = bounds.X + ((DotSizeDip + DotGapDip) * dpi);
        context.DrawText(
            FormatLabel(),
            textX,
            midY,
            tokens.TextPrimaryHex,
            1f,
            _fontSizeDip,
            tokens.FontWeight,
            tokens.UseTabularNumerals);
    }

    public PointerResult OnPointerEvent(PointerInput input)
    {
        if (input.Kind == PointerEventKind.Down && input.Button == 0 && _showCounter)
        {
            _clickCount++;
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        return default;
    }

    private string FormatLabel() =>
        _showCounter
            ? string.Create(CultureInfo.InvariantCulture, $"{_greeting} · {_clickCount}")
            : _greeting;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
