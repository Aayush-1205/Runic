using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using Runic.Config.Defaults;
using Runic.Config.Schema;
using Runic.Core.Contracts;
using Runic.Core.Models;
using Runic.Core.Plugins;
using Runic.Rendering.Painting;

namespace Runic.App.Customizer;

/// <summary>
/// Lazy-loaded WPF Customizer Studio window. Built with pure WPF primitives (zero third-party
/// UI dependencies), live debounced atomic saves, drag-and-drop Rune zone organizer, and full
/// resource/subscription cleanup on close to preserve Runic's minimal idle footprint.
/// </summary>
public sealed partial class CustomizerWindow : Window
{
    private const string RuneDragFormat = "Runic.RuneId";

    private readonly CustomizerViewModel _vm;
    private string _activeSection = "Layout";
    private string _selectedRuneId = "runic.clock";
    private bool _suppressUiEvents;
    private Point _dragStartPoint;
    private string? _dragCandidateRuneId;

    internal CustomizerWindow(CustomizerViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        _vm = viewModel;

        InitializeComponent();

        ConfigPathTextBlock.Text = Path.GetFileName(_vm.ConfigFilePath);
        _vm.StatusChanged += OnStatusChanged;
        _vm.ExternalConfigSynced += OnExternalConfigSynced;
        _vm.ThemeUpdated += OnThemeUpdated;
        _vm.PluginsUpdated += OnPluginsUpdated;

        ApplyWindowTheme(_vm.IsDarkMode, null);
        SelectSection("Layout");
        RebuildAllSections();
    }

    protected override void OnClosed(EventArgs e)
    {
        _vm.StatusChanged -= OnStatusChanged;
        _vm.ExternalConfigSynced -= OnExternalConfigSynced;
        _vm.ThemeUpdated -= OnThemeUpdated;
        _vm.PluginsUpdated -= OnPluginsUpdated;
        _vm.CloseAndFlush();
        base.OnClosed(e);
    }

    private void OnPluginsUpdated()
    {
        _ = Dispatcher.BeginInvoke(RebuildLayoutSection);
    }

    private void OnThemeUpdated(ThemeTokens tokens)
    {
        _ = Dispatcher.BeginInvoke(() => ApplyWindowTheme(tokens.IsDarkMode, tokens.AccentHex));
    }

    private void OnExternalConfigSynced(RunicConfig updated)
    {
        _ = Dispatcher.BeginInvoke(() =>
        {
            ApplyWindowTheme(_vm.IsDarkMode, updated.Appearance.AccentHex);
            RebuildAllSections();
        });
    }

    private void OnStatusChanged(string message, bool isError)
    {
        _ = Dispatcher.BeginInvoke(() =>
        {
            StatusTextBlock.Text = message;
            StatusTextBlock.SetResourceReference(
                TextBlock.ForegroundProperty,
                isError ? "DangerBrush" : "TextSecondaryBrush");
        });
    }

    private void ApplyWindowTheme(bool isDark, string? accentHex)
    {
        if (isDark)
        {
            SetBrush("BgWindowBrush", "#111318");
            SetBrush("BgRailBrush", "#171A21");
            SetBrush("BgCardBrush", "#1D212A");
            SetBrush("BgControlBrush", "#262B36");
            SetBrush("BgControlHoverBrush", "#313746");
            SetBrush("BorderSubtleBrush", "#2F3542");
            SetBrush("TextPrimaryBrush", "#F4F6FA");
            SetBrush("TextSecondaryBrush", "#9AA5B8");
            SetBrush("AccentSoftBrush", "#243652");
        }
        else
        {
            SetBrush("BgWindowBrush", "#F3F5F9");
            SetBrush("BgRailBrush", "#ECEFF5");
            SetBrush("BgCardBrush", "#FFFFFF");
            SetBrush("BgControlBrush", "#E6EAF2");
            SetBrush("BgControlHoverBrush", "#D8DFEC");
            SetBrush("BorderSubtleBrush", "#D2D9E5");
            SetBrush("TextPrimaryBrush", "#0F172A");
            SetBrush("TextSecondaryBrush", "#475569");
            SetBrush("AccentSoftBrush", "#DBEAFE");
        }

        string chosenAccent = !string.IsNullOrWhiteSpace(accentHex) && CustomizerViewModel.IsValidHex(accentHex)
            ? accentHex
            : (isDark ? "#6CA6FF" : "#2563EB");
        SetBrush("AccentBrush", chosenAccent);
        UpdateNavButtonStyles();
    }

    private void SetBrush(string key, string hex)
    {
        if (TryParseColor(hex, out Color color))
        {
            SolidColorBrush brush = new(color);
            brush.Freeze();
            Resources[key] = brush;
        }
    }

