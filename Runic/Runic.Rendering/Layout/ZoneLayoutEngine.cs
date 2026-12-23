using Runic.Core.Models;

namespace Runic.Rendering.Layout;

public readonly record struct ZoneLayoutItem(string Id, LayoutZone Zone, ModuleSize SizeDip);

public readonly record struct PlacedZoneItem(string Id, LayoutZone Zone, RectF BoundsPx);

public readonly record struct IslandLayout(string Id, LayoutZone Zone, RectF BoundsPx, RectI HitRectPx);

public readonly record struct PlacedSubPill(string GroupId, RectF BoundsPx, string? TintOverrideHex);

public sealed record ZoneLayoutResult(
    RectF PillBoundsPx,
    RectI HitRectPx,
    RectI DirtyRectPx,
    float ShadowApronPx,
    IReadOnlyList<PlacedZoneItem> Items,
    IReadOnlyList<IslandLayout>? Islands = null,
    IReadOnlyList<PlacedSubPill>? SubPills = null,
    IReadOnlyList<RectI>? HitRectsPx = null)
{
    public IReadOnlyList<RectI> EffectiveHitRects =>
        HitRectsPx is { Count: > 0 } ? HitRectsPx : (HitRectPx.IsEmpty ? [] : [HitRectPx]);
}

