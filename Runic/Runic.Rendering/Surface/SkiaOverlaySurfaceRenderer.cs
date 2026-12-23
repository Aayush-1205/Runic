using Runic.Core.Contracts;
using Runic.Core.Models;
using Runic.Rendering.Layout;
using Runic.Rendering.Painting;
using SkiaSharp;

namespace Runic.Rendering.Surface;

public sealed record SurfaceFrameResult(
    RectI HitRectPx,
    RectI DirtyRectPx,
    RectI PresentedDirtyRectPx,
    IReadOnlyList<RectI>? HitRectsPx = null);

/// <summary>
/// Owns a premultiplied-BGRA SKBitmap backing buffer, tracks previous frame dirty bounds
/// (unioning previous + current bounds on shrink/move to eliminate ghost pixels),
/// syncs RectI[] hit-regions every frame, and presents via IOverlaySurface (UpdateLayeredWindowIndirect).
/// </summary>
public sealed class SkiaOverlaySurfaceRenderer : IDisposable
{
    private readonly ThemePainter _painter;
    private SKBitmap? _bitmap;
    private RectI _previousFrameDirty = RectI.Empty;
    private bool _disposed;

    public ThemePainter Painter => _painter;
    public RectI PreviousFrameDirty => _previousFrameDirty;

    public SkiaOverlaySurfaceRenderer(ThemePainter painter)
    {
        ArgumentNullException.ThrowIfNull(painter);
        _painter = painter;
    }

    public SurfaceFrameResult RenderAndPresent(
        IOverlaySurface surface,
        int surfaceWidthPx,
        int surfaceHeightPx,
        BarAnchorMode anchorMode,
        ThemeTokens tokens,
        float barHeightDip,
        float horizontalPaddingDip,
        float zoneGapDip,
        float extraWidthDip,
        float hoverBlend,
        float pressBlend,
        ReadOnlySpan<ZoneLayoutItem> items,
        Action<SKCanvas, ZoneLayoutResult, float>? drawContent)
    {
        BarShapeMode shapeMode = anchorMode == BarAnchorMode.DockedAppBar
            ? BarShapeMode.DockedBar
            : BarShapeMode.FloatingPill;
        return RenderAndPresent(
            surface,
            surfaceWidthPx,
            surfaceHeightPx,
            shapeMode,
            islandGapDip: 12f,
            tokens,
            barHeightDip,
            horizontalPaddingDip,
            zoneGapDip,
            extraWidthDip,
            hoverBlend,
            pressBlend,
            items,
            leftGroups: null,
            centerGroups: null,
            rightGroups: null,
            drawContent);
    }

    public SurfaceFrameResult RenderAndPresent(
        IOverlaySurface surface,
        int surfaceWidthPx,
        int surfaceHeightPx,
        BarShapeMode shapeMode,
        float islandGapDip,
        ThemeTokens tokens,
        float barHeightDip,
        float horizontalPaddingDip,
        float zoneGapDip,
        float extraWidthDip,
        float hoverBlend,
        float pressBlend,
        ReadOnlySpan<ZoneLayoutItem> items,
        IReadOnlyList<PillGroup>? leftGroups,
        IReadOnlyList<PillGroup>? centerGroups,
        IReadOnlyList<PillGroup>? rightGroups,
        Action<SKCanvas, ZoneLayoutResult, float>? drawContent,
        float topOffsetPx = -1f)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(surface);
        ArgumentNullException.ThrowIfNull(tokens);

        int width = Math.Max(1, surfaceWidthPx);
        int height = Math.Max(1, surfaceHeightPx);
        bool resized = EnsureBitmap(width, height);
        float dpi = Math.Max(0.5f, surface.Monitor.DpiScale);
        _painter.SetActiveCustomFontPath(tokens.CustomFontPath);

        ZoneLayoutResult layout = ZoneLayoutEngine.ComputeMultiIsland(
            width,
            height,
            dpi,
            shapeMode,
            barHeightDip,
            horizontalPaddingDip,
            zoneGapDip,
            islandGapDip,
            extraWidthDip,
            items,
            leftGroups,
            centerGroups,
            rightGroups,
            topOffsetPx);

        using SKCanvas canvas = new(_bitmap!);
        canvas.Clear(SKColors.Transparent);

