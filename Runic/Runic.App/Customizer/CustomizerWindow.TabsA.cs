using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Runic.App.Diagnostics;
using Runic.Config.Defaults;
using Runic.Config.Schema;
using Runic.Core.Models;
using Runic.Core.Plugins;
using Runic.Rendering.Painting;
using GradientStop = System.Windows.Media.GradientStop;

namespace Runic.App.Customizer;

public sealed partial class CustomizerWindow
{
    // ------------------------------------------------------------------
    // Tab 1: Overview — The Runestone Sanctuary (Matches Approved HTML)
    // ------------------------------------------------------------------
    private void RebuildOverviewTab()
    {
        TabOverview.Children.Clear();
        RunicConfig d = _vm.Draft;
        ThemeDefinition activeTheme = ThemeCatalog.GetById(d.Appearance.ThemePresetId);
        BarShapeMode effectiveShape = CustomizerViewModel.GetEffectiveShapeMode(d);
        string shapeName = CustomizerViewModel.GetShapeDisplayName(effectiveShape);
        bool reservesTop = d.General.AnchorMode == BarAnchorMode.DockedAppBar;
        int totalRunes = _vm.GetAllRunes().Count;
        int enabledRunes = d.Modules.Enabled.Count;

        // 1. Hero Banner — The Runestone Sanctuary (NO duplicate Apply to Bar button)
        TabOverview.Children.Add(BuildSanctuaryHeroBanner(activeTheme, shapeName));

        // 2. SANCTUARY STATUS (4-column single horizontal row)
        TabOverview.Children.Add(BuildCardHeading("Sanctuary Status", meta: "Live bar snapshot"));
        Border tShape = BuildSanctuaryStatusTile(
            "Active Shape",
            shapeName,
            reservesTop ? "Top AppBar · reserved space" : "Floating overlay · no reserve",
            CustomizerIcons.Layout,
            isMossGlyph: false,
            inlineSwatchHex: null);
        Border tTheme = BuildSanctuaryStatusTile(
            "Active Theme",
            activeTheme.Name,
            string.Create(CultureInfo.InvariantCulture, $"{d.Appearance.BackdropMode} · {(int)Math.Round(d.Appearance.SurfaceOpacity * 100)}% opacity"),
            CustomizerIcons.Palette,
            isMossGlyph: false,
            inlineSwatchHex: activeTheme.AccentHex);
        Border tRunes = BuildSanctuaryStatusTile(
            "Enabled Runes",
            string.Create(CultureInfo.InvariantCulture, $"{enabledRunes} / {totalRunes} Active"),
            string.Create(CultureInfo.InvariantCulture, $"L:{d.Layout.Left.Count} · C:{d.Layout.Center.Count} · R:{d.Layout.Right.Count}"),
            CustomizerIcons.Modules,
            isMossGlyph: true,
            inlineSwatchHex: null);
        Border tIdle = BuildSanctuaryStatusTile(
            "Idle Footprint",
            "0 FPS",
            "Event-driven idle scheduler",
            CustomizerIcons.Motion,
            isMossGlyph: true,
            inlineSwatchHex: null,
            valueBrushKey: "MossGlowBrush");

        TabOverview.Children.Add(BuildFourColGrid(tShape, tTheme, tRunes, tIdle, marginBottom: 18));

        // 3. CARVED WAYSTONES (4-column clickable stone tablet cards)
        TabOverview.Children.Add(BuildCardHeading("Carved Waystones", meta: "Jump to section"));
        Border wLayout = BuildWaystoneCard("Bar & Layout", "Shape mode, height, radius, glass opacity, and spacing.", "Layout", CustomizerIcons.Layout, isMossIcon: false);
        Border wModules = BuildWaystoneCard("Modules", "Enable, filter, and organize active bar runes.", "Modules", CustomizerIcons.Modules, isMossIcon: true);
        Border wThemes = BuildWaystoneCard("Themes & Glass", "Tune stone bevels, moss ticks, and light/dark contrast.", "Themes", CustomizerIcons.Palette, isMossIcon: false);
        Border wBehavior = BuildWaystoneCard("Behavior", "AppBar space, fullscreen rules, and tray sync.", "Behavior", CustomizerIcons.Behavior, isMossIcon: true);

        TabOverview.Children.Add(BuildFourColGrid(wLayout, wModules, wThemes, wBehavior, marginBottom: 18));

        // 4. STONE SURFACE QUICK-TUNE Plaque
        TabOverview.Children.Add(BuildCardHeading("Stone Surface Quick-Tune", meta: "Updates the bar above live"));
        Border qtCard = BuildCard(out StackPanel qtBody, marginBottom: 14);
        Grid qtGrid = new();
        qtGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        qtGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        qtGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        StackPanel leftSliders = new() { VerticalAlignment = VerticalAlignment.Center };
        leftSliders.Children.Add(BuildSliderRow("Bar Height", d.General.BarHeightDip, 28, 56, 1, " dp", true,
            v => _vm.UpdateDraft(cfg => cfg with { General = cfg.General with { BarHeightDip = (float)v } })));
        FrameworkElement opacityRow = BuildSliderRow("Stone Opacity", d.Appearance.SurfaceOpacity * 100.0, 20, 100, 1, "%", true,
            v => _vm.UpdateDraft(cfg => cfg with { Appearance = cfg.Appearance with { SurfaceOpacity = (float)(v / 100.0) } }));
        opacityRow.Margin = new Thickness(0, 4, 0, 2);
        leftSliders.Children.Add(opacityRow);

        StackPanel rightToggles = new() { VerticalAlignment = VerticalAlignment.Center };
        rightToggles.Children.Add(BuildToggleRow(
            "Warm Specular Lip",
            "Amber-to-orange etched hairline along top bevel.",
            d.Appearance.SpecularSheenEnabled,
            on => _vm.UpdateDraft(cfg => cfg with { Appearance = cfg.Appearance with { SpecularSheenEnabled = on } })));
        DockPanel appBarRow = BuildToggleRow(
            "Reserve AppBar Space",
            "Keep maximized windows framed below Runic.",
            reservesTop,
            on =>
            {
                _vm.UpdateDraft(cfg => cfg with { General = cfg.General with { AnchorMode = on ? BarAnchorMode.DockedAppBar : BarAnchorMode.FloatingPill } });
                RebuildOverviewTab();
            });
        appBarRow.Margin = new Thickness(0, 8, 0, 2);
        rightToggles.Children.Add(appBarRow);

        Grid.SetColumn(leftSliders, 0);
        Grid.SetColumn(rightToggles, 2);
        qtGrid.Children.Add(leftSliders);
        qtGrid.Children.Add(rightToggles);
        qtBody.Children.Add(qtGrid);
        TabOverview.Children.Add(qtCard);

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

    private Border BuildSanctuaryHeroBanner(ThemeDefinition activeTheme, string shapeName)
    {
        Color accent = ((SolidColorBrush)FindResource("AccentBrush")).Color;
        Color moss = ((SolidColorBrush)FindResource("MossBrush")).Color;
        Color cardBg = ((SolidColorBrush)FindResource("CardBgBrush")).Color;

        LinearGradientBrush heroBg = new()
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 1),
        };
        heroBg.GradientStops.Add(new GradientStop(Blend(cardBg, accent, _isLightMode ? 0.08 : 0.11), 0.0));
        heroBg.GradientStops.Add(new GradientStop(cardBg, 0.55));
        heroBg.GradientStops.Add(new GradientStop(Blend(cardBg, moss, _isLightMode ? 0.08 : 0.12), 1.0));
        heroBg.Freeze();