/// <summary>
/// Pure logical-DIP Left / Center / Right zone layout engine supporting FloatingPill,
/// TopNotch (with outer shoulder ear padding), DockedBar, and SegmentedIslands with
/// nested PillGroup sub-pill geometry and exact per-island click-through hit rects.
/// </summary>
public static class ZoneLayoutEngine
{
    public const float MinBaselineItemGapDip = 5f;
    private const float SubPillPadXDip = 2f;
    private const float MinSubPillClearanceDip = 4f;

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
        BarShapeMode shapeMode = anchorMode == BarAnchorMode.DockedAppBar
            ? BarShapeMode.DockedBar
            : BarShapeMode.FloatingPill;
        return ComputeMultiIsland(
            surfaceWidthPx,
            surfaceHeightPx,
            dpiScale,
            shapeMode,
            barHeightDip,
            horizontalPaddingDip,
            zoneGapDip,
            islandGapDip: 12f,
            extraWidthDip,
            items,
            leftGroups: null,
            centerGroups: null,
            rightGroups: null);
    }

    public static ZoneLayoutResult ComputeMultiIsland(
        int surfaceWidthPx,
        int surfaceHeightPx,
        float dpiScale,
        BarShapeMode shapeMode,
        float barHeightDip,
        float horizontalPaddingDip,
        float zoneGapDip,
        float islandGapDip,
        float extraWidthDip,
        ReadOnlySpan<ZoneLayoutItem> items,
        IReadOnlyList<PillGroup>? leftGroups,
        IReadOnlyList<PillGroup>? centerGroups,
        IReadOnlyList<PillGroup>? rightGroups,
        float topOffsetPx = -1f,
        float itemGapDip = -1f)
    {
        float dpi = Math.Max(0.5f, dpiScale);
        int width = Math.Max(1, surfaceWidthPx);
        int height = Math.Max(1, surfaceHeightPx);
        RectI surfaceRect = new(0, 0, width, height);

        float pillHeightDip = Math.Max(20f, barHeightDip);
        float pillHeightPx = Math.Min(height, pillHeightDip * dpi);
        float shadowApronPx = shapeMode is BarShapeMode.FloatingPill or BarShapeMode.SegmentedIslands
            ? Math.Clamp(6f * dpi, 2f, 10f)
            : 0f;

        float rawItemGapDip = itemGapDip >= 0f ? Math.Max(0f, itemGapDip) : Math.Max(0f, zoneGapDip);
        float effectiveItemGapDip = MinBaselineItemGapDip + rawItemGapDip;

        if (shapeMode == BarShapeMode.SegmentedIslands)
        {
            return ComputeSegmentedIslands(
                width,
                height,
                surfaceRect,
                dpi,
                pillHeightPx,
                Math.Max(10f, horizontalPaddingDip),
                effectiveItemGapDip,
                Math.Max(4f, islandGapDip),
                shadowApronPx,
                items,
                leftGroups,
                centerGroups,
                rightGroups,
                topOffsetPx);
        }

        float surfaceWidthDip = width / dpi;
        float padDip = Math.Max(0f, horizontalPaddingDip);
        float gapDip = Math.Max(0f, zoneGapDip);
        float notchEarDip = shapeMode == BarShapeMode.TopNotch ? 12f : 0f;

        float leftWidthDip = MeasureZoneWidth(items, LayoutZone.Left, effectiveItemGapDip);
        float centerWidthDip = MeasureZoneWidth(items, LayoutZone.Center, effectiveItemGapDip);
        float rightWidthDip = MeasureZoneWidth(items, LayoutZone.Right, effectiveItemGapDip);

        int activeZones = (leftWidthDip > 0f ? 1 : 0) + (centerWidthDip > 0f ? 1 : 0) + (rightWidthDip > 0f ? 1 : 0);
        float interZoneGapsDip = Math.Max(0, activeZones - 1) * gapDip;
        float contentWidthDip = leftWidthDip + centerWidthDip + rightWidthDip + interZoneGapsDip + Math.Max(0f, extraWidthDip);

        float pillWidthDip = shapeMode == BarShapeMode.DockedBar
            ? surfaceWidthDip
            : Math.Min(surfaceWidthDip, Math.Max(64f, contentWidthDip + (padDip * 2f) + (notchEarDip * 2f)));

        float pillWidthPx = pillWidthDip * dpi;
        float pillX = shapeMode == BarShapeMode.DockedBar
            ? 0f
            : (width - pillWidthPx) * 0.5f;
        float pillY = shapeMode is BarShapeMode.DockedBar or BarShapeMode.TopNotch
            ? 0f
            : topOffsetPx >= 0f
                ? Math.Clamp(topOffsetPx, 0f, Math.Max(0f, height - pillHeightPx))
                : Math.Max(0f, (height - pillHeightPx - shadowApronPx) * 0.5f);

        RectF pillBoundsPx = new(pillX, pillY, pillWidthPx, pillHeightPx);

        float padPx = (padDip + notchEarDip) * dpi;
        float gapPx = gapDip * dpi;
        float itemGapPx = effectiveItemGapDip * dpi;
        float innerLeft = pillBoundsPx.X + padPx;
        float innerRight = pillBoundsPx.Right - padPx;
        float innerWidth = Math.Max(0f, innerRight - innerLeft);

        List<PlacedZoneItem> placed = new(items.Length);

        float leftCursor = innerLeft;
        float leftEnd = innerLeft;
        for (int i = 0; i < items.Length; i++)
        {
            if (items[i].Zone != LayoutZone.Left || items[i].SizeDip.Width <= 0f)
            {
                continue;
            }

            float wPx = items[i].SizeDip.Width * dpi;
            float hPx = Math.Min(pillHeightPx, items[i].SizeDip.Height * dpi);
            float yPx = pillY + ((pillHeightPx - hPx) * 0.5f);
            placed.Add(new PlacedZoneItem(items[i].Id, LayoutZone.Left, new RectF(leftCursor, yPx, wPx, hPx)));
            leftCursor += wPx;
            leftEnd = leftCursor;
            leftCursor += itemGapPx;
        }

        float rightTotalPx = rightWidthDip * dpi;
        float rightStart = Math.Max(leftEnd + (leftWidthDip > 0f && rightWidthDip > 0f ? gapPx : 0f), innerRight - rightTotalPx);
        float rightCursor = rightStart;
        for (int i = 0; i < items.Length; i++)
        {
            if (items[i].Zone != LayoutZone.Right || items[i].SizeDip.Width <= 0f)
            {
                continue;
            }

            float wPx = items[i].SizeDip.Width * dpi;
            float hPx = Math.Min(pillHeightPx, items[i].SizeDip.Height * dpi);
            float yPx = pillY + ((pillHeightPx - hPx) * 0.5f);
            placed.Add(new PlacedZoneItem(items[i].Id, LayoutZone.Right, new RectF(rightCursor, yPx, wPx, hPx)));
            rightCursor += wPx + itemGapPx;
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
            if (items[i].Zone != LayoutZone.Center || items[i].SizeDip.Width <= 0f)
            {
                continue;
            }

            float wPx = items[i].SizeDip.Width * dpi;
            float hPx = Math.Min(pillHeightPx, items[i].SizeDip.Height * dpi);
            float yPx = pillY + ((pillHeightPx - hPx) * 0.5f);
            placed.Add(new PlacedZoneItem(items[i].Id, LayoutZone.Center, new RectF(centerCursor, yPx, wPx, hPx)));
            centerCursor += wPx + itemGapPx;
        }

        List<PlacedSubPill> subPills = [];
        BuildSubPillsForZone(placed, leftGroups, dpi, pillY, pillHeightPx, subPills);
        BuildSubPillsForZone(placed, centerGroups, dpi, pillY, pillHeightPx, subPills);
        BuildSubPillsForZone(placed, rightGroups, dpi, pillY, pillHeightPx, subPills);

        RectI hitRectPx = ToRectI(pillBoundsPx).Intersect(surfaceRect);
        IslandLayout singleIsland = new("bar.main", LayoutZone.Center, pillBoundsPx, hitRectPx);

        int shadowPad = (int)MathF.Ceiling(shadowApronPx + (2f * dpi));
        RectI dirtyRectPx = ExpandRect(hitRectPx, shadowPad).Intersect(surfaceRect);

        return new ZoneLayoutResult(
            pillBoundsPx,
            hitRectPx,
            dirtyRectPx,
            shadowApronPx,
            placed,
            [singleIsland],
            subPills,
            hitRectPx.IsEmpty ? [] : [hitRectPx]);
    }

    private static ZoneLayoutResult ComputeSegmentedIslands(
        int width,
        int height,
        RectI surfaceRect,
        float dpi,
        float pillHeightPx,
        float padDip,
        float zoneGapDip,
        float islandGapDip,
        float shadowApronPx,
        ReadOnlySpan<ZoneLayoutItem> items,
        IReadOnlyList<PillGroup>? leftGroups,
        IReadOnlyList<PillGroup>? centerGroups,
        IReadOnlyList<PillGroup>? rightGroups,
        float topOffsetPx = -1f)
    {
        float padPx = padDip * dpi;
        float gapPx = zoneGapDip * dpi;
        float islandGapPx = islandGapDip * dpi;
        float marginPx = Math.Max(4f * dpi, 4f);
        float pillY = topOffsetPx >= 0f
            ? Math.Clamp(topOffsetPx, 0f, Math.Max(0f, height - pillHeightPx))
            : Math.Max(0f, (height - pillHeightPx - shadowApronPx) * 0.5f);

        List<PlacedZoneItem> placed = new(items.Length);
        List<IslandLayout> islands = [];
        List<PlacedSubPill> subPills = [];
        List<RectI> hitRects = [];

        List<ResolvedIslandSpec> leftSpecs = ResolveZoneIslandSpecs(items, LayoutZone.Left, leftGroups, "left");
        List<ResolvedIslandSpec> centerSpecs = ResolveZoneIslandSpecs(items, LayoutZone.Center, centerGroups, "center");
        List<ResolvedIslandSpec> rightSpecs = ResolveZoneIslandSpecs(items, LayoutZone.Right, rightGroups, "right");

        float leftCursor = marginPx;
        for (int i = 0; i < leftSpecs.Count; i++)
        {
            IslandLayout isl = PlaceIsland(leftSpecs[i], leftCursor, pillY, pillHeightPx, padPx, gapPx, dpi, surfaceRect, placed, subPills);
            islands.Add(isl);
            if (!isl.HitRectPx.IsEmpty)
            {
                hitRects.Add(isl.HitRectPx);
            }

            leftCursor = isl.BoundsPx.Right + islandGapPx;
        }

        float rightTotalWidth = MeasureIslandSpecsWidth(rightSpecs, padPx, gapPx, islandGapPx, dpi);
        float rightCursor = Math.Max(leftCursor, width - marginPx - rightTotalWidth);
        for (int i = 0; i < rightSpecs.Count; i++)
        {
            IslandLayout isl = PlaceIsland(rightSpecs[i], rightCursor, pillY, pillHeightPx, padPx, gapPx, dpi, surfaceRect, placed, subPills);
            islands.Add(isl);
            if (!isl.HitRectPx.IsEmpty)
            {
                hitRects.Add(isl.HitRectPx);
            }

            rightCursor = isl.BoundsPx.Right + islandGapPx;
        }

        float centerTotalWidth = MeasureIslandSpecsWidth(centerSpecs, padPx, gapPx, islandGapPx, dpi);
        if (centerSpecs.Count > 0)
        {
            float minCenterX = leftSpecs.Count > 0 ? leftCursor : marginPx;
            float maxCenterRight = rightSpecs.Count > 0
                ? width - marginPx - rightTotalWidth - islandGapPx
                : width - marginPx;
            float idealCenterX = (width - centerTotalWidth) * 0.5f;
            float centerCursor = Math.Clamp(idealCenterX, minCenterX, Math.Max(minCenterX, maxCenterRight - centerTotalWidth));

            for (int i = 0; i < centerSpecs.Count; i++)
            {
                IslandLayout isl = PlaceIsland(centerSpecs[i], centerCursor, pillY, pillHeightPx, padPx, gapPx, dpi, surfaceRect, placed, subPills);
                islands.Add(isl);
                if (!isl.HitRectPx.IsEmpty)
                {
                    hitRects.Add(isl.HitRectPx);
                }

                centerCursor = isl.BoundsPx.Right + islandGapPx;
            }
        }

        RectI unionHit = RectI.Empty;
        for (int i = 0; i < hitRects.Count; i++)
        {
            unionHit = unionHit.Union(hitRects[i]);
        }

        RectF unionBounds = unionHit.IsEmpty
            ? RectF.Empty
            : new RectF(unionHit.X, unionHit.Y, unionHit.Width, unionHit.Height);

        int shadowPad = (int)MathF.Ceiling(shadowApronPx + (2f * dpi));
        RectI dirtyRectPx = unionHit.IsEmpty
            ? RectI.Empty
            : ExpandRect(unionHit, shadowPad).Intersect(surfaceRect);

        return new ZoneLayoutResult(
            unionBounds,
            unionHit,
            dirtyRectPx,
            shadowApronPx,
            placed,
            islands,
            subPills,
            hitRects);
    }

    private sealed record ResolvedIslandSpec(
        string Id,
        LayoutZone Zone,
        List<ZoneLayoutItem> Items,
        bool UseSubPills,
        string? SubPillTintHex);

    private static List<ResolvedIslandSpec> ResolveZoneIslandSpecs(
        ReadOnlySpan<ZoneLayoutItem> items,
        LayoutZone zone,
        IReadOnlyList<PillGroup>? groups,
        string zonePrefix)
    {
        List<ZoneLayoutItem> zoneItems = [];
        for (int i = 0; i < items.Length; i++)
        {
            if (items[i].Zone == zone && items[i].SizeDip.Width > 0f)
            {
                zoneItems.Add(items[i]);
            }
        }

        if (zoneItems.Count == 0)
        {
            return [];
        }

        if (groups is null || groups.Count == 0)
        {
            return [new ResolvedIslandSpec($"{zonePrefix}.island", zone, zoneItems, UseSubPills: false, SubPillTintHex: null)];
        }

        List<ResolvedIslandSpec> specs = [];
        HashSet<string> assigned = new(StringComparer.OrdinalIgnoreCase);

        for (int g = 0; g < groups.Count; g++)
        {
            PillGroup grp = groups[g];
            List<ZoneLayoutItem> matched = [];
            for (int m = 0; m < grp.ModuleIds.Count; m++)
            {
                string id = grp.ModuleIds[m];
                for (int i = 0; i < zoneItems.Count; i++)
                {
                    if (string.Equals(zoneItems[i].Id, id, StringComparison.OrdinalIgnoreCase) && assigned.Add(id))
                    {
                        matched.Add(zoneItems[i]);
                        break;
                    }
                }
            }

            if (matched.Count > 0)
            {
                specs.Add(new ResolvedIslandSpec(grp.Id, zone, matched, grp.UseSubPills, grp.SubPillTintHex));
            }
        }

        List<ZoneLayoutItem> leftovers = [];
        for (int i = 0; i < zoneItems.Count; i++)
        {
            if (!assigned.Contains(zoneItems[i].Id))
            {
                leftovers.Add(zoneItems[i]);
            }
        }

        if (leftovers.Count > 0)
        {
            specs.Add(new ResolvedIslandSpec($"{zonePrefix}.extra", zone, leftovers, UseSubPills: false, SubPillTintHex: null));
        }

        return specs;
    }

    private static float MeasureIslandSpecsWidth(
        List<ResolvedIslandSpec> specs,
        float padPx,
        float gapPx,
        float islandGapPx,
        float dpi)
    {
        if (specs.Count == 0)
        {
            return 0f;
        }

        float total = 0f;
        for (int i = 0; i < specs.Count; i++)
        {
            total += MeasureIslandWidthPx(specs[i].Items, padPx, gapPx, dpi, specs[i].UseSubPills);
            if (i < specs.Count - 1)
            {
                total += islandGapPx;
            }
        }

        return total;
    }

    private static float ResolveEffectiveIslandGapPx(float gapPx, float dpi, bool useSubPills) =>
        useSubPills
            ? Math.Max(gapPx, ((SubPillPadXDip * 2f) + MinSubPillClearanceDip) * dpi)
            : gapPx;

    private static float MeasureIslandWidthPx(List<ZoneLayoutItem> items, float padPx, float gapPx, float dpi, bool useSubPills)
    {
        float effectiveGapPx = ResolveEffectiveIslandGapPx(gapPx, dpi, useSubPills);
        float content = 0f;
        for (int i = 0; i < items.Count; i++)
        {
            content += items[i].SizeDip.Width * dpi;
            if (i < items.Count - 1)
            {
                content += effectiveGapPx;
            }
        }

        return Math.Max(36f * dpi, content + (padPx * 2f));
    }

    private static IslandLayout PlaceIsland(
        ResolvedIslandSpec spec,
        float x,
        float y,
        float heightPx,
        float padPx,
        float gapPx,
        float dpi,
        RectI surfaceRect,
        List<PlacedZoneItem> placed,
        List<PlacedSubPill> subPills)
    {
        float effectiveGapPx = ResolveEffectiveIslandGapPx(gapPx, dpi, spec.UseSubPills);
        float widthPx = MeasureIslandWidthPx(spec.Items, padPx, gapPx, dpi, spec.UseSubPills);
        RectF bounds = new(x, y, widthPx, heightPx);
        float cursor = x + padPx;
        float subPadX = SubPillPadXDip * dpi;
        float subPadY = Math.Min(4f * dpi, Math.Max(0f, heightPx * 0.16f));

        for (int i = 0; i < spec.Items.Count; i++)
        {
            ZoneLayoutItem item = spec.Items[i];
            float wPx = item.SizeDip.Width * dpi;
            float hPx = Math.Min(heightPx, item.SizeDip.Height * dpi);
            float iy = y + ((heightPx - hPx) * 0.5f);
            RectF itemRect = new(cursor, iy, wPx, hPx);
            placed.Add(new PlacedZoneItem(item.Id, spec.Zone, itemRect));

            if (spec.UseSubPills)
            {
                RectF subRect = new(
                    itemRect.X - subPadX,
                    y + subPadY,
                    itemRect.Width + (subPadX * 2f),
                    Math.Max(8f, heightPx - (subPadY * 2f)));
                subPills.Add(new PlacedSubPill(spec.Id, subRect, spec.SubPillTintHex));
            }

            cursor += wPx + effectiveGapPx;
        }

        RectI hit = ToRectI(bounds).Intersect(surfaceRect);
        return new IslandLayout(spec.Id, spec.Zone, bounds, hit);
    }

    private static void BuildSubPillsForZone(
        List<PlacedZoneItem> placed,
        IReadOnlyList<PillGroup>? groups,
        float dpi,
        float pillY,
        float pillHeightPx,
        List<PlacedSubPill> subPills)
    {
        if (groups is null || groups.Count == 0)
        {
            return;
        }

        float subPadX = SubPillPadXDip * dpi;
        float subPadY = 4f * dpi;
        float minInsetY = Math.Min(3f * dpi, pillHeightPx * 0.12f);
        float minTop = pillY + minInsetY;
        float maxBottom = pillY + pillHeightPx - minInsetY;

        for (int g = 0; g < groups.Count; g++)
        {
            PillGroup grp = groups[g];
            if (!grp.UseSubPills)
            {
                continue;
            }

            for (int m = 0; m < grp.ModuleIds.Count; m++)
            {
                string id = grp.ModuleIds[m];
                for (int i = 0; i < placed.Count; i++)
                {
                    if (string.Equals(placed[i].Id, id, StringComparison.OrdinalIgnoreCase))
                    {
                        RectF r = placed[i].BoundsPx;
                        float padY = Math.Min(subPadY, Math.Max(0f, (pillHeightPx - r.Height) * 0.5f));
                        float top = Math.Max(minTop, r.Y - padY);
                        float bottom = Math.Min(maxBottom, r.Bottom + padY);
                        float h = Math.Max(1f, bottom - top);
                        subPills.Add(new PlacedSubPill(grp.Id, new RectF(r.X - subPadX, top, r.Width + (subPadX * 2f), h), grp.SubPillTintHex));
                    }
                }
            }
        }
    }

    private static RectI ToRectI(RectF r) =>
        new(
            (int)MathF.Floor(r.X),
            (int)MathF.Floor(r.Y),
            (int)MathF.Ceiling(r.Width),
            (int)MathF.Ceiling(r.Height));

    private static RectI ExpandRect(RectI r, int pad) =>
        new(r.X - pad, r.Y - pad, r.Width + (pad * 2), r.Height + (pad * 2));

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
