using System.Globalization;
using Runic.Core.Contracts;
using Runic.Core.Models;

namespace Runic.Modules.TimerModule;

/// <summary>
/// Pure net10.0 Pomodoro / Countdown sub-pill Rune using a UTC target timestamp.
/// Runs a 1s visual Timer strictly while actively running AND visible (0% CPU when paused/idle).
/// Fires a PriorityAlertQueue notification on completion.
/// </summary>
public sealed class TimerModule : IRunicModule, IPopoverModule
{
    public const string ModuleId = "runic.timer";
    public const string PopoverId = "runic.timer.popover";

    private readonly Lock _gate = new();
    private IModuleContext? _context;
    private Timer? _tickTimer;
    private DateTimeOffset? _endUtc;
    private TimeSpan _remainingPaused;
    private int _focusMinutes = 25;
    private int _shortBreakMinutes = 5;
    private int _longBreakMinutes = 15;
    private bool _notifyOnComplete = true;
    private bool _isRunning;
    private bool _suspended;
    private bool _disposed;
    private IDisposable? _activeAlertLease;

    public string Id => ModuleId;
    public LayoutZone Zone => LayoutZone.Center;
    public int Order => 20;
    public string PopoverOwnerId => PopoverId;

    internal int FocusMinutes => _focusMinutes;
    internal int ShortBreakMinutes => _shortBreakMinutes;
    internal int LongBreakMinutes => _longBreakMinutes;

    public bool IsRunning
    {
        get
        {
            lock (_gate)
            {
                return _isRunning;
            }
        }
    }

    public IPopoverContent CreatePopoverContent() => new TimerPopoverContent(this);

    public void Initialize(IModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        lock (_gate)
        {
            _context = context;
            _focusMinutes = ParseInt(context.Settings, "focusMinutes", 25, 1, 180);
            _shortBreakMinutes = ParseInt(context.Settings, "shortBreakMinutes", 5, 1, 60);
            _longBreakMinutes = ParseInt(context.Settings, "longBreakMinutes", 15, 1, 90);
            _notifyOnComplete = ParseBool(context.Settings, "notifyOnComplete", true);
            _remainingPaused = TimeSpan.FromMinutes(_focusMinutes);
            _tickTimer = new Timer(_ => OnTick(), null, Timeout.Infinite, Timeout.Infinite);
        }
    }

    public void OnSuspended()
    {
        lock (_gate)
        {
            _suspended = true;
            _ = _tickTimer?.Change(Timeout.Infinite, Timeout.Infinite);
        }
    }

    public void OnResumed()
    {
        lock (_gate)
        {
            _suspended = false;
            if (_isRunning && !_disposed)
            {
                _ = _tickTimer?.Change(0, 1000);
            }
        }
    }

    public TimeSpan GetRemaining()
    {
        lock (_gate)
        {
            if (_isRunning && _endUtc is { } end)
            {
                TimeSpan left = end - DateTimeOffset.UtcNow;
                return left > TimeSpan.Zero ? left : TimeSpan.Zero;
            }

            return _remainingPaused;
        }
    }

    public void StartPreset(int minutes)
    {
        TimeSpan dur = TimeSpan.FromMinutes(Math.Clamp(minutes, 1, 180));
        lock (_gate)
        {
            _remainingPaused = dur;
            _endUtc = DateTimeOffset.UtcNow + dur;
            _isRunning = true;
            if (!_suspended && !_disposed)
            {
                _ = _tickTimer?.Change(1000, 1000);
            }
        }

        _context?.RequestInvalidate();
    }

    public void ToggleStartPause()
    {
        lock (_gate)
        {
            if (_isRunning)
            {
                _remainingPaused = _endUtc.HasValue && _endUtc.Value > DateTimeOffset.UtcNow
                    ? _endUtc.Value - DateTimeOffset.UtcNow
                    : TimeSpan.FromMinutes(_focusMinutes);
                _endUtc = null;
                _isRunning = false;
                _ = _tickTimer?.Change(Timeout.Infinite, Timeout.Infinite);
            }
            else
            {
                if (_remainingPaused <= TimeSpan.Zero)
                {
                    _remainingPaused = TimeSpan.FromMinutes(_focusMinutes);
                }

                _endUtc = DateTimeOffset.UtcNow + _remainingPaused;
                _isRunning = true;
                if (!_suspended && !_disposed)
                {
                    _ = _tickTimer?.Change(1000, 1000);
                }
            }
        }

        _context?.RequestInvalidate();
    }