        Grid root = new() { ClipToBounds = true };

        // Subtle faded concentric rune-circle line art behind right side
        Viewbox runeArt = BuildSanctuaryRuneCircleArt();
        runeArt.HorizontalAlignment = HorizontalAlignment.Right;
        runeArt.VerticalAlignment = VerticalAlignment.Center;
        runeArt.Margin = new Thickness(0, -48, -36, -48);
        runeArt.Opacity = _isLightMode ? 0.18 : 0.25;
        runeArt.IsHitTestVisible = false;
        root.Children.Add(runeArt);

        // Foreground row: Socket + Text | Secondary Actions
        DockPanel content = new() { Margin = new Thickness(18, 16, 18, 16), LastChildFill = true };

        StackPanel actions = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
        Button openLayoutBtn = new()
        {
            Style = (Style)FindResource("GhostButtonStyle"),
            Content = "Open Layout",
            Height = 32,
            Padding = new Thickness(14, 0, 14, 0),
            Margin = new Thickness(0, 0, 8, 0),
        };
        openLayoutBtn.Click += (_, _) => JumpToTab("Layout");
        Button openModulesBtn = new()
        {
            Style = (Style)FindResource("GhostButtonStyle"),
            Content = "Open Modules",
            Height = 32,
            Padding = new Thickness(14, 0, 14, 0),
        };
        openModulesBtn.Click += (_, _) => JumpToTab("Modules");
        actions.Children.Add(openLayoutBtn);
        actions.Children.Add(openModulesBtn);
        DockPanel.SetDock(actions, Dock.Right);
        content.Children.Add(actions);

        StackPanel left = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

        // Recessed Stone Core Icon Socket
        Border socket = new()
        {
            Width = 78,
            Height = 78,
            CornerRadius = new CornerRadius(14),
            Background = (Brush)FindResource("InputBgBrush"),
            BorderBrush = (Brush)FindResource("BorderBrushStrong"),
            BorderThickness = new Thickness(1, 2, 1, 1),
            Margin = new Thickness(0, 0, 18, 0),
        };
        BitmapFrame? iconFrame = CustomizerIcons.LoadAppIconFrame(64);
        if (iconFrame is not null)
        {
            Image heroImg = new()
            {
                Source = iconFrame,
                Width = 58,
                Height = 58,
                SnapsToDevicePixels = true,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            RenderOptions.SetBitmapScalingMode(heroImg, BitmapScalingMode.HighQuality);
            socket.Child = heroImg;
        }
        else
        {
            socket.Child = CustomizerIcons.Create(CustomizerIcons.RunicMark, 44, (Brush)FindResource("AccentBrush"), 1.8);
        }

        left.Children.Add(socket);

        StackPanel copy = new() { VerticalAlignment = VerticalAlignment.Center };
        Border kicker = new()
        {
            Background = (Brush)FindResource("AccentSoftBrush"),
            BorderBrush = (Brush)FindResource("AccentBorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(9, 3, 9, 3),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 0, 0, 7),
        };
        StackPanel kickerRow = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        kickerRow.Children.Add(new Border
        {
            Width = 9,
            Height = 9,
            CornerRadius = new CornerRadius(2.5),
            Background = CreateFrozenBrush(ParseColorOr(activeTheme.AccentHex, Color.FromRgb(0xF5, 0x9E, 0x0B))),
            BorderBrush = CreateFrozenBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 6, 0),
        });
        kickerRow.Children.Add(new TextBlock
        {
            Text = $"{activeTheme.Name} · {shapeName}",
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            FontFamily = new FontFamily("Consolas, Segoe UI Variable Text"),
            Foreground = (Brush)FindResource(_isLightMode ? "AccentBrush" : "AccentHighlightBrush"),
        });
        kicker.Child = kickerRow;
        copy.Children.Add(kicker);

        copy.Children.Add(new TextBlock
        {
            Text = "The Runestone Sanctuary",
            FontSize = 23,
            FontWeight = FontWeights.Bold,
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
            Margin = new Thickness(0, 0, 0, 3),
        });
        copy.Children.Add(new TextBlock
        {
            Text = "Carved slate surfaces, warm ember-gold highlights, and subtle crevice moss at zero idle overhead.",
            FontSize = 12.5,
            Foreground = (Brush)FindResource("TextSecondaryBrush"),
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 460,
        });

        left.Children.Add(copy);
        content.Children.Add(left);
        root.Children.Add(content);

        // Subtle crevice moss corner notches
        root.Children.Add(new Border
        {
            Width = 12,
            Height = 12,
            CornerRadius = new CornerRadius(5, 0, 0, 0),
            BorderBrush = (Brush)FindResource("MossBrush"),
            BorderThickness = new Thickness(1.5, 1.5, 0, 0),
            Opacity = _isLightMode ? 0.50 : 0.72,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(4, 4, 0, 0),
            IsHitTestVisible = false,
        });
        root.Children.Add(new Border
        {
            Width = 12,
            Height = 12,
            CornerRadius = new CornerRadius(0, 0, 5, 0),
            BorderBrush = (Brush)FindResource("MossDeepBrush"),
            BorderThickness = new Thickness(0, 0, 1.5, 1.5),
            Opacity = _isLightMode ? 0.45 : 0.68,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 4, 4),
            IsHitTestVisible = false,
        });

