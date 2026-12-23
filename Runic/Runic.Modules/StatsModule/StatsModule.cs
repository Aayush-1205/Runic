using System.Globalization;
using Runic.Core.Contracts;
using Runic.Core.Models;

namespace Runic.Modules.StatsModule;

/// <summary>
/// Pure net10.0 grouped telemetry Rune (runic.stats) combining whichever of
/// CPU, RAM, GPU, and Network Traffic the user enables into one bar pill and
/// one unified dialog with compact tab chips + pin toggle.
/// </summary>
public sealed class StatsModule : IRunicModule, IPopoverModule
{
    public const string ModuleId = "runic.stats";
    public const string PopoverId = "runic.stats.popover";

    private readonly ISystemStatsService _statsService;
    private readonly Func<bool>? _isPinned;
    private readonly Action<bool>? _setPinned;
    private IModuleContext? _context;
    private bool _showCpu = true;
    private bool _showRam = true;
    private bool _showGpu = true;
    private bool _showNetwork = true;
    private bool _suspended;

    public string Id => ModuleId;
    public LayoutZone Zone => LayoutZone.Left;
    public int Order => 10;
    public string PopoverOwnerId => PopoverId;

    public StatsModule(ISystemStatsService statsService, Func<bool>? isPinned = null, Action<bool>? setPinned = null)
    {
        ArgumentNullException.ThrowIfNull(statsService);
        _statsService = statsService;
        _isPinned = isPinned;
        _setPinned = setPinned;
    }

    public IPopoverContent CreatePopoverContent() =>
        new StatsPopoverContent(_statsService, _showCpu, _showRam, _showGpu, _showNetwork, _isPinned, _setPinned);

    public void Initialize(IModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        _showCpu = ParseBool(context.Settings, "showCpu", true);
        _showRam = ParseBool(context.Settings, "showRam", true);
        _showGpu = ParseBool(context.Settings, "showGpu", true);
        _showNetwork = ParseBool(context.Settings, "showNetwork", true);
        _statsService.Changed += OnStatsChanged;
    }

    public void OnSuspended()
    {
        _suspended = true;
    }

    public void OnResumed()
    {
        _suspended = false;
        _context?.RequestInvalidate();
    }

    public ModuleSize Measure(float maxWidth, float maxHeight, float dpiScale)
    {
        _ = dpiScale;
        string text = FormatBarText(_statsService.Current);
        float estWidth = (text.Length * 6.4f) + 12f;
        return new ModuleSize(Math.Min(maxWidth, Math.Max(54f, estWidth)), Math.Min(maxHeight, 24f));
    }

    public void Render(IRenderContext context, RectF bounds)
    {
        ArgumentNullException.ThrowIfNull(context);
        ThemeTokens tokens = context.Tokens;
        string text = FormatBarText(_statsService.Current);
        float font = Math.Max(10f, tokens.BaseFontSizeDip - 1.5f);
        context.DrawText(text, bounds.X + (3f * context.DpiScale), bounds.Y + (bounds.Height * 0.5f), tokens.TextPrimaryHex, 0.94f, font, tokens.FontWeight, tabularNumerals: true);
    }

    public PointerResult OnPointerEvent(PointerInput input) =>
        input.Kind == PointerEventKind.Down && input.Button == 0
            ? new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false)
            : default;

    internal static string FormatRate(float bps) => TelemetryDrawing.FormatRateShort(bps);

    private string FormatBarText(SystemStatsSnapshot s)
    {
        List<string> parts = [];
        if (_showCpu)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"CPU {s.CpuPercent:0}%"));
        }

        if (_showRam)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"RAM {s.RamPercent:0}%"));
        }

        if (_showGpu)
        {
            parts.Add(s.GpuPercent.HasValue
                ? string.Create(CultureInfo.InvariantCulture, $"GPU {s.GpuPercent.Value:0}%")
                : "GPU —");
        }

        if (_showNetwork)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"↓{TelemetryDrawing.FormatRateShort(s.NetDownBps)} ↑{TelemetryDrawing.FormatRateShort(s.NetUpBps)}"));
        }

        if (parts.Count == 0)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"CPU {s.CpuPercent:0}%"));
        }

        return string.Join("  ", parts);
    }

    private void OnStatsChanged(object? sender, SystemStatsSnapshot snapshot)
    {
        if (!_suspended)
        {
            _context?.RequestInvalidate();
        }
    }

    private static bool ParseBool(IReadOnlyDictionary<string, string> settings, string key, bool fallback) =>
        settings.TryGetValue(key, out string? raw) && bool.TryParse(raw, out bool value) ? value : fallback;

    public ValueTask DisposeAsync()
    {
        _statsService.Changed -= OnStatsChanged;
        return ValueTask.CompletedTask;
    }
}

