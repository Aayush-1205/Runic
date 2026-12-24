using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Runic.Config.Schema;
using Runic.Core.Models;
using Runic.Rendering.Painting;

namespace Runic.App.Customizer;

public sealed partial class CustomizerWindow : Window
{
    private const string RuneDragFormat = "Runic.Customizer.RuneId";

    private readonly CustomizerViewModel _vm;
    private readonly DispatcherTimer _toastTimer;
    private string _activeTab = "Overview";
    private string? _activePopoverRuneId;
    private string? _openDrawerRuneId;
    private string? _expandedInlineRuneId;
    private string? _recordingHotkeyModuleId;
    private string _moduleSearch = string.Empty;
    private string _moduleCategory = "All";
    private bool _showAllThemes;
    private bool _configInspectorOpen;
    private bool _isClosing;
    private Point _dragStartPoint;
    private string? _dragCandidateRuneId;

    internal CustomizerWindow(CustomizerViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        _vm = viewModel;

        InitializeComponent();

        _toastTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(2.8),
        };
        _toastTimer.Tick += OnToastTimerTick;

        InitializeChromeIcons();
        InitializeSidebarNavContent();

        _vm.DraftChanged += OnDraftChanged;
        _vm.PreferencesChanged += OnPreferencesChanged;
        _vm.StatusChanged += OnStatusChanged;
        _vm.ExternalConfigSynced += OnExternalConfigSynced;
        _vm.ThemeUpdated += OnThemeUpdated;
        _vm.PluginsUpdated += OnPluginsUpdated;
        _vm.HotkeyConflictsUpdated += OnHotkeyConflictsUpdated;

        StateChanged += OnWindowStateChanged;
        Closed += OnWindowClosed;

        ApplyCustomizerTheme(_vm.Preferences.CustomizerTheme, _vm.Draft);
        LivePreviewToggle.IsChecked = _vm.Preferences.LivePreviewExpanded;
        ApplyLivePreviewExpanded(_vm.Preferences.LivePreviewExpanded, animate: false);

