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
        _painter.SetActiveCustomFontPath(tokens.CustomFontPath);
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

    public void DrawRoundedRectStroke(RectF bounds, float radius, float strokeWidthPx, string colorHex, float opacity)
    {
        if (bounds.IsEmpty || opacity <= 0f || strokeWidthPx <= 0f)
        {
            return;
        }

        byte alpha = (byte)Math.Clamp((int)Math.Round(opacity * 255f), 0, 255);
        SKColor color = ThemePainter.ParseColor(colorHex, SKColors.White).WithAlpha(alpha);
        float half = strokeWidthPx * 0.5f;
        SKRect rect = new(bounds.X + half, bounds.Y + half, bounds.Right - half, bounds.Bottom - half);

        using SKPaint paint = new()
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = strokeWidthPx,
            Color = color,
        };

        _canvas.DrawRoundRect(rect, radius, radius, paint);
    }

    public void DrawLine(float x1, float y1, float x2, float y2, float strokeWidthPx, string colorHex, float opacity)
    {
        if (opacity <= 0f || strokeWidthPx <= 0f)
        {
            return;
        }

        byte alpha = (byte)Math.Clamp((int)Math.Round(opacity * 255f), 0, 255);
        SKColor color = ThemePainter.ParseColor(colorHex, SKColors.White).WithAlpha(alpha);

        using SKPaint paint = new()
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = strokeWidthPx,
            StrokeCap = SKStrokeCap.Round,
            Color = color,
        };

        _canvas.DrawLine(x1, y1, x2, y2, paint);
    }

    public void DrawPolygon(ReadOnlySpan<float> xyPoints, string colorHex, float opacity, bool fill = true, float strokeWidthPx = 1f)
    {
        if (xyPoints.Length < 4 || opacity <= 0f)
        {
            return;
        }

        using SKPath path = new();
        path.MoveTo(xyPoints[0], xyPoints[1]);
        for (int i = 2; i + 1 < xyPoints.Length; i += 2)
        {
            path.LineTo(xyPoints[i], xyPoints[i + 1]);
        }

        if (fill)
        {
            path.Close();
        }

        byte alpha = (byte)Math.Clamp((int)Math.Round(opacity * 255f), 0, 255);
        SKColor color = ThemePainter.ParseColor(colorHex, SKColors.White).WithAlpha(alpha);

        using SKPaint paint = new()
        {
            IsAntialias = true,
            Style = fill ? SKPaintStyle.Fill : SKPaintStyle.Stroke,
            StrokeWidth = strokeWidthPx,
            StrokeJoin = SKStrokeJoin.Round,
            StrokeCap = SKStrokeCap.Round,
            Color = color,
        };

        _canvas.DrawPath(path, paint);
    }

    public void DrawImageRounded(string cacheKey, byte[] imageBytes, RectF bounds, float radius, float opacity)
    {
        if (bounds.IsEmpty || opacity <= 0f || imageBytes is null || imageBytes.Length == 0)
        {
            return;
        }

        int maxDim = (int)Math.Clamp(MathF.Ceiling(Math.Max(bounds.Width, bounds.Height) * 2f), 64f, 256f);
        SKImage? image = _painter.GetOrDecodeImage(cacheKey, imageBytes, maxDim);
        if (image is null)
        {
            return;
        }

        SKRect dest = new(bounds.X, bounds.Y, bounds.Right, bounds.Bottom);
        using SKRoundRect clipRect = new(dest, radius, radius);
        int save = _canvas.Save();
        _canvas.ClipRoundRect(clipRect, SKClipOperation.Intersect, antialias: true);

        // Center-crop square/aspect fill without stretching artwork.
        float srcAspect = (float)image.Width / Math.Max(1, image.Height);
        float dstAspect = bounds.Width / Math.Max(1f, bounds.Height);
        SKRect src = srcAspect > dstAspect
            ? new SKRect((image.Width - (image.Height * dstAspect)) * 0.5f, 0f, (image.Width + (image.Height * dstAspect)) * 0.5f, image.Height)
            : new SKRect(0f, (image.Height - (image.Width / dstAspect)) * 0.5f, image.Width, (image.Height + (image.Width / dstAspect)) * 0.5f);

        byte alpha = (byte)Math.Clamp((int)Math.Round(opacity * 255f), 0, 255);
        using SKPaint paint = new()
        {
            IsAntialias = true,
            Color = SKColors.White.WithAlpha(alpha),
        };

        _canvas.DrawImage(image, src, dest, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), paint);
        _canvas.RestoreToCount(save);
    }

    public void DrawImageFitRounded(string cacheKey, byte[] imageBytes, RectF bounds, float radius, float opacity)
    {
        if (bounds.IsEmpty || opacity <= 0f || imageBytes is null || imageBytes.Length == 0)
        {
            return;
        }

        int maxDim = (int)Math.Clamp(MathF.Ceiling(Math.Max(bounds.Width, bounds.Height) * 1.5f), 256f, 960f);
        SKImage? image = _painter.GetOrDecodeImage(cacheKey, imageBytes, maxDim);
        if (image is null)
        {
            return;
        }

        float srcAspect = (float)image.Width / Math.Max(1, image.Height);
        float dstAspect = bounds.Width / Math.Max(1f, bounds.Height);
        float fitW;
        float fitH;
        if (srcAspect > dstAspect)
        {
            fitW = bounds.Width;
            fitH = Math.Max(1f, bounds.Width / srcAspect);
        }
        else
        {
            fitH = bounds.Height;
            fitW = Math.Max(1f, bounds.Height * srcAspect);
        }

        float left = bounds.X + ((bounds.Width - fitW) * 0.5f);
        float top = bounds.Y + ((bounds.Height - fitH) * 0.5f);
        SKRect dest = new(left, top, left + fitW, top + fitH);
        SKRect src = new(0f, 0f, image.Width, image.Height);

        using SKRoundRect clipRect = new(dest, Math.Min(radius, Math.Min(fitW, fitH) * 0.5f), Math.Min(radius, Math.Min(fitW, fitH) * 0.5f));
        int save = _canvas.Save();
        _canvas.ClipRoundRect(clipRect, SKClipOperation.Intersect, antialias: true);

        byte alpha = (byte)Math.Clamp((int)Math.Round(opacity * 255f), 0, 255);
        using SKPaint paint = new()
        {
            IsAntialias = true,
            Color = SKColors.White.WithAlpha(alpha),
        };

        _canvas.DrawImage(image, src, dest, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), paint);
        _canvas.RestoreToCount(save);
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