        return new Border
        {
            Style = (Style)FindResource("CardBorderStyle"),
            Background = heroBg,
            Padding = new Thickness(0),
            Margin = new Thickness(0, 0, 0, 18),
            Child = root,
        };
    }

    private Viewbox BuildSanctuaryRuneCircleArt()
    {
        Brush ash = CreateFrozenBrush(Color.FromRgb(0x6B, 0x73, 0x6C));
        Brush ashLight = CreateFrozenBrush(Color.FromRgb(0xA3, 0xAA, 0xA2));
        Brush accent = (Brush)FindResource("AccentBrush");
        Brush moss = (Brush)FindResource("MossBrush");

        Canvas c = new() { Width = 260, Height = 260 };

        Ellipse outer = new() { Width = 236, Height = 236, Stroke = ash, StrokeThickness = 1.2, StrokeDashArray = [4, 6] };
        Canvas.SetLeft(outer, 12);
        Canvas.SetTop(outer, 12);
        c.Children.Add(outer);

        Ellipse ring1 = new() { Width = 204, Height = 204, Stroke = accent, StrokeThickness = 1.4, Opacity = 0.72 };
        Canvas.SetLeft(ring1, 28);
        Canvas.SetTop(ring1, 28);
        c.Children.Add(ring1);

        Ellipse ring2 = new() { Width = 156, Height = 156, Stroke = ash, StrokeThickness = 1.0 };
        Canvas.SetLeft(ring2, 52);
        Canvas.SetTop(ring2, 52);
        c.Children.Add(ring2);

        Ellipse ring3 = new() { Width = 104, Height = 104, Stroke = accent, StrokeThickness = 1.0, StrokeDashArray = [2, 7], Opacity = 0.8 };
        Canvas.SetLeft(ring3, 78);
        Canvas.SetTop(ring3, 78);
        c.Children.Add(ring3);

        Polygon diamond = new()
        {
            Points = [new Point(130, 28), new Point(218, 130), new Point(130, 232), new Point(42, 130)],
            Stroke = ashLight,
            StrokeThickness = 0.9,
            Opacity = 0.55,
        };
        c.Children.Add(diamond);

        Rectangle innerSq = new() { Width = 144, Height = 144, Stroke = accent, StrokeThickness = 0.8, Opacity = 0.36 };
        Canvas.SetLeft(innerSq, 58);
        Canvas.SetTop(innerSq, 58);
        c.Children.Add(innerSq);

        System.Windows.Shapes.Path ticks = new()
        {
            Data = Geometry.Parse("M130,12 v14 M130,234 v14 M12,130 h14 M234,130 h14 M46,46 l8,8 M206,206 l8,8 M214,46 l-8,8 M54,206 l-8,8"),
            Stroke = accent,
            StrokeThickness = 1.4,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
        };
        c.Children.Add(ticks);

        System.Windows.Shapes.Path centerRune = new()
        {
            Data = Geometry.Parse("M130,88 v20 M130,88 l12,10 M122,162 l8,-14 8,14"),
            Stroke = moss,
            StrokeThickness = 1.3,
            Opacity = 0.72,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
        };
        c.Children.Add(centerRune);

        return new Viewbox { Width = 228, Height = 228, Stretch = Stretch.Uniform, Child = c };
    }

    private Border BuildSanctuaryStatusTile(
        string label,
        string value,
        string note,
        Geometry icon,
        bool isMossGlyph,
        string? inlineSwatchHex,
        string valueBrushKey = "TextPrimaryBrush")
    {
        Border tile = new()
        {
            CornerRadius = new CornerRadius(9),
            Background = (Brush)FindResource("InputBgBrush"),
            BorderBrush = (Brush)FindResource("BorderBrushStrong"),
            BorderThickness = new Thickness(1, 1.5, 1, 1),
            Padding = new Thickness(13, 11, 13, 11),
            SnapsToDevicePixels = true,
        };

        StackPanel body = new();
        DockPanel top = new() { Margin = new Thickness(0, 0, 0, 7) };
        FrameworkElement glyph = CustomizerIcons.Create(icon, 14, (Brush)FindResource(isMossGlyph ? "MossGlowBrush" : "AccentBrush"), 1.65);
        DockPanel.SetDock(glyph, Dock.Right);
        top.Children.Add(glyph);
        top.Children.Add(new TextBlock
        {
            Text = label.ToUpperInvariant(),
            FontSize = 10,
            FontWeight = FontWeights.Bold,
            Foreground = (Brush)FindResource("TextMutedBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        });
        body.Children.Add(top);

        StackPanel valRow = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (!string.IsNullOrWhiteSpace(inlineSwatchHex))
        {
            valRow.Children.Add(new Border
            {
                Width = 10,
                Height = 10,
                CornerRadius = new CornerRadius(3),
                Background = CreateFrozenBrush(ParseColorOr(inlineSwatchHex, Color.FromRgb(0xF5, 0x9E, 0x0B))),
                BorderBrush = CreateFrozenBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 7, 0),
                VerticalAlignment = VerticalAlignment.Center,
            });
        }

        valRow.Children.Add(new TextBlock
        {
            Text = value,
            FontSize = 16.5,
            FontWeight = FontWeights.Bold,
            Foreground = (Brush)FindResource(valueBrushKey),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        });
        body.Children.Add(valRow);

        body.Children.Add(new TextBlock
        {
            Text = note,
            FontSize = 11,
            Foreground = (Brush)FindResource("TextSecondaryBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 3, 0, 0),
        });

        tile.Child = body;
        return tile;
    }

    private Border BuildWaystoneCard(string title, string description, string targetTab, Geometry icon, bool isMossIcon)
    {
        TranslateTransform lift = new(0, 0);
        Border card = new()
        {
            CornerRadius = new CornerRadius(9),
            Background = (Brush)FindResource("CardHoverBgBrush"),
            BorderBrush = (Brush)FindResource("BorderTopLitBrush"),
            BorderThickness = new Thickness(1, 1, 1, 2),
            Padding = new Thickness(13, 12, 13, 12),
            Cursor = Cursors.Hand,
            RenderTransform = lift,
            SnapsToDevicePixels = true,
        };

        StackPanel body = new();
        DockPanel head = new() { Margin = new Thickness(0, 0, 0, 8) };
        TextBlock arrow = new()
        {
            Text = "→",
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextSecondaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        DockPanel.SetDock(arrow, Dock.Right);
        head.Children.Add(arrow);

        Border iconBox = new()
        {
            Width = 30,
            Height = 30,
            CornerRadius = new CornerRadius(7),
            Background = (Brush)FindResource("InputBgBrush"),
            BorderBrush = (Brush)FindResource(isMossIcon ? "MossBrush" : "BorderBrushSubtle"),
            BorderThickness = new Thickness(1),
            Child = CustomizerIcons.Create(icon, 14.5, (Brush)FindResource(isMossIcon ? "MossGlowBrush" : "AccentBrush"), 1.65),
        };
        head.Children.Add(iconBox);
        body.Children.Add(head);

        body.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 13.5,
            FontWeight = FontWeights.Bold,
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
            Margin = new Thickness(0, 0, 0, 3),
        });
        body.Children.Add(new TextBlock
        {
            Text = description,
            FontSize = 11.5,
            Foreground = (Brush)FindResource("TextSecondaryBrush"),
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 16,
        });
        card.Child = body;

        card.MouseEnter += (_, _) =>
        {
            card.BorderBrush = (Brush)FindResource("AccentBrush");
            arrow.Foreground = (Brush)FindResource("AccentBrush");
            lift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-1.5, TimeSpan.FromMilliseconds(130)));
        };
        card.MouseLeave += (_, _) =>
        {
            card.BorderBrush = (Brush)FindResource("BorderTopLitBrush");
            arrow.Foreground = (Brush)FindResource("TextSecondaryBrush");
            lift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(120)));
        };
        card.MouseLeftButtonUp += (_, _) => JumpToTab(targetTab);
        return card;
    }

    private static Grid BuildFourColGrid(UIElement c0, UIElement c1, UIElement c2, UIElement c3, double gap = 12, double marginBottom = 14)
    {
        Grid g = new() { Margin = new Thickness(0, 0, 0, marginBottom) };
        for (int i = 0; i < 7; i++)
        {
            g.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = i % 2 == 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(gap),
            });
        }

        Grid.SetColumn(c0, 0);
        Grid.SetColumn(c1, 2);
        Grid.SetColumn(c2, 4);
        Grid.SetColumn(c3, 6);
        g.Children.Add(c0);
        g.Children.Add(c1);
        g.Children.Add(c2);
        g.Children.Add(c3);
        return g;
    }

    // ------------------------------------------------------------------
    // Tab 2: Bar & Layout
    // ------------------------------------------------------------------
    private void RebuildLayoutTab()
    {
        TabLayout.Children.Clear();
        RunicConfig d = _vm.Draft;
        BarShapeMode shape = CustomizerViewModel.GetEffectiveShapeMode(d);
        string shapeName = CustomizerViewModel.GetShapeDisplayName(shape);

        TabLayout.Children.Add(BuildPageHeader(
            "Bar & Layout",
            "Choose bar silhouette, manage presets, drag runes across zones, and tune live geometry."));

        // 1. Bar Shape Selector (4 silhouette cards)
        TabLayout.Children.Add(BuildCardHeading("Bar Shape Selector"));
        (BarShapeMode Mode, string Title, string Subtitle)[] modes =
        [
            (BarShapeMode.SegmentedIslands, "Segmented Islands", "3 detached carved bar pods"),
            (BarShapeMode.FloatingPill, "Floating Pill", "Single centered capsule"),
            (BarShapeMode.TopNotch, "Top Notch", "Anchored flush to screen edge"),
            (BarShapeMode.DockedBar, "Docked Bar", "Full-width AppBar strip"),
        ];

        Border[] shapeCards = new Border[4];
        for (int i = 0; i < modes.Length; i++)
        {
            (BarShapeMode mode, string title, string subtitle) = modes[i];
            bool selected = shape == mode;
            Border tile = new()
            {
                CornerRadius = new CornerRadius(9),
                Background = selected ? (Brush)FindResource("AccentSoftBrush") : (Brush)FindResource("CardBgBrush"),
                BorderBrush = selected ? (Brush)FindResource("AccentBrush") : (Brush)FindResource("BorderBrushStrong"),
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
                _vm.UpdateDraft(cfg => cfg with { General = cfg.General with { ShapeMode = mode } });
                RebuildLayoutTab();
            };
            shapeCards[i] = tile;
        }

        TabLayout.Children.Add(BuildFourColGrid(shapeCards[0], shapeCards[1], shapeCards[2], shapeCards[3], 10, 16));

        // 2. Layout Presets (synced active preset + dashed Custom badge when overridden)
        string? matchedPreset = FindMatchingLayoutPresetName(d, shape);
        Border? customBadge = matchedPreset is null
            ? new Border
            {
                BorderBrush = (Brush)FindResource("InputBorderBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 2.5, 8, 2.5),
                Child = new TextBlock
                {
                    Text = "Custom",
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    FontFamily = new FontFamily("Consolas, Segoe UI Variable Text"),
                    Foreground = (Brush)FindResource("TextSecondaryBrush"),
                },
            }
            : null;
        TabLayout.Children.Add(BuildCardHeading("Layout Presets", trailing: customBadge));

        Border presetCard = BuildCard(out StackPanel presetBody, marginBottom: 16);
        presetCard.Padding = new Thickness(14, 12, 14, 12);
        WrapPanel presetWrap = new() { Margin = new Thickness(0, 0, 0, 10) };
        for (int i = 0; i < LayoutPresetCatalog.BuiltInPresets.Count; i++)
        {
            LayoutPreset p = LayoutPresetCatalog.BuiltInPresets[i];
            bool isActive = string.Equals(matchedPreset, p.Name, StringComparison.OrdinalIgnoreCase);
            Button pb = new()
            {
                Style = isActive ? (Style)FindResource("AmberOutlineButtonStyle") : (Style)FindResource("GhostButtonStyle"),
                Content = p.Name,
                Height = 28,
                Padding = new Thickness(11, 0, 11, 0),
                VerticalContentAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 7, 6),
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
            bool isActive = string.Equals(matchedPreset, sp.Name, StringComparison.OrdinalIgnoreCase);
            Border chip = new()
            {
                Height = 28,
                CornerRadius = new CornerRadius(8),
                Background = isActive ? (Brush)FindResource("AccentSoftBrush") : (Brush)FindResource("InputBgBrush"),
                BorderBrush = isActive ? (Brush)FindResource("AccentBrush") : (Brush)FindResource("BorderBrushSubtle"),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(9, 0, 4, 0),
                Margin = new Thickness(0, 0, 7, 6),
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
                Template = BuildFlatButtonTemplate(),
            };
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
                Template = BuildFlatButtonTemplate(),
            };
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

        presetBody.Children.Add(presetWrap);

        DockPanel saveRow = new();
        Button saveBtn = new()
        {
            Style = (Style)FindResource("AmberOutlineButtonStyle"),
            Content = "+ Save Preset",
            Height = 32,
            Padding = new Thickness(12, 0, 12, 0),
            Margin = new Thickness(8, 0, 0, 0),
        };
        DockPanel.SetDock(saveBtn, Dock.Right);
        saveRow.Children.Add(saveBtn);

        Grid inputWrap = new();
        TextBox presetNameBox = new() { Style = (Style)FindResource("DarkTextBoxStyle"), Height = 32 };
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
        presetBody.Children.Add(saveRow);
        TabLayout.Children.Add(presetCard);

        // 3. Interactive Zone Canvas (3 uniform recessed troughs, single-column stacked full-width chips)
        TabLayout.Children.Add(BuildCardHeading("Interactive Zone Canvas", meta: "Solid slate = resting rune · Dashed moss = active drop target"));
        Border canvasCard = BuildCard(out StackPanel canvasBody, marginBottom: 16);
        canvasCard.Padding = new Thickness(14);

        Grid troughsGrid = new();
        troughsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        troughsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        troughsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        troughsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        troughsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        (string Label, LayoutZone Zone)[] zones =
        [
            ("LEFT ZONE", LayoutZone.Left),
            ("CENTER ZONE", LayoutZone.Center),
            ("RIGHT ZONE", LayoutZone.Right),
        ];

        for (int z = 0; z < zones.Length; z++)
        {
            Border trough = BuildZoneTrough(zones[z].Label, zones[z].Zone, _vm.GetZoneIds(zones[z].Zone), shape);
            Grid.SetColumn(trough, z * 2);
            troughsGrid.Children.Add(trough);
        }

        canvasBody.Children.Add(troughsGrid);

        // Quick Add disabled Runes row
        List<RuneDescriptor> disabled = [.. _vm.GetAllRunes().Where(r => !_vm.IsRuneEnabled(r.Id))];
        if (disabled.Count > 0)
        {
            canvasBody.Children.Add(new TextBlock
            {
                Text = "Quick Add Disabled Runes",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("TextMutedBrush"),
                Margin = new Thickness(0, 12, 0, 6),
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

        // 4. Dynamic Geometry (2-column conditional sliders + full-width separators toggle)
        TabLayout.Children.Add(BuildCardHeading("Dynamic Geometry", meta: $"Controls scoped for {shapeName}"));
        Border geoCard = BuildCard(out StackPanel geoBody, marginBottom: 14);

        List<FrameworkElement> sliders =
        [
            BuildSliderRow("Bar Height", d.General.BarHeightDip, 24, 56, 1, " dp", true,
                v => _vm.UpdateDraft(cfg => cfg with { General = cfg.General with { BarHeightDip = (float)v } })),
        ];
        if (shape is BarShapeMode.FloatingPill or BarShapeMode.SegmentedIslands)
        {
            sliders.Add(BuildSliderRow("Top Offset", d.General.TopOffsetDip, 0, 32, 1, " dp", true,
                v => _vm.UpdateDraft(cfg => cfg with { General = cfg.General with { TopOffsetDip = (float)v } })));
        }

        if (shape == BarShapeMode.SegmentedIslands)
        {
            sliders.Add(BuildSliderRow("Island Gap", d.General.IslandGapDip, 4, 32, 1, " dp", true,
                v => _vm.UpdateDraft(cfg => cfg with { General = cfg.General with { IslandGapDip = (float)v } })));
        }

        sliders.Add(BuildSliderRow("Plugin Spacing", d.General.ItemGapDip, 0, 24, 1, " dp", true,
            v => _vm.UpdateDraft(cfg => cfg with { General = cfg.General with { ItemGapDip = (float)v } })));
        if (shape != BarShapeMode.DockedBar)
        {
            sliders.Add(BuildSliderRow(
                shape == BarShapeMode.TopNotch ? "Bottom Corner Radius" : "Corner Radius",
                d.Appearance.PillCornerRadiusDip,
                shape == BarShapeMode.TopNotch ? 4 : 0,
                28,
                1,
                " dp",
                true,
                v => _vm.UpdateDraft(cfg => cfg with { Appearance = cfg.Appearance with { PillCornerRadiusDip = (float)v } })));
        }

        sliders.Add(BuildSliderRow("Horizontal Padding", d.General.HorizontalPaddingDip, 4, 36, 1, " dp", true,
            v => _vm.UpdateDraft(cfg => cfg with { General = cfg.General with { HorizontalPaddingDip = (float)v } })));

        for (int i = 0; i < sliders.Count; i += 2)
        {
            if (i + 1 < sliders.Count)
            {
                geoBody.Children.Add(BuildTwoColGrid(sliders[i], sliders[i + 1], 20));
            }
            else
            {
                geoBody.Children.Add(sliders[i]);
            }
        }

        geoBody.Children.Add(new Border
        {
            Height = 1,
            Background = (Brush)FindResource("BorderBrushSubtle"),
            Margin = new Thickness(0, 2, 0, 10),
        });
        FrameworkElement sepRow = BuildToggleRow(
            "Show Zone Separators (|)",
            "Render subtle etched hairline dividers between Left, Center, and Right zones.",
            d.General.ShowZoneSeparators,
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

        TabLayout.Children.Add(geoCard);
    }

    private static string? FindMatchingLayoutPresetName(RunicConfig d, BarShapeMode shape)
    {
        for (int i = 0; i < LayoutPresetCatalog.BuiltInPresets.Count; i++)
        {
            LayoutPreset p = LayoutPresetCatalog.BuiltInPresets[i];
            if (p.ShapeMode == shape &&
                SequenceEqualIgnoreCase(d.Layout.Left, p.Left) &&
                SequenceEqualIgnoreCase(d.Layout.Center, p.Center) &&
                SequenceEqualIgnoreCase(d.Layout.Right, p.Right))
            {
                return p.Name;
            }
        }

        for (int i = 0; i < d.Layout.SavedPresets.Count; i++)
        {
            SavedLayoutPreset sp = d.Layout.SavedPresets[i];
            if (sp.ShapeMode == shape &&
                SequenceEqualIgnoreCase(d.Layout.Left, sp.Left) &&
                SequenceEqualIgnoreCase(d.Layout.Center, sp.Center) &&
                SequenceEqualIgnoreCase(d.Layout.Right, sp.Right))
            {
                return sp.Name;
            }
        }

        return null;
    }

    private static bool SequenceEqualIgnoreCase(IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        if (a.Count != b.Count)
        {
            return false;
        }

        for (int i = 0; i < a.Count; i++)
        {
            if (!string.Equals(a[i], b[i], StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private Border BuildShapeMiniGraphic(BarShapeMode mode, bool selected)
    {
        Brush accent = (Brush)FindResource(selected ? "AccentBrush" : "TextMutedBrush");
        Brush fill = (Brush)FindResource("BorderBrushStrong");
        Border canvas = new()
        {
            Height = 28,
            CornerRadius = new CornerRadius(6),
            Background = (Brush)FindResource("InputBgBrush"),
            Padding = new Thickness(6, 5, 6, 5),
        };
        Grid g = new();
        if (mode == BarShapeMode.DockedBar)
        {
            g.Children.Add(new Border { Height = 9, VerticalAlignment = VerticalAlignment.Top, Background = fill, BorderBrush = accent, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(2) });
        }
        else if (mode == BarShapeMode.TopNotch)
        {
            g.Children.Add(new Border { Width = 58, Height = 11, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Background = fill, BorderBrush = accent, BorderThickness = new Thickness(1, 0, 1, 1), CornerRadius = new CornerRadius(0, 0, 5, 5) });
        }
        else if (mode == BarShapeMode.SegmentedIslands)
        {
            StackPanel sp = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 3, 0, 0) };
            sp.Children.Add(new Border { Width = 22, Height = 9, Background = fill, BorderBrush = accent, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 0, 5, 0) });
            sp.Children.Add(new Border { Width = 28, Height = 9, Background = fill, BorderBrush = accent, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 0, 5, 0) });
            sp.Children.Add(new Border { Width = 22, Height = 9, Background = fill, BorderBrush = accent, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4) });
            g.Children.Add(sp);
        }
        else
        {
            g.Children.Add(new Border { Width = 66, Height = 10, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 3, 0, 0), Background = fill, BorderBrush = accent, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5) });
        }

        canvas.Child = g;
        return canvas;
    }

    private Border BuildZoneTrough(string title, LayoutZone zone, IReadOnlyList<string> runeIds, BarShapeMode shape)
    {
        bool useSubPills = _vm.IsZoneUsingSubPills(zone);
        Border container = new()
        {
            CornerRadius = new CornerRadius(8),
            Background = (Brush)FindResource("InputBgBrush"),
            BorderBrush = (Brush)FindResource("BorderBrushStrong"),
            BorderThickness = new Thickness(1),
            MinHeight = 108,
            AllowDrop = true,
            Tag = zone.ToString(),
        };

        Grid root = new();
        Border glowOverlay = CreateDropGlowOverlay(new CornerRadius(7));
        StackPanel body = new() { Margin = new Thickness(10, 9, 10, 10) };

        DockPanel hdr = new() { Margin = new Thickness(0, 0, 0, 8) };
        StackPanel hdrRight = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        Button subBtn = new()
        {
            Style = (Style)FindResource("GhostButtonStyle"),
            Content = useSubPills ? "Sub-pills ON" : "Sub-pills",
            FontSize = 9.5,
            Padding = new Thickness(6, 2, 6, 2),
            Margin = new Thickness(0, 0, 6, 0),
        };
        subBtn.Click += (_, _) =>
        {
            _vm.SetZoneSubPills(zone, !useSubPills);
            RebuildLayoutTab();
        };
        hdrRight.Children.Add(subBtn);
        hdrRight.Children.Add(new TextBlock
        {
            Text = runeIds.Count.ToString(CultureInfo.InvariantCulture),
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            FontFamily = new FontFamily("Consolas, Segoe UI Variable Text"),
            Foreground = (Brush)FindResource("TextMutedBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        });
        DockPanel.SetDock(hdrRight, Dock.Right);
        hdr.Children.Add(hdrRight);
        hdr.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 10.5,
            FontWeight = FontWeights.Bold,
            Foreground = (Brush)FindResource("TextMutedBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        });
        body.Children.Add(hdr);

        if (runeIds.Count == 0)
        {
            body.Children.Add(new TextBlock
            {
                Text = "Drop rune here",
                FontSize = 11,
                Foreground = (Brush)FindResource("TextMutedBrush"),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 18, 0, 18),
            });
        }
        else
        {
            StackPanel stack = new();
            for (int i = 0; i < runeIds.Count; i++)
            {
                stack.Children.Add(BuildDraggableRuneChip(runeIds[i], zone, i, runeIds.Count, shape, useSubPills));
            }

            body.Children.Add(stack);
        }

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
        Background = (Brush)FindResource("MossSoftBrush"),
        BorderBrush = (Brush)FindResource("MossGlowBrush"),
        BorderThickness = new Thickness(1.5),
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

            glowOverlay.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(140)) { EasingFunction = easeOut });
        };
        surface.DragLeave += (_, _) =>
        {
            glowOverlay.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(120)) { EasingFunction = easeIn });
        };
        surface.Drop += (_, _) =>
        {
            glowOverlay.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(100)) { EasingFunction = easeIn });
        };
    }

    private Border BuildDraggableRuneChip(string runeId, LayoutZone zone, int index, int count, BarShapeMode shape, bool isSubPill)
    {
        RuneDescriptor desc = _vm.GetDescriptor(runeId);
        bool showPopOut = shape == BarShapeMode.SegmentedIslands && count > 1;
        TranslateTransform cardLift = new(0, 0);

        // Resting chips use solid 1px slate border (#3A413C); sub-pill adds subtle moss left hairline (zero resting dashed border)
        Border card = new()
        {
            Height = 36,
            CornerRadius = new CornerRadius(6),
            Background = (Brush)FindResource("CardHoverBgBrush"),
            BorderBrush = (Brush)FindResource("BorderBrushStrong"),
            BorderThickness = isSubPill ? new Thickness(2.5, 1, 1, 1.5) : new Thickness(1, 1, 1, 1.5),
            Margin = new Thickness(0, 0, 0, index == count - 1 ? 0 : 7),
            ClipToBounds = true,
            Cursor = Cursors.Hand,
            AllowDrop = true,
            RenderTransform = cardLift,
            Tag = Tuple.Create(runeId, zone, index),
        };
        if (isSubPill)
        {
            card.BorderBrush = (Brush)FindResource("MossBrush");
        }

        Grid chipGrid = new();

        Border hoverBorder = new()
        {
            CornerRadius = new CornerRadius(5),
            BorderBrush = (Brush)FindResource("AccentBrush"),
            BorderThickness = new Thickness(1),
            Opacity = 0,
            IsHitTestVisible = false,
        };

        DockPanel row = new() { Margin = new Thickness(10, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };

        StackPanel actionButtons = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.72 };
        if (index > 0)
        {
            actionButtons.Children.Add(BuildMiniActionBtn("↑", "Move up", () => { _vm.MoveRuneOrder(runeId, -1); RebuildLayoutTab(); }));
        }

        if (index < count - 1)
        {
            actionButtons.Children.Add(BuildMiniActionBtn("↓", "Move down", () => { _vm.MoveRuneOrder(runeId, 1); RebuildLayoutTab(); }));
        }

        if (showPopOut)
        {
            actionButtons.Children.Add(BuildMiniActionBtn("↗", "Pop out to new island", () => { _vm.MoveRuneToNewIsland(runeId, zone); RebuildLayoutTab(); }));
        }

        actionButtons.Children.Add(BuildMiniActionBtn("×", "Remove from bar", () => { _vm.SetRuneEnabled(runeId, false); RebuildLayoutTab(); }));
        DockPanel.SetDock(actionButtons, Dock.Right);
        row.Children.Add(actionButtons);

        StackPanel left = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(new Rectangle
        {
            Width = 5,
            Height = 5,
            Fill = (Brush)FindResource(isSubPill ? "MossGlowBrush" : "AccentBrush"),
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new RotateTransform(45),
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
        });
        left.Children.Add(new TextBlock
        {
            Text = desc.DisplayName,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        });
        row.Children.Add(left);

        CubicEase easeOut = new() { EasingMode = EasingMode.EaseOut };
        CubicEase easeIn = new() { EasingMode = EasingMode.EaseIn };
        card.MouseEnter += (_, _) =>
        {
            cardLift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-1.0, TimeSpan.FromMilliseconds(130)) { EasingFunction = easeOut });
            hoverBorder.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(130)) { EasingFunction = easeOut });
            actionButtons.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(120)));
        };
        card.MouseLeave += (_, _) =>
        {
            cardLift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(120)) { EasingFunction = easeIn });
            hoverBorder.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(120)) { EasingFunction = easeIn });
            actionButtons.BeginAnimation(OpacityProperty, new DoubleAnimation(0.72, TimeSpan.FromMilliseconds(120)));
        };

        chipGrid.Children.Add(hoverBorder);
        chipGrid.Children.Add(row);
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
            Width = 22,
            Height = 22,
            FontSize = 11,
            Padding = new Thickness(0),
            Cursor = Cursors.Hand,
            ToolTip = tooltip,
            Template = BuildFlatButtonTemplate(),
        };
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

    // ------------------------------------------------------------------
    // Tab 3: Modules (2-Column Carved Rune Cards + Counted Category Chips)
    // ------------------------------------------------------------------
    private void RebuildModulesTab()
    {
        TabModules.Children.Clear();
        IReadOnlyList<RuneDescriptor> allRunes = _vm.GetAllRunes();

        // Header Row: Title/Desc left, Search groove + Open Folder + Rescan right
        DockPanel hdr = new() { Margin = new Thickness(0, 0, 0, 14) };
        StackPanel rightTools = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

        Grid searchWrap = new() { Width = 230, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        TextBox searchBox = new()
        {
            Style = (Style)FindResource("DarkTextBoxStyle"),
            Text = _moduleSearch,
            Height = 32,
            Padding = new Thickness(30, 5, 10, 5),
        };
        FrameworkElement searchIco = CustomizerIcons.Create(CustomizerIcons.Search, 13, (Brush)FindResource("TextMutedBrush"), 1.7);
        searchIco.HorizontalAlignment = HorizontalAlignment.Left;
        searchIco.Margin = new Thickness(10, 0, 0, 0);
        searchIco.IsHitTestVisible = false;
        TextBlock searchPh = new()
        {
            Text = "Search runes...",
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
        rightTools.Children.Add(searchWrap);

        Button openPluginsBtn = new() { Style = (Style)FindResource("GhostButtonStyle"), Content = "Open Folder", Height = 32, Padding = new Thickness(11, 0, 11, 0), Margin = new Thickness(0, 0, 6, 0) };
        openPluginsBtn.Click += OnOpenPluginsFolderClick;
        Button rescanBtn = new() { Style = (Style)FindResource("GhostButtonStyle"), Content = "Rescan", Height = 32, Padding = new Thickness(11, 0, 11, 0) };
        rescanBtn.Click += OnRescanPluginsClick;
        rightTools.Children.Add(openPluginsBtn);
        rightTools.Children.Add(rescanBtn);
        DockPanel.SetDock(rightTools, Dock.Right);
        hdr.Children.Add(rightTools);

        StackPanel titleBlock = new() { Margin = new Thickness(0, 0, 14, 0) };
        StackPanel titleRow = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        titleRow.Children.Add(BuildAmberDiamond(8));
        titleRow.Children.Add(new TextBlock
        {
            Text = "Modules",
            FontSize = 22,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
            Margin = new Thickness(10, 0, 0, 0),
        });
        titleBlock.Children.Add(titleRow);
        titleBlock.Children.Add(new TextBlock
        {
            Text = "Search, filter, toggle, and configure active Runic bar modules.",
            FontSize = 12.5,
            Foreground = (Brush)FindResource("TextSecondaryBrush"),
            Margin = new Thickness(18, 4, 0, 0),
        });
        hdr.Children.Add(titleBlock);
        TabModules.Children.Add(hdr);

        // Filter Bar Row: Category chips with counts left | Settings View (Drawer | Inline) right
        DockPanel filterBar = new() { Margin = new Thickness(0, 0, 0, 14) };
        StackPanel viewRight = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        viewRight.Children.Add(new TextBlock
        {
            Text = "Settings View",
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextMutedBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
        });
        FrameworkElement viewSeg = BuildSegmentedRow(
            string.Empty,
            [("Drawer", "Drawer"), ("Inline", "Inline")],
            _vm.Preferences.ModuleSettingsView,
            v => _vm.SetModuleSettingsView(v));
        viewSeg.Margin = new Thickness(0);
        viewRight.Children.Add(viewSeg);
        DockPanel.SetDock(viewRight, Dock.Right);
        filterBar.Children.Add(viewRight);

        string[] categories = ["All", "System", "Media", "Telemetry", "Productivity", "Developer", "Shell", "Plugins"];
        WrapPanel catWrap = new() { VerticalAlignment = VerticalAlignment.Center };
        for (int i = 0; i < categories.Length; i++)
        {
            string cat = categories[i];
            int count = cat == "All"
                ? allRunes.Count
                : allRunes.Count(r => string.Equals(r.Category, cat, StringComparison.OrdinalIgnoreCase));
            if (cat == "Plugins" && count == 0)
            {
                continue;
            }

            bool active = string.Equals(_moduleCategory, cat, StringComparison.OrdinalIgnoreCase);
            Button chip = new()
            {
                Style = active ? (Style)FindResource("AmberOutlineButtonStyle") : (Style)FindResource("GhostButtonStyle"),
                Content = string.Create(CultureInfo.InvariantCulture, $"{cat} ({count})"),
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

        filterBar.Children.Add(catWrap);
        TabModules.Children.Add(filterBar);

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

        // Inline expanded panel renders above the 2-column grid (mirrors approved HTML)
        bool isInlineMode = string.Equals(_vm.Preferences.ModuleSettingsView, "Inline", StringComparison.OrdinalIgnoreCase);
        if (isInlineMode && _expandedInlineRuneId is not null)
        {
            RuneDescriptor expandedDesc = _vm.GetDescriptor(_expandedInlineRuneId);
            Border inlineCard = BuildCard(out StackPanel inlineBody, marginBottom: 14);
            DockPanel ih = new() { Margin = new Thickness(0, 0, 0, 8) };
            Button closeBtn = new()
            {
                Style = (Style)FindResource("GhostButtonStyle"),
                Content = "Close Inline",
                Padding = new Thickness(10, 4, 10, 4),
                FontSize = 11.5,
            };
            closeBtn.Click += (_, _) =>
            {
                _expandedInlineRuneId = null;
                PopulateFilteredModuleList();
            };
            DockPanel.SetDock(closeBtn, Dock.Right);
            ih.Children.Add(closeBtn);
            ih.Children.Add(new TextBlock
            {
                Text = $"{expandedDesc.DisplayName} · {expandedDesc.Id}",
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("TextPrimaryBrush"),
                VerticalAlignment = VerticalAlignment.Center,
            });
            inlineBody.Children.Add(ih);
            StackPanel settingsHost = new();
            PopulateRuneSettingsPanel(settingsHost, expandedDesc.Id);
            inlineBody.Children.Add(settingsHost);
            listHost.Children.Add(inlineCard);
        }

        // 2-Column Carved Rune Card Grid
        for (int i = 0; i < filtered.Count; i += 2)
        {
            Border leftCard = BuildModuleCard(filtered[i]);
            if (i + 1 < filtered.Count)
            {
                Border rightCard = BuildModuleCard(filtered[i + 1]);
                leftCard.VerticalAlignment = VerticalAlignment.Stretch;
                rightCard.VerticalAlignment = VerticalAlignment.Stretch;
                listHost.Children.Add(BuildTwoColGrid(leftCard, rightCard, 12));
            }
            else
            {
                Border spacer = new();
                listHost.Children.Add(BuildTwoColGrid(leftCard, spacer, 12));
            }
        }
    }

    private Border BuildModuleCard(RuneDescriptor desc)
    {
        bool enabled = _vm.IsRuneEnabled(desc.Id);
        bool isMoss = desc.Category is "System" or "Telemetry" or "Productivity";

        Border card = BuildCard(out StackPanel body, marginBottom: 0);
        card.Padding = new Thickness(14, 13, 14, 13);

        Grid layout = new();
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // Top-aligned 38x38 recessed icon socket
        Border socket = new()
        {
            Width = 38,
            Height = 38,
            CornerRadius = new CornerRadius(8),
            Background = (Brush)FindResource("InputBgBrush"),
            BorderBrush = (Brush)FindResource(isMoss ? "MossBrush" : "BorderBrushSubtle"),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 12, 0),
            VerticalAlignment = VerticalAlignment.Top,
            Child = CustomizerIcons.Create(CustomizerIcons.ForRune(desc.Id), 17.5, (Brush)FindResource(isMoss ? "MossGlowBrush" : "AccentBrush"), 1.65),
        };
        Grid.SetColumn(socket, 0);
        layout.Children.Add(socket);

        DockPanel rightCol = new() { LastChildFill = true };

        // Bottom-left Configure button pinned down
        StackPanel footRow = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        Button configBtn = new()
        {
            Style = (Style)FindResource("GhostButtonStyle"),
            Content = "Configure",
            Padding = new Thickness(11, 4, 11, 4),
            FontSize = 11.5,
        };
        configBtn.Click += (_, _) => OpenRuneSettings(desc.Id);
        footRow.Children.Add(configBtn);
        DockPanel.SetDock(footRow, Dock.Bottom);
        rightCol.Children.Add(footRow);

        // Top line: Title + monospace ID left, Matte moss toggle right
        DockPanel headLine = new() { Margin = new Thickness(0, 0, 0, 6) };
        CheckBox toggle = new()
        {
            Style = (Style)FindResource("PillToggleStyle"),
            IsChecked = enabled,
            VerticalAlignment = VerticalAlignment.Top,
        };
        toggle.Checked += (_, _) => { _vm.SetRuneEnabled(desc.Id, true); PopulateFilteredModuleList(); };
        toggle.Unchecked += (_, _) => { _vm.SetRuneEnabled(desc.Id, false); PopulateFilteredModuleList(); };
        DockPanel.SetDock(toggle, Dock.Right);
        headLine.Children.Add(toggle);

        StackPanel titleStack = new() { Margin = new Thickness(0, 0, 10, 0) };
        titleStack.Children.Add(new TextBlock
        {
            Text = desc.DisplayName,
            FontSize = 13.5,
            FontWeight = FontWeights.Bold,
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        titleStack.Children.Add(new TextBlock
        {
            Text = desc.IsExternal ? $"{desc.Id} · v{desc.Version}" : desc.Id,
            FontSize = 10.5,
            FontFamily = new FontFamily("Consolas, Segoe UI Variable Text"),
            Foreground = (Brush)FindResource("TextMutedBrush"),
            Margin = new Thickness(0, 1, 0, 0),
        });
        headLine.Children.Add(titleStack);
        DockPanel.SetDock(headLine, Dock.Top);
        rightCol.Children.Add(headLine);

        rightCol.Children.Add(new TextBlock
        {
            Text = desc.IsExternal && desc.Status != PluginLoadStatus.Loaded ? $"{desc.Status}: {desc.ErrorMessage}" : desc.Description,
            FontSize = 11.5,
            Foreground = desc.IsExternal && desc.Status != PluginLoadStatus.Loaded
                ? (Brush)FindResource("DangerBrush")
                : (Brush)FindResource("TextSecondaryBrush"),
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 16,
        });

        Grid.SetColumn(rightCol, 1);
        layout.Children.Add(rightCol);
        body.Children.Add(layout);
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
