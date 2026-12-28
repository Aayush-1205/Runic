using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;
using Runic.Config.Schema;
using Runic.Core.Contracts;
using Runic.Core.Models;
using Runic.Rendering.Painting;

namespace Runic.App.Customizer;

public sealed partial class CustomizerWindow
{
    // ------------------------------------------------------------------
    // Tab 4: Themes & Glass
    // ------------------------------------------------------------------
    private void RebuildThemesTab()
    {
        TabThemes.Children.Clear();
        RunicConfig d = _vm.Draft;

        TabThemes.Children.Add(BuildPageHeader(
            "Themes & Glass",
            "Personalize both the Runic bar's glass surface and the Customizer studio theme."));

        // Customizer Theme Card
        Border studioThemeCard = BuildCard(out StackPanel studioBody, marginBottom: 14);
        studioBody.Children.Add(BuildCardHeading("Customizer Theme"));
        studioBody.Children.Add(BuildSegmentedRow(
            "Studio chrome appearance (saves immediately, never alters the bar)",
            [("Stone Core", "Stone Core"), ("Light Parchment-Stone", "Light Parchment-Stone"), ("Follow Bar Theme", "Follow Bar Theme")],
            _vm.Preferences.CustomizerTheme,
            val => _vm.SetCustomizerTheme(val)));
        TabThemes.Children.Add(studioThemeCard);

        // Collapsible 21-Theme Gallery Card (Stone Core featured first)
        Border galleryCard = BuildCard(out StackPanel galleryBody);
        DockPanel gHdr = new() { Margin = new Thickness(0, 0, 0, 10) };
        Button toggleMore = new()
        {
            Style = (Style)FindResource("GhostButtonStyle"),
            Content = _showAllThemes ? "Show less" : string.Create(CultureInfo.InvariantCulture, $"View more ({ThemeCatalog.All.Count})"),
            Padding = new Thickness(10, 4, 10, 4),
            FontSize = 11.5,
        };
        toggleMore.Click += (_, _) =>
        {
            _showAllThemes = !_showAllThemes;
            RebuildThemesTab();
        };
        DockPanel.SetDock(toggleMore, Dock.Right);
        gHdr.Children.Add(toggleMore);
        gHdr.Children.Add(new TextBlock
        {
            Text = "Bar Theme Gallery",
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        });
        galleryBody.Children.Add(gHdr);

        WrapPanel swatches = new();
        int visibleCount = _showAllThemes ? ThemeCatalog.All.Count : Math.Min(8, ThemeCatalog.All.Count);
        for (int i = 0; i < visibleCount; i++)
        {
            ThemeDefinition t = ThemeCatalog.All[i];
            bool active = string.Equals(d.Appearance.ThemePresetId, t.Id, StringComparison.OrdinalIgnoreCase);
            Border tile = new()
            {
                Width = 205,
                Margin = new Thickness(0, 0, 10, 10),
                Padding = new Thickness(10, 9, 10, 9),
                CornerRadius = new CornerRadius(10),
                Background = active ? (Brush)FindResource("AccentSoftBrush") : (Brush)FindResource("InputBgBrush"),
                BorderBrush = active ? (Brush)FindResource("AccentBrush") : (Brush)FindResource("BorderBrushSubtle"),
                BorderThickness = new Thickness(active ? 1.5 : 1),
                Cursor = Cursors.Hand,
            };

            StackPanel tp = new();
            Border previewChip = new()
            {
                Height = 20,
                CornerRadius = new CornerRadius(10),
                Background = CreateAlphaBrush(t.SurfaceTintHex, Math.Max(0.55f, t.SurfaceOpacity)),
                BorderBrush = CreateAlphaBrush(t.BorderColorHex, Math.Max(0.20f, t.BorderOpacity)),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 0, 7),
                Child = new Border
                {
                    Width = 26,
                    Height = 6,
                    CornerRadius = new CornerRadius(3),
                    Background = CreateFrozenBrush(ParseColorOr(t.AccentHex, Colors.White)),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Margin = new Thickness(7, 0, 0, 0),
                },
            };
            tp.Children.Add(previewChip);
            tp.Children.Add(new TextBlock
            {
                Text = t.Name,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("TextPrimaryBrush"),
            });
            tp.Children.Add(new TextBlock
            {
                Text = string.Equals(t.Id, "stone-core", StringComparison.OrdinalIgnoreCase)
                    ? "Featured · Slate & Ember"
                    : (t.IsDarkMode ? "Dark glass" : "Light glass"),
                FontSize = 10.5,
                Foreground = string.Equals(t.Id, "stone-core", StringComparison.OrdinalIgnoreCase)
                    ? (Brush)FindResource("AccentBrush")
                    : (Brush)FindResource("TextMutedBrush"),
            });
            tile.Child = tp;
            tile.MouseLeftButtonDown += (_, _) =>
            {
                _vm.ApplyThemeDefinition(t);
                if (string.Equals(_vm.Preferences.CustomizerTheme, "Follow Bar Theme", StringComparison.OrdinalIgnoreCase))
                {
                    ApplyCustomizerTheme(_vm.Preferences.CustomizerTheme, _vm.Draft);
                }

                RebuildThemesTab();
            };
            swatches.Children.Add(tile);
        }

        galleryBody.Children.Add(swatches);
        TabThemes.Children.Add(galleryCard);

