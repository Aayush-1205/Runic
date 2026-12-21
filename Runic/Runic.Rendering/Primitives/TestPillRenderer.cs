using System.Globalization;
using Runic.Core.Models;
using SkiaSharp;

namespace Runic.Rendering.Primitives;

public sealed record TestPillFrame(
    nint Pixels,
    int Width,
    int Height,
    int Stride,
    RectI DirtyRect,
    RectI HitRect);

/// <summary>
/// Minimal SkiaSharp 3 premultiplied-BGRA test pill renderer for Phase 1 verification.
/// Uses SKFont (no obsolete SKPaint.TextSize/DrawText APIs) and keeps alpha == 0 outside
/// the pill + subtle shadow apron so OS click-through and WM_NCHITTEST can be verified immediately.
/// </summary>
public sealed class TestPillRenderer : IDisposable
{
    private SKBitmap? _bitmap;
    private SKTypeface? _typeface;
    private bool _disposed;

    public TestPillFrame Render(
        int surfaceWidthPx,
        int surfaceHeightPx,
        float dpiScale,
        BarAnchorMode anchorMode,
        bool isPressed,
        int pressCount,
        int barHeightDip,
        float cornerRadiusDip,
        string surfaceTintHex,
        float surfaceOpacity,
        string borderColorHex,
        float borderOpacity,
        string textPrimaryHex,
        string accentHex)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        int width = Math.Max(1, surfaceWidthPx);
        int height = Math.Max(1, surfaceHeightPx);
        EnsureBitmap(width, height);

        _typeface ??= SKTypeface.FromFamilyName("Segoe UI Variable Text", SKFontStyle.Normal)
                      ?? SKTypeface.Default;

        SKColor tintBase = ParseColor(surfaceTintHex, new SKColor(0x14, 0x16, 0x1B));
        SKColor borderBase = ParseColor(borderColorHex, SKColors.White);
        SKColor textColor = ParseColor(textPrimaryHex, new SKColor(0xF4, 0xF6, 0xFA));
        SKColor accentColor = ParseColor(accentHex, new SKColor(0x6C, 0xA6, 0xFF));

        string modeLabel = anchorMode == BarAnchorMode.DockedAppBar ? "AppBar" : "Floating";
        int dpiPercent = (int)Math.Round(dpiScale * 100f);
        string label = string.Create(
            CultureInfo.InvariantCulture,
            $"Runic · {modeLabel} · {dpiPercent}% · Clicks: {pressCount}");

        float fontSizePx = Math.Max(11f, 12.5f * dpiScale);
        using SKFont font = new(_typeface, fontSizePx)
        {
            Subpixel = true,
            Edging = SKFontEdging.Antialias,
        };

        using SKPaint textPaint = new()
        {
            IsAntialias = true,
            Color = textColor,
        };

        float textWidth = font.MeasureText(label, textPaint);
        float pillHeightPx = Math.Clamp(barHeightDip * dpiScale, 20f, height);
        float horizPadPx = 16f * dpiScale;
        float dotDiameterPx = 7f * dpiScale;
        float dotGapPx = 8f * dpiScale;
        float shadowApronPx = anchorMode == BarAnchorMode.FloatingPill ? Math.Clamp(6f * dpiScale, 2f, 10f) : 0f;

        float pillWidthPx = anchorMode == BarAnchorMode.DockedAppBar
            ? Math.Max(width - (2f * dpiScale), textWidth + (horizPadPx * 2f))
            : Math.Min(width, Math.Max(180f * dpiScale, textWidth + dotDiameterPx + dotGapPx + (horizPadPx * 2f)));

        float pillX = (width - pillWidthPx) * 0.5f;
        float pillY = anchorMode == BarAnchorMode.DockedAppBar
            ? 0f
            : Math.Max(0f, (height - pillHeightPx - shadowApronPx) * 0.5f);

        float radiusPx = anchorMode == BarAnchorMode.DockedAppBar
            ? Math.Min(8f * dpiScale, pillHeightPx * 0.25f)
            : Math.Min(cornerRadiusDip * dpiScale, pillHeightPx * 0.5f);

        SKRect pillRect = new(pillX, pillY, pillX + pillWidthPx, pillY + pillHeightPx);

        using SKCanvas canvas = new(_bitmap!);
        canvas.Clear(SKColors.Transparent);