    public void Reset()
    {
        lock (_gate)
        {
            _isRunning = false;
            _endUtc = null;
            _remainingPaused = TimeSpan.FromMinutes(_focusMinutes);
            _ = _tickTimer?.Change(Timeout.Infinite, Timeout.Infinite);
        }

        _context?.RequestInvalidate();
    }

    public ModuleSize Measure(float maxWidth, float maxHeight, float dpiScale)
    {
        _ = dpiScale;
        return new ModuleSize(Math.Min(maxWidth, 62f), Math.Min(maxHeight, 24f));
    }

    public void Render(IRenderContext context, RectF bounds)
    {
        ArgumentNullException.ThrowIfNull(context);
        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        TimeSpan left = GetRemaining();
        string text = left.TotalHours >= 1
            ? string.Create(CultureInfo.InvariantCulture, $"{(int)left.TotalHours}:{left.Minutes:00}:{left.Seconds:00}")
            : string.Create(CultureInfo.InvariantCulture, $"{left.Minutes:00}:{left.Seconds:00}");

        float midY = bounds.Y + (bounds.Height * 0.5f);
        string dotHex = IsRunning ? tokens.AccentHex : tokens.TextSecondaryHex;
        context.DrawCircle(bounds.X + (6f * dpi), midY, 2.8f * dpi, dotHex, IsRunning ? 1f : 0.6f);
        context.DrawText(text, bounds.X + (14f * dpi), midY, IsRunning ? tokens.TextPrimaryHex : tokens.TextSecondaryHex, 0.96f, Math.Max(10.5f, tokens.BaseFontSizeDip - 1f), 600, true);
    }

    public PointerResult OnPointerEvent(PointerInput input) =>
        input.Kind == PointerEventKind.Down && input.Button == 0
            ? new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false)
            : default;

    private void OnTick()
    {
        bool completed = false;
        IModuleContext? ctx;
        bool notify;
        lock (_gate)
        {
            if (_disposed || !_isRunning || _endUtc is not { } end)
            {
                return;
            }

            if (DateTimeOffset.UtcNow >= end)
            {
                _isRunning = false;
                _endUtc = null;
                _remainingPaused = TimeSpan.FromMinutes(_focusMinutes);
                _ = _tickTimer?.Change(Timeout.Infinite, Timeout.Infinite);
                completed = true;
            }

            ctx = _context;
            notify = _notifyOnComplete;
        }

        if (completed && notify && ctx is not null)
        {
            _activeAlertLease?.Dispose();
            _activeAlertLease = ctx.EnqueueAlert(new AlertItem(
                Guid.NewGuid(),
                SourceId: ModuleId,
                Title: "Timer Complete",
                Subtitle: "Focus session finished",
                Priority: AlertPriority.High,
                EnqueuedAt: DateTimeOffset.UtcNow,
                Duration: TimeSpan.FromSeconds(8),
                ReplaceKey: "runic.timer.done"));
        }

        if (!_suspended)
        {
            ctx?.RequestInvalidate();
        }
    }

    private static bool ParseBool(IReadOnlyDictionary<string, string> settings, string key, bool fallback) =>
        settings.TryGetValue(key, out string? raw) && bool.TryParse(raw, out bool value) ? value : fallback;

    private static int ParseInt(IReadOnlyDictionary<string, string> settings, string key, int fallback, int min, int max) =>
        settings.TryGetValue(key, out string? raw) && int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v)
            ? Math.Clamp(v, min, max)
            : fallback;

    public async ValueTask DisposeAsync()
    {
        Timer? timer;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            timer = _tickTimer;
            _tickTimer = null;
        }

        _activeAlertLease?.Dispose();
        _activeAlertLease = null;
        if (timer is not null)
        {
            await timer.DisposeAsync().ConfigureAwait(false);
        }
    }
}

public sealed class TimerPopoverContent : IPopoverContent
{
    private const float PreferredWidthDip = 256f;
    private readonly TimerModule _module;
    private RectF _toggleBtnPx = RectF.Empty;
    private RectF _resetBtnPx = RectF.Empty;
    private readonly List<(RectF Bounds, int Minutes)> _presets = [];

    public string Id => TimerModule.PopoverId;

    public TimerPopoverContent(TimerModule module)
    {
        ArgumentNullException.ThrowIfNull(module);
        _module = module;
    }

    public ModuleSize Measure(float maxWidthDip, float maxHeightDip, float dpiScale)
    {
        _ = dpiScale;
        return new ModuleSize(Math.Min(maxWidthDip, PreferredWidthDip), Math.Min(maxHeightDip, 148f));
    }