        // 2-Column: Glass & Surface Tokens | Colors & Adaptive Sync
        Border glassCard = BuildCard(out StackPanel glassBody, marginBottom: 0);
        glassBody.Children.Add(BuildCardHeading("Glass & Surface Tokens"));
        glassBody.Children.Add(BuildSegmentedRow(
            "Backdrop mode",
            [("Frosted", "FrostedNoise"), ("Acrylic", "DwmAcrylic"), ("Mica", "DwmMica"), ("Solid", "Solid")],
            d.Appearance.BackdropMode.ToString(),
            val =>
            {
                if (Enum.TryParse(val, out BackdropMode mode))
                {
                    _vm.UpdateDraft(cfg => cfg with { Appearance = cfg.Appearance with { BackdropMode = mode } });
                }
            }));
        glassBody.Children.Add(BuildSliderRow("Surface opacity", d.Appearance.SurfaceOpacity * 100.0, 20, 100, 1, "%", true,
            v => _vm.UpdateDraft(cfg => cfg with { Appearance = cfg.Appearance with { SurfaceOpacity = (float)(v / 100.0) } })));
        glassBody.Children.Add(BuildSliderRow("Corner radius", d.Appearance.PillCornerRadiusDip, 0, 28, 1, " dp", true,
            v => _vm.UpdateDraft(cfg => cfg with { Appearance = cfg.Appearance with { PillCornerRadiusDip = (float)v } })));
        if (d.General.ShapeMode == BarShapeMode.DockedBar)
        {
            glassBody.Children.Add(BuildInlineNoticeBadge("Docked Bar spans edge-to-edge; corner radius applies to popovers & pills."));
        }

        glassBody.Children.Add(BuildSliderRow("Border width", d.Appearance.BorderWidthDip, 0, 3, 0.25, " dp", false,
            v => _vm.UpdateDraft(cfg => cfg with { Appearance = cfg.Appearance with { BorderWidthDip = (float)v } })));
        FrameworkElement borderOpacityRow = BuildSliderRow("Border opacity", d.Appearance.BorderOpacity * 100.0, 0, 60, 1, "%", true,
            v => _vm.UpdateDraft(cfg => cfg with { Appearance = cfg.Appearance with { BorderOpacity = (float)(v / 100.0) } }));
        if (d.Appearance.BorderWidthDip <= 0f)
        {
            borderOpacityRow.IsEnabled = false;
            borderOpacityRow.Opacity = 0.48;
            glassBody.Children.Add(borderOpacityRow);
            glassBody.Children.Add(BuildInlineNoticeBadge("Border width is 0 dp — border opacity is hidden."));
        }
        else
        {
            glassBody.Children.Add(borderOpacityRow);
        }

        glassBody.Children.Add(BuildSliderRow("Shadow strength", d.Appearance.ShadowOpacity * 100.0, 0, 60, 1, "%", true,
            v => _vm.UpdateDraft(cfg => cfg with { Appearance = cfg.Appearance with { ShadowOpacity = (float)(v / 100.0) } })));
        glassBody.Children.Add(BuildToggleRow("Specular top sheen", "Subtle glossy edge highlight on dark glass.", d.Appearance.SpecularSheenEnabled,
            on => _vm.UpdateDraft(cfg => cfg with { Appearance = cfg.Appearance with { SpecularSheenEnabled = on } })));

        bool accentSynced = d.Appearance.FollowWindowsAccent || d.Appearance.FollowWallpaperAccent;
        bool tintSynced = d.Appearance.FollowWallpaperAccent;

        Border colorCard = BuildCard(out StackPanel colorBody, marginBottom: 0);
        colorBody.Children.Add(BuildCardHeading("Colors & Adaptive Sync"));
        FrameworkElement tintRow = BuildColorRow("Surface tint", d.Appearance.SurfaceTintHex,
            hex => _vm.UpdateDraft(cfg => cfg with { Appearance = cfg.Appearance with { SurfaceTintHex = hex } }));
        if (tintSynced)
        {
            tintRow.IsEnabled = false;
            tintRow.Opacity = 0.50;
        }

        colorBody.Children.Add(tintRow);
        if (tintSynced)
        {
            colorBody.Children.Add(BuildInlineNoticeBadge("Overridden by Follow Wallpaper Accent."));
        }

        FrameworkElement accentRow = BuildColorRow("Accent color", d.Appearance.AccentHex,
            hex => _vm.UpdateDraft(cfg => cfg with { Appearance = cfg.Appearance with { AccentHex = hex } }));
        if (accentSynced)
        {
            accentRow.IsEnabled = false;
            accentRow.Opacity = 0.50;
        }

        colorBody.Children.Add(accentRow);
        if (accentSynced)
        {
            colorBody.Children.Add(BuildInlineNoticeBadge(
                d.Appearance.FollowWindowsAccent
                    ? "Overridden by Follow Windows Accent."
                    : "Overridden by Follow Wallpaper Accent."));
        }

        colorBody.Children.Add(BuildColorRow("Border color", d.Appearance.BorderColorHex,
            hex => _vm.UpdateDraft(cfg => cfg with { Appearance = cfg.Appearance with { BorderColorHex = hex } })));
        colorBody.Children.Add(BuildColorRow("Primary text", d.Appearance.TextPrimaryHex,
            hex => _vm.UpdateDraft(cfg => cfg with { Appearance = cfg.Appearance with { TextPrimaryHex = hex } })));
        colorBody.Children.Add(BuildColorRow("Secondary text", d.Appearance.TextSecondaryHex,
            hex => _vm.UpdateDraft(cfg => cfg with { Appearance = cfg.Appearance with { TextSecondaryHex = hex } })));
        colorBody.Children.Add(BuildToggleRow("Follow system theme", "Sync light/dark polarity with Windows.", d.Appearance.FollowSystemTheme,
            on =>
            {
                _vm.UpdateDraft(cfg => cfg with { Appearance = cfg.Appearance with { FollowSystemTheme = on } });
                RebuildThemesTab();
            }));
        colorBody.Children.Add(BuildToggleRow("Follow wallpaper accent", "Sample dominant color from desktop wallpaper.", d.Appearance.FollowWallpaperAccent,
            on =>
            {
                _vm.UpdateDraft(cfg => cfg with { Appearance = cfg.Appearance with { FollowWallpaperAccent = on } });
                RebuildThemesTab();
            }));
        colorBody.Children.Add(BuildToggleRow("Follow Windows accent", "Use Windows personalization accent color.", d.Appearance.FollowWindowsAccent,
            on =>
            {
                _vm.UpdateDraft(cfg => cfg with { Appearance = cfg.Appearance with { FollowWindowsAccent = on } });
                RebuildThemesTab();
            }));
        if (d.Appearance.FollowWallpaperAccent && d.Appearance.FollowWindowsAccent)
        {
            colorBody.Children.Add(BuildInlineNoticeBadge(
                "Both enabled: Windows Accent drives controls; Wallpaper drives glass surface tint.",
                isWarning: true));
        }

