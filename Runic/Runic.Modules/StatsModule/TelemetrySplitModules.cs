using System.Globalization;
using Runic.Core.Contracts;
using Runic.Core.Models;

namespace Runic.Modules.StatsModule;

/// <summary>
/// Standalone CPU Usage Rune (runic.cpu) with icon + percentage pill and pinnable area-graph popover.
/// </summary>
public sealed class CpuModule : IRunicModule, IPopoverModule
{
    public const string ModuleId = "runic.cpu";
    public const string PopoverId = "runic.cpu.popover";

    private readonly ISystemStatsService _statsService;
    private readonly Func<bool>? _isPinned;
    private readonly Action<bool>? _setPinned;
    private IModuleContext? _context;
    private bool _suspended;

    public string Id => ModuleId;
    public LayoutZone Zone => LayoutZone.Left;
    public int Order => 10;
    public string PopoverOwnerId => PopoverId;

    public CpuModule(ISystemStatsService statsService, Func<bool>? isPinned = null, Action<bool>? setPinned = null)
    {
        ArgumentNullException.ThrowIfNull(statsService);
        _statsService = statsService;
        _isPinned = isPinned;
        _setPinned = setPinned;
    }

    public IPopoverContent CreatePopoverContent() => new CpuPopoverContent(_statsService, _isPinned, _setPinned);

    public void Initialize(IModuleContext context)
    {
        _context = context;
        _statsService.Changed += OnStatsChanged;
    }

    public void OnSuspended() => _suspended = true;

    public void OnResumed()
    {
        _suspended = false;
        _context?.RequestInvalidate();
    }

    public ModuleSize Measure(float maxWidth, float maxHeight, float dpiScale)
    {
        _ = dpiScale;
        string pct = string.Create(CultureInfo.InvariantCulture, $"{_statsService.Current.CpuPercent:0}%");
        return new ModuleSize(Math.Min(maxWidth, Math.Max(46f, 22f + (pct.Length * 7f))), Math.Min(maxHeight, 24f));
    }

    public void Render(IRenderContext context, RectF bounds)
    {
        ArgumentNullException.ThrowIfNull(context);
        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float midY = bounds.Y + (bounds.Height * 0.5f);

        // Compact CPU chip icon
        RectF chip = new(bounds.X + (4f * dpi), midY - (4.5f * dpi), 9f * dpi, 9f * dpi);
        context.DrawRoundedRectStroke(chip, 1.5f * dpi, Math.Max(1f, dpi), tokens.AccentHex, 0.92f);
        context.DrawRoundedRect(new RectF(chip.X + (2.5f * dpi), chip.Y + (2.5f * dpi), 4f * dpi, 4f * dpi), 0.8f * dpi, tokens.AccentHex, 0.72f);

        string pct = string.Create(CultureInfo.InvariantCulture, $"{_statsService.Current.CpuPercent:0}%");
        context.DrawText(pct, chip.Right + (5f * dpi), midY, tokens.TextPrimaryHex, 0.96f, Math.Max(10f, tokens.BaseFontSizeDip - 1.5f), 600, true);
    }

    public PointerResult OnPointerEvent(PointerInput input) =>
        input.Kind == PointerEventKind.Down && input.Button == 0
            ? new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false)
            : default;

    private void OnStatsChanged(object? sender, SystemStatsSnapshot snapshot)
    {
        if (!_suspended) _context?.RequestInvalidate();
    }

    public ValueTask DisposeAsync()
    {
        _statsService.Changed -= OnStatsChanged;
        return ValueTask.CompletedTask;
    }
}

public sealed class CpuPopoverContent : IPopoverContent, IDetachablePopoverContent
{
    private readonly ISystemStatsService _statsService;
    private Func<bool>? _isPinned;
    private Action<bool>? _setPinned;
    private RectF _pinBtnPx = RectF.Empty;
    private RectF _closeBtnPx = RectF.Empty;

    public string Id => CpuModule.PopoverId;
    public float? PreferredMaxWidthDip => 320f;

    public CpuPopoverContent(ISystemStatsService statsService, Func<bool>? isPinned = null, Action<bool>? setPinned = null)
    {
        _statsService = statsService;
        _isPinned = isPinned;
        _setPinned = setPinned;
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
        return new ModuleSize(Math.Min(maxWidthDip, 320f), Math.Min(maxHeightDip, 212f));
    }

