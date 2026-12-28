using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Shell;
using System.Windows.Threading;
using Runic.Config.Schema;
using Runic.Core.Models;
using Runic.Platform.Win32.Windowing;
using GradientStop = System.Windows.Media.GradientStop;

namespace Runic.App.Customizer;

public sealed partial class CustomizerWindow : Window
{
    private const string RuneDragFormat = "Runic.Customizer.RuneId";
    private const int WmGetMinMaxInfo = 0x0024;
    private const double LivePreviewOuterVerticalPadding = 20;

    private readonly CustomizerViewModel _vm;
    private readonly DispatcherTimer _toastTimer;
    private HwndSource? _hwndSource;
    private string _activeTab = "Overview";
    private string? _activePopoverRuneId;
    private string? _openDrawerRuneId;
    private string? _expandedInlineRuneId;
    private string? _recordingHotkeyModuleId;
    private string _moduleSearch = string.Empty;
    private string _moduleCategory = "All";
    private bool _showAllThemes;
    private bool _configInspectorOpen;
    private bool _isLightMode;
    private bool _isClosing;
    private string _lastAppliedCustomizerTheme = string.Empty;
    private string _lastAppliedSettingsView = string.Empty;
    private bool _livePreviewAnimating;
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

        LoadHighResHeaderIcon();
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

        _lastAppliedCustomizerTheme = _vm.Preferences.CustomizerTheme;
        _lastAppliedSettingsView = _vm.Preferences.ModuleSettingsView;
        ApplyCustomizerTheme(_vm.Preferences.CustomizerTheme, _vm.Draft);
        LivePreviewToggle.IsChecked = _vm.Preferences.LivePreviewExpanded;
        ApplyLivePreviewExpanded(_vm.Preferences.LivePreviewExpanded, animate: false);

