using Runic.Core.Models;
using SkiaSharp;

namespace Runic.Rendering.Painting;

/// <summary>
/// Paints Runic bar shapes (FloatingPill, TopNotch with concave outer shoulder ears,
/// DockedBar, SegmentedIslands), nested sub-pills, and popover cards with unified
/// multi-stop gradients, procedural frosted noise, specular sheen, and configurable shadows.
/// </summary>
public static class BarShapePainter
{
    private static readonly Lock s_noiseGate = new();
    private static SKShader? s_noiseShader;

    public static void DrawIslandSurface(
        SKCanvas canvas,
        RectF boundsPx,
        float shadowApronPx,
        float dpiScale,
        BarShapeMode shapeMode,
        ThemeTokens tokens,
        float hoverBlend,
        float pressBlend)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(tokens);

        if (boundsPx.IsEmpty)
        {
            return;
        }

        SKRect rect = new(boundsPx.X, boundsPx.Y, boundsPx.Right, boundsPx.Bottom);
        using SKPath path = BuildShapePath(rect, shapeMode, tokens.PillCornerRadiusDip * dpiScale, dpiScale);

        if (shadowApronPx > 0f && tokens.ShadowOpacity > 0.005f)
        {
            byte shadowAlpha = (byte)Math.Clamp((int)Math.Round(tokens.ShadowOpacity * 255f), 0, 210);
            using SKMaskFilter filter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, shadowApronPx * 0.5f);
            using SKPaint shadowPaint = new()
            {
                IsAntialias = true,
                Color = new SKColor(0, 0, 0, shadowAlpha),
                MaskFilter = filter,
            };