    public void Render(IRenderContext context, RectF contentBoundsPx)
    {
        ArgumentNullException.ThrowIfNull(context);
        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        context.DrawText("CPU Usage", contentBoundsPx.X, contentBoundsPx.Y + (11f * dpi), tokens.TextPrimaryHex, 1f, Math.Max(13f, tokens.BaseFontSizeDip + 1f), 600, false);

        float rightX = contentBoundsPx.Right;
        bool pinned = _isPinned?.Invoke() ?? false;
        if (pinned && _setPinned is not null)
        {
            _closeBtnPx = TelemetryDrawing.DrawCloseButton(context, rightX, contentBoundsPx.Y, tokens);
            rightX = _closeBtnPx.X - (6f * dpi);
        }
        else
        {
            _closeBtnPx = RectF.Empty;
        }

        _pinBtnPx = _setPinned is not null ? TelemetryDrawing.DrawPinButton(context, rightX, contentBoundsPx.Y, pinned, tokens) : RectF.Empty;
        TelemetryDrawing.RenderCpuPanel(context, contentBoundsPx.X, contentBoundsPx.Y + (30f * dpi), contentBoundsPx.Width, _statsService, tokens);
    }

    public bool IsHeaderControlAt(float x, float y) =>
        TelemetryDrawing.Contains(_pinBtnPx, x, y) || TelemetryDrawing.Contains(_closeBtnPx, x, y);

    public bool IsInteractiveAt(float x, float y) => IsHeaderControlAt(x, y);

    public PointerResult OnPointerEvent(PointerInput input)
    {
        if (input.Kind == PointerEventKind.Down && input.Button == 0 && _setPinned is not null)
        {
            if (TelemetryDrawing.Contains(_closeBtnPx, input.X, input.Y))
            {
                _setPinned(false);
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }

            if (TelemetryDrawing.Contains(_pinBtnPx, input.X, input.Y))
            {
                _setPinned(!(_isPinned?.Invoke() ?? false));
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }
        }

        return default;
    }
}

/// <summary>
/// Standalone Memory Usage Rune (runic.ram) with icon + percentage pill and pinnable area-graph popover.
/// </summary>
public sealed class RamModule : IRunicModule, IPopoverModule
{
    public const string ModuleId = "runic.ram";
    public const string PopoverId = "runic.ram.popover";

    private readonly ISystemStatsService _statsService;
    private readonly Func<bool>? _isPinned;
    private readonly Action<bool>? _setPinned;
    private IModuleContext? _context;
    private bool _suspended;

    public string Id => ModuleId;
    public LayoutZone Zone => LayoutZone.Left;
    public int Order => 11;
    public string PopoverOwnerId => PopoverId;

    public RamModule(ISystemStatsService statsService, Func<bool>? isPinned = null, Action<bool>? setPinned = null)
    {
        ArgumentNullException.ThrowIfNull(statsService);
        _statsService = statsService;
        _isPinned = isPinned;
        _setPinned = setPinned;
    }

    public IPopoverContent CreatePopoverContent() => new RamPopoverContent(_statsService, _isPinned, _setPinned);

    public void Initialize(IModuleContext context)
    {
        _context = context;
        _statsService.Changed += OnStatsChanged;
    }

    public void OnSuspended() => _suspended = true;

    public void OnResumed()
    {
        _suspended = false;
        _context?.RequestInvalidate();
    }

    public ModuleSize Measure(float maxWidth, float maxHeight, float dpiScale)
    {
        _ = dpiScale;
        string pct = string.Create(CultureInfo.InvariantCulture, $"{_statsService.Current.RamPercent:0}%");
        return new ModuleSize(Math.Min(maxWidth, Math.Max(46f, 22f + (pct.Length * 7f))), Math.Min(maxHeight, 24f));
    }

