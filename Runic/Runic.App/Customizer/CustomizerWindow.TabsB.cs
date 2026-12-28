using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Microsoft.Win32;
using Runic.Config.Schema;
using Runic.Core.Contracts;
using Runic.Core.Models;
using Runic.Rendering.Painting;
using GradientStop = System.Windows.Media.GradientStop;

namespace Runic.App.Customizer;

public sealed partial class CustomizerWindow
{
    private bool _paletteTokensOpen;

    // ------------------------------------------------------------------
    // Tab 4: Themes & Glass (Matches Approved Stone Core HTML)
    // ------------------------------------------------------------------
    private void RebuildThemesTab()
    {
        TabThemes.Children.Clear();
        RunicConfig d = _vm.Draft;

        // Header Row: Title/Desc left, Refresh Accent button right
        Button refreshAccentBtn = new()
        {
            Style = (Style)FindResource("GhostButtonStyle"),
            Content = "Refresh Accent",
            Height = 32,
            Padding = new Thickness(12, 0, 12, 0),
        };
        refreshAccentBtn.Click += (_, _) => _vm.RefreshAdaptiveAccent();
        TabThemes.Children.Add(BuildTabHeaderWithTrailing(
            "Themes & Glass",
            "Sync system accents, explore built-in palettes, and sculpt surface gradients and type.",
            refreshAccentBtn));

        // 1. Compact Adaptive Sync Plaque (2-col)
        Border syncCard = BuildCard(out StackPanel syncBody, marginBottom: 16);
        syncCard.Padding = new Thickness(16, 12, 16, 12);
        DockPanel wpRow = BuildToggleRow(
            "Follow Wallpaper Accent",
            "Sample dominant tone on wallpaper changes",
            d.Appearance.FollowWallpaperAccent,
            on =>
            {
                _vm.UpdateDraft(cfg => cfg with { Appearance = cfg.Appearance with { FollowWallpaperAccent = on } });
                RebuildThemesTab();
            });
        wpRow.Margin = new Thickness(0, 2, 0, 2);

        DockPanel winRow = BuildToggleRow(
            "Follow Windows Accent",
            "Inherit DWM shell accent preference",
            d.Appearance.FollowWindowsAccent,
            on =>
            {
                _vm.UpdateDraft(cfg => cfg with { Appearance = cfg.Appearance with { FollowWindowsAccent = on } });
                RebuildThemesTab();
            });
        winRow.Margin = new Thickness(0, 2, 0, 2);

        Grid syncGrid = BuildTwoColGrid(wpRow, winRow, 24);
        syncGrid.Margin = new Thickness(0);
        syncBody.Children.Add(syncGrid);
        if (d.Appearance.FollowWallpaperAccent && d.Appearance.FollowWindowsAccent)
        {
            Border conflictBadge = BuildInlineNoticeBadge(
                "Both enabled: Windows Accent drives controls; Wallpaper drives glass surface tint.",
                isWarning: true);
            conflictBadge.Margin = new Thickness(0, 8, 0, 0);
            syncBody.Children.Add(conflictBadge);
        }

        TabThemes.Children.Add(syncCard);

        // 2. THEME GALLERY Header with inline Customizer Theme dropdown + View More (N)
        StackPanel galleryTrailing = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        galleryTrailing.Children.Add(new TextBlock
        {
            Text = "Customizer Theme",
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextMutedBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 7, 0),
        });

        ComboBox czThemeCombo = new()
        {
            Style = (Style)FindResource("DarkComboBoxStyle"),
            Height = 28,
            MinWidth = 148,
            FontSize = 11.5,
            Padding = new Thickness(8, 2, 8, 2),
            Margin = new Thickness(0, 0, 8, 0),
        };
        string[] czOptions = ["Stone Core", "Light Parchment-Stone", "Follow Bar Theme"];
        int czSelIdx = 0;
        for (int i = 0; i < czOptions.Length; i++)
        {
            czThemeCombo.Items.Add(czOptions[i]);
            if (string.Equals(czOptions[i], _vm.Preferences.CustomizerTheme, StringComparison.OrdinalIgnoreCase))
            {
                czSelIdx = i;
            }
        }

        czThemeCombo.SelectedIndex = czSelIdx;
        czThemeCombo.SelectionChanged += (_, _) =>
        {
            if (czThemeCombo.SelectedIndex >= 0 && czThemeCombo.SelectedIndex < czOptions.Length)
            {
                _vm.SetCustomizerTheme(czOptions[czThemeCombo.SelectedIndex]);
            }
        };
        galleryTrailing.Children.Add(czThemeCombo);

        int remainingCount = Math.Max(0, ThemeCatalog.All.Count - 8);
        Button toggleMoreBtn = new()
        {
            Style = (Style)FindResource("GhostButtonStyle"),
            Content = _showAllThemes
                ? "Show Less"
                : string.Create(CultureInfo.InvariantCulture, $"View More ({remainingCount})"),
            Height = 28,
            Padding = new Thickness(10, 0, 10, 0),
            FontSize = 11.5,
        };
        toggleMoreBtn.Click += (_, _) =>
        {
            _showAllThemes = !_showAllThemes;
            RebuildThemesTab();
        };
        galleryTrailing.Children.Add(toggleMoreBtn);
        TabThemes.Children.Add(BuildCardHeading("Theme Gallery", trailing: galleryTrailing));

        // 4-Column Theme Gallery Grid with 12x12 ringed swatch dots (Stone Core featured first)
        int visibleCount = _showAllThemes ? ThemeCatalog.All.Count : Math.Min(8, ThemeCatalog.All.Count);
        for (int rowStart = 0; rowStart < visibleCount; rowStart += 4)
        {
            UIElement[] cells = new UIElement[4];
            for (int col = 0; col < 4; col++)
            {
                int idx = rowStart + col;
                cells[col] = idx < visibleCount
                    ? BuildThemeSwatchCard(ThemeCatalog.All[idx], d.Appearance.ThemePresetId)
                    : new Border();
            }

            TabThemes.Children.Add(BuildFourColGrid(cells[0], cells[1], cells[2], cells[3], 10, 10));
        }

        // 3. 2-Column Row: SURFACE & BACKDROP | GRADIENT BAR EDITOR
        Border surfaceCard = BuildCard(out StackPanel surfaceBody, marginBottom: 0);
        surfaceCard.Padding = new Thickness(16, 15, 16, 15);
        surfaceBody.Children.Add(BuildCardHeading("Surface & Backdrop"));
        surfaceBody.Children.Add(BuildSliderRow("Glass Opacity", d.Appearance.SurfaceOpacity * 100.0, 20, 100, 1, "%", true,
            v => _vm.UpdateDraft(cfg => cfg with { Appearance = cfg.Appearance with { SurfaceOpacity = (float)(v / 100.0) } })));

        FrameworkElement borderOpacityRow = BuildSliderRow("Border Luminosity", d.Appearance.BorderOpacity * 100.0, 0, 60, 1, "%", true,
            v => _vm.UpdateDraft(cfg => cfg with { Appearance = cfg.Appearance with { BorderOpacity = (float)(v / 100.0) } }));
        if (d.Appearance.BorderWidthDip <= 0f)
        {
            borderOpacityRow.IsEnabled = false;
            borderOpacityRow.Opacity = 0.45;
            surfaceBody.Children.Add(borderOpacityRow);
            surfaceBody.Children.Add(BuildInlineNoticeBadge("Border width is 0 dp — border luminosity is dormant."));
        }
        else
        {
            surfaceBody.Children.Add(borderOpacityRow);
        }

        surfaceBody.Children.Add(BuildSegmentedRow(
            "Backdrop Material",
            [("None", "Solid"), ("Frosted", "FrostedNoise"), ("Acrylic", "DwmAcrylic"), ("Mica", "DwmMica")],
            d.Appearance.BackdropMode.ToString(),
            val =>
            {
                if (Enum.TryParse(val, out BackdropMode mode))
                {
                    _vm.UpdateDraft(cfg => cfg with { Appearance = cfg.Appearance with { BackdropMode = mode } });
                }
            }));

