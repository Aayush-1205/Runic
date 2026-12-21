using Runic.Core.Contracts;
using Runic.Core.Models;
using Runic.Rendering.Painting;
using SkiaSharp;

namespace Runic.Rendering.Surface;

/// <summary>
/// SkiaSharp-backed implementation of <see cref="IRenderContext"/>.
/// Geometry coordinates (bounds, x, y, centerX, centerY, radius) are in physical pixels;
/// <c>fontSizeDip</c> is specified in logical DIPs and scaled by <see cref="DpiScale"/>.
/// </summary>
public sealed class SkiaRenderContext : IRenderContext
{
    private readonly SKCanvas _canvas;
    private readonly ThemePainter _painter;

    public float DpiScale { get; }
    public ThemeTokens Tokens { get; }

    public SkiaRenderContext(SKCanvas canvas, ThemePainter painter, float dpiScale, ThemeTokens tokens)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(painter);
        ArgumentNullException.ThrowIfNull(tokens);

        _canvas = canvas;
        _painter = painter;
        DpiScale = Math.Max(0.5f, dpiScale);
        Tokens = tokens;
    }

    public void DrawRoundedRect(RectF bounds, float radius, string colorHex, float opacity)
    {
        if (bounds.IsEmpty || opacity <= 0f)
        {
            return;
        }

        byte alpha = (byte)Math.Clamp((int)Math.Round(opacity * 255f), 0, 255);
        SKColor color = ThemePainter.ParseColor(colorHex, SKColors.White).WithAlpha(alpha);
        SKRect rect = new(bounds.X, bounds.Y, bounds.Right, bounds.Bottom);

        using SKPaint paint = new()
        {
            IsAntialias = true,
            Style = SKPaintStyle.Fill,
            Color = color,
        };

        _canvas.DrawRoundRect(rect, radius, radius, paint);
    }

    public void DrawCircle(float centerX, float centerY, float radius, string colorHex, float opacity)
    {
        if (radius <= 0f || opacity <= 0f)
        {
            return;
        }

        byte alpha = (byte)Math.Clamp((int)Math.Round(opacity * 255f), 0, 255);
        SKColor color = ThemePainter.ParseColor(colorHex, SKColors.White).WithAlpha(alpha);

        using SKPaint paint = new()
        {
            IsAntialias = true,
            Style = SKPaintStyle.Fill,
            Color = color,
        };

        _canvas.DrawCircle(centerX, centerY, radius, paint);
    }

    public float MeasureTextWidth(string text, float fontSizeDip, int fontWeight, bool tabularNumerals)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0f;
        }

        return _painter.MeasureTextWidth(
            text,
            Tokens.FontFamily,
            fontWeight,
            fontSizeDip * DpiScale,
            tabularNumerals);
    }

    public void DrawText(
        string text,
        float x,
        float centerY,
        string colorHex,
        float opacity,
        float fontSizeDip,
        int fontWeight,
        bool tabularNumerals)
    {
        if (string.IsNullOrEmpty(text) || opacity <= 0f)
        {
            return;
        }

        _painter.DrawText(
            _canvas,
            text,
            x,
            centerY,
            colorHex,
            opacity,
            Tokens.FontFamily,
            fontWeight,
            fontSizeDip * DpiScale,
            tabularNumerals);
    }
}