            int save = canvas.Save();
            canvas.Translate(0f, 1.5f * dpiScale);
            canvas.DrawPath(path, shadowPaint);
            canvas.RestoreToCount(save);
        }

        SKColor tintBase = ThemePainter.ParseColor(tokens.SurfaceTintHex, new SKColor(0x14, 0x16, 0x1B));
        SKColor borderBase = ThemePainter.ParseColor(tokens.BorderColorHex, SKColors.White);
        SKColor accent = ThemePainter.ParseColor(tokens.AccentHex, new SKColor(0x6C, 0xA6, 0xFF));

        float activeMix = Math.Clamp((hoverBlend * 0.08f) + (pressBlend * 0.18f), 0f, 0.35f);
        float fillOpacity = Math.Clamp(tokens.SurfaceOpacity + (hoverBlend * 0.08f), 0.1f, 1f);
        byte fillAlpha = (byte)Math.Clamp((int)Math.Round(fillOpacity * 255f), 26, 255);
        SKColor fillColor = Blend(tintBase, accent, activeMix).WithAlpha(fillAlpha);

        using (SKShader? gradShader = GradientPainter.CreateLinearShader(rect, tokens.SurfaceGradient, fillOpacity, fillColor))
        using (SKPaint fillPaint = new()
        {
            IsAntialias = true,
            Style = SKPaintStyle.Fill,
            Color = fillColor,
            Shader = gradShader,
        })
        {
            canvas.DrawPath(path, fillPaint);
        }

        DrawFrostedAndSheenOverlays(canvas, path, rect, dpiScale, tokens);

        float borderWidthPx = Math.Max(1f, tokens.BorderWidthDip * dpiScale);
        float borderOpacity = Math.Clamp(tokens.BorderOpacity + (hoverBlend * 0.12f) + (pressBlend * 0.24f), 0f, 1f);
        byte borderAlpha = (byte)Math.Clamp((int)Math.Round(borderOpacity * 255f), 0, 255);
        if (borderAlpha > 0)
        {
            SKColor borderColor = Blend(borderBase, accent, Math.Clamp((hoverBlend * 0.35f) + (pressBlend * 0.65f), 0f, 1f))
                .WithAlpha(borderAlpha);
            using SKPaint borderPaint = new()
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = borderWidthPx,
                Color = borderColor,
            };

            int save = canvas.Save();
            canvas.ClipPath(path, SKClipOperation.Intersect, antialias: true);
            canvas.DrawPath(path, borderPaint);
            canvas.RestoreToCount(save);
        }
    }

    public static void DrawSubPill(
        SKCanvas canvas,
        RectF boundsPx,
        float dpiScale,
        ThemeTokens tokens,
        string? tintOverrideHex = null)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(tokens);

        if (boundsPx.IsEmpty || tokens.SubPillOpacity <= 0.005f)
        {
            return;
        }

        SKRect rect = new(boundsPx.X, boundsPx.Y, boundsPx.Right, boundsPx.Bottom);
        float radiusPx = Math.Min(tokens.SubPillRadiusDip * dpiScale, Math.Min(rect.Width, rect.Height) * 0.5f);
        SKColor baseColor = ThemePainter.ParseColor(tintOverrideHex ?? tokens.SubPillTintHex, SKColors.White);
        byte alpha = (byte)Math.Clamp((int)Math.Round(Math.Clamp(tokens.SubPillOpacity, 0f, 0.6f) * 255f), 0, 200);

        using (SKShader? grad = GradientPainter.CreateLinearShader(rect, tokens.SubPillGradient, tokens.SubPillOpacity, baseColor))
        using (SKPaint fill = new()
        {
            IsAntialias = true,
            Style = SKPaintStyle.Fill,
            Color = baseColor.WithAlpha(alpha),
            Shader = grad,
        })
        {
            canvas.DrawRoundRect(rect, radiusPx, radiusPx, fill);
        }

        float borderWidthPx = Math.Max(0.75f, 0.75f * dpiScale);
        byte strokeAlpha = (byte)Math.Clamp((int)Math.Round(Math.Clamp(tokens.BorderOpacity * 0.5f, 0f, 0.35f) * 255f), 0, 120);
        if (strokeAlpha > 0)
        {
            SKColor strokeColor = ThemePainter.ParseColor(tokens.BorderColorHex, SKColors.White).WithAlpha(strokeAlpha);
            using SKPaint stroke = new()
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = borderWidthPx,
                Color = strokeColor,
            };
            canvas.DrawRoundRect(rect, radiusPx, radiusPx, stroke);
        }
    }

    public static void DrawCardSurface(
        SKCanvas canvas,
        SKRect cardRect,
        float radiusPx,
        float apronPx,
        float dpiScale,
        ThemeTokens tokens,
        string? surfaceTintHex = null,
        float surfaceTintOpacity = 0f)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(tokens);

        using SKPath path = new();
        path.AddRoundRect(cardRect, radiusPx, radiusPx);

        if (apronPx > 0f && tokens.ShadowOpacity > 0.005f)
        {
            byte shadowAlpha = (byte)Math.Clamp((int)Math.Round(Math.Clamp(tokens.ShadowOpacity + 0.08f, 0f, 0.9f) * 255f), 0, 230);
            using SKMaskFilter blur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, apronPx * 0.45f);
            using SKPaint shadowPaint = new()
            {
                IsAntialias = true,
                Color = new SKColor(0, 0, 0, shadowAlpha),
                MaskFilter = blur,
            };

            SKRect shadowRect = new(cardRect.Left, cardRect.Top + (2f * dpiScale), cardRect.Right, cardRect.Bottom + (2f * dpiScale));
            canvas.DrawRoundRect(shadowRect, radiusPx, radiusPx, shadowPaint);
        }

        SKColor tint = ThemePainter.ParseColor(tokens.SurfaceTintHex, new SKColor(0x14, 0x16, 0x1B));
        float fillOpacity = Math.Clamp(tokens.SurfaceOpacity + 0.10f, 0.22f, 0.98f);
        byte fillAlpha = (byte)Math.Clamp((int)Math.Round(fillOpacity * 255f), 50, 250);
        using (SKShader? grad = GradientPainter.CreateLinearShader(cardRect, tokens.SurfaceGradient, fillOpacity, tint))
        using (SKPaint fillPaint = new()
        {
            IsAntialias = true,
            Style = SKPaintStyle.Fill,
            Color = tint.WithAlpha(fillAlpha),
            Shader = grad,
        })
        {
            canvas.DrawRoundRect(cardRect, radiusPx, radiusPx, fillPaint);
        }

        SKColor? accentTint = null;
        float clampedArtOpacity = Math.Clamp(surfaceTintOpacity, 0f, 0.85f);
        if (!string.IsNullOrWhiteSpace(surfaceTintHex) && clampedArtOpacity > 0.01f)
        {
            SKColor parsedTint = ThemePainter.ParseColor(surfaceTintHex, tint);
            accentTint = parsedTint;
            int save = canvas.Save();
            canvas.ClipPath(path, SKClipOperation.Intersect, antialias: true);

            // Soft full-card wash tinted by the popover's active artwork color.
            byte washAlpha = (byte)Math.Clamp((int)Math.Round(clampedArtOpacity * 0.65f * 255f), 0, 210);
            using (SKPaint washPaint = new()
            {
                IsAntialias = true,
                Style = SKPaintStyle.Fill,
                Color = parsedTint.WithAlpha(washAlpha),
            })
            {
                canvas.DrawRect(cardRect, washPaint);
            }

            // Luminous radial bloom anchored behind the artwork area.
            SKPoint bloomCenter = new(cardRect.Left + (cardRect.Width * 0.20f), cardRect.Top + (cardRect.Height * 0.30f));
            float bloomRadius = Math.Max(cardRect.Width, cardRect.Height) * 0.82f;
            byte bloomPeakAlpha = (byte)Math.Clamp((int)Math.Round(clampedArtOpacity * 0.95f * 255f), 0, 225);
            byte bloomMidAlpha = (byte)Math.Clamp((int)Math.Round(clampedArtOpacity * 0.38f * 255f), 0, 140);
            using (SKShader radial = SKShader.CreateRadialGradient(
                bloomCenter,
                bloomRadius,
                [parsedTint.WithAlpha(bloomPeakAlpha), parsedTint.WithAlpha(bloomMidAlpha), parsedTint.WithAlpha(0)],
                [0f, 0.55f, 1f],
                SKShaderTileMode.Clamp))
            using (SKPaint bloomPaint = new()
            {
                IsAntialias = true,
                Shader = radial,
            })
            {
                canvas.DrawRect(cardRect, bloomPaint);
            }

            // Translucent contrast scrim so text & lyrics stay crisp over vivid album covers.
            SKColor scrimBase = tokens.IsDarkMode
                ? new SKColor(0x0B, 0x0D, 0x13, 118)
                : new SKColor(0xF6, 0xF7, 0xFA, 138);
            using (SKPaint scrimPaint = new()
            {
                IsAntialias = true,
                Style = SKPaintStyle.Fill,
                Color = scrimBase,
            })
            {
                canvas.DrawRect(cardRect, scrimPaint);
            }

            canvas.RestoreToCount(save);
        }

        DrawFrostedAndSheenOverlays(canvas, path, cardRect, dpiScale, tokens);

        float borderWidthPx = Math.Max(1f, tokens.BorderWidthDip * dpiScale);
        byte borderAlpha = (byte)Math.Clamp((int)Math.Round(Math.Clamp(tokens.BorderOpacity + 0.06f, 0f, 1f) * 255f), 0, 255);
        if (borderAlpha > 0)
        {
            SKColor borderColor = accentTint.HasValue
                ? accentTint.Value.WithAlpha((byte)Math.Clamp((int)borderAlpha + 26, 0, 170))
                : ThemePainter.ParseColor(tokens.BorderColorHex, SKColors.White).WithAlpha(borderAlpha);
            SKRect strokeRect = new(
                cardRect.Left + (borderWidthPx * 0.5f),
                cardRect.Top + (borderWidthPx * 0.5f),
                cardRect.Right - (borderWidthPx * 0.5f),
                cardRect.Bottom - (borderWidthPx * 0.5f));
            using SKPaint borderPaint = new()
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = borderWidthPx,
                Color = borderColor,
            };
            canvas.DrawRoundRect(strokeRect, radiusPx, radiusPx, borderPaint);
        }
    }

    public static float GetNotchEarPaddingPx(float dpiScale) => 12f * Math.Max(0.5f, dpiScale);

    private static SKPath BuildShapePath(SKRect rect, BarShapeMode shapeMode, float radiusPx, float dpiScale)
    {
        SKPath path = new();
        switch (shapeMode)
        {
            case BarShapeMode.DockedBar:
                path.AddRect(rect);
                return path;

            case BarShapeMode.TopNotch:
            {
                float ear = Math.Min(GetNotchEarPaddingPx(dpiScale), Math.Min(rect.Height * 0.55f, rect.Width * 0.16f));
                float bottomR = Math.Min(Math.Max(10f * dpiScale, radiusPx), Math.Min(rect.Height * 0.72f, (rect.Width - (ear * 2f)) * 0.45f));
                bottomR = Math.Min(bottomR, Math.Max(0f, rect.Height - ear));
                bottomR = Math.Min(bottomR, Math.Max(0f, (rect.Width - (ear * 2f)) * 0.5f));
                float left = rect.Left;
                float right = rect.Right;
                float top = rect.Top;
                float bottom = rect.Bottom;

                // Flush top edge with concave outer shoulder ears sweeping smoothly into rounded bottom corners.
                path.MoveTo(left, top);
                path.LineTo(right, top);
                path.CubicTo(right - (ear * 0.45f), top, right - ear, top + (ear * 0.25f), right - ear, top + ear);
                path.LineTo(right - ear, bottom - bottomR);
                path.QuadTo(right - ear, bottom, right - ear - bottomR, bottom);
                path.LineTo(left + ear + bottomR, bottom);
                path.QuadTo(left + ear, bottom, left + ear, bottom - bottomR);
                path.LineTo(left + ear, top + ear);
                path.CubicTo(left + ear, top + (ear * 0.25f), left + (ear * 0.45f), top, left, top);
                path.Close();
                return path;
            }

            default:
            {
                float r = Math.Min(radiusPx, Math.Min(rect.Width, rect.Height) * 0.5f);
                path.AddRoundRect(rect, r, r);
                return path;
            }
        }
    }

    private static void DrawFrostedAndSheenOverlays(SKCanvas canvas, SKPath clipPath, SKRect rect, float dpiScale, ThemeTokens tokens)
    {
        int save = canvas.Save();
        canvas.ClipPath(clipPath, SKClipOperation.Intersect, antialias: true);

        if (tokens.BackdropMode is BackdropMode.FrostedNoise or BackdropMode.DwmAcrylic or BackdropMode.DwmMica)
        {
            SKShader? noise = GetNoiseShader();
            if (noise is not null)
            {
                byte grainAlpha = tokens.BackdropMode == BackdropMode.FrostedNoise ? (byte)13 : (byte)9;
                using SKPaint noisePaint = new()
                {
                    Shader = noise,
                    Color = SKColors.White.WithAlpha(grainAlpha),
                    BlendMode = SKBlendMode.Overlay,
                };
                canvas.DrawRect(rect, noisePaint);
            }
        }

        if (tokens.SpecularSheenEnabled)
        {
            float sheenHeight = Math.Max(4f * dpiScale, rect.Height * 0.42f);
            SKRect sheenRect = new(rect.Left, rect.Top, rect.Right, rect.Top + sheenHeight);
            byte topAlpha = tokens.IsDarkMode ? (byte)32 : (byte)76;
            using SKShader sheenShader = SKShader.CreateLinearGradient(
                new SKPoint(rect.Left, rect.Top),
                new SKPoint(rect.Left, rect.Top + sheenHeight),
                [SKColors.White.WithAlpha(topAlpha), SKColors.White.WithAlpha(0)],
                [0f, 1f],
                SKShaderTileMode.Clamp);
            using SKPaint sheenPaint = new()
            {
                IsAntialias = true,
                Shader = sheenShader,
            };
            canvas.DrawRect(sheenRect, sheenPaint);
        }

        canvas.RestoreToCount(save);
    }

    private static SKShader? GetNoiseShader()
    {
        lock (s_noiseGate)
        {
            s_noiseShader ??= SKShader.CreatePerlinNoiseFractalNoise(0.85f, 0.85f, 2, 13.7f);
            return s_noiseShader;
        }
    }

    private static SKColor Blend(SKColor a, SKColor b, float t)
    {
        float inv = 1f - t;
        return new SKColor(
            (byte)Math.Clamp((int)Math.Round((a.Red * inv) + (b.Red * t)), 0, 255),
            (byte)Math.Clamp((int)Math.Round((a.Green * inv) + (b.Green * t)), 0, 255),
            (byte)Math.Clamp((int)Math.Round((a.Blue * inv) + (b.Blue * t)), 0, 255),
            255);
    }
}