    public void Render(IRenderContext context, RectF contentBoundsPx)
    {
        ArgumentNullException.ThrowIfNull(context);
        _presets.Clear();
        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float font = tokens.BaseFontSizeDip;
        float y = contentBoundsPx.Y;

        context.DrawText("Focus Timer", contentBoundsPx.X, y + (10f * dpi), tokens.TextPrimaryHex, 1f, Math.Max(12f, font + 0.5f), 600, false);
        y += 28f * dpi;

        TimeSpan left = _module.GetRemaining();
        string big = left.TotalHours >= 1
            ? string.Create(CultureInfo.InvariantCulture, $"{(int)left.TotalHours}:{left.Minutes:00}:{left.Seconds:00}")
            : string.Create(CultureInfo.InvariantCulture, $"{left.Minutes:00}:{left.Seconds:00}");
        float bigFont = Math.Max(26f, font + 16f);
        float bw = context.MeasureTextWidth(big, bigFont, 600, true);
        context.DrawText(big, contentBoundsPx.X + ((contentBoundsPx.Width - bw) * 0.5f), y + (18f * dpi), tokens.TextPrimaryHex, 1f, bigFont, 600, true);
        y += 44f * dpi;

        float btnH = 26f * dpi;
        float halfW = (contentBoundsPx.Width - (8f * dpi)) * 0.5f;
        _toggleBtnPx = new RectF(contentBoundsPx.X, y, halfW, btnH);
        _resetBtnPx = new RectF(contentBoundsPx.X + halfW + (8f * dpi), y, halfW, btnH);

        string toggleLabel = _module.IsRunning ? "Pause" : "Start";
        context.DrawRoundedRect(_toggleBtnPx, 6f * dpi, tokens.AccentHex, _module.IsRunning ? 0.25f : 0.85f);
        float tw = context.MeasureTextWidth(toggleLabel, font - 0.5f, 600, false);
        context.DrawText(toggleLabel, _toggleBtnPx.X + ((halfW - tw) * 0.5f), y + (btnH * 0.5f), _module.IsRunning ? tokens.TextPrimaryHex : "#0B0D12", 1f, font - 0.5f, 600, false);

        context.DrawRoundedRect(_resetBtnPx, 6f * dpi, tokens.BorderColorHex, 0.14f);
        float rw = context.MeasureTextWidth("Reset", font - 0.5f, 500, false);
        context.DrawText("Reset", _resetBtnPx.X + ((halfW - rw) * 0.5f), y + (btnH * 0.5f), tokens.TextPrimaryHex, 0.92f, font - 0.5f, 500, false);
        y += btnH + (10f * dpi);

        (string Label, int Min)[] chips =
        [
            (string.Create(CultureInfo.InvariantCulture, $"{_module.FocusMinutes}m"), _module.FocusMinutes),
            (string.Create(CultureInfo.InvariantCulture, $"{_module.ShortBreakMinutes}m"), _module.ShortBreakMinutes),
            (string.Create(CultureInfo.InvariantCulture, $"{_module.LongBreakMinutes}m"), _module.LongBreakMinutes),
            ("1h", 60),
        ];

        float chipGap = 6f * dpi;
        float chipW = (contentBoundsPx.Width - (chipGap * 3f)) / 4f;
        float chipH = 22f * dpi;
        for (int i = 0; i < chips.Length; i++)
        {
            RectF r = new(contentBoundsPx.X + (i * (chipW + chipGap)), y, chipW, chipH);
            _presets.Add((r, chips[i].Min));
            context.DrawRoundedRect(r, 5f * dpi, tokens.BorderColorHex, 0.10f);
            float cw = context.MeasureTextWidth(chips[i].Label, font - 1.5f, 500, true);
            context.DrawText(chips[i].Label, r.X + ((chipW - cw) * 0.5f), r.Y + (chipH * 0.5f), tokens.TextSecondaryHex, 0.92f, font - 1.5f, 500, true);
        }
    }

    public PointerResult OnPointerEvent(PointerInput input)
    {
        if (input.Kind != PointerEventKind.Down || input.Button != 0)
        {
            return default;
        }

        if (Contains(_toggleBtnPx, input.X, input.Y))
        {
            _module.ToggleStartPause();
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        if (Contains(_resetBtnPx, input.X, input.Y))
        {
            _module.Reset();
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        for (int i = 0; i < _presets.Count; i++)
        {
            if (Contains(_presets[i].Bounds, input.X, input.Y))
            {
                _module.StartPreset(_presets[i].Minutes);
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }
        }

        return default;
    }

    private static bool Contains(RectF r, float x, float y) =>
        !r.IsEmpty && x >= r.X && x < r.Right && y >= r.Y && y < r.Bottom;
}