    public void Render(IRenderContext context, RectF bounds)
    {
        ArgumentNullException.ThrowIfNull(context);
        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float midY = bounds.Y + (bounds.Height * 0.5f);

        // Compact RAM stick icon
        RectF bar = new(bounds.X + (3f * dpi), midY - (3.5f * dpi), 11f * dpi, 6f * dpi);
        context.DrawRoundedRectStroke(bar, 1.2f * dpi, Math.Max(1f, dpi), TelemetryDrawing.GreenHex, 0.92f);
        context.DrawLine(bar.X + (2.5f * dpi), bar.Bottom, bar.X + (2.5f * dpi), bar.Bottom + (2f * dpi), Math.Max(1f, dpi), TelemetryDrawing.GreenHex, 0.78f);
        context.DrawLine(bar.X + (5.5f * dpi), bar.Bottom, bar.X + (5.5f * dpi), bar.Bottom + (2f * dpi), Math.Max(1f, dpi), TelemetryDrawing.GreenHex, 0.78f);
        context.DrawLine(bar.X + (8.5f * dpi), bar.Bottom, bar.X + (8.5f * dpi), bar.Bottom + (2f * dpi), Math.Max(1f, dpi), TelemetryDrawing.GreenHex, 0.78f);

        string pct = string.Create(CultureInfo.InvariantCulture, $"{_statsService.Current.RamPercent:0}%");
        context.DrawText(pct, bar.Right + (5f * dpi), midY, tokens.TextPrimaryHex, 0.96f, Math.Max(10f, tokens.BaseFontSizeDip - 1.5f), 600, true);
    }

    public PointerResult OnPointerEvent(PointerInput input) =>
        input.Kind == PointerEventKind.Down && input.Button == 0
            ? new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false)
            : default;

    private void OnStatsChanged(object? sender, SystemStatsSnapshot snapshot)
    {
        if (!_suspended) _context?.RequestInvalidate();
    }

    public ValueTask DisposeAsync()
    {
        _statsService.Changed -= OnStatsChanged;
        return ValueTask.CompletedTask;
    }
}

public sealed class RamPopoverContent : IPopoverContent, IDetachablePopoverContent
{
    private readonly ISystemStatsService _statsService;
    private Func<bool>? _isPinned;
    private Action<bool>? _setPinned;
    private RectF _pinBtnPx = RectF.Empty;
    private RectF _closeBtnPx = RectF.Empty;

    public string Id => RamModule.PopoverId;
    public float? PreferredMaxWidthDip => 320f;

    public RamPopoverContent(ISystemStatsService statsService, Func<bool>? isPinned = null, Action<bool>? setPinned = null)
    {
        _statsService = statsService;
        _isPinned = isPinned;
        _setPinned = setPinned;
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
        return new ModuleSize(Math.Min(maxWidthDip, 320f), Math.Min(maxHeightDip, 250f));
    }

    public void Render(IRenderContext context, RectF contentBoundsPx)
    {
        ArgumentNullException.ThrowIfNull(context);
        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        context.DrawText("Memory Usage", contentBoundsPx.X, contentBoundsPx.Y + (11f * dpi), tokens.TextPrimaryHex, 1f, Math.Max(13f, tokens.BaseFontSizeDip + 1f), 600, false);

        float rightX = contentBoundsPx.Right;
        bool pinned = _isPinned?.Invoke() ?? false;
        if (pinned && _setPinned is not null)
        {
            _closeBtnPx = TelemetryDrawing.DrawCloseButton(context, rightX, contentBoundsPx.Y, tokens);
            rightX = _closeBtnPx.X - (6f * dpi);
        }
        else
        {
            _closeBtnPx = RectF.Empty;
        }

        _pinBtnPx = _setPinned is not null ? TelemetryDrawing.DrawPinButton(context, rightX, contentBoundsPx.Y, pinned, tokens) : RectF.Empty;
        TelemetryDrawing.RenderRamPanel(context, contentBoundsPx.X, contentBoundsPx.Y + (30f * dpi), contentBoundsPx.Width, _statsService, tokens);
    }

    public bool IsHeaderControlAt(float x, float y) =>
        TelemetryDrawing.Contains(_pinBtnPx, x, y) || TelemetryDrawing.Contains(_closeBtnPx, x, y);

    public bool IsInteractiveAt(float x, float y) => IsHeaderControlAt(x, y);

    public PointerResult OnPointerEvent(PointerInput input)
    {
        if (input.Kind == PointerEventKind.Down && input.Button == 0 && _setPinned is not null)
        {
            if (TelemetryDrawing.Contains(_closeBtnPx, input.X, input.Y))
            {
                _setPinned(false);
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }

            if (TelemetryDrawing.Contains(_pinBtnPx, input.X, input.Y))
            {
                _setPinned(!(_isPinned?.Invoke() ?? false));
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }
        }

        return default;
    }
}

/// <summary>
/// Standalone GPU Usage Rune (runic.gpu) with icon + percentage pill and pinnable area-graph popover.
/// </summary>
public sealed class GpuModule : IRunicModule, IPopoverModule
{
    public const string ModuleId = "runic.gpu";
    public const string PopoverId = "runic.gpu.popover";

