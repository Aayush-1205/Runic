using System.Globalization;
using Runic.Config.Schema;
using Runic.Core.Models;

namespace Runic.Config.Defaults;

/// <summary>
/// Built-in layout presets and backward-compatible LayoutConfig -> PillGroup resolver.
/// </summary>
public static class LayoutPresetCatalog
{
    public static readonly IReadOnlyList<LayoutPreset> BuiltInPresets =
    [
        new(
            Id: "segmented-islands",
            Name: "Segmented Islands",
            ShapeMode: BarShapeMode.SegmentedIslands,
            Left: ["runic.activewindow"],
            Center: ["runic.media"],
            Right: ["runic.volume", "runic.battery", "runic.system", "runic.clipboard", "runic.fileshelf", "runic.clock"],
            LeftGroups:
            [
                new PillGroup("left.main", "Focused App", ["runic.activewindow"], UseSubPills: false),
            ],
            CenterGroups:
            [
                new PillGroup("center.media", "Media", ["runic.media"], UseSubPills: false),
            ],
            RightGroups:
            [
                new PillGroup("right.utils", "Utilities", ["runic.volume", "runic.battery", "runic.system", "runic.clipboard", "runic.fileshelf"], UseSubPills: true),
                new PillGroup("right.clock", "Clock", ["runic.clock"], UseSubPills: false),
            ],
            IsBuiltIn: true),
        new(
            Id: "centered-notch",
            Name: "Centered Notch",
            ShapeMode: BarShapeMode.TopNotch,
            Left: [],
            Center: ["runic.media", "runic.clock"],
            Right: ["runic.volume", "runic.battery", "runic.system"],
            IsBuiltIn: true),
        new(
            Id: "minimal-right",
            Name: "Minimal Right",
            ShapeMode: BarShapeMode.FloatingPill,
            Left: [],
            Center: [],
            Right: ["runic.volume", "runic.battery", "runic.system", "runic.clock"],
            IsBuiltIn: true),
        new(
            Id: "full-width-dock",
            Name: "Full Width Dock",
            ShapeMode: BarShapeMode.DockedBar,
            Left: ["runic.activewindow"],
            Center: ["runic.media"],
            Right: ["runic.clipboard", "runic.fileshelf", "runic.volume", "runic.battery", "runic.system", "runic.clock"],
            RightGroups:
            [
                new PillGroup("right.dock", "Utility Group", ["runic.clipboard", "runic.fileshelf", "runic.volume", "runic.battery", "runic.system"], UseSubPills: true),
                new PillGroup("right.clock", "Clock", ["runic.clock"], UseSubPills: false),
            ],
            IsBuiltIn: true),
    ];

    public static IReadOnlyList<PillGroup> ResolveZoneGroups(LayoutConfig layout, LayoutZone zone)
    {
        ArgumentNullException.ThrowIfNull(layout);

        IReadOnlyList<PillGroupConfig>? configured = layout.LayoutGroups is null
            ? null
            : zone switch
            {
                LayoutZone.Left => layout.LayoutGroups.Left,
                LayoutZone.Center => layout.LayoutGroups.Center,
                _ => layout.LayoutGroups.Right,
            };

        if (configured is { Count: > 0 })
        {
            List<PillGroup> resolved = new(configured.Count);
            for (int i = 0; i < configured.Count; i++)
            {
                PillGroupConfig g = configured[i];
                if (g.ModuleIds.Count > 0)
                {
                    resolved.Add(new PillGroup(
                        string.IsNullOrWhiteSpace(g.Id) ? string.Create(CultureInfo.InvariantCulture, $"group.{i}") : g.Id,
                        string.IsNullOrWhiteSpace(g.Label) ? "Group" : g.Label,
                        g.ModuleIds,
                        g.UseSubPills,
                        g.SubPillTintHex));
                }
            }

            if (resolved.Count > 0)
            {
                return resolved;
            }
        }

        IReadOnlyList<string> flat = zone switch
        {
            LayoutZone.Left => layout.Left,
            LayoutZone.Center => layout.Center,
            _ => layout.Right,
        };

        if (flat.Count == 0)
        {
            return [];
        }

        string zoneKey = zone switch
        {
            LayoutZone.Left => "left.default",
            LayoutZone.Center => "center.default",
            _ => "right.default",
        };
        return [new PillGroup(zoneKey, $"{zone} Zone", flat, UseSubPills: false)];
    }

    public static LayoutConfig ApplyPreset(LayoutConfig current, LayoutPreset preset)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(preset);

        LayoutGroupsConfig? groups = (preset.LeftGroups is { Count: > 0 }
                                   || preset.CenterGroups is { Count: > 0 }
                                   || preset.RightGroups is { Count: > 0 })
            ? new LayoutGroupsConfig
            {
                Left = ToGroupConfigs(preset.LeftGroups),
                Center = ToGroupConfigs(preset.CenterGroups),
                Right = ToGroupConfigs(preset.RightGroups),
            }
            : null;

        return current with
        {
            Left = [.. preset.Left],
            Center = [.. preset.Center],
            Right = [.. preset.Right],
            LayoutGroups = groups,
        };
    }

    private static List<PillGroupConfig> ToGroupConfigs(IReadOnlyList<PillGroup>? groups)
    {
        if (groups is null || groups.Count == 0)
        {
            return [];
        }

        List<PillGroupConfig> result = new(groups.Count);
        for (int i = 0; i < groups.Count; i++)
        {
            PillGroup g = groups[i];
            result.Add(new PillGroupConfig
            {
                Id = g.Id,
                Label = g.Label,
                ModuleIds = [.. g.ModuleIds],
                UseSubPills = g.UseSubPills,
                SubPillTintHex = g.SubPillTintHex,
            });
        }

        return result;
    }
}