        surfaceBody.Children.Add(BuildSliderRow("Border Width", d.Appearance.BorderWidthDip, 0, 3, 0.25, " dp", false,
            v => _vm.UpdateDraft(cfg => cfg with { Appearance = cfg.Appearance with { BorderWidthDip = (float)v } })));
        surfaceBody.Children.Add(BuildSliderRow("Shadow Strength", d.Appearance.ShadowOpacity * 100.0, 0, 60, 1, "%", true,
            v => _vm.UpdateDraft(cfg => cfg with { Appearance = cfg.Appearance with { ShadowOpacity = (float)(v / 100.0) } })));
        surfaceBody.Children.Add(BuildToggleRow("Specular Top Sheen", "Subtle etched highlight along top edge.", d.Appearance.SpecularSheenEnabled,
            on => _vm.UpdateDraft(cfg => cfg with { Appearance = cfg.Appearance with { SpecularSheenEnabled = on } })));
        surfaceBody.Children.Add(BuildToggleRow("Follow System Theme", "Sync light/dark polarity with Windows.", d.Appearance.FollowSystemTheme,
            on =>
            {
                _vm.UpdateDraft(cfg => cfg with { Appearance = cfg.Appearance with { FollowSystemTheme = on } });
                RebuildThemesTab();
            }));

        // Gradient Bar Editor (live preview strip + 3 stop chips + angle slider)
        Border gradCard = BuildCard(out StackPanel gradBody, marginBottom: 0);
        gradCard.Padding = new Thickness(16, 15, 16, 15);
        gradBody.Children.Add(BuildCardHeading("Gradient Bar Editor"));

        GradientConfig sg = EnsureThreeStops(d.Appearance.SurfaceGradient);
        gradBody.Children.Add(BuildToggleRow(
            "Enable Surface Gradient",
            "Blend 3 stops across the bar surface.",
            sg.Enabled,
            on =>
            {
                _vm.UpdateDraft(cfg => cfg with { Appearance = cfg.Appearance with { SurfaceGradient = EnsureThreeStops(cfg.Appearance.SurfaceGradient) with { Enabled = on } } });
                RebuildThemesTab();
            }));

        bool gradControlsActive = sg.Enabled && !d.Appearance.FollowWallpaperAccent;
        if (sg.Enabled && d.Appearance.FollowWallpaperAccent)
        {
            gradBody.Children.Add(BuildInlineNoticeBadge(
                "Paused while Follow Wallpaper Accent is enabled so live wallpaper tint remains visible.",
                isWarning: true));
        }

