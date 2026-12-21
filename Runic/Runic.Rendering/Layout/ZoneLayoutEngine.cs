using Runic.Core.Models;

namespace Runic.Rendering.Layout;

public readonly record struct ZoneLayoutItem(string Id, LayoutZone Zone, ModuleSize SizeDip);

public readonly record struct PlacedZoneItem(string Id, LayoutZone Zone, RectF BoundsPx);

public sealed record ZoneLayoutResult(
    RectF PillBoundsPx,
    RectI HitRectPx,
    RectI DirtyRectPx,
    float ShadowApronPx,
    IReadOnlyList<PlacedZoneItem> Items);

/// <summary>
/// Pure logical-DIP Left / Center / Right zone layout engine.
/// Converts all computed coordinates to exact physical pixels using the target monitor DPI scale.
/// </summary>
public static class ZoneLayoutEngine
{
    public static ZoneLayoutResult Compute(
        int surfaceWidthPx,
        int surfaceHeightPx,
        float dpiScale,
        BarAnchorMode anchorMode,
        float barHeightDip,
        float horizontalPaddingDip,
        float zoneGapDip,
        float extraWidthDip,
        ReadOnlySpan<ZoneLayoutItem> items)
    {
        float dpi = Math.Max(0.5f, dpiScale);
        int width = Math.Max(1, surfaceWidthPx);
        int height = Math.Max(1, surfaceHeightPx);

        float surfaceWidthDip = width / dpi;
        float pillHeightDip = Math.Max(20f, barHeightDip);
        float padDip = Math.Max(0f, horizontalPaddingDip);
        float gapDip = Math.Max(0f, zoneGapDip);

        float leftWidthDip = MeasureZoneWidth(items, LayoutZone.Left, gapDip);
        float centerWidthDip = MeasureZoneWidth(items, LayoutZone.Center, gapDip);
        float rightWidthDip = MeasureZoneWidth(items, LayoutZone.Right, gapDip);

        int activeZones = (leftWidthDip > 0f ? 1 : 0) + (centerWidthDip > 0f ? 1 : 0) + (rightWidthDip > 0f ? 1 : 0);
        float interZoneGapsDip = Math.Max(0, activeZones - 1) * gapDip;
        float contentWidthDip = leftWidthDip + centerWidthDip + rightWidthDip + interZoneGapsDip + Math.Max(0f, extraWidthDip);

        float pillWidthDip = anchorMode == BarAnchorMode.DockedAppBar
            ? surfaceWidthDip
            : Math.Min(surfaceWidthDip, Math.Max(64f, contentWidthDip + (padDip * 2f)));

        float shadowApronPx = anchorMode == BarAnchorMode.FloatingPill
            ? Math.Clamp(6f * dpi, 2f, 10f)
            : 0f;

        float pillWidthPx = pillWidthDip * dpi;
        float pillHeightPx = Math.Min(height, pillHeightDip * dpi);
        float pillX = anchorMode == BarAnchorMode.DockedAppBar
            ? 0f
            : (width - pillWidthPx) * 0.5f;
        float pillY = anchorMode == BarAnchorMode.DockedAppBar
            ? 0f
            : Math.Max(0f, (height - pillHeightPx - shadowApronPx) * 0.5f);

        RectF pillBoundsPx = new(pillX, pillY, pillWidthPx, pillHeightPx);

        float padPx = padDip * dpi;
        float gapPx = gapDip * dpi;
        float innerLeft = pillBoundsPx.X + padPx;
        float innerRight = pillBoundsPx.Right - padPx;
        float innerWidth = Math.Max(0f, innerRight - innerLeft);

        List<PlacedZoneItem> placed = new(items.Length);

        float leftCursor = innerLeft;
        float leftEnd = innerLeft;
        for (int i = 0; i < items.Length; i++)
        {
            if (items[i].Zone != LayoutZone.Left)
            {
                continue;
            }

            float wPx = items[i].SizeDip.Width * dpi;
            float hPx = Math.Min(pillHeightPx, items[i].SizeDip.Height * dpi);
            float yPx = pillY + ((pillHeightPx - hPx) * 0.5f);
            placed.Add(new PlacedZoneItem(items[i].Id, LayoutZone.Left, new RectF(leftCursor, yPx, wPx, hPx)));
            leftCursor += wPx;
            leftEnd = leftCursor;
            leftCursor += gapPx;
        }

        float rightTotalPx = rightWidthDip * dpi;
        float rightStart = Math.Max(leftEnd + (leftWidthDip > 0f && rightWidthDip > 0f ? gapPx : 0f), innerRight - rightTotalPx);
        float rightCursor = rightStart;
        for (int i = 0; i < items.Length; i++)
        {
            if (items[i].Zone != LayoutZone.Right)
            {
                continue;
            }

            float wPx = items[i].SizeDip.Width * dpi;
            float hPx = Math.Min(pillHeightPx, items[i].SizeDip.Height * dpi);
            float yPx = pillY + ((pillHeightPx - hPx) * 0.5f);
            placed.Add(new PlacedZoneItem(items[i].Id, LayoutZone.Right, new RectF(rightCursor, yPx, wPx, hPx)));
            rightCursor += wPx + gapPx;
        }

        float centerTotalPx = centerWidthDip * dpi;
        float minCenterX = leftWidthDip > 0f ? leftEnd + gapPx : innerLeft;
        float maxCenterRight = rightWidthDip > 0f ? rightStart - gapPx : innerRight;
        float idealCenterX = pillX + ((pillWidthPx - centerTotalPx) * 0.5f);
        float clampedCenterX = Math.Clamp(
            idealCenterX,
            minCenterX,
            Math.Max(minCenterX, Math.Min(innerLeft + innerWidth, maxCenterRight) - centerTotalPx));

        float centerCursor = clampedCenterX;
        for (int i = 0; i < items.Length; i++)
        {
            if (items[i].Zone != LayoutZone.Center)
            {
                continue;
            }

            float wPx = items[i].SizeDip.Width * dpi;
            float hPx = Math.Min(pillHeightPx, items[i].SizeDip.Height * dpi);
            float yPx = pillY + ((pillHeightPx - hPx) * 0.5f);
            placed.Add(new PlacedZoneItem(items[i].Id, LayoutZone.Center, new RectF(centerCursor, yPx, wPx, hPx)));
            centerCursor += wPx + gapPx;
        }

        RectI surfaceRect = new(0, 0, width, height);
        RectI hitRectPx = new RectI(
            (int)MathF.Floor(pillBoundsPx.X),
            (int)MathF.Floor(pillBoundsPx.Y),
            (int)MathF.Ceiling(pillBoundsPx.Width),
            (int)MathF.Ceiling(pillBoundsPx.Height)).Intersect(surfaceRect);

        int shadowPad = (int)MathF.Ceiling(shadowApronPx + (2f * dpi));
        RectI dirtyRectPx = new RectI(
            hitRectPx.X - shadowPad,
            hitRectPx.Y - shadowPad,
            hitRectPx.Width + (shadowPad * 2),
            hitRectPx.Height + (shadowPad * 2)).Intersect(surfaceRect);

        return new ZoneLayoutResult(pillBoundsPx, hitRectPx, dirtyRectPx, shadowApronPx, placed);
    }

    private static float MeasureZoneWidth(ReadOnlySpan<ZoneLayoutItem> items, LayoutZone zone, float gapDip)
    {
        float total = 0f;
        int count = 0;

        for (int i = 0; i < items.Length; i++)
        {
            if (items[i].Zone != zone || items[i].SizeDip.Width <= 0f)
            {
                continue;
            }

            total += items[i].SizeDip.Width;
            count++;
        }

        if (count > 1)
        {
            total += gapDip * (count - 1);
        }

        return total;
    }
}