    private void OnNavButtonClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string tag)
        {
            SelectSection(tag);
        }
    }

    private void SelectSection(string section)
    {
        _activeSection = section;
        LayoutSection.Visibility = section == "Layout" ? Visibility.Visible : Visibility.Collapsed;
        ThemeSection.Visibility = section == "Theme" ? Visibility.Visible : Visibility.Collapsed;
        BehaviorSection.Visibility = section == "Behavior" ? Visibility.Visible : Visibility.Collapsed;
        MotionSection.Visibility = section == "Motion" ? Visibility.Visible : Visibility.Collapsed;
        UpdateNavButtonStyles();
    }

    private void UpdateNavButtonStyles()
    {
        Button[] buttons = [NavLayoutBtn, NavThemeBtn, NavBehaviorBtn, NavMotionBtn];
        foreach (Button btn in buttons)
        {
            bool active = string.Equals(btn.Tag as string, _activeSection, StringComparison.Ordinal);
            btn.SetResourceReference(Button.BackgroundProperty, active ? "AccentSoftBrush" : "BgRailBrush");
            btn.SetResourceReference(Button.ForegroundProperty, active ? "AccentBrush" : "TextSecondaryBrush");
            btn.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }

    private void RebuildAllSections()
    {
        _suppressUiEvents = true;
        try
        {
            RebuildLayoutSection();
            RebuildThemeSection();
            RebuildBehaviorSection();
            RebuildMotionSection();
        }
        finally
        {
            _suppressUiEvents = false;
        }
    }

    // ------------------------------------------------------------------
    // Section 1: Layout & Runes (Drag-and-Drop + Accessible Buttons)
    // ------------------------------------------------------------------
    private void RebuildLayoutSection()
    {
        RebuildLayoutShapeAndPresets();
        PopulateZonePanel(LeftZonePanel, LayoutZone.Left);
        PopulateZonePanel(CenterZonePanel, LayoutZone.Center);
        PopulateZonePanel(RightZonePanel, LayoutZone.Right);

        InstalledRunesPanel.Children.Clear();
        IReadOnlyList<RuneDescriptor> allRunes = _vm.GetAllRunes();
        for (int i = 0; i < allRunes.Count; i++)
        {
            InstalledRunesPanel.Children.Add(BuildInstalledRuneRow(allRunes[i]));
        }

        RebuildSelectedRuneSettings();
    }

    private void RebuildLayoutShapeAndPresets()
    {
        LayoutShapeAndPresetsPanel.Children.Clear();
        RunicConfig cfg = _vm.Draft;

        LayoutShapeAndPresetsPanel.Children.Add(BuildCardHeading("Bar Shape & Multi-Island Mode"));
        UniformGridLikeWrapPanel(LayoutShapeAndPresetsPanel,
        [
            BuildShapeCard("Floating Pill", "Centered rounded bar", BarShapeMode.FloatingPill, cfg.General.ShapeMode),
            BuildShapeCard("Top Notch", "Flush top with curved ears", BarShapeMode.TopNotch, cfg.General.ShapeMode),
            BuildShapeCard("Docked Bar", "Full-width AppBar", BarShapeMode.DockedBar, cfg.General.ShapeMode),
            BuildShapeCard("Segmented Islands", "Click-through gaps", BarShapeMode.SegmentedIslands, cfg.General.ShapeMode),
        ]);

        if (cfg.General.ShapeMode == BarShapeMode.SegmentedIslands)
        {
            LayoutShapeAndPresetsPanel.Children.Add(BuildSliderRow("Island gap", cfg.General.IslandGapDip, 4, 32, 1, "DIP", true,
                v => _vm.UpdateDraft(c => c with { General = c.General with { IslandGapDip = (float)Math.Round(v) } })));
        }

        LayoutShapeAndPresetsPanel.Children.Add(new TextBlock
        {
            Text = "Sub-Pill Grouping",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 10, 0, 6),
        });
        ((TextBlock)LayoutShapeAndPresetsPanel.Children[^1]).SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");

        WrapPanel subPillRow = new() { Margin = new Thickness(0, 0, 0, 10) };
        subPillRow.Children.Add(BuildCompactCheck("Left Sub-Pills", _vm.IsZoneUsingSubPills(LayoutZone.Left), v => _vm.SetZoneSubPills(LayoutZone.Left, v)));
        subPillRow.Children.Add(BuildCompactCheck("Center Sub-Pills", _vm.IsZoneUsingSubPills(LayoutZone.Center), v => _vm.SetZoneSubPills(LayoutZone.Center, v)));
        subPillRow.Children.Add(BuildCompactCheck("Right Sub-Pills", _vm.IsZoneUsingSubPills(LayoutZone.Right), v => _vm.SetZoneSubPills(LayoutZone.Right, v)));
        LayoutShapeAndPresetsPanel.Children.Add(subPillRow);

        LayoutShapeAndPresetsPanel.Children.Add(new TextBlock
        {
            Text = "Layout Presets",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 4, 0, 6),
        });
        ((TextBlock)LayoutShapeAndPresetsPanel.Children[^1]).SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");

        WrapPanel builtInPresets = new() { Margin = new Thickness(0, 0, 0, 8) };
        for (int i = 0; i < LayoutPresetCatalog.BuiltInPresets.Count; i++)
        {
            LayoutPreset preset = LayoutPresetCatalog.BuiltInPresets[i];
            Button btn = new()
            {
                Content = preset.Name,
                Margin = new Thickness(0, 0, 6, 4),
                Padding = new Thickness(11, 5, 11, 5),
                Style = (Style)Resources["ActionButtonStyle"],
            };
            btn.Click += (_, _) =>
            {
                _vm.ApplyBuiltInLayoutPreset(preset);
                RebuildAllSections();
            };
            builtInPresets.Children.Add(btn);
        }

        LayoutShapeAndPresetsPanel.Children.Add(builtInPresets);

        Grid saveRow = new() { Margin = new Thickness(0, 2, 0, 4) };
        saveRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        saveRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        TextBox presetNameBox = new()
        {
            Padding = new Thickness(8, 5, 8, 5),
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "Name for your custom layout preset",
        };
        presetNameBox.SetResourceReference(TextBox.BackgroundProperty, "BgControlBrush");
        presetNameBox.SetResourceReference(TextBox.ForegroundProperty, "TextPrimaryBrush");
        presetNameBox.SetResourceReference(TextBox.BorderBrushProperty, "BorderSubtleBrush");
        Grid.SetColumn(presetNameBox, 0);
        saveRow.Children.Add(presetNameBox);

        Button savePresetBtn = new()
        {
            Content = "Save Preset",
            Margin = new Thickness(8, 0, 0, 0),
            Padding = new Thickness(12, 5, 12, 5),
            Style = (Style)Resources["ActionButtonStyle"],
        };
        savePresetBtn.Click += (_, _) =>
        {
            _vm.SaveCustomLayoutPreset(presetNameBox.Text);
            RebuildLayoutShapeAndPresets();
        };
        Grid.SetColumn(savePresetBtn, 1);
        saveRow.Children.Add(savePresetBtn);
        LayoutShapeAndPresetsPanel.Children.Add(saveRow);

        if (cfg.Layout.SavedPresets.Count > 0)
        {
            WrapPanel savedWrap = new() { Margin = new Thickness(0, 6, 0, 0) };
            for (int i = 0; i < cfg.Layout.SavedPresets.Count; i++)
            {
                SavedLayoutPreset saved = cfg.Layout.SavedPresets[i];
                Border chip = new()
                {
                    CornerRadius = new CornerRadius(6),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(8, 4, 6, 4),
                    Margin = new Thickness(0, 0, 6, 4),
                };
                chip.SetResourceReference(Border.BackgroundProperty, "BgControlBrush");
                chip.SetResourceReference(Border.BorderBrushProperty, "BorderSubtleBrush");

                StackPanel chipStack = new() { Orientation = Orientation.Horizontal };
                Button applyBtn = new()
                {
                    Content = saved.Name,
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    Cursor = Cursors.Hand,
                    Padding = new Thickness(0, 0, 6, 0),
                };
                applyBtn.SetResourceReference(Button.ForegroundProperty, "TextPrimaryBrush");
                applyBtn.Click += (_, _) =>
                {
                    _vm.ApplySavedLayoutPreset(saved);
                    RebuildAllSections();
                };
                chipStack.Children.Add(applyBtn);

                Button delBtn = new()
                {
                    Content = "×",
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    Cursor = Cursors.Hand,
                    FontWeight = FontWeights.Bold,
                    Padding = new Thickness(2, 0, 2, 0),
                };
                delBtn.SetResourceReference(Button.ForegroundProperty, "DangerBrush");
                delBtn.Click += (_, _) =>
                {
                    _vm.DeleteSavedLayoutPreset(saved.Id);
                    RebuildLayoutShapeAndPresets();
                };
                chipStack.Children.Add(delBtn);

                chip.Child = chipStack;
                savedWrap.Children.Add(chip);
            }

            LayoutShapeAndPresetsPanel.Children.Add(savedWrap);
        }
    }

    private static void UniformGridLikeWrapPanel(StackPanel host, FrameworkElement[] cards)
    {
        Grid grid = new() { Margin = new Thickness(0, 0, 0, 10) };
        for (int i = 0; i < cards.Length; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            if (i < cards.Length - 1)
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            }

            Grid.SetColumn(cards[i], i * 2);
            grid.Children.Add(cards[i]);
        }

        host.Children.Add(grid);
    }

    private Border BuildShapeCard(string title, string subtitle, BarShapeMode mode, BarShapeMode activeMode)
    {
        bool active = mode == activeMode;
        Border card = new()
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(active ? 1.5 : 1),
            Padding = new Thickness(10, 9, 10, 9),
            Cursor = Cursors.Hand,
        };
        card.SetResourceReference(Border.BackgroundProperty, active ? "AccentSoftBrush" : "BgControlBrush");
        card.SetResourceReference(Border.BorderBrushProperty, active ? "AccentBrush" : "BorderSubtleBrush");

        StackPanel stack = new();
        Border preview = new()
        {
            Height = 16,
            Margin = new Thickness(0, 0, 0, 6),
            CornerRadius = mode switch
            {
                BarShapeMode.DockedBar => new CornerRadius(2),
                BarShapeMode.TopNotch => new CornerRadius(0, 0, 8, 8),
                _ => new CornerRadius(8),
            },
            BorderThickness = new Thickness(1),
            HorizontalAlignment = mode == BarShapeMode.DockedBar ? HorizontalAlignment.Stretch : HorizontalAlignment.Center,
            Width = mode == BarShapeMode.DockedBar ? double.NaN : (mode == BarShapeMode.SegmentedIslands ? 92 : 76),
        };
        preview.SetResourceReference(Border.BorderBrushProperty, active ? "AccentBrush" : "TextSecondaryBrush");
        if (mode == BarShapeMode.SegmentedIslands)
        {
            preview.BorderThickness = new Thickness(0);
            StackPanel islands = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            for (int k = 0; k < 3; k++)
            {
                Border pill = new()
                {
                    Width = k == 1 ? 30 : 22,
                    Height = 12,
                    CornerRadius = new CornerRadius(6),
                    BorderThickness = new Thickness(1),
                    Margin = new Thickness(2, 0, 2, 0),
                };
                pill.SetResourceReference(Border.BorderBrushProperty, active ? "AccentBrush" : "TextSecondaryBrush");
                islands.Children.Add(pill);
            }

            preview.Child = islands;
        }

        stack.Children.Add(preview);
        TextBlock titleBlock = new() { Text = title, FontSize = 11.5, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
        titleBlock.SetResourceReference(TextBlock.ForegroundProperty, active ? "AccentBrush" : "TextPrimaryBrush");
        stack.Children.Add(titleBlock);

        TextBlock subBlock = new() { Text = subtitle, FontSize = 10, HorizontalAlignment = HorizontalAlignment.Center };
        subBlock.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        stack.Children.Add(subBlock);

        card.Child = stack;
        card.MouseLeftButtonUp += (_, _) =>
        {
            _vm.UpdateDraft(c => c with
            {
                General = c.General with
                {
                    ShapeMode = mode,
                    AnchorMode = mode == BarShapeMode.DockedBar ? BarAnchorMode.DockedAppBar : BarAnchorMode.FloatingPill,
                },
            }, saveImmediately: true);
            RebuildLayoutShapeAndPresets();
        };
        return card;
    }

    private CheckBox BuildCompactCheck(string label, bool isChecked, Action<bool> onChanged)
    {
        CheckBox box = new()
        {
            Content = label,
            IsChecked = isChecked,
            Margin = new Thickness(0, 0, 14, 4),
            VerticalAlignment = VerticalAlignment.Center,
        };
        box.SetResourceReference(CheckBox.ForegroundProperty, "TextPrimaryBrush");
        box.Checked += (_, _) =>
        {
            if (!_suppressUiEvents)
            {
                onChanged(true);
            }
        };
        box.Unchecked += (_, _) =>
        {
            if (!_suppressUiEvents)
            {
                onChanged(false);
            }
        };
        return box;
    }

    private void PopulateZonePanel(StackPanel panel, LayoutZone zone)
    {
        panel.Children.Clear();
        IReadOnlyList<string> ids = _vm.GetZoneIds(zone);

        if (ids.Count == 0)
        {
            panel.Children.Add(new TextBlock
            {
                Text = "Drop a Rune here",
                FontSize = 11.5,
                Margin = new Thickness(4, 18, 4, 18),
                HorizontalAlignment = HorizontalAlignment.Center,
            });
            ((TextBlock)panel.Children[0]).SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            return;
        }

        for (int i = 0; i < ids.Count; i++)
        {
            panel.Children.Add(BuildZoneRuneCard(ids[i], zone, i, ids.Count));
        }
    }

    private Border BuildZoneRuneCard(string runeId, LayoutZone zone, int index, int count)
    {
        RuneDescriptor desc = _vm.GetDescriptor(runeId);
        bool isSelected = string.Equals(_selectedRuneId, runeId, StringComparison.OrdinalIgnoreCase);

        Border card = new()
        {
            CornerRadius = new CornerRadius(7),
            BorderThickness = new Thickness(isSelected ? 1.5 : 1),
            Padding = new Thickness(9, 7, 9, 7),
            Margin = new Thickness(0, 0, 0, 7),
            Cursor = Cursors.Hand,
            AllowDrop = true,
            Tag = new Tuple<string, LayoutZone, int>(runeId, zone, index),
        };
        card.SetResourceReference(Border.BackgroundProperty, isSelected ? "AccentSoftBrush" : "BgControlBrush");
        card.SetResourceReference(Border.BorderBrushProperty, isSelected ? "AccentBrush" : "BorderSubtleBrush");

        card.PreviewMouseLeftButtonDown += OnRuneCardMouseDown;
        card.PreviewMouseMove += OnRuneCardMouseMove;
        card.DragOver += OnZoneDragOver;
        card.Drop += OnRuneCardDrop;

        StackPanel stack = new();
        TextBlock title = new()
        {
            Text = desc.DisplayName,
            FontWeight = FontWeights.SemiBold,
            FontSize = 12.5,
        };
        title.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        stack.Children.Add(title);

        TextBlock idLabel = new()
        {
            Text = runeId,
            FontSize = 10.5,
            Margin = new Thickness(0, 1, 0, 6),
        };
        idLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        stack.Children.Add(idLabel);

        WrapPanel controls = new();
        controls.Children.Add(BuildMiniButton("▲", "Move up", index > 0, () => _vm.MoveRuneOrder(runeId, -1)));
        controls.Children.Add(BuildMiniButton("▼", "Move down", index < count - 1, () => _vm.MoveRuneOrder(runeId, +1)));
        if (zone != LayoutZone.Left)
        {
            controls.Children.Add(BuildMiniButton("L", "Move to Left zone", true, () => _vm.MoveRuneToZone(runeId, LayoutZone.Left)));
        }

        if (zone != LayoutZone.Center)
        {
            controls.Children.Add(BuildMiniButton("C", "Move to Center zone", true, () => _vm.MoveRuneToZone(runeId, LayoutZone.Center)));
        }

        if (zone != LayoutZone.Right)
        {
            controls.Children.Add(BuildMiniButton("R", "Move to Right zone", true, () => _vm.MoveRuneToZone(runeId, LayoutZone.Right)));
        }

        stack.Children.Add(controls);
        card.Child = stack;
        return card;
    }

    private Button BuildMiniButton(string content, string tooltip, bool enabled, Action onClick)
    {
        Button btn = new()
        {
            Content = content,
            ToolTip = tooltip,
            IsEnabled = enabled,
            FontSize = 10.5,
            Padding = new Thickness(6, 2, 6, 2),
            Margin = new Thickness(0, 0, 4, 0),
            Cursor = Cursors.Hand,
            Style = (Style)Resources["ActionButtonStyle"],
        };
        btn.Click += (_, _) =>
        {
            onClick();
            RebuildLayoutSection();
        };
        return btn;
    }

    private Grid BuildInstalledRuneRow(RuneDescriptor rune)
    {
        bool enabled = _vm.IsRuneEnabled(rune.Id);
        bool selected = string.Equals(_selectedRuneId, rune.Id, StringComparison.OrdinalIgnoreCase);

        Grid row = new() { Margin = new Thickness(0, 0, 0, 8) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        StackPanel info = new() { VerticalAlignment = VerticalAlignment.Center };
        WrapPanel titleRow = new() { VerticalAlignment = VerticalAlignment.Center };
        TextBlock name = new() { Text = $"{rune.DisplayName}  ({rune.Id})", FontWeight = FontWeights.SemiBold, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
        name.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        titleRow.Children.Add(name);

        if (rune.IsExternal)
        {
            Border externalBadge = new()
            {
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(5, 1, 5, 1),
                Margin = new Thickness(7, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            externalBadge.SetResourceReference(Border.BackgroundProperty, "AccentSoftBrush");
            TextBlock badgeText = new() { Text = "External", FontSize = 10, FontWeight = FontWeights.SemiBold };
            badgeText.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
            externalBadge.Child = badgeText;
            titleRow.Children.Add(externalBadge);

            if (rune.Status is PluginLoadStatus.Faulted or PluginLoadStatus.Incompatible)
            {
                Border faultBadge = new()
                {
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(5, 1, 5, 1),
                    Margin = new Thickness(5, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    ToolTip = rune.ErrorMessage,
                };
                faultBadge.SetResourceReference(Border.BackgroundProperty, "BgControlBrush");
                TextBlock faultText = new() { Text = rune.Status == PluginLoadStatus.Incompatible ? "Incompatible" : "Faulted", FontSize = 10, FontWeight = FontWeights.SemiBold };
                faultText.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");
                faultBadge.Child = faultText;
                titleRow.Children.Add(faultBadge);
            }
        }

        info.Children.Add(titleRow);

        string subtitleText = rune.IsExternal
            ? $"v{rune.Version} · {rune.Author}{(string.IsNullOrWhiteSpace(rune.Description) ? string.Empty : $" — {rune.Description}")}"
            : rune.Description;
        TextBlock desc = new() { Text = subtitleText, FontSize = 11.5, TextWrapping = TextWrapping.Wrap };
        desc.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        info.Children.Add(desc);

        if (rune.IsExternal && !string.IsNullOrWhiteSpace(rune.ErrorMessage))
        {
            TextBlock err = new() { Text = rune.ErrorMessage, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
            err.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");
            info.Children.Add(err);
        }

        Grid.SetColumn(info, 0);
        row.Children.Add(info);

        Button settingsBtn = new()
        {
            Content = selected ? "Editing" : "Settings",
            Margin = new Thickness(12, 0, 8, 0),
            Padding = new Thickness(10, 4, 10, 4),
            Style = (Style)Resources["ActionButtonStyle"],
        };
        settingsBtn.Click += (_, _) =>
        {
            _selectedRuneId = rune.Id;
            RebuildLayoutSection();
        };
        Grid.SetColumn(settingsBtn, 1);
        row.Children.Add(settingsBtn);

        CheckBox toggle = new()
        {
            Content = "Enabled",
            IsChecked = enabled,
            VerticalAlignment = VerticalAlignment.Center,
        };
        toggle.SetResourceReference(CheckBox.ForegroundProperty, "TextPrimaryBrush");
        toggle.Checked += (_, _) =>
        {
            if (_suppressUiEvents)
            {
                return;
            }

            _vm.SetRuneEnabled(rune.Id, true);
            RebuildLayoutSection();
        };
        toggle.Unchecked += (_, _) =>
        {
            if (_suppressUiEvents)
            {
                return;
            }

            _vm.SetRuneEnabled(rune.Id, false);
            RebuildLayoutSection();
        };
        Grid.SetColumn(toggle, 2);
        row.Children.Add(toggle);

        return row;
    }

    private void RebuildSelectedRuneSettings()
    {
        RuneDescriptor desc = _vm.GetDescriptor(_selectedRuneId);
        SelectedRuneSettingsTitle.Text = $"{desc.DisplayName} Settings";
        SelectedRuneSettingsPanel.Children.Clear();

        if (desc.IsExternal)
        {
            RebuildExternalPluginSettings(desc);
            return;
        }

        RunicConfig cfg = _vm.Draft;
        switch (_selectedRuneId)
        {
            case "runic.clock":
                SelectedRuneSettingsPanel.Children.Add(BuildToggleRow("Show seconds", "Wake once per second instead of once per minute.", cfg.Modules.Settings.Clock.ShowSeconds,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Clock = c.Modules.Settings.Clock with { ShowSeconds = val } } } }, saveImmediately: true)));
                SelectedRuneSettingsPanel.Children.Add(BuildToggleRow("Use 24-hour format", "Display HH:mm instead of 12-hour AM/PM.", cfg.Modules.Settings.Clock.Use24Hour,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Clock = c.Modules.Settings.Clock with { Use24Hour = val } } } }, saveImmediately: true)));
                SelectedRuneSettingsPanel.Children.Add(BuildToggleRow("Show date prefix", "Display short weekday and day beside the clock.", cfg.Modules.Settings.Clock.ShowDate,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Clock = c.Modules.Settings.Clock with { ShowDate = val } } } }, saveImmediately: true)));
                AddWorldClockToggle("Pin UTC", "Coordinated Universal Time", "UTC", "UTC", cfg);
                AddWorldClockToggle("Pin IST (India)", "India Standard Time", "IST", "India Standard Time", cfg);
                AddWorldClockToggle("Pin EST (New York)", "Eastern Standard Time", "NYC", "Eastern Standard Time", cfg);
                AddWorldClockToggle("Pin PST (Pacific)", "Pacific Standard Time", "LAX", "Pacific Standard Time", cfg);
                AddWorldClockToggle("Pin JST (Tokyo)", "Japan Standard Time", "TYO", "Tokyo Standard Time", cfg);
                break;

            case "runic.system":
                SelectedRuneSettingsPanel.Children.Add(BuildSliderRow("Volume scroll step", cfg.Modules.Settings.System.VolumeScrollStepPercent, 1, 20, 1, "%", isInt: true,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { System = c.Modules.Settings.System with { VolumeScrollStepPercent = (int)Math.Round(val) } } } })));
                SelectedRuneSettingsPanel.Children.Add(BuildStringRow("Mic mute hotkey", cfg.Modules.Settings.System.MicMuteHotkey,
                    text => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { System = c.Modules.Settings.System with { MicMuteHotkey = text.Trim() } } } })));
                SelectedRuneSettingsPanel.Children.Add(BuildToggleRow("Show brightness control", "Display a monitor brightness slider when WMI or DDC/CI is supported.", cfg.Modules.Settings.System.ShowBrightnessControl,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { System = c.Modules.Settings.System with { ShowBrightnessControl = val } } } }, saveImmediately: true)));
                SelectedRuneSettingsPanel.Children.Add(BuildToggleRow("Show Bluetooth battery", "List connected Bluetooth devices reporting battery percentage.", cfg.Modules.Settings.System.ShowBluetoothBattery,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { System = c.Modules.Settings.System with { ShowBluetoothBattery = val } } } }, saveImmediately: true)));
                SelectedRuneSettingsPanel.Children.Add(BuildSliderRow("Low battery alert", cfg.Modules.Settings.System.LowBatteryAlertPercent, 5, 50, 5, "%", isInt: true,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { System = c.Modules.Settings.System with { LowBatteryAlertPercent = (int)Math.Round(val) } } } })));
                SelectedRuneSettingsPanel.Children.Add(BuildToggleRow("Show power actions", "Show Lock, Sleep, Theme, Night Light, Restart, and Shut Down tiles.", cfg.Modules.Settings.System.ShowPowerActions,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { System = c.Modules.Settings.System with { ShowPowerActions = val } } } }, saveImmediately: true)));
                SelectedRuneSettingsPanel.Children.Add(BuildToggleRow("Show system details", "Display OS version, build, uptime, CPU cores, and RAM footer.", cfg.Modules.Settings.System.ShowSystemDetails,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { System = c.Modules.Settings.System with { ShowSystemDetails = val } } } }, saveImmediately: true)));
                break;

            case "runic.media":
                SelectedRuneSettingsPanel.Children.Add(BuildSliderRow("Max pill width", cfg.Modules.Settings.Media.MaxWidthDip, 100, 480, 4, "DIP", isInt: true,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Media = c.Modules.Settings.Media with { MaxWidthDip = (float)Math.Round(val) } } } })));
                SelectedRuneSettingsPanel.Children.Add(BuildToggleRow("Notify on track change", "Pulse a brief center alert when playback switches tracks.", cfg.Modules.Settings.Media.NotifyOnTrackChange,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Media = c.Modules.Settings.Media with { NotifyOnTrackChange = val } } } }, saveImmediately: true)));
                SelectedRuneSettingsPanel.Children.Add(BuildToggleRow("Album-art cover glow", "Extract a subtle accent glow once per track change from album art.", cfg.Modules.Settings.Media.EnableCoverGlow,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Media = c.Modules.Settings.Media with { EnableCoverGlow = val } } } }, saveImmediately: true)));
                SelectedRuneSettingsPanel.Children.Add(BuildToggleRow("Inline progress hairline", "Show a 2px progress bar along the bottom edge while playing.", cfg.Modules.Settings.Media.ShowProgressHairline,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Media = c.Modules.Settings.Media with { ShowProgressHairline = val } } } }, saveImmediately: true)));
                SelectedRuneSettingsPanel.Children.Add(BuildToggleRow("Synced lyrics (LRCLIB)", "Lazily fetch synced lyrics when the Now Playing popover is opened.", cfg.Modules.Settings.Media.EnableLyrics,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Media = c.Modules.Settings.Media with { EnableLyrics = val } } } }, saveImmediately: true)));
                SelectedRuneSettingsPanel.Children.Add(BuildToggleRow("Visualizer bar row", "Show audio spectrum bars (idle baseline while using managed stub).", cfg.Modules.Settings.Media.EnableVisualizer,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Media = c.Modules.Settings.Media with { EnableVisualizer = val } } } }, saveImmediately: true)));
                SelectedRuneSettingsPanel.Children.Add(BuildToggleRow("Show call timer", "Display elapsed call time and mic mute toggle when mic is active.", cfg.Modules.Settings.Media.ShowCallTimer,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Media = c.Modules.Settings.Media with { ShowCallTimer = val } } } }, saveImmediately: true)));
                SelectedRuneSettingsPanel.Children.Add(BuildChoiceRow("Audio effect preset",
                    [("Flat", "Flat"), ("Bass Boost", "BassBoost"), ("Vocal Clarity", "VocalClarity"), ("Balanced", "Balanced")],
                    cfg.Modules.Settings.Media.AudioEffectPreset,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Media = c.Modules.Settings.Media with { AudioEffectPreset = val } } } }, saveImmediately: true),
                    rebuildLayout: true));
                break;

            case "runic.activewindow":
                SelectedRuneSettingsPanel.Children.Add(BuildSliderRow("Max width", cfg.Modules.Settings.ActiveWindow.MaxWidthDip, 80, 600, 10, "DIP", isInt: true,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { ActiveWindow = c.Modules.Settings.ActiveWindow with { MaxWidthDip = (float)Math.Round(val) } } } })));
                SelectedRuneSettingsPanel.Children.Add(BuildToggleRow("Show app name only", "Hide the window title and display only the focused app name.", cfg.Modules.Settings.ActiveWindow.ShowAppNameOnly,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { ActiveWindow = c.Modules.Settings.ActiveWindow with { ShowAppNameOnly = val } } } }, saveImmediately: true)));
                break;

            case "runic.clipboard":
                SelectedRuneSettingsPanel.Children.Add(BuildSliderRow("Max history items", cfg.Modules.Settings.Clipboard.MaxItems, 5, 100, 1, "items", isInt: true,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Clipboard = c.Modules.Settings.Clipboard with { MaxItems = (int)Math.Round(val) } } } })));
                SelectedRuneSettingsPanel.Children.Add(BuildToggleRow("Capture images", "Save copied screenshots/bitmaps (capped by size and count).", cfg.Modules.Settings.Clipboard.CaptureImages,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Clipboard = c.Modules.Settings.Clipboard with { CaptureImages = val } } } }, saveImmediately: true)));
                SelectedRuneSettingsPanel.Children.Add(BuildToggleRow("Capture file paths", "Track copied Explorer file/folder lists (no file copying).", cfg.Modules.Settings.Clipboard.CaptureFiles,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Clipboard = c.Modules.Settings.Clipboard with { CaptureFiles = val } } } }, saveImmediately: true)));
                SelectedRuneSettingsPanel.Children.Add(BuildSliderRow("Max image entries", cfg.Modules.Settings.Clipboard.MaxImageEntries, 1, 20, 1, "imgs", isInt: true,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Clipboard = c.Modules.Settings.Clipboard with { MaxImageEntries = (int)Math.Round(val) } } } })));
                SelectedRuneSettingsPanel.Children.Add(BuildSliderRow("Max image size", Math.Round(cfg.Modules.Settings.Clipboard.MaxImageBytes / 1_048_576d, 1), 0.5, 8.0, 0.5, "MB", isInt: false,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Clipboard = c.Modules.Settings.Clipboard with { MaxImageBytes = (int)Math.Round(val * 1_048_576d) } } } })));
                SelectedRuneSettingsPanel.Children.Add(BuildToggleRow("Persist history to disk (DPAPI)", "Off by default for privacy. Saves DPAPI-encrypted %APPDATA%\\Runic\\clipboard-history.bin when enabled.", cfg.Modules.Settings.Clipboard.PersistToDisk,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Clipboard = c.Modules.Settings.Clipboard with { PersistToDisk = val } } } }, saveImmediately: true)));
                break;

            case "runic.fileshelf":
                SelectedRuneSettingsPanel.Children.Add(BuildSliderRow("Max shelf items", cfg.Modules.Settings.FileShelf.MaxItems, 5, 100, 1, "items", isInt: true,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { FileShelf = c.Modules.Settings.FileShelf with { MaxItems = (int)Math.Round(val) } } } })));
                SelectedRuneSettingsPanel.Children.Add(BuildToggleRow("Enable hover peek preview", "Briefly preview shelf items on hover without stealing focus.", cfg.Modules.Settings.FileShelf.EnableHoverPreview,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { FileShelf = c.Modules.Settings.FileShelf with { EnableHoverPreview = val } } } }, saveImmediately: true)));
                SelectedRuneSettingsPanel.Children.Add(BuildToggleRow("Show image thumbnails", "Lazily decode small image previews (<= 512 KB, zero copying).", cfg.Modules.Settings.FileShelf.ShowThumbnails,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { FileShelf = c.Modules.Settings.FileShelf with { ShowThumbnails = val } } } }, saveImmediately: true)));
                SelectedRuneSettingsPanel.Children.Add(BuildChoiceRow("Default sort order",
                    [("Date Added", "DateAdded"), ("Name", "Name"), ("Type", "Type")],
                    cfg.Modules.Settings.FileShelf.DefaultSort,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { FileShelf = c.Modules.Settings.FileShelf with { DefaultSort = val } } } }, saveImmediately: true),
                    rebuildLayout: true));
                break;

            case "debug.status":
                SelectedRuneSettingsPanel.Children.Add(BuildToggleRow("Show seconds", "Include seconds in the diagnostic readout.", cfg.Modules.Settings.DebugStatus.ShowSeconds,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { DebugStatus = c.Modules.Settings.DebugStatus with { ShowSeconds = val } } } }, saveImmediately: true)));
                SelectedRuneSettingsPanel.Children.Add(BuildToggleRow("Show RAM on hover", "Display working set memory when hovered.", cfg.Modules.Settings.DebugStatus.ShowRamOnHover,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { DebugStatus = c.Modules.Settings.DebugStatus with { ShowRamOnHover = val } } } }, saveImmediately: true)));
                SelectedRuneSettingsPanel.Children.Add(BuildToggleRow("Show FPS on hover", "Display scheduler frame rate when hovered.", cfg.Modules.Settings.DebugStatus.ShowFpsOnHover,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { DebugStatus = c.Modules.Settings.DebugStatus with { ShowFpsOnHover = val } } } }, saveImmediately: true)));
                SelectedRuneSettingsPanel.Children.Add(BuildSliderRow("Sample interval", cfg.Modules.Settings.DebugStatus.SampleIntervalMs, 250, 10000, 250, "ms", isInt: true,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { DebugStatus = c.Modules.Settings.DebugStatus with { SampleIntervalMs = (int)Math.Round(val) } } } })));
                break;

            case "runic.stats":
                SelectedRuneSettingsPanel.Children.Add(BuildSliderRow("Sample interval", cfg.Modules.Settings.Stats.SampleIntervalMs, 500, 10000, 250, "ms", isInt: true,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Stats = c.Modules.Settings.Stats with { SampleIntervalMs = (int)Math.Round(val) } } } })));
                SelectedRuneSettingsPanel.Children.Add(BuildToggleRow("Show RAM", "Display memory usage in the bar pill.", cfg.Modules.Settings.Stats.ShowRam,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Stats = c.Modules.Settings.Stats with { ShowRam = val } } } }, saveImmediately: true)));
                SelectedRuneSettingsPanel.Children.Add(BuildToggleRow("Show Disk", "Display system drive usage in the bar pill.", cfg.Modules.Settings.Stats.ShowDisk,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Stats = c.Modules.Settings.Stats with { ShowDisk = val } } } }, saveImmediately: true)));
                SelectedRuneSettingsPanel.Children.Add(BuildToggleRow("Show Network", "Display live download/upload throughput.", cfg.Modules.Settings.Stats.ShowNetwork,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Stats = c.Modules.Settings.Stats with { ShowNetwork = val } } } }, saveImmediately: true)));
                SelectedRuneSettingsPanel.Children.Add(BuildToggleRow("Show GPU", "Display GPU usage when a hardware sensor provider is active.", cfg.Modules.Settings.Stats.ShowGpu,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Stats = c.Modules.Settings.Stats with { ShowGpu = val } } } }, saveImmediately: true)));
                SelectedRuneSettingsPanel.Children.Add(BuildToggleRow("Show Temperatures", "Display CPU/GPU temps when a hardware sensor provider is active.", cfg.Modules.Settings.Stats.ShowTemps,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Stats = c.Modules.Settings.Stats with { ShowTemps = val } } } }, saveImmediately: true)));
                break;

            case "runic.weather":
                SelectedRuneSettingsPanel.Children.Add(BuildStringRow("Location name", cfg.Modules.Settings.Weather.LocationName,
                    text => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Weather = c.Modules.Settings.Weather with { LocationName = text.Trim() } } } })));
                SelectedRuneSettingsPanel.Children.Add(BuildStringRow("Latitude", cfg.Modules.Settings.Weather.Latitude.ToString("0.####", CultureInfo.InvariantCulture),
                    text =>
                    {
                        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double lat))
                        {
                            _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Weather = c.Modules.Settings.Weather with { Latitude = Math.Clamp(lat, -90d, 90d) } } } });
                        }
                    }));
                SelectedRuneSettingsPanel.Children.Add(BuildStringRow("Longitude", cfg.Modules.Settings.Weather.Longitude.ToString("0.####", CultureInfo.InvariantCulture),
                    text =>
                    {
                        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double lon))
                        {
                            _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Weather = c.Modules.Settings.Weather with { Longitude = Math.Clamp(lon, -180d, 180d) } } } });
                        }
                    }));
                SelectedRuneSettingsPanel.Children.Add(BuildToggleRow("Use Celsius (°C)", "Turn off to display temperatures in Fahrenheit (°F).", cfg.Modules.Settings.Weather.UseCelsius,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Weather = c.Modules.Settings.Weather with { UseCelsius = val } } } }, saveImmediately: true)));
                SelectedRuneSettingsPanel.Children.Add(BuildSliderRow("Refresh interval", cfg.Modules.Settings.Weather.RefreshMinutes, 10, 180, 5, "min", isInt: true,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Weather = c.Modules.Settings.Weather with { RefreshMinutes = (int)Math.Round(val) } } } })));
                break;

            case "runic.timer":
                SelectedRuneSettingsPanel.Children.Add(BuildSliderRow("Focus duration", cfg.Modules.Settings.Timer.FocusMinutes, 1, 180, 1, "min", isInt: true,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Timer = c.Modules.Settings.Timer with { FocusMinutes = (int)Math.Round(val) } } } })));
                SelectedRuneSettingsPanel.Children.Add(BuildSliderRow("Short break", cfg.Modules.Settings.Timer.ShortBreakMinutes, 1, 60, 1, "min", isInt: true,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Timer = c.Modules.Settings.Timer with { ShortBreakMinutes = (int)Math.Round(val) } } } })));
                SelectedRuneSettingsPanel.Children.Add(BuildSliderRow("Long break", cfg.Modules.Settings.Timer.LongBreakMinutes, 1, 90, 1, "min", isInt: true,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Timer = c.Modules.Settings.Timer with { LongBreakMinutes = (int)Math.Round(val) } } } })));
                SelectedRuneSettingsPanel.Children.Add(BuildToggleRow("Alert on completion", "Show a center-zone alert when the countdown finishes.", cfg.Modules.Settings.Timer.NotifyOnComplete,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Timer = c.Modules.Settings.Timer with { NotifyOnComplete = val } } } }, saveImmediately: true)));
                break;

            case "runic.tasks":
                SelectedRuneSettingsPanel.Children.Add(BuildToggleRow("Notify due reminders", "Trigger an alert when a task reminder expires.", cfg.Modules.Settings.Tasks.NotifyDueReminders,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Tasks = c.Modules.Settings.Tasks with { NotifyDueReminders = val } } } }, saveImmediately: true)));
                SelectedRuneSettingsPanel.Children.Add(BuildSliderRow("Default snooze", cfg.Modules.Settings.Tasks.DefaultSnoozeMinutes, 1, 120, 1, "min", isInt: true,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Tasks = c.Modules.Settings.Tasks with { DefaultSnoozeMinutes = (int)Math.Round(val) } } } })));
                break;

            case "runic.notes":
                SelectedRuneSettingsPanel.Children.Add(BuildSliderRow("Max length", cfg.Modules.Settings.Notes.MaxLength, 500, 64000, 500, "chars", isInt: true,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Notes = c.Modules.Settings.Notes with { MaxLength = (int)Math.Round(val) } } } })));
                break;

            case "runic.search":
                SelectedRuneSettingsPanel.Children.Add(BuildStringRow("Global hotkey", cfg.Modules.Settings.Search.Hotkey,
                    text => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Search = c.Modules.Settings.Search with { Hotkey = text.Trim() } } } })));
                SelectedRuneSettingsPanel.Children.Add(BuildSliderRow("Max results", cfg.Modules.Settings.Search.MaxResults, 3, 20, 1, "items", isInt: true,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Search = c.Modules.Settings.Search with { MaxResults = (int)Math.Round(val) } } } })));
                SelectedRuneSettingsPanel.Children.Add(BuildToggleRow("Include Start Menu apps", "Index installed .lnk shortcuts from Start Menu folders.", cfg.Modules.Settings.Search.IncludeStartMenu,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Search = c.Modules.Settings.Search with { IncludeStartMenu = val } } } }, saveImmediately: true)));
                SelectedRuneSettingsPanel.Children.Add(BuildToggleRow("Include recent items", "Include File Shelf and clipboard snippets in search results.", cfg.Modules.Settings.Search.IncludeRecentItems,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Search = c.Modules.Settings.Search with { IncludeRecentItems = val } } } }, saveImmediately: true)));
                break;

            case "runic.aiagent":
                SelectedRuneSettingsPanel.Children.Add(BuildStringRow("Status JSON path", cfg.Modules.Settings.AiAgent.StatusFilePath,
                    text => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { AiAgent = c.Modules.Settings.AiAgent with { StatusFilePath = text.Trim() } } } })));
                SelectedRuneSettingsPanel.Children.Add(BuildToggleRow("Show status label", "Display the short status text beside the indicator dot.", cfg.Modules.Settings.AiAgent.ShowLabel,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { AiAgent = c.Modules.Settings.AiAgent with { ShowLabel = val } } } }, saveImmediately: true)));
                break;

            case "runic.servers":
                SelectedRuneSettingsPanel.Children.Add(BuildStringRow("Watched ports (CSV)", cfg.Modules.Settings.Servers.PortsCsv,
                    text => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Servers = c.Modules.Settings.Servers with { PortsCsv = text.Trim() } } } })));
                SelectedRuneSettingsPanel.Children.Add(BuildSliderRow("Auto-refresh interval", cfg.Modules.Settings.Servers.AutoRefreshSeconds, 0, 60, 5, "s", isInt: true,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Servers = c.Modules.Settings.Servers with { AutoRefreshSeconds = (int)Math.Round(val) } } } })));
                break;

            case "runic.capture":
                SelectedRuneSettingsPanel.Children.Add(BuildStringRow("Record hotkey", cfg.Modules.Settings.Capture.RecordHotkey,
                    text => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Capture = c.Modules.Settings.Capture with { RecordHotkey = text.Trim() } } } })));
                break;

            case "runic.notifications":
                SelectedRuneSettingsPanel.Children.Add(BuildSliderRow("Max stored items", cfg.Modules.Settings.Notifications.MaxItems, 5, 200, 5, "items", isInt: true,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Notifications = c.Modules.Settings.Notifications with { MaxItems = (int)Math.Round(val) } } } })));
                SelectedRuneSettingsPanel.Children.Add(BuildToggleRow("Show unread badge", "Show a count/dot badge when unread alerts are waiting.", cfg.Modules.Settings.Notifications.ShowUnreadBadge,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Notifications = c.Modules.Settings.Notifications with { ShowUnreadBadge = val } } } }, saveImmediately: true)));
                break;

            case "runic.power":
                SelectedRuneSettingsPanel.Children.Add(BuildToggleRow("Show Hibernate", "Include Hibernate in the power pill popover.", cfg.Modules.Settings.Power.ShowHibernate,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Power = c.Modules.Settings.Power with { ShowHibernate = val } } } }, saveImmediately: true)));
                SelectedRuneSettingsPanel.Children.Add(BuildToggleRow("Show Sign Out", "Include Sign Out (with confirm guard) in the power popover.", cfg.Modules.Settings.Power.ShowSignOut,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Power = c.Modules.Settings.Power with { ShowSignOut = val } } } }, saveImmediately: true)));
                break;
        }
    }

    private void AddWorldClockToggle(string title, string description, string shortLabel, string timeZoneId, RunicConfig cfg)
    {
        bool pinned = cfg.Modules.Settings.Clock.WorldClocks.Any(w =>
            string.Equals(w.TimeZoneId, timeZoneId, StringComparison.OrdinalIgnoreCase));

        SelectedRuneSettingsPanel.Children.Add(BuildToggleRow(title, description, pinned, val =>
        {
            _vm.UpdateDraft(c =>
            {
                List<WorldClockPinConfig> list = [.. c.Modules.Settings.Clock.WorldClocks];
                int idx = list.FindIndex(w => string.Equals(w.TimeZoneId, timeZoneId, StringComparison.OrdinalIgnoreCase));
                if (val && idx < 0)
                {
                    list.Add(new WorldClockPinConfig { Label = shortLabel, TimeZoneId = timeZoneId });
                }
                else if (!val && idx >= 0)
                {
                    list.RemoveAt(idx);
                }

                return c with
                {
                    Modules = c.Modules with
                    {
                        Settings = c.Modules.Settings with
                        {
                            Clock = c.Modules.Settings.Clock with { WorldClocks = list },
                        },
                    },
                };
            }, saveImmediately: true);
        }));
    }

    private void RebuildExternalPluginSettings(RuneDescriptor plugin)
    {
        IReadOnlyList<PluginSettingDescriptor>? schema = plugin.SettingsSchema;
        if (schema is null || schema.Count == 0)
        {
            TextBlock empty = new() { Text = "This plugin does not expose configurable settings.", FontSize = 12 };
            empty.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            SelectedRuneSettingsPanel.Children.Add(empty);
            return;
        }

        for (int i = 0; i < schema.Count; i++)
        {
            PluginSettingDescriptor field = schema[i];
            if (string.IsNullOrWhiteSpace(field.Key))
            {
                continue;
            }

            string label = string.IsNullOrWhiteSpace(field.Label) ? field.Key : field.Label;
            string current = _vm.GetPluginSettingValue(plugin.Id, field);

            switch (field.Kind)
            {
                case PluginSettingKind.Bool:
                    bool boolVal = bool.TryParse(current, out bool parsedBool) && parsedBool;
                    SelectedRuneSettingsPanel.Children.Add(BuildToggleRow(
                        label,
                        field.Description ?? string.Empty,
                        boolVal,
                        v => _vm.SetPluginSettingValue(plugin.Id, field.Key, v ? "true" : "false", saveImmediately: true)));
                    break;

                case PluginSettingKind.Int:
                    double intMin = field.Min ?? 0;
                    double intMax = field.Max ?? 100;
                    double intStep = Math.Max(1, field.Step ?? 1);
                    double intVal = double.TryParse(current, NumberStyles.Float, CultureInfo.InvariantCulture, out double pi) ? pi : intMin;
                    SelectedRuneSettingsPanel.Children.Add(BuildSliderRow(
                        label,
                        intVal,
                        intMin,
                        intMax,
                        intStep,
                        string.Empty,
                        isInt: true,
                        v => _vm.SetPluginSettingValue(plugin.Id, field.Key, ((int)Math.Round(v)).ToString(CultureInfo.InvariantCulture))));
                    break;

                case PluginSettingKind.Float:
                    double fltMin = field.Min ?? 0;
                    double fltMax = field.Max ?? 100;
                    double fltStep = Math.Max(0.01, field.Step ?? 0.5);
                    double fltVal = double.TryParse(current, NumberStyles.Float, CultureInfo.InvariantCulture, out double pf) ? pf : fltMin;
                    SelectedRuneSettingsPanel.Children.Add(BuildSliderRow(
                        label,
                        fltVal,
                        fltMin,
                        fltMax,
                        fltStep,
                        string.Empty,
                        isInt: false,
                        v => _vm.SetPluginSettingValue(plugin.Id, field.Key, v.ToString("0.##", CultureInfo.InvariantCulture))));
                    break;

                case PluginSettingKind.Color:
                    SelectedRuneSettingsPanel.Children.Add(BuildHexColorRow(
                        label,
                        string.IsNullOrWhiteSpace(current) ? "#6CA6FF" : current,
                        hex => _vm.SetPluginSettingValue(plugin.Id, field.Key, hex)));
                    break;

                default:
                    SelectedRuneSettingsPanel.Children.Add(BuildStringRow(
                        label,
                        current,
                        text => _vm.SetPluginSettingValue(plugin.Id, field.Key, text)));
                    break;
            }
        }
    }

    private Grid BuildStringRow(string label, string initialValue, Action<string> onChanged)
    {
        Grid grid = new() { Margin = new Thickness(0, 0, 0, 9) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(175) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        TextBlock title = new() { Text = label, VerticalAlignment = VerticalAlignment.Center, FontSize = 12.5 };
        title.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        Grid.SetColumn(title, 0);
        grid.Children.Add(title);

        TextBox box = new()
        {
            Text = initialValue,
            Padding = new Thickness(8, 4, 8, 4),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
        };
        box.SetResourceReference(TextBox.BackgroundProperty, "BgControlBrush");
        box.SetResourceReference(TextBox.ForegroundProperty, "TextPrimaryBrush");
        box.SetResourceReference(TextBox.BorderBrushProperty, "BorderSubtleBrush");
        box.TextChanged += (_, _) =>
        {
            if (!_suppressUiEvents)
            {
                onChanged(box.Text);
            }
        };
        Grid.SetColumn(box, 1);
        grid.Children.Add(box);
        return grid;
    }

    private void OnRuneCardMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is Border border && border.Tag is Tuple<string, LayoutZone, int> tag)
        {
            _dragStartPoint = e.GetPosition(null);
            _dragCandidateRuneId = tag.Item1;
            _selectedRuneId = tag.Item1;
        }
    }

    private void OnRuneCardMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _dragCandidateRuneId is null)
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
            DataObject data = new(RuneDragFormat, runeId);
            _ = DragDrop.DoDragDrop((DependencyObject)sender, data, DragDropEffects.Move);
        }
    }

    private void OnZoneDragOver(object sender, DragEventArgs e)
    {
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
            _selectedRuneId = runeId;
            RebuildLayoutSection();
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
            _selectedRuneId = runeId;
            RebuildLayoutSection();
            e.Handled = true;
        }
    }

    // ------------------------------------------------------------------
    // Section 2: Theme & Style
    // ------------------------------------------------------------------
    private void RebuildThemeSection()
    {
        RunicConfig cfg = _vm.Draft;

        ThemePresetPanel.Children.Clear();
        ThemePresetPanel.Children.Add(BuildCardHeading("Color Mode & Adaptive Sync"));
        string activePreset = cfg.Appearance.FollowSystemTheme
            ? "FollowSystem"
            : (string.Equals(cfg.Appearance.ThemePreset, "Light", StringComparison.OrdinalIgnoreCase) ? "Light" : "Dark");
        ThemePresetPanel.Children.Add(BuildChoiceRow("Color mode", [("Dark", "Dark"), ("Light", "Light"), ("Follow System", "FollowSystem")], activePreset,
            value =>
            {
                _vm.ApplyThemePreset(value);
                ApplyWindowTheme(_vm.IsDarkMode, _vm.Draft.Appearance.AccentHex);
                RebuildThemeSection();
            }));
        ThemePresetPanel.Children.Add(BuildToggleRow("Follow wallpaper accent", "Automatically tint Runic from the active desktop wallpaper on change.", cfg.Appearance.FollowWallpaperAccent,
            val =>
            {
                _vm.UpdateDraft(c => c with { Appearance = c.Appearance with { FollowWallpaperAccent = val } }, saveImmediately: true);
                if (val)
                {
                    _vm.RefreshAdaptiveAccent();
                }
            }));
        ThemePresetPanel.Children.Add(BuildToggleRow("Follow Windows accent", "Match Windows DWM accent color (overrides wallpaper accent).", cfg.Appearance.FollowWindowsAccent,
            val =>
            {
                _vm.UpdateDraft(c => c with { Appearance = c.Appearance with { FollowWindowsAccent = val } }, saveImmediately: true);
                if (val)
                {
                    _vm.RefreshAdaptiveAccent();
                }
            }));

        Button refreshAccentBtn = new()
        {
            Content = "Refresh Wallpaper Accent Now",
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 2, 0, 0),
            Style = (Style)Resources["ActionButtonStyle"],
        };
        refreshAccentBtn.Click += (_, _) => _vm.RefreshAdaptiveAccent();
        ThemePresetPanel.Children.Add(refreshAccentBtn);

        // 20-Theme Visual Swatch Gallery
        ThemeGalleryPanel.Children.Clear();
        ThemeGalleryPanel.Children.Add(BuildCardHeading("Theme Gallery (20 Built-In Themes)"));
        WrapPanel galleryWrap = new();
        for (int i = 0; i < ThemeCatalog.All.Count; i++)
        {
            galleryWrap.Children.Add(BuildThemeSwatchCard(ThemeCatalog.All[i], cfg.Appearance.ThemePresetId));
        }

        ThemeGalleryPanel.Children.Add(galleryWrap);

        // Multi-Stop Gradient Editor
        ThemeGradientPanel.Children.Clear();
        ThemeGradientPanel.Children.Add(BuildCardHeading("Gradient Editor"));
        GradientConfig barGrad = EnsureGradientStops(cfg.Appearance.SurfaceGradient, 3, ["#222B3D", "#141925", "#1E293B"]);
        ThemeGradientPanel.Children.Add(BuildToggleRow("Enable bar / island gradient", "Apply a multi-stop linear gradient fill across the bar and islands.", barGrad.Enabled,
            val => _vm.UpdateDraft(c => c with { Appearance = c.Appearance with { SurfaceGradient = EnsureGradientStops(c.Appearance.SurfaceGradient, 3, ["#222B3D", "#141925", "#1E293B"]) with { Enabled = val } } }, saveImmediately: true)));
        ThemeGradientPanel.Children.Add(BuildSliderRow("Bar gradient angle", barGrad.AngleDegrees, 0, 360, 5, "°", true,
            v => _vm.UpdateDraft(c => c with { Appearance = c.Appearance with { SurfaceGradient = EnsureGradientStops(c.Appearance.SurfaceGradient, 3, ["#222B3D", "#141925", "#1E293B"]) with { AngleDegrees = (float)Math.Round(v) } } })));
        ThemeGradientPanel.Children.Add(BuildHexColorRow("Bar stop 1 (start)", barGrad.Stops[0].ColorHex,
            hex => UpdateGradientStop(isSubPill: false, 0, hex)));
        ThemeGradientPanel.Children.Add(BuildHexColorRow("Bar stop 2 (mid)", barGrad.Stops[1].ColorHex,
            hex => UpdateGradientStop(isSubPill: false, 1, hex)));
        ThemeGradientPanel.Children.Add(BuildHexColorRow("Bar stop 3 (end)", barGrad.Stops[2].ColorHex,
            hex => UpdateGradientStop(isSubPill: false, 2, hex)));

        GradientConfig subGrad = EnsureGradientStops(cfg.Appearance.SubPillGradient, 2, ["#2A3346", "#1F2636"]);
        ThemeGradientPanel.Children.Add(BuildToggleRow("Enable sub-pill gradient", "Apply a linear gradient inside nested PillGroup sub-pills.", subGrad.Enabled,
            val => _vm.UpdateDraft(c => c with { Appearance = c.Appearance with { SubPillGradient = EnsureGradientStops(c.Appearance.SubPillGradient, 2, ["#2A3346", "#1F2636"]) with { Enabled = val } } }, saveImmediately: true)));
        ThemeGradientPanel.Children.Add(BuildSliderRow("Sub-pill angle", subGrad.AngleDegrees, 0, 360, 5, "°", true,
            v => _vm.UpdateDraft(c => c with { Appearance = c.Appearance with { SubPillGradient = EnsureGradientStops(c.Appearance.SubPillGradient, 2, ["#2A3346", "#1F2636"]) with { AngleDegrees = (float)Math.Round(v) } } })));
        ThemeGradientPanel.Children.Add(BuildHexColorRow("Sub-pill stop 1", subGrad.Stops[0].ColorHex,
            hex => UpdateGradientStop(isSubPill: true, 0, hex)));
        ThemeGradientPanel.Children.Add(BuildHexColorRow("Sub-pill stop 2", subGrad.Stops[1].ColorHex,
            hex => UpdateGradientStop(isSubPill: true, 1, hex)));

        // Backdrop, Sheen, Shadow & Sub-Pills
        ThemeBackdropPanel.Children.Clear();
        ThemeBackdropPanel.Children.Add(BuildCardHeading("Backdrop, Sheen & Sub-Pills"));
        ThemeBackdropPanel.Children.Add(BuildChoiceRow("Backdrop mode",
            [
                ("None", nameof(BackdropMode.None)),
                ("Frosted Noise", nameof(BackdropMode.FrostedNoise)),
                ("DWM Acrylic", nameof(BackdropMode.DwmAcrylic)),
                ("DWM Mica", nameof(BackdropMode.DwmMica)),
            ],
            cfg.Appearance.BackdropMode.ToString(),
            value =>
            {
                if (Enum.TryParse(value, out BackdropMode mode))
                {
                    _vm.UpdateDraft(c => c with { Appearance = c.Appearance with { BackdropMode = mode } }, saveImmediately: true);
                }
            }));
        ThemeBackdropPanel.Children.Add(BuildToggleRow("Specular top-edge sheen", "Adds a subtle glass reflection highlight along the top edge.", cfg.Appearance.SpecularSheenEnabled,
            val => _vm.UpdateDraft(c => c with { Appearance = c.Appearance with { SpecularSheenEnabled = val } }, saveImmediately: true)));
        ThemeBackdropPanel.Children.Add(BuildSliderRow("Shadow opacity", cfg.Appearance.ShadowOpacity, 0.0, 0.8, 0.02, "", false,
            v => _vm.UpdateDraft(c => c with { Appearance = c.Appearance with { ShadowOpacity = (float)v } })));
        ThemeBackdropPanel.Children.Add(BuildHexColorRow("Sub-pill tint", cfg.Appearance.SubPillTintHex,
            hex => _vm.UpdateDraft(c => c with { Appearance = c.Appearance with { SubPillTintHex = hex } })));
        ThemeBackdropPanel.Children.Add(BuildSliderRow("Sub-pill opacity", cfg.Appearance.SubPillOpacity, 0.0, 0.6, 0.02, "", false,
            v => _vm.UpdateDraft(c => c with { Appearance = c.Appearance with { SubPillOpacity = (float)v } })));
        ThemeBackdropPanel.Children.Add(BuildSliderRow("Sub-pill radius", cfg.Appearance.SubPillRadiusDip, 0, 24, 0.5, "DIP", false,
            v => _vm.UpdateDraft(c => c with { Appearance = c.Appearance with { SubPillRadiusDip = (float)v } })));

        // Font Presets & Custom Font Upload (.ttf/.otf)
        ThemeFontsPanel.Children.Clear();
        ThemeFontsPanel.Children.Add(BuildCardHeading("Fonts & Custom Typography"));
        IReadOnlyList<FontEntry> fonts = _vm.GetAvailableFonts();
        ComboBox fontCombo = new()
        {
            Padding = new Thickness(8, 4, 8, 4),
            MinWidth = 240,
            VerticalAlignment = VerticalAlignment.Center,
        };
        int selectedFontIndex = 0;
        for (int i = 0; i < fonts.Count; i++)
        {
            FontEntry entry = fonts[i];
            fontCombo.Items.Add(new ComboBoxItem { Content = entry.DisplayName, Tag = entry });
            bool matchesCustom = entry.IsCustom && string.Equals(entry.FilePath, cfg.Typography.CustomFontPath, StringComparison.OrdinalIgnoreCase);
            bool matchesBuiltIn = !entry.IsCustom && string.IsNullOrWhiteSpace(cfg.Typography.CustomFontPath)
                               && string.Equals(entry.FamilyName, cfg.Typography.FontFamily, StringComparison.OrdinalIgnoreCase);
            if (matchesCustom || matchesBuiltIn)
            {
                selectedFontIndex = i;
            }
        }

        if (fontCombo.Items.Count > 0)
        {
            fontCombo.SelectedIndex = selectedFontIndex;
        }

        fontCombo.SelectionChanged += (_, _) =>
        {
            if (!_suppressUiEvents && fontCombo.SelectedItem is ComboBoxItem item && item.Tag is FontEntry chosen)
            {
                _vm.SelectFontEntry(chosen);
                RebuildThemeSection();
            }
        };

        Grid fontRow = new() { Margin = new Thickness(0, 0, 0, 8) };
        fontRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        fontRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        fontRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(fontCombo, 0);
        fontRow.Children.Add(fontCombo);

        Button uploadFontBtn = new()
        {
            Content = "Upload Font (.ttf / .otf)",
            Margin = new Thickness(8, 0, 0, 0),
            Style = (Style)Resources["ActionButtonStyle"],
        };
        uploadFontBtn.Click += (_, _) => OnUploadFontClick();
        Grid.SetColumn(uploadFontBtn, 1);
        fontRow.Children.Add(uploadFontBtn);

        if (!string.IsNullOrWhiteSpace(cfg.Typography.CustomFontPath)
            && fonts.FirstOrDefault(f => f.IsCustom && string.Equals(f.FilePath, cfg.Typography.CustomFontPath, StringComparison.OrdinalIgnoreCase)) is FontEntry activeCustom)
        {
            Button removeFontBtn = new()
            {
                Content = "Remove",
                Margin = new Thickness(6, 0, 0, 0),
                Style = (Style)Resources["ActionButtonStyle"],
            };
            removeFontBtn.Click += (_, _) =>
            {
                _vm.DeleteCustomFont(activeCustom);
                RebuildThemeSection();
            };
            Grid.SetColumn(removeFontBtn, 2);
            fontRow.Children.Add(removeFontBtn);
        }

        ThemeFontsPanel.Children.Add(fontRow);

        ThemeDimensionsPanel.Children.Clear();
        ThemeDimensionsPanel.Children.Add(BuildCardHeading("Bar Dimensions & Typography"));
        ThemeDimensionsPanel.Children.Add(BuildSliderRow("Bar height", cfg.General.BarHeightDip, 24, 64, 1, "DIP", true,
            v => _vm.UpdateDraft(c => c with { General = c.General with { BarHeightDip = (float)Math.Round(v) } })));
        ThemeDimensionsPanel.Children.Add(BuildSliderRow("Top offset", cfg.General.TopOffsetDip, 0, 64, 1, "DIP", true,
            v => _vm.UpdateDraft(c => c with { General = c.General with { TopOffsetDip = (float)Math.Round(v) } })));
        ThemeDimensionsPanel.Children.Add(BuildSliderRow("Zone gap", cfg.General.ZoneGapDip, 0, 48, 1, "DIP", true,
            v => _vm.UpdateDraft(c => c with { General = c.General with { ZoneGapDip = (float)Math.Round(v) } })));
        ThemeDimensionsPanel.Children.Add(BuildSliderRow("Horizontal padding", cfg.General.HorizontalPaddingDip, 0, 64, 1, "DIP", true,
            v => _vm.UpdateDraft(c => c with { General = c.General with { HorizontalPaddingDip = (float)Math.Round(v) } })));
        ThemeDimensionsPanel.Children.Add(BuildSliderRow("Pill corner radius", cfg.Appearance.PillCornerRadiusDip, 0, 32, 0.5, "DIP", false,
            v => _vm.UpdateDraft(c => c with { Appearance = c.Appearance with { PillCornerRadiusDip = (float)v } })));
        ThemeDimensionsPanel.Children.Add(BuildSliderRow("Surface opacity", cfg.Appearance.SurfaceOpacity, 0.1, 1.0, 0.02, "", false,
            v => _vm.UpdateDraft(c => c with { Appearance = c.Appearance with { SurfaceOpacity = (float)v } })));
        ThemeDimensionsPanel.Children.Add(BuildSliderRow("Border opacity", cfg.Appearance.BorderOpacity, 0.0, 1.0, 0.02, "", false,
            v => _vm.UpdateDraft(c => c with { Appearance = c.Appearance with { BorderOpacity = (float)v } })));
        ThemeDimensionsPanel.Children.Add(BuildSliderRow("Border width", cfg.Appearance.BorderWidthDip, 0.0, 4.0, 0.25, "DIP", false,
            v => _vm.UpdateDraft(c => c with { Appearance = c.Appearance with { BorderWidthDip = (float)v } })));
        ThemeDimensionsPanel.Children.Add(BuildSliderRow("Base font size", cfg.Typography.BaseFontSizeDip, 9.0, 24.0, 0.5, "DIP", false,
            v => _vm.UpdateDraft(c => c with { Typography = c.Typography with { BaseFontSizeDip = (float)v } })));
        ThemeDimensionsPanel.Children.Add(BuildToggleRow("Use tabular numerals", "Prevents jitter when clock and percentages change.", cfg.Typography.UseTabularNumerals,
            val => _vm.UpdateDraft(c => c with { Typography = c.Typography with { UseTabularNumerals = val } }, saveImmediately: true)));

        ThemeColorsPanel.Children.Clear();
        ThemeColorsPanel.Children.Add(BuildCardHeading("Colors (Hex)"));
        ThemeColorsPanel.Children.Add(BuildHexColorRow("Surface tint", cfg.Appearance.SurfaceTintHex,
            hex => _vm.UpdateDraft(c => c with { Appearance = c.Appearance with { SurfaceTintHex = hex } })));
        ThemeColorsPanel.Children.Add(BuildHexColorRow("Border color", cfg.Appearance.BorderColorHex,
            hex => _vm.UpdateDraft(c => c with { Appearance = c.Appearance with { BorderColorHex = hex } })));
        ThemeColorsPanel.Children.Add(BuildHexColorRow("Primary text", cfg.Appearance.TextPrimaryHex,
            hex => _vm.UpdateDraft(c => c with { Appearance = c.Appearance with { TextPrimaryHex = hex } })));
        ThemeColorsPanel.Children.Add(BuildHexColorRow("Secondary text", cfg.Appearance.TextSecondaryHex,
            hex => _vm.UpdateDraft(c => c with { Appearance = c.Appearance with { TextSecondaryHex = hex } })));
        ThemeColorsPanel.Children.Add(BuildHexColorRow("Accent", cfg.Appearance.AccentHex,
            hex =>
            {
                _vm.UpdateDraft(c => c with { Appearance = c.Appearance with { AccentHex = hex } });
                SetBrush("AccentBrush", hex);
            }));
        ThemeColorsPanel.Children.Add(BuildHexColorRow("Warning alert", cfg.Appearance.AlertWarningHex,
            hex => _vm.UpdateDraft(c => c with { Appearance = c.Appearance with { AlertWarningHex = hex } })));
        ThemeColorsPanel.Children.Add(BuildHexColorRow("Critical alert", cfg.Appearance.AlertCriticalHex,
            hex => _vm.UpdateDraft(c => c with { Appearance = c.Appearance with { AlertCriticalHex = hex } })));

        PopoverStylePanel.Children.Clear();
        PopoverStylePanel.Children.Add(BuildCardHeading("Popover Styling"));
        PopoverStylePanel.Children.Add(BuildSliderRow("Gap from bar", cfg.Popover.GapDip, 0, 32, 1, "DIP", true,
            v => _vm.UpdateDraft(c => c with { Popover = c.Popover with { GapDip = (float)Math.Round(v) } })));
        PopoverStylePanel.Children.Add(BuildSliderRow("Corner radius", cfg.Popover.CornerRadiusDip, 0, 32, 1, "DIP", true,
            v => _vm.UpdateDraft(c => c with { Popover = c.Popover with { CornerRadiusDip = (float)Math.Round(v) } })));
        PopoverStylePanel.Children.Add(BuildSliderRow("Inner padding", cfg.Popover.PaddingDip, 0, 48, 1, "DIP", true,
            v => _vm.UpdateDraft(c => c with { Popover = c.Popover with { PaddingDip = (float)Math.Round(v) } })));
        PopoverStylePanel.Children.Add(BuildSliderRow("Max width", cfg.Popover.MaxWidthDip, 180, 960, 10, "DIP", true,
            v => _vm.UpdateDraft(c => c with { Popover = c.Popover with { MaxWidthDip = (float)Math.Round(v) } })));
        PopoverStylePanel.Children.Add(BuildSliderRow("Max height", cfg.Popover.MaxHeightDip, 120, 960, 10, "DIP", true,
            v => _vm.UpdateDraft(c => c with { Popover = c.Popover with { MaxHeightDip = (float)Math.Round(v) } })));
        PopoverStylePanel.Children.Add(BuildToggleRow("Close on outside click", "Dismiss active popover when clicking elsewhere on screen.", cfg.Popover.CloseOnOutsideClick,
            val => _vm.UpdateDraft(c => c with { Popover = c.Popover with { CloseOnOutsideClick = val } }, saveImmediately: true)));
    }

    // ------------------------------------------------------------------
    // Section 3: Behavior & Monitors
    // ------------------------------------------------------------------
    private void RebuildBehaviorSection()
    {
        RunicConfig cfg = _vm.Draft;

        BehaviorGeneralPanel.Children.Clear();
        BehaviorGeneralPanel.Children.Add(BuildCardHeading("Anchoring & Displays"));
        BehaviorGeneralPanel.Children.Add(BuildChoiceRow("Anchor mode",
            [("Floating Pill", nameof(BarAnchorMode.FloatingPill)), ("Docked AppBar", nameof(BarAnchorMode.DockedAppBar))],
            cfg.General.AnchorMode.ToString(),
            value =>
            {
                if (Enum.TryParse(value, out BarAnchorMode mode))
                {
                    _vm.UpdateDraft(c => c with { General = c.General with { AnchorMode = mode } }, saveImmediately: true);
                }
            },
            rebuildBehavior: true));
        BehaviorGeneralPanel.Children.Add(BuildChoiceRow("Monitor target",
            [("Primary", nameof(MonitorTargetMode.Primary)), ("All Monitors", nameof(MonitorTargetMode.AllMonitors)), ("Active Cursor", nameof(MonitorTargetMode.ActiveCursor))],
            cfg.General.MonitorTarget.ToString(),
            value =>
            {
                if (Enum.TryParse(value, out MonitorTargetMode target))
                {
                    _vm.UpdateDraft(c => c with { General = c.General with { MonitorTarget = target } }, saveImmediately: true);
                }
            },
            rebuildBehavior: true));
        BehaviorGeneralPanel.Children.Add(BuildToggleRow("Hide in fullscreen", "Automatically suppress the overlay during fullscreen games and videos.", cfg.General.HideInFullscreen,
            val => _vm.UpdateDraft(c => c with { General = c.General with { HideInFullscreen = val } }, saveImmediately: true)));
        BehaviorGeneralPanel.Children.Add(BuildToggleRow("Pause on Battery Saver", "Suspend rendering while Windows Battery Saver is active.", cfg.General.PauseOnBatterySaver,
            val => _vm.UpdateDraft(c => c with { General = c.General with { PauseOnBatterySaver = val } }, saveImmediately: true)));

        BehaviorOledPanel.Children.Clear();
        BehaviorOledPanel.Children.Add(BuildCardHeading("OLED Hover-Only Protection"));
        BehaviorOledPanel.Children.Add(BuildToggleRow("Enable OLED hover-only auto-hide", "Tuck the bar into a subtle top-edge wake strip when idle.", cfg.General.OledHoverOnly.Enabled,
            val => _vm.UpdateDraft(c => c with { General = c.General with { OledHoverOnly = c.General.OledHoverOnly with { Enabled = val } } }, saveImmediately: true)));
        BehaviorOledPanel.Children.Add(BuildSliderRow("Trigger height", cfg.General.OledHoverOnly.TriggerHeightPx, 2, 12, 1, "px", true,
            v => _vm.UpdateDraft(c => c with { General = c.General with { OledHoverOnly = c.General.OledHoverOnly with { TriggerHeightPx = (int)Math.Round(v) } } })));
        BehaviorOledPanel.Children.Add(BuildSliderRow("Reveal / open delay", cfg.General.OledHoverOnly.RevealDelayMs, 0, 2000, 20, "ms", true,
            v =>
            {
                int ms = (int)Math.Round(v);
                _vm.UpdateDraft(c => c with
                {
                    General = c.General with { OledHoverOnly = c.General.OledHoverOnly with { RevealDelayMs = ms } },
                    Animation = c.Animation with { OpenDelayMs = Math.Min(ms, 1000) },
                });
            }));
        BehaviorOledPanel.Children.Add(BuildSliderRow("Hide delay", cfg.General.OledHoverOnly.HideDelayMs, 200, 10000, 100, "ms", true,
            v =>
            {
                int ms = (int)Math.Round(v);
                _vm.UpdateDraft(c => c with
                {
                    General = c.General with { OledHoverOnly = c.General.OledHoverOnly with { HideDelayMs = ms } },
                    Animation = c.Animation with { HideDelayMs = Math.Min(ms, 5000) },
                });
            }));
    }

    // ------------------------------------------------------------------
    // Section 4: Motion & Performance
    // ------------------------------------------------------------------
    private void RebuildMotionSection()
    {
        RunicConfig cfg = _vm.Draft;

        MotionSettingsPanel.Children.Clear();
        MotionSettingsPanel.Children.Add(BuildCardHeading("Springs & Frame Rate Cap"));
        MotionSettingsPanel.Children.Add(BuildToggleRow("Respect system reduced motion", "Snap transitions immediately when Windows animations are disabled.", cfg.Animation.RespectSystemReducedMotion,
            val => _vm.UpdateDraft(c => c with { Animation = c.Animation with { RespectSystemReducedMotion = val } }, saveImmediately: true)));
        MotionSettingsPanel.Children.Add(BuildSliderRow("Max refresh rate", cfg.Animation.MaxRefreshHz, 30, 360, 10, "Hz", true,
            v => _vm.UpdateDraft(c => c with { Animation = c.Animation with { MaxRefreshHz = (int)Math.Round(v) } })));
        MotionSettingsPanel.Children.Add(BuildSliderRow("Spring stiffness", cfg.Animation.SpringStiffness, 50, 1500, 10, "", true,
            v => _vm.UpdateDraft(c => c with { Animation = c.Animation with { SpringStiffness = (float)Math.Round(v) } })));
        MotionSettingsPanel.Children.Add(BuildSliderRow("Spring damping", cfg.Animation.SpringDamping, 5, 120, 1, "", true,
            v => _vm.UpdateDraft(c => c with { Animation = c.Animation with { SpringDamping = (float)Math.Round(v) } })));
        MotionSettingsPanel.Children.Add(BuildSliderRow("Spring mass", cfg.Animation.SpringMass, 0.1, 10.0, 0.1, "", false,
            v => _vm.UpdateDraft(c => c with { Animation = c.Animation with { SpringMass = (float)v } })));
        MotionSettingsPanel.Children.Add(BuildSliderRow("Hover expand duration", cfg.Animation.HoverExpandDurationMs, 0, 1000, 10, "ms", true,
            v => _vm.UpdateDraft(c => c with { Animation = c.Animation with { HoverExpandDurationMs = (int)Math.Round(v) } })));
        MotionSettingsPanel.Children.Add(BuildSliderRow("Popover transition", cfg.Animation.PopoverTransitionMs, 0, 1000, 10, "ms", true,
            v => _vm.UpdateDraft(c => c with { Animation = c.Animation with { PopoverTransitionMs = (int)Math.Round(v) } })));

        EngineStatusPanel.Children.Clear();
        EngineStatusPanel.Children.Add(BuildCardHeading("Runtime & Native Engine Seams (Read-Only)"));
        EngineStatusPanel.Children.Add(BuildReadOnlyRow("Active Rendering Backend", cfg.Rendering.Backend.ToString()));

        IReadOnlyList<EngineStatusEntry> engines = _vm.GetEngineStatuses();
        for (int i = 0; i < engines.Count; i++)
        {
            EngineStatusEntry entry = engines[i];
            EngineStatusPanel.Children.Add(BuildReadOnlyRow($"{entry.DisplayName}  ({entry.EngineId})", entry.BackendName));
        }
    }

    // ------------------------------------------------------------------
    // Reusable Control Builders (pure WPF, CultureInfo.InvariantCulture)
    // ------------------------------------------------------------------
    private static TextBlock BuildCardHeading(string text)
    {
        TextBlock heading = new()
        {
            Text = text,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 12),
        };
        heading.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        return heading;
    }

    private Grid BuildToggleRow(string label, string subtitle, bool initialValue, Action<bool> onChanged)
    {
        Grid grid = new() { Margin = new Thickness(0, 0, 0, 10) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        StackPanel left = new();
        TextBlock title = new() { Text = label, FontSize = 13 };
        title.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        TextBlock sub = new() { Text = subtitle, FontSize = 11.5 };
        sub.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        left.Children.Add(title);
        left.Children.Add(sub);
        Grid.SetColumn(left, 0);
        grid.Children.Add(left);

        CheckBox check = new() { IsChecked = initialValue, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        check.Checked += (_, _) =>
        {
            if (!_suppressUiEvents)
            {
                onChanged(true);
            }
        };
        check.Unchecked += (_, _) =>
        {
            if (!_suppressUiEvents)
            {
                onChanged(false);
            }
        };
        Grid.SetColumn(check, 1);
        grid.Children.Add(check);
        return grid;
    }

    private Grid BuildSliderRow(
        string label,
        double initialValue,
        double min,
        double max,
        double step,
        string unit,
        bool isInt,
        Action<double> onChanged)
    {
        Grid grid = new() { Margin = new Thickness(0, 0, 0, 10) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(175) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(76) });

        TextBlock title = new() { Text = label, VerticalAlignment = VerticalAlignment.Center, FontSize = 12.5 };
        title.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        Grid.SetColumn(title, 0);
        grid.Children.Add(title);

        Slider slider = new()
        {
            Minimum = min,
            Maximum = max,
            SmallChange = step,
            LargeChange = step * 5,
            TickFrequency = step,
            IsSnapToTickEnabled = true,
            Value = Math.Clamp(initialValue, min, max),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 12, 0),
        };
        Grid.SetColumn(slider, 1);
        grid.Children.Add(slider);

        TextBlock readout = new()
        {
            Text = FormatSliderValue(slider.Value, unit, isInt),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 12,
        };
        readout.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        Grid.SetColumn(readout, 2);
        grid.Children.Add(readout);

        slider.ValueChanged += (_, e) =>
        {
            readout.Text = FormatSliderValue(e.NewValue, unit, isInt);
            if (!_suppressUiEvents)
            {
                onChanged(e.NewValue);
            }
        };

        return grid;
    }

    private static string FormatSliderValue(double value, string unit, bool isInt)
    {
        string num = isInt
            ? ((int)Math.Round(value)).ToString(CultureInfo.InvariantCulture)
            : value.ToString("0.##", CultureInfo.InvariantCulture);
        return string.IsNullOrEmpty(unit) ? num : $"{num} {unit}";
    }

    private Grid BuildHexColorRow(string label, string initialHex, Action<string> onValidHex)
    {
        Grid grid = new() { Margin = new Thickness(0, 0, 0, 9) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(175) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        TextBlock title = new() { Text = label, VerticalAlignment = VerticalAlignment.Center, FontSize = 12.5 };
        title.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        Grid.SetColumn(title, 0);
        grid.Children.Add(title);

        Border swatch = new()
        {
            Width = 22,
            Height = 22,
            CornerRadius = new CornerRadius(5),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
        };
        swatch.SetResourceReference(Border.BorderBrushProperty, "BorderSubtleBrush");
        if (TryParseColor(initialHex, out Color parsed))
        {
            swatch.Background = CreateFrozenBrush(parsed);
        }

        Grid.SetColumn(swatch, 1);
        grid.Children.Add(swatch);

        TextBox box = new()
        {
            Text = initialHex,
            Padding = new Thickness(8, 4, 8, 4),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
        };
        box.SetResourceReference(TextBox.BackgroundProperty, "BgControlBrush");
        box.SetResourceReference(TextBox.ForegroundProperty, "TextPrimaryBrush");
        box.SetResourceReference(TextBox.BorderBrushProperty, "BorderSubtleBrush");
        Grid.SetColumn(box, 2);
        grid.Children.Add(box);

        box.TextChanged += (_, _) =>
        {
            if (_suppressUiEvents)
            {
                return;
            }

            string candidate = box.Text.Trim();
            if (CustomizerViewModel.IsValidHex(candidate) && TryParseColor(candidate, out Color color))
            {
                box.SetResourceReference(TextBox.BorderBrushProperty, "BorderSubtleBrush");
                swatch.Background = CreateFrozenBrush(color);
                onValidHex(candidate);
            }
            else
            {
                box.SetResourceReference(TextBox.BorderBrushProperty, "DangerBrush");
            }
        };

        return grid;
    }

    private Grid BuildChoiceRow(string label, (string Display, string Value)[] options, string currentValue, Action<string> onSelected, bool rebuildBehavior = false, bool rebuildLayout = false)
    {
        Grid grid = new() { Margin = new Thickness(0, 0, 0, 10) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(175) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        TextBlock title = new() { Text = label, VerticalAlignment = VerticalAlignment.Center, FontSize = 12.5 };
        title.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        Grid.SetColumn(title, 0);
        grid.Children.Add(title);

        WrapPanel panel = new() { VerticalAlignment = VerticalAlignment.Center };
        foreach ((string display, string value) in options)
        {
            bool active = string.Equals(value, currentValue, StringComparison.OrdinalIgnoreCase);
            Button btn = new()
            {
                Content = display,
                Margin = new Thickness(0, 0, 6, 4),
                Padding = new Thickness(12, 5, 12, 5),
                Style = (Style)Resources["ActionButtonStyle"],
            };
            if (active)
            {
                btn.SetResourceReference(Button.BackgroundProperty, "AccentSoftBrush");
                btn.SetResourceReference(Button.BorderBrushProperty, "AccentBrush");
                btn.SetResourceReference(Button.ForegroundProperty, "AccentBrush");
            }

            btn.Click += (_, _) =>
            {
                onSelected(value);
                if (rebuildLayout)
                {
                    RebuildSelectedRuneSettings();
                }
                else if (rebuildBehavior)
                {
                    RebuildBehaviorSection();
                }
                else
                {
                    RebuildThemeSection();
                }
            };
            panel.Children.Add(btn);
        }

        Grid.SetColumn(panel, 1);
        grid.Children.Add(panel);
        return grid;
    }

    private static Grid BuildReadOnlyRow(string label, string value)
    {
        Grid grid = new() { Margin = new Thickness(0, 0, 0, 8) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        TextBlock left = new() { Text = label, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
        left.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        Grid.SetColumn(left, 0);
        grid.Children.Add(left);

        Border badge = new()
        {
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(8, 3, 8, 3),
        };
        badge.SetResourceReference(Border.BackgroundProperty, "BgControlBrush");
        TextBlock right = new() { Text = value, FontSize = 11.5, FontWeight = FontWeights.SemiBold };
        right.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        badge.Child = right;
        Grid.SetColumn(badge, 1);
        grid.Children.Add(badge);
        return grid;
    }

    private static bool TryParseColor(string hex, out Color color)
    {
        color = default;
        if (!CustomizerViewModel.IsValidHex(hex))
        {
            return false;
        }

        string s = hex.Trim();
        try
        {
            if (s.Length == 4)
            {
                byte r = byte.Parse($"{s[1]}{s[1]}", NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                byte g = byte.Parse($"{s[2]}{s[2]}", NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                byte b = byte.Parse($"{s[3]}{s[3]}", NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                color = Color.FromRgb(r, g, b);
                return true;
            }

            if (s.Length == 5)
            {
                byte a = byte.Parse($"{s[1]}{s[1]}", NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                byte r = byte.Parse($"{s[2]}{s[2]}", NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                byte g = byte.Parse($"{s[3]}{s[3]}", NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                byte b = byte.Parse($"{s[4]}{s[4]}", NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                color = Color.FromArgb(a, r, g, b);
                return true;
            }

            if (s.Length == 7)
            {
                byte r = byte.Parse(s.AsSpan(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                byte g = byte.Parse(s.AsSpan(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                byte b = byte.Parse(s.AsSpan(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                color = Color.FromRgb(r, g, b);
                return true;
            }

            if (s.Length == 9)
            {
                byte a = byte.Parse(s.AsSpan(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                byte r = byte.Parse(s.AsSpan(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                byte g = byte.Parse(s.AsSpan(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                byte b = byte.Parse(s.AsSpan(7, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                color = Color.FromArgb(a, r, g, b);
                return true;
            }
        }
        catch (FormatException)
        {
            return false;
        }

        return false;
    }

    // ------------------------------------------------------------------
    // Preset Import / Export / Reset Handlers
    // ------------------------------------------------------------------
    private void OnImportPresetClick(object sender, RoutedEventArgs e)
    {
        OpenFileDialog dialog = new()
        {
            Title = "Import Runic Preset",
            Filter = "JSON Preset (*.json)|*.json|All Files (*.*)|*.*",
            CheckFileExists = true,
        };

        if (dialog.ShowDialog(this) == true)
        {
            _ = _vm.ImportPresetAsync(dialog.FileName);
        }
    }

    private void OnExportPresetClick(object sender, RoutedEventArgs e)
    {
        SaveFileDialog dialog = new()
        {
            Title = "Export Runic Preset",
            Filter = "JSON Preset (*.json)|*.json",
            DefaultExt = ".json",
            FileName = "runic-preset.json",
        };

        if (dialog.ShowDialog(this) == true)
        {
            _ = _vm.ExportPresetAsync(dialog.FileName);
        }
    }

    private void OnResetDefaultsClick(object sender, RoutedEventArgs e)
    {
        _ = _vm.ResetToDefaultsAsync();
    }

    private void OnOpenPluginsFolderClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(_vm.PluginsDirectoryPath);
            Process.Start(new ProcessStartInfo(_vm.PluginsDirectoryPath)
            {
                UseShellExecute = true,
            });
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            StatusTextBlock.Text = $"Failed to open plugins folder: {ex.Message}";
            StatusTextBlock.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");
        }
    }

    private void OnRescanPluginsClick(object sender, RoutedEventArgs e)
    {
        _ = _vm.RescanPluginsAsync();
    }

    private Border BuildThemeSwatchCard(ThemeDefinition theme, string activePresetId)
    {
        bool active = string.Equals(theme.Id, activePresetId, StringComparison.OrdinalIgnoreCase);
        Border card = new()
        {
            Width = 126,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(active ? 1.8 : 1),
            Padding = new Thickness(9, 8, 9, 8),
            Margin = new Thickness(0, 0, 8, 8),
            Cursor = Cursors.Hand,
        };
        card.SetResourceReference(Border.BackgroundProperty, active ? "AccentSoftBrush" : "BgControlBrush");
        card.SetResourceReference(Border.BorderBrushProperty, active ? "AccentBrush" : "BorderSubtleBrush");

        StackPanel stack = new();
        Border preview = new()
        {
            Height = 22,
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 0, 6),
        };
        if (TryParseColor(theme.SurfaceTintHex, out Color surfColor))
        {
            preview.Background = CreateFrozenBrush(surfColor);
        }

        if (TryParseColor(theme.BorderColorHex, out Color borderColor))
        {
            preview.BorderBrush = CreateFrozenBrush(Color.FromArgb(140, borderColor.R, borderColor.G, borderColor.B));
        }

        Border accentDot = new()
        {
            Width = 10,
            Height = 10,
            CornerRadius = new CornerRadius(5),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
        };
        if (TryParseColor(theme.AccentHex, out Color accentColor))
        {
            accentDot.Background = CreateFrozenBrush(accentColor);
        }

        preview.Child = accentDot;
        stack.Children.Add(preview);

        TextBlock nameBlock = new()
        {
            Text = theme.Name,
            FontSize = 11,
            FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        nameBlock.SetResourceReference(TextBlock.ForegroundProperty, active ? "AccentBrush" : "TextPrimaryBrush");
        stack.Children.Add(nameBlock);

        card.Child = stack;
        card.MouseLeftButtonUp += (_, _) =>
        {
            _vm.ApplyThemeDefinition(theme);
            ApplyWindowTheme(theme.IsDarkMode, theme.AccentHex);
            RebuildThemeSection();
        };
        return card;
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        SolidColorBrush brush = new(color);
        brush.Freeze();
        return brush;
    }

    private static GradientConfig EnsureGradientStops(GradientConfig? source, int minCount, string[] defaults)
    {
        List<GradientStopConfig> stops = [];
        if (source?.Stops is not null)
        {
            for (int i = 0; i < source.Stops.Count; i++)
            {
                stops.Add(source.Stops[i]);
            }
        }

        while (stops.Count < minCount)
        {
            float offset = minCount == 1 ? 0f : (float)stops.Count / (minCount - 1);
            string hex = stops.Count < defaults.Length ? defaults[stops.Count] : "#1E293B";
            stops.Add(new GradientStopConfig { Offset = offset, ColorHex = hex });
        }

        return new GradientConfig
        {
            Enabled = source?.Enabled ?? false,
            AngleDegrees = source?.AngleDegrees ?? 135f,
            Stops = stops,
        };
    }

    private void UpdateGradientStop(bool isSubPill, int index, string hex)
    {
        _vm.UpdateDraft(cfg =>
        {
            GradientConfig current = isSubPill
                ? EnsureGradientStops(cfg.Appearance.SubPillGradient, 2, ["#2A3346", "#1F2636"])
                : EnsureGradientStops(cfg.Appearance.SurfaceGradient, 3, ["#222B3D", "#141925", "#1E293B"]);
            List<GradientStopConfig> stops = [.. current.Stops];
            if (index >= 0 && index < stops.Count)
            {
                stops[index] = stops[index] with { ColorHex = hex };
            }

            GradientConfig next = current with { Stops = stops };
            return cfg with
            {
                Appearance = isSubPill
                    ? cfg.Appearance with { SubPillGradient = next }
                    : cfg.Appearance with { SurfaceGradient = next },
            };
        });
    }

    private void OnUploadFontClick()
    {
        OpenFileDialog dialog = new()
        {
            Title = "Upload Custom Font (.ttf / .otf)",
            Filter = "Font Files (*.ttf;*.otf)|*.ttf;*.otf",
            CheckFileExists = true,
        };

        if (dialog.ShowDialog(this) == true)
        {
            _vm.UploadCustomFont(dialog.FileName);
            RebuildThemeSection();
        }
    }
}