    private readonly ISystemStatsService _statsService;
    private readonly Func<bool>? _isPinned;
    private readonly Action<bool>? _setPinned;
    private IModuleContext? _context;
    private bool _suspended;

    public string Id => ModuleId;
    public LayoutZone Zone => LayoutZone.Left;
    public int Order => 12;
    public string PopoverOwnerId => PopoverId;

    public GpuModule(ISystemStatsService statsService, Func<bool>? isPinned = null, Action<bool>? setPinned = null)
    {
        ArgumentNullException.ThrowIfNull(statsService);
        _statsService = statsService;
        _isPinned = isPinned;
        _setPinned = setPinned;
    }

    public IPopoverContent CreatePopoverContent() => new GpuPopoverContent(_statsService, _isPinned, _setPinned);

    public void Initialize(IModuleContext context)
    {
        _context = context;
        _statsService.Changed += OnStatsChanged;
    }

    public void OnSuspended() => _suspended = true;

    public void OnResumed()
    {
        _suspended = false;
        _context?.RequestInvalidate();
    }

    public ModuleSize Measure(float maxWidth, float maxHeight, float dpiScale)
    {
        _ = dpiScale;
        string pct = _statsService.Current.GpuPercent.HasValue
            ? string.Create(CultureInfo.InvariantCulture, $"{_statsService.Current.GpuPercent.Value:0}%")
            : "—";
        return new ModuleSize(Math.Min(maxWidth, Math.Max(42f, 22f + (pct.Length * 7f))), Math.Min(maxHeight, 24f));
    }

    public void Render(IRenderContext context, RectF bounds)
    {
        ArgumentNullException.ThrowIfNull(context);
        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float midY = bounds.Y + (bounds.Height * 0.5f);

        // Compact GPU card icon
        string gpuAccent = string.Equals(tokens.ThemePresetId, "stone-core", StringComparison.OrdinalIgnoreCase)
            ? TelemetryDrawing.AmberHex
            : TelemetryDrawing.PurpleHex;
        RectF card = new(bounds.X + (3f * dpi), midY - (4.5f * dpi), 11f * dpi, 8.5f * dpi);
        context.DrawRoundedRectStroke(card, 1.5f * dpi, Math.Max(1f, dpi), gpuAccent, 0.92f);
        context.DrawCircle(card.X + (4f * dpi), card.Y + (4.25f * dpi), 1.8f * dpi, gpuAccent, 0.85f);
        context.DrawCircle(card.X + (8f * dpi), card.Y + (4.25f * dpi), 1.4f * dpi, gpuAccent, 0.65f);

        string pct = _statsService.Current.GpuPercent.HasValue
            ? string.Create(CultureInfo.InvariantCulture, $"{_statsService.Current.GpuPercent.Value:0}%")
            : "—";
        context.DrawText(pct, card.Right + (5f * dpi), midY, tokens.TextPrimaryHex, 0.96f, Math.Max(10f, tokens.BaseFontSizeDip - 1.5f), 600, true);
    }

    public PointerResult OnPointerEvent(PointerInput input) =>
        input.Kind == PointerEventKind.Down && input.Button == 0
            ? new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false)
            : default;

    private void OnStatsChanged(object? sender, SystemStatsSnapshot snapshot)
    {
        if (!_suspended) _context?.RequestInvalidate();
    }

    public ValueTask DisposeAsync()
    {
        _statsService.Changed -= OnStatsChanged;
        return ValueTask.CompletedTask;
    }
}

public sealed class GpuPopoverContent : IPopoverContent, IDetachablePopoverContent
{
    private readonly ISystemStatsService _statsService;
    private Func<bool>? _isPinned;
    private Action<bool>? _setPinned;
    private RectF _pinBtnPx = RectF.Empty;
    private RectF _closeBtnPx = RectF.Empty;

    public string Id => GpuModule.PopoverId;
    public float? PreferredMaxWidthDip => 320f;

    public GpuPopoverContent(ISystemStatsService statsService, Func<bool>? isPinned = null, Action<bool>? setPinned = null)
    {
        _statsService = statsService;
        _isPinned = isPinned;
        _setPinned = setPinned;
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
        return new ModuleSize(Math.Min(maxWidthDip, 320f), Math.Min(maxHeightDip, 212f));
    }

