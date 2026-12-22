using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Runic.Core.Contracts;
using Runic.Core.Models;

namespace Runic.App.WebDrawer;

/// <summary>
/// Lightweight, lazy-loaded Web Drawer mini window with zero extra NuGet packages.
/// Holds zero idle RAM when closed; displays pinned bookmarks, URL entry,
/// Open in Browser, and Copy URL actions styled with the active Runic theme.
/// </summary>
internal sealed class WebDrawerWindow : Window
{
    private readonly IWebDrawerService _webDrawerService;
    private readonly IThemeProvider _themeProvider;
    private readonly TextBox _urlBox;
    private readonly StackPanel _bookmarksPanel;
    private readonly TextBlock _statusText;
    private readonly SolidColorBrush _bgBrush;
    private readonly SolidColorBrush _cardBrush;
    private readonly SolidColorBrush _controlBrush;
    private readonly SolidColorBrush _borderBrush;
    private readonly SolidColorBrush _textPrimaryBrush;
    private readonly SolidColorBrush _textSecondaryBrush;
    private readonly SolidColorBrush _accentBrush;

    public WebDrawerWindow(IWebDrawerService webDrawerService, IThemeProvider themeProvider, string? initialUrl = null)
    {
        ArgumentNullException.ThrowIfNull(webDrawerService);
        ArgumentNullException.ThrowIfNull(themeProvider);

        _webDrawerService = webDrawerService;
        _themeProvider = themeProvider;

        ThemeTokens tokens = themeProvider.ActiveTokens;
        _bgBrush = CreateBrush(tokens.SurfaceTintHex, Color.FromRgb(22, 24, 29));
        _cardBrush = CreateBrush(tokens.IsDarkMode ? "#21242D" : "#F0F2F6", Color.FromRgb(33, 36, 45));
        _controlBrush = CreateBrush(tokens.IsDarkMode ? "#2B2F3A" : "#E4E8F0", Color.FromRgb(43, 47, 58));
        _borderBrush = CreateBrush(tokens.BorderColorHex, Color.FromRgb(64, 70, 84));
        _textPrimaryBrush = CreateBrush(tokens.TextPrimaryHex, Colors.White);
        _textSecondaryBrush = CreateBrush(tokens.TextSecondaryHex, Color.FromRgb(166, 173, 190));
        _accentBrush = CreateBrush(tokens.AccentHex, Color.FromRgb(108, 166, 255));

        Title = "Runic Web Drawer";
        Width = 430;
        Height = 460;
        MinWidth = 340;
        MinHeight = 280;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = _bgBrush;
        Foreground = _textPrimaryBrush;
        FontFamily = new FontFamily(tokens.FontFamily);

        Grid root = new() { Margin = new Thickness(16) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        TextBlock heading = new()
        {
            Text = "Web Drawer",
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Foreground = _textPrimaryBrush,
            Margin = new Thickness(0, 0, 0, 2),
        };
        Grid.SetRow(heading, 0);
        root.Children.Add(heading);

        TextBlock subtitle = new()
        {
            Text = "Open pinned links or any URL in your default browser.",
            FontSize = 12,
            Foreground = _textSecondaryBrush,
            Margin = new Thickness(0, 0, 0, 12),
        };
        Grid.SetRow(subtitle, 1);
        root.Children.Add(subtitle);

        Grid urlBar = new() { Margin = new Thickness(0, 0, 0, 12) };
        urlBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        urlBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        urlBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _urlBox = new TextBox
        {
            Text = initialUrl ?? "https://",
            Padding = new Thickness(8, 6, 8, 6),
            Background = _controlBrush,
            Foreground = _textPrimaryBrush,
            BorderBrush = _borderBrush,
            CaretBrush = _textPrimaryBrush,
            FontSize = 12.5,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        _urlBox.KeyDown += OnUrlBoxKeyDown;
        Grid.SetColumn(_urlBox, 0);
        urlBar.Children.Add(_urlBox);

        Button openBtn = CreateActionButton("Open", _accentBrush, Colors.Black, () => OpenEnteredUrl(_urlBox.Text));
        openBtn.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(openBtn, 1);
        urlBar.Children.Add(openBtn);

        Button copyBtn = CreateActionButton("Copy", _controlBrush, _textPrimaryBrush.Color, () => CopyUrl(_urlBox.Text));
        copyBtn.Margin = new Thickness(6, 0, 0, 0);
        Grid.SetColumn(copyBtn, 2);
        urlBar.Children.Add(copyBtn);

        Grid.SetRow(urlBar, 2);
        root.Children.Add(urlBar);

        ScrollViewer scroller = new()
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        _bookmarksPanel = new StackPanel();
        scroller.Content = _bookmarksPanel;
        Grid.SetRow(scroller, 3);
        root.Children.Add(scroller);

        _statusText = new TextBlock
        {
            Text = string.Empty,
            FontSize = 11.5,
            Foreground = _textSecondaryBrush,
            Margin = new Thickness(0, 10, 0, 0),
        };
        Grid.SetRow(_statusText, 4);
        root.Children.Add(_statusText);

        Content = root;

        _webDrawerService.Changed += OnBookmarksChanged;
        Closed += OnWindowClosed;

        RebuildBookmarks(_webDrawerService.Bookmarks);
    }

    public void SetUrl(string? url)
    {
        if (!string.IsNullOrWhiteSpace(url))
        {
            _urlBox.Text = url;
            _urlBox.CaretIndex = url.Length;
        }
    }

    private void OnBookmarksChanged(object? sender, IReadOnlyList<BookmarkEntry> bookmarks)
    {
        _ = Dispatcher.BeginInvoke(() => RebuildBookmarks(bookmarks));
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _webDrawerService.Changed -= OnBookmarksChanged;
        _urlBox.KeyDown -= OnUrlBoxKeyDown;
        Closed -= OnWindowClosed;
    }

    private void OnUrlBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            OpenEnteredUrl(_urlBox.Text);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
    }

    private void RebuildBookmarks(IReadOnlyList<BookmarkEntry> bookmarks)
    {
        _bookmarksPanel.Children.Clear();

        if (bookmarks.Count == 0)
        {
            _bookmarksPanel.Children.Add(new TextBlock
            {
                Text = "No pinned bookmarks configured.",
                FontSize = 12,
                Foreground = _textSecondaryBrush,
                Margin = new Thickness(2, 8, 2, 8),
            });
            return;
        }

        string? lastCategory = null;
        for (int i = 0; i < bookmarks.Count; i++)
        {
            BookmarkEntry entry = bookmarks[i];
            if (!string.Equals(lastCategory, entry.Category, StringComparison.OrdinalIgnoreCase))
            {
                lastCategory = entry.Category;
                _bookmarksPanel.Children.Add(new TextBlock
                {
                    Text = string.IsNullOrWhiteSpace(entry.Category) ? "General" : entry.Category,
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = _textSecondaryBrush,
                    Margin = new Thickness(2, i == 0 ? 0 : 10, 2, 6),
                });
            }

            _bookmarksPanel.Children.Add(BuildBookmarkCard(entry));
        }
    }

    private Border BuildBookmarkCard(BookmarkEntry entry)
    {
        Border card = new()
        {
            Background = _cardBrush,
            BorderBrush = _borderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 0, 0, 6),
        };

        Grid row = new();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        StackPanel textCol = new() { VerticalAlignment = VerticalAlignment.Center };
        textCol.Children.Add(new TextBlock
        {
            Text = entry.Title,
            FontSize = 13,
            FontWeight = FontWeights.Medium,
            Foreground = _textPrimaryBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        textCol.Children.Add(new TextBlock
        {
            Text = entry.Url,
            FontSize = 11,
            Foreground = _textSecondaryBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        Grid.SetColumn(textCol, 0);
        row.Children.Add(textCol);

        Button openBtn = CreateActionButton("Open", _accentBrush, Colors.Black, () => OpenEnteredUrl(entry.Url));
        openBtn.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(openBtn, 1);
        row.Children.Add(openBtn);

        Button copyBtn = CreateActionButton("Copy", _controlBrush, _textPrimaryBrush.Color, () => CopyUrl(entry.Url));
        copyBtn.Margin = new Thickness(6, 0, 0, 0);
        Grid.SetColumn(copyBtn, 2);
        row.Children.Add(copyBtn);

        card.Child = row;
        return card;
    }

    private Button CreateActionButton(string label, Brush background, Color foreground, Action onClick)
    {
        Button button = new()
        {
            Content = label,
            Padding = new Thickness(10, 5, 10, 5),
            Background = background,
            Foreground = new SolidColorBrush(foreground),
            BorderBrush = _borderBrush,
            BorderThickness = new Thickness(1),
            FontSize = 12,
            Cursor = Cursors.Hand,
        };
        button.Click += (_, _) => onClick();
        return button;
    }

    private void OpenEnteredUrl(string rawUrl)
    {
        if (_webDrawerService.OpenUrl(rawUrl, out string? error))
        {
            _statusText.Text = $"Opened {rawUrl}";
            _urlBox.Text = rawUrl;
        }
        else
        {
            _statusText.Text = error ?? "Invalid URL.";
        }
    }

    private void CopyUrl(string rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            _statusText.Text = "Enter a URL first.";
            return;
        }

        try
        {
            Clipboard.SetText(rawUrl.Trim());
            _statusText.Text = "Copied URL to clipboard.";
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            _statusText.Text = $"Could not copy URL: {ex.Message}";
        }
    }

    private static SolidColorBrush CreateBrush(string hex, Color fallback)
    {
        try
        {
            if (ColorConverter.ConvertFromString(hex) is Color parsed)
            {
                return new SolidColorBrush(parsed);
            }
        }
        catch (FormatException)
        {
            // Fall back to default brush color.
        }

        return new SolidColorBrush(fallback);
    }
}