        // Live Gradient Preview Bar (16px tall)
        Border gradPreviewBar = new()
        {
            Height = 16,
            CornerRadius = new CornerRadius(8),
            BorderBrush = (Brush)FindResource("InputBorderBrush"),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 4, 0, 10),
            Background = BuildGradientPreviewBrush(sg),
            Opacity = gradControlsActive ? 1.0 : 0.45,
        };
        gradBody.Children.Add(gradPreviewBar);

        // 3-Stop Chips Grid ([20x20 swatch] #HEX TextBox)
        Grid stopGrid = new() { Margin = new Thickness(0, 0, 0, 12) };
        stopGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        stopGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        stopGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        stopGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        stopGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        for (int sIdx = 0; sIdx < 3; sIdx++)
        {
            int capturedIdx = sIdx;
            Border chip = BuildGradientStopChip(sg.Stops[sIdx].ColorHex, hex =>
            {
                _vm.UpdateDraft(cfg =>
                {
                    GradientConfig cur = EnsureThreeStops(cfg.Appearance.SurfaceGradient);
                    List<GradientStopConfig> stops = [.. cur.Stops];
                    stops[capturedIdx] = stops[capturedIdx] with { ColorHex = hex };
                    GradientConfig next = cur with { Stops = stops };
                    gradPreviewBar.Background = BuildGradientPreviewBrush(next);
                    return cfg with { Appearance = cfg.Appearance with { SurfaceGradient = next } };
                });
            });
            chip.IsEnabled = gradControlsActive;
            chip.Opacity = gradControlsActive ? 1.0 : 0.45;
            Grid.SetColumn(chip, sIdx * 2);
            stopGrid.Children.Add(chip);
        }

        gradBody.Children.Add(stopGrid);

        FrameworkElement angleRow = BuildSliderRow("Gradient Angle", sg.AngleDegrees, 0, 360, 5, "°", true,
            v => _vm.UpdateDraft(cfg =>
            {
                GradientConfig cur = EnsureThreeStops(cfg.Appearance.SurfaceGradient);
                GradientConfig next = cur with { AngleDegrees = (float)v };
                gradPreviewBar.Background = BuildGradientPreviewBrush(next);
                return cfg with { Appearance = cfg.Appearance with { SurfaceGradient = next } };
            }));
        if (!gradControlsActive)
        {
            angleRow.IsEnabled = false;
            angleRow.Opacity = 0.45;
        }

        gradBody.Children.Add(angleRow);

        // Collapsible Custom Palette Tokens inside Gradient card bottom (keeps default viewport clean!)
        gradBody.Children.Add(new Border
        {
            Height = 1,
            Background = (Brush)FindResource("BorderBrushSubtle"),
            Margin = new Thickness(0, 6, 0, 8),
        });
        Button tokensToggle = new()
        {
            Style = (Style)FindResource("GhostButtonStyle"),
            Content = _paletteTokensOpen ? "▾ Hide Palette Hex Tokens" : "▸ Edit Palette Hex Tokens",
            HorizontalAlignment = HorizontalAlignment.Left,
            FontSize = 11.5,
            Padding = new Thickness(10, 4, 10, 4),
        };
        tokensToggle.Click += (_, _) =>
        {
            _paletteTokensOpen = !_paletteTokensOpen;
            RebuildThemesTab();
        };
        gradBody.Children.Add(tokensToggle);

        if (_paletteTokensOpen)
        {
            bool accentSynced = d.Appearance.FollowWindowsAccent || d.Appearance.FollowWallpaperAccent;
            bool tintSynced = d.Appearance.FollowWallpaperAccent;
            StackPanel tokPanel = new() { Margin = new Thickness(0, 8, 0, 0) };

            FrameworkElement tintRow = BuildColorRow("Surface Tint", d.Appearance.SurfaceTintHex,
                hex => _vm.UpdateDraft(cfg => cfg with { Appearance = cfg.Appearance with { SurfaceTintHex = hex } }));
            if (tintSynced)
            {
                tintRow.IsEnabled = false;
                tintRow.Opacity = 0.48;
            }

            tokPanel.Children.Add(tintRow);
            if (tintSynced)
            {
                tokPanel.Children.Add(BuildInlineNoticeBadge("Overridden by Follow Wallpaper Accent."));
            }

            FrameworkElement accentRow = BuildColorRow("Accent Color", d.Appearance.AccentHex,
                hex => _vm.UpdateDraft(cfg => cfg with { Appearance = cfg.Appearance with { AccentHex = hex } }));
            if (accentSynced)
            {
                accentRow.IsEnabled = false;
                accentRow.Opacity = 0.48;
            }

            tokPanel.Children.Add(accentRow);
            if (accentSynced)
            {
                tokPanel.Children.Add(BuildInlineNoticeBadge(
                    d.Appearance.FollowWindowsAccent ? "Overridden by Follow Windows Accent." : "Overridden by Follow Wallpaper Accent."));
            }

            tokPanel.Children.Add(BuildColorRow("Border Color", d.Appearance.BorderColorHex,
                hex => _vm.UpdateDraft(cfg => cfg with { Appearance = cfg.Appearance with { BorderColorHex = hex } })));
            tokPanel.Children.Add(BuildColorRow("Primary Text", d.Appearance.TextPrimaryHex,
                hex => _vm.UpdateDraft(cfg => cfg with { Appearance = cfg.Appearance with { TextPrimaryHex = hex } })));
            tokPanel.Children.Add(BuildColorRow("Secondary Text", d.Appearance.TextSecondaryHex,
                hex => _vm.UpdateDraft(cfg => cfg with { Appearance = cfg.Appearance with { TextSecondaryHex = hex } })));
            gradBody.Children.Add(tokPanel);
        }

        surfaceCard.VerticalAlignment = VerticalAlignment.Stretch;
        gradCard.VerticalAlignment = VerticalAlignment.Stretch;
        BorderSpacerTop(6, TabThemes);
        TabThemes.Children.Add(BuildTwoColGrid(surfaceCard, gradCard, 12));

        // 4. TYPOGRAPHY Full-Width Plaque — exact 2×2 grid
        Border fontCard = BuildCard(out StackPanel fontBody, marginBottom: 14);
        fontCard.Padding = new Thickness(16, 15, 16, 15);
        fontBody.Children.Add(BuildCardHeading("Typography"));

        Grid typoGrid = new();
        typoGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        typoGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
        typoGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        typoGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        typoGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(12) });
        typoGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Row 0, Col 0: Font Dropdown (Height=36)
        IReadOnlyList<FontEntry> fonts = _vm.GetAvailableFonts();
        ComboBox fontCombo = new()
        {
            Style = (Style)FindResource("DarkComboBoxStyle"),
            Height = 36,
            VerticalAlignment = VerticalAlignment.Center,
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
        Grid.SetRow(fontCombo, 0);
        Grid.SetColumn(fontCombo, 0);
        typoGrid.Children.Add(fontCombo);

        // Row 0, Col 2: Upload Font (.ttf/.otf) (Height=36)
        Button uploadFontBtn = new()
        {
            Style = (Style)FindResource("GhostButtonStyle"),
            Content = "Upload Font (.ttf / .otf)",
            Height = 36,
            HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(14, 0, 14, 0),
        };
        uploadFontBtn.Click += OnUploadFontClick;
        Grid.SetRow(uploadFontBtn, 0);
        Grid.SetColumn(uploadFontBtn, 2);
        typoGrid.Children.Add(uploadFontBtn);

        // Row 2, Col 0: Base Font Size slider
        FrameworkElement sizeCell = BuildSliderRow("Base Font Size", d.Typography.BaseFontSizeDip, 10, 18, 0.5, " dp", false,
            v => _vm.UpdateDraft(cfg => cfg with { Typography = cfg.Typography with { BaseFontSizeDip = (float)v } }));
        sizeCell.Margin = new Thickness(0);
        Grid.SetRow(sizeCell, 2);
        Grid.SetColumn(sizeCell, 0);
        typoGrid.Children.Add(sizeCell);

        // Row 2, Col 2: Tabular Numerals toggle
        DockPanel tabularCell = BuildToggleRow(
            "Tabular Numerals",
            "Keep telemetry and clock digits aligned.",
            d.Typography.UseTabularNumerals,
            on => _vm.UpdateDraft(cfg => cfg with { Typography = cfg.Typography with { UseTabularNumerals = on } }));
        tabularCell.VerticalAlignment = VerticalAlignment.Center;
        tabularCell.Margin = new Thickness(0);
        Grid.SetRow(tabularCell, 2);
        Grid.SetColumn(tabularCell, 2);
        typoGrid.Children.Add(tabularCell);

        fontBody.Children.Add(typoGrid);

        // Compact hairline + Font Weight selector
        fontBody.Children.Add(new Border
        {
            Height = 1,
            Background = (Brush)FindResource("BorderBrushSubtle"),
            Margin = new Thickness(0, 12, 0, 8),
        });
        fontBody.Children.Add(BuildSegmentedRow(
            "Font Weight",
            [("400", "400"), ("500", "500"), ("600", "600"), ("700", "700")],
            d.Typography.FontWeight.ToString(CultureInfo.InvariantCulture),
            val =>
            {
                if (int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int w))
                {
                    _vm.UpdateDraft(cfg => cfg with { Typography = cfg.Typography with { FontWeight = w } });
                }
            }));

        TabThemes.Children.Add(fontCard);
    }

    private Border BuildThemeSwatchCard(ThemeDefinition t, string activeThemeId)
    {
        bool active = string.Equals(activeThemeId, t.Id, StringComparison.OrdinalIgnoreCase);
        bool isStoneCore = string.Equals(t.Id, "stone-core", StringComparison.OrdinalIgnoreCase);

        Border card = new()
        {
            CornerRadius = new CornerRadius(9),
            Background = active ? (Brush)FindResource("AccentSoftBrush") : (Brush)FindResource("CardBgBrush"),
            BorderBrush = active ? (Brush)FindResource("AccentBrush") : (Brush)FindResource("BorderBrushStrong"),
            BorderThickness = new Thickness(active ? 1.5 : 1),
            Padding = new Thickness(12, 10, 12, 10),
            Cursor = Cursors.Hand,
            SnapsToDevicePixels = true,
        };

        StackPanel body = new();

        // 12x12 ringed color swatch dots
        StackPanel dotsRow = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        string thirdDotHex = isStoneCore ? "#65A30D" : t.BorderColorHex;
        string[] dots = [t.SurfaceTintHex, t.AccentHex, thirdDotHex];
        for (int i = 0; i < dots.Length; i++)
        {
            dotsRow.Children.Add(new Border
            {
                Width = 12,
                Height = 12,
                CornerRadius = new CornerRadius(6),
                Background = CreateFrozenBrush(ParseColorOr(dots[i], Color.FromRgb(0x3A, 0x41, 0x3C))),
                BorderBrush = CreateFrozenBrush(t.IsDarkMode
                    ? Color.FromArgb(0x45, 0xFF, 0xFF, 0xFF)
                    : Color.FromArgb(0x40, 0x1B, 0x1E, 0x1A)),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 5, 0),
            });
        }

        body.Children.Add(dotsRow);
        body.Children.Add(new TextBlock
        {
            Text = t.Name,
            FontSize = 12.5,
            FontWeight = FontWeights.Bold,
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        body.Children.Add(new TextBlock
        {
            Text = isStoneCore
                ? "Featured · Slate & Ember"
                : (t.IsDarkMode ? "Built-in · Dark" : "Built-in · Light"),
            FontSize = 10.5,
            Foreground = isStoneCore && active
                ? (Brush)FindResource(_isLightMode ? "AccentBrush" : "AccentHighlightBrush")
                : (Brush)FindResource("TextMutedBrush"),
            Margin = new Thickness(0, 1, 0, 0),
        });

        card.Child = body;
        card.MouseLeftButtonUp += (_, _) =>
        {
            _vm.ApplyThemeDefinition(t);
            if (string.Equals(_vm.Preferences.CustomizerTheme, "Follow Bar Theme", StringComparison.OrdinalIgnoreCase))
            {
                ApplyCustomizerTheme(_vm.Preferences.CustomizerTheme, _vm.Draft);
            }

            RebuildThemesTab();
        };
        return card;
    }

    private Border BuildGradientStopChip(string hex, Action<string> onValidHex)
    {
        Border chip = new()
        {
            CornerRadius = new CornerRadius(7),
            Background = (Brush)FindResource("InputBgBrush"),
            BorderBrush = (Brush)FindResource("InputBorderBrush"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6, 4, 6, 4),
        };
        DockPanel dp = new();
        Border swatch = new()
        {
            Width = 20,
            Height = 20,
            CornerRadius = new CornerRadius(4),
            Background = CreateFrozenBrush(ParseColorOr(hex, Color.FromRgb(0xF5, 0x9E, 0x0B))),
            BorderBrush = CreateFrozenBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 7, 0),
        };
        DockPanel.SetDock(swatch, Dock.Left);
        dp.Children.Add(swatch);

        TextBox tb = new()
        {
            Text = hex.ToUpperInvariant(),
            FontFamily = new FontFamily("Consolas, Segoe UI Variable Text"),
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
            CaretBrush = (Brush)FindResource("AccentBrush"),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            VerticalContentAlignment = VerticalAlignment.Center,
            MaxLength = 9,
        };
        tb.TextChanged += (_, _) =>
        {
            string candidate = tb.Text.Trim();
            if (CustomizerViewModel.IsValidHex(candidate))
            {
                swatch.Background = CreateFrozenBrush(ParseColorOr(candidate, Color.FromRgb(0xF5, 0x9E, 0x0B)));
                onValidHex(candidate);
            }
        };
        dp.Children.Add(tb);
        chip.Child = dp;
        return chip;
    }

    private static LinearGradientBrush BuildGradientPreviewBrush(GradientConfig sg)
    {
        double rad = (sg.AngleDegrees - 90.0) * Math.PI / 180.0;
        double dx = Math.Cos(rad) * 0.5;
        double dy = Math.Sin(rad) * 0.5;
        LinearGradientBrush lgb = new()
        {
            StartPoint = new Point(0.5 - dx, 0.5 - dy),
            EndPoint = new Point(0.5 + dx, 0.5 + dy),
        };
        for (int i = 0; i < sg.Stops.Count; i++)
        {
            GradientStopConfig st = sg.Stops[i];
            lgb.GradientStops.Add(new GradientStop(ParseColorOr(st.ColorHex, Color.FromRgb(0xF5, 0x9E, 0x0B)), Math.Clamp(st.Offset, 0f, 1f)));
        }

        lgb.Freeze();
        return lgb;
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
    // Tab 5: Behavior (Fixes OLED AppBar Precedence + Tray & Startup Plaque)
    // ------------------------------------------------------------------
    private void RebuildBehaviorTab()
    {
        TabBehavior.Children.Clear();
        RunicConfig d = _vm.Draft;
        bool reservesTop = d.General.AnchorMode == BarAnchorMode.DockedAppBar;
        bool oledEnabled = d.General.OledHoverOnly.Enabled;
        bool oledEffective = oledEnabled && !reservesTop;

        TabBehavior.Children.Add(BuildPageHeader(
            "Behavior",
            "Control AppBar reservation, OLED auto-hide protection, monitors, and tray startup rules."));

        // 2-Column Top Row: Placement & Reservation | OLED Hover-Only Protection
        Border placeCard = BuildCard(out StackPanel placeBody, marginBottom: 0);
        placeCard.Padding = new Thickness(16, 15, 16, 15);
        placeBody.Children.Add(BuildCardHeading("Placement & Reservation"));
        placeBody.Children.Add(BuildSegmentedRow(
            string.Empty,
            [("Reserve Top Space (AppBar)", "DockedAppBar"), ("Float Over Windows", "FloatingPill")],
            d.General.AnchorMode.ToString(),
            val =>
            {
                if (Enum.TryParse(val, out BarAnchorMode mode))
                {
                    _vm.UpdateDraft(cfg => cfg with { General = cfg.General with { AnchorMode = mode } });
                    RebuildBehaviorTab();
                }
            }));

        FrameworkElement bottomGapRow = BuildSliderRow(
            "Bottom Gap",
            d.General.BottomGapDip,
            0,
            24,
            1,
            " dp",
            true,
            v => _vm.UpdateDraft(cfg => cfg with { General = cfg.General with { BottomGapDip = (float)v } }));
        if (!reservesTop)
        {
            bottomGapRow.IsEnabled = false;
            bottomGapRow.Opacity = 0.45;
            placeBody.Children.Add(bottomGapRow);
            placeBody.Children.Add(BuildInlineNoticeBadge("Only applies when Reserve Top Space (AppBar) is selected."));
        }
        else
        {
            placeBody.Children.Add(bottomGapRow);
        }

        DockPanel monitorRow = new() { Margin = new Thickness(0, 2, 0, 12) };
        ComboBox monitorCombo = new()
        {
            Style = (Style)FindResource("DarkComboBoxStyle"),
            MinWidth = 178,
            Height = 32,
        };
        (string Display, MonitorTargetMode Mode)[] monitors =
        [
            ("Primary Display", MonitorTargetMode.Primary),
            ("All Monitors", MonitorTargetMode.AllMonitors),
            ("Active Cursor Display", MonitorTargetMode.CursorMonitor),
        ];
        int monIdx = 0;
        for (int i = 0; i < monitors.Length; i++)
        {
            monitorCombo.Items.Add(monitors[i].Display);
            if (monitors[i].Mode == d.General.MonitorTarget)
            {
                monIdx = i;
            }
        }

        monitorCombo.SelectedIndex = monIdx;
        monitorCombo.SelectionChanged += (_, _) =>
        {
            if (monitorCombo.SelectedIndex >= 0 && monitorCombo.SelectedIndex < monitors.Length)
            {
                MonitorTargetMode target = monitors[monitorCombo.SelectedIndex].Mode;
                _vm.UpdateDraft(cfg => cfg with { General = cfg.General with { MonitorTarget = target } });
            }
        };
        DockPanel.SetDock(monitorCombo, Dock.Right);
        monitorRow.Children.Add(monitorCombo);
        monitorRow.Children.Add(new TextBlock
        {
            Text = "Monitor Target",
            FontSize = 12,
            FontWeight = FontWeights.Medium,
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        });
        placeBody.Children.Add(monitorRow);

        placeBody.Children.Add(BuildToggleRow(
            "Always on Top",
            "Keep bar above normal desktop windows.",
            d.General.AlwaysOnTop,
            on =>
            {
                _vm.UpdateDraft(cfg => cfg with { General = cfg.General with { AlwaysOnTop = on } });
                RebuildBehaviorTab();
            }));
        placeBody.Children.Add(BuildToggleRow(
            "Hide in Fullscreen",
            "Suspend drawing for exclusive/borderless games.",
            d.General.HideInFullscreen,
            on => _vm.UpdateDraft(cfg => cfg with { General = cfg.General with { HideInFullscreen = on } })));
        if (!d.General.AlwaysOnTop && d.General.HideInFullscreen)
        {
            placeBody.Children.Add(BuildInlineNoticeBadge("When Always on Top is off, fullscreen apps already cover the bar."));
        }

        placeBody.Children.Add(BuildToggleRow(
            "Pause on Battery Saver",
            "Throttle telemetry intervals when saver activates.",
            d.General.PauseOnBatterySaver,
            on => _vm.UpdateDraft(cfg => cfg with { General = cfg.General with { PauseOnBatterySaver = on } })));

        // Right Card: OLED Hover-Only Protection
        Border oledCard = BuildCard(out StackPanel oledBody, marginBottom: 0);
        oledCard.Padding = new Thickness(16, 15, 16, 15);
        oledBody.Children.Add(BuildCardHeading("OLED Hover-Only Protection"));
        oledBody.Children.Add(BuildToggleRow(
            "Enable OLED Auto-Hide",
            "Retract bar until cursor enters top edge strip.",
            oledEnabled,
            on =>
            {
                _vm.UpdateDraft(cfg => cfg with { General = cfg.General with { OledHoverOnly = cfg.General.OledHoverOnly with { Enabled = on } } });
                RebuildBehaviorTab();
            }));

        FrameworkElement triggerRow = BuildSliderRow("Trigger Strip Height", d.General.OledHoverOnly.TriggerHeightPx, 2, 12, 1, " px", true,
            v => _vm.UpdateDraft(cfg => cfg with { General = cfg.General with { OledHoverOnly = cfg.General.OledHoverOnly with { TriggerHeightPx = (int)Math.Round(v) } } }));
        FrameworkElement revealRow = BuildSliderRow("Reveal Delay", d.General.OledHoverOnly.RevealDelayMs, 0, 1000, 10, " ms", true,
            v => _vm.UpdateDraft(cfg => cfg with { General = cfg.General with { OledHoverOnly = cfg.General.OledHoverOnly with { RevealDelayMs = (int)Math.Round(v) } } }));
        FrameworkElement hideRow = BuildSliderRow("Hide Delay", d.General.OledHoverOnly.HideDelayMs, 200, 6000, 50, " ms", true,
            v => _vm.UpdateDraft(cfg => cfg with { General = cfg.General with { OledHoverOnly = cfg.General.OledHoverOnly with { HideDelayMs = (int)Math.Round(v) } } }));

        // Visually dim & disable dormant sliders whenever OFF OR overridden by AppBar reservation
        if (!oledEffective)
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

        // Rule precedence diamond-gem notice matching all 4 HTML states
        string ruleText;
        bool isRuleWarning;
        if (oledEnabled && reservesTop)
        {
            ruleText = "Reserve Top Space (AppBar) overrides OLED Auto-Hide — switch to Float Over Windows to activate.";
            isRuleWarning = true;
        }
        else if (oledEffective)
        {
            ruleText = "OLED Auto-Hide active — bar floats and retracts after hide delay.";
            isRuleWarning = false;
        }
        else if (reservesTop)
        {
            ruleText = "AppBar reservation active — OLED auto-hide is currently dormant.";
            isRuleWarning = false;
        }
        else
        {
            ruleText = "Floating overlay mode — enable OLED Auto-Hide to activate edge-hover retraction.";
            isRuleWarning = false;
        }

        oledBody.Children.Add(BuildRulePrecedenceNote(ruleText, isRuleWarning, oledEffective));

        placeCard.VerticalAlignment = VerticalAlignment.Stretch;
        oledCard.VerticalAlignment = VerticalAlignment.Stretch;
        TabBehavior.Children.Add(BuildTwoColGrid(placeCard, oledCard, 12));

        // Full-Width Baseline-Locked TRAY & STARTUP Plaque
        Border trayCard = BuildCard(out StackPanel trayBody, marginBottom: 14);
        trayCard.Padding = new Thickness(16, 15, 16, 15);
        trayBody.Children.Add(BuildCardHeading("Tray & Startup"));

        Grid trayGrid = new();
        trayGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        trayGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        trayGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        trayGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        trayGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        DockPanel startToggle = BuildToggleRow(
            "Launch at Windows Sign-In",
            "Start minimized to tray before desktop settles.",
            d.General.StartWithWindows,
            on => _vm.UpdateDraft(cfg => cfg with { General = cfg.General with { StartWithWindows = on } }));
        DockPanel trayToggle = BuildToggleRow(
            "Show System Tray Icon",
            "Display the Runic tray icon for quick actions.",
            d.General.ShowTrayIcon,
            on => _vm.UpdateDraft(cfg => cfg with { General = cfg.General with { ShowTrayIcon = on } }));

        Grid.SetRow(startToggle, 0);
        Grid.SetColumn(startToggle, 0);
        Grid.SetRow(trayToggle, 0);
        Grid.SetColumn(trayToggle, 2);
        trayGrid.Children.Add(startToggle);
        trayGrid.Children.Add(trayToggle);

        TextBlock trayHint = new()
        {
            Text = "Tray icon uses crisp 16 px & 24 px vector cuts.",
            FontSize = 11.5,
            Foreground = (Brush)FindResource("TextMutedBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 4, 0, 2),
        };
        Grid.SetRow(trayHint, 1);
        Grid.SetColumn(trayHint, 0);
        Grid.SetColumnSpan(trayHint, 3);
        trayGrid.Children.Add(trayHint);

        trayBody.Children.Add(trayGrid);
        TabBehavior.Children.Add(trayCard);
    }

    private Border BuildRulePrecedenceNote(string bodyText, bool isWarning, bool isMossActive)
    {
        Border note = new()
        {
            CornerRadius = new CornerRadius(7),
            Background = isWarning ? (Brush)FindResource("AccentSoftBrush") : (Brush)FindResource("InputBgBrush"),
            BorderBrush = isWarning ? (Brush)FindResource("AccentBorderBrush") : (Brush)FindResource("BorderBrushSubtle"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 4, 0, 0),
        };
        DockPanel dp = new();
        Rectangle gem = BuildDiamond(6, isMossActive ? "MossGlowBrush" : "AccentBrush");
        gem.VerticalAlignment = VerticalAlignment.Top;
        gem.Margin = new Thickness(0, 4, 9, 0);
        DockPanel.SetDock(gem, Dock.Left);
        dp.Children.Add(gem);

        TextBlock tb = new()
        {
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Foreground = isWarning
                ? (Brush)FindResource(_isLightMode ? "AccentBrush" : "AccentHighlightBrush")
                : (Brush)FindResource("TextSecondaryBrush"),
        };
        tb.Inlines.Add(new Run("Rule precedence: ") { FontWeight = FontWeights.SemiBold, Foreground = (Brush)FindResource("TextPrimaryBrush") });
        tb.Inlines.Add(new Run(bodyText));
        dp.Children.Add(tb);
        note.Child = dp;
        return note;
    }

    // ------------------------------------------------------------------
    // Tab 6: Motion (Live Spring Curve Plot + IDLE · 0 FPS Badge)
    // ------------------------------------------------------------------
    private void RebuildMotionTab()
    {
        TabMotion.Children.Clear();
        RunicConfig d = _vm.Draft;

        // Header Row with right-aligned IDLE · 0 FPS moss badge
        Border idleBadge = new()
        {
            Background = (Brush)FindResource("MossSoftBrush"),
            BorderBrush = (Brush)FindResource("MossBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(10, 4, 10, 4),
            VerticalAlignment = VerticalAlignment.Center,
        };
        StackPanel idleRow = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        Rectangle idleGem = BuildMossDiamond(6);
        idleGem.Margin = new Thickness(0, 0, 7, 0);
        idleRow.Children.Add(idleGem);
        idleRow.Children.Add(new TextBlock
        {
            Text = "IDLE · 0 FPS",
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            FontFamily = new FontFamily("Consolas, Segoe UI Variable Text"),
            Foreground = (Brush)FindResource("MossGlowBrush"),
        });
        idleBadge.Child = idleRow;

        TabMotion.Children.Add(BuildTabHeaderWithTrailing(
            "Motion",
            "Dial spring physics and frame budgets while keeping idle rendering at 0 FPS.",
            idleBadge));

        // Pre-allocate live curve plot & readout elements so slider drags update in real time without rebuilding the tab
        Canvas curveCanvas = new() { Width = 320, Height = 156, SnapsToDevicePixels = false };
        TextBlock dampingReadoutText = new()
        {
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            FontFamily = new FontFamily("Consolas, Segoe UI Variable Text"),
            Foreground = (Brush)FindResource(_isLightMode ? "AccentBrush" : "AccentHighlightBrush"),
        };
        TextBlock settleReadoutText = new()
        {
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            FontFamily = new FontFamily("Consolas, Segoe UI Variable Text"),
            Foreground = (Brush)FindResource("MossGlowBrush"),
        };

        void RefreshCurve() => UpdateSpringCurvePlot(curveCanvas, dampingReadoutText, settleReadoutText, _vm.Draft.Animation);

        // Left Card: SPRING PHYSICS
        Border springCard = BuildCard(out StackPanel springBody, marginBottom: 0);
        springCard.Padding = new Thickness(16, 15, 16, 15);
        springBody.Children.Add(BuildCardHeading("Spring Physics"));
        springBody.Children.Add(BuildSliderRow("Stiffness", d.Animation.SpringStiffness, 100, 900, 10, "", true,
            v =>
            {
                _vm.UpdateDraft(cfg => cfg with { Animation = cfg.Animation with { SpringStiffness = (float)v } });
                RefreshCurve();
            }));
        springBody.Children.Add(BuildSliderRow("Damping", d.Animation.SpringDamping, 8, 80, 1, "", true,
            v =>
            {
                _vm.UpdateDraft(cfg => cfg with { Animation = cfg.Animation with { SpringDamping = (float)v } });
                RefreshCurve();
            }));
        springBody.Children.Add(BuildSliderRow("Mass", d.Animation.SpringMass, 0.2, 4.0, 0.1, "", false,
            v =>
            {
                _vm.UpdateDraft(cfg => cfg with { Animation = cfg.Animation with { SpringMass = (float)v } });
                RefreshCurve();
            }));
        springBody.Children.Add(BuildToggleRow(
            "Respect System Reduced Motion",
            "Snap popovers immediately when Windows reduces motion.",
            d.Animation.RespectSystemReducedMotion,
            on =>
            {
                _vm.UpdateDraft(cfg => cfg with { Animation = cfg.Animation with { RespectSystemReducedMotion = on } });
                RebuildMotionTab();
            }));
        if (d.Animation.RespectSystemReducedMotion)
        {
            springBody.Children.Add(BuildInlineNoticeBadge(
                "Spring overshoots are softened while Respect System Reduced Motion is enabled.",
                isWarning: true));
        }

        // Right Card: CURVE & BOUNCE GAUGE
        Border gaugeCard = BuildCard(out StackPanel gaugeBody, marginBottom: 0);
        gaugeCard.Padding = new Thickness(16, 15, 16, 15);
        gaugeBody.Children.Add(BuildCardHeading("Curve & Bounce Gauge"));

        Border motionWell = new()
        {
            CornerRadius = new CornerRadius(9),
            Background = (Brush)FindResource("InputBgBrush"),
            BorderBrush = (Brush)FindResource("BorderBrushSubtle"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 0, 0, 12),
        };
        StackPanel wellStack = new();
        Viewbox curveBox = new()
        {
            Stretch = Stretch.Uniform,
            MaxHeight = 160,
            Child = curveCanvas,
            Margin = new Thickness(0, 0, 0, 8),
        };
        wellStack.Children.Add(curveBox);

        // Bounce track + forged-amber puck
        Border bounceStage = new()
        {
            Height = 36,
            CornerRadius = new CornerRadius(18),
            Background = (Brush)FindResource("CardBgBrush"),
            BorderBrush = (Brush)FindResource("BorderBrushStrong"),
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            Margin = new Thickness(0, 0, 0, 10),
        };
        Border bouncePuck = new()
        {
            Width = 48,
            Height = 18,
            CornerRadius = new CornerRadius(9),
            Background = (Brush)FindResource("EmberGradientBrush"),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0),
            RenderTransform = new TranslateTransform(0, 0),
        };
        bounceStage.Child = bouncePuck;
        wellStack.Children.Add(bounceStage);

        // Live damping ratio + settling readout row
        DockPanel readoutRow = new();
        StackPanel leftRo = new() { Orientation = Orientation.Horizontal };
        leftRo.Children.Add(new TextBlock
        {
            Text = "Damping ratio: ",
            FontSize = 11.5,
            Foreground = (Brush)FindResource("TextMutedBrush"),
        });
        leftRo.Children.Add(dampingReadoutText);

        StackPanel rightRo = new() { Orientation = Orientation.Horizontal };
        rightRo.Children.Add(new TextBlock
        {
            Text = "Settling: ",
            FontSize = 11.5,
            Foreground = (Brush)FindResource("TextMutedBrush"),
        });
        rightRo.Children.Add(settleReadoutText);
        DockPanel.SetDock(rightRo, Dock.Right);
        readoutRow.Children.Add(rightRo);
        readoutRow.Children.Add(leftRo);
        wellStack.Children.Add(readoutRow);

        motionWell.Child = wellStack;
        gaugeBody.Children.Add(motionWell);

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
            double distance = Math.Max(120, bounceStage.ActualWidth - 78);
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
        gaugeBody.Children.Add(testBounceBtn);

        RefreshCurve();

        springCard.VerticalAlignment = VerticalAlignment.Stretch;
        gaugeCard.VerticalAlignment = VerticalAlignment.Stretch;
        TabMotion.Children.Add(BuildTwoColGrid(springCard, gaugeCard, 12));

        // Bottom Full-Width FRAME BUDGET & TRANSITIONS Plaque (baseline-locked 2-col)
        Border frameCard = BuildCard(out StackPanel frameBody, marginBottom: 14);
        frameCard.Padding = new Thickness(16, 15, 16, 15);
        frameBody.Children.Add(BuildCardHeading("Frame Budget & Transitions"));

        Grid frameGrid = new();
        frameGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        frameGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        frameGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        frameGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        frameGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(10) });
        frameGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        FrameworkElement maxHzRow = BuildSliderRow("Max Refresh Cap", d.Animation.MaxRefreshHz, 30, 240, 10, " Hz", true,
            v => _vm.UpdateDraft(cfg => cfg with { Animation = cfg.Animation with { MaxRefreshHz = (int)Math.Round(v) } }));
        FrameworkElement hoverMsRow = BuildSliderRow("Hover Expand Duration", d.Animation.HoverExpandDurationMs, 0, 500, 10, " ms", true,
            v => _vm.UpdateDraft(cfg => cfg with { Animation = cfg.Animation with { HoverExpandDurationMs = (int)Math.Round(v) } }));
        FrameworkElement popMsRow = BuildSliderRow("Popover Transition", d.Animation.PopoverTransitionMs, 0, 500, 10, " ms", true,
            v => _vm.UpdateDraft(cfg => cfg with { Animation = cfg.Animation with { PopoverTransitionMs = (int)Math.Round(v) } }));

        maxHzRow.Margin = new Thickness(0);
        hoverMsRow.Margin = new Thickness(0);
        popMsRow.Margin = new Thickness(0);

        Border idleStatusRow = new()
        {
            CornerRadius = new CornerRadius(8),
            Background = (Brush)FindResource("InputBgBrush"),
            BorderBrush = (Brush)FindResource("BorderBrushSubtle"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 9, 12, 9),
            VerticalAlignment = VerticalAlignment.Center,
        };
        DockPanel isDp = new();
        StackPanel isBadge = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        Rectangle isGem = BuildMossDiamond(6);
        isGem.Margin = new Thickness(0, 0, 6, 0);
        isBadge.Children.Add(isGem);
        isBadge.Children.Add(new TextBlock
        {
            Text = "Always On",
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("MossGlowBrush"),
        });
        DockPanel.SetDock(isBadge, Dock.Right);
        isDp.Children.Add(isBadge);
        StackPanel isLabels = new() { Margin = new Thickness(0, 0, 10, 0) };
        isLabels.Children.Add(new TextBlock
        {
            Text = "Zero-FPS Idle Render",
            FontSize = 12,
            FontWeight = FontWeights.Medium,
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
        });
        isLabels.Children.Add(new TextBlock
        {
            Text = "Render loop suspends automatically when bar state is static.",
            FontSize = 10.5,
            Foreground = (Brush)FindResource("TextMutedBrush"),
        });
        isDp.Children.Add(isLabels);
        idleStatusRow.Child = isDp;

        Grid.SetRow(maxHzRow, 0);
        Grid.SetColumn(maxHzRow, 0);
        Grid.SetRow(hoverMsRow, 0);
        Grid.SetColumn(hoverMsRow, 2);
        Grid.SetRow(popMsRow, 2);
        Grid.SetColumn(popMsRow, 0);
        Grid.SetRow(idleStatusRow, 2);
        Grid.SetColumn(idleStatusRow, 2);
        frameGrid.Children.Add(maxHzRow);
        frameGrid.Children.Add(hoverMsRow);
        frameGrid.Children.Add(popMsRow);
        frameGrid.Children.Add(idleStatusRow);

        frameBody.Children.Add(frameGrid);
        TabMotion.Children.Add(frameCard);
    }

    private void UpdateSpringCurvePlot(Canvas curveCanvas, TextBlock dampingOut, TextBlock settleOut, AnimationConfig anim)
    {
        curveCanvas.Children.Clear();
        double k = Math.Max(1.0, anim.SpringStiffness);
        double c = Math.Max(1.0, anim.SpringDamping);
        double m = Math.Max(0.1, anim.SpringMass);

        PointCollection pts = [];
        double x = 0;
        double v = 0;
        const double dt = 0.012;
        const int steps = 115;
        double lastOutOfBand = 0;
        for (int i = 0; i <= steps; i++)
        {
            double force = (-k * (x - 1.0)) - (c * v);
            v += (force / m) * dt;
            x += v * dt;
            if (Math.Abs(1.0 - x) > 0.02)
            {
                lastOutOfBand = i * dt;
            }

            double px = ((double)i / steps) * 320.0;
            double py = 132.0 - (x * 88.0);
            pts.Add(new Point(px, Math.Clamp(py, 8.0, 148.0)));
        }

        double wn = Math.Sqrt(k / m);
        double zeta = c / (2.0 * Math.Sqrt(k * m));
        int settleMs = (int)Math.Round(Math.Clamp(lastOutOfBand * 1000.0, 120.0, 2000.0));

        // Dashed moss target 1.0 line
        Line targetLine = new()
        {
            X1 = 0,
            Y1 = 44,
            X2 = 320,
            Y2 = 44,
            Stroke = (Brush)FindResource("MossBrush"),
            StrokeThickness = 1,
            StrokeDashArray = [3, 4],
            Opacity = 0.65,
        };
        curveCanvas.Children.Add(targetLine);

        // Mid guide line
        Line midLine = new()
        {
            X1 = 0,
            Y1 = 88,
            X2 = 320,
            Y2 = 88,
            Stroke = (Brush)FindResource("BorderBrushSubtle"),
            StrokeThickness = 1,
            StrokeDashArray = [2, 6],
            Opacity = 0.7,
        };
        curveCanvas.Children.Add(midLine);

        // Baseline 0.0
        Line baseLine = new()
        {
            X1 = 0,
            Y1 = 132,
            X2 = 320,
            Y2 = 132,
            Stroke = (Brush)FindResource("BorderBrushStrong"),
            StrokeThickness = 1,
        };
        curveCanvas.Children.Add(baseLine);

        // Amber curve polyline
        Polyline poly = new()
        {
            Points = pts,
            Stroke = (Brush)FindResource("AccentBrush"),
            StrokeThickness = 2.4,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
        };
        curveCanvas.Children.Add(poly);

        TextBlock targetLbl = new()
        {
            Text = "target 1.0",
            FontSize = 9.5,
            FontFamily = new FontFamily("Consolas"),
            Foreground = (Brush)FindResource("MossGlowBrush"),
            Opacity = 0.85,
        };
        Canvas.SetLeft(targetLbl, 6);
        Canvas.SetTop(targetLbl, 28);
        curveCanvas.Children.Add(targetLbl);

        TextBlock baseLbl = new()
        {
            Text = string.Create(CultureInfo.InvariantCulture, $"0.0 · ωn={wn:0.0}"),
            FontSize = 9.5,
            FontFamily = new FontFamily("Consolas"),
            Foreground = (Brush)FindResource("TextMutedBrush"),
        };
        Canvas.SetLeft(baseLbl, 6);
        Canvas.SetTop(baseLbl, 136);
        curveCanvas.Children.Add(baseLbl);

        dampingOut.Text = zeta.ToString("0.00", CultureInfo.InvariantCulture);
        settleOut.Text = string.Create(CultureInfo.InvariantCulture, $"~{settleMs} ms");
    }

    // ------------------------------------------------------------------
    // Tab 7: Advanced (Matches Approved Stone Core HTML)
    // ------------------------------------------------------------------
    private void RebuildAdvancedTab()
    {
        TabAdvanced.Children.Clear();
        RunicConfig d = _vm.Draft;

        TabAdvanced.Children.Add(BuildPageHeader(
            "Advanced",
            "Global keybindings, configuration storage, presets, and native runtime providers."));

        // 1. Top 2-Col: GLOBAL HOTKEYS | CONFIG, PRESETS & STORAGE
        Border hkCard = BuildCard(out StackPanel hkBody, marginBottom: 0);
        hkCard.Padding = new Thickness(16, 15, 16, 15);
        hkBody.Children.Add(BuildCardHeading("Global Hotkeys"));
        IReadOnlyList<HotkeyBindingEntry> hotkeys = _vm.GetAllHotkeyEntries();
        for (int i = 0; i < hotkeys.Count; i++)
        {
            HotkeyBindingEntry hk = hotkeys[i];
            hkBody.Children.Add(BuildHotkeyRow(hk.ModuleId, hk.DisplayName, hk.ActionLabel, hk.Gesture, hk.ConflictReason));
        }

        Border storageCard = BuildCard(out StackPanel storageBody, marginBottom: 0);
        storageCard.Padding = new Thickness(16, 15, 16, 15);
        storageBody.Children.Add(BuildCardHeading("Config, Presets & Storage"));
        storageBody.Children.Add(BuildPathRow("Config Directory", _vm.ConfigDirectoryPath, CustomizerIcons.Folder, () => OpenShellPath(_vm.ConfigDirectoryPath)));
        storageBody.Children.Add(BuildPathRow("Rolling Log File", _vm.LogsFilePath, CustomizerIcons.FileText, () => OpenShellPath(_vm.LogsFilePath)));
        storageBody.Children.Add(BuildPathRow("Plugins Folder", _vm.PluginsDirectoryPath, CustomizerIcons.Plug, () => OpenShellPath(_vm.PluginsDirectoryPath)));
        storageBody.Children.Add(BuildPathRow("Custom Fonts", _vm.FontsDirectoryPath, CustomizerIcons.Type, () => OpenShellPath(_vm.FontsDirectoryPath)));

        DockPanel cacheRow = new() { Margin = new Thickness(0, 6, 0, 8) };
        Button clearCacheBtn = new()
        {
            Style = (Style)FindResource("GhostButtonStyle"),
            Content = "Clear Cache",
            Padding = new Thickness(10, 4, 10, 4),
            FontSize = 11.5,
        };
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
            FontSize = 11.5,
            Foreground = (Brush)FindResource("TextSecondaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        });
        storageBody.Children.Add(cacheRow);

        storageBody.Children.Add(new Border
        {
            Height = 1,
            Background = (Brush)FindResource("BorderBrushSubtle"),
            Margin = new Thickness(0, 4, 0, 10),
        });

        DockPanel presetBar = new();
        Button resetBtn = new()
        {
            Style = (Style)FindResource("DangerButtonStyle"),
            Content = "Reset Defaults",
            Padding = new Thickness(11, 5, 11, 5),
            FontSize = 11.5,
        };
        resetBtn.Click += OnResetDefaultsClick;
        DockPanel.SetDock(resetBtn, Dock.Right);
        presetBar.Children.Add(resetBtn);

        StackPanel leftPresetBtns = new() { Orientation = Orientation.Horizontal };
        Button importBtn = new()
        {
            Style = (Style)FindResource("GhostButtonStyle"),
            Content = "Import Preset",
            Padding = new Thickness(11, 5, 11, 5),
            FontSize = 11.5,
            Margin = new Thickness(0, 0, 8, 0),
        };
        importBtn.Click += OnImportPresetClick;
        Button exportBtn = new()
        {
            Style = (Style)FindResource("GhostButtonStyle"),
            Content = "Export Preset",
            Padding = new Thickness(11, 5, 11, 5),
            FontSize = 11.5,
        };
        exportBtn.Click += OnExportPresetClick;
        leftPresetBtns.Children.Add(importBtn);
        leftPresetBtns.Children.Add(exportBtn);
        presetBar.Children.Add(leftPresetBtns);
        storageBody.Children.Add(presetBar);

        hkCard.VerticalAlignment = VerticalAlignment.Stretch;
        storageCard.VerticalAlignment = VerticalAlignment.Stretch;
        TabAdvanced.Children.Add(BuildTwoColGrid(hkCard, storageCard, 12));

        // 2. ENGINE & RUNTIME STATUS (2-Column Status Card Grid + Compact Diagnostics)
        Border engineCard = BuildCard(out StackPanel engineBody, marginBottom: 14);
        engineCard.Padding = new Thickness(16, 15, 16, 15);
        engineBody.Children.Add(BuildCardHeading("Engine & Runtime Status"));

        IReadOnlyList<EngineStatusEntry> engines = _vm.GetEngineStatuses();
        List<Border> statusCards =
        [
            BuildRuntimeStatusCard("Renderer", $"{d.Rendering.Backend} · Layered Surface", "Active · 0 FPS", isAvailable: true),
        ];
        for (int i = 0; i < engines.Count; i++)
        {
            EngineStatusEntry eng = engines[i];
            statusCards.Add(BuildRuntimeStatusCard(
                eng.DisplayName,
                eng.BackendName,
                eng.IsAvailable ? "Active" : "Standby",
                eng.IsAvailable));
        }

        for (int i = 0; i < statusCards.Count; i += 2)
        {
            if (i + 1 < statusCards.Count)
            {
                engineBody.Children.Add(BuildTwoColGrid(statusCards[i], statusCards[i + 1], 10));
            }
            else
            {
                engineBody.Children.Add(BuildTwoColGrid(statusCards[i], new Border(), 10));
            }
        }

        engineBody.Children.Add(new Border
        {
            Height = 1,
            Background = (Brush)FindResource("BorderBrushSubtle"),
            Margin = new Thickness(0, 6, 0, 10),
        });
        DockPanel diagBar = new();
        StackPanel diagRightBtns = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        Button copyReportBtn = new()
        {
            Style = (Style)FindResource("GhostButtonStyle"),
            Content = "Copy Diagnostic Report",
            Padding = new Thickness(11, 5, 11, 5),
            FontSize = 11.5,
            Margin = new Thickness(0, 0, 8, 0),
        };
        copyReportBtn.Click += (_, _) =>
        {
            Clipboard.SetText(_vm.BuildDiagnosticReport());
            ShowToast("Copied diagnostic report to clipboard.", false);
        };
        Button exportBundleBtn = new()
        {
            Style = (Style)FindResource("GhostButtonStyle"),
            Content = "Export Debug Bundle",
            Padding = new Thickness(11, 5, 11, 5),
            FontSize = 11.5,
        };
        exportBundleBtn.Click += OnExportDebugBundleClick;
        diagRightBtns.Children.Add(copyReportBtn);
        diagRightBtns.Children.Add(exportBundleBtn);
        DockPanel.SetDock(diagRightBtns, Dock.Right);
        diagBar.Children.Add(diagRightBtns);

        FrameworkElement logSeg = BuildSegmentedRow(
            "Log Level",
            [("Info", "Info"), ("Debug", "Debug")],
            d.General.LogLevel,
            val => _vm.UpdateDraft(cfg => cfg with { General = cfg.General with { LogLevel = val } }));
        logSeg.Margin = new Thickness(0);
        diagBar.Children.Add(logSeg);
        engineBody.Children.Add(diagBar);

        TabAdvanced.Children.Add(engineCard);

        // 3. Collapsible config.json Inspector
        Border inspectorCard = BuildCard(out StackPanel inspBody, marginBottom: 14);
        inspectorCard.Padding = new Thickness(16, 12, 16, 12);
        string formattedJson = _vm.GetFormattedDraftJson();

        DockPanel inspHdr = new();
        StackPanel inspRight = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        Border validBadge = new()
        {
            Background = (Brush)FindResource("MossSoftBrush"),
            BorderBrush = (Brush)FindResource("MossBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8, 2.5, 8, 2.5),
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        StackPanel validRow = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        Rectangle validGem = BuildMossDiamond(5);
        validGem.Margin = new Thickness(0, 0, 6, 0);
        validRow.Children.Add(validGem);
        validRow.Children.Add(new TextBlock
        {
            Text = "Valid JSON",
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("MossGlowBrush"),
        });
        validBadge.Child = validRow;
        inspRight.Children.Add(validBadge);

        Button copyJsonBtn = new()
        {
            Style = (Style)FindResource("GhostButtonStyle"),
            Content = "Copy JSON",
            Padding = new Thickness(10, 4, 10, 4),
            FontSize = 11.5,
        };
        copyJsonBtn.Click += (_, _) =>
        {
            Clipboard.SetText(formattedJson);
            ShowToast("Copied draft config.json to clipboard.", false);
        };
        inspRight.Children.Add(copyJsonBtn);
        DockPanel.SetDock(inspRight, Dock.Right);
        inspHdr.Children.Add(inspRight);

        Button toggleInspBtn = new()
        {
            Style = (Style)FindResource("GhostButtonStyle"),
            Padding = new Thickness(10, 4, 10, 4),
            FontSize = 11.5,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        StackPanel inspBtnContent = new() { Orientation = Orientation.Horizontal };
        inspBtnContent.Children.Add(new TextBlock
        {
            Text = _configInspectorOpen ? "▾ " : "▸ ",
            FontFamily = new FontFamily("Consolas"),
        });
        inspBtnContent.Children.Add(new TextBlock
        {
            Text = "config.json",
            FontFamily = new FontFamily("Consolas"),
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 5, 0),
        });
        inspBtnContent.Children.Add(new TextBlock { Text = "Inspector" });
        toggleInspBtn.Content = inspBtnContent;
        toggleInspBtn.Click += (_, _) =>
        {
            _configInspectorOpen = !_configInspectorOpen;
            RebuildAdvancedTab();
        };
        inspHdr.Children.Add(toggleInspBtn);
        inspBody.Children.Add(inspHdr);

        if (_configInspectorOpen)
        {
            TextBox jsonBox = new()
            {
                Style = (Style)FindResource("DarkTextBoxStyle"),
                Text = formattedJson,
                IsReadOnly = true,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 11.5,
                MaxHeight = 280,
                Margin = new Thickness(0, 10, 0, 0),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                AcceptsReturn = true,
            };
            inspBody.Children.Add(jsonBox);
        }

        TabAdvanced.Children.Add(inspectorCard);
    }

    private Border BuildRuntimeStatusCard(string providerName, string backendSubtitle, string statusLabel, bool isAvailable)
    {
        Border tile = new()
        {
            CornerRadius = new CornerRadius(8),
            Background = (Brush)FindResource("InputBgBrush"),
            BorderBrush = (Brush)FindResource("BorderBrushSubtle"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 9, 12, 9),
        };
        DockPanel dp = new();
        StackPanel status = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        Rectangle gem = BuildDiamond(6, isAvailable ? "MossGlowBrush" : "AccentBrush");
        gem.Margin = new Thickness(0, 0, 7, 0);
        status.Children.Add(gem);
        status.Children.Add(new TextBlock
        {
            Text = statusLabel,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource(isAvailable ? "MossGlowBrush" : (_isLightMode ? "AccentBrush" : "AccentHighlightBrush")),
        });
        DockPanel.SetDock(status, Dock.Right);
        dp.Children.Add(status);

        StackPanel meta = new() { Margin = new Thickness(0, 0, 10, 0) };
        meta.Children.Add(new TextBlock
        {
            Text = providerName,
            FontSize = 12.5,
            FontWeight = FontWeights.Bold,
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
        });
        meta.Children.Add(new TextBlock
        {
            Text = backendSubtitle,
            FontSize = 10.5,
            FontFamily = new FontFamily("Consolas, Segoe UI Variable Text"),
            Foreground = (Brush)FindResource("TextMutedBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        dp.Children.Add(meta);
        tile.Child = dp;
        return tile;
    }

    private DockPanel BuildTabHeaderWithTrailing(string title, string subtitle, UIElement trailing)
    {
        DockPanel hdr = new() { Margin = new Thickness(0, 0, 0, 16) };
        if (trailing is FrameworkElement fe)
        {
            fe.VerticalAlignment = VerticalAlignment.Center;
            fe.Margin = new Thickness(12, 0, 0, 0);
        }

        DockPanel.SetDock(trailing, Dock.Right);
        hdr.Children.Add(trailing);

        StackPanel header = BuildPageHeader(title, subtitle);
        header.Margin = new Thickness(0);
        hdr.Children.Add(header);
        return hdr;
    }

    private static void BorderSpacerTop(double height, Panel parent) =>
        parent.Children.Add(new Border { Height = height });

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
        Button openBtn = new()
        {
            Style = (Style)FindResource("GhostButtonStyle"),
            Content = "Open",
            Padding = new Thickness(9, 3, 9, 3),
            FontSize = 11,
        };
        openBtn.Click += (_, _) => onOpen();
        DockPanel.SetDock(openBtn, Dock.Right);
        dp.Children.Add(openBtn);

        FrameworkElement ico = CustomizerIcons.Create(icon, 16, (Brush)FindResource("AccentBrush"), 1.65);
        ico.Margin = new Thickness(0, 0, 10, 0);
        DockPanel.SetDock(ico, Dock.Left);
        dp.Children.Add(ico);

        StackPanel meta = new() { Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        meta.Children.Add(new TextBlock { Text = label, FontSize = 12, FontWeight = FontWeights.Medium, Foreground = (Brush)FindResource("TextPrimaryBrush") });
        meta.Children.Add(new TextBlock { Text = path, FontSize = 10.5, FontFamily = new FontFamily("Consolas, Segoe UI Variable Text"), Foreground = (Brush)FindResource("TextMutedBrush"), TextTrimming = TextTrimming.CharacterEllipsis });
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
                string? dir = System.IO.Path.GetDirectoryName(target);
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

    private static GradientConfig EnsureThreeStops(GradientConfig? source)
    {
        if (source is not null && source.Stops.Count >= 3)
        {
            return source;
        }

        if (source is not null && source.Stops.Count == 2)
        {
            Color c0 = ParseColorOr(source.Stops[0].ColorHex, Color.FromRgb(0xFD, 0xE0, 0x47));
            Color c2 = ParseColorOr(source.Stops[1].ColorHex, Color.FromRgb(0xEA, 0x58, 0x0C));
            Color mid = Blend(c0, c2, 0.5);
            string midHex = string.Create(CultureInfo.InvariantCulture, $"#{mid.R:X2}{mid.G:X2}{mid.B:X2}");
            return source with
            {
                Stops =
                [
                    source.Stops[0] with { Offset = 0f },
                    new GradientStopConfig { Offset = 0.5f, ColorHex = midHex },
                    source.Stops[1] with { Offset = 1f },
                ],
            };
        }

        return new GradientConfig
        {
            Enabled = source?.Enabled ?? false,
            AngleDegrees = source?.AngleDegrees ?? 135f,
            Stops =
            [
                new GradientStopConfig { Offset = 0f, ColorHex = "#FDE047" },
                new GradientStopConfig { Offset = 0.5f, ColorHex = "#F59E0B" },
                new GradientStopConfig { Offset = 1f, ColorHex = "#EA580C" },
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
