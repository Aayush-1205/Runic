using Runic.Core.Models;
using SkiaSharp;

namespace Runic.Rendering.Painting;

/// <summary>
/// Semantic Windows 11 pill painter driven by ThemeTokens with cached SKTypefaces
/// and fixed-advance tabular numeral rendering so live counters never jitter horizontally.
/// </summary>
public sealed class ThemePainter : IDisposable
{
    private const int MaxCachedImages = 8;

    private readonly CustomFontCache? _customFontCache;
    private string? _activeCustomFontPath;
    private readonly Dictionary<(string Family, int Weight), SKTypeface> _typefaceCache = [];
    private readonly Dictionary<(string Family, int Weight, int SizeTenths), float> _digitAdvanceCache = [];
    private readonly Dictionary<string, SKImage> _imageCache = new(StringComparer.Ordinal);
    private readonly Queue<string> _imageCacheOrder = [];
    private bool _disposed;

    public ThemePainter(CustomFontCache? customFontCache = null)
    {
        _customFontCache = customFontCache;
    }

    public void SetActiveCustomFontPath(string? customFontPath)
    {
        string? normalized = string.IsNullOrWhiteSpace(customFontPath) ? null : customFontPath.Trim();
        if (!string.Equals(_activeCustomFontPath, normalized, StringComparison.OrdinalIgnoreCase))
        {
            _activeCustomFontPath = normalized;
            _digitAdvanceCache.Clear();
        }
    }

    public SKImage? GetOrDecodeImage(string cacheKey, byte[] imageBytes)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (string.IsNullOrEmpty(cacheKey) || imageBytes.Length == 0)
        {
            return null;
        }

        if (_imageCache.TryGetValue(cacheKey, out SKImage? cached))
        {
            return cached;
        }

        SKImage? decoded = SKImage.FromEncodedData(imageBytes);
        if (decoded is null)
        {
            return null;
        }

        while (_imageCache.Count >= MaxCachedImages && _imageCacheOrder.Count > 0)
        {
            string oldest = _imageCacheOrder.Dequeue();
            if (_imageCache.Remove(oldest, out SKImage? evicted))
            {
                evicted.Dispose();
            }
        }

