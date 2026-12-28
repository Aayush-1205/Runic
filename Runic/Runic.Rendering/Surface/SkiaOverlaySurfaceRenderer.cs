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
        float topOffsetPx = -1f,
        float itemGapDip = -1f,
        bool showZoneSeparators = false)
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
            topOffsetPx,
            itemGapDip);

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

        if (showZoneSeparators && shapeMode != BarShapeMode.SegmentedIslands && !layout.PillBoundsPx.IsEmpty)
        {
            DrawZoneSeparators(canvas, layout, dpi, tokens);
        }

        DrawIntraZoneClockDivider(canvas, layout, dpi, tokens);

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

    private static void DrawZoneSeparators(SKCanvas canvas, ZoneLayoutResult layout, float dpi, ThemeTokens tokens)
    {
        bool hasLeft = false, hasCenter = false, hasRight = false;
        float leftMax = float.MinValue, centerMin = float.MaxValue, centerMax = float.MinValue, rightMin = float.MaxValue;

        for (int i = 0; i < layout.Items.Count; i++)
        {
            PlacedZoneItem item = layout.Items[i];
            if (item.BoundsPx.Width <= 0f)
            {
                continue;
            }

            switch (item.Zone)
            {
                case LayoutZone.Left:
                    hasLeft = true;
                    if (item.BoundsPx.Right > leftMax) leftMax = item.BoundsPx.Right;
                    break;
                case LayoutZone.Center:
                    hasCenter = true;
                    if (item.BoundsPx.X < centerMin) centerMin = item.BoundsPx.X;
                    if (item.BoundsPx.Right > centerMax) centerMax = item.BoundsPx.Right;
                    break;
                case LayoutZone.Right:
                    hasRight = true;
                    if (item.BoundsPx.X < rightMin) rightMin = item.BoundsPx.X;
                    break;
            }
        }

        float insetY = Math.Min(layout.PillBoundsPx.Height * 0.24f, 7f * dpi);
        float y1 = layout.PillBoundsPx.Y + insetY;
        float y2 = layout.PillBoundsPx.Bottom - insetY;
        if (y2 <= y1)
        {
            return;
        }

        bool isStoneCore = BarShapePainter.IsStoneCore(tokens) && !tokens.IsHighContrast;
        SKColor color = ThemePainter.ParseColor(tokens.BorderColorHex, SKColors.White).WithAlpha(72);
        using SKShader? stoneSepShader = isStoneCore
            ? SKShader.CreateLinearGradient(
                new SKPoint(0f, y1),
                new SKPoint(0f, y2),
                [new SKColor(0xF5, 0x9E, 0x0B, 96), new SKColor(0x4A, 0x52, 0x4C, 76), new SKColor(0x65, 0xA3, 0x0D, 96)],
                [0f, 0.5f, 1f],
                SKShaderTileMode.Clamp)
            : null;
        using SKPaint paint = new()
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = Math.Max(1f, dpi * 0.9f),
            StrokeCap = SKStrokeCap.Round,
            Color = color,
            Shader = stoneSepShader,
        };

        if (hasLeft && hasCenter && centerMin > leftMax + 1f)
        {
            float sepX = (leftMax + centerMin) * 0.5f;
            canvas.DrawLine(sepX, y1, sepX, y2, paint);
        }

        if (hasCenter && hasRight && rightMin > centerMax + 1f)
        {
            float sepX = (centerMax + rightMin) * 0.5f;
            canvas.DrawLine(sepX, y1, sepX, y2, paint);
        }
        else if (hasLeft && hasRight && !hasCenter && rightMin > leftMax + 1f)
        {
            float sepX = (leftMax + rightMin) * 0.5f;
            canvas.DrawLine(sepX, y1, sepX, y2, paint);
        }
    }

    private static void DrawIntraZoneClockDivider(SKCanvas canvas, ZoneLayoutResult layout, float dpi, ThemeTokens tokens)
    {
        if (layout.Items.Count < 4)
        {
            return;
        }

        List<PlacedZoneItem> rightItems = [];
        for (int i = 0; i < layout.Items.Count; i++)
        {
            PlacedZoneItem item = layout.Items[i];
            if (item.Zone == LayoutZone.Right && item.BoundsPx.Width > 0f)
            {
                rightItems.Add(item);
            }
        }

        if (rightItems.Count < 4)
        {
            return;
        }

        rightItems.Sort(static (a, b) => a.BoundsPx.X.CompareTo(b.BoundsPx.X));

        int clockIdx = -1;
        for (int i = 0; i < rightItems.Count; i++)
        {
            if (string.Equals(rightItems[i].Id, "runic.clock", StringComparison.OrdinalIgnoreCase))
            {
                clockIdx = i;
                break;
            }
        }

        if (clockIdx < 0)
        {
            return;
        }

        PlacedZoneItem clockItem = rightItems[clockIdx];
        if (!TryFindContainingIsland(layout, clockItem.BoundsPx, out RectF islandBounds))
        {
            return;
        }

        float insetY = Math.Min(islandBounds.Height * 0.28f, 8f * dpi);
        float y1 = islandBounds.Y + insetY;
        float y2 = islandBounds.Bottom - insetY;
        if (y2 <= y1)
        {
            return;
        }

        bool isStoneCore = BarShapePainter.IsStoneCore(tokens) && !tokens.IsHighContrast;
        SKColor color = ThemePainter.ParseColor(tokens.BorderColorHex, SKColors.White).WithAlpha(52);
        using SKShader? stoneClockShader = isStoneCore
            ? SKShader.CreateLinearGradient(
                new SKPoint(0f, y1),
                new SKPoint(0f, y2),
                [new SKColor(0xF5, 0x9E, 0x0B, 108), new SKColor(0x4A, 0x52, 0x4C, 68), new SKColor(0x65, 0xA3, 0x0D, 108)],
                [0f, 0.5f, 1f],
                SKShaderTileMode.Clamp)
            : null;
        using SKPaint paint = new()
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = Math.Max(1f, dpi * (isStoneCore ? 1.0f : 0.85f)),
            StrokeCap = SKStrokeCap.Round,
            Color = color,
            Shader = stoneClockShader,
        };

        float minGapPx = 3f * dpi;
        if (clockIdx > 0)
        {
            PlacedZoneItem prev = rightItems[clockIdx - 1];
            if (ContainsCenter(islandBounds, prev.BoundsPx) && clockItem.BoundsPx.X - prev.BoundsPx.Right >= minGapPx)
            {
                float sepX = (prev.BoundsPx.Right + clockItem.BoundsPx.X) * 0.5f;
                canvas.DrawLine(sepX, y1, sepX, y2, paint);
            }
        }

        if (clockIdx < rightItems.Count - 1)
        {
            PlacedZoneItem next = rightItems[clockIdx + 1];
            if (ContainsCenter(islandBounds, next.BoundsPx) && next.BoundsPx.X - clockItem.BoundsPx.Right >= minGapPx)
            {
                float sepX = (clockItem.BoundsPx.Right + next.BoundsPx.X) * 0.5f;
                canvas.DrawLine(sepX, y1, sepX, y2, paint);
            }
        }
    }

    private static bool TryFindContainingIsland(ZoneLayoutResult layout, RectF itemBounds, out RectF islandBounds)
    {
        if (layout.Islands is { Count: > 0 })
        {
            for (int i = 0; i < layout.Islands.Count; i++)
            {
                RectF candidate = layout.Islands[i].BoundsPx;
                if (ContainsCenter(candidate, itemBounds))
                {
                    islandBounds = candidate;
                    return true;
                }
            }
        }

        if (!layout.PillBoundsPx.IsEmpty)
        {
            islandBounds = layout.PillBoundsPx;
            return true;
        }

        islandBounds = RectF.Empty;
        return false;
    }

    private static bool ContainsCenter(RectF container, RectF item)
    {
        float cx = item.X + (item.Width * 0.5f);
        float cy = item.Y + (item.Height * 0.5f);
        return cx >= container.X && cx <= container.Right && cy >= container.Y && cy <= container.Bottom;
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