        Button refreshAccentBtn = new()
        {
            Style = (Style)FindResource("GhostButtonStyle"),
            Content = "Refresh Adaptive Accent",
            Margin = new Thickness(0, 4, 0, 0),
        };
        refreshAccentBtn.Click += (_, _) => _vm.RefreshAdaptiveAccent();
        colorBody.Children.Add(refreshAccentBtn);

        TabThemes.Children.Add(BuildTwoColGrid(glassCard, colorCard, 12));

        // 2-Column: Surface Gradient Editor | Typography & Custom Fonts
        Border gradCard = BuildCard(out StackPanel gradBody, marginBottom: 0);
        gradBody.Children.Add(BuildCardHeading("Surface Gradient Editor"));
        GradientConfig sg = EnsureTwoStops(d.Appearance.SurfaceGradient);
        gradBody.Children.Add(BuildToggleRow("Enable surface gradient", "Blend two or more stops across the bar surface.", sg.Enabled,
            on =>
            {
                _vm.UpdateDraft(cfg => cfg with { Appearance = cfg.Appearance with { SurfaceGradient = sg with { Enabled = on } } });
                RebuildThemesTab();
            }));
        if (sg.Enabled && d.Appearance.FollowWallpaperAccent)
        {
            gradBody.Children.Add(BuildInlineNoticeBadge(
                "Paused while Follow Wallpaper Accent is enabled so live wallpaper tint remains visible.",
                isWarning: true));
        }

        bool gradControlsActive = sg.Enabled && !d.Appearance.FollowWallpaperAccent;
        FrameworkElement angleRow = BuildSliderRow("Gradient angle", sg.AngleDegrees, 0, 360, 5, "°", true,
            v => _vm.UpdateDraft(cfg =>
            {
                GradientConfig cur = EnsureTwoStops(cfg.Appearance.SurfaceGradient);
                return cfg with { Appearance = cfg.Appearance with { SurfaceGradient = cur with { AngleDegrees = (float)v } } };
            }));
        FrameworkElement stopStartRow = BuildColorRow("Start stop", sg.Stops[0].ColorHex,
            hex => _vm.UpdateDraft(cfg =>
            {
                GradientConfig cur = EnsureTwoStops(cfg.Appearance.SurfaceGradient);
                List<GradientStopConfig> stops = [.. cur.Stops];
                stops[0] = stops[0] with { ColorHex = hex };
                return cfg with { Appearance = cfg.Appearance with { SurfaceGradient = cur with { Stops = stops } } };
            }));
        FrameworkElement stopEndRow = BuildColorRow("End stop", sg.Stops[^1].ColorHex,
            hex => _vm.UpdateDraft(cfg =>
            {
                GradientConfig cur = EnsureTwoStops(cfg.Appearance.SurfaceGradient);
                List<GradientStopConfig> stops = [.. cur.Stops];
                stops[^1] = stops[^1] with { ColorHex = hex };
                return cfg with { Appearance = cfg.Appearance with { SurfaceGradient = cur with { Stops = stops } } };
            }));
        if (!gradControlsActive)
        {
            angleRow.IsEnabled = false;
            angleRow.Opacity = 0.48;
            stopStartRow.IsEnabled = false;
            stopStartRow.Opacity = 0.48;
            stopEndRow.IsEnabled = false;
            stopEndRow.Opacity = 0.48;
        }

        gradBody.Children.Add(angleRow);
        gradBody.Children.Add(stopStartRow);
        gradBody.Children.Add(stopEndRow);

        Border fontCard = BuildCard(out StackPanel fontBody, marginBottom: 0);
        fontBody.Children.Add(BuildCardHeading("Typography"));

        // 2×2 Typography Grid: Font Family | Base Size, Font Weight | Tabular Numerals
        Grid typGrid = new();
        typGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        typGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        typGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        typGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        typGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Cell (0,0): Font Family
        StackPanel fontFamCell = new() { Margin = new Thickness(0, 2, 0, 10) };
        fontFamCell.Children.Add(new TextBlock
        {
            Text = "Font family",
            FontSize = 12,
            FontWeight = FontWeights.Medium,
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
            Margin = new Thickness(0, 0, 0, 5),
        });
        IReadOnlyList<FontEntry> fonts = _vm.GetAvailableFonts();
        ComboBox fontCombo = new()
        {
            Style = (Style)FindResource("DarkComboBoxStyle"),
        };
        int selectedIdx = 0;
        for (int i = 0; i < fonts.Count; i++)
        {
            fontCombo.Items.Add(fonts[i].DisplayName);
            if (string.Equals(fonts[i].FamilyName, d.Typography.FontFamily, StringComparison.OrdinalIgnoreCase))
            {
                selectedIdx = i;
            }
        }

        if (fontCombo.Items.Count > 0)
        {
            fontCombo.SelectedIndex = selectedIdx;
        }

        fontCombo.SelectionChanged += (_, _) =>
        {
            if (fontCombo.SelectedIndex >= 0 && fontCombo.SelectedIndex < fonts.Count)
            {
                _vm.SelectFontEntry(fonts[fontCombo.SelectedIndex]);
            }
        };
        fontFamCell.Children.Add(fontCombo);
        Grid.SetRow(fontFamCell, 0);
        Grid.SetColumn(fontFamCell, 0);
        typGrid.Children.Add(fontFamCell);

