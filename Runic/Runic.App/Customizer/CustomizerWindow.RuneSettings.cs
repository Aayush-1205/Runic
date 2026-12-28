using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Runic.Config.Schema;
using Runic.Core.Plugins;

namespace Runic.App.Customizer;

public sealed partial class CustomizerWindow
{
    private void PopulateRuneSettingsPanel(StackPanel target, string runeId)
    {
        RunicConfig d = _vm.Draft;
        ModuleSettingsCollection s = d.Modules.Settings;

        // If this Rune has a configurable global hotkey, display it right at the top.
        IReadOnlyList<HotkeyBindingEntry> hotkeys = _vm.GetAllHotkeyEntries();
        for (int i = 0; i < hotkeys.Count; i++)
        {
            if (string.Equals(hotkeys[i].ModuleId, runeId, StringComparison.OrdinalIgnoreCase))
            {
                HotkeyBindingEntry hk = hotkeys[i];
                target.Children.Add(BuildHotkeyRow(hk.ModuleId, "Shortcut Hotkey", hk.ActionLabel, hk.Gesture, hk.ConflictReason));
                break;
            }
        }

        switch (runeId.ToLowerInvariant())
        {
            case "runic.clock":
                target.Children.Add(BuildToggleRow("Show seconds", null, s.Clock.ShowSeconds,
                    on => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Clock = c.Modules.Settings.Clock with { ShowSeconds = on } } } })));
                target.Children.Add(BuildToggleRow("Use 24-hour clock", null, s.Clock.Use24Hour,
                    on => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Clock = c.Modules.Settings.Clock with { Use24Hour = on } } } })));
                target.Children.Add(BuildToggleRow("Show date beside time", null, s.Clock.ShowDate,
                    on => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Clock = c.Modules.Settings.Clock with { ShowDate = on } } } })));
                target.Children.Add(BuildClockWorldClocksEditor(target, s.Clock.WorldClocks));
                break;

            case "runic.volume":
                target.Children.Add(BuildSliderRow("Volume scroll step", s.System.VolumeScrollStepPercent, 1, 10, 1, "%", true,
                    v => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { System = c.Modules.Settings.System with { VolumeScrollStepPercent = (int)Math.Round(v) } } } })));
                break;

            case "runic.battery":
                target.Children.Add(BuildSliderRow("Low battery alert", s.System.LowBatteryAlertPercent, 5, 50, 5, "%", true,
                    v => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { System = c.Modules.Settings.System with { LowBatteryAlertPercent = (int)Math.Round(v) } } } })));
                break;

            case "runic.system":
                target.Children.Add(BuildToggleRow("Show Bluetooth battery", "Show paired device battery % inside the Bluetooth sub-page.", s.System.ShowBluetoothBattery,
                    on => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { System = c.Modules.Settings.System with { ShowBluetoothBattery = on } } } })));
                break;

            case "runic.media":
                target.Children.Add(BuildSliderRow("Max pill width", s.Media.MaxWidthDip, 120, 420, 10, " dp", true,
                    v => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Media = c.Modules.Settings.Media with { MaxWidthDip = (float)v } } } })));
                target.Children.Add(BuildToggleRow("Notify on track change", null, s.Media.NotifyOnTrackChange,
                    on => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Media = c.Modules.Settings.Media with { NotifyOnTrackChange = on } } } })));
                target.Children.Add(BuildToggleRow("Album cover glow", null, s.Media.EnableCoverGlow,
                    on => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Media = c.Modules.Settings.Media with { EnableCoverGlow = on } } } })));
                target.Children.Add(BuildToggleRow("Progress hairline", null, s.Media.ShowProgressHairline,
                    on => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Media = c.Modules.Settings.Media with { ShowProgressHairline = on } } } })));
                target.Children.Add(BuildToggleRow("Show lyrics", null, s.Media.EnableLyrics,
                    on => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Media = c.Modules.Settings.Media with { EnableLyrics = on } } } })));
                target.Children.Add(BuildToggleRow("Audio visualizer", null, s.Media.EnableVisualizer,
                    on => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Media = c.Modules.Settings.Media with { EnableVisualizer = on } } } })));
                target.Children.Add(BuildToggleRow("Artwork popover tint", "Tint only the Media popover background from album art.", s.Media.EnableArtworkTint,
                    on => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Media = c.Modules.Settings.Media with { EnableArtworkTint = on } } } })));
                break;

            case "runic.activewindow":
                target.Children.Add(BuildSliderRow("Max title width", s.ActiveWindow.MaxWidthDip, 100, 480, 10, " dp", true,
                    v => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { ActiveWindow = c.Modules.Settings.ActiveWindow with { MaxWidthDip = (float)v } } } })));
                target.Children.Add(BuildToggleRow("Show app name only", null, s.ActiveWindow.ShowAppNameOnly,
                    on => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { ActiveWindow = c.Modules.Settings.ActiveWindow with { ShowAppNameOnly = on } } } })));
                break;

            case "runic.clipboard":
                target.Children.Add(BuildSliderRow("Max history items", s.Clipboard.MaxItems, 5, 100, 5, "", true,
                    v => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Clipboard = c.Modules.Settings.Clipboard with { MaxItems = (int)Math.Round(v) } } } })));
                target.Children.Add(BuildToggleRow("Persist to disk", "Keep encrypted clipboard history and pinned items across restarts.", s.Clipboard.PersistToDisk,
                    on =>
                    {
                        _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Clipboard = c.Modules.Settings.Clipboard with { PersistToDisk = on } } } });
                        target.Children.Clear();
                        PopulateRuneSettingsPanel(target, runeId);
                    }));
                if (!s.Clipboard.PersistToDisk)
                {
                    target.Children.Add(BuildInlineNoticeBadge("Off: pinned and older items stay in memory only and clear on restart.", isWarning: true));
                }
                target.Children.Add(BuildToggleRow("Capture images", null, s.Clipboard.CaptureImages,
                    on => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Clipboard = c.Modules.Settings.Clipboard with { CaptureImages = on } } } })));
                target.Children.Add(BuildToggleRow("Capture file drops", null, s.Clipboard.CaptureFiles,
                    on => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Clipboard = c.Modules.Settings.Clipboard with { CaptureFiles = on } } } })));
                target.Children.Add(BuildToggleRow("Show preview pane", "Display the side-by-side detail preview pane.", s.Clipboard.ShowPreviewPane,
                    on => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Clipboard = c.Modules.Settings.Clipboard with { ShowPreviewPane = on } } } })));
                break;

            case "runic.fileshelf":
                target.Children.Add(BuildSliderRow("Max shelf items", s.FileShelf.MaxItems, 5, 100, 5, "", true,
                    v => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { FileShelf = c.Modules.Settings.FileShelf with { MaxItems = (int)Math.Round(v) } } } })));
                target.Children.Add(BuildToggleRow("Enable hover preview", null, s.FileShelf.EnableHoverPreview,
                    on => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { FileShelf = c.Modules.Settings.FileShelf with { EnableHoverPreview = on } } } })));
                target.Children.Add(BuildToggleRow("Show thumbnails", null, s.FileShelf.ShowThumbnails,
                    on => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { FileShelf = c.Modules.Settings.FileShelf with { ShowThumbnails = on } } } })));
                target.Children.Add(BuildOptionChipsRow(
                    target,
                    "runic.fileshelf",
                    "Default filter",
                    ["All", "Images", "Docs", "Media", "Archives"],
                    s.FileShelf.DefaultFilter,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { FileShelf = c.Modules.Settings.FileShelf with { DefaultFilter = val } } } })));
                break;

            case "runic.stats":
                target.Children.Add(BuildSliderRow("Sample interval", s.Stats.SampleIntervalMs, 1000, 5000, 250, " ms", true,
                    v => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Stats = c.Modules.Settings.Stats with { SampleIntervalMs = (int)Math.Round(v) } } } })));
                target.Children.Add(BuildToggleRow("Show CPU tab & pill", null, s.Stats.ShowCpu,
                    on => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Stats = c.Modules.Settings.Stats with { ShowCpu = on } } } })));
                target.Children.Add(BuildToggleRow("Show RAM tab & pill", null, s.Stats.ShowRam,
                    on => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Stats = c.Modules.Settings.Stats with { ShowRam = on } } } })));
                target.Children.Add(BuildToggleRow("Show GPU tab & pill", null, s.Stats.ShowGpu,
                    on => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Stats = c.Modules.Settings.Stats with { ShowGpu = on } } } })));
                target.Children.Add(BuildToggleRow("Show Traffic tab & pill", null, s.Stats.ShowNetwork,
                    on => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Stats = c.Modules.Settings.Stats with { ShowNetwork = on } } } })));
                if (!s.Stats.ShowCpu && !s.Stats.ShowRam && !s.Stats.ShowGpu && !s.Stats.ShowNetwork)
                {
                    target.Children.Add(BuildInlineNoticeBadge("All telemetry tabs are hidden — enable at least one metric.", isWarning: true));
                }

                break;

            case "runic.cpu":
            case "runic.ram":
            case "runic.gpu":
            case "runic.traffic":
                target.Children.Add(BuildSliderRow("Sample interval", s.Stats.SampleIntervalMs, 1000, 5000, 250, " ms", true,
                    v => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Stats = c.Modules.Settings.Stats with { SampleIntervalMs = (int)Math.Round(v) } } } })));
                break;

            case "runic.webdrawer":
                target.Children.Add(BuildOptionChipsRow(
                    target,
                    "runic.webdrawer",
                    "Card tint intensity",
                    ["Auto", "Muted", "Vibrant"],
                    s.WebDrawer.TintMode,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { WebDrawer = c.Modules.Settings.WebDrawer with { TintMode = val } } } })));
                break;

            case "runic.weather":
                target.Children.Add(BuildTextFieldRow("Location name", s.Weather.LocationName,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Weather = c.Modules.Settings.Weather with { LocationName = val } } } })));
                target.Children.Add(BuildToggleRow("Use Celsius (°C)", null, s.Weather.UseCelsius,
                    on => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Weather = c.Modules.Settings.Weather with { UseCelsius = on } } } })));
                target.Children.Add(BuildSliderRow("Refresh interval", s.Weather.RefreshMinutes, 10, 120, 5, " min", true,
                    v => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Weather = c.Modules.Settings.Weather with { RefreshMinutes = (int)Math.Round(v) } } } })));
                break;

            case "runic.timer":
                target.Children.Add(BuildSliderRow("Focus duration", s.Timer.FocusMinutes, 5, 90, 5, " min", true,
                    v => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Timer = c.Modules.Settings.Timer with { FocusMinutes = (int)Math.Round(v) } } } })));
                target.Children.Add(BuildSliderRow("Short break", s.Timer.ShortBreakMinutes, 1, 30, 1, " min", true,
                    v => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Timer = c.Modules.Settings.Timer with { ShortBreakMinutes = (int)Math.Round(v) } } } })));
                target.Children.Add(BuildSliderRow("Long break", s.Timer.LongBreakMinutes, 5, 60, 5, " min", true,
                    v => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Timer = c.Modules.Settings.Timer with { LongBreakMinutes = (int)Math.Round(v) } } } })));
                target.Children.Add(BuildToggleRow("Alert on completion", null, s.Timer.NotifyOnComplete,
                    on => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Timer = c.Modules.Settings.Timer with { NotifyOnComplete = on } } } })));
                break;

            case "runic.tasks":
                target.Children.Add(BuildToggleRow("Notify due reminders", null, s.Tasks.NotifyDueReminders,
                    on => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Tasks = c.Modules.Settings.Tasks with { NotifyDueReminders = on } } } })));
                target.Children.Add(BuildSliderRow("Default snooze", s.Tasks.DefaultSnoozeMinutes, 5, 60, 5, " min", true,
                    v => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Tasks = c.Modules.Settings.Tasks with { DefaultSnoozeMinutes = (int)Math.Round(v) } } } })));
                break;

            case "runic.notes":
                target.Children.Add(BuildSliderRow("Max character length", s.Notes.MaxLength, 1000, 32000, 1000, "", true,
                    v => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Notes = c.Modules.Settings.Notes with { MaxLength = (int)Math.Round(v) } } } })));
                break;

            case "runic.servers":
                target.Children.Add(BuildTextFieldRow("Ports CSV", s.Servers.PortsCsv,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Servers = c.Modules.Settings.Servers with { PortsCsv = val } } } })));
                target.Children.Add(BuildSliderRow("Auto-refresh", s.Servers.AutoRefreshSeconds, 0, 60, 5, " s", true,
                    v => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Servers = c.Modules.Settings.Servers with { AutoRefreshSeconds = (int)Math.Round(v) } } } })));
                break;

            case "runic.notifications":
                target.Children.Add(BuildSliderRow("Max history items", s.Notifications.MaxItems, 10, 200, 10, "", true,
                    v => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Notifications = c.Modules.Settings.Notifications with { MaxItems = (int)Math.Round(v) } } } })));
                target.Children.Add(BuildToggleRow("Show unread badge", null, s.Notifications.ShowUnreadBadge,
                    on => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Notifications = c.Modules.Settings.Notifications with { ShowUnreadBadge = on } } } })));
                break;

            case "runic.power":
                target.Children.Add(BuildToggleRow("Show Hibernate action", null, s.Power.ShowHibernate,
                    on => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Power = c.Modules.Settings.Power with { ShowHibernate = on } } } })));
                target.Children.Add(BuildToggleRow("Show Sign Out action", null, s.Power.ShowSignOut,
                    on => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { Power = c.Modules.Settings.Power with { ShowSignOut = on } } } })));
                break;

            case "runic.aiagent":
                target.Children.Add(BuildTextFieldRow("Status JSON path", s.AiAgent.StatusFilePath,
                    val => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { AiAgent = c.Modules.Settings.AiAgent with { StatusFilePath = val } } } })));
                target.Children.Add(BuildToggleRow("Show label", null, s.AiAgent.ShowLabel,
                    on => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { AiAgent = c.Modules.Settings.AiAgent with { ShowLabel = on } } } })));
                target.Children.Add(BuildToggleRow("Auto-detect local IDEs & CLI agents", "Detects VS Code, Cursor, Windsurf, Zed, Antigravity, Claude Code, Gemini CLI, Codex, Aider, Ollama, and more.", s.AiAgent.AutoDetect,
                    on =>
                    {
                        _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { AiAgent = c.Modules.Settings.AiAgent with { AutoDetect = on } } } });
                        target.Children.Clear();
                        PopulateRuneSettingsPanel(target, runeId);
                    }));
                if (!s.AiAgent.AutoDetect)
                {
                    target.Children.Add(BuildInlineNoticeBadge("Auto-detect is off — only hook updates in agent-status.json will appear."));
                }

                break;

            case "debug.status":
                target.Children.Add(BuildToggleRow("Show seconds", null, s.DebugStatus.ShowSeconds,
                    on => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { DebugStatus = c.Modules.Settings.DebugStatus with { ShowSeconds = on } } } })));
                target.Children.Add(BuildToggleRow("Show RAM on hover", null, s.DebugStatus.ShowRamOnHover,
                    on => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { DebugStatus = c.Modules.Settings.DebugStatus with { ShowRamOnHover = on } } } })));
                target.Children.Add(BuildToggleRow("Show FPS on hover", null, s.DebugStatus.ShowFpsOnHover,
                    on => _vm.UpdateDraft(c => c with { Modules = c.Modules with { Settings = c.Modules.Settings with { DebugStatus = c.Modules.Settings.DebugStatus with { ShowFpsOnHover = on } } } })));
                break;

            default:
                RuneDescriptor desc = _vm.GetDescriptor(runeId);
                if (desc.IsExternal && desc.SettingsSchema is { Count: > 0 } schema)
                {
                    for (int i = 0; i < schema.Count; i++)
                    {
                        PluginSettingDescriptor setting = schema[i];
                        string currentVal = _vm.GetPluginSettingValue(desc.Id, setting);
                        if (setting.Kind == PluginSettingKind.Bool)
                        {
                            bool isTrue = string.Equals(currentVal, "true", StringComparison.OrdinalIgnoreCase);
                            target.Children.Add(BuildToggleRow(setting.Label, setting.Description, isTrue,
                                on => _vm.SetPluginSettingValue(desc.Id, setting.Key, on ? "true" : "false")));
                        }
                        else if (setting.Kind == PluginSettingKind.Int && int.TryParse(currentVal, NumberStyles.Integer, CultureInfo.InvariantCulture, out int num))
                        {
                            double min = setting.Min ?? 0;
                            double max = setting.Max ?? 100;
                            target.Children.Add(BuildSliderRow(setting.Label, num, min, max, 1, string.Empty, true,
                                v => _vm.SetPluginSettingValue(desc.Id, setting.Key, ((int)Math.Round(v)).ToString(CultureInfo.InvariantCulture))));
                        }
                        else
                        {
                            target.Children.Add(BuildTextFieldRow(setting.Label, currentVal,
                                val => _vm.SetPluginSettingValue(desc.Id, setting.Key, val)));
                        }
                    }
                }
                else if (hotkeys.All(h => !string.Equals(h.ModuleId, runeId, StringComparison.OrdinalIgnoreCase)))
                {
                    target.Children.Add(new TextBlock
                    {
                        Text = "This Rune uses sensible defaults with no extra configuration options.",
                        FontSize = 12,
                        Foreground = (Brush)FindResource("TextMutedBrush"),
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, 4, 0, 4),
                    });
                }
                break;
        }
    }

    private StackPanel BuildTextFieldRow(string label, string value, Action<string> onChanged)
    {
        StackPanel sp = new() { Margin = new Thickness(0, 4, 0, 10) };
        sp.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 12,
            FontWeight = FontWeights.Medium,
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
            Margin = new Thickness(0, 0, 0, 5),
        });
        TextBox tb = new()
        {
            Style = (Style)FindResource("DarkTextBoxStyle"),
            Text = value,
        };
        tb.TextChanged += (_, _) => onChanged(tb.Text);
        sp.Children.Add(tb);
        return sp;
    }

    private StackPanel BuildOptionChipsRow(
        StackPanel hostTarget,
        string runeId,
        string label,
        string[] options,
        string selectedValue,
        Action<string> onSelected)
    {
        StackPanel root = new() { Margin = new Thickness(0, 6, 0, 8) };
        root.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 12,
            FontWeight = FontWeights.Medium,
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
            Margin = new Thickness(0, 0, 0, 6),
        });

        WrapPanel panel = new();
        for (int i = 0; i < options.Length; i++)
        {
            string opt = options[i];
            bool active = string.Equals(opt, selectedValue, StringComparison.OrdinalIgnoreCase);
            Button btn = new()
            {
                Content = opt,
                Style = (Style)FindResource(active ? "AmberOutlineButtonStyle" : "GhostButtonStyle"),
                FontSize = 11,
                Padding = new Thickness(10, 4, 10, 4),
                Margin = new Thickness(0, 0, 5, 5),
            };
            btn.Click += (_, _) =>
            {
                onSelected(opt);
                hostTarget.Children.Clear();
                PopulateRuneSettingsPanel(hostTarget, runeId);
            };
            panel.Children.Add(btn);
        }

        root.Children.Add(panel);
        return root;
    }

    private StackPanel BuildClockWorldClocksEditor(StackPanel hostTarget, IReadOnlyList<WorldClockPinConfig> currentPins)
    {
        StackPanel root = new() { Margin = new Thickness(0, 8, 0, 4) };
        root.Children.Add(new TextBlock
        {
            Text = "Pinned World Clocks",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
            Margin = new Thickness(0, 0, 0, 6),
        });

        if (currentPins.Count == 0)
        {
            root.Children.Add(new TextBlock
            {
                Text = "No world clocks pinned yet. Add one below or from the Clock popover.",
                FontSize = 11.5,
                Foreground = (Brush)FindResource("TextMutedBrush"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8),
            });
        }
        else
        {
            for (int i = 0; i < currentPins.Count; i++)
            {
                int idx = i;
                WorldClockPinConfig pin = currentPins[i];
                Border row = new()
                {
                    Background = (Brush)FindResource("InputBgBrush"),
                    BorderBrush = (Brush)FindResource("BorderBrushSubtle"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(7),
                    Padding = new Thickness(10, 6, 6, 6),
                    Margin = new Thickness(0, 0, 0, 5),
                };

                Grid grid = new();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                StackPanel meta = new();
                meta.Children.Add(new TextBlock
                {
                    Text = pin.Label,
                    FontSize = 12,
                    FontWeight = FontWeights.Medium,
                    Foreground = (Brush)FindResource("TextPrimaryBrush"),
                });
                meta.Children.Add(new TextBlock
                {
                    Text = pin.TimeZoneId,
                    FontSize = 10.5,
                    Foreground = (Brush)FindResource("TextMutedBrush"),
                });
                grid.Children.Add(meta);

                Button removeBtn = new()
                {
                    Content = "×",
                    Style = (Style)FindResource("GhostButtonStyle"),
                    Padding = new Thickness(8, 2, 8, 2),
                    FontSize = 13,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                Grid.SetColumn(removeBtn, 1);
                removeBtn.Click += (_, _) =>
                {
                    List<WorldClockPinConfig> updated = [.. _vm.Draft.Modules.Settings.Clock.WorldClocks];
                    if (idx >= 0 && idx < updated.Count)
                    {
                        updated.RemoveAt(idx);
                        _vm.UpdateDraft(c => c with
                        {
                            Modules = c.Modules with
                            {
                                Settings = c.Modules.Settings with
                                {
                                    Clock = c.Modules.Settings.Clock with { WorldClocks = updated },
                                },
                            },
                        });
                        hostTarget.Children.Clear();
                        PopulateRuneSettingsPanel(hostTarget, "runic.clock");
                    }
                };
                grid.Children.Add(removeBtn);

                row.Child = grid;
                root.Children.Add(row);
            }
        }

        WrapPanel quickAdd = new() { Margin = new Thickness(0, 4, 0, 0) };
        (string Label, string TzId)[] presets =
        [
            ("UTC", "UTC"),
            ("IST · India", "India Standard Time"),
            ("EST · NYC", "Eastern Standard Time"),
            ("PST · LAX", "Pacific Standard Time"),
            ("GMT · London", "GMT Standard Time"),
            ("CET · Berlin", "W. Europe Standard Time"),
            ("JST · Tokyo", "Tokyo Standard Time"),
            ("SGT · Singapore", "Singapore Standard Time"),
        ];

        for (int i = 0; i < presets.Length; i++)
        {
            (string label, string tzId) = presets[i];
            if (currentPins.Any(p => string.Equals(p.TimeZoneId, tzId, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            Button chip = new()
            {
                Content = $"+ {label}",
                Style = (Style)FindResource("GhostButtonStyle"),
                FontSize = 11,
                Padding = new Thickness(8, 3, 8, 3),
                Margin = new Thickness(0, 0, 5, 5),
            };
            chip.Click += (_, _) =>
            {
                List<WorldClockPinConfig> updated = [.. _vm.Draft.Modules.Settings.Clock.WorldClocks];
                if (updated.Count < 8 && !updated.Any(p => string.Equals(p.TimeZoneId, tzId, StringComparison.OrdinalIgnoreCase)))
                {
                    updated.Add(new WorldClockPinConfig { Label = label, TimeZoneId = tzId });
                    _vm.UpdateDraft(c => c with
                    {
                        Modules = c.Modules with
                        {
                            Settings = c.Modules.Settings with
                            {
                                Clock = c.Modules.Settings.Clock with { WorldClocks = updated },
                            },
                        },
                    });
                    hostTarget.Children.Clear();
                    PopulateRuneSettingsPanel(hostTarget, "runic.clock");
                }
            };
            quickAdd.Children.Add(chip);
        }

        if (quickAdd.Children.Count > 0 && currentPins.Count < 8)
        {
            root.Children.Add(quickAdd);
        }

        return root;
    }
}
