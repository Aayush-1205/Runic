using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using Runic.App.Customizer;
using Runic.Core.Contracts;
using Runic.Core.Models;
using Runic.Platform.Win32.Windowing;
using GradientStop = System.Windows.Media.GradientStop;

namespace Runic.App.WebDrawer;

/// <summary>
/// Lightweight borderless dark-glass Web Drawer mini-window styled directly from
/// <c>CustomizerStyles.xaml</c> and live <see cref="IThemeProvider.ActiveTokens"/>.
/// Features a seamless custom caption bar, compact rounded URL bar with Open/Copy pills,
/// category-grouped rounded site cards with cached favicons and subtle accent tints,
/// hover Open/Copy actions, and a slim dark scrollbar.
/// </summary>
internal sealed class WebDrawerWindow : Window
{
    private const int WmGetMinMaxInfo = 0x0024;

    private readonly IWebDrawerService _webDrawerService;
    private readonly IThemeProvider _themeProvider;
    private readonly TextBox _urlBox;
    private readonly StackPanel _bookmarksPanel;
    private readonly TextBlock _statusText;
    private readonly Border _brandBadge;
    private readonly Image _brandHeaderImage;
    private readonly Button _minBtn;
    private readonly Button _maxRestoreBtn;
    private readonly Button _closeBtn;
    private HwndSource? _hwndSource;
    private bool _isClosed;

    private SolidColorBrush _appBgBrush = FreezeBrush(Color.FromRgb(0x0F, 0x11, 0x10));
    private SolidColorBrush _chromeBgBrush = FreezeBrush(Color.FromRgb(0x14, 0x17, 0x15));
    private SolidColorBrush _cardBgBrush = FreezeBrush(Color.FromRgb(0x1A, 0x1D, 0x1B));
    private SolidColorBrush _cardHoverBgBrush = FreezeBrush(Color.FromRgb(0x25, 0x2A, 0x27));
    private SolidColorBrush _inputBgBrush = FreezeBrush(Color.FromRgb(0x0F, 0x11, 0x10));
    private SolidColorBrush _inputBorderBrush = FreezeBrush(Color.FromRgb(0x4E, 0x56, 0x50));
    private SolidColorBrush _borderSubtleBrush = FreezeBrush(Color.FromRgb(0x2F, 0x35, 0x31));
    private SolidColorBrush _borderStrongBrush = FreezeBrush(Color.FromRgb(0x3A, 0x41, 0x3C));
    private SolidColorBrush _borderTopLitBrush = FreezeBrush(Color.FromRgb(0x4A, 0x52, 0x4C));
    private SolidColorBrush _recessedShadowBrush = FreezeBrush(Color.FromRgb(0x08, 0x0A, 0x09));
    private SolidColorBrush _textPrimaryBrush = FreezeBrush(Color.FromRgb(0xF1, 0xF3, 0xF0));
    private SolidColorBrush _textSecondaryBrush = FreezeBrush(Color.FromRgb(0xA3, 0xAA, 0xA2));
    private SolidColorBrush _textMutedBrush = FreezeBrush(Color.FromRgb(0x8C, 0x95, 0x8E));
    private SolidColorBrush _accentBrush = FreezeBrush(Color.FromRgb(0xF5, 0x9E, 0x0B));
    private SolidColorBrush _accentHighlightBrush = FreezeBrush(Color.FromRgb(0xFD, 0xE0, 0x47));
    private SolidColorBrush _accentDeepBrush = FreezeBrush(Color.FromRgb(0xEA, 0x58, 0x0C));
    private SolidColorBrush _accentSoftBrush = FreezeBrush(Color.FromArgb(0x24, 0xF5, 0x9E, 0x0B));
    private SolidColorBrush _accentTextBrush = FreezeBrush(Color.FromRgb(0x14, 0x12, 0x0C));
    private Brush _stoneBevelBrush = CreateBevelBrush(
        Color.FromRgb(0x4A, 0x52, 0x4C),
        Color.FromRgb(0x3A, 0x41, 0x3C),
        Color.FromRgb(0x1F, 0x24, 0x21),
        Color.FromRgb(0x08, 0x0A, 0x09));