public sealed class StatsPopoverContent : IPopoverContent, IDetachablePopoverContent
{
    private const float PreferredWidthDip = 336f;

    private readonly ISystemStatsService _statsService;
    private Func<bool>? _isPinned;
    private Action<bool>? _setPinned;
    private readonly List<TelemetryTab> _tabs = [];
    private readonly List<(TelemetryTab Tab, RectF Bounds)> _tabHits = [];
    private TelemetryTab _activeTab;
    private RectF _pinBtnPx = RectF.Empty;
    private RectF _closeBtnPx = RectF.Empty;
    private RectF _resetBtnPx = RectF.Empty;

    public string Id => StatsModule.PopoverId;
    public float? PreferredMaxWidthDip => PreferredWidthDip;

    public StatsPopoverContent(
        ISystemStatsService statsService,
        bool showCpu = true,
        bool showRam = true,
        bool showGpu = true,
        bool showNetwork = true,
        Func<bool>? isPinned = null,
        Action<bool>? setPinned = null)
    {
        ArgumentNullException.ThrowIfNull(statsService);
        _statsService = statsService;
        _isPinned = isPinned;
        _setPinned = setPinned;

        if (showCpu) _tabs.Add(TelemetryTab.Cpu);
        if (showRam) _tabs.Add(TelemetryTab.Ram);
        if (showGpu) _tabs.Add(TelemetryTab.Gpu);
        if (showNetwork) _tabs.Add(TelemetryTab.Traffic);
        if (_tabs.Count == 0)
        {
            _tabs.Add(TelemetryTab.Cpu);
            _tabs.Add(TelemetryTab.Ram);
            _tabs.Add(TelemetryTab.Gpu);
            _tabs.Add(TelemetryTab.Traffic);
        }

        _activeTab = _tabs[0];
    }

    public void BindPinCallbacks(Func<bool> isPinned, Action<bool> setPinned)
    {
        _isPinned = isPinned;
        _setPinned = setPinned;
    }

    public void OnOpened() => _statsService.SampleNow();

    public ModuleSize Measure(float maxWidthDip, float maxHeightDip, float dpiScale)
    {
        _ = dpiScale;
        float contentH = _activeTab switch
        {
            TelemetryTab.Cpu => 184f,
            TelemetryTab.Ram => 222f,
            TelemetryTab.Gpu => 184f,
            TelemetryTab.Traffic => 232f,
            _ => 200f,
        };
        float totalH = 58f + contentH;
        return new ModuleSize(Math.Min(maxWidthDip, PreferredWidthDip), Math.Min(maxHeightDip, totalH));
    }

