using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Runic.App.Diagnostics;
using Runic.Config.Defaults;
using Runic.Config.Schema;
using Runic.Core.Models;
using Runic.Core.Plugins;
using Runic.Rendering.Painting;

namespace Runic.App.Customizer;

public sealed partial class CustomizerWindow
{
    // ------------------------------------------------------------------
    // Tab 1: Overview
    // ------------------------------------------------------------------
    private void RebuildOverviewTab()
    {
        TabOverview.Children.Clear();
        RunicConfig d = _vm.Draft;
        ThemeDefinition activeTheme = ThemeCatalog.GetById(d.Appearance.ThemePresetId);

        TabOverview.Children.Add(BuildPageHeader(
            "Overview",
            "Live status snapshot of your Runic bar configuration and quick studio shortcuts."));

        // 4 Summary Cards (2x2 grid) — single source of truth via GetEffectiveShapeMode
        BarShapeMode effectiveShape = CustomizerViewModel.GetEffectiveShapeMode(d);
        Border c1 = BuildStatCard("Active Shape", CustomizerViewModel.GetShapeDisplayName(effectiveShape), string.Create(CultureInfo.InvariantCulture, $"Height {d.General.BarHeightDip:0} dp · {d.General.MonitorTarget}"), CustomizerIcons.Layout);
        Border c2 = BuildStatCard("Active Theme", activeTheme.Name, string.Create(CultureInfo.InvariantCulture, $"{d.Appearance.BackdropMode} · {(int)Math.Round(d.Appearance.SurfaceOpacity * 100)}% opacity"), CustomizerIcons.Palette);
        Border c3 = BuildStatCard("Enabled Runes", string.Create(CultureInfo.InvariantCulture, $"{d.Modules.Enabled.Count}"), string.Create(CultureInfo.InvariantCulture, $"L:{d.Layout.Left.Count} · C:{d.Layout.Center.Count} · R:{d.Layout.Right.Count}"), CustomizerIcons.Modules);
        Border c4 = BuildStatCard("Idle Footprint", "0 FPS", d.General.AlwaysOnTop ? "Always on top overlay" : "Standard z-order", CustomizerIcons.Cpu, valueBrushKey: "MossGlowBrush");

        TabOverview.Children.Add(BuildTwoColGrid(c1, c2, 12));
        TabOverview.Children.Add(BuildTwoColGrid(c3, c4, 12));

        // Quick Jump Actions Card
        Border quickCard = BuildCard(out StackPanel quickBody);
        quickBody.Children.Add(BuildCardHeading("Quick Actions"));
        WrapPanel actions = new();
        actions.Children.Add(BuildQuickJumpButton("Customize Bar & Layout", "Layout", CustomizerIcons.Layout));
        actions.Children.Add(BuildQuickJumpButton("Browse Modules", "Modules", CustomizerIcons.Modules));
        actions.Children.Add(BuildQuickJumpButton("Themes & Glass", "Themes", CustomizerIcons.Palette));
        actions.Children.Add(BuildQuickJumpButton("Behavior & OLED", "Behavior", CustomizerIcons.Behavior));
        actions.Children.Add(BuildQuickJumpButton("Motion & Springs", "Motion", CustomizerIcons.Motion));
        actions.Children.Add(BuildQuickJumpButton("Hotkeys & Advanced", "Advanced", CustomizerIcons.Advanced));
        quickBody.Children.Add(actions);
        TabOverview.Children.Add(quickCard);

        // Staged Changes Reminder (no competing primary CTA — Apply to Bar lives solely in the locked footer)
        IReadOnlyList<StagedChangeItem> staged = _vm.GetStagedChanges();
        if (staged.Count > 0)
        {
            Border stagedCard = BuildCard(out StackPanel stagedBody);
            stagedCard.BorderBrush = (Brush)FindResource("AccentBorderBrush");
            stagedBody.Children.Add(BuildCardHeading(string.Create(CultureInfo.InvariantCulture, $"{staged.Count} Pending Draft Change(s)")));
            stagedBody.Children.Add(new TextBlock
            {
                Text = "Changes remain staged until you commit with Apply to Bar in the footer bar below.",
                FontSize = 12,
                Foreground = (Brush)FindResource("TextSecondaryBrush"),
                Margin = new Thickness(0, 0, 0, 10),
            });
            StackPanel btnRow = new() { Orientation = Orientation.Horizontal };
            Button reviewBtn = new() { Style = (Style)FindResource("AmberOutlineButtonStyle"), Content = "Review / Deselect", Margin = new Thickness(0, 0, 8, 0) };
            reviewBtn.Click += OnReviewToggleClick;
            Button discardBtn = new() { Style = (Style)FindResource("GhostButtonStyle"), Content = "Discard" };
            discardBtn.Click += OnDiscardAllClick;
            btnRow.Children.Add(reviewBtn);
            btnRow.Children.Add(discardBtn);
            stagedBody.Children.Add(btnRow);
            TabOverview.Children.Add(stagedCard);
        }
    }

    private Border BuildStatCard(string title, string value, string meta, Geometry icon, string valueBrushKey = "TextPrimaryBrush")
    {
        Border card = BuildCard(out StackPanel body, marginBottom: 0);
        DockPanel top = new() { Margin = new Thickness(0, 0, 0, 6) };
        FrameworkElement iconEl = CustomizerIcons.Create(icon, 15, (Brush)FindResource("AccentBrush"), 1.7);
        DockPanel.SetDock(iconEl, Dock.Right);
        top.Children.Add(iconEl);
        top.Children.Add(new TextBlock
        {
            Text = title.ToUpperInvariant(),
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextSecondaryBrush"),
        });
        body.Children.Add(top);
        body.Children.Add(new TextBlock
        {
            Text = value,
            FontSize = 21,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource(valueBrushKey),
        });
        body.Children.Add(new TextBlock
        {
            Text = meta,
            FontSize = 11,
            Foreground = (Brush)FindResource("TextMutedBrush"),
            Margin = new Thickness(0, 3, 0, 0),
        });
        return card;
    }

