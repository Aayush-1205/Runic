using Runic.Core.Contracts;
using Runic.Core.Models;
using Runic.Rendering.Painting;
using SkiaSharp;

namespace Runic.Rendering.Surface;

/// <summary>
/// Renders a themed rounded glass popover card with shadow apron, hairline border,
/// spring open/close slide-and-fade, and prcDirty union tracking to eliminate ghost pixels.
/// </summary>
public sealed class PopoverRenderer : IDisposable
{
    private readonly ThemePainter _painter;
    private SKBitmap? _bitmap;
    private RectI _previousDirtyRect = RectI.Empty;
    private bool _disposed;

    public RectI LastCardHitRect { get; private set; } = RectI.Empty;

    public PopoverRenderer(ThemePainter painter)
    {
        ArgumentNullException.ThrowIfNull(painter);
        _painter = painter;
    }

    public static int ComputeShadowApronPx(float dpiScale) =>
        Math.Clamp((int)MathF.Ceiling(10f * Math.Max(0.5f, dpiScale)), 4, 18);

    public RectI RenderAndPresent(
        IOverlaySurface surface,
        int surfaceWidthPx,
        int surfaceHeightPx,
        ThemeTokens tokens,
        float cornerRadiusDip,
        float paddingDip,
        float openProgress,
        IPopoverContent content)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(surface);
        ArgumentNullException.ThrowIfNull(tokens);
        ArgumentNullException.ThrowIfNull(content);

        int width = Math.Max(1, surfaceWidthPx);
        int height = Math.Max(1, surfaceHeightPx);
        bool resized = EnsureBitmap(width, height);
        float dpi = Math.Max(0.5f, surface.Monitor.DpiScale);
        float clampedProgress = Math.Clamp(openProgress, 0f, 1f);

        int apronPx = ComputeShadowApronPx(dpi);
        float cardWidth = Math.Max(1f, width - (apronPx * 2f));
        float cardHeight = Math.Max(1f, height - (apronPx * 2f));
        float slideOffsetY = (1f - clampedProgress) * (-8f * dpi);

        SKRect cardRect = new(
            apronPx,
            Math.Max(0f, apronPx + slideOffsetY),
            apronPx + cardWidth,
            Math.Min(height, apronPx + cardHeight + slideOffsetY));

        float radiusPx = Math.Min(cornerRadiusDip * dpi, Math.Min(cardRect.Width, cardRect.Height) * 0.5f);

        using SKCanvas canvas = new(_bitmap!);
        canvas.Clear(SKColors.Transparent);

        if (clampedProgress > 0.01f)
        {
            byte layerAlpha = (byte)Math.Clamp((int)Math.Round(clampedProgress * 255f), 0, 255);
            using SKPaint? layerPaint = layerAlpha < 255
                ? new SKPaint { Color = SKColors.White.WithAlpha(layerAlpha) }
                : null;
            int saveCount = layerPaint is not null ? canvas.SaveLayer(layerPaint) : canvas.Save();
            try
            {
                BarShapePainter.DrawCardSurface(
                    canvas,
                    cardRect,
                    radiusPx,
                    apronPx,
                    dpi,
                    tokens,
                    content.PopoverTintHex,
                    content.PopoverTintOpacity);

                float padPx = paddingDip * dpi;
                RectF contentBounds = new(
                    cardRect.Left + padPx,
                    cardRect.Top + padPx,
                    Math.Max(0f, cardRect.Width - (padPx * 2f)),
                    Math.Max(0f, cardRect.Height - (padPx * 2f)));

                SkiaRenderContext renderContext = new(canvas, _painter, dpi, tokens);
                using SKRoundRect cardRoundRect = new(cardRect, radiusPx, radiusPx);
                int clipSave = canvas.Save();
                try
                {
                    canvas.ClipRoundRect(cardRoundRect, SKClipOperation.Intersect, antialias: true);
                    content.Render(renderContext, contentBounds);
                }
                finally
                {
                    canvas.RestoreToCount(clipSave);
                }
            }
            finally
            {
                canvas.RestoreToCount(saveCount);
            }
        }

        canvas.Flush();

        RectI fullBounds = new(0, 0, width, height);
        RectI hitRect = clampedProgress <= 0.01f
            ? RectI.Empty
            : new RectI(
                (int)MathF.Floor(cardRect.Left),
                (int)MathF.Floor(cardRect.Top),
                (int)MathF.Ceiling(cardRect.Width),
                (int)MathF.Ceiling(cardRect.Height)).Intersect(fullBounds);

        RectI currentDirty = hitRect.IsEmpty
            ? RectI.Empty
            : new RectI(
                hitRect.X - apronPx,
                hitRect.Y - apronPx,
                hitRect.Width + (apronPx * 2),
                hitRect.Height + (apronPx * 2)).Intersect(fullBounds);

        RectI presentedDirty = resized || _previousDirtyRect.IsEmpty
            ? fullBounds
            : currentDirty.Union(_previousDirtyRect).Intersect(fullBounds);

        _previousDirtyRect = currentDirty;
        LastCardHitRect = hitRect;

        surface.SetInteractiveRegions(hitRect.IsEmpty ? [] : [hitRect]);
        surface.PresentBuffer(_bitmap!.GetPixels(), width, height, _bitmap.RowBytes, presentedDirty);
        return hitRect;
    }

    public void ResetDirtyTracking() => _previousDirtyRect = RectI.Empty;

    private bool EnsureBitmap(int width, int height)
    {
        if (_bitmap is not null && _bitmap.Width == width && _bitmap.Height == height)
        {
            return false;
        }

        _bitmap?.Dispose();
        _bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        _previousDirtyRect = RectI.Empty;
        return true;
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
    }
}