        RefreshAll();
    }

    // ------------------------------------------------------------------
    // Window Chrome & Lifecycle
    // ------------------------------------------------------------------
    private void InitializeChromeIcons()
    {
        double dpiScale = Math.Max(1.0, VisualTreeHelper.GetDpi(this).DpiScaleX);
        int minPx = Math.Max(48, (int)Math.Ceiling(24.0 * dpiScale));
        if (CustomizerIcons.LoadAppIconFrame(minPx) is ImageSource crispFrame)
        {
            BrandIconImage.Source = crispFrame;
        }

        Brush primary = (Brush)FindResource("TextPrimaryBrush");
        Brush secondary = (Brush)FindResource("TextSecondaryBrush");

        WinMinButton.Content = CustomizerIcons.Create(CustomizerIcons.WinMin, 11, secondary, 1.6);
        UpdateMaxRestoreIcon();
        WinCloseButton.Content = CustomizerIcons.Create(CustomizerIcons.WinClose, 11, primary, 1.6);
    }

    private void UpdateMaxRestoreIcon()
    {
        Brush secondary = (Brush)FindResource("TextSecondaryBrush");
        Geometry geo = WindowState == WindowState.Maximized ? CustomizerIcons.WinRestore : CustomizerIcons.WinMax;
        WinMaxButton.Content = CustomizerIcons.Create(geo, 10.5, secondary, 1.5);
        WinMaxButton.ToolTip = WindowState == WindowState.Maximized ? "Restore" : "Maximize";
        RootWindowBorder.BorderThickness = WindowState == WindowState.Maximized ? new Thickness(0) : new Thickness(1);
    }

    private void InitializeSidebarNavContent()
    {
        (RadioButton Btn, Geometry Icon, string Label)[] items =
        [
            (NavOverview, CustomizerIcons.Home, "Overview"),
            (NavLayout, CustomizerIcons.Layout, "Bar & Layout"),
            (NavModules, CustomizerIcons.Modules, "Modules"),
            (NavThemes, CustomizerIcons.Palette, "Themes & Glass"),
            (NavBehavior, CustomizerIcons.Behavior, "Behavior"),
            (NavMotion, CustomizerIcons.Motion, "Motion"),
            (NavAdvanced, CustomizerIcons.Advanced, "Advanced"),
        ];

        for (int i = 0; i < items.Length; i++)
        {
            (RadioButton btn, Geometry icon, string label) = items[i];
            StackPanel row = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            FrameworkElement iconEl = CustomizerIcons.Create(icon, 15, (Brush)FindResource("TextSecondaryBrush"), 1.7);
            iconEl.Margin = new Thickness(4, 0, 10, 0);
            TextBlock tb = new() { Text = label, VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(iconEl);
            row.Children.Add(tb);
            btn.Content = row;
        }
    }

    private void OnWindowStateChanged(object? sender, EventArgs e) => UpdateMaxRestoreIcon();

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximizeRestoreClick(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnCloseWindowClick(object sender, RoutedEventArgs e) => Close();

    private void OnToastTimerTick(object? sender, EventArgs e) => HideToast();

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _isClosing = true;
        _toastTimer.Stop();
        _toastTimer.Tick -= OnToastTimerTick;
        StateChanged -= OnWindowStateChanged;
        Closed -= OnWindowClosed;
        _vm.DraftChanged -= OnDraftChanged;
        _vm.PreferencesChanged -= OnPreferencesChanged;
        _vm.StatusChanged -= OnStatusChanged;
        _vm.ExternalConfigSynced -= OnExternalConfigSynced;
        _vm.ThemeUpdated -= OnThemeUpdated;
        _vm.PluginsUpdated -= OnPluginsUpdated;
        _vm.HotkeyConflictsUpdated -= OnHotkeyConflictsUpdated;
        _vm.Close();
        Content = null;
        Resources.MergedDictionaries.Clear();
    }

    // ------------------------------------------------------------------
    // Customizer Theme Engine (Obsidian | Graphite | Follow Bar Theme)
    // ------------------------------------------------------------------
    private void ApplyCustomizerTheme(string mode, RunicConfig draft)
    {
        Color appBg;
        Color chromeBg;
        Color sidebarBg;
        Color cardBg;
        Color cardHover;
        Color inputBg;
        Color borderSubtle;
        Color borderStrong;
        Color textPrimary;
        Color textSecondary;
        Color textMuted;
        Color accent;

        if (string.Equals(mode, "Graphite", StringComparison.OrdinalIgnoreCase))
        {
            appBg = Color.FromRgb(0x18, 0x1B, 0x22);
            chromeBg = Color.FromRgb(0x1E, 0x22, 0x2B);
            sidebarBg = Color.FromRgb(0x1B, 0x1E, 0x26);
            cardBg = Color.FromRgb(0x23, 0x28, 0x33);
            cardHover = Color.FromRgb(0x2B, 0x31, 0x3E);
            inputBg = Color.FromRgb(0x19, 0x1D, 0x25);
            borderSubtle = Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF);
            borderStrong = Color.FromArgb(0x42, 0xFF, 0xFF, 0xFF);
            textPrimary = Color.FromRgb(0xF0, 0xF3, 0xF8);
            textSecondary = Color.FromRgb(0xA6, 0xB0, 0xC2);
            textMuted = Color.FromRgb(0x74, 0x80, 0x96);
            accent = ParseColorOr(draft.Appearance.AccentHex, Color.FromRgb(0x89, 0xB4, 0xFA));
        }
        else if (string.Equals(mode, "Follow Bar Theme", StringComparison.OrdinalIgnoreCase))
        {
            Color baseTint = ParseColorOr(draft.Appearance.SurfaceTintHex, Color.FromRgb(0x0E, 0x11, 0x17));
            double lum = (0.299 * baseTint.R) + (0.587 * baseTint.G) + (0.114 * baseTint.B);
            bool isLight = lum > 150;
            // Clamp Customizer surface contrast so text always remains sharply readable.
            appBg = isLight ? Blend(baseTint, Colors.White, 0.25) : Blend(baseTint, Color.FromRgb(0x05, 0x07, 0x0A), 0.35);
            chromeBg = isLight ? Blend(baseTint, Color.FromRgb(0xE8, 0xEC, 0xF2), 0.30) : Blend(baseTint, Colors.White, 0.04);
            sidebarBg = isLight ? Blend(baseTint, Color.FromRgb(0xEE, 0xF1, 0xF6), 0.20) : Blend(baseTint, Colors.Black, 0.14);
            cardBg = isLight ? Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF) : Blend(baseTint, Colors.White, 0.08);
            cardHover = isLight ? Color.FromRgb(0xF1, 0xF5, 0xF9) : Blend(baseTint, Colors.White, 0.13);
            inputBg = isLight ? Color.FromRgb(0xEA, 0xEE, 0xF5) : Blend(baseTint, Colors.Black, 0.24);
            borderSubtle = isLight ? Color.FromArgb(0x24, 0x0F, 0x17, 0x2A) : Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF);
            borderStrong = isLight ? Color.FromArgb(0x40, 0x0F, 0x17, 0x2A) : Color.FromArgb(0x42, 0xFF, 0xFF, 0xFF);
            textPrimary = isLight ? Color.FromRgb(0x11, 0x18, 0x27) : Color.FromRgb(0xF3, 0xF6, 0xFB);
            textSecondary = isLight ? Color.FromRgb(0x47, 0x55, 0x69) : Color.FromRgb(0xA4, 0xB0, 0xC4);
            textMuted = isLight ? Color.FromRgb(0x64, 0x74, 0x8B) : Color.FromRgb(0x74, 0x81, 0x97);
            accent = ParseColorOr(draft.Appearance.AccentHex, Color.FromRgb(0x6C, 0xA6, 0xFF));
        }
        else // Obsidian (default)
        {
            appBg = Color.FromRgb(0x0A, 0x0C, 0x10);
            chromeBg = Color.FromRgb(0x0E, 0x11, 0x17);
            sidebarBg = Color.FromRgb(0x0C, 0x0F, 0x14);
            cardBg = Color.FromRgb(0x13, 0x17, 0x20);
            cardHover = Color.FromRgb(0x1A, 0x20, 0x2C);
            inputBg = Color.FromRgb(0x0F, 0x13, 0x1B);
            borderSubtle = Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF);
            borderStrong = Color.FromArgb(0x3D, 0xFF, 0xFF, 0xFF);
            textPrimary = Color.FromRgb(0xF3, 0xF6, 0xFB);
            textSecondary = Color.FromRgb(0x9A, 0xA4, 0xB7);
            textMuted = Color.FromRgb(0x68, 0x73, 0x87);
            accent = ParseColorOr(draft.Appearance.AccentHex, Color.FromRgb(0x6C, 0xA6, 0xFF));
        }

        double accentLum = (0.299 * accent.R) + (0.587 * accent.G) + (0.114 * accent.B);
        Color accentText = accentLum > 145 ? Color.FromRgb(0x0B, 0x10, 0x1A) : Colors.White;

        SetBrush("AppBgBrush", appBg);
        SetBrush("ChromeBgBrush", chromeBg);
        SetBrush("SidebarBgBrush", sidebarBg);
        SetBrush("CardBgBrush", cardBg);
        SetBrush("CardHoverBgBrush", cardHover);
        SetBrush("InputBgBrush", inputBg);
        SetBrush("BorderBrushSubtle", borderSubtle);
        SetBrush("BorderBrushStrong", borderStrong);
        SetBrush("TextPrimaryBrush", textPrimary);
        SetBrush("TextSecondaryBrush", textSecondary);
        SetBrush("TextMutedBrush", textMuted);
        SetBrush("AccentBrush", accent);
        SetBrush("AccentSoftBrush", Color.FromArgb(0x2A, accent.R, accent.G, accent.B));
        SetBrush("AccentTextBrush", accentText);

        InitializeChromeIcons();
        InitializeSidebarNavContent();
    }

    private void SetBrush(string key, Color color)
    {
        SolidColorBrush brush = new(color);
        brush.Freeze();
        Resources[key] = brush;
    }

    // ------------------------------------------------------------------
    // Conditional Live Bar Preview Strip
    // ------------------------------------------------------------------
    private void OnLivePreviewToggleClick(object sender, RoutedEventArgs e)
    {
        bool expanded = LivePreviewToggle.IsChecked == true;
        _vm.SetLivePreviewExpanded(expanded);
        ApplyLivePreviewExpanded(expanded, animate: true);
        if (expanded)
        {
            RebuildLivePreview();
        }
    }

    private void ApplyLivePreviewExpanded(bool expanded, bool animate)
    {
        double targetHeight = expanded ? 128 : 0;
        double targetOpacity = expanded ? 1.0 : 0.0;

        if (!animate)
        {
            LivePreviewContainer.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
            LivePreviewContainer.Height = targetHeight;
            LivePreviewContainer.Opacity = targetOpacity;
            return;
        }

        if (expanded)
        {
            LivePreviewContainer.Visibility = Visibility.Visible;
        }

        DoubleAnimation heightAnim = new(targetHeight, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        DoubleAnimation opacityAnim = new(targetOpacity, TimeSpan.FromMilliseconds(180));

        if (!expanded)
        {
            heightAnim.Completed += (_, _) =>
            {
                if (LivePreviewToggle.IsChecked != true)
                {
                    LivePreviewContainer.Visibility = Visibility.Collapsed;
                }
            };
        }

        LivePreviewContainer.BeginAnimation(HeightProperty, heightAnim);
        LivePreviewContainer.BeginAnimation(OpacityProperty, opacityAnim);
    }

    private void RebuildLivePreview()
    {
        if (LivePreviewToggle.IsChecked != true)
        {
            return;
        }

        PreviewBarHost.Children.Clear();
        RunicConfig d = _vm.Draft;
        BarShapeMode shape = CustomizerViewModel.GetEffectiveShapeMode(d);
        double barH = Math.Clamp(d.General.BarHeightDip, 24, 56);
        double topOff = shape == BarShapeMode.TopNotch || shape == BarShapeMode.DockedBar ? 0 : Math.Clamp(d.General.TopOffsetDip, 0, 26);
        double hPad = Math.Clamp(d.General.HorizontalPaddingDip, 4, 32);
        double radius = shape == BarShapeMode.DockedBar ? 0 : Math.Clamp(d.Appearance.PillCornerRadiusDip, 0, barH * 0.5);
        double islandGap = Math.Clamp(d.General.IslandGapDip, 4, 24);

        Brush barBg = BuildPreviewSurfaceBrush(d.Appearance);
        Brush barBorder = CreateAlphaBrush(d.Appearance.BorderColorHex, d.Appearance.BorderOpacity);
        Brush textPrimary = CreateFrozenBrush(ParseColorOr(d.Appearance.TextPrimaryHex, Colors.White));
        Brush textSecondary = CreateFrozenBrush(ParseColorOr(d.Appearance.TextSecondaryHex, Color.FromRgb(0xA0, 0xAA, 0xBD)));
        Brush accent = CreateFrozenBrush(ParseColorOr(d.Appearance.AccentHex, Color.FromRgb(0x6C, 0xA6, 0xFF)));

        PreviewDesktopCanvas.Height = Math.Max(92, barH + topOff + 44);
        if (LivePreviewContainer.Height > 0 && LivePreviewToggle.IsChecked == true)
        {
            LivePreviewContainer.Height = PreviewDesktopCanvas.Height + 20;
        }

        Grid host = new()
        {
            Margin = new Thickness(shape == BarShapeMode.DockedBar ? 0 : 12, topOff, shape == BarShapeMode.DockedBar ? 0 : 12, 0),
            HorizontalAlignment = shape is BarShapeMode.DockedBar or BarShapeMode.SegmentedIslands ? HorizontalAlignment.Stretch : HorizontalAlignment.Center,
        };

        if (shape == BarShapeMode.SegmentedIslands)
        {
            host.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            host.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Auto) });
            host.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            Border leftIsl = BuildPreviewIsland(d.Layout.Left, barH, hPad, radius, barBg, barBorder, textPrimary, textSecondary, accent, d.Typography, islandGap);
            leftIsl.HorizontalAlignment = HorizontalAlignment.Left;
            Grid.SetColumn(leftIsl, 0);
            host.Children.Add(leftIsl);

            Border centerIsl = BuildPreviewIsland(d.Layout.Center, barH, hPad, radius, barBg, barBorder, textPrimary, textSecondary, accent, d.Typography, islandGap);
            centerIsl.HorizontalAlignment = HorizontalAlignment.Center;
            centerIsl.Margin = new Thickness(islandGap, 0, islandGap, 0);
            Grid.SetColumn(centerIsl, 1);
            host.Children.Add(centerIsl);

            Border rightIsl = BuildPreviewIsland(d.Layout.Right, barH, hPad, radius, barBg, barBorder, textPrimary, textSecondary, accent, d.Typography, islandGap);
            rightIsl.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(rightIsl, 2);
            host.Children.Add(rightIsl);
        }
        else if (shape == BarShapeMode.DockedBar)
        {
            Border bar = new()
            {
                Height = barH,
                Background = barBg,
                BorderBrush = barBorder,
                BorderThickness = new Thickness(0, 0, 0, Math.Max(0, d.Appearance.BorderWidthDip)),
                Padding = new Thickness(hPad, 0, hPad, 0),
            };
            Grid g = new();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Auto) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            StackPanel lp = BuildPreviewRuneStrip(d.Layout.Left, textPrimary, textSecondary, accent, d.Typography);
            lp.HorizontalAlignment = HorizontalAlignment.Left;
            StackPanel cp = BuildPreviewRuneStrip(d.Layout.Center, textPrimary, textSecondary, accent, d.Typography);
            cp.HorizontalAlignment = HorizontalAlignment.Center;
            StackPanel rp = BuildPreviewRuneStrip(d.Layout.Right, textPrimary, textSecondary, accent, d.Typography);
            rp.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(lp, 0);
            Grid.SetColumn(cp, 1);
            Grid.SetColumn(rp, 2);
            g.Children.Add(lp);
            g.Children.Add(cp);
            g.Children.Add(rp);
            bar.Child = g;
            host.Children.Add(bar);
        }
        else
        {
            CornerRadius cr = shape == BarShapeMode.TopNotch
                ? new CornerRadius(0, 0, radius, radius)
                : new CornerRadius(radius);

            List<string> combined = [.. d.Layout.Left, .. d.Layout.Center, .. d.Layout.Right];
            Border pill = new()
            {
                Height = barH,
                Background = barBg,
                BorderBrush = barBorder,
                BorderThickness = shape == BarShapeMode.TopNotch
                    ? new Thickness(d.Appearance.BorderWidthDip, 0, d.Appearance.BorderWidthDip, d.Appearance.BorderWidthDip)
                    : new Thickness(d.Appearance.BorderWidthDip),
                CornerRadius = cr,
                Padding = new Thickness(hPad, 0, hPad, 0),
                Child = BuildPreviewRuneStrip(combined, textPrimary, textSecondary, accent, d.Typography),
            };
            if (shape == BarShapeMode.FloatingPill && d.Appearance.ShadowOpacity > 0.02f)
            {
                pill.Effect = new DropShadowEffect
                {
                    BlurRadius = 16,
                    ShadowDepth = 4,
                    Opacity = Math.Clamp(d.Appearance.ShadowOpacity, 0, 0.7),
                    Color = Colors.Black,
                };
            }

            host.Children.Add(pill);
        }

        PreviewBarHost.Children.Add(host);

        // Optional inline preview popover when user clicks a mock pill
        if (_activePopoverRuneId is not null)
        {
            RuneDescriptor desc = _vm.GetDescriptor(_activePopoverRuneId);
            Border pop = new()
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, topOff + barH + 6, 0, 0),
                CornerRadius = new CornerRadius(10),
                Background = BuildPreviewSurfaceBrush(d.Appearance with { SurfaceOpacity = Math.Max(0.88f, d.Appearance.SurfaceOpacity) }),
                BorderBrush = barBorder,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 6, 12, 6),
                Child = new TextBlock
                {
                    Text = $"{desc.DisplayName} preview popover · click pill again to dismiss",
                    FontSize = 11,
                    Foreground = textPrimary,
                },
            };
            PreviewBarHost.Children.Add(pop);
        }

        PreviewMetaLabel.Text = string.Create(
            CultureInfo.InvariantCulture,
            $"{CustomizerViewModel.GetShapeDisplayName(shape)} · {d.General.BarHeightDip:0}dp · {d.Appearance.ThemePresetId}");
    }

    private Border BuildPreviewIsland(
        IReadOnlyList<string> ids,
        double height,
        double hPad,
        double radius,
        Brush bg,
        Brush border,
        Brush textPrimary,
        Brush textSecondary,
        Brush accent,
        TypographyConfig typ,
        double gap)
    {
        _ = gap;
        if (ids.Count == 0)
        {
            return new Border { Visibility = Visibility.Collapsed };
        }

        return new Border
        {
            Height = height,
            Background = bg,
            BorderBrush = border,
            BorderThickness = new Thickness(_vm.Draft.Appearance.BorderWidthDip),
            CornerRadius = new CornerRadius(radius),
            Padding = new Thickness(Math.Max(8, hPad * 0.8), 0, Math.Max(8, hPad * 0.8), 0),
            Child = BuildPreviewRuneStrip(ids, textPrimary, textSecondary, accent, typ),
        };
    }

    private StackPanel BuildPreviewRuneStrip(
        IReadOnlyList<string> ids,
        Brush textPrimary,
        Brush textSecondary,
        Brush accent,
        TypographyConfig typ)
    {
        StackPanel sp = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (ids.Count == 0)
        {
            sp.Children.Add(new TextBlock { Text = "Empty bar", FontSize = 11, Foreground = textSecondary, VerticalAlignment = VerticalAlignment.Center });
            return sp;
        }

        for (int i = 0; i < ids.Count; i++)
        {
            string id = ids[i];
            RuneDescriptor desc = _vm.GetDescriptor(id);
            string sample = id.ToLowerInvariant() switch
            {
                "runic.clock" => "10:42",
                "runic.media" => "Now Playing",
                "runic.volume" => "64%",
                "runic.battery" => "84%",
                "runic.system" => "Wi-Fi",
                "runic.weather" => "19°C",
                "runic.cpu" => "13%",
                "runic.ram" => "64%",
                "runic.gpu" => "15%",
                "runic.traffic" => "↓2.4M ↑420K",
                "runic.stats" => "CPU 13%",
                "runic.timer" => "25:00",
                _ => desc.DisplayName,
            };

            Button pillBtn = new()
            {
                Tag = id,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                Padding = new Thickness(7, 3, 7, 3),
                Margin = new Thickness(i == 0 ? 0 : 4, 0, 0, 0),
            };
            pillBtn.Template = BuildFlatButtonTemplate();

            StackPanel inner = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            FrameworkElement ico = CustomizerIcons.Create(CustomizerIcons.ForRune(id), 12, i == 0 ? accent : textSecondary, 1.7);
            ico.Margin = new Thickness(0, 0, 5, 0);
            inner.Children.Add(ico);
            inner.Children.Add(new TextBlock
            {
                Text = sample,
                FontFamily = new FontFamily(string.IsNullOrWhiteSpace(typ.FontFamily) ? "Segoe UI Variable Text" : typ.FontFamily),
                FontSize = Math.Clamp(typ.BaseFontSizeDip - 1.0, 9.5, 14),
                FontWeight = FontWeights.Medium,
                Foreground = string.Equals(_activePopoverRuneId, id, StringComparison.OrdinalIgnoreCase) ? accent : textPrimary,
                VerticalAlignment = VerticalAlignment.Center,
            });

            pillBtn.Content = inner;
            pillBtn.Click += (_, _) =>
            {
                _activePopoverRuneId = string.Equals(_activePopoverRuneId, id, StringComparison.OrdinalIgnoreCase) ? null : id;
                RebuildLivePreview();
            };
            sp.Children.Add(pillBtn);
        }

        return sp;
    }

    private static ControlTemplate BuildFlatButtonTemplate()
    {
        ControlTemplate tpl = new(typeof(Button));
        FrameworkElementFactory bd = new(typeof(Border));
        bd.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
        bd.SetValue(Border.PaddingProperty, new TemplateBindingExtension(PaddingProperty));
        FrameworkElementFactory cp = new(typeof(ContentPresenter));
        cp.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        cp.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        bd.AppendChild(cp);
        tpl.VisualTree = bd;
        return tpl;
    }

    private static Brush BuildPreviewSurfaceBrush(AppearanceConfig a)
    {
        if (a.SurfaceGradient.Enabled && a.SurfaceGradient.Stops.Count >= 2)
        {
            double rad = (a.SurfaceGradient.AngleDegrees - 90.0) * Math.PI / 180.0;
            double dx = Math.Cos(rad) * 0.5;
            double dy = Math.Sin(rad) * 0.5;
            LinearGradientBrush lgb = new()
            {
                StartPoint = new Point(0.5 - dx, 0.5 - dy),
                EndPoint = new Point(0.5 + dx, 0.5 + dy),
                Opacity = Math.Clamp(a.SurfaceOpacity, 0.2, 1.0),
            };
            for (int i = 0; i < a.SurfaceGradient.Stops.Count; i++)
            {
                GradientStopConfig s = a.SurfaceGradient.Stops[i];
                lgb.GradientStops.Add(new System.Windows.Media.GradientStop(ParseColorOr(s.ColorHex, Color.FromRgb(0x18, 0x1D, 0x28)), Math.Clamp(s.Offset, 0, 1)));
            }

            lgb.Freeze();
            return lgb;
        }

        return CreateAlphaBrush(a.SurfaceTintHex, Math.Clamp(a.SurfaceOpacity, 0.25f, 1.0f));
    }

    // ------------------------------------------------------------------
    // Navigation, Staging Bar, Review Popup & Toast
    // ------------------------------------------------------------------
    private void OnNavTabChecked(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton rb || rb.Tag is not string tabName || TabOverview is null)
        {
            return;
        }

        _activeTab = tabName;
        TabOverview.Visibility = tabName == "Overview" ? Visibility.Visible : Visibility.Collapsed;
        TabLayout.Visibility = tabName == "Layout" ? Visibility.Visible : Visibility.Collapsed;
        TabModules.Visibility = tabName == "Modules" ? Visibility.Visible : Visibility.Collapsed;
        TabThemes.Visibility = tabName == "Themes" ? Visibility.Visible : Visibility.Collapsed;
        TabBehavior.Visibility = tabName == "Behavior" ? Visibility.Visible : Visibility.Collapsed;
        TabMotion.Visibility = tabName == "Motion" ? Visibility.Visible : Visibility.Collapsed;
        TabAdvanced.Visibility = tabName == "Advanced" ? Visibility.Visible : Visibility.Collapsed;
        MainContentScroll.ScrollToTop();
        RebuildActiveTab();
    }

    private void JumpToTab(string tabName)
    {
        RadioButton? target = tabName switch
        {
            "Overview" => NavOverview,
            "Layout" => NavLayout,
            "Modules" => NavModules,
            "Themes" => NavThemes,
            "Behavior" => NavBehavior,
            "Motion" => NavMotion,
            "Advanced" => NavAdvanced,
            _ => null,
        };
        if (target is not null)
        {
            target.IsChecked = true;
        }
    }

    private void RefreshAll()
    {
        UpdateStagingChrome();
        RebuildLivePreview();
        RebuildActiveTab();
    }

    private void RebuildActiveTab()
    {
        switch (_activeTab)
        {
            case "Overview":
                RebuildOverviewTab();
                break;
            case "Layout":
                RebuildLayoutTab();
                break;
            case "Modules":
                RebuildModulesTab();
                break;
            case "Themes":
                RebuildThemesTab();
                break;
            case "Behavior":
                RebuildBehaviorTab();
                break;
            case "Motion":
                RebuildMotionTab();
                break;
            case "Advanced":
                RebuildAdvancedTab();
                break;
        }
    }

    private void UpdateStagingChrome()
    {
        IReadOnlyList<StagedChangeItem> changes = _vm.GetStagedChanges();
        int total = changes.Count;
        int selected = changes.Count(c => c.IsSelected);

        if (total == 0)
        {
            TopApplyButton.Content = "Up to date";
            TopApplyButton.IsEnabled = false;
            HideReviewBar();
            ReviewPopup.IsOpen = false;
        }
        else
        {
            TopApplyButton.Content = string.Create(CultureInfo.InvariantCulture, $"Apply to Bar ({selected})");
            TopApplyButton.IsEnabled = selected > 0;
            ReviewBarCountText.Text = total == 1
                ? "1 change staged"
                : string.Create(CultureInfo.InvariantCulture, $"{total} changes staged ({selected} selected)");
            ApplySelectedButton.IsEnabled = selected > 0;
            ShowReviewBar();
            if (ReviewPopup.IsOpen)
            {
                RebuildReviewChecklist(changes);
            }
        }
    }

    private void ShowReviewBar()
    {
        TabContentHost.Margin = new Thickness(26, 22, 26, 92);
        ReviewBar.IsHitTestVisible = true;
        if (ReviewBar.Visibility == Visibility.Visible)
        {
            return;
        }

        ReviewBar.Visibility = Visibility.Visible;
        DoubleAnimation slide = new(0, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        ReviewBarTransform.BeginAnimation(TranslateTransform.YProperty, slide);
    }

    private void HideReviewBar()
    {
        TabContentHost.Margin = new Thickness(26, 22, 26, 28);
        ReviewBar.IsHitTestVisible = false;
        if (ReviewBar.Visibility != Visibility.Visible)
        {
            return;
        }

        DoubleAnimation slide = new(80, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn },
        };
        slide.Completed += (_, _) =>
        {
            if (_vm.GetStagedChanges().Count == 0)
            {
                ReviewBar.Visibility = Visibility.Collapsed;
            }
        };
        ReviewBarTransform.BeginAnimation(TranslateTransform.YProperty, slide);
    }

    private void OnReviewToggleClick(object sender, RoutedEventArgs e)
    {
        if (ReviewPopup.IsOpen)
        {
            ReviewPopup.IsOpen = false;
            return;
        }

        RebuildReviewChecklist(_vm.GetStagedChanges());
        ReviewPopup.IsOpen = true;
    }

    private void RebuildReviewChecklist(IReadOnlyList<StagedChangeItem> changes)
    {
        ReviewChecklistPanel.Children.Clear();
        for (int i = 0; i < changes.Count; i++)
        {
            StagedChangeItem item = changes[i];
            Border row = new()
            {
                CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF)),
                Padding = new Thickness(10, 7, 10, 7),
                Margin = new Thickness(0, 0, 0, 5),
            };
            DockPanel dp = new();
            CheckBox cb = new()
            {
                IsChecked = item.IsSelected,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0),
                Cursor = Cursors.Hand,
            };
            string key = item.Key;
            cb.Checked += (_, _) => _vm.SetChangeSelected(key, true);
            cb.Unchecked += (_, _) => _vm.SetChangeSelected(key, false);
            DockPanel.SetDock(cb, Dock.Left);
            dp.Children.Add(cb);

            StackPanel meta = new();
            meta.Children.Add(new TextBlock
            {
                Text = $"{item.Category} · {item.Label}",
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("TextPrimaryBrush"),
            });
            meta.Children.Add(new TextBlock
            {
                Text = item.Summary,
                FontSize = 11,
                Foreground = (Brush)FindResource("TextMutedBrush"),
            });
            dp.Children.Add(meta);
            row.Child = dp;
            ReviewChecklistPanel.Children.Add(row);
        }
    }

    private void OnDiscardAllClick(object sender, RoutedEventArgs e)
    {
        ReviewPopup.IsOpen = false;
        _vm.DiscardAll();
        ApplyCustomizerTheme(_vm.Preferences.CustomizerTheme, _vm.Draft);
        RefreshAll();
    }

    private async void OnApplySelectedClick(object sender, RoutedEventArgs e)
    {
        ReviewPopup.IsOpen = false;
        TopApplyButton.IsEnabled = false;
        ApplySelectedButton.IsEnabled = false;
        try
        {
            _ = await _vm.ApplySelectedAsync().ConfigureAwait(true);
        }
        finally
        {
            if (!_isClosing)
            {
                ApplyCustomizerTheme(_vm.Preferences.CustomizerTheme, _vm.Draft);
                RefreshAll();
            }
        }
    }

    private void ShowToast(string message, bool isError)
    {
        ToastText.Text = message;
        ToastBanner.BorderBrush = isError ? (Brush)FindResource("DangerBrush") : (Brush)FindResource("AccentBrush");
        ToastBanner.Visibility = Visibility.Visible;
        ToastBanner.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(160)));
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void HideToast()
    {
        _toastTimer.Stop();
        DoubleAnimation fade = new(0.0, TimeSpan.FromMilliseconds(220));
        fade.Completed += (_, _) => ToastBanner.Visibility = Visibility.Collapsed;
        ToastBanner.BeginAnimation(OpacityProperty, fade);
    }

    // ------------------------------------------------------------------
    // Slide-Over Inspector Drawer (for Drawer Settings View)
    // ------------------------------------------------------------------
    private void OpenRuneSettings(string runeId)
    {
        if (string.Equals(_vm.Preferences.ModuleSettingsView, "Inline", StringComparison.OrdinalIgnoreCase))
        {
            _expandedInlineRuneId = string.Equals(_expandedInlineRuneId, runeId, StringComparison.OrdinalIgnoreCase) ? null : runeId;
            if (_activeTab == "Modules")
            {
                RebuildModulesTab();
            }
            else
            {
                JumpToTab("Modules");
            }

            return;
        }

        _openDrawerRuneId = runeId;
        RuneDescriptor desc = _vm.GetDescriptor(runeId);
        DrawerTitleText.Text = desc.DisplayName;
        DrawerSubtitleText.Text = $"{desc.Category} · {desc.Id}";
        DrawerContentPanel.Children.Clear();
        PopulateRuneSettingsPanel(DrawerContentPanel, runeId);

        DrawerBackdrop.Visibility = Visibility.Visible;
        InspectorDrawer.Visibility = Visibility.Visible;
        DoubleAnimation slide = new(0, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        DrawerSlideTransform.BeginAnimation(TranslateTransform.XProperty, slide);
    }

    private void CloseDrawer()
    {
        _openDrawerRuneId = null;
        if (InspectorDrawer.Visibility != Visibility.Visible)
        {
            return;
        }

        DoubleAnimation slide = new(360, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn },
        };
        slide.Completed += (_, _) =>
        {
            if (_openDrawerRuneId is null)
            {
                InspectorDrawer.Visibility = Visibility.Collapsed;
                DrawerBackdrop.Visibility = Visibility.Collapsed;
            }
        };
        DrawerSlideTransform.BeginAnimation(TranslateTransform.XProperty, slide);
    }

    private void OnCloseDrawerClick(object sender, RoutedEventArgs e) => CloseDrawer();

    private void OnDrawerBackdropMouseDown(object sender, MouseButtonEventArgs e) => CloseDrawer();

    // ------------------------------------------------------------------
    // Interactive Global Hotkey Recording
    // ------------------------------------------------------------------
    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (_recordingHotkeyModuleId is not null)
            {
                _recordingHotkeyModuleId = null;
                ShowToast("Cancelled shortcut recording.", false);
                RebuildActiveTab();
                if (_openDrawerRuneId is not null)
                {
                    DrawerContentPanel.Children.Clear();
                    PopulateRuneSettingsPanel(DrawerContentPanel, _openDrawerRuneId);
                }

                e.Handled = true;
                return;
            }

            if (ReviewPopup.IsOpen)
            {
                ReviewPopup.IsOpen = false;
                e.Handled = true;
                return;
            }

            if (_openDrawerRuneId is not null)
            {
                CloseDrawer();
                e.Handled = true;
            }

            return;
        }

        if (_recordingHotkeyModuleId is null)
        {
            return;
        }

        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
        {
            return;
        }

        ModifierKeys mods = Keyboard.Modifiers;
        List<string> parts = [];
        if (mods.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (mods.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (mods.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (mods.HasFlag(ModifierKeys.Windows)) parts.Add("Win");

        string keyName = key switch
        {
            Key.Space => "Space",
            Key.Tab => "Tab",
            Key.Enter => "Enter",
            >= Key.D0 and <= Key.D9 => ((char)('0' + (key - Key.D0))).ToString(),
            >= Key.A and <= Key.Z => key.ToString(),
            >= Key.F1 and <= Key.F12 => key.ToString(),
            _ => string.Empty,
        };

        if (parts.Count == 0 || keyName.Length == 0)
        {
            e.Handled = true;
            return;
        }

        parts.Add(keyName);
        string gesture = string.Join("+", parts);
        string targetId = _recordingHotkeyModuleId;
        _recordingHotkeyModuleId = null;

        _vm.SetHotkey(targetId, gesture);
        ShowToast($"Staged shortcut {gesture} for {_vm.GetDescriptor(targetId).DisplayName}.", false);
        e.Handled = true;

        if (_openDrawerRuneId is not null)
        {
            DrawerContentPanel.Children.Clear();
            PopulateRuneSettingsPanel(DrawerContentPanel, _openDrawerRuneId);
        }

        RebuildActiveTab();
    }

    // ------------------------------------------------------------------
    // ViewModel Event Handlers
    // ------------------------------------------------------------------
    private void OnDraftChanged()
    {
        if (_isClosing)
        {
            return;
        }

        UpdateStagingChrome();
        RebuildLivePreview();
    }

    private void OnPreferencesChanged(CustomizerPreferences prefs)
    {
        if (_isClosing)
        {
            return;
        }

        ApplyCustomizerTheme(prefs.CustomizerTheme, _vm.Draft);
        RebuildActiveTab();
    }

    private void OnStatusChanged(string message, bool isError)
    {
        if (!_isClosing)
        {
            ShowToast(message, isError);
        }
    }

    private void OnExternalConfigSynced(RunicConfig updated)
    {
        if (!_isClosing)
        {
            ApplyCustomizerTheme(_vm.Preferences.CustomizerTheme, updated);
            RefreshAll();
        }
    }

    private void OnThemeUpdated(ThemeTokens tokens)
    {
        _ = tokens;
        if (!_isClosing && string.Equals(_vm.Preferences.CustomizerTheme, "Follow Bar Theme", StringComparison.OrdinalIgnoreCase))
        {
            ApplyCustomizerTheme(_vm.Preferences.CustomizerTheme, _vm.Draft);
        }
    }

    private void OnPluginsUpdated()
    {
        if (!_isClosing && _activeTab is "Modules" or "Layout" or "Overview")
        {
            RebuildActiveTab();
        }
    }

    private void OnHotkeyConflictsUpdated()
    {
        if (!_isClosing && _activeTab == "Advanced")
        {
            RebuildAdvancedTab();
        }
    }

    // ------------------------------------------------------------------
    // Reusable Tactile WPF Control Builders
    // ------------------------------------------------------------------
    private StackPanel BuildPageHeader(string title, string subtitle)
    {
        StackPanel sp = new() { Margin = new Thickness(0, 0, 0, 18) };
        sp.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 22,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
        });
        sp.Children.Add(new TextBlock
        {
            Text = subtitle,
            FontSize = 12.5,
            Foreground = (Brush)FindResource("TextSecondaryBrush"),
            Margin = new Thickness(0, 4, 0, 0),
        });
        return sp;
    }

    private Border BuildCard(out StackPanel content, double marginBottom = 14)
    {
        content = new StackPanel();
        return new Border
        {
            Style = (Style)FindResource("CardBorderStyle"),
            Margin = new Thickness(0, 0, 0, marginBottom),
            Child = content,
        };
    }

    private TextBlock BuildCardHeading(string text, string? subtitle = null)
    {
        _ = subtitle;
        return new TextBlock
        {
            Text = text,
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
            Margin = new Thickness(0, 0, 0, 10),
        };
    }

    private static Grid BuildTwoColGrid(FrameworkElement left, FrameworkElement right, double gap = 14)
    {
        Grid g = new() { Margin = new Thickness(0, 0, 0, gap) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(gap) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(left, 0);
        Grid.SetColumn(right, 2);
        g.Children.Add(left);
        g.Children.Add(right);
        return g;
    }

    private DockPanel BuildToggleRow(string label, string? description, bool isChecked, Action<bool> onChanged)
    {
        DockPanel dp = new() { Margin = new Thickness(0, 4, 0, 8) };
        CheckBox toggle = new()
        {
            Style = (Style)FindResource("PillToggleStyle"),
            IsChecked = isChecked,
        };
        toggle.Checked += (_, _) => onChanged(true);
        toggle.Unchecked += (_, _) => onChanged(false);
        DockPanel.SetDock(toggle, Dock.Right);
        dp.Children.Add(toggle);

        StackPanel labels = new() { Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
        labels.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 12.5,
            FontWeight = FontWeights.Medium,
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
        });
        if (!string.IsNullOrWhiteSpace(description))
        {
            labels.Children.Add(new TextBlock
            {
                Text = description,
                FontSize = 11,
                Foreground = (Brush)FindResource("TextMutedBrush"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 1, 0, 0),
            });
        }

        dp.Children.Add(labels);
        return dp;
    }

    private StackPanel BuildSliderRow(
        string label,
        double value,
        double min,
        double max,
        double step,
        string unit,
        bool isInt,
        Action<double> onChanged)
    {
        StackPanel sp = new() { Margin = new Thickness(0, 4, 0, 10) };
        DockPanel header = new() { Margin = new Thickness(0, 0, 0, 2) };
        TextBlock readout = new()
        {
            Text = FormatSliderValue(value, unit, isInt),
            FontSize = 11.5,
            FontFamily = new FontFamily("Consolas, Segoe UI Variable Text"),
            Foreground = (Brush)FindResource("AccentBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        DockPanel.SetDock(readout, Dock.Right);
        header.Children.Add(readout);
        header.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 12,
            FontWeight = FontWeights.Medium,
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
        });
        sp.Children.Add(header);

        Slider slider = new()
        {
            Style = (Style)FindResource("CapsuleSliderStyle"),
            Minimum = min,
            Maximum = max,
            SmallChange = step,
            LargeChange = Math.Max(step, (max - min) / 10.0),
            TickFrequency = step,
            IsSnapToTickEnabled = step >= 1,
            Value = Math.Clamp(value, min, max),
        };
        slider.ValueChanged += (_, args) =>
        {
            double v = isInt ? Math.Round(args.NewValue) : args.NewValue;
            readout.Text = FormatSliderValue(v, unit, isInt);
            onChanged(v);
        };
        sp.Children.Add(slider);
        return sp;
    }

    private StackPanel BuildSegmentedRow(
        string label,
        (string Display, string Value)[] options,
        string selectedValue,
        Action<string> onChanged)
    {
        StackPanel sp = new() { Margin = new Thickness(0, 4, 0, 10) };
        if (!string.IsNullOrWhiteSpace(label))
        {
            sp.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 12,
                FontWeight = FontWeights.Medium,
                Foreground = (Brush)FindResource("TextPrimaryBrush"),
                Margin = new Thickness(0, 0, 0, 6),
            });
        }

        Border track = new()
        {
            Background = (Brush)FindResource("InputBgBrush"),
            BorderBrush = (Brush)FindResource("BorderBrushSubtle"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(3),
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        StackPanel row = new() { Orientation = Orientation.Horizontal };
        string groupName = $"seg_{Guid.NewGuid():N}";
        for (int i = 0; i < options.Length; i++)
        {
            (string display, string val) = options[i];
            RadioButton rb = new()
            {
                Style = (Style)FindResource("SegTabButtonStyle"),
                GroupName = groupName,
                Content = display,
                IsChecked = string.Equals(val, selectedValue, StringComparison.OrdinalIgnoreCase),
            };
            rb.Checked += (_, _) => onChanged(val);
            row.Children.Add(rb);
        }

        track.Child = row;
        sp.Children.Add(track);
        return sp;
    }

    private DockPanel BuildColorRow(string label, string hex, Action<string> onValidHex)
    {
        DockPanel dp = new() { Margin = new Thickness(0, 4, 0, 8) };
        StackPanel right = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        Border swatch = new()
        {
            Width = 22,
            Height = 22,
            CornerRadius = new CornerRadius(6),
            BorderBrush = (Brush)FindResource("BorderBrushStrong"),
            BorderThickness = new Thickness(1),
            Background = CreateFrozenBrush(ParseColorOr(hex, Colors.Gray)),
            Margin = new Thickness(0, 0, 8, 0),
        };
        TextBox box = new()
        {
            Style = (Style)FindResource("DarkTextBoxStyle"),
            Width = 94,
            Text = hex,
            FontFamily = new FontFamily("Consolas"),
        };
        box.TextChanged += (_, _) =>
        {
            string candidate = box.Text.Trim();
            if (CustomizerViewModel.IsValidHex(candidate))
            {
                swatch.Background = CreateFrozenBrush(ParseColorOr(candidate, Colors.Gray));
                onValidHex(candidate);
            }
        };
        right.Children.Add(swatch);
        right.Children.Add(box);
        DockPanel.SetDock(right, Dock.Right);
        dp.Children.Add(right);

        dp.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 12,
            FontWeight = FontWeights.Medium,
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        });
        return dp;
    }

    private Border BuildHotkeyRow(string moduleId, string label, string action, string gesture, string? conflictReason)
    {
        Border row = new()
        {
            CornerRadius = new CornerRadius(9),
            Background = new SolidColorBrush(Color.FromArgb(0x0E, 0xFF, 0xFF, 0xFF)),
            BorderBrush = conflictReason is null ? (Brush)FindResource("BorderBrushSubtle") : (Brush)FindResource("DangerBrush"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 8, 12, 8),
            Margin = new Thickness(0, 0, 0, 6),
        };

        DockPanel dp = new();
        StackPanel actions = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        bool isRecording = string.Equals(_recordingHotkeyModuleId, moduleId, StringComparison.OrdinalIgnoreCase);

        Button recordBtn = new()
        {
            Style = isRecording ? (Style)FindResource("PrimaryButtonStyle") : (Style)FindResource("GhostButtonStyle"),
            Content = isRecording ? "Press keys..." : (string.IsNullOrWhiteSpace(gesture) ? "Record" : gesture),
            FontFamily = isRecording ? FontFamily : new FontFamily("Consolas, Segoe UI Variable Text"),
            Padding = new Thickness(10, 4, 10, 4),
            FontSize = 11.5,
        };
        recordBtn.Click += (_, _) =>
        {
            _recordingHotkeyModuleId = isRecording ? null : moduleId;
            if (_openDrawerRuneId is not null)
            {
                DrawerContentPanel.Children.Clear();
                PopulateRuneSettingsPanel(DrawerContentPanel, _openDrawerRuneId);
            }

            RebuildActiveTab();
        };
        actions.Children.Add(recordBtn);

        if (!string.IsNullOrWhiteSpace(gesture) && !isRecording)
        {
            Button clearBtn = new()
            {
                Style = (Style)FindResource("GhostButtonStyle"),
                Content = "×",
                Padding = new Thickness(7, 4, 7, 4),
                Margin = new Thickness(6, 0, 0, 0),
                ToolTip = "Clear shortcut",
            };
            clearBtn.Click += (_, _) =>
            {
                _vm.SetHotkey(moduleId, string.Empty);
                if (_openDrawerRuneId is not null)
                {
                    DrawerContentPanel.Children.Clear();
                    PopulateRuneSettingsPanel(DrawerContentPanel, _openDrawerRuneId);
                }

                RebuildActiveTab();
            };
            actions.Children.Add(clearBtn);
        }

        DockPanel.SetDock(actions, Dock.Right);
        dp.Children.Add(actions);

        StackPanel meta = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        meta.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
        });
        meta.Children.Add(new TextBlock
        {
            Text = conflictReason is null ? action : $"{action} · {conflictReason}",
            FontSize = 11,
            Foreground = conflictReason is null ? (Brush)FindResource("TextMutedBrush") : (Brush)FindResource("DangerBrush"),
        });
        dp.Children.Add(meta);
        row.Child = dp;
        return row;
    }

    private static Grid BuildReadOnlyRow(string label, string value, Brush labelBrush, Brush valueBrush)
    {
        Grid g = new() { Margin = new Thickness(0, 3, 0, 5) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        TextBlock l = new() { Text = label, FontSize = 12, Foreground = labelBrush };
        TextBlock v = new() { Text = value, FontSize = 12, FontWeight = FontWeights.Medium, Foreground = valueBrush, TextWrapping = TextWrapping.Wrap };
        Grid.SetColumn(l, 0);
        Grid.SetColumn(v, 1);
        g.Children.Add(l);
        g.Children.Add(v);
        return g;
    }

    private static string FormatSliderValue(double value, string unit, bool isInt) =>
        isInt
            ? string.Create(CultureInfo.InvariantCulture, $"{(int)Math.Round(value)}{unit}")
            : string.Create(CultureInfo.InvariantCulture, $"{value:0.#}{unit}");

    private static Color ParseColorOr(string? hex, Color fallback)
    {
        if (string.IsNullOrWhiteSpace(hex))
        {
            return fallback;
        }

        try
        {
            object converted = ColorConverter.ConvertFromString(hex.Trim());
            return converted is Color c ? c : fallback;
        }
        catch (FormatException)
        {
            return fallback;
        }
    }

    private static Color Blend(Color a, Color b, double amount)
    {
        double t = Math.Clamp(amount, 0, 1);
        return Color.FromRgb(
            (byte)Math.Round(a.R + ((b.R - a.R) * t)),
            (byte)Math.Round(a.G + ((b.G - a.G) * t)),
            (byte)Math.Round(a.B + ((b.B - a.B) * t)));
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        SolidColorBrush b = new(color);
        b.Freeze();
        return b;
    }

    private static SolidColorBrush CreateAlphaBrush(string hex, float opacity)
    {
        Color c = ParseColorOr(hex, Color.FromRgb(0x14, 0x16, 0x1B));
        byte alpha = (byte)Math.Clamp((int)Math.Round(opacity * 255f), 0, 255);
        return CreateFrozenBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
    }
}