    private Button BuildQuickJumpButton(string label, string targetTab, Geometry icon)
    {
        Button btn = new()
        {
            Style = (Style)FindResource("GhostButtonStyle"),
            Margin = new Thickness(0, 0, 8, 8),
            Padding = new Thickness(12, 8, 12, 8),
        };
        StackPanel row = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        FrameworkElement ico = CustomizerIcons.Create(icon, 14, (Brush)FindResource("AccentBrush"), 1.7);
        ico.Margin = new Thickness(0, 0, 7, 0);
        row.Children.Add(ico);
        row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        btn.Content = row;
        btn.Click += (_, _) => JumpToTab(targetTab);
        return btn;
    }

    // ------------------------------------------------------------------
    // Tab 2: Bar & Layout
    // ------------------------------------------------------------------
    private void RebuildLayoutTab()
    {
        TabLayout.Children.Clear();
        RunicConfig d = _vm.Draft;
        BarShapeMode shape = CustomizerViewModel.GetEffectiveShapeMode(d);

        TabLayout.Children.Add(BuildPageHeader(
            "Bar & Layout",
            "Choose a shape mode, organize Runes across zones with drag-and-drop, and tune mode-specific geometry."));

        // 4 Visual BarShapeMode Cards
        Border shapeCard = BuildCard(out StackPanel shapeBody);
        shapeBody.Children.Add(BuildCardHeading("Bar Shape Mode"));
        Grid shapeGrid = new();
        for (int i = 0; i < 4; i++)
        {
            shapeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            if (i < 3)
            {
                shapeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            }
        }

        (BarShapeMode Mode, string Title, string Subtitle)[] modes =
        [
            (BarShapeMode.FloatingPill, "Floating Pill", "Centered glass capsule"),
            (BarShapeMode.TopNotch, "Top Notch", "Flush bezel ears"),
            (BarShapeMode.DockedBar, "Docked Bar", "Full-width edge bar"),
            (BarShapeMode.SegmentedIslands, "Segmented Islands", "Click-through gaps"),
        ];

        for (int i = 0; i < modes.Length; i++)
        {
            (BarShapeMode mode, string title, string subtitle) = modes[i];
            bool selected = shape == mode;
            Border tile = new()
            {
                CornerRadius = new CornerRadius(10),
                Background = selected ? (Brush)FindResource("AccentSoftBrush") : (Brush)FindResource("InputBgBrush"),
                BorderBrush = selected ? (Brush)FindResource("AccentBrush") : (Brush)FindResource("BorderBrushSubtle"),
                BorderThickness = new Thickness(selected ? 1.5 : 1),
                Padding = new Thickness(12, 10, 12, 10),
                Cursor = Cursors.Hand,
            };
            StackPanel tp = new();
            tp.Children.Add(BuildShapeMiniGraphic(mode, selected));
            tp.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("TextPrimaryBrush"),
                Margin = new Thickness(0, 8, 0, 1),
            });
            tp.Children.Add(new TextBlock
            {
                Text = subtitle,
                FontSize = 10.5,
                Foreground = (Brush)FindResource("TextMutedBrush"),
            });
            tile.Child = tp;
            tile.MouseLeftButtonDown += (_, _) =>
            {
                _vm.UpdateDraft(cfg => cfg with
                {
                    General = cfg.General with
                    {
                        ShapeMode = mode,
                    },
                });
                RebuildLayoutTab();
            };
            Grid.SetColumn(tile, i * 2);
            shapeGrid.Children.Add(tile);
        }

        shapeBody.Children.Add(shapeGrid);
        TabLayout.Children.Add(shapeCard);

        // Mode-Aware Horizontal Drag-and-Drop Canvas (matches finalized HTML preview)
        Border canvasCard = BuildCard(out StackPanel canvasBody);
        canvasBody.Children.Add(BuildCardHeading($"Interactive Layout Canvas · {CustomizerViewModel.GetShapeDisplayName(shape)}"));

        if (shape == BarShapeMode.SegmentedIslands)
        {
            double gap = Math.Clamp(d.General.IslandGapDip, 6, 22);
            Grid islandsGrid = new();
            islandsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            islandsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(gap) });
            islandsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });
            islandsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(gap) });
            islandsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            islandsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(gap) });
            islandsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(132) });

            (string Label, LayoutZone Zone, IReadOnlyList<string> Ids)[] zones =
            [
                ("LEFT ISLAND", LayoutZone.Left, _vm.GetZoneIds(LayoutZone.Left)),
                ("CENTER ISLAND", LayoutZone.Center, _vm.GetZoneIds(LayoutZone.Center)),
                ("RIGHT ISLAND", LayoutZone.Right, _vm.GetZoneIds(LayoutZone.Right)),
            ];

            for (int z = 0; z < zones.Length; z++)
            {
                Border islandBox = BuildHorizontalIslandSurface(zones[z].Label, zones[z].Zone, zones[z].Ids, shape);
                Grid.SetColumn(islandBox, z * 2);
                islandsGrid.Children.Add(islandBox);
            }

            // Inline "+ New island" drop card aligned cleanly beside the horizontal islands
            Border newIslandDrop = new()
            {
                MinHeight = 84,
                CornerRadius = new CornerRadius(14),
                Background = (Brush)FindResource("CardHoverBgBrush"),
                BorderBrush = (Brush)FindResource("BorderTopLitBrush"),
                BorderThickness = new Thickness(1),
                AllowDrop = true,
                Tag = "NewIsland",
            };
            Grid newIslandRoot = new();
            Border newIslandGlow = CreateDropGlowOverlay(new CornerRadius(13));
            StackPanel dropLabel = new()
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 8, 10, 8),
            };
            FrameworkElement plusIco = CustomizerIcons.Create(CustomizerIcons.Plus, 13, (Brush)FindResource("AccentBrush"), 1.8);
            plusIco.Margin = new Thickness(0, 0, 6, 0);
            dropLabel.Children.Add(plusIco);
            dropLabel.Children.Add(new TextBlock
            {
                Text = "New island",
                FontSize = 11.5,
                FontWeight = FontWeights.Medium,
                Foreground = (Brush)FindResource("TextSecondaryBrush"),
            });
            newIslandRoot.Children.Add(newIslandGlow);
            newIslandRoot.Children.Add(dropLabel);
            newIslandDrop.Child = newIslandRoot;

            AttachZoneDropHighlight(newIslandDrop, newIslandGlow);
            newIslandDrop.DragOver += OnZoneDragOver;
            newIslandDrop.Drop += OnNewIslandDrop;
            Grid.SetColumn(newIslandDrop, 6);
            islandsGrid.Children.Add(newIslandDrop);

            canvasBody.Children.Add(islandsGrid);
        }
        else
        {
            CornerRadius stripRadius = shape switch
            {
                BarShapeMode.FloatingPill => new CornerRadius(24),
                BarShapeMode.TopNotch => new CornerRadius(0, 0, 18, 18),
                _ => new CornerRadius(8),
            };

            Border stripShell = new()
            {
                CornerRadius = stripRadius,
                Background = (Brush)FindResource("InputBgBrush"),
                BorderBrush = (Brush)FindResource("AccentBrush"),
                BorderThickness = shape == BarShapeMode.TopNotch ? new Thickness(1, 2, 1, 1) : new Thickness(1),
                Padding = new Thickness(shape == BarShapeMode.FloatingPill ? 12 : 6, 8, shape == BarShapeMode.FloatingPill ? 12 : 6, 8),
                MaxWidth = shape == BarShapeMode.TopNotch ? 720 : (shape == BarShapeMode.FloatingPill ? 820 : double.PositiveInfinity),
                HorizontalAlignment = shape == BarShapeMode.DockedBar ? HorizontalAlignment.Stretch : HorizontalAlignment.Center,
            };

            Grid zonesGrid = new();
            zonesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            zonesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            zonesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });
            zonesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            zonesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            Border leftZone = BuildHorizontalZoneSurface("LEFT", LayoutZone.Left, _vm.GetZoneIds(LayoutZone.Left), shape);
            Border centerZone = BuildHorizontalZoneSurface("CENTER", LayoutZone.Center, _vm.GetZoneIds(LayoutZone.Center), shape);
            Border rightZone = BuildHorizontalZoneSurface("RIGHT", LayoutZone.Right, _vm.GetZoneIds(LayoutZone.Right), shape);

            Grid.SetColumn(leftZone, 0);
            Grid.SetColumn(centerZone, 2);
            Grid.SetColumn(rightZone, 4);
            zonesGrid.Children.Add(leftZone);
            zonesGrid.Children.Add(centerZone);
            zonesGrid.Children.Add(rightZone);
            stripShell.Child = zonesGrid;
            canvasBody.Children.Add(stripShell);
        }

        // Quick Add disabled Runes chips
        List<RuneDescriptor> disabled = [.. _vm.GetAllRunes().Where(r => !_vm.IsRuneEnabled(r.Id))];
        if (disabled.Count > 0)
        {
            canvasBody.Children.Add(new TextBlock
            {
                Text = "Quick Add Disabled Runes",
                FontSize = 11.5,
                FontWeight = FontWeights.Medium,
                Foreground = (Brush)FindResource("TextMutedBrush"),
                Margin = new Thickness(0, 14, 0, 6),
            });
            WrapPanel addWrap = new();
            for (int i = 0; i < disabled.Count; i++)
            {
                RuneDescriptor desc = disabled[i];
                Button addChip = new()
                {
                    Style = (Style)FindResource("GhostButtonStyle"),
                    Padding = new Thickness(9, 4, 9, 4),
                    FontSize = 11,
                    Margin = new Thickness(0, 0, 6, 6),
                    Content = $"+ {desc.DisplayName}",
                };
                addChip.Click += (_, _) =>
                {
                    _vm.SetRuneEnabled(desc.Id, true);
                    RebuildLayoutTab();
                };
                addWrap.Children.Add(addChip);
            }

            canvasBody.Children.Add(addWrap);
        }

        TabLayout.Children.Add(canvasCard);

        // Dynamic Mode-Aware Geometry & Spacing Sliders
        Border geoCard = BuildCard(out StackPanel geoBody);
        geoBody.Children.Add(BuildCardHeading("Geometry & Spacing"));

        if (shape == BarShapeMode.SegmentedIslands)
        {
            geoBody.Children.Add(BuildSliderRow("Island gap", d.General.IslandGapDip, 4, 32, 1, " dp", true,
                v => _vm.UpdateDraft(cfg => cfg with { General = cfg.General with { IslandGapDip = (float)v } })));
        }

        geoBody.Children.Add(BuildSliderRow("Bar height", d.General.BarHeightDip, 24, 56, 1, " dp", true,
            v => _vm.UpdateDraft(cfg => cfg with { General = cfg.General with { BarHeightDip = (float)v } })));

        if (shape is BarShapeMode.FloatingPill or BarShapeMode.SegmentedIslands)
        {
            geoBody.Children.Add(BuildSliderRow("Top offset", d.General.TopOffsetDip, 0, 32, 1, " dp", true,
                v => _vm.UpdateDraft(cfg => cfg with { General = cfg.General with { TopOffsetDip = (float)v } })));
        }

        geoBody.Children.Add(BuildSliderRow("Horizontal padding", d.General.HorizontalPaddingDip, 4, 36, 1, " dp", true,
            v => _vm.UpdateDraft(cfg => cfg with { General = cfg.General with { HorizontalPaddingDip = (float)v } })));

        geoBody.Children.Add(BuildSliderRow("Plugin spacing", d.General.ItemGapDip, 0, 24, 1, " dp", true,
            v => _vm.UpdateDraft(cfg => cfg with { General = cfg.General with { ItemGapDip = (float)v } })));

        FrameworkElement sepRow = BuildToggleRow("Show zone separators (|)", "Draw subtle vertical hairline dividers between Left, Center, and Right zones.", d.General.ShowZoneSeparators,
            v => _vm.UpdateDraft(cfg => cfg with { General = cfg.General with { ShowZoneSeparators = v } }));
        if (shape == BarShapeMode.SegmentedIslands)
        {
            sepRow.IsEnabled = false;
            sepRow.Opacity = 0.48;
            geoBody.Children.Add(sepRow);
            geoBody.Children.Add(BuildInlineNoticeBadge("Not needed in Segmented Islands — zones are already separated by Island gap."));
        }
        else
        {
            geoBody.Children.Add(sepRow);
        }

        if (shape == BarShapeMode.TopNotch)
        {
            geoBody.Children.Add(BuildSliderRow("Bottom corner radius", d.Appearance.PillCornerRadiusDip, 4, 28, 1, " dp", true,
                v => _vm.UpdateDraft(cfg => cfg with { Appearance = cfg.Appearance with { PillCornerRadiusDip = (float)v } })));
        }
        else if (shape is BarShapeMode.FloatingPill or BarShapeMode.SegmentedIslands)
        {
            geoBody.Children.Add(BuildSliderRow("Corner radius", d.Appearance.PillCornerRadiusDip, 0, 28, 1, " dp", true,
                v => _vm.UpdateDraft(cfg => cfg with { Appearance = cfg.Appearance with { PillCornerRadiusDip = (float)v } })));
        }

        // Layout Presets + Save Preset
        Border presetsCard = BuildCard(out StackPanel presetsBody);
        presetsBody.Children.Add(BuildCardHeading("Layout Presets"));
        WrapPanel presetWrap = new() { Margin = new Thickness(0, 0, 0, 10) };
        for (int i = 0; i < LayoutPresetCatalog.BuiltInPresets.Count; i++)
        {
            LayoutPreset p = LayoutPresetCatalog.BuiltInPresets[i];
            Button pb = new()
            {
                Style = (Style)FindResource("GhostButtonStyle"),
                Content = p.Name,
                Height = 28,
                Padding = new Thickness(10, 0, 10, 0),
                VerticalContentAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 6),
            };
            pb.Click += (_, _) =>
            {
                _vm.ApplyBuiltInLayoutPreset(p);
                RebuildLayoutTab();
            };
            presetWrap.Children.Add(pb);
        }

        for (int i = 0; i < d.Layout.SavedPresets.Count; i++)
        {
            SavedLayoutPreset sp = d.Layout.SavedPresets[i];
            Border chip = new()
            {
                Height = 28,
                CornerRadius = new CornerRadius(8),
                Background = (Brush)FindResource("InputBgBrush"),
                BorderBrush = (Brush)FindResource("BorderBrushSubtle"),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 0, 4, 0),
                Margin = new Thickness(0, 0, 6, 6),
            };
            StackPanel spRow = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            Button loadBtn = new()
            {
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = (Brush)FindResource("TextPrimaryBrush"),
                Content = sp.Name,
                FontSize = 11.5,
                Cursor = Cursors.Hand,
                Padding = new Thickness(2, 1, 6, 1),
            };
            loadBtn.Template = BuildFlatButtonTemplate();
            loadBtn.Click += (_, _) =>
            {
                _vm.ApplySavedLayoutPreset(sp);
                RebuildLayoutTab();
            };
            Button delBtn = new()
            {
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = (Brush)FindResource("TextMutedBrush"),
                Content = "×",
                FontSize = 12,
                Cursor = Cursors.Hand,
                Padding = new Thickness(4, 0, 4, 0),
            };
            delBtn.Template = BuildFlatButtonTemplate();
            delBtn.Click += (_, _) =>
            {
                _vm.DeleteSavedLayoutPreset(sp.Id);
                RebuildLayoutTab();
            };
            spRow.Children.Add(loadBtn);
            spRow.Children.Add(delBtn);
            chip.Child = spRow;
            presetWrap.Children.Add(chip);
        }

        presetsBody.Children.Add(presetWrap);

        // Save current layout preset with clean placeholder hint
        DockPanel saveRow = new();
        Button saveBtn = new()
        {
            Style = (Style)FindResource("AmberOutlineButtonStyle"),
            Content = "Save Preset",
            Margin = new Thickness(8, 0, 0, 0),
        };
        DockPanel.SetDock(saveBtn, Dock.Right);
        saveRow.Children.Add(saveBtn);

        Grid inputWrap = new();
        TextBox presetNameBox = new() { Style = (Style)FindResource("DarkTextBoxStyle") };
        TextBlock placeholder = new()
        {
            Text = "Preset name (e.g. Coding Focus)",
            FontSize = 12,
            Foreground = (Brush)FindResource("TextMutedBrush"),
            Margin = new Thickness(11, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        presetNameBox.TextChanged += (_, _) =>
            placeholder.Visibility = string.IsNullOrEmpty(presetNameBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        inputWrap.Children.Add(presetNameBox);
        inputWrap.Children.Add(placeholder);
        saveRow.Children.Add(inputWrap);

        saveBtn.Click += (_, _) =>
        {
            _vm.SaveCustomLayoutPreset(presetNameBox.Text);
            RebuildLayoutTab();
        };
        presetsBody.Children.Add(saveRow);

        TabLayout.Children.Add(BuildTwoColGrid(geoCard, presetsCard, 12));
    }

    private Border BuildShapeMiniGraphic(BarShapeMode mode, bool selected)
    {
        Brush accent = (Brush)FindResource(selected ? "AccentBrush" : "TextMutedBrush");
        Border canvas = new()
        {
            Height = 28,
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Color.FromArgb(0x28, 0x00, 0x00, 0x00)),
            Padding = new Thickness(6, 5, 6, 5),
        };
        Grid g = new();
        if (mode == BarShapeMode.DockedBar)
        {
            g.Children.Add(new Border { Height = 8, VerticalAlignment = VerticalAlignment.Top, Background = accent, CornerRadius = new CornerRadius(2) });
        }
        else if (mode == BarShapeMode.TopNotch)
        {
            g.Children.Add(new Border { Width = 54, Height = 10, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Background = accent, CornerRadius = new CornerRadius(0, 0, 5, 5) });
        }
        else if (mode == BarShapeMode.SegmentedIslands)
        {
            StackPanel sp = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 3, 0, 0) };
            sp.Children.Add(new Border { Width = 20, Height = 8, Background = accent, CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 0, 4, 0) });
            sp.Children.Add(new Border { Width = 28, Height = 8, Background = accent, CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 0, 4, 0) });
            sp.Children.Add(new Border { Width = 20, Height = 8, Background = accent, CornerRadius = new CornerRadius(4) });
            g.Children.Add(sp);
        }
        else
        {
            g.Children.Add(new Border { Width = 62, Height = 9, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 3, 0, 0), Background = accent, CornerRadius = new CornerRadius(4.5) });
        }

        canvas.Child = g;
        return canvas;
    }

    private Border BuildHorizontalIslandSurface(string title, LayoutZone zone, IReadOnlyList<string> runeIds, BarShapeMode shape)
    {
        bool useSubPills = _vm.IsZoneUsingSubPills(zone);
        Border container = new()
        {
            CornerRadius = new CornerRadius(14),
            Background = (Brush)FindResource("InputBgBrush"),
            BorderBrush = (Brush)FindResource("BorderBrushStrong"),
            BorderThickness = new Thickness(1),
            MinHeight = 84,
            AllowDrop = true,
            Tag = zone.ToString(),
        };

        Grid root = new();
        Border glowOverlay = CreateDropGlowOverlay(new CornerRadius(13));
        StackPanel body = new() { Margin = new Thickness(10, 8, 10, 8) };
        DockPanel hdr = new() { Margin = new Thickness(0, 0, 0, 7) };
        Button subBtn = new()
        {
            Style = (Style)FindResource("GhostButtonStyle"),
            Content = useSubPills ? "Sub-pills ON" : "Sub-pills",
            FontSize = 9.5,
            Padding = new Thickness(6, 2, 6, 2),
        };
        subBtn.Click += (_, _) =>
        {
            _vm.SetZoneSubPills(zone, !useSubPills);
            RebuildLayoutTab();
        };
        DockPanel.SetDock(subBtn, Dock.Right);
        hdr.Children.Add(subBtn);
        hdr.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 10,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextMutedBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        });
        body.Children.Add(hdr);
        body.Children.Add(BuildHorizontalChipWrap(runeIds, zone, shape));

        root.Children.Add(glowOverlay);
        root.Children.Add(body);
        container.Child = root;

        AttachZoneDropHighlight(container, glowOverlay);
        container.DragOver += OnZoneDragOver;
        container.Drop += OnZoneDrop;
        return container;
    }

    private Border BuildHorizontalZoneSurface(string title, LayoutZone zone, IReadOnlyList<string> runeIds, BarShapeMode shape)
    {
        bool useSubPills = _vm.IsZoneUsingSubPills(zone);
        Border container = new()
        {
            CornerRadius = new CornerRadius(10),
            Background = Brushes.Transparent,
            BorderBrush = (Brush)FindResource("BorderBrushSubtle"),
            BorderThickness = new Thickness(1),
            MinHeight = 76,
            AllowDrop = true,
            Tag = zone.ToString(),
        };

        Grid root = new();
        Border glowOverlay = CreateDropGlowOverlay(new CornerRadius(9));
        StackPanel body = new() { Margin = new Thickness(8, 6, 8, 6) };
        DockPanel hdr = new() { Margin = new Thickness(0, 0, 0, 6) };
        Button subBtn = new()
        {
            Style = (Style)FindResource("GhostButtonStyle"),
            Content = useSubPills ? "Sub-pills" : "Flat",
            FontSize = 9.5,
            Padding = new Thickness(5, 1, 5, 1),
        };
        subBtn.Click += (_, _) =>
        {
            _vm.SetZoneSubPills(zone, !useSubPills);
            RebuildLayoutTab();
        };
        DockPanel.SetDock(subBtn, Dock.Right);
        hdr.Children.Add(subBtn);
        hdr.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 10,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextMutedBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        });
        body.Children.Add(hdr);
        body.Children.Add(BuildHorizontalChipWrap(runeIds, zone, shape));

        root.Children.Add(glowOverlay);
        root.Children.Add(body);
        container.Child = root;

        AttachZoneDropHighlight(container, glowOverlay);
        container.DragOver += OnZoneDragOver;
        container.Drop += OnZoneDrop;
        return container;
    }

    private Border CreateDropGlowOverlay(CornerRadius radius) => new()
    {
        CornerRadius = radius,
        Background = (Brush)FindResource("AccentSoftBrush"),
        BorderBrush = (Brush)FindResource("AccentBrush"),
        BorderThickness = new Thickness(1),
        Opacity = 0,
        IsHitTestVisible = false,
    };

    private static void AttachZoneDropHighlight(Border surface, Border glowOverlay)
    {
        CubicEase easeOut = new() { EasingMode = EasingMode.EaseOut };
        CubicEase easeIn = new() { EasingMode = EasingMode.EaseIn };

        surface.DragEnter += (_, e) =>
        {
            if (!e.Data.GetDataPresent(RuneDragFormat))
            {
                return;
            }

            DoubleAnimation fadeIn = new(1.0, TimeSpan.FromMilliseconds(140)) { EasingFunction = easeOut };
            glowOverlay.BeginAnimation(OpacityProperty, fadeIn);
        };
        surface.DragLeave += (_, _) =>
        {
            DoubleAnimation fadeOut = new(0.0, TimeSpan.FromMilliseconds(120)) { EasingFunction = easeIn };
            glowOverlay.BeginAnimation(OpacityProperty, fadeOut);
        };
        surface.Drop += (_, _) =>
        {
            DoubleAnimation fadeOut = new(0.0, TimeSpan.FromMilliseconds(100)) { EasingFunction = easeIn };
            glowOverlay.BeginAnimation(OpacityProperty, fadeOut);
        };
    }

    private FrameworkElement BuildHorizontalChipWrap(IReadOnlyList<string> runeIds, LayoutZone zone, BarShapeMode shape)
    {
        if (runeIds.Count == 0)
        {
            return new TextBlock
            {
                Text = "Drop Runes here",
                FontSize = 11,
                Foreground = (Brush)FindResource("TextMutedBrush"),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 12, 0, 12),
            };
        }

        WrapPanel wrap = new() { Orientation = Orientation.Horizontal };
        for (int i = 0; i < runeIds.Count; i++)
        {
            wrap.Children.Add(BuildDraggableRuneChip(runeIds[i], zone, i, runeIds.Count, shape));
        }

        return wrap;
    }

    private Border BuildDraggableRuneChip(string runeId, LayoutZone zone, int index, int count, BarShapeMode shape)
    {
        RuneDescriptor desc = _vm.GetDescriptor(runeId);
        bool showPopOut = shape == BarShapeMode.SegmentedIslands && count > 1;
        TranslateTransform cardLift = new(0, 0);

        Border card = new()
        {
            CornerRadius = new CornerRadius(9),
            Background = (Brush)FindResource("CardBgBrush"),
            BorderBrush = (Brush)FindResource("BorderBrushSubtle"),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 6, 6),
            MinWidth = showPopOut ? 92 : 76,
            ClipToBounds = true,
            Cursor = Cursors.Hand,
            AllowDrop = true,
            RenderTransform = cardLift,
            Tag = Tuple.Create(runeId, zone, index),
        };

        Grid chipGrid = new();

        // Subtle hover highlight overlay (never alters chip size)
        Border hoverSurface = new()
        {
            CornerRadius = new CornerRadius(8),
            Background = (Brush)FindResource("CardHoverBgBrush"),
            BorderBrush = (Brush)FindResource("AccentBrush"),
            BorderThickness = new Thickness(1),
            Opacity = 0,
            IsHitTestVisible = false,
        };

        // Base content defines the chip's fixed layout size
        StackPanel baseRow = new()
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 4, 9, 4),
        };
        Border dot = new()
        {
            Width = 17,
            Height = 17,
            CornerRadius = new CornerRadius(5),
            Background = CreateAlphaBrush(desc.BadgeHex, 0.22f),
            Margin = new Thickness(0, 0, 6, 0),
            Child = CustomizerIcons.Create(CustomizerIcons.ForRune(runeId), 10.5, CreateFrozenBrush(ParseColorOr(desc.BadgeHex, Colors.White)), 1.7),
        };
        baseRow.Children.Add(dot);
        baseRow.Children.Add(new TextBlock
        {
            Text = desc.DisplayName,
            FontSize = 11.5,
            FontWeight = FontWeights.Medium,
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        });

        // Floating action capsule pinned right (fades & slides in over chip with zero layout shift)
        TranslateTransform actionsShift = new(10, 0);
        StackPanel actionButtons = new()
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (index > 0)
        {
            actionButtons.Children.Add(BuildMiniActionBtn("←", "Move left", () => { _vm.MoveRuneOrder(runeId, -1); RebuildLayoutTab(); }));
        }

        if (index < count - 1)
        {
            actionButtons.Children.Add(BuildMiniActionBtn("→", "Move right", () => { _vm.MoveRuneOrder(runeId, 1); RebuildLayoutTab(); }));
        }

        if (showPopOut)
        {
            actionButtons.Children.Add(BuildMiniActionBtn("↗", "Pop out to new island", () => { _vm.MoveRuneToNewIsland(runeId, zone); RebuildLayoutTab(); }));
        }

        actionButtons.Children.Add(BuildMiniActionBtn("×", "Remove from bar", () => { _vm.SetRuneEnabled(runeId, false); RebuildLayoutTab(); }));

        Border hoverActionsCapsule = new()
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Stretch,
            Margin = new Thickness(0, 2, 2, 2),
            Padding = new Thickness(3, 0, 2, 0),
            CornerRadius = new CornerRadius(7),
            Background = (Brush)FindResource("ChromeBgBrush"),
            BorderBrush = (Brush)FindResource("BorderTopLitBrush"),
            BorderThickness = new Thickness(1),
            Opacity = 0,
            IsHitTestVisible = false,
            RenderTransform = actionsShift,
            Child = actionButtons,
        };

        CubicEase easeOut = new() { EasingMode = EasingMode.EaseOut };
        CubicEase easeIn = new() { EasingMode = EasingMode.EaseIn };

        card.MouseEnter += (_, _) =>
        {
            hoverActionsCapsule.IsHitTestVisible = true;
            cardLift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-1.0, TimeSpan.FromMilliseconds(140)) { EasingFunction = easeOut });
            hoverSurface.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(140)) { EasingFunction = easeOut });
            hoverActionsCapsule.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(150)) { EasingFunction = easeOut });
            actionsShift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(150)) { EasingFunction = easeOut });
        };
        card.MouseLeave += (_, _) =>
        {
            hoverActionsCapsule.IsHitTestVisible = false;
            cardLift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(120)) { EasingFunction = easeIn });
            hoverSurface.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(120)) { EasingFunction = easeIn });
            hoverActionsCapsule.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(120)) { EasingFunction = easeIn });
            actionsShift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(10.0, TimeSpan.FromMilliseconds(120)) { EasingFunction = easeIn });
        };

        chipGrid.Children.Add(hoverSurface);
        chipGrid.Children.Add(baseRow);
        chipGrid.Children.Add(hoverActionsCapsule);
        card.Child = chipGrid;

        card.PreviewMouseLeftButtonDown += OnRuneCardMouseDown;
        card.PreviewMouseMove += OnRuneCardMouseMove;
        card.DragOver += OnZoneDragOver;
        card.Drop += OnRuneCardDrop;
        return card;
    }

    private Button BuildMiniActionBtn(string glyph, string tooltip, Action onClick)
    {
        Button b = new()
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = (Brush)FindResource("TextSecondaryBrush"),
            Content = glyph,
            FontSize = 11,
            Padding = new Thickness(4, 1, 4, 1),
            Cursor = Cursors.Hand,
            ToolTip = tooltip,
        };
        b.Template = BuildFlatButtonTemplate();
        b.Click += (_, e) => { e.Handled = true; onClick(); };
        return b;
    }

    // Drag-and-Drop Handlers (OnZoneDragOver MUST remain non-static)
    private void OnRuneCardMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is Border border && border.Tag is Tuple<string, LayoutZone, int> tag)
        {
            _dragStartPoint = e.GetPosition(null);
            _dragCandidateRuneId = tag.Item1;
        }
    }

    private void OnRuneCardMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _dragCandidateRuneId is null || sender is not Border card)
        {
            return;
        }

        Point current = e.GetPosition(null);
        Vector diff = _dragStartPoint - current;
        if (Math.Abs(diff.X) > SystemParameters.MinimumHorizontalDragDistance
            || Math.Abs(diff.Y) > SystemParameters.MinimumVerticalDragDistance)
        {
            string runeId = _dragCandidateRuneId;
            _dragCandidateRuneId = null;
            double oldOpacity = card.Opacity;
            card.Opacity = 0.45;
            try
            {
                DataObject data = new(RuneDragFormat, runeId);
                _ = DragDrop.DoDragDrop(card, data, DragDropEffects.Move);
            }
            finally
            {
                card.Opacity = oldOpacity;
            }
        }
    }

    private void OnZoneDragOver(object sender, DragEventArgs e)
    {
        _ = sender;
        e.Effects = e.Data.GetDataPresent(RuneDragFormat) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnZoneDrop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(RuneDragFormat) || e.Data.GetData(RuneDragFormat) is not string runeId)
        {
            return;
        }

        if (sender is Border border && border.Tag is string zoneName && Enum.TryParse(zoneName, out LayoutZone zone))
        {
            _vm.MoveRuneToZone(runeId, zone);
            RebuildLayoutTab();
            e.Handled = true;
        }
    }

    private void OnRuneCardDrop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(RuneDragFormat) || e.Data.GetData(RuneDragFormat) is not string runeId)
        {
            return;
        }

        if (sender is Border border && border.Tag is Tuple<string, LayoutZone, int> target)
        {
            _vm.MoveRuneToZone(runeId, target.Item2, target.Item3);
            RebuildLayoutTab();
            e.Handled = true;
        }
    }

    private void OnNewIslandDrop(object sender, DragEventArgs e)
    {
        _ = sender;
        if (!e.Data.GetDataPresent(RuneDragFormat) || e.Data.GetData(RuneDragFormat) is not string runeId)
        {
            return;
        }

        LayoutZone target = _vm.FindRuneZone(runeId) ?? LayoutZone.Right;
        _vm.MoveRuneToNewIsland(runeId, target);
        RebuildLayoutTab();
        e.Handled = true;
    }

    // ------------------------------------------------------------------
    // Tab 3: Modules
    // ------------------------------------------------------------------
    private void RebuildModulesTab()
    {
        TabModules.Children.Clear();
        TabModules.Children.Add(BuildPageHeader(
            "Modules",
            "Enable, search, filter, and configure every built-in Rune and installed plugin."));

        // Toolbar Card: Search + Settings View toggle + Plugin actions
        Border toolCard = BuildCard(out StackPanel toolBody, marginBottom: 12);
        DockPanel topRow = new() { Margin = new Thickness(0, 0, 0, 10) };

        StackPanel rightTools = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        TextBlock viewLbl = new()
        {
            Text = "Settings View",
            FontSize = 11,
            FontWeight = FontWeights.Medium,
            Foreground = (Brush)FindResource("TextMutedBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
        };
        rightTools.Children.Add(viewLbl);
        FrameworkElement viewSeg = BuildSegmentedRow(
            string.Empty,
            [("Drawer", "Drawer"), ("Inline", "Inline")],
            _vm.Preferences.ModuleSettingsView,
            v => _vm.SetModuleSettingsView(v));
        viewSeg.Margin = new Thickness(0, 0, 10, 0);
        rightTools.Children.Add(viewSeg);

        Button openPluginsBtn = new() { Style = (Style)FindResource("GhostButtonStyle"), Content = "Open Folder", Margin = new Thickness(0, 0, 6, 0) };
        openPluginsBtn.Click += OnOpenPluginsFolderClick;
        Button rescanBtn = new() { Style = (Style)FindResource("GhostButtonStyle"), Content = "Rescan" };
        rescanBtn.Click += OnRescanPluginsClick;
        rightTools.Children.Add(openPluginsBtn);
        rightTools.Children.Add(rescanBtn);
        DockPanel.SetDock(rightTools, Dock.Right);
        topRow.Children.Add(rightTools);

        Grid searchWrap = new() { Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
        TextBox searchBox = new()
        {
            Style = (Style)FindResource("DarkTextBoxStyle"),
            Text = _moduleSearch,
            Padding = new Thickness(30, 6, 10, 6),
        };
        FrameworkElement searchIco = CustomizerIcons.Create(CustomizerIcons.Search, 13, (Brush)FindResource("TextMutedBrush"), 1.7);
        searchIco.HorizontalAlignment = HorizontalAlignment.Left;
        searchIco.Margin = new Thickness(10, 0, 0, 0);
        searchIco.IsHitTestVisible = false;
        TextBlock searchPh = new()
        {
            Text = "Search Runes...",
            FontSize = 12,
            Foreground = (Brush)FindResource("TextMutedBrush"),
            Margin = new Thickness(31, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Visibility = string.IsNullOrEmpty(_moduleSearch) ? Visibility.Visible : Visibility.Collapsed,
        };
        searchBox.TextChanged += (_, _) =>
        {
            _moduleSearch = searchBox.Text;
            searchPh.Visibility = string.IsNullOrEmpty(_moduleSearch) ? Visibility.Visible : Visibility.Collapsed;
            PopulateFilteredModuleList();
        };
        searchWrap.Children.Add(searchBox);
        searchWrap.Children.Add(searchIco);
        searchWrap.Children.Add(searchPh);
        topRow.Children.Add(searchWrap);
        toolBody.Children.Add(topRow);

        // Category Filter Chips
        string[] categories = ["All", "System", "Media", "Telemetry", "Productivity", "Developer", "Shell", "Plugins"];
        WrapPanel catWrap = new();
        for (int i = 0; i < categories.Length; i++)
        {
            string cat = categories[i];
            bool active = string.Equals(_moduleCategory, cat, StringComparison.OrdinalIgnoreCase);
            Button chip = new()
            {
                Style = active ? (Style)FindResource("AmberOutlineButtonStyle") : (Style)FindResource("GhostButtonStyle"),
                Content = cat,
                Padding = new Thickness(10, 4, 10, 4),
                FontSize = 11.5,
                Margin = new Thickness(0, 0, 6, 4),
            };
            chip.Click += (_, _) =>
            {
                _moduleCategory = cat;
                RebuildModulesTab();
            };
            catWrap.Children.Add(chip);
        }

        toolBody.Children.Add(catWrap);
        TabModules.Children.Add(toolCard);

        // Filtered Rune Cards Container
        StackPanel listHost = new() { Name = "FilteredModulesListHost" };
        TabModules.Children.Add(listHost);
        PopulateFilteredModuleList();
    }

    private void PopulateFilteredModuleList()
    {
        StackPanel? listHost = TabModules.Children.OfType<StackPanel>().FirstOrDefault(s => s.Name == "FilteredModulesListHost");
        if (listHost is null)
        {
            return;
        }

        listHost.Children.Clear();
        string q = _moduleSearch.Trim();
        List<RuneDescriptor> filtered =
        [
            .. _vm.GetAllRunes().Where(r =>
                (_moduleCategory == "All" || string.Equals(r.Category, _moduleCategory, StringComparison.OrdinalIgnoreCase))
                && (q.Length == 0
                    || r.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase)
                    || r.Description.Contains(q, StringComparison.OrdinalIgnoreCase)
                    || r.Id.Contains(q, StringComparison.OrdinalIgnoreCase))),
        ];

        if (filtered.Count == 0)
        {
            Border empty = BuildCard(out StackPanel eb);
            eb.Children.Add(new TextBlock
            {
                Text = "No Runes match your search or category filter.",
                FontSize = 12.5,
                Foreground = (Brush)FindResource("TextMutedBrush"),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 12, 0, 12),
            });
            listHost.Children.Add(empty);
            return;
        }

        for (int i = 0; i < filtered.Count; i++)
        {
            listHost.Children.Add(BuildModuleCard(filtered[i]));
        }
    }

    private Border BuildModuleCard(RuneDescriptor desc)
    {
        bool enabled = _vm.IsRuneEnabled(desc.Id);
        bool inlineExpanded = string.Equals(_vm.Preferences.ModuleSettingsView, "Inline", StringComparison.OrdinalIgnoreCase)
            && string.Equals(_expandedInlineRuneId, desc.Id, StringComparison.OrdinalIgnoreCase);

        Border card = BuildCard(out StackPanel body, marginBottom: 8);
        card.Padding = new Thickness(14, 11, 14, 11);

        DockPanel row = new();
        StackPanel right = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

        Button settingsBtn = new()
        {
            Style = (Style)FindResource("GhostButtonStyle"),
            Content = inlineExpanded ? "Hide Settings" : "Settings",
            Padding = new Thickness(10, 5, 10, 5),
            FontSize = 11.5,
            Margin = new Thickness(0, 0, 10, 0),
        };
        settingsBtn.Click += (_, _) => OpenRuneSettings(desc.Id);
        right.Children.Add(settingsBtn);

        CheckBox toggle = new()
        {
            Style = (Style)FindResource("PillToggleStyle"),
            IsChecked = enabled,
        };
        toggle.Checked += (_, _) => { _vm.SetRuneEnabled(desc.Id, true); PopulateFilteredModuleList(); };
        toggle.Unchecked += (_, _) => { _vm.SetRuneEnabled(desc.Id, false); PopulateFilteredModuleList(); };
        right.Children.Add(toggle);
        DockPanel.SetDock(right, Dock.Right);
        row.Children.Add(right);

        StackPanel left = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        Border badge = new()
        {
            Width = 34,
            Height = 34,
            CornerRadius = new CornerRadius(9),
            Background = CreateAlphaBrush(desc.BadgeHex, 0.20f),
            BorderBrush = CreateAlphaBrush(desc.BadgeHex, 0.40f),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 12, 0),
            Child = CustomizerIcons.Create(CustomizerIcons.ForRune(desc.Id), 16, CreateFrozenBrush(ParseColorOr(desc.BadgeHex, Colors.White)), 1.75),
        };
        left.Children.Add(badge);

        StackPanel meta = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        StackPanel titleLine = new() { Orientation = Orientation.Horizontal };
        titleLine.Children.Add(new TextBlock
        {
            Text = desc.DisplayName,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
        });
        titleLine.Children.Add(new TextBlock
        {
            Text = desc.IsExternal ? $" · {desc.Category} v{desc.Version}" : $" · {desc.Category}",
            FontSize = 11,
            Foreground = (Brush)FindResource("TextMutedBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        });
        meta.Children.Add(titleLine);
        meta.Children.Add(new TextBlock
        {
            Text = desc.IsExternal && desc.Status != PluginLoadStatus.Loaded ? $"{desc.Status}: {desc.ErrorMessage}" : desc.Description,
            FontSize = 11.5,
            Foreground = desc.IsExternal && desc.Status != PluginLoadStatus.Loaded
                ? (Brush)FindResource("DangerBrush")
                : (Brush)FindResource("TextSecondaryBrush"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 1, 0, 0),
        });
        left.Children.Add(meta);
        row.Children.Add(left);
        body.Children.Add(row);

        if (inlineExpanded)
        {
            Border inlineArea = new()
            {
                Margin = new Thickness(0, 12, 0, 0),
                Padding = new Thickness(12),
                CornerRadius = new CornerRadius(9),
                Background = (Brush)FindResource("InputBgBrush"),
                BorderBrush = (Brush)FindResource("BorderBrushSubtle"),
                BorderThickness = new Thickness(1),
            };
            StackPanel settingsHost = new();
            PopulateRuneSettingsPanel(settingsHost, desc.Id);
            inlineArea.Child = settingsHost;
            body.Children.Add(inlineArea);
        }

        return card;
    }

    private void OnOpenPluginsFolderClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(_vm.PluginsDirectoryPath);
            _ = Process.Start(new ProcessStartInfo(_vm.PluginsDirectoryPath) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            ShowToast($"Could not open plugins folder: {ex.Message}", true);
        }
    }

    private async void OnRescanPluginsClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await _vm.RescanPluginsAsync().ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            RollingFileLoggerProvider.WriteImmediate("Error", "CustomizerWindow.OnRescanPluginsClick", "Plugin rescan failed.", ex);
            ShowToast($"Plugin rescan failed: {ex.Message}", true);
        }
    }
}