    public void Render(IRenderContext context, RectF contentBoundsPx)
    {
        ArgumentNullException.ThrowIfNull(context);
        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        context.DrawText("GPU Usage", contentBoundsPx.X, contentBoundsPx.Y + (11f * dpi), tokens.TextPrimaryHex, 1f, Math.Max(13f, tokens.BaseFontSizeDip + 1f), 600, false);

        float rightX = contentBoundsPx.Right;
        bool pinned = _isPinned?.Invoke() ?? false;
        if (pinned && _setPinned is not null)
        {
            _closeBtnPx = TelemetryDrawing.DrawCloseButton(context, rightX, contentBoundsPx.Y, tokens);
            rightX = _closeBtnPx.X - (6f * dpi);
        }
        else
        {
            _closeBtnPx = RectF.Empty;
        }

        _pinBtnPx = _setPinned is not null ? TelemetryDrawing.DrawPinButton(context, rightX, contentBoundsPx.Y, pinned, tokens) : RectF.Empty;
        TelemetryDrawing.RenderGpuPanel(context, contentBoundsPx.X, contentBoundsPx.Y + (30f * dpi), contentBoundsPx.Width, _statsService, tokens);
    }

    public bool IsHeaderControlAt(float x, float y) =>
        TelemetryDrawing.Contains(_pinBtnPx, x, y) || TelemetryDrawing.Contains(_closeBtnPx, x, y);

    public bool IsInteractiveAt(float x, float y) => IsHeaderControlAt(x, y);

    public PointerResult OnPointerEvent(PointerInput input)
    {
        if (input.Kind == PointerEventKind.Down && input.Button == 0 && _setPinned is not null)
        {
            if (TelemetryDrawing.Contains(_closeBtnPx, input.X, input.Y))
            {
                _setPinned(false);
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }

            if (TelemetryDrawing.Contains(_pinBtnPx, input.X, input.Y))
            {
                _setPinned(!(_isPinned?.Invoke() ?? false));
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }
        }

        return default;
    }
}

/// <summary>
/// Standalone Network Traffic Rune (runic.traffic) with live ↓/↑ rates pill and persistent totals popover.
/// </summary>
public sealed class TrafficModule : IRunicModule, IPopoverModule
{
    public const string ModuleId = "runic.traffic";
    public const string PopoverId = "runic.traffic.popover";

    private readonly ISystemStatsService _statsService;
    private readonly Func<bool>? _isPinned;
    private readonly Action<bool>? _setPinned;
    private IModuleContext? _context;
    private bool _suspended;

    public string Id => ModuleId;
    public LayoutZone Zone => LayoutZone.Left;
    public int Order => 13;
    public string PopoverOwnerId => PopoverId;

    public TrafficModule(ISystemStatsService statsService, Func<bool>? isPinned = null, Action<bool>? setPinned = null)
    {
        ArgumentNullException.ThrowIfNull(statsService);
        _statsService = statsService;
        _isPinned = isPinned;
        _setPinned = setPinned;
    }

    public IPopoverContent CreatePopoverContent() => new TrafficPopoverContent(_statsService, _isPinned, _setPinned);

    public void Initialize(IModuleContext context)
    {
        _context = context;
        _statsService.Changed += OnStatsChanged;
    }

    public void OnSuspended() => _suspended = true;

    public void OnResumed()
    {
        _suspended = false;
        _context?.RequestInvalidate();
    }

    public ModuleSize Measure(float maxWidth, float maxHeight, float dpiScale)
    {
        _ = dpiScale;
        SystemStatsSnapshot s = _statsService.Current;
        string text = string.Create(CultureInfo.InvariantCulture, $"↓{TelemetryDrawing.FormatRateShort(s.NetDownBps)} ↑{TelemetryDrawing.FormatRateShort(s.NetUpBps)}");
        return new ModuleSize(Math.Min(maxWidth, Math.Max(68f, (text.Length * 6.5f) + 12f)), Math.Min(maxHeight, 24f));
    }

    public void Render(IRenderContext context, RectF bounds)
    {
        ArgumentNullException.ThrowIfNull(context);
        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        SystemStatsSnapshot s = _statsService.Current;
        float midY = bounds.Y + (bounds.Height * 0.5f);
        float fs = Math.Max(10f, tokens.BaseFontSizeDip - 1.5f);

        string down = string.Create(CultureInfo.InvariantCulture, $"↓{TelemetryDrawing.FormatRateShort(s.NetDownBps)}");
        string up = string.Create(CultureInfo.InvariantCulture, $"↑{TelemetryDrawing.FormatRateShort(s.NetUpBps)}");

        float x = bounds.X + (4f * dpi);
        context.DrawText(down, x, midY, TelemetryDrawing.GreenHex, 0.96f, fs, 600, true);
        float dw = context.MeasureTextWidth(down, fs, 600, true);
        context.DrawText(up, x + dw + (6f * dpi), midY, TelemetryDrawing.BlueHex, 0.96f, fs, 600, true);
    }