    public void Render(IRenderContext context, RectF contentBoundsPx)
    {
        ArgumentNullException.ThrowIfNull(context);
        _tabHits.Clear();
        _resetBtnPx = RectF.Empty;

        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float font = tokens.BaseFontSizeDip;
        float x = contentBoundsPx.X;
        float y = contentBoundsPx.Y;
        float w = contentBoundsPx.Width;

        string title = _activeTab switch
        {
            TelemetryTab.Cpu => "CPU Usage",
            TelemetryTab.Ram => "Memory Usage",
            TelemetryTab.Gpu => "GPU Usage",
            TelemetryTab.Traffic => "Network Traffic",
            _ => "System Telemetry",
        };
        context.DrawText(title, x, y + (11f * dpi), tokens.TextPrimaryHex, 1f, Math.Max(13f, font + 1f), 600, false);

        float rightX = contentBoundsPx.Right;
        bool pinned = _isPinned?.Invoke() ?? false;
        if (pinned && _setPinned is not null)
        {
            _closeBtnPx = TelemetryDrawing.DrawCloseButton(context, rightX, y, tokens);
            rightX = _closeBtnPx.X - (6f * dpi);
        }
        else
        {
            _closeBtnPx = RectF.Empty;
        }

        if (_setPinned is not null)
        {
            _pinBtnPx = TelemetryDrawing.DrawPinButton(context, rightX, y, pinned, tokens);
            rightX = _pinBtnPx.X - (6f * dpi);
        }
        else
        {
            _pinBtnPx = RectF.Empty;
        }

        if (_activeTab == TelemetryTab.Traffic)
        {
            float rw = 64f * dpi;
            _resetBtnPx = new RectF(rightX - rw, y, rw, 22f * dpi);
            context.DrawRoundedRect(_resetBtnPx, 6f * dpi, tokens.BorderColorHex, 0.12f);
            float rfs = Math.Max(9.5f, font - 2f);
            float rtw = context.MeasureTextWidth("Reset All", rfs, 600, false);
            context.DrawText("Reset All", _resetBtnPx.X + ((rw - rtw) * 0.5f), _resetBtnPx.Y + (11f * dpi), tokens.TextSecondaryHex, 0.94f, rfs, 600, false);
        }

        y += 28f * dpi;

        // Compact tab chips
        float chipX = x;
        float chipH = 22f * dpi;
        float chipFs = Math.Max(9.5f, font - 2f);
        for (int i = 0; i < _tabs.Count; i++)
        {
            TelemetryTab tab = _tabs[i];
            string label = TabLabel(tab);
            float tw = context.MeasureTextWidth(label, chipFs, 600, false);
            float cw = tw + (16f * dpi);
            RectF chip = new(chipX, y, cw, chipH);
            bool active = tab == _activeTab;

            context.DrawRoundedRect(chip, 6f * dpi, active ? tokens.AccentHex : tokens.BorderColorHex, active ? 0.26f : 0.10f);
            if (active)
            {
                context.DrawRoundedRectStroke(chip, 6f * dpi, Math.Max(1f, dpi * 0.8f), tokens.AccentHex, 0.55f);
            }

            context.DrawText(label, chip.X + (8f * dpi), chip.Y + (chipH * 0.5f), active ? tokens.AccentHex : tokens.TextSecondaryHex, active ? 1f : 0.88f, chipFs, 600, false);
            _tabHits.Add((tab, chip));
            chipX += cw + (6f * dpi);
        }

        y += 30f * dpi;

        switch (_activeTab)
        {
            case TelemetryTab.Cpu:
                TelemetryDrawing.RenderCpuPanel(context, x, y, w, _statsService, tokens);
                break;
            case TelemetryTab.Ram:
                TelemetryDrawing.RenderRamPanel(context, x, y, w, _statsService, tokens);
                break;
            case TelemetryTab.Gpu:
                TelemetryDrawing.RenderGpuPanel(context, x, y, w, _statsService, tokens);
                break;
            case TelemetryTab.Traffic:
                TelemetryDrawing.RenderTrafficPanel(context, x, y, w, _statsService, tokens);
                break;
        }
    }

    public bool IsHeaderControlAt(float x, float y) =>
        TelemetryDrawing.Contains(_pinBtnPx, x, y)
        || TelemetryDrawing.Contains(_closeBtnPx, x, y)
        || TelemetryDrawing.Contains(_resetBtnPx, x, y);

    public bool IsInteractiveAt(float x, float y)
    {
        if (IsHeaderControlAt(x, y))
        {
            return true;
        }

        for (int i = 0; i < _tabHits.Count; i++)
        {
            if (TelemetryDrawing.Contains(_tabHits[i].Bounds, x, y))
            {
                return true;
            }
        }

        return false;
    }

    public PointerResult OnPointerEvent(PointerInput input)
    {
        if (input.Kind != PointerEventKind.Down || input.Button != 0)
        {
            return default;
        }

        if (_setPinned is not null && TelemetryDrawing.Contains(_closeBtnPx, input.X, input.Y))
        {
            _setPinned(false);
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        if (_setPinned is not null && TelemetryDrawing.Contains(_pinBtnPx, input.X, input.Y))
        {
            bool nextPinned = !(_isPinned?.Invoke() ?? false);
            _setPinned(nextPinned);
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        if (TelemetryDrawing.Contains(_resetBtnPx, input.X, input.Y))
        {
            _statsService.ResetTrafficTotals();
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        for (int i = 0; i < _tabHits.Count; i++)
        {
            if (TelemetryDrawing.Contains(_tabHits[i].Bounds, input.X, input.Y))
            {
                _activeTab = _tabHits[i].Tab;
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }
        }

        return default;
    }

    private static string TabLabel(TelemetryTab tab) => tab switch
    {
        TelemetryTab.Cpu => "CPU",
        TelemetryTab.Ram => "RAM",
        TelemetryTab.Gpu => "GPU",
        TelemetryTab.Traffic => "Traffic",
        _ => "Stats",
    };

    private enum TelemetryTab
    {
        Cpu,
        Ram,
        Gpu,
        Traffic,
    }
}