        if (layout.Islands is { Count: > 0 })
        {
            for (int i = 0; i < layout.Islands.Count; i++)
            {
                BarShapePainter.DrawIslandSurface(
                    canvas,
                    layout.Islands[i].BoundsPx,
                    layout.ShadowApronPx,
                    dpi,
                    shapeMode,
                    tokens,
                    hoverBlend,
                    pressBlend);
            }
        }
        else if (!layout.PillBoundsPx.IsEmpty)
        {
            BarShapePainter.DrawIslandSurface(
                canvas,
                layout.PillBoundsPx,
                layout.ShadowApronPx,
                dpi,
                shapeMode,
                tokens,
                hoverBlend,
                pressBlend);
        }

        if (layout.SubPills is { Count: > 0 })
        {
            for (int i = 0; i < layout.SubPills.Count; i++)
            {
                PlacedSubPill sub = layout.SubPills[i];
                BarShapePainter.DrawSubPill(canvas, sub.BoundsPx, dpi, tokens, sub.TintOverrideHex);
            }
        }

        drawContent?.Invoke(canvas, layout, dpi);
        canvas.Flush();

        RectI fullBounds = new(0, 0, width, height);
        RectI presentedDirty = resized || _previousFrameDirty.IsEmpty
            ? fullBounds
            : layout.DirtyRectPx.Union(_previousFrameDirty).Intersect(fullBounds);

        _previousFrameDirty = layout.DirtyRectPx;

        // Sync interactive hit-regions per island so transparent gaps stay 100% click-through.
        IReadOnlyList<RectI> effectiveHits = layout.EffectiveHitRects;
        RectI[] hitArray = new RectI[effectiveHits.Count];
        for (int i = 0; i < effectiveHits.Count; i++)
        {
            hitArray[i] = effectiveHits[i];
        }

        surface.SetInteractiveRegions(hitArray);
        surface.PresentBuffer(
            _bitmap!.GetPixels(),
            width,
            height,
            _bitmap.RowBytes,
            presentedDirty);

        return new SurfaceFrameResult(layout.HitRectPx, layout.DirtyRectPx, presentedDirty, hitArray);
    }

    /// <summary>
    /// Clears the surface and renders a nearly invisible top-edge wake strip (alpha=1)
    /// so WS_EX_LAYERED native hit-testing reliably detects cursor entry for OLED auto-hide.
    /// Unions previous frame bounds so the hiding pill leaves zero ghost pixels.
    /// </summary>
    public RectI RenderWakeStrip(
        IOverlaySurface surface,
        int surfaceWidthPx,
        int surfaceHeightPx,
        int triggerHeightPx,
        float dpiScale)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(surface);

        int width = Math.Max(1, surfaceWidthPx);
        int height = Math.Max(1, surfaceHeightPx);
        bool resized = EnsureBitmap(width, height);

        int stripHeight = Math.Clamp(triggerHeightPx, 2, Math.Min(12, height));
        int stripWidth = Math.Min(width, Math.Max(120, (int)MathF.Round(320f * Math.Max(0.5f, dpiScale))));
        int stripX = (width - stripWidth) / 2;
        RectI wakeRect = new(stripX, 0, stripWidth, stripHeight);

        using SKCanvas canvas = new(_bitmap!);
        canvas.Clear(SKColors.Transparent);

        using (SKPaint wakePaint = new()
        {
            Style = SKPaintStyle.Fill,
            Color = new SKColor(0, 0, 0, 1),
        })
        {
            canvas.DrawRect(new SKRect(wakeRect.X, wakeRect.Y, wakeRect.Right, wakeRect.Bottom), wakePaint);
        }

        canvas.Flush();

        RectI fullBounds = new(0, 0, width, height);
        RectI presentedDirty = resized || _previousFrameDirty.IsEmpty
            ? fullBounds
            : wakeRect.Union(_previousFrameDirty).Intersect(fullBounds);

        _previousFrameDirty = wakeRect;

        surface.SetInteractiveRegions([wakeRect]);
        surface.PresentBuffer(
            _bitmap!.GetPixels(),
            width,
            height,
            _bitmap.RowBytes,
            presentedDirty);

        return wakeRect;
    }

    public void ResetDirtyTracking()
    {
        _previousFrameDirty = RectI.Empty;
    }

    private bool EnsureBitmap(int width, int height)
    {
        if (_bitmap is not null && _bitmap.Width == width && _bitmap.Height == height)
        {
            return false;
        }

        _bitmap?.Dispose();
        _bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        _previousFrameDirty = RectI.Empty;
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