        RefreshAll();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (PresentationSource.FromVisual(this) is HwndSource source)
        {
            _hwndSource = source;
            _hwndSource.AddHook(WndProcHook);
        }
    }

    // ------------------------------------------------------------------
    // Window Chrome & Lifecycle
    // ------------------------------------------------------------------
    private void LoadHighResHeaderIcon()
    {
        BitmapFrame? best = CustomizerIcons.LoadAppIconFrame(48);
        if (best is not null)
        {
            BrandHeaderImage.Source = best;
            RenderOptions.SetBitmapScalingMode(BrandHeaderImage, BitmapScalingMode.HighQuality);
            BrandHeaderImage.SnapsToDevicePixels = true;

            SidebarBrandImage.Source = best;
            RenderOptions.SetBitmapScalingMode(SidebarBrandImage, BitmapScalingMode.HighQuality);
            SidebarBrandImage.SnapsToDevicePixels = true;
        }
    }

    private void InitializeChromeIcons()
    {
        Brush primary = (Brush)FindResource("TextPrimaryBrush");
        Brush secondary = (Brush)FindResource("TextSecondaryBrush");

        WinMinButton.Content = CustomizerIcons.Create(CustomizerIcons.WinMin, 11, secondary, 1.6);
        UpdateMaxRestoreIcon();
        WinCloseButton.Content = CustomizerIcons.Create(CustomizerIcons.WinClose, 11, primary, 1.6);
    }

    private void UpdateMaxRestoreIcon()
    {
        bool maximized = WindowState == WindowState.Maximized;
        Brush secondary = (Brush)FindResource("TextSecondaryBrush");
        Geometry geo = maximized ? CustomizerIcons.WinRestore : CustomizerIcons.WinMax;
        WinMaxButton.Content = CustomizerIcons.Create(geo, 10.5, secondary, 1.5);
        WinMaxButton.ToolTip = maximized ? "Restore" : "Maximize";
        RootWindowBorder.BorderThickness = maximized ? new Thickness(0) : new Thickness(1);

        if (WindowChrome.GetWindowChrome(this) is WindowChrome chrome)
        {
            chrome.ResizeBorderThickness = maximized ? new Thickness(0) : new Thickness(6);
            chrome.CornerRadius = maximized ? new CornerRadius(0) : new CornerRadius(10);
        }
    }

    private void InitializeSidebarNavContent()
    {
        (RadioButton Btn, Geometry Icon, string Label)[] items =
        [
            (NavOverview, CustomizerIcons.Home, "Overview"),
            (NavLayout, CustomizerIcons.Layout, "Layout"),
            (NavModules, CustomizerIcons.Modules, "Modules"),
            (NavThemes, CustomizerIcons.Palette, "Themes"),
            (NavBehavior, CustomizerIcons.Behavior, "Behavior"),
            (NavMotion, CustomizerIcons.Motion, "Motion"),
            (NavAdvanced, CustomizerIcons.Advanced, "Advanced"),
        ];

        Brush iconBrush = (Brush)FindResource("TextSecondaryBrush");
        Brush activeAccent = (Brush)FindResource("AccentBrush");
        for (int i = 0; i < items.Length; i++)
        {
            (RadioButton btn, Geometry icon, string label) = items[i];
            StackPanel row = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            FrameworkElement iconEl = CustomizerIcons.Create(icon, 15, btn.IsChecked == true ? activeAccent : iconBrush, 1.7);
            iconEl.Margin = new Thickness(6, 0, 10, 0);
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
        if (_hwndSource is not null)
        {
            _hwndSource.RemoveHook(WndProcHook);
            _hwndSource = null;
        }

        ReviewPopup.IsOpen = false;
        LivePreviewContainer.BeginAnimation(HeightProperty, null);
        LivePreviewContainer.BeginAnimation(OpacityProperty, null);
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

        _ = Dispatcher.BeginInvoke(
            static () => GC.Collect(1, GCCollectionMode.Optimized, blocking: false),
            DispatcherPriority.ApplicationIdle);
    }

    // ------------------------------------------------------------------
    // Customizer Theme Engine (Stone Core | Light Parchment-Stone | Follow Bar Theme)
    // Zero purple / violet / lavender anywhere in Stone Core shell.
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
        Color borderTopLit;
        Color inputBorder;
        Color recessedShadow;
        Color textPrimary;
        Color textSecondary;
        Color textMuted;
        Color accent;
        Color accentHighlight;
        Color accentDeep;
        Color mossDeep;
        Color moss;
        Color mossGlow;
        Color danger;
        Color dangerSoft;
        Color dangerBorder;
        Color toggleTrackOff;
        Color toggleThumb;
        bool isLight;

        if (string.Equals(mode, "Light Parchment-Stone", StringComparison.OrdinalIgnoreCase))
        {
            isLight = true;
            appBg = Color.FromRgb(0xEC, 0xE8, 0xDF);
            chromeBg = Color.FromRgb(0xF4, 0xF1, 0xEA);
            sidebarBg = Color.FromRgb(0xE5, 0xE0, 0xD5);
            cardBg = Color.FromRgb(0xF8, 0xF5, 0xEF);
            cardHover = Color.FromRgb(0xE5, 0xE0, 0xD5);
            inputBg = Color.FromRgb(0xDC, 0xD6, 0xC8);
            borderSubtle = Color.FromArgb(0x2E, 0x3A, 0x41, 0x3C);
            borderStrong = Color.FromArgb(0x4D, 0x3A, 0x41, 0x3C);
            borderTopLit = Color.FromRgb(0xFF, 0xFD, 0xF7);
            inputBorder = Color.FromRgb(0x9E, 0x97, 0x88);
            recessedShadow = Color.FromArgb(0x24, 0x3A, 0x41, 0x3C);
            textPrimary = Color.FromRgb(0x1B, 0x1E, 0x1A);
            textSecondary = Color.FromRgb(0x43, 0x49, 0x41);
            textMuted = Color.FromRgb(0x58, 0x60, 0x58);
            accent = Color.FromRgb(0xB4, 0x53, 0x09);
            accentHighlight = Color.FromRgb(0xD9, 0x77, 0x06);
            accentDeep = Color.FromRgb(0x92, 0x40, 0x0E);
            mossDeep = Color.FromRgb(0x14, 0x53, 0x2D);
            moss = Color.FromRgb(0x15, 0x80, 0x3D);
            mossGlow = Color.FromRgb(0x15, 0x80, 0x3D);
            danger = Color.FromRgb(0xB9, 0x1C, 0x1C);
            dangerSoft = Color.FromArgb(0x1C, 0xB9, 0x1C, 0x1C);
            dangerBorder = Color.FromArgb(0x5C, 0xB9, 0x1C, 0x1C);
            toggleTrackOff = Color.FromRgb(0xCF, 0xC8, 0xB8);
            toggleThumb = Color.FromRgb(0xFF, 0xFD, 0xF8);
        }
        else if (string.Equals(mode, "Follow Bar Theme", StringComparison.OrdinalIgnoreCase))
        {
            Color baseTint = ParseColorOr(draft.Appearance.SurfaceTintHex, Color.FromRgb(0x1A, 0x1D, 0x1B));
            double lum = (0.299 * baseTint.R) + (0.587 * baseTint.G) + (0.114 * baseTint.B);
            isLight = lum > 150;
            appBg = isLight ? Blend(baseTint, Color.FromRgb(0xEC, 0xE8, 0xDF), 0.25) : Blend(baseTint, Color.FromRgb(0x0F, 0x11, 0x10), 0.35);
            chromeBg = isLight ? Blend(baseTint, Color.FromRgb(0xF4, 0xF1, 0xEA), 0.30) : Blend(baseTint, Colors.White, 0.03);
            sidebarBg = isLight ? Blend(baseTint, Color.FromRgb(0xE5, 0xE0, 0xD5), 0.20) : Blend(baseTint, Colors.Black, 0.16);
            cardBg = isLight ? Color.FromRgb(0xF8, 0xF5, 0xEF) : Blend(baseTint, Colors.White, 0.06);
            cardHover = isLight ? Color.FromRgb(0xE5, 0xE0, 0xD5) : Blend(baseTint, Colors.White, 0.11);
            inputBg = isLight ? Color.FromRgb(0xDC, 0xD6, 0xC8) : Blend(baseTint, Colors.Black, 0.28);
            borderSubtle = isLight ? Color.FromArgb(0x2E, 0x3A, 0x41, 0x3C) : Color.FromRgb(0x2F, 0x35, 0x31);
            borderStrong = isLight ? Color.FromArgb(0x4D, 0x3A, 0x41, 0x3C) : Color.FromRgb(0x3A, 0x41, 0x3C);
            borderTopLit = isLight ? Color.FromRgb(0xFF, 0xFD, 0xF7) : Color.FromRgb(0x4A, 0x52, 0x4C);
            inputBorder = isLight ? Color.FromRgb(0x9E, 0x97, 0x88) : Color.FromRgb(0x4E, 0x56, 0x50);
            recessedShadow = isLight ? Color.FromArgb(0x24, 0x3A, 0x41, 0x3C) : Color.FromRgb(0x08, 0x0A, 0x09);
            textPrimary = isLight ? Color.FromRgb(0x1B, 0x1E, 0x1A) : Color.FromRgb(0xF1, 0xF3, 0xF0);
            textSecondary = isLight ? Color.FromRgb(0x43, 0x49, 0x41) : Color.FromRgb(0xA3, 0xAA, 0xA2);
            textMuted = isLight ? Color.FromRgb(0x58, 0x60, 0x58) : Color.FromRgb(0x8C, 0x95, 0x8E);
            accent = ParseColorOr(draft.Appearance.AccentHex, isLight ? Color.FromRgb(0xB4, 0x53, 0x09) : Color.FromRgb(0xF5, 0x9E, 0x0B));
            // Keep Follow Bar Theme gradient stops harmonious in the active accent hue (avoids muddy rose/purple blends).
            accentHighlight = Blend(accent, Colors.White, isLight ? 0.18 : 0.30);
            accentDeep = Blend(accent, Colors.Black, isLight ? 0.24 : 0.28);
            mossDeep = isLight ? Color.FromRgb(0x14, 0x53, 0x2D) : Color.FromRgb(0x4D, 0x7C, 0x0F);
            moss = isLight ? Color.FromRgb(0x15, 0x80, 0x3D) : Color.FromRgb(0x65, 0xA3, 0x0D);
            mossGlow = isLight ? Color.FromRgb(0x15, 0x80, 0x3D) : Color.FromRgb(0x84, 0xCC, 0x16);
            danger = isLight ? Color.FromRgb(0xB9, 0x1C, 0x1C) : Color.FromRgb(0xF8, 0x71, 0x71);
            dangerSoft = isLight ? Color.FromArgb(0x1C, 0xB9, 0x1C, 0x1C) : Color.FromArgb(0x26, 0xB9, 0x1C, 0x1C);
            dangerBorder = isLight ? Color.FromArgb(0x5C, 0xB9, 0x1C, 0x1C) : Color.FromArgb(0x66, 0xDC, 0x26, 0x26);
            toggleTrackOff = isLight ? Color.FromRgb(0xCF, 0xC8, 0xB8) : inputBg;
            toggleThumb = isLight ? Color.FromRgb(0xFF, 0xFD, 0xF8) : Color.FromRgb(0xE5, 0xE7, 0xE3);
        }
        else // Stone Core (Dark Stone default)
        {
            isLight = false;
            appBg = Color.FromRgb(0x0F, 0x11, 0x10);
            chromeBg = Color.FromRgb(0x14, 0x17, 0x15);
            sidebarBg = Color.FromRgb(0x12, 0x15, 0x13);
            cardBg = Color.FromRgb(0x1A, 0x1D, 0x1B);
            cardHover = Color.FromRgb(0x25, 0x2A, 0x27);
            inputBg = Color.FromRgb(0x0F, 0x11, 0x10);
            borderSubtle = Color.FromRgb(0x2F, 0x35, 0x31);
            borderStrong = Color.FromRgb(0x3A, 0x41, 0x3C);
            borderTopLit = Color.FromRgb(0x4A, 0x52, 0x4C);
            inputBorder = Color.FromRgb(0x4E, 0x56, 0x50);
            recessedShadow = Color.FromRgb(0x08, 0x0A, 0x09);
            textPrimary = Color.FromRgb(0xF1, 0xF3, 0xF0);
            textSecondary = Color.FromRgb(0xA3, 0xAA, 0xA2);
            textMuted = Color.FromRgb(0x8C, 0x95, 0x8E);
            accent = Color.FromRgb(0xF5, 0x9E, 0x0B);
            accentHighlight = Color.FromRgb(0xFD, 0xE0, 0x47);
            accentDeep = Color.FromRgb(0xEA, 0x58, 0x0C);
            mossDeep = Color.FromRgb(0x4D, 0x7C, 0x0F);
            moss = Color.FromRgb(0x65, 0xA3, 0x0D);
            mossGlow = Color.FromRgb(0x84, 0xCC, 0x16);
            danger = Color.FromRgb(0xF8, 0x71, 0x71);
            dangerSoft = Color.FromArgb(0x26, 0xB9, 0x1C, 0x1C);
            dangerBorder = Color.FromArgb(0x66, 0xDC, 0x26, 0x26);
            toggleTrackOff = Color.FromRgb(0x0F, 0x11, 0x10);
            toggleThumb = Color.FromRgb(0xE5, 0xE7, 0xE3);
        }

        _isLightMode = isLight;
        bool isFollowBar = string.Equals(mode, "Follow Bar Theme", StringComparison.OrdinalIgnoreCase);
        Color gradStart = isFollowBar ? accentHighlight : Color.FromRgb(0xFD, 0xE0, 0x47);
        Color gradMid = isFollowBar ? accent : Color.FromRgb(0xF5, 0x9E, 0x0B);
        Color gradEnd = isFollowBar ? accentDeep : Color.FromRgb(0xEA, 0x58, 0x0C);
        double ctaLum = (0.299 * gradMid.R) + (0.587 * gradMid.G) + (0.114 * gradMid.B);
        Color accentText = ctaLum > 130 ? Color.FromRgb(0x14, 0x12, 0x0C) : Color.FromRgb(0xF8, 0xF5, 0xEF);

        SetBrush("AppBgBrush", appBg);
        SetBrush("ChromeBgBrush", chromeBg);
        SetBrush("SidebarBgBrush", sidebarBg);
        SetBrush("CardBgBrush", cardBg);
        SetBrush("CardHoverBgBrush", cardHover);
        SetBrush("InputBgBrush", inputBg);
        SetBrush("BorderBrushSubtle", borderSubtle);
        SetBrush("BorderBrushStrong", borderStrong);
        SetBrush("BorderTopLitBrush", borderTopLit);
        SetBrush("InputBorderBrush", inputBorder);
        SetBrush("RecessedShadowBrush", recessedShadow);
        SetBrush("TextPrimaryBrush", textPrimary);
        SetBrush("TextSecondaryBrush", textSecondary);
        SetBrush("TextMutedBrush", textMuted);
        SetBrush("AccentBrush", accent);
        SetBrush("AccentHighlightBrush", accentHighlight);
        SetBrush("AccentDeepBrush", accentDeep);
        SetBrush("AccentSoftBrush", Color.FromArgb(isLight ? (byte)0x1E : (byte)0x24, accent.R, accent.G, accent.B));
        SetBrush("AccentBorderBrush", Color.FromArgb(0x66, accent.R, accent.G, accent.B));
        SetBrush("AccentTextBrush", accentText);
        SetBrush("MossDeepBrush", mossDeep);
        SetBrush("MossBrush", moss);
        SetBrush("MossGlowBrush", mossGlow);
        SetBrush("MossSoftBrush", Color.FromArgb(isLight ? (byte)0x1C : (byte)0x24, moss.R, moss.G, moss.B));
        SetBrush("SuccessBrush", mossGlow);
        SetBrush("WarningBrush", isLight ? Color.FromRgb(0xB4, 0x53, 0x09) : Color.FromRgb(0xFD, 0xE0, 0x47));
        SetBrush("DangerBrush", danger);
        SetBrush("DangerSoftBrush", dangerSoft);
        SetBrush("DangerBorderBrush", dangerBorder);
        SetBrush("ToggleTrackOffBrush", toggleTrackOff);
        SetBrush("ToggleThumbBrush", toggleThumb);

        LinearGradientBrush emberGrad = new()
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 1),
        };
        emberGrad.GradientStops.Add(new GradientStop(gradStart, 0.0));
        emberGrad.GradientStops.Add(new GradientStop(gradMid, 0.5));
        emberGrad.GradientStops.Add(new GradientStop(gradEnd, 1.0));
        emberGrad.Freeze();
        Resources["EmberGradientBrush"] = emberGrad;

        LinearGradientBrush emberTrackGrad = new()
        {
            StartPoint = new Point(0, 0.5),
            EndPoint = new Point(1, 0.5),
        };
        emberTrackGrad.GradientStops.Add(new GradientStop(gradEnd, 0.0));
        emberTrackGrad.GradientStops.Add(new GradientStop(gradMid, 0.55));
        emberTrackGrad.GradientStops.Add(new GradientStop(gradStart, 1.0));
        emberTrackGrad.Freeze();
        Resources["EmberTrackGradientBrush"] = emberTrackGrad;

        LinearGradientBrush mossGrad = new()
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 1),
        };
        mossGrad.GradientStops.Add(new GradientStop(mossDeep, 0.0));
        mossGrad.GradientStops.Add(new GradientStop(moss, 1.0));
        mossGrad.Freeze();
        Resources["MossGradientBrush"] = mossGrad;

        LinearGradientBrush bevelBorder = new()
        {
            StartPoint = new Point(0.5, 0),
            EndPoint = new Point(0.5, 1),
        };
        bevelBorder.GradientStops.Add(new GradientStop(borderTopLit, 0.0));
        bevelBorder.GradientStops.Add(new GradientStop(borderStrong, 0.35));
        bevelBorder.GradientStops.Add(new GradientStop(borderSubtle, 0.86));
        bevelBorder.GradientStops.Add(new GradientStop(recessedShadow, 1.0));
        bevelBorder.Freeze();
        Resources["StoneBevelBorderBrush"] = bevelBorder;

        LinearGradientBrush backdrop = new()
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 1),
        };
        if (isLight)
        {
            backdrop.GradientStops.Add(new GradientStop(Color.FromRgb(0xE6, 0xE1, 0xD4), 0));
            backdrop.GradientStops.Add(new GradientStop(Color.FromRgb(0xD8, 0xD2, 0xC2), 0.52));
            backdrop.GradientStops.Add(new GradientStop(Color.FromRgb(0xE0, 0xDA, 0xCA), 1));
        }
        else
        {
            backdrop.GradientStops.Add(new GradientStop(Color.FromRgb(0x16, 0x1A, 0x17), 0));
            backdrop.GradientStops.Add(new GradientStop(Color.FromRgb(0x0D, 0x10, 0x0E), 0.52));
            backdrop.GradientStops.Add(new GradientStop(Color.FromRgb(0x1A, 0x1C, 0x18), 1));
        }

        backdrop.Freeze();
        PreviewDesktopCanvas.Background = backdrop;

        SidebarThemeLabel.Text = mode switch
        {
            "Light Parchment-Stone" => "Parchment Stone",
            "Follow Bar Theme" => "Follow Bar Theme",
            _ => "Stone Core UI",
        };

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
    // Collapsible In-Window Live Mock Runic Bar Strip (all 7 tabs)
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

    private void OnLivePreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (PreviewScrollViewer.ScrollableWidth <= 0)
        {
            return;
        }

        double step = e.Delta * 0.75;
        double target = Math.Clamp(PreviewScrollViewer.HorizontalOffset - step, 0, PreviewScrollViewer.ScrollableWidth);
        PreviewScrollViewer.ScrollToHorizontalOffset(target);
        e.Handled = true;
    }

    private double ComputeLivePreviewCanvasHeight(RunicConfig d)
    {
        BarShapeMode shape = CustomizerViewModel.GetEffectiveShapeMode(d);
        double barH = Math.Clamp(d.General.BarHeightDip, 24, 52);
        double topOff = shape is BarShapeMode.TopNotch or BarShapeMode.DockedBar ? 0 : Math.Clamp(d.General.TopOffsetDip, 0, 20);
        double extraPopover = _activePopoverRuneId is not null ? 36 : 0;
        double barArea = barH + topOff + 38 + extraPopover;
        const double metaRowAndBorder = 26;
        return Math.Max(118, barArea + metaRowAndBorder);
    }

    private void ApplyLivePreviewExpanded(bool expanded, bool animate)
    {
        double canvasH = ComputeLivePreviewCanvasHeight(_vm.Draft);
        double targetHeight = expanded ? canvasH + LivePreviewOuterVerticalPadding : 0;
        double targetOpacity = expanded ? 1.0 : 0.0;

        if (!animate)
        {
            _livePreviewAnimating = false;
            LivePreviewContainer.BeginAnimation(HeightProperty, null);
            LivePreviewContainer.BeginAnimation(OpacityProperty, null);
            LivePreviewContainer.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
            LivePreviewContainer.Height = targetHeight;
            LivePreviewContainer.Opacity = targetOpacity;
            return;
        }

        if (expanded)
        {
            LivePreviewContainer.Visibility = Visibility.Visible;
        }

        _livePreviewAnimating = true;
        DoubleAnimation heightAnim = new(targetHeight, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        DoubleAnimation opacityAnim = new(targetOpacity, TimeSpan.FromMilliseconds(180));

        if (expanded)
        {
            heightAnim.Completed += (_, _) =>
            {
                _livePreviewAnimating = false;
                if (LivePreviewToggle.IsChecked == true && !_isClosing)
                {
                    double settledHeight = ComputeLivePreviewCanvasHeight(_vm.Draft) + LivePreviewOuterVerticalPadding;
                    LivePreviewContainer.BeginAnimation(HeightProperty, null);
                    LivePreviewContainer.BeginAnimation(OpacityProperty, null);
                    LivePreviewContainer.Opacity = 1.0;
                    LivePreviewContainer.Height = settledHeight;
                }
            };
        }
        else
        {
            heightAnim.Completed += (_, _) =>
            {
                _livePreviewAnimating = false;
                if (LivePreviewToggle.IsChecked != true && !_isClosing)
                {
                    LivePreviewContainer.Visibility = Visibility.Collapsed;
                    LivePreviewContainer.BeginAnimation(HeightProperty, null);
                    LivePreviewContainer.BeginAnimation(OpacityProperty, null);
                    LivePreviewContainer.Opacity = 0.0;
                    LivePreviewContainer.Height = 0;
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
        double barH = Math.Clamp(d.General.BarHeightDip, 24, 52);
        double topOff = shape is BarShapeMode.TopNotch or BarShapeMode.DockedBar ? 0 : Math.Clamp(d.General.TopOffsetDip, 0, 20);
        double hPad = Math.Clamp(d.General.HorizontalPaddingDip, 6, 30);
        double itemGap = Math.Clamp(d.General.ItemGapDip, 0, 20);
        double radius = shape == BarShapeMode.DockedBar ? 0 : Math.Clamp(d.Appearance.PillCornerRadiusDip, 0, barH * 0.5);
        double islandGap = Math.Clamp(d.General.IslandGapDip, 4, 24);
        bool showSeps = d.General.ShowZoneSeparators && shape != BarShapeMode.SegmentedIslands;

        Brush barBg = BuildPreviewSurfaceBrush(d.Appearance);
        Brush barBorder = CreateAlphaBrush(d.Appearance.BorderColorHex, d.Appearance.BorderOpacity);
        Brush textPrimary = CreateFrozenBrush(ParseColorOr(d.Appearance.TextPrimaryHex, Color.FromRgb(0xF1, 0xF3, 0xF0)));
        Brush textSecondary = CreateFrozenBrush(ParseColorOr(d.Appearance.TextSecondaryHex, Color.FromRgb(0xA3, 0xAA, 0xA2)));
        Brush accent = CreateFrozenBrush(ParseColorOr(d.Appearance.AccentHex, Color.FromRgb(0xF5, 0x9E, 0x0B)));
        Brush sepBrush = CreateAlphaBrush(d.Appearance.BorderColorHex, Math.Max(0.28f, d.Appearance.BorderOpacity));

        double canvasH = ComputeLivePreviewCanvasHeight(d);
        PreviewDesktopCanvas.Height = canvasH;
        if (LivePreviewToggle.IsChecked == true && LivePreviewContainer.Visibility == Visibility.Visible && !_livePreviewAnimating)
        {
            LivePreviewContainer.Height = canvasH + LivePreviewOuterVerticalPadding;
        }

        bool stretchHost = shape is BarShapeMode.DockedBar or BarShapeMode.SegmentedIslands;
        PreviewBarHost.HorizontalAlignment = stretchHost ? HorizontalAlignment.Stretch : HorizontalAlignment.Center;

        Grid host = new()
        {
            Margin = new Thickness(shape == BarShapeMode.DockedBar ? 0 : 12, topOff, shape == BarShapeMode.DockedBar ? 0 : 12, 0),
            HorizontalAlignment = stretchHost ? HorizontalAlignment.Stretch : HorizontalAlignment.Center,
        };

        if (shape == BarShapeMode.SegmentedIslands)
        {
            host.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            host.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Auto) });
            host.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            Border leftIsl = BuildPreviewIsland(d.Layout.Left, barH, hPad, radius, barBg, barBorder, textPrimary, textSecondary, accent, d.Typography, itemGap);
            leftIsl.HorizontalAlignment = HorizontalAlignment.Left;
            Grid.SetColumn(leftIsl, 0);
            host.Children.Add(leftIsl);

            Border centerIsl = BuildPreviewIsland(d.Layout.Center, barH, hPad, radius, barBg, barBorder, textPrimary, textSecondary, accent, d.Typography, itemGap);
            centerIsl.HorizontalAlignment = HorizontalAlignment.Center;
            centerIsl.Margin = new Thickness(islandGap, 0, islandGap, 0);
            Grid.SetColumn(centerIsl, 1);
            host.Children.Add(centerIsl);

            Border rightIsl = BuildPreviewIsland(d.Layout.Right, barH, hPad, radius, barBg, barBorder, textPrimary, textSecondary, accent, d.Typography, itemGap);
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
            bar.Child = BuildThreeZonePreviewStrip(d.Layout, textPrimary, textSecondary, accent, sepBrush, d.Typography, itemGap, showSeps, stretch: true);
            host.Children.Add(bar);
        }
        else
        {
            CornerRadius cr = shape == BarShapeMode.TopNotch
                ? new CornerRadius(0, 0, radius, radius)
                : new CornerRadius(radius);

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
                Child = BuildThreeZonePreviewStrip(d.Layout, textPrimary, textSecondary, accent, sepBrush, d.Typography, itemGap, showSeps, stretch: false),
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

        if (_activePopoverRuneId is not null)
        {
            RuneDescriptor desc = _vm.GetDescriptor(_activePopoverRuneId);
            Border pop = new()
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, topOff + barH + 8, 0, 0),
                CornerRadius = new CornerRadius(9),
                Background = BuildPreviewSurfaceBrush(d.Appearance with { SurfaceOpacity = Math.Max(0.90f, d.Appearance.SurfaceOpacity) }),
                BorderBrush = barBorder,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 5, 12, 5),
                Child = new TextBlock
                {
                    Text = $"{desc.DisplayName} preview popover · click again to dismiss",
                    FontSize = 11,
                    Foreground = textPrimary,
                },
            };
            PreviewBarHost.Children.Add(pop);
        }

        string gradTag = d.Appearance.SurfaceGradient.Enabled ? "Gradient" : "Solid";
        PreviewMetaLabel.Text = string.Create(
            CultureInfo.InvariantCulture,
            $"{CustomizerViewModel.GetShapeDisplayName(shape)} · {d.Appearance.ThemePresetId} · {gradTag} · {(int)Math.Round(d.Appearance.SurfaceOpacity * 100)}% · gap {d.General.ItemGapDip:0}dp");
    }

    private FrameworkElement BuildThreeZonePreviewStrip(
        LayoutConfig layout,
        Brush textPrimary,
        Brush textSecondary,
        Brush accent,
        Brush sepBrush,
        TypographyConfig typ,
        double itemGap,
        bool showSeps,
        bool stretch)
    {
        if (stretch)
        {
            Grid g = new();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Auto) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            StackPanel lp = BuildPreviewRuneStrip(layout.Left, textPrimary, textSecondary, accent, typ, itemGap);
            lp.HorizontalAlignment = HorizontalAlignment.Left;
            StackPanel cp = BuildPreviewRuneStrip(layout.Center, textPrimary, textSecondary, accent, typ, itemGap);
            cp.HorizontalAlignment = HorizontalAlignment.Center;
            StackPanel rp = BuildPreviewRuneStrip(layout.Right, textPrimary, textSecondary, accent, typ, itemGap);
            rp.HorizontalAlignment = HorizontalAlignment.Right;

            Grid.SetColumn(lp, 0);
            g.Children.Add(lp);
            if (showSeps)
            {
                Border s1 = BuildZoneSep(sepBrush);
                Grid.SetColumn(s1, 1);
                g.Children.Add(s1);
            }

            Grid.SetColumn(cp, 2);
            g.Children.Add(cp);
            if (showSeps)
            {
                Border s2 = BuildZoneSep(sepBrush);
                Grid.SetColumn(s2, 3);
                g.Children.Add(s2);
            }

            Grid.SetColumn(rp, 4);
            g.Children.Add(rp);
            return g;
        }

        StackPanel sp = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (layout.Left.Count > 0)
        {
            sp.Children.Add(BuildPreviewRuneStrip(layout.Left, textPrimary, textSecondary, accent, typ, itemGap));
        }

        if (layout.Center.Count > 0)
        {
            if (sp.Children.Count > 0)
            {
                sp.Children.Add(showSeps ? BuildZoneSep(sepBrush) : new Border { Width = Math.Max(8, itemGap * 2) });
            }

            sp.Children.Add(BuildPreviewRuneStrip(layout.Center, textPrimary, textSecondary, accent, typ, itemGap));
        }

        if (layout.Right.Count > 0)
        {
            if (sp.Children.Count > 0)
            {
                sp.Children.Add(showSeps ? BuildZoneSep(sepBrush) : new Border { Width = Math.Max(8, itemGap * 2) });
            }

            sp.Children.Add(BuildPreviewRuneStrip(layout.Right, textPrimary, textSecondary, accent, typ, itemGap));
        }

        return sp;
    }

    private static Border BuildZoneSep(Brush sepBrush) => new()
    {
        Width = 1,
        Height = 14,
        Background = sepBrush,
        Margin = new Thickness(10, 0, 10, 0),
        VerticalAlignment = VerticalAlignment.Center,
    };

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
        double itemGap)
    {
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
            Child = BuildPreviewRuneStrip(ids, textPrimary, textSecondary, accent, typ, itemGap),
        };
    }

    private StackPanel BuildPreviewRuneStrip(
        IReadOnlyList<string> ids,
        Brush textPrimary,
        Brush textSecondary,
        Brush accent,
        TypographyConfig typ,
        double itemGap)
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
                Padding = new Thickness(6, 3, 6, 3),
                Margin = new Thickness(i == 0 ? 0 : Math.Max(2, itemGap * 0.7), 0, 0, 0),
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
                lgb.GradientStops.Add(new GradientStop(ParseColorOr(s.ColorHex, Color.FromRgb(0x1A, 0x1D, 0x1B)), Math.Clamp(s.Offset, 0, 1)));
            }

            lgb.Freeze();
            return lgb;
        }

        return CreateAlphaBrush(a.SurfaceTintHex, Math.Clamp(a.SurfaceOpacity, 0.25f, 1.0f));
    }

    // ------------------------------------------------------------------
    // Navigation, Locked 56px Footer, Review Popup & Toast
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
        InitializeSidebarNavContent();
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
            FooterStatusDot.Fill = (Brush)FindResource("MossGlowBrush");
            FooterStatusText.Text = "Up to date";
            FooterStatusText.Foreground = (Brush)FindResource("TextSecondaryBrush");
            ReviewToggleButton.Visibility = Visibility.Collapsed;
            DiscardChangesButton.IsEnabled = false;
            ApplySelectedButton.Content = "Apply to Bar";
            ApplySelectedButton.IsEnabled = false;
            ReviewPopup.IsOpen = false;
        }
        else
        {
            FooterStatusDot.Fill = (Brush)FindResource("AccentBrush");
            FooterStatusText.Text = total == 1
                ? "1 change staged"
                : string.Create(CultureInfo.InvariantCulture, $"{total} changes staged");
            FooterStatusText.Foreground = (Brush)FindResource("TextPrimaryBrush");
            ReviewToggleButton.Content = string.Create(CultureInfo.InvariantCulture, $"Review ({selected}/{total})");
            ReviewToggleButton.Visibility = Visibility.Visible;
            DiscardChangesButton.IsEnabled = true;
            ApplySelectedButton.Content = selected == total
                ? "Apply to Bar"
                : string.Create(CultureInfo.InvariantCulture, $"Apply to Bar ({selected})");
            ApplySelectedButton.IsEnabled = selected > 0;
            if (ReviewPopup.IsOpen)
            {
                RebuildReviewChecklist(changes);
            }
        }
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
                Background = (Brush)FindResource("InputBgBrush"),
                BorderBrush = (Brush)FindResource("BorderBrushSubtle"),
                BorderThickness = new Thickness(1),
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

        DoubleAnimation slide = new(364, TimeSpan.FromMilliseconds(180))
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

        bool themeChanged = !string.Equals(_lastAppliedCustomizerTheme, prefs.CustomizerTheme, StringComparison.Ordinal);
        bool settingsViewChanged = !string.Equals(_lastAppliedSettingsView, prefs.ModuleSettingsView, StringComparison.Ordinal);
        if (themeChanged)
        {
            _lastAppliedCustomizerTheme = prefs.CustomizerTheme;
            ApplyCustomizerTheme(prefs.CustomizerTheme, _vm.Draft);
        }

        if (settingsViewChanged)
        {
            _lastAppliedSettingsView = prefs.ModuleSettingsView;
        }

        if (themeChanged || settingsViewChanged)
        {
            RebuildActiveTab();
        }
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
    // Reusable Stone Core Control Builders
    // ------------------------------------------------------------------
    private StackPanel BuildPageHeader(string title, string subtitle)
    {
        StackPanel sp = new() { Margin = new Thickness(0, 0, 0, 18) };
        StackPanel titleRow = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        titleRow.Children.Add(BuildAmberDiamond(8));
        titleRow.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 22,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
            Margin = new Thickness(10, 0, 0, 0),
        });
        sp.Children.Add(titleRow);
        sp.Children.Add(new TextBlock
        {
            Text = subtitle,
            FontSize = 12.5,
            Foreground = (Brush)FindResource("TextSecondaryBrush"),
            Margin = new Thickness(18, 4, 0, 0),
        });
        return sp;
    }

    private Border BuildCard(out StackPanel content, double marginBottom = 14, bool withMossTicks = true)
    {
        content = new StackPanel();
        Grid layer = new();
        layer.Children.Add(content);

        if (withMossTicks)
        {
            // Subtle L-shaped crevice moss corner notches mirroring the Stone Core plaque
            Border tlMoss = new()
            {
                Width = 12,
                Height = 12,
                CornerRadius = new CornerRadius(5, 0, 0, 0),
                BorderBrush = (Brush)FindResource("MossBrush"),
                BorderThickness = new Thickness(1.5, 1.5, 0, 0),
                Opacity = _isLightMode ? 0.50 : 0.72,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(-12, -12, 0, 0),
                IsHitTestVisible = false,
            };
            Border brMoss = new()
            {
                Width = 12,
                Height = 12,
                CornerRadius = new CornerRadius(0, 0, 5, 0),
                BorderBrush = (Brush)FindResource("MossDeepBrush"),
                BorderThickness = new Thickness(0, 0, 1.5, 1.5),
                Opacity = _isLightMode ? 0.45 : 0.68,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, -12, -12),
                IsHitTestVisible = false,
            };
            layer.Children.Add(tlMoss);
            layer.Children.Add(brMoss);
        }

        return new Border
        {
            Style = (Style)FindResource("CardBorderStyle"),
            Margin = new Thickness(0, 0, 0, marginBottom),
            Child = layer,
        };
    }

    /// <summary>
    /// Runic section header: moss diamond + tracked uppercase title + fading rule + optional meta hint / trailing control.
    /// </summary>
    private Grid BuildCardHeading(string text, string? meta = null, UIElement? trailing = null)
    {
        Grid g = new() { Margin = new Thickness(0, 0, 0, 12) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (!string.IsNullOrWhiteSpace(meta))
        {
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        }

        if (trailing is not null)
        {
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        }

        Rectangle diamond = BuildMossDiamond(6);
        diamond.Margin = new Thickness(0, 0, 8, 0);
        Grid.SetColumn(diamond, 0);
        g.Children.Add(diamond);

        TextBlock title = new()
        {
            Text = text.ToUpperInvariant(),
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextSecondaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0),
        };
        Grid.SetColumn(title, 1);
        g.Children.Add(title);

        Color strong = ((SolidColorBrush)FindResource("BorderBrushStrong")).Color;
        LinearGradientBrush ruleGrad = new()
        {
            StartPoint = new Point(0, 0.5),
            EndPoint = new Point(1, 0.5),
        };
        ruleGrad.GradientStops.Add(new GradientStop(strong, 0.0));
        ruleGrad.GradientStops.Add(new GradientStop(Color.FromArgb(0, strong.R, strong.G, strong.B), 1.0));
        ruleGrad.Freeze();

        Border rule = new()
        {
            Height = 1,
            Background = ruleGrad,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(rule, 2);
        g.Children.Add(rule);

        int nextCol = 3;
        if (!string.IsNullOrWhiteSpace(meta))
        {
            TextBlock metaTb = new()
            {
                Text = meta,
                FontSize = 11,
                Foreground = (Brush)FindResource("TextMutedBrush"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 0, 0),
            };
            Grid.SetColumn(metaTb, nextCol++);
            g.Children.Add(metaTb);
        }

        if (trailing is not null)
        {
            if (trailing is FrameworkElement fe)
            {
                fe.VerticalAlignment = VerticalAlignment.Center;
                fe.Margin = new Thickness(10, 0, 0, 0);
            }

            Grid.SetColumn(trailing, nextCol);
            g.Children.Add(trailing);
        }

        return g;
    }

    private Rectangle BuildAmberDiamond(double size) => BuildDiamond(size, "AccentBrush");

    private Rectangle BuildMossDiamond(double size) => BuildDiamond(size, "MossGlowBrush");

    private Rectangle BuildDiamond(double size, string brushKey) => new()
    {
        Width = size,
        Height = size,
        RadiusX = 1,
        RadiusY = 1,
        Fill = (Brush)FindResource(brushKey),
        VerticalAlignment = VerticalAlignment.Center,
        RenderTransformOrigin = new Point(0.5, 0.5),
        RenderTransform = new RotateTransform(45),
    };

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
        DockPanel dp = new() { Margin = new Thickness(0, 4, 0, 9) };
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
                Margin = new Thickness(0, 1.5, 0, 0),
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
        StackPanel sp = new() { Margin = new Thickness(0, 4, 0, 11) };
        DockPanel header = new() { Margin = new Thickness(0, 0, 0, 3) };

        TextBlock readoutText = new()
        {
            Text = FormatSliderValue(value, unit, isInt),
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            FontFamily = new FontFamily("Consolas, Segoe UI Variable Text"),
            Foreground = (Brush)FindResource(_isLightMode ? "AccentBrush" : "AccentHighlightBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Typography.SetNumeralAlignment(readoutText, FontNumeralAlignment.Tabular);

        Border badge = new()
        {
            Background = (Brush)FindResource("InputBgBrush"),
            BorderBrush = (Brush)FindResource("InputBorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(7, 1.5, 7, 1.5),
            Child = readoutText,
        };
        DockPanel.SetDock(badge, Dock.Right);
        header.Children.Add(badge);

        header.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 12,
            FontWeight = FontWeights.Medium,
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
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
            readoutText.Text = FormatSliderValue(v, unit, isInt);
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
            BorderBrush = (Brush)FindResource("InputBorderBrush"),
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
            BorderBrush = (Brush)FindResource("InputBorderBrush"),
            BorderThickness = new Thickness(1),
            Background = CreateFrozenBrush(ParseColorOr(hex, Colors.Gray)),
            Margin = new Thickness(0, 0, 8, 0),
        };
        TextBox box = new()
        {
            Style = (Style)FindResource("DarkTextBoxStyle"),
            Width = 96,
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
            Background = (Brush)FindResource("InputBgBrush"),
            BorderBrush = conflictReason is null ? (Brush)FindResource("BorderBrushSubtle") : (Brush)FindResource("DangerBrush"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 8, 10, 8),
            Margin = new Thickness(0, 0, 0, 7),
        };

        DockPanel dp = new();
        StackPanel actions = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        bool isRecording = string.Equals(_recordingHotkeyModuleId, moduleId, StringComparison.OrdinalIgnoreCase);

        // Chiseled keycap badges (click to rebind)
        StackPanel keycapGroup = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (isRecording)
        {
            Border recCap = new()
            {
                Style = (Style)FindResource("KeycapBorderStyle"),
                Background = (Brush)FindResource("AccentSoftBrush"),
                BorderBrush = (Brush)FindResource("AccentBrush"),
                Child = new TextBlock
                {
                    Text = "Press key…",
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = (Brush)FindResource(_isLightMode ? "AccentBrush" : "AccentHighlightBrush"),
                },
            };
            keycapGroup.Children.Add(recCap);
        }
        else if (string.IsNullOrWhiteSpace(gesture))
        {
            Border unsetCap = new()
            {
                Style = (Style)FindResource("KeycapBorderStyle"),
                Child = new TextBlock
                {
                    Text = "Unset",
                    FontSize = 11,
                    FontFamily = new FontFamily("Consolas, Segoe UI Variable Text"),
                    Foreground = (Brush)FindResource("TextMutedBrush"),
                },
            };
            keycapGroup.Children.Add(unsetCap);
        }
        else
        {
            string[] parts = gesture.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                Border cap = new()
                {
                    Style = (Style)FindResource("KeycapBorderStyle"),
                    Margin = new Thickness(i == 0 ? 0 : 4, 0, 0, 0),
                    Child = new TextBlock
                    {
                        Text = parts[i],
                        FontSize = 11,
                        FontWeight = FontWeights.SemiBold,
                        FontFamily = new FontFamily("Consolas, Segoe UI Variable Text"),
                        Foreground = (Brush)FindResource("TextPrimaryBrush"),
                    },
                };
                keycapGroup.Children.Add(cap);
            }
        }

        Button recordBtn = new()
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
            Padding = new Thickness(0),
            Content = keycapGroup,
            ToolTip = "Click to rebind shortcut",
            Template = BuildFlatButtonTemplate(),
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
                Width = 28,
                Height = 28,
                Padding = new Thickness(0),
                FontSize = 13.5,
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
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(146) });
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
        Color c = ParseColorOr(hex, Color.FromRgb(0x1A, 0x1D, 0x1B));
        byte alpha = (byte)Math.Clamp((int)Math.Round(opacity * 255f), 0, 255);
        return CreateFrozenBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
    }

    private static nint WndProcHook(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == WmGetMinMaxInfo && lParam != 0)
        {
            if (LayeredPopoverWindow.TryGetMonitorBoundsForWindow(hwnd, out RectI workArea, out RectI monitorBounds) &&
                workArea.Width > 0 &&
                workArea.Height > 0)
            {
                NativeMinMaxInfo mmi = Marshal.PtrToStructure<NativeMinMaxInfo>(lParam);
                mmi.MaxPosition.X = workArea.X - monitorBounds.X;
                mmi.MaxPosition.Y = workArea.Y - monitorBounds.Y;
                mmi.MaxSize.X = workArea.Width;
                mmi.MaxSize.Y = workArea.Height;
                Marshal.StructureToPtr(mmi, lParam, fDeleteOld: false);
                handled = true;
            }
        }

        return 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMinMaxInfo
    {
        public NativePoint Reserved;
        public NativePoint MaxSize;
        public NativePoint MaxPosition;
        public NativePoint MinTrackSize;
        public NativePoint MaxTrackSize;
    }
}