        // Cell (0,2): Base Font Size
        FrameworkElement sizeCell = BuildSliderRow("Base font size", d.Typography.BaseFontSizeDip, 10, 18, 0.5, " dp", false,
            v => _vm.UpdateDraft(cfg => cfg with { Typography = cfg.Typography with { BaseFontSizeDip = (float)v } }));
        Grid.SetRow(sizeCell, 0);
        Grid.SetColumn(sizeCell, 2);
        typGrid.Children.Add(sizeCell);

        // Cell (1,0): Font Weight
        FrameworkElement weightCell = BuildSegmentedRow(
            "Font weight",
            [("400", "400"), ("500", "500"), ("600", "600"), ("700", "700")],
            d.Typography.FontWeight.ToString(CultureInfo.InvariantCulture),
            val =>
            {
                if (int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int w))
                {
                    _vm.UpdateDraft(cfg => cfg with { Typography = cfg.Typography with { FontWeight = w } });
                }
            });
        Grid.SetRow(weightCell, 1);
        Grid.SetColumn(weightCell, 0);
        typGrid.Children.Add(weightCell);

        // Cell (1,2): Tabular Numerals
        FrameworkElement tabularCell = BuildToggleRow("Tabular numerals", "Zero jitter on clock & telemetry digits.", d.Typography.UseTabularNumerals,
            on => _vm.UpdateDraft(cfg => cfg with { Typography = cfg.Typography with { UseTabularNumerals = on } }));
        tabularCell.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetRow(tabularCell, 1);
        Grid.SetColumn(tabularCell, 2);
        typGrid.Children.Add(tabularCell);

        fontBody.Children.Add(typGrid);

        Button uploadFontBtn = new()
        {
            Style = (Style)FindResource("GhostButtonStyle"),
            Content = "Upload Custom Font (.ttf / .otf)",
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 6, 0, 0),
        };
        uploadFontBtn.Click += OnUploadFontClick;
        fontBody.Children.Add(uploadFontBtn);

        TabThemes.Children.Add(BuildTwoColGrid(gradCard, fontCard, 12));
    }

    private void OnUploadFontClick(object sender, RoutedEventArgs e)
    {
        OpenFileDialog dlg = new()
        {
            Title = "Import Custom Font",
            Filter = "Font files (*.ttf;*.otf)|*.ttf;*.otf",
            CheckFileExists = true,
        };
        if (dlg.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dlg.FileName))
        {
            _vm.UploadCustomFont(dlg.FileName);
            RebuildThemesTab();
        }
    }

    // ------------------------------------------------------------------
    // Tab 5: Behavior
    // ------------------------------------------------------------------
    private void RebuildBehaviorTab()
    {
        TabBehavior.Children.Clear();
        RunicConfig d = _vm.Draft;

        TabBehavior.Children.Add(BuildPageHeader(
            "Behavior",
            "Control window z-order, fullscreen rules, multi-monitor placement, and OLED protection."));

        Border placeCard = BuildCard(out StackPanel placeBody, marginBottom: 0);
        placeBody.Children.Add(BuildCardHeading("Windowing & Placement"));
        placeBody.Children.Add(BuildSegmentedRow(
            "Screen space",
            [("Reserve Top Space", "DockedAppBar"), ("Float Over Windows", "FloatingPill")],
            d.General.AnchorMode.ToString(),
            val =>
            {
                if (Enum.TryParse(val, out BarAnchorMode mode))
                {
                    _vm.UpdateDraft(cfg => cfg with { General = cfg.General with { AnchorMode = mode } });
                    RebuildBehaviorTab();
                }
            }));
        placeBody.Children.Add(new TextBlock
        {
            Text = "When reserving top space, maximized windows (Chrome, VS Code, Explorer) start cleanly below Runic while keeping your chosen bar shape.",
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)FindResource("TextMutedBrush"),
            Margin = new Thickness(0, -2, 0, 8),
        });
        bool reservesTop = d.General.AnchorMode == BarAnchorMode.DockedAppBar;
        FrameworkElement bottomGapRow = BuildSliderRow(
            "Bottom gap (reserved strip)",
            d.General.BottomGapDip,
            0,
            16,
            1,
            " dp",
            true,
            v => _vm.UpdateDraft(cfg => cfg with { General = cfg.General with { BottomGapDip = (float)v } }));
        if (!reservesTop)
        {
            bottomGapRow.IsEnabled = false;
            bottomGapRow.Opacity = 0.48;
            placeBody.Children.Add(bottomGapRow);
            placeBody.Children.Add(BuildInlineNoticeBadge("Only applies when Reserve Top Space is selected."));
        }
        else
        {
            placeBody.Children.Add(bottomGapRow);
        }

        placeBody.Children.Add(BuildSegmentedRow(
            "Monitor target",
            [("Primary", "Primary"), ("All Monitors", "AllMonitors"), ("Cursor Display", "CursorMonitor")],
            d.General.MonitorTarget.ToString(),
            val =>
            {
                if (Enum.TryParse(val, out MonitorTargetMode target))
                {
                    _vm.UpdateDraft(cfg => cfg with { General = cfg.General with { MonitorTarget = target } });
                }
            }));
        placeBody.Children.Add(BuildToggleRow(
            "Always on top (Overlay every window)",
            "Keep Runic floating above normal and maximized desktop windows (still respects fullscreen hide).",
            d.General.AlwaysOnTop,
            on =>
            {
                _vm.UpdateDraft(cfg => cfg with { General = cfg.General with { AlwaysOnTop = on } });
                RebuildBehaviorTab();
            }));
        placeBody.Children.Add(BuildToggleRow(
            "Hide in fullscreen",
            "Automatically tuck the bar away during fullscreen games, video, and presentations.",
            d.General.HideInFullscreen,
            on => _vm.UpdateDraft(cfg => cfg with { General = cfg.General with { HideInFullscreen = on } })));
        if (!d.General.AlwaysOnTop && d.General.HideInFullscreen)
        {
            placeBody.Children.Add(BuildInlineNoticeBadge("When Always on top is off, fullscreen apps already cover the bar."));
        }

        placeBody.Children.Add(BuildToggleRow(
            "Pause on Battery Saver",
            "Suspend background telemetry and animations while Windows Battery Saver is active.",
            d.General.PauseOnBatterySaver,
            on => _vm.UpdateDraft(cfg => cfg with { General = cfg.General with { PauseOnBatterySaver = on } })));

        bool oledEnabled = d.General.OledHoverOnly.Enabled;
        Border oledCard = BuildCard(out StackPanel oledBody, marginBottom: 0);
        oledBody.Children.Add(BuildCardHeading("OLED Hover-Only Protection"));
        oledBody.Children.Add(BuildToggleRow(
            "Enable OLED hover-only mode",
            "Keep the top edge blank until your cursor dwells inside the thin invisible wake strip.",
            oledEnabled,
            on =>
            {
                _vm.UpdateDraft(cfg => cfg with { General = cfg.General with { OledHoverOnly = cfg.General.OledHoverOnly with { Enabled = on } } });
                RebuildBehaviorTab();
            }));
        if (!oledEnabled)
        {
            oledBody.Children.Add(BuildInlineNoticeBadge("Enable OLED hover-only mode to adjust wake strip timings."));
        }

        FrameworkElement triggerRow = BuildSliderRow("Trigger strip height", d.General.OledHoverOnly.TriggerHeightPx, 2, 12, 1, " px", true,
            v => _vm.UpdateDraft(cfg => cfg with { General = cfg.General with { OledHoverOnly = cfg.General.OledHoverOnly with { TriggerHeightPx = (int)Math.Round(v) } } }));
        FrameworkElement revealRow = BuildSliderRow("Reveal / open delay", d.General.OledHoverOnly.RevealDelayMs, 0, 1000, 10, " ms", true,
            v => _vm.UpdateDraft(cfg => cfg with { General = cfg.General with { OledHoverOnly = cfg.General.OledHoverOnly with { RevealDelayMs = (int)Math.Round(v) } } }));
        FrameworkElement hideRow = BuildSliderRow("Hide delay", d.General.OledHoverOnly.HideDelayMs, 200, 6000, 50, " ms", true,
            v => _vm.UpdateDraft(cfg => cfg with { General = cfg.General with { OledHoverOnly = cfg.General.OledHoverOnly with { HideDelayMs = (int)Math.Round(v) } } }));
        if (!oledEnabled)
        {
            triggerRow.IsEnabled = false;
            triggerRow.Opacity = 0.42;
            revealRow.IsEnabled = false;
            revealRow.Opacity = 0.42;
            hideRow.IsEnabled = false;
            hideRow.Opacity = 0.42;
        }

        oledBody.Children.Add(triggerRow);
        oledBody.Children.Add(revealRow);
        oledBody.Children.Add(hideRow);

        placeCard.VerticalAlignment = VerticalAlignment.Stretch;
        oledCard.VerticalAlignment = VerticalAlignment.Stretch;
        TabBehavior.Children.Add(BuildTwoColGrid(placeCard, oledCard, 12));
    }

    // ------------------------------------------------------------------
    // Tab 6: Motion
    // ------------------------------------------------------------------
    private void RebuildMotionTab()
    {
        TabMotion.Children.Clear();
        RunicConfig d = _vm.Draft;

        TabMotion.Children.Add(BuildPageHeader(
            "Motion",
            "Tune Runic's zero-idle spring physics, frame rate caps, and transition timings."));

        Border springCard = BuildCard(out StackPanel springBody, marginBottom: 0);
        springBody.Children.Add(BuildCardHeading("Spring Physics"));
        springBody.Children.Add(BuildSliderRow("Stiffness", d.Animation.SpringStiffness, 100, 900, 10, "", true,
            v => _vm.UpdateDraft(cfg => cfg with { Animation = cfg.Animation with { SpringStiffness = (float)v } })));
        springBody.Children.Add(BuildSliderRow("Damping", d.Animation.SpringDamping, 8, 80, 1, "", true,
            v => _vm.UpdateDraft(cfg => cfg with { Animation = cfg.Animation with { SpringDamping = (float)v } })));
        springBody.Children.Add(BuildSliderRow("Mass", d.Animation.SpringMass, 0.2, 4.0, 0.1, "", false,
            v => _vm.UpdateDraft(cfg => cfg with { Animation = cfg.Animation with { SpringMass = (float)v } })));

        // Interactive Bounce Preview Box
        Border bounceStage = new()
        {
            Height = 44,
            CornerRadius = new CornerRadius(10),
            Background = (Brush)FindResource("InputBgBrush"),
            BorderBrush = (Brush)FindResource("BorderBrushSubtle"),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 8, 0, 8),
            ClipToBounds = true,
        };
        Border bouncePuck = new()
        {
            Width = 56,
            Height = 20,
            CornerRadius = new CornerRadius(10),
            Background = (Brush)FindResource("EmberGradientBrush"),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
            RenderTransform = new TranslateTransform(0, 0),
        };
        bounceStage.Child = bouncePuck;
        springBody.Children.Add(bounceStage);

        Button testBounceBtn = new()
        {
            Style = (Style)FindResource("AmberOutlineButtonStyle"),
            Content = "Test Bounce",
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        testBounceBtn.Click += (_, _) =>
        {
            AnimationConfig animCfg = _vm.Draft.Animation;
            double dampingRatio = Math.Clamp(animCfg.SpringDamping / (2.0 * Math.Sqrt(Math.Max(1.0, animCfg.SpringStiffness * animCfg.SpringMass))), 0.2, 1.2);
            double distance = Math.Max(120, bounceStage.ActualWidth - 92);
            DoubleAnimation anim = new(0, distance, TimeSpan.FromMilliseconds(Math.Clamp(600 / Math.Max(0.4, dampingRatio), 320, 900)))
            {
                AutoReverse = true,
                EasingFunction = new ElasticEase
                {
                    Oscillations = dampingRatio < 0.7 ? 2 : 1,
                    Springiness = Math.Clamp(animCfg.SpringDamping / 8.0, 2.0, 12.0),
                    EasingMode = EasingMode.EaseOut,
                },
            };
            if (bouncePuck.RenderTransform is TranslateTransform tt)
            {
                tt.BeginAnimation(TranslateTransform.XProperty, anim);
            }
        };
        springBody.Children.Add(testBounceBtn);

        Border timingCard = BuildCard(out StackPanel timingBody, marginBottom: 0);
        timingBody.Children.Add(BuildCardHeading("Timing & Refresh"));
        timingBody.Children.Add(BuildSliderRow("Max refresh rate", d.Animation.MaxRefreshHz, 30, 240, 10, " Hz", true,
            v => _vm.UpdateDraft(cfg => cfg with { Animation = cfg.Animation with { MaxRefreshHz = (int)Math.Round(v) } })));
        timingBody.Children.Add(BuildSliderRow("Hover expand duration", d.Animation.HoverExpandDurationMs, 0, 500, 10, " ms", true,
            v => _vm.UpdateDraft(cfg => cfg with { Animation = cfg.Animation with { HoverExpandDurationMs = (int)Math.Round(v) } })));
        timingBody.Children.Add(BuildSliderRow("Popover transition", d.Animation.PopoverTransitionMs, 0, 500, 10, " ms", true,
            v => _vm.UpdateDraft(cfg => cfg with { Animation = cfg.Animation with { PopoverTransitionMs = (int)Math.Round(v) } })));
        if (d.Animation.RespectSystemReducedMotion)
        {
            springBody.Children.Add(BuildInlineNoticeBadge(
                "Spring overshoots are softened while Respect System Reduced Motion is enabled.",
                isWarning: true));
        }

        timingBody.Children.Add(BuildToggleRow(
            "Respect system reduced motion",
            "Disable spring overshoots when Windows animations are turned off.",
            d.Animation.RespectSystemReducedMotion,
            on =>
            {
                _vm.UpdateDraft(cfg => cfg with { Animation = cfg.Animation with { RespectSystemReducedMotion = on } });
                RebuildMotionTab();
            }));

        springCard.VerticalAlignment = VerticalAlignment.Stretch;
        timingCard.VerticalAlignment = VerticalAlignment.Stretch;
        TabMotion.Children.Add(BuildTwoColGrid(springCard, timingCard, 12));
    }

    // ------------------------------------------------------------------
    // Tab 7: Advanced
    // ------------------------------------------------------------------
    private void RebuildAdvancedTab()
    {
        TabAdvanced.Children.Clear();
        RunicConfig d = _vm.Draft;

        TabAdvanced.Children.Add(BuildPageHeader(
            "Advanced",
            "Startup integration, global hotkeys, storage paths, diagnostics, presets, and raw config inspection."));

        // Row 1: Startup & Global Hotkeys | Paths & Storage
        Border startCard = BuildCard(out StackPanel startBody, marginBottom: 0);
        startBody.Children.Add(BuildCardHeading("Startup & Integration"));
        startBody.Children.Add(BuildToggleRow("Launch at Windows startup", "Start Runic automatically on user sign-in.", d.General.StartWithWindows,
            on => _vm.UpdateDraft(cfg => cfg with { General = cfg.General with { StartWithWindows = on } })));
        startBody.Children.Add(BuildToggleRow("Show system tray icon", "Display the Runic tray icon for quick actions.", d.General.ShowTrayIcon,
            on => _vm.UpdateDraft(cfg => cfg with { General = cfg.General with { ShowTrayIcon = on } })));

        startBody.Children.Add(new TextBlock
        {
            Text = "Global Hotkeys",
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
            Margin = new Thickness(0, 10, 0, 6),
        });
        IReadOnlyList<HotkeyBindingEntry> hotkeys = _vm.GetAllHotkeyEntries();
        for (int i = 0; i < hotkeys.Count; i++)
        {
            HotkeyBindingEntry hk = hotkeys[i];
            startBody.Children.Add(BuildHotkeyRow(hk.ModuleId, hk.DisplayName, hk.ActionLabel, hk.Gesture, hk.ConflictReason));
        }

        Border pathsCard = BuildCard(out StackPanel pathsBody, marginBottom: 0);
        pathsBody.Children.Add(BuildCardHeading("Paths & Storage"));
        pathsBody.Children.Add(BuildPathRow("Config Directory", _vm.ConfigDirectoryPath, CustomizerIcons.Folder, () => OpenShellPath(_vm.ConfigDirectoryPath)));
        pathsBody.Children.Add(BuildPathRow("Rolling Log File", _vm.LogsFilePath, CustomizerIcons.FileText, () => OpenShellPath(_vm.LogsFilePath)));
        pathsBody.Children.Add(BuildPathRow("Plugins Folder", _vm.PluginsDirectoryPath, CustomizerIcons.Plug, () => OpenShellPath(_vm.PluginsDirectoryPath)));
        pathsBody.Children.Add(BuildPathRow("Custom Fonts", _vm.FontsDirectoryPath, CustomizerIcons.Type, () => OpenShellPath(_vm.FontsDirectoryPath)));

        DockPanel cacheRow = new() { Margin = new Thickness(0, 10, 0, 0) };
        Button clearCacheBtn = new() { Style = (Style)FindResource("GhostButtonStyle"), Content = "Clear Cache" };
        clearCacheBtn.Click += (_, _) =>
        {
            _vm.ClearCache();
            RebuildAdvancedTab();
        };
        DockPanel.SetDock(clearCacheBtn, Dock.Right);
        cacheRow.Children.Add(clearCacheBtn);
        cacheRow.Children.Add(new TextBlock
        {
            Text = $"Local cache: {CustomizerViewModel.FormatBytes(_vm.GetCacheSizeBytes())}",
            FontSize = 12,
            Foreground = (Brush)FindResource("TextSecondaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        });
        pathsBody.Children.Add(cacheRow);

        TabAdvanced.Children.Add(BuildTwoColGrid(startCard, pathsCard, 12));

        // Row 2: Diagnostics & Logging | Preset Management
        Border diagCard = BuildCard(out StackPanel diagBody, marginBottom: 0);
        diagBody.Children.Add(BuildCardHeading("Diagnostics & Logging"));
        diagBody.Children.Add(BuildSegmentedRow(
            "Rolling file log level",
            [("Info", "Info"), ("Debug", "Debug")],
            d.General.LogLevel,
            val => _vm.UpdateDraft(cfg => cfg with { General = cfg.General with { LogLevel = val } })));
        WrapPanel diagBtns = new();
        Button copyReportBtn = new() { Style = (Style)FindResource("GhostButtonStyle"), Content = "Copy Diagnostic Report", Margin = new Thickness(0, 0, 8, 6) };
        copyReportBtn.Click += (_, _) =>
        {
            Clipboard.SetText(_vm.BuildDiagnosticReport());
            ShowToast("Copied diagnostic report to clipboard.", false);
        };
        Button exportBundleBtn = new() { Style = (Style)FindResource("GhostButtonStyle"), Content = "Export Debug Bundle", Margin = new Thickness(0, 0, 0, 6) };
        exportBundleBtn.Click += OnExportDebugBundleClick;
        diagBtns.Children.Add(copyReportBtn);
        diagBtns.Children.Add(exportBundleBtn);
        diagBody.Children.Add(diagBtns);

        Border presetCard = BuildCard(out StackPanel presetBody, marginBottom: 0);
        presetBody.Children.Add(BuildCardHeading("Preset Management"));
        presetBody.Children.Add(new TextBlock
        {
            Text = "Share or back up your entire Runic configuration as a portable JSON file.",
            FontSize = 11.5,
            Foreground = (Brush)FindResource("TextMutedBrush"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10),
        });
        WrapPanel pBtns = new();
        Button importBtn = new() { Style = (Style)FindResource("GhostButtonStyle"), Content = "Import JSON", Margin = new Thickness(0, 0, 8, 6) };
        importBtn.Click += OnImportPresetClick;
        Button exportBtn = new() { Style = (Style)FindResource("GhostButtonStyle"), Content = "Export JSON", Margin = new Thickness(0, 0, 0, 6) };
        exportBtn.Click += OnExportPresetClick;
        pBtns.Children.Add(importBtn);
        pBtns.Children.Add(exportBtn);
        presetBody.Children.Add(pBtns);

        // Visually isolate destructive Reset Defaults below a hairline divider
        presetBody.Children.Add(new Border
        {
            Height = 1,
            Background = (Brush)FindResource("BorderBrushSubtle"),
            Margin = new Thickness(0, 10, 0, 10),
        });
        DockPanel resetRow = new();
        Button resetBtn = new() { Style = (Style)FindResource("DangerButtonStyle"), Content = "Reset Defaults" };
        resetBtn.Click += OnResetDefaultsClick;
        DockPanel.SetDock(resetBtn, Dock.Right);
        resetRow.Children.Add(resetBtn);
        resetRow.Children.Add(new TextBlock
        {
            Text = "Restores factory defaults immediately.",
            FontSize = 11,
            Foreground = (Brush)FindResource("TextMutedBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0),
        });
        presetBody.Children.Add(resetRow);

        diagCard.VerticalAlignment = VerticalAlignment.Stretch;
        presetCard.VerticalAlignment = VerticalAlignment.Stretch;
        TabAdvanced.Children.Add(BuildTwoColGrid(diagCard, presetCard, 12));

        // Row 3: Rendering Backend & Native Engine Seams (Read-Only)
        Border engineCard = BuildCard(out StackPanel engineBody);
        engineBody.Children.Add(BuildCardHeading("Rendering Backend & Native Engine Seams"));
        Brush lblBrush = (Brush)FindResource("TextMutedBrush");
        Brush valBrush = (Brush)FindResource("TextPrimaryBrush");
        engineBody.Children.Add(BuildReadOnlyRow("Active Backend", $"{d.Rendering.Backend} (UpdateLayeredWindowIndirect)", lblBrush, valBrush));
        IReadOnlyList<EngineStatusEntry> engines = _vm.GetEngineStatuses();
        for (int i = 0; i < engines.Count; i++)
        {
            EngineStatusEntry eng = engines[i];
            engineBody.Children.Add(BuildReadOnlyRow(
                eng.DisplayName,
                $"{eng.BackendName} · {(eng.IsAvailable ? "Available" : "Stub")}",
                lblBrush,
                valBrush));
        }

        TabAdvanced.Children.Add(engineCard);

        // Row 4: Collapsible config.json Inspector
        Border inspectorCard = BuildCard(out StackPanel inspBody);
        DockPanel inspHdr = new();
        StackPanel inspRight = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        Border validPill = new()
        {
            Background = (Brush)FindResource("MossSoftBrush"),
            BorderBrush = (Brush)FindResource("MossBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8, 2, 8, 2),
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = "Valid JSON",
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("MossGlowBrush"),
            },
        };
        inspRight.Children.Add(validPill);

        Button toggleInsp = new()
        {
            Style = (Style)FindResource("GhostButtonStyle"),
            Content = _configInspectorOpen ? "Hide" : "Inspect JSON",
            Padding = new Thickness(10, 4, 10, 4),
            FontSize = 11.5,
        };
        toggleInsp.Click += (_, _) =>
        {
            _configInspectorOpen = !_configInspectorOpen;
            RebuildAdvancedTab();
        };
        inspRight.Children.Add(toggleInsp);
        DockPanel.SetDock(inspRight, Dock.Right);
        inspHdr.Children.Add(inspRight);

        StackPanel inspTitleRow = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        inspTitleRow.Children.Add(BuildAmberDiamond(6));
        inspTitleRow.Children.Add(new TextBlock
        {
            Text = "CONFIG.JSON INSPECTOR",
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextSecondaryBrush"),
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        });
        inspHdr.Children.Add(inspTitleRow);
        inspBody.Children.Add(inspHdr);

        if (_configInspectorOpen)
        {
            string formatted = _vm.GetFormattedDraftJson();
            StackPanel actions = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 8) };
            Button copyJsonBtn = new() { Style = (Style)FindResource("AmberOutlineButtonStyle"), Content = "Copy JSON", Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 8, 0) };
            copyJsonBtn.Click += (_, _) =>
            {
                Clipboard.SetText(formatted);
                ShowToast("Copied draft config.json to clipboard.", false);
            };
            actions.Children.Add(copyJsonBtn);
            inspBody.Children.Add(actions);

            TextBox jsonBox = new()
            {
                Style = (Style)FindResource("DarkTextBoxStyle"),
                Text = formatted,
                IsReadOnly = true,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 11.5,
                MaxHeight = 280,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                AcceptsReturn = true,
            };
            inspBody.Children.Add(jsonBox);
        }

        TabAdvanced.Children.Add(inspectorCard);
    }

    private Border BuildPathRow(string label, string path, Geometry icon, Action onOpen)
    {
        Border row = new()
        {
            CornerRadius = new CornerRadius(8),
            Background = (Brush)FindResource("InputBgBrush"),
            BorderBrush = (Brush)FindResource("BorderBrushSubtle"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 7, 10, 7),
            Margin = new Thickness(0, 0, 0, 6),
        };
        DockPanel dp = new();
        Button openBtn = new() { Style = (Style)FindResource("GhostButtonStyle"), Content = "Open", Padding = new Thickness(8, 3, 8, 3), FontSize = 11 };
        openBtn.Click += (_, _) => onOpen();
        DockPanel.SetDock(openBtn, Dock.Right);
        dp.Children.Add(openBtn);

        FrameworkElement ico = CustomizerIcons.Create(icon, 16, (Brush)FindResource("AccentBrush"), 1.65);
        ico.Margin = new Thickness(0, 0, 10, 0);
        DockPanel.SetDock(ico, Dock.Left);
        dp.Children.Add(ico);

        StackPanel meta = new() { Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        meta.Children.Add(new TextBlock { Text = label, FontSize = 12, FontWeight = FontWeights.Medium, Foreground = (Brush)FindResource("TextPrimaryBrush") });
        meta.Children.Add(new TextBlock { Text = path, FontSize = 10.5, Foreground = (Brush)FindResource("TextMutedBrush"), TextTrimming = TextTrimming.CharacterEllipsis });
        dp.Children.Add(meta);
        row.Child = dp;
        return row;
    }

    private void OpenShellPath(string path)
    {
        try
        {
            string target = path;
            if (!Directory.Exists(target) && !File.Exists(target))
            {
                string? dir = Path.GetDirectoryName(target);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                    target = dir;
                }
            }

            _ = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            ShowToast($"Could not open path: {ex.Message}", true);
        }
    }

    private async void OnImportPresetClick(object sender, RoutedEventArgs e)
    {
        OpenFileDialog dlg = new()
        {
            Title = "Import Runic Preset JSON",
            Filter = "JSON files (*.json)|*.json",
            CheckFileExists = true,
        };
        if (dlg.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dlg.FileName))
        {
            await _vm.ImportPresetAsync(dlg.FileName).ConfigureAwait(true);
        }
    }

    private async void OnExportPresetClick(object sender, RoutedEventArgs e)
    {
        SaveFileDialog dlg = new()
        {
            Title = "Export Runic Preset JSON",
            Filter = "JSON files (*.json)|*.json",
            FileName = "runic-preset.json",
        };
        if (dlg.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dlg.FileName))
        {
            await _vm.ExportPresetAsync(dlg.FileName).ConfigureAwait(true);
        }
    }

    private async void OnExportDebugBundleClick(object sender, RoutedEventArgs e)
    {
        SaveFileDialog dlg = new()
        {
            Title = "Export Runic Debug Bundle",
            Filter = "Text report (*.txt)|*.txt",
            FileName = "runic-debug-bundle.txt",
        };
        if (dlg.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dlg.FileName))
        {
            await _vm.ExportDebugBundleAsync(dlg.FileName).ConfigureAwait(true);
        }
    }

    private async void OnResetDefaultsClick(object sender, RoutedEventArgs e)
    {
        await _vm.ResetToDefaultsAsync().ConfigureAwait(true);
    }

    private static GradientConfig EnsureTwoStops(GradientConfig? source)
    {
        if (source is not null && source.Stops.Count >= 2)
        {
            return source;
        }

        return new GradientConfig
        {
            Enabled = source?.Enabled ?? false,
            AngleDegrees = source?.AngleDegrees ?? 135f,
            Stops =
            [
                new GradientStopConfig { Offset = 0f, ColorHex = "#252A27" },
                new GradientStopConfig { Offset = 1f, ColorHex = "#111412" },
            ],
        };
    }

    private Border BuildInlineNoticeBadge(string text, bool isWarning = false)
    {
        Brush bg = isWarning
            ? (Brush)FindResource("AccentSoftBrush")
            : (Brush)FindResource("InputBgBrush");
        Brush stroke = isWarning
            ? (Brush)FindResource("AccentBorderBrush")
            : (Brush)FindResource("BorderBrushSubtle");
        Brush fg = isWarning
            ? (Brush)FindResource(_isLightMode ? "AccentBrush" : "AccentHighlightBrush")
            : (Brush)FindResource("TextMutedBrush");

        return new Border
        {
            CornerRadius = new CornerRadius(7),
            Background = bg,
            BorderBrush = stroke,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 5, 8, 5),
            Margin = new Thickness(0, -2, 0, 8),
            Child = new TextBlock
            {
                Text = text,
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
                Foreground = fg,
            },
        };
    }
}