        _imageCache[cacheKey] = decoded;
        _imageCacheOrder.Enqueue(cacheKey);
        return decoded;
    }

    public SKTypeface GetTypeface(string familyName, int fontWeight)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_customFontCache is not null && !string.IsNullOrWhiteSpace(_activeCustomFontPath))
        {
            SKTypeface? custom = _customFontCache.TryLoadFromFile(_activeCustomFontPath);
            if (custom is not null)
            {
                return custom;
            }
        }

        string keyFamily = string.IsNullOrWhiteSpace(familyName) ? "Segoe UI Variable Text" : familyName;
        int clampedWeight = Math.Clamp(fontWeight, 100, 900);
        (string, int) key = (keyFamily, clampedWeight);

        if (_typefaceCache.TryGetValue(key, out SKTypeface? cached))
        {
            return cached;
        }

        SKFontStyle style = new(clampedWeight, (int)SKFontStyleWidth.Normal, SKFontStyleSlant.Upright);
        SKTypeface resolved = SKTypeface.FromFamilyName(keyFamily, style)
                            ?? SKTypeface.FromFamilyName("Segoe UI Variable Text", style)
                            ?? SKTypeface.FromFamilyName("Segoe UI", style)
                            ?? SKTypeface.Default;

        _typefaceCache[key] = resolved;
        return resolved;
    }

    public float MeasureTextWidth(
        string text,
        string familyName,
        int fontWeight,
        float fontSizePx,
        bool tabularNumerals)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0f;
        }

        SKTypeface typeface = GetTypeface(familyName, fontWeight);
        using SKFont font = CreateFont(typeface, fontSizePx);
        using SKPaint paint = new() { IsAntialias = true };

        if (!tabularNumerals)
        {
            return font.MeasureText(text, paint);
        }

        float digitAdvance = GetDigitAdvance(familyName, fontWeight, fontSizePx, font, paint);
        float total = 0f;

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c is >= '0' and <= '9')
            {
                total += digitAdvance;
            }
            else
            {
                total += font.MeasureText(text.AsSpan(i, 1), paint);
            }
        }

        return total;
    }

    public static void DrawPillSurface(
        SKCanvas canvas,
        RectF pillBoundsPx,
        float shadowApronPx,
        float dpiScale,
        BarAnchorMode anchorMode,
        ThemeTokens tokens,
        float hoverBlend,
        float pressBlend)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(tokens);

        SKRect pillRect = new(pillBoundsPx.X, pillBoundsPx.Y, pillBoundsPx.Right, pillBoundsPx.Bottom);
        float radiusPx = anchorMode == BarAnchorMode.DockedAppBar
            ? Math.Min(6f * dpiScale, pillBoundsPx.Height * 0.2f)
            : Math.Min(tokens.PillCornerRadiusDip * dpiScale, pillBoundsPx.Height * 0.5f);

        // Shadow apron lies strictly outside HitRect so WM_NCHITTEST keeps it click-through.
        if (shadowApronPx > 0f)
        {
            using SKMaskFilter filter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, shadowApronPx * 0.5f);
            using SKPaint shadowPaint = new()
            {
                IsAntialias = true,
                Color = new SKColor(0, 0, 0, 48),
                MaskFilter = filter,
            };

            SKRect shadowRect = new(
                pillRect.Left,
                pillRect.Top + (1.5f * dpiScale),
                pillRect.Right,
                pillRect.Bottom + (1.5f * dpiScale));
            canvas.DrawRoundRect(shadowRect, radiusPx, radiusPx, shadowPaint);
        }

        SKColor tintBase = ParseColor(tokens.SurfaceTintHex, new SKColor(0x14, 0x16, 0x1B));
        SKColor borderBase = ParseColor(tokens.BorderColorHex, SKColors.White);
        SKColor accent = ParseColor(tokens.AccentHex, new SKColor(0x6C, 0xA6, 0xFF));

        float activeMix = Math.Clamp((hoverBlend * 0.08f) + (pressBlend * 0.20f), 0f, 0.35f);
        byte fillAlpha = (byte)Math.Clamp((int)Math.Round(Math.Clamp(tokens.SurfaceOpacity + (hoverBlend * 0.08f), 0.1f, 1f) * 255f), 26, 255);
        SKColor fillColor = Blend(tintBase, accent, activeMix).WithAlpha(fillAlpha);

        using (SKPaint fillPaint = new()
        {
            IsAntialias = true,
            Style = SKPaintStyle.Fill,
            Color = fillColor,
        })
        {
            canvas.DrawRoundRect(pillRect, radiusPx, radiusPx, fillPaint);
        }

        // Hairline top luminosity + subtle outer border.
        float borderWidthPx = Math.Max(1f, tokens.BorderWidthDip * dpiScale);
        float borderOpacity = Math.Clamp(tokens.BorderOpacity + (hoverBlend * 0.12f) + (pressBlend * 0.25f), 0f, 1f);
        byte borderAlpha = (byte)Math.Clamp((int)Math.Round(borderOpacity * 255f), 0, 255);
        SKColor borderColor = Blend(borderBase, accent, Math.Clamp((hoverBlend * 0.35f) + (pressBlend * 0.65f), 0f, 1f))
            .WithAlpha(borderAlpha);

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
            Color = borderColor,
        })
        {
            canvas.DrawRoundRect(strokeRect, radiusPx, radiusPx, borderPaint);
        }
    }

    public static void DrawAccentDot(SKCanvas canvas, float centerX, float centerY, float radiusPx, ThemeTokens tokens, float pressBlend)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(tokens);

        SKColor accent = ParseColor(tokens.AccentHex, new SKColor(0x6C, 0xA6, 0xFF));
        SKColor color = Blend(accent, SKColors.White, Math.Clamp(pressBlend, 0f, 1f));

        using SKPaint paint = new()
        {
            IsAntialias = true,
            Style = SKPaintStyle.Fill,
            Color = color,
        };

        canvas.DrawCircle(centerX, centerY, radiusPx, paint);
    }

    public void DrawText(
        SKCanvas canvas,
        string text,
        float x,
        float centerY,
        string colorHex,
        float opacity,
        string familyName,
        int fontWeight,
        float fontSizePx,
        bool tabularNumerals)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        SKTypeface typeface = GetTypeface(familyName, fontWeight);
        SKColor color = ParseColor(colorHex, SKColors.White)
            .WithAlpha((byte)Math.Clamp((int)Math.Round(opacity * 255f), 0, 255));

        using SKFont font = CreateFont(typeface, fontSizePx);
        using SKPaint paint = new()
        {
            IsAntialias = true,
            Color = color,
        };

        font.GetFontMetrics(out SKFontMetrics metrics);
        float baselineY = centerY - ((metrics.Ascent + metrics.Descent) * 0.5f);

        if (!tabularNumerals)
        {
            canvas.DrawText(text, x, baselineY, SKTextAlign.Left, font, paint);
            return;
        }

        float digitAdvance = GetDigitAdvance(familyName, fontWeight, fontSizePx, font, paint);
        float cursorX = x;

        for (int i = 0; i < text.Length; i++)
        {
            ReadOnlySpan<char> glyph = text.AsSpan(i, 1);
            float glyphWidth = font.MeasureText(glyph, paint);
            string glyphText = text.Substring(i, 1);

            if (text[i] is >= '0' and <= '9')
            {
                float offset = (digitAdvance - glyphWidth) * 0.5f;
                canvas.DrawText(glyphText, cursorX + offset, baselineY, SKTextAlign.Left, font, paint);
                cursorX += digitAdvance;
            }
            else
            {
                canvas.DrawText(glyphText, cursorX, baselineY, SKTextAlign.Left, font, paint);
                cursorX += glyphWidth;
            }
        }
    }

    private float GetDigitAdvance(string familyName, int fontWeight, float fontSizePx, SKFont font, SKPaint paint)
    {
        int sizeTenths = (int)MathF.Round(fontSizePx * 10f);
        (string, int, int) key = (familyName, fontWeight, sizeTenths);
        if (_digitAdvanceCache.TryGetValue(key, out float cached))
        {
            return cached;
        }

        float maxWidth = 0f;
        Span<char> digitBuf = stackalloc char[1];
        for (char d = '0'; d <= '9'; d++)
        {
            digitBuf[0] = d;
            float w = font.MeasureText(digitBuf, paint);
            if (w > maxWidth)
            {
                maxWidth = w;
            }
        }

        _digitAdvanceCache[key] = maxWidth;
        return maxWidth;
    }

    private static SKFont CreateFont(SKTypeface typeface, float fontSizePx) =>
        new(typeface, Math.Max(8f, fontSizePx))
        {
            Subpixel = true,
            Edging = SKFontEdging.Antialias,
        };

    public static SKColor ParseColor(string? hex, SKColor fallback) =>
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
        foreach (SKTypeface tf in _typefaceCache.Values)
        {
            if (!ReferenceEquals(tf, SKTypeface.Default))
            {
                tf.Dispose();
            }
        }

        _typefaceCache.Clear();
        _digitAdvanceCache.Clear();

        foreach (SKImage img in _imageCache.Values)
        {
            img.Dispose();
        }

        _imageCache.Clear();
        _imageCacheOrder.Clear();
    }
}