        // Faint shadow apron sits strictly outside HitRect so WM_NCHITTEST keeps it click-through.
        if (shadowApronPx > 0f)
        {
            using SKMaskFilter shadowFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, shadowApronPx * 0.5f);
            using SKPaint shadowPaint = new()
            {
                IsAntialias = true,
                Color = new SKColor(0, 0, 0, 48),
                MaskFilter = shadowFilter,
            };
            SKRect shadowRect = new(pillRect.Left, pillRect.Top + (1.5f * dpiScale), pillRect.Right, pillRect.Bottom + (1.5f * dpiScale));
            canvas.DrawRoundRect(shadowRect, radiusPx, radiusPx, shadowPaint);
        }

        byte fillAlpha = (byte)Math.Clamp((int)Math.Round(surfaceOpacity * 255f), 26, 255);
        SKColor fillColor = isPressed
            ? Blend(tintBase, accentColor, 0.28f).WithAlpha(fillAlpha)
            : tintBase.WithAlpha(fillAlpha);

        using (SKPaint fillPaint = new()
        {
            IsAntialias = true,
            Style = SKPaintStyle.Fill,
            Color = fillColor,
        })
        {
            canvas.DrawRoundRect(pillRect, radiusPx, radiusPx, fillPaint);
        }

        byte borderAlpha = (byte)Math.Clamp((int)Math.Round((isPressed ? Math.Max(borderOpacity, 0.55f) : borderOpacity) * 255f), 0, 255);
        float borderWidthPx = Math.Max(1f, dpiScale);
        SKRect strokeRect = new(
            pillRect.Left + (borderWidthPx * 0.5f),
            pillRect.Top + (borderWidthPx * 0.5f),
            pillRect.Right - (borderWidthPx * 0.5f),
            pillRect.Bottom - (borderWidthPx * 0.5f));

        using (SKPaint borderPaint = new()
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = borderWidthPx,
            Color = isPressed ? accentColor.WithAlpha(borderAlpha) : borderBase.WithAlpha(borderAlpha),
        })
        {
            canvas.DrawRoundRect(strokeRect, radiusPx, radiusPx, borderPaint);
        }

        float contentTotalWidth = dotDiameterPx + dotGapPx + textWidth;
        float contentStartX = pillRect.Left + ((pillRect.Width - contentTotalWidth) * 0.5f);
        float centerY = pillRect.MidY;

        using (SKPaint dotPaint = new()
        {
            IsAntialias = true,
            Style = SKPaintStyle.Fill,
            Color = isPressed ? SKColors.White : accentColor,
        })
        {
            canvas.DrawCircle(contentStartX + (dotDiameterPx * 0.5f), centerY, dotDiameterPx * 0.5f, dotPaint);
        }

        font.GetFontMetrics(out SKFontMetrics metrics);
        float baselineY = centerY - ((metrics.Ascent + metrics.Descent) * 0.5f);
        canvas.DrawText(label, contentStartX + dotDiameterPx + dotGapPx, baselineY, SKTextAlign.Left, font, textPaint);

        canvas.Flush();

        RectI hitRect = ClampToSurface(
            new RectI(
                (int)Math.Floor(pillRect.Left),
                (int)Math.Floor(pillRect.Top),
                (int)Math.Ceiling(pillRect.Width),
                (int)Math.Ceiling(pillRect.Height)),
            width,
            height);

        int pad = (int)Math.Ceiling(shadowApronPx + (2f * dpiScale));
        RectI dirtyRect = ClampToSurface(
            new RectI(
                hitRect.X - pad,
                hitRect.Y - pad,
                hitRect.Width + (pad * 2),
                hitRect.Height + (pad * 2)),
            width,
            height);

        return new TestPillFrame(
            _bitmap!.GetPixels(),
            width,
            height,
            _bitmap.RowBytes,
            dirtyRect,
            hitRect);
    }

    private void EnsureBitmap(int width, int height)
    {
        if (_bitmap is not null && _bitmap.Width == width && _bitmap.Height == height)
        {
            return;
        }

        _bitmap?.Dispose();
        SKImageInfo info = new(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        _bitmap = new SKBitmap(info);
    }

    private static RectI ClampToSurface(RectI rect, int width, int height) =>
        rect.Intersect(new RectI(0, 0, width, height));

    private static SKColor ParseColor(string? hex, SKColor fallback) =>
        !string.IsNullOrWhiteSpace(hex) && SKColor.TryParse(hex, out SKColor parsed)
            ? parsed
            : fallback;

    private static SKColor Blend(SKColor a, SKColor b, float t)
    {
        float inv = 1f - t;
        return new SKColor(
            (byte)Math.Clamp((int)Math.Round((a.Red * inv) + (b.Red * t)), 0, 255),
            (byte)Math.Clamp((int)Math.Round((a.Green * inv) + (b.Green * t)), 0, 255),
            (byte)Math.Clamp((int)Math.Round((a.Blue * inv) + (b.Blue * t)), 0, 255),
            255);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _bitmap?.Dispose();
        _bitmap = null;
        _typeface?.Dispose();
        _typeface = null;
    }
}
