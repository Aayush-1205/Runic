using System.Globalization;
using Runic.Core.Contracts;
using Runic.Core.Models;

namespace Runic.Modules.ClockModule;

/// <summary>
/// Pure net10.0 Clock &amp; Calendar Rune waking strictly on exact minute boundaries
/// (or second boundaries only when showSeconds is true). Clicking toggles CalendarPopoverContent.
/// </summary>
public sealed class ClockModule : IRunicModule, IPopoverModule
{
    public const string ModuleId = "runic.clock";

    private readonly Lock _gate = new();
    private readonly IReadOnlyList<(string Label, string TimeZoneId)> _worldClocks;

    private IModuleContext? _context;
    private Timer? _clockTimer;

    private bool _showSeconds;
    private bool _use24Hour = true;
    private bool _showDate;
    private float _fontSizeDip = 12.5f;
    private bool _isSuspended;
    private bool _disposed;
    private string _cachedText = string.Empty;

    public string Id => ModuleId;
    public LayoutZone Zone => LayoutZone.Right;
    public int Order => 10;
    public string PopoverOwnerId => "runic.clock.calendar";

    public ClockModule(IReadOnlyList<(string Label, string TimeZoneId)>? worldClocks = null)
    {
        _worldClocks = worldClocks ?? [];
    }

    public void Initialize(IModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        lock (_gate)
        {
            _context = context;
            _showSeconds = ParseBool(context.Settings, "showSeconds", fallback: false);
            _use24Hour = ParseBool(context.Settings, "use24Hour", fallback: true);
            _showDate = ParseBool(context.Settings, "showDate", fallback: false);
            _fontSizeDip = Math.Clamp(ParseFloat(context.Settings, "baseFontSizeDip", fallback: context.Theme.ActiveTokens.BaseFontSizeDip), 9f, 24f);

            _cachedText = FormatDisplay(DateTimeOffset.Now, _showSeconds, _use24Hour, _showDate);
            _clockTimer = new Timer(OnClockTick, null, Timeout.Infinite, Timeout.Infinite);

            if (!_isSuspended)
            {
                ScheduleNextTickLocked();
            }
        }
    }

    public IPopoverContent CreatePopoverContent() => new CalendarPopoverContent(_worldClocks, _use24Hour);

    public void OnSuspended()
    {
        lock (_gate)
        {
            _isSuspended = true;
            _ = _clockTimer?.Change(Timeout.Infinite, Timeout.Infinite);
        }
    }

    public void OnResumed()
    {
        IModuleContext? ctx;
        bool changed;

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _isSuspended = false;
            string next = FormatDisplay(DateTimeOffset.Now, _showSeconds, _use24Hour, _showDate);
            changed = !string.Equals(_cachedText, next, StringComparison.Ordinal);
            _cachedText = next;
            ScheduleNextTickLocked();
            ctx = _context;
        }

        if (changed)
        {
            ctx?.RequestInvalidate();
        }
    }

    public ModuleSize Measure(float maxWidth, float maxHeight, float dpiScale)
    {
        _ = dpiScale;
        string text;
        float fontDip;
        lock (_gate)
        {
            text = _cachedText;
            fontDip = _fontSizeDip;
        }

        float width = EstimateWidthDip(text, fontDip);
        return new ModuleSize(Math.Min(maxWidth, width), Math.Min(maxHeight, 24f));
    }

    public void Render(IRenderContext context, RectF bounds)
    {
        ArgumentNullException.ThrowIfNull(context);

        string text;
        float fontDip;
        lock (_gate)
        {
            text = _cachedText;
            fontDip = _fontSizeDip;
        }

        ThemeTokens tokens = context.Tokens;
        float centerY = bounds.Y + (bounds.Height * 0.5f);
        context.DrawText(text, bounds.X, centerY, tokens.TextPrimaryHex, 1f, fontDip, tokens.FontWeight, tokens.UseTabularNumerals);
    }

    public PointerResult OnPointerEvent(PointerInput input) =>
        input.Kind == PointerEventKind.Down && input.Button == 0
            ? new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false)
            : default;

    private void OnClockTick(object? state)
    {
        IModuleContext? ctx;
        bool changed;

        lock (_gate)
        {
            if (_disposed || _isSuspended)
            {
                return;
            }

            string next = FormatDisplay(DateTimeOffset.Now, _showSeconds, _use24Hour, _showDate);
            changed = !string.Equals(_cachedText, next, StringComparison.Ordinal);
            _cachedText = next;
            ScheduleNextTickLocked();
            ctx = _context;
        }

        if (changed)
        {
            ctx?.RequestInvalidate();
        }
    }

    private void ScheduleNextTickLocked()
    {
        if (_disposed || _isSuspended || _clockTimer is null)
        {
            return;
        }

        DateTimeOffset now = DateTimeOffset.Now;
        int delayMs = _showSeconds
            ? 1000 - now.Millisecond + 25
            : ((60 - now.Second) * 1000) - now.Millisecond + 25;

        _ = _clockTimer.Change(Math.Max(50, delayMs), Timeout.Infinite);
    }

    private static string FormatDisplay(DateTimeOffset now, bool showSeconds, bool use24Hour, bool showDate)
    {
        string timeFormat = (use24Hour, showSeconds) switch
        {
            (true, true) => "HH:mm:ss",
            (true, false) => "HH:mm",
            (false, true) => "h:mm:ss tt",
            (false, false) => "h:mm tt",
        };

        string timePart = now.ToString(timeFormat, CultureInfo.InvariantCulture);
        if (!showDate)
        {
            return timePart;
        }

        string datePart = now.ToString("ddd d MMM", CultureInfo.InvariantCulture);
        return $"{datePart}  {timePart}";
    }

    private static float EstimateWidthDip(string text, float fontSizeDip)
    {
        float total = 0f;
        for (int i = 0; i < text.Length; i++)
        {
            total += text[i] switch
            {
                >= '0' and <= '9' => fontSizeDip * 0.58f,
                ':' or '.' => fontSizeDip * 0.28f,
                ' ' => fontSizeDip * 0.28f,
                'M' or 'W' => fontSizeDip * 0.78f,
                _ => fontSizeDip * 0.56f,
            };
        }

        return total + 2f;
    }

    private static bool ParseBool(IReadOnlyDictionary<string, string> settings, string key, bool fallback) =>
        settings.TryGetValue(key, out string? raw) && bool.TryParse(raw, out bool value) ? value : fallback;

    private static float ParseFloat(IReadOnlyDictionary<string, string> settings, string key, float fallback) =>
        settings.TryGetValue(key, out string? raw) && float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out float value)
            ? value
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
            timer = _clockTimer;
            _clockTimer = null;
            _ = timer?.Change(Timeout.Infinite, Timeout.Infinite);
        }

        if (timer is not null)
        {
            await timer.DisposeAsync().ConfigureAwait(false);
        }
    }
}