    public PointerResult OnPointerEvent(PointerInput input) =>
        input.Kind == PointerEventKind.Down && input.Button == 0
            ? new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false)
            : default;

    private void OnStatsChanged(object? sender, SystemStatsSnapshot snapshot)
    {
        if (!_suspended) _context?.RequestInvalidate();
    }

    public ValueTask DisposeAsync()
    {
        _statsService.Changed -= OnStatsChanged;
        return ValueTask.CompletedTask;
    }
}

public sealed class TrafficPopoverContent : IPopoverContent, IDetachablePopoverContent
{
    private readonly ISystemStatsService _statsService;
    private Func<bool>? _isPinned;
    private Action<bool>? _setPinned;
    private RectF _pinBtnPx = RectF.Empty;
    private RectF _closeBtnPx = RectF.Empty;
    private RectF _resetBtnPx = RectF.Empty;

    public string Id => TrafficModule.PopoverId;
    public float? PreferredMaxWidthDip => 332f;

    public TrafficPopoverContent(ISystemStatsService statsService, Func<bool>? isPinned = null, Action<bool>? setPinned = null)
    {
        _statsService = statsService;
        _isPinned = isPinned;
        _setPinned = setPinned;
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
        return new ModuleSize(Math.Min(maxWidthDip, 332f), Math.Min(maxHeightDip, 260f));
    }

    public void Render(IRenderContext context, RectF contentBoundsPx)
    {
        ArgumentNullException.ThrowIfNull(context);
        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float font = tokens.BaseFontSizeDip;

        context.DrawText("Network Traffic", contentBoundsPx.X, contentBoundsPx.Y + (11f * dpi), tokens.TextPrimaryHex, 1f, Math.Max(13f, font + 1f), 600, false);

        float rightX = contentBoundsPx.Right;
        bool pinned = _isPinned?.Invoke() ?? false;
        if (pinned && _setPinned is not null)
        {
            _closeBtnPx = TelemetryDrawing.DrawCloseButton(context, rightX, contentBoundsPx.Y, tokens);
            rightX = _closeBtnPx.X - (6f * dpi);
        }
        else
        {
            _closeBtnPx = RectF.Empty;
        }

        if (_setPinned is not null)
        {
            _pinBtnPx = TelemetryDrawing.DrawPinButton(context, rightX, contentBoundsPx.Y, pinned, tokens);
            rightX = _pinBtnPx.X - (6f * dpi);
        }
        else
        {
            _pinBtnPx = RectF.Empty;
        }

        float rw = 64f * dpi;
        _resetBtnPx = new RectF(rightX - rw, contentBoundsPx.Y, rw, 22f * dpi);
        context.DrawRoundedRect(_resetBtnPx, 6f * dpi, tokens.BorderColorHex, 0.12f);
        float rfs = Math.Max(9.5f, font - 2f);
        float rtw = context.MeasureTextWidth("Reset All", rfs, 600, false);
        context.DrawText("Reset All", _resetBtnPx.X + ((rw - rtw) * 0.5f), _resetBtnPx.Y + (11f * dpi), tokens.TextSecondaryHex, 0.94f, rfs, 600, false);

        TelemetryDrawing.RenderTrafficPanel(context, contentBoundsPx.X, contentBoundsPx.Y + (30f * dpi), contentBoundsPx.Width, _statsService, tokens);
    }

    public bool IsHeaderControlAt(float x, float y) =>
        TelemetryDrawing.Contains(_pinBtnPx, x, y)
        || TelemetryDrawing.Contains(_closeBtnPx, x, y)
        || TelemetryDrawing.Contains(_resetBtnPx, x, y);

    public bool IsInteractiveAt(float x, float y) => IsHeaderControlAt(x, y);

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
            _setPinned(!(_isPinned?.Invoke() ?? false));
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        if (TelemetryDrawing.Contains(_resetBtnPx, input.X, input.Y))
        {
            _statsService.ResetTrafficTotals();
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        return default;
    }
}