    public WebDrawerWindow(IWebDrawerService webDrawerService, IThemeProvider themeProvider, string? initialUrl = null)
    {
        ArgumentNullException.ThrowIfNull(webDrawerService);
        ArgumentNullException.ThrowIfNull(themeProvider);

        _webDrawerService = webDrawerService;
        _themeProvider = themeProvider;

        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/Runic.App;component/Customizer/CustomizerStyles.xaml", UriKind.Relative),
        });

        Title = "Runic Web Drawer";
        try
        {
            Icon = BitmapFrame.Create(new Uri("pack://application:,,,/runic.ico", UriKind.Absolute));
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or UriFormatException)
        {
            // Keep default window icon if pack resource is unavailable in a test host.
        }

        Width = 448;
        Height = 520;
        MinWidth = 360;
        MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.CanResize;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");

        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 38,
            CornerRadius = new CornerRadius(10),
            GlassFrameThickness = new Thickness(0),
            ResizeBorderThickness = new Thickness(6),
            UseAeroCaptionButtons = false,
        });

        ApplyThemeTokens(themeProvider.ActiveTokens);
        SetResourceReference(BackgroundProperty, "AppBgBrush");
        SetResourceReference(ForegroundProperty, "TextPrimaryBrush");

        Border rootBorder = new()
        {
            BorderThickness = new Thickness(1),
        };
        rootBorder.SetResourceReference(Border.BackgroundProperty, "AppBgBrush");
        rootBorder.SetResourceReference(Border.BorderBrushProperty, "BorderBrushSubtle");

        Grid shell = new();
        shell.RowDefinitions.Add(new RowDefinition { Height = new GridLength(38) });
        shell.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Row 0: Seamless custom caption bar matching CustomizerWindow
        Border captionBar = new()
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
        };
        captionBar.SetResourceReference(Border.BackgroundProperty, "ChromeBgBrush");
        captionBar.SetResourceReference(Border.BorderBrushProperty, "BorderBrushSubtle");

        Grid captionGrid = new();
        captionGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        captionGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        StackPanel titleCluster = new()
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(14, 0, 0, 0),
        };

        _brandHeaderImage = new Image
        {
            Width = 18,
            Height = 18,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            SnapsToDevicePixels = true,
        };
        RenderOptions.SetBitmapScalingMode(_brandHeaderImage, BitmapScalingMode.HighQuality);
        BitmapFrame? headerIcon = CustomizerIcons.LoadAppIconFrame(48);
        if (headerIcon is not null)
        {
            _brandHeaderImage.Source = headerIcon;
        }

        _brandBadge = new Border
        {
            Width = 24,
            Height = 24,
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 9, 0),
            SnapsToDevicePixels = true,
            Child = headerIcon is not null
                ? _brandHeaderImage
                : CustomizerIcons.Create(CustomizerIcons.RunicMark, 13, _accentBrush, 1.8),
        };
        _brandBadge.SetResourceReference(Border.BackgroundProperty, "CardBgBrush");
        _brandBadge.SetResourceReference(Border.BorderBrushProperty, "BorderTopLitBrush");
        titleCluster.Children.Add(_brandBadge);

        TextBlock titleText = new()
        {
            Text = "Web Drawer",
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        titleText.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        titleCluster.Children.Add(titleText);

        Grid.SetColumn(titleCluster, 0);
        captionGrid.Children.Add(titleCluster);

        StackPanel winBtns = new()
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Stretch,
        };

        _minBtn = CreateCaptionButton(CustomizerIcons.WinMin, "CaptionButtonStyle", () => WindowState = WindowState.Minimized);
        _maxRestoreBtn = CreateCaptionButton(CustomizerIcons.WinMax, "CaptionButtonStyle", ToggleMaximize);
        _closeBtn = CreateCaptionButton(CustomizerIcons.WinClose, "CaptionCloseButtonStyle", Close);

        winBtns.Children.Add(_minBtn);
        winBtns.Children.Add(_maxRestoreBtn);
        winBtns.Children.Add(_closeBtn);
        Grid.SetColumn(winBtns, 1);
        captionGrid.Children.Add(winBtns);

        captionBar.Child = captionGrid;
        Grid.SetRow(captionBar, 0);
        shell.Children.Add(captionBar);

        // Row 1: Body
        Grid body = new() { Margin = new Thickness(16, 14, 16, 12) };
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Compact rounded URL bar + Open/Copy pills
        Grid urlBar = new() { Margin = new Thickness(0, 0, 0, 14) };
        urlBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        urlBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        urlBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _urlBox = new TextBox
        {
            Text = initialUrl ?? "https://",
            Style = (Style)FindResource("DarkTextBoxStyle"),
            Height = 32,
            Padding = new Thickness(10, 5, 10, 5),
            VerticalContentAlignment = VerticalAlignment.Center,
            FontSize = 12,
        };
        _urlBox.KeyDown += OnUrlBoxKeyDown;
        Grid.SetColumn(_urlBox, 0);
        urlBar.Children.Add(_urlBox);

        Button openBtn = new()
        {
            Content = "Open",
            Style = (Style)FindResource("AmberOutlineButtonStyle"),
            Height = 32,
            Padding = new Thickness(14, 0, 14, 0),
            Margin = new Thickness(8, 0, 0, 0),
        };
        openBtn.Click += (_, _) => OpenEnteredUrl(_urlBox.Text);
        Grid.SetColumn(openBtn, 1);
        urlBar.Children.Add(openBtn);

        Button copyBtn = new()
        {
            Content = "Copy",
            Style = (Style)FindResource("GhostButtonStyle"),
            Height = 32,
            Padding = new Thickness(11, 0, 11, 0),
            Margin = new Thickness(6, 0, 0, 0),
        };
        copyBtn.Click += (_, _) => CopyUrl(_urlBox.Text);
        Grid.SetColumn(copyBtn, 2);
        urlBar.Children.Add(copyBtn);

        Grid.SetRow(urlBar, 0);
        body.Children.Add(urlBar);

        // Scrollable category-grouped site cards with slim dark scrollbar
        ScrollViewer scroller = new()
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 4, 0),
        };
        _bookmarksPanel = new StackPanel();
        scroller.Content = _bookmarksPanel;
        Grid.SetRow(scroller, 1);
        body.Children.Add(scroller);

        // Subtle footer status line
        _statusText = new TextBlock
        {
            Text = "Open pinned sites or enter any URL to launch in your default browser.",
            FontSize = 11,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(2, 10, 2, 0),
        };
        _statusText.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        Grid.SetRow(_statusText, 2);
        body.Children.Add(_statusText);

        Grid.SetRow(body, 1);
        shell.Children.Add(body);

        rootBorder.Child = shell;
        Content = rootBorder;

        PreviewKeyDown += OnWindowPreviewKeyDown;
        StateChanged += OnWindowStateChanged;
        _themeProvider.ThemeChanged += OnThemeChanged;
        _webDrawerService.Changed += OnBookmarksChanged;
        Closed += OnWindowClosed;

        RebuildBookmarks(_webDrawerService.Bookmarks);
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

    public void SetUrl(string? url)
    {
        if (!string.IsNullOrWhiteSpace(url))
        {
            _urlBox.Text = url;
            _urlBox.CaretIndex = url.Length;
        }
    }

    private Button CreateCaptionButton(Geometry icon, string styleKey, Action onClick)
    {
        Button button = new()
        {
            Style = (Style)FindResource(styleKey),
            Width = 42,
            Height = 38,
            Content = CustomizerIcons.Create(icon, 11, _textSecondaryBrush, 1.5),
        };
        WindowChrome.SetIsHitTestVisibleInChrome(button, true);
        button.Click += (_, _) => onClick();
        return button;
    }

    private void ToggleMaximize()
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        _maxRestoreBtn.Content = CustomizerIcons.Create(
            WindowState == WindowState.Maximized ? CustomizerIcons.WinRestore : CustomizerIcons.WinMax,
            11,
            _textSecondaryBrush,
            1.5);
    }

    private void OnThemeChanged(object? sender, ThemeTokens tokens)
    {
        _ = Dispatcher.BeginInvoke(() =>
        {
            if (_isClosed)
            {
                return;
            }

            ApplyThemeTokens(tokens);
            RebuildBookmarks(_webDrawerService.Bookmarks);
        });
    }

    private void ApplyThemeTokens(ThemeTokens tokens)
    {
        bool isStoneCore = string.Equals(tokens.ThemePresetId, "stone-core", StringComparison.OrdinalIgnoreCase);
        bool dark = tokens.IsDarkMode;

        Color appBg;
        Color chromeBg;
        Color cardBg;
        Color cardHover;
        Color inputBg;
        Color inputBorder;
        Color borderSubtle;
        Color borderStrong;
        Color borderTopLit;
        Color recessedShadow;
        Color textPrimary;
        Color textSecondary;
        Color textMuted;
        Color accent;
        Color accentHighlight;
        Color accentDeep;
        Color accentText;

        if (isStoneCore)
        {
            appBg = Color.FromRgb(0x0F, 0x11, 0x10);
            chromeBg = Color.FromRgb(0x14, 0x17, 0x15);
            cardBg = Color.FromRgb(0x1A, 0x1D, 0x1B);
            cardHover = Color.FromRgb(0x25, 0x2A, 0x27);
            inputBg = Color.FromRgb(0x0F, 0x11, 0x10);
            inputBorder = Color.FromRgb(0x4E, 0x56, 0x50);
            borderSubtle = Color.FromRgb(0x2F, 0x35, 0x31);
            borderStrong = Color.FromRgb(0x3A, 0x41, 0x3C);
            borderTopLit = Color.FromRgb(0x4A, 0x52, 0x4C);
            recessedShadow = Color.FromRgb(0x08, 0x0A, 0x09);
            textPrimary = Color.FromRgb(0xF1, 0xF3, 0xF0);
            textSecondary = Color.FromRgb(0xA3, 0xAA, 0xA2);
            textMuted = Color.FromRgb(0x8C, 0x95, 0x8E);
            accent = Color.FromRgb(0xF5, 0x9E, 0x0B);
            accentHighlight = Color.FromRgb(0xFD, 0xE0, 0x47);
            accentDeep = Color.FromRgb(0xEA, 0x58, 0x0C);
            accentText = Color.FromRgb(0x14, 0x12, 0x0C);
        }
        else
        {
            Color surfaceBase = ParseColor(tokens.SurfaceTintHex, dark ? Color.FromRgb(0x14, 0x17, 0x15) : Color.FromRgb(0xEC, 0xE8, 0xDF));
            accent = ParseColor(tokens.AccentHex, Color.FromRgb(0xF5, 0x9E, 0x0B));
            textPrimary = ParseColor(tokens.TextPrimaryHex, dark ? Color.FromRgb(0xF1, 0xF3, 0xF0) : Color.FromRgb(0x1B, 0x1E, 0x1A));
            textSecondary = ParseColor(tokens.TextSecondaryHex, dark ? Color.FromRgb(0xA3, 0xAA, 0xA2) : Color.FromRgb(0x43, 0x49, 0x41));
            textMuted = Color.FromArgb(186, textSecondary.R, textSecondary.G, textSecondary.B);

            appBg = dark ? BlendColor(surfaceBase, Color.FromRgb(0x0B, 0x0D, 0x0C), 0.72f) : BlendColor(surfaceBase, Color.FromRgb(0xF6, 0xF4, 0xEF), 0.65f);
            chromeBg = dark ? BlendColor(appBg, Colors.White, 0.03f) : BlendColor(appBg, Colors.Black, 0.03f);
            cardBg = dark ? BlendColor(appBg, Colors.White, 0.055f) : Colors.White;
            cardHover = dark ? BlendColor(appBg, Colors.White, 0.095f) : Color.FromRgb(0xE8, 0xE4, 0xDC);
            inputBg = dark ? BlendColor(appBg, Colors.Black, 0.22f) : Color.FromRgb(0xDF, 0xDA, 0xCE);
            inputBorder = dark ? Color.FromRgb(0x4E, 0x56, 0x50) : Color.FromRgb(0x9E, 0x97, 0x88);
            borderSubtle = dark ? Color.FromArgb(36, 255, 255, 255) : Color.FromArgb(30, 15, 23, 42);
            borderStrong = dark ? Color.FromArgb(62, 255, 255, 255) : Color.FromArgb(50, 15, 23, 42);
            borderTopLit = dark ? BlendColor(cardBg, Colors.White, 0.16f) : Color.FromRgb(0xFF, 0xFD, 0xF7);
            recessedShadow = dark ? Color.FromRgb(0x08, 0x0A, 0x09) : Color.FromArgb(36, 58, 65, 60);
            accentHighlight = BlendColor(accent, Colors.White, 0.25f);
            accentDeep = BlendColor(accent, Colors.Black, 0.20f);
            accentText = GetLuminance(accent) > 0.45 ? Color.FromRgb(0x14, 0x12, 0x0C) : Colors.White;
        }

        _appBgBrush = FreezeBrush(appBg);
        _chromeBgBrush = FreezeBrush(chromeBg);
        _cardBgBrush = FreezeBrush(cardBg);
        _cardHoverBgBrush = FreezeBrush(cardHover);
        _inputBgBrush = FreezeBrush(inputBg);
        _inputBorderBrush = FreezeBrush(inputBorder);
        _borderSubtleBrush = FreezeBrush(borderSubtle);
        _borderStrongBrush = FreezeBrush(borderStrong);
        _borderTopLitBrush = FreezeBrush(borderTopLit);
        _recessedShadowBrush = FreezeBrush(recessedShadow);
        _textPrimaryBrush = FreezeBrush(textPrimary);
        _textSecondaryBrush = FreezeBrush(textSecondary);
        _textMutedBrush = FreezeBrush(textMuted);
        _accentBrush = FreezeBrush(accent);
        _accentHighlightBrush = FreezeBrush(accentHighlight);
        _accentDeepBrush = FreezeBrush(accentDeep);
        _accentSoftBrush = FreezeBrush(Color.FromArgb(isStoneCore ? (byte)0x24 : (byte)0x26, accent.R, accent.G, accent.B));
        _accentTextBrush = FreezeBrush(accentText);
        _stoneBevelBrush = CreateBevelBrush(borderTopLit, borderStrong, BlendColor(cardBg, recessedShadow, 0.35f), recessedShadow);

        Resources["AppBgBrush"] = _appBgBrush;
        Resources["ChromeBgBrush"] = _chromeBgBrush;
        Resources["CardBgBrush"] = _cardBgBrush;
        Resources["CardHoverBgBrush"] = _cardHoverBgBrush;
        Resources["InputBgBrush"] = _inputBgBrush;
        Resources["InputBorderBrush"] = _inputBorderBrush;
        Resources["BorderBrushSubtle"] = _borderSubtleBrush;
        Resources["BorderBrushStrong"] = _borderStrongBrush;
        Resources["BorderTopLitBrush"] = _borderTopLitBrush;
        Resources["RecessedShadowBrush"] = _recessedShadowBrush;
        Resources["TextPrimaryBrush"] = _textPrimaryBrush;
        Resources["TextSecondaryBrush"] = _textSecondaryBrush;
        Resources["TextMutedBrush"] = _textMutedBrush;
        Resources["AccentBrush"] = _accentBrush;
        Resources["AccentHighlightBrush"] = _accentHighlightBrush;
        Resources["AccentDeepBrush"] = _accentDeepBrush;
        Resources["AccentSoftBrush"] = _accentSoftBrush;
        Resources["AccentTextBrush"] = _accentTextBrush;
        Resources["StoneBevelBorderBrush"] = _stoneBevelBrush;

        if (_brandBadge is not null && _brandHeaderImage is not null && _brandHeaderImage.Source is null)
        {
            _brandBadge.Child = CustomizerIcons.Create(CustomizerIcons.RunicMark, 13, _accentBrush, 1.8);
        }

        if (_minBtn is not null)
        {
            _minBtn.Content = CustomizerIcons.Create(CustomizerIcons.WinMin, 11, _textSecondaryBrush, 1.5);
        }

        if (_maxRestoreBtn is not null)
        {
            _maxRestoreBtn.Content = CustomizerIcons.Create(
                WindowState == WindowState.Maximized ? CustomizerIcons.WinRestore : CustomizerIcons.WinMax,
                11,
                _textSecondaryBrush,
                1.5);
        }

        if (_closeBtn is not null)
        {
            _closeBtn.Content = CustomizerIcons.Create(CustomizerIcons.WinClose, 11, _textSecondaryBrush, 1.5);
        }
    }

    private void OnBookmarksChanged(object? sender, IReadOnlyList<BookmarkEntry> bookmarks)
    {
        _ = Dispatcher.BeginInvoke(() =>
        {
            if (_isClosed)
            {
                return;
            }

            RebuildBookmarks(bookmarks);
        });
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _isClosed = true;
        if (_hwndSource is not null)
        {
            _hwndSource.RemoveHook(WndProcHook);
            _hwndSource = null;
        }

        PreviewKeyDown -= OnWindowPreviewKeyDown;
        StateChanged -= OnWindowStateChanged;
        _themeProvider.ThemeChanged -= OnThemeChanged;
        _webDrawerService.Changed -= OnBookmarksChanged;
        _urlBox.KeyDown -= OnUrlBoxKeyDown;
        Closed -= OnWindowClosed;
        _bookmarksPanel.Children.Clear();
        Content = null;
        Resources.MergedDictionaries.Clear();
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
    }

    private void OnUrlBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            OpenEnteredUrl(_urlBox.Text);
            e.Handled = true;
        }
    }

    private void RebuildBookmarks(IReadOnlyList<BookmarkEntry> bookmarks)
    {
        _bookmarksPanel.Children.Clear();

        if (bookmarks.Count == 0)
        {
            Border emptyCard = new()
            {
                Background = _cardBgBrush,
                BorderBrush = _stoneBevelBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(11),
                Padding = new Thickness(16, 20, 16, 20),
                SnapsToDevicePixels = true,
            };
            StackPanel emptyStack = new() { HorizontalAlignment = HorizontalAlignment.Center };
            emptyStack.Children.Add(CustomizerIcons.Create(CustomizerIcons.Globe, 20, _textMutedBrush, 1.5));
            emptyStack.Children.Add(new TextBlock
            {
                Text = "No pinned sites yet",
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = _textPrimaryBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 8, 0, 2),
            });
            emptyStack.Children.Add(new TextBlock
            {
                Text = "Add bookmarks from the Web Drawer bar popover.",
                FontSize = 11,
                Foreground = _textMutedBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
            });
            emptyCard.Child = emptyStack;
            _bookmarksPanel.Children.Add(emptyCard);
            return;
        }

        Dictionary<string, List<BookmarkEntry>> grouped = new(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < bookmarks.Count; i++)
        {
            BookmarkEntry entry = bookmarks[i];
            string category = string.IsNullOrWhiteSpace(entry.Category) ? "General" : entry.Category.Trim();
            if (!grouped.TryGetValue(category, out List<BookmarkEntry>? list))
            {
                list = [];
                grouped[category] = list;
            }

            list.Add(entry);
        }

        bool firstGroup = true;
        foreach (KeyValuePair<string, List<BookmarkEntry>> group in grouped)
        {
            StackPanel headingRow = new()
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(2, firstGroup ? 0 : 12, 4, 6),
            };
            headingRow.Children.Add(new Border
            {
                Width = 6,
                Height = 6,
                Background = _accentBrush,
                Margin = new Thickness(1, 0, 7, 0),
                VerticalAlignment = VerticalAlignment.Center,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = new RotateTransform(45),
            });
            headingRow.Children.Add(new TextBlock
            {
                Text = group.Key.ToUpperInvariant(),
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Foreground = _textMutedBrush,
                VerticalAlignment = VerticalAlignment.Center,
            });
            firstGroup = false;
            _bookmarksPanel.Children.Add(headingRow);

            foreach (BookmarkEntry entry in group.Value)
            {
                _bookmarksPanel.Children.Add(BuildBookmarkCard(entry));
            }
        }
    }

    private Border BuildBookmarkCard(BookmarkEntry entry)
    {
        string? tintHex = entry.ColorHex ?? _webDrawerService.GetFaviconTintHex(entry.Url);
        Color accent = ParseColor(tintHex ?? string.Empty, _accentBrush.Color);
        Color badgeFgColor = !_themeProvider.ActiveTokens.IsDarkMode && GetLuminance(accent) > 0.55
            ? BlendColor(accent, Color.FromRgb(15, 23, 42), 0.55f)
            : accent;
        SolidColorBrush cardIdleBg = FreezeBrush(BlendColor(_cardBgBrush.Color, accent, 0.08f));
        SolidColorBrush cardHotBg = FreezeBrush(BlendColor(_cardHoverBgBrush.Color, accent, 0.16f));
        SolidColorBrush cardHotBorder = FreezeBrush(Color.FromArgb(140, accent.R, accent.G, accent.B));
        SolidColorBrush badgeBg = FreezeBrush(Color.FromArgb(44, accent.R, accent.G, accent.B));
        SolidColorBrush badgeFg = FreezeBrush(badgeFgColor);

        Border card = new()
        {
            Background = cardIdleBg,
            BorderBrush = _stoneBevelBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(10, 9, 10, 9),
            Margin = new Thickness(0, 0, 0, 6),
            Cursor = Cursors.Hand,
            SnapsToDevicePixels = true,
        };

        Grid row = new();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // Favicon or crisp initial+globe fallback badge
        Border iconHost = BuildFaviconBadge(entry, badgeBg, badgeFg);
        iconHost.Margin = new Thickness(0, 0, 10, 0);
        Grid.SetColumn(iconHost, 0);
        row.Children.Add(iconHost);

        StackPanel textCol = new() { VerticalAlignment = VerticalAlignment.Center };
        textCol.Children.Add(new TextBlock
        {
            Text = entry.Title,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = _textPrimaryBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        textCol.Children.Add(new TextBlock
        {
            Text = ExtractHost(entry.Url),
            FontSize = 10.5,
            Foreground = _textSecondaryBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 1, 0, 0),
        });
        Grid.SetColumn(textCol, 1);
        row.Children.Add(textCol);

        StackPanel actions = new()
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = 0.0,
        };

        Button openBtn = new()
        {
            Content = "Open",
            Style = (Style)FindResource("AmberOutlineButtonStyle"),
            Padding = new Thickness(10, 4, 10, 4),
            FontSize = 11,
            Margin = new Thickness(8, 0, 0, 0),
        };
        openBtn.Click += (_, e) =>
        {
            e.Handled = true;
            OpenEnteredUrl(entry.Url);
        };

        Button copyBtn = new()
        {
            Content = "Copy",
            Style = (Style)FindResource("GhostButtonStyle"),
            Padding = new Thickness(9, 4, 9, 4),
            FontSize = 11,
            Margin = new Thickness(5, 0, 0, 0),
        };
        copyBtn.Click += (_, e) =>
        {
            e.Handled = true;
            CopyUrl(entry.Url);
        };

        actions.Children.Add(openBtn);
        actions.Children.Add(copyBtn);
        Grid.SetColumn(actions, 2);
        row.Children.Add(actions);

        card.MouseEnter += (_, _) =>
        {
            card.Background = cardHotBg;
            card.BorderBrush = cardHotBorder;
            actions.Opacity = 1.0;
        };
        card.MouseLeave += (_, _) =>
        {
            card.Background = cardIdleBg;
            card.BorderBrush = _stoneBevelBrush;
            actions.Opacity = 0.0;
        };
        card.MouseLeftButtonUp += (_, _) => OpenEnteredUrl(entry.Url);

        card.Child = row;
        return card;
    }

    private Border BuildFaviconBadge(BookmarkEntry entry, SolidColorBrush badgeBg, SolidColorBrush badgeFg)
    {
        Border badge = new()
        {
            Width = 30,
            Height = 30,
            CornerRadius = new CornerRadius(8),
            Background = badgeBg,
            BorderBrush = _borderSubtleBrush,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
        };

        string? iconPath = _webDrawerService.GetFaviconPath(entry.Url);
        if (!string.IsNullOrWhiteSpace(iconPath) && File.Exists(iconPath))
        {
            try
            {
                BitmapImage bmp = new();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.DecodePixelWidth = 32;
                bmp.UriSource = new Uri(iconPath, UriKind.Absolute);
                bmp.EndInit();
                bmp.Freeze();

                badge.Child = new Image
                {
                    Source = bmp,
                    Width = 18,
                    Height = 18,
                    Stretch = Stretch.Uniform,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                RenderOptions.SetBitmapScalingMode(badge.Child, BitmapScalingMode.HighQuality);
                return badge;
            }
            catch (Exception ex) when (ex is IOException or NotSupportedException or UnauthorizedAccessException or InvalidOperationException)
            {
                // Fall back to initial badge below.
            }
        }

        string initial = string.IsNullOrWhiteSpace(entry.Title)
            ? "?"
            : entry.Title.Trim()[0].ToString(CultureInfo.InvariantCulture).ToUpperInvariant();
        if (string.Equals(initial, "?", StringComparison.Ordinal))
        {
            badge.Child = CustomizerIcons.Create(CustomizerIcons.Globe, 14, badgeFg, 1.7);
        }
        else
        {
            badge.Child = new TextBlock
            {
                Text = initial,
                FontSize = 13,
                FontWeight = FontWeights.Bold,
                Foreground = badgeFg,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
        }

        return badge;
    }

    private void OpenEnteredUrl(string rawUrl)
    {
        if (!TryNormalizeSafeHttpUrl(rawUrl, out string normalized, out string? validationError))
        {
            _statusText.Text = validationError ?? "Only http/https URLs are supported.";
            return;
        }

        if (_webDrawerService.OpenUrl(normalized, out string? error))
        {
            _statusText.Text = $"Opened {ExtractHost(normalized)}";
            _urlBox.Text = normalized;
        }
        else
        {
            _statusText.Text = error ?? "Invalid URL.";
        }
    }

    private void CopyUrl(string rawUrl)
    {
        if (!TryNormalizeSafeHttpUrl(rawUrl, out string normalized, out string? validationError))
        {
            _statusText.Text = validationError ?? "Enter a valid http/https URL first.";
            return;
        }

        try
        {
            Clipboard.SetText(normalized);
            _statusText.Text = "Copied URL to clipboard.";
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            _statusText.Text = $"Could not copy URL: {ex.Message}";
        }
    }

    private static bool TryNormalizeSafeHttpUrl(string? rawUrl, out string normalized, out string? error)
    {
        normalized = string.Empty;
        error = null;
        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            error = "Enter a URL first.";
            return false;
        }

        string trimmed = rawUrl.Trim();
        if (!trimmed.Contains("://", StringComparison.Ordinal))
        {
            trimmed = "https://" + trimmed;
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri)
            || (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            || string.IsNullOrWhiteSpace(uri.Host))
        {
            error = "Only http/https URLs are supported.";
            return false;
        }

        normalized = uri.AbsoluteUri;
        return true;
    }

    private static string ExtractHost(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) && !string.IsNullOrWhiteSpace(uri.Host))
        {
            return uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? uri.Host[4..] : uri.Host;
        }

        return url;
    }

    private static Color ParseColor(string hex, Color fallback)
    {
        if (string.IsNullOrWhiteSpace(hex))
        {
            return fallback;
        }

        try
        {
            if (ColorConverter.ConvertFromString(hex) is Color parsed)
            {
                return parsed;
            }
        }
        catch (FormatException)
        {
            // Ignore malformed hex string and use fallback.
        }

        return fallback;
    }

    private static Color BlendColor(Color a, Color b, float amount)
    {
        float t = Math.Clamp(amount, 0f, 1f);
        byte r = (byte)Math.Clamp((int)Math.Round(a.R + ((b.R - a.R) * t)), 0, 255);
        byte g = (byte)Math.Clamp((int)Math.Round(a.G + ((b.G - a.G) * t)), 0, 255);
        byte bl = (byte)Math.Clamp((int)Math.Round(a.B + ((b.B - a.B) * t)), 0, 255);
        return Color.FromRgb(r, g, bl);
    }

    private static double GetLuminance(Color c) =>
        ((0.2126 * c.R) + (0.7152 * c.G) + (0.0722 * c.B)) / 255.0;

    private static LinearGradientBrush CreateBevelBrush(Color top, Color mid, Color lower, Color bottom)
    {
        LinearGradientBrush brush = new()
        {
            StartPoint = new Point(0.5, 0.0),
            EndPoint = new Point(0.5, 1.0),
        };
        brush.GradientStops.Add(new GradientStop(top, 0.0));
        brush.GradientStops.Add(new GradientStop(mid, 0.35));
        brush.GradientStops.Add(new GradientStop(lower, 0.88));
        brush.GradientStops.Add(new GradientStop(bottom, 1.0));
        if (brush.CanFreeze)
        {
            brush.Freeze();
        }

        return brush;
    }

    private static SolidColorBrush FreezeBrush(Color color)
    {
        SolidColorBrush brush = new(color);
        if (brush.CanFreeze)
        {
            brush.Freeze();
        }

        return brush;
    }

    private static nint WndProcHook(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == WmGetMinMaxInfo && lParam != 0)
        {
            if (LayeredPopoverWindow.TryGetMonitorBoundsForWindow(hwnd, out RectI workArea, out RectI monitorBounds))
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
