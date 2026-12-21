using System.Globalization;
using Runic.Core.Contracts;
using Runic.Core.Models;

namespace Runic.Modules.DebugStatusModule;

/// <summary>
/// Proof-of-life foundation module rendering a wall-clock-aligned tabular clock.
/// Sleeps at 0 FPS between exact minute boundaries (or second boundaries when showSeconds is true).
/// Hovering reveals process working-set RAM and live FPS at sampleIntervalMs, then collapses straight back to 0 FPS idle.
/// </summary>
public sealed class DebugStatusModule : IRunicModule
{
    public const string ModuleId = "debug.status";

    private readonly Lock _gate = new();

    private IModuleContext? _context;
    private Timer? _clockTimer;
    private Timer? _sampleTimer;

    private bool _showSeconds;
    private bool _showRamOnHover = true;
    private bool _showFpsOnHover = true;
    private int _sampleIntervalMs = 1000;
    private float _fontSizeDip = 12.5f;

    private bool _isHovered;
    private bool _isSuspended;
    private bool _disposed;

    private string _cachedClockText = string.Empty;
    private string _cachedHoverText = string.Empty;

    public string Id => ModuleId;
    public LayoutZone Zone => LayoutZone.Center;
    public int Order => 0;

    public void Initialize(IModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        lock (_gate)
        {
            _context = context;
            _showSeconds = ParseBool(context.Settings, "showSeconds", fallback: false);
            _showRamOnHover = ParseBool(context.Settings, "showRamOnHover", fallback: true);
            _showFpsOnHover = ParseBool(context.Settings, "showFpsOnHover", fallback: true);
            _sampleIntervalMs = Math.Clamp(ParseInt(context.Settings, "sampleIntervalMs", fallback: 1000), 250, 10000);
            _fontSizeDip = Math.Clamp(ParseFloat(context.Settings, "baseFontSizeDip", fallback: context.Theme.ActiveTokens.BaseFontSizeDip), 9f, 24f);

            _cachedClockText = FormatClock(DateTimeOffset.Now, _showSeconds);
            _cachedHoverText = string.Empty;

            _clockTimer = new Timer(OnClockTick, null, Timeout.Infinite, Timeout.Infinite);
            _sampleTimer = new Timer(OnSampleTick, null, Timeout.Infinite, Timeout.Infinite);

            if (!_isSuspended)
            {
                ScheduleNextClockTickLocked();
            }
        }
    }

    public void OnSuspended()
    {
        lock (_gate)
        {
            _isSuspended = true;
            StopTimerLocked(_clockTimer);
            StopTimerLocked(_sampleTimer);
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
            string nextClock = FormatClock(DateTimeOffset.Now, _showSeconds);
            changed = !string.Equals(_cachedClockText, nextClock, StringComparison.Ordinal);
            _cachedClockText = nextClock;

            if (_isHovered && (_showRamOnHover || _showFpsOnHover))
            {
                string nextHover = FormatHoverMetricsLocked(_context);
                if (!string.Equals(_cachedHoverText, nextHover, StringComparison.Ordinal))
                {
                    _cachedHoverText = nextHover;
                    changed = true;
                }

                _ = _sampleTimer?.Change(_sampleIntervalMs, _sampleIntervalMs);
            }

            ScheduleNextClockTickLocked();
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
        string display = BuildDisplayText();
        float widthDip = EstimateTabularTextWidthDip(display, _fontSizeDip);
        return new ModuleSize(Math.Min(maxWidth, widthDip), Math.Min(maxHeight, 24f));
    }

    public void Render(IRenderContext context, RectF bounds)
    {
        ArgumentNullException.ThrowIfNull(context);

        string clockText;
        string hoverText;
        float fontSizeDip;
        bool hovered;

        lock (_gate)
        {
            clockText = _cachedClockText;
            hoverText = _cachedHoverText;
            fontSizeDip = _fontSizeDip;
            hovered = _isHovered;
        }

        ThemeTokens tokens = context.Tokens;
        float centerY = bounds.Y + (bounds.Height * 0.5f);
        int weight = tokens.FontWeight;
        bool tabular = tokens.UseTabularNumerals;

        context.DrawText(clockText, bounds.X, centerY, tokens.TextPrimaryHex, 1f, fontSizeDip, weight, tabular);

        if (hovered && !string.IsNullOrEmpty(hoverText))
        {
            float clockWidthPx = context.MeasureTextWidth(clockText, fontSizeDip, weight, tabular);
            context.DrawText(
                hoverText,
                bounds.X + clockWidthPx,
                centerY,
                tokens.TextSecondaryHex,
                0.92f,
                fontSizeDip,
                weight,
                tabular);
        }
    }

    public PointerResult OnPointerEvent(PointerInput input)
    {
        IModuleContext? ctx;
        bool requestRepaint = false;

        lock (_gate)
        {
            if (_disposed)
            {
                return default;
            }

            ctx = _context;
            switch (input.Kind)
            {
                case PointerEventKind.Enter:
                    if (!_isHovered)
                    {
                        _isHovered = true;
                        _cachedHoverText = FormatHoverMetricsLocked(ctx);
                        if (!_isSuspended && (_showRamOnHover || _showFpsOnHover))
                        {
                            _ = _sampleTimer?.Change(_sampleIntervalMs, _sampleIntervalMs);
                        }

                        requestRepaint = true;
                    }
                    break;

                case PointerEventKind.Leave:
                    if (_isHovered)
                    {
                        _isHovered = false;
                        _cachedHoverText = string.Empty;
                        StopTimerLocked(_sampleTimer);
                        requestRepaint = true;
                    }
                    break;
            }
        }

        if (requestRepaint)
        {
            ctx?.RequestInvalidate();
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        return default;
    }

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

            string nextClock = FormatClock(DateTimeOffset.Now, _showSeconds);
            changed = !string.Equals(_cachedClockText, nextClock, StringComparison.Ordinal);
            _cachedClockText = nextClock;

            ScheduleNextClockTickLocked();
            ctx = _context;
        }

        if (changed)
        {
            ctx?.RequestInvalidate();
        }
    }

    private void OnSampleTick(object? state)
    {
        IModuleContext? ctx;
        bool changed;

        lock (_gate)
        {
            if (_disposed || _isSuspended || !_isHovered)
            {
                return;
            }

            string nextHover = FormatHoverMetricsLocked(_context);
            changed = !string.Equals(_cachedHoverText, nextHover, StringComparison.Ordinal);
            _cachedHoverText = nextHover;
            ctx = _context;
        }

        if (changed)
        {
            ctx?.RequestInvalidate();
        }
    }

    private void ScheduleNextClockTickLocked()
    {
        if (_disposed || _isSuspended || _clockTimer is null)
        {
            return;
        }

        DateTimeOffset now = DateTimeOffset.Now;
        int delayMs = _showSeconds
            ? 1000 - now.Millisecond + 25
            : ((60 - now.Second) * 1000) - now.Millisecond + 25;

        // Guard against negative or zero delays on clock skew.
        int clampedDelayMs = Math.Max(50, delayMs);
        _ = _clockTimer.Change(clampedDelayMs, Timeout.Infinite);
    }

    private string BuildDisplayText()
    {
        lock (_gate)
        {
            return _isHovered && !string.IsNullOrEmpty(_cachedHoverText)
                ? _cachedClockText + _cachedHoverText
                : _cachedClockText;
        }
    }

    private string FormatHoverMetricsLocked(IModuleContext? ctx)
    {
        if (ctx is null || (!_showRamOnHover && !_showFpsOnHover))
        {
            return string.Empty;
        }

        if (_showRamOnHover && _showFpsOnHover)
        {
            double ramMb = ctx.WorkingSetBytes / (1024d * 1024d);
            return string.Create(CultureInfo.InvariantCulture, $"  ·  {ramMb:0} MB  ·  {ctx.CurrentFps:0} FPS");
        }

        if (_showRamOnHover)
        {
            double ramMb = ctx.WorkingSetBytes / (1024d * 1024d);
            return string.Create(CultureInfo.InvariantCulture, $"  ·  {ramMb:0} MB");
        }

        return string.Create(CultureInfo.InvariantCulture, $"  ·  {ctx.CurrentFps:0} FPS");
    }

    private static string FormatClock(DateTimeOffset localNow, bool showSeconds) =>
        localNow.ToString(showSeconds ? "HH:mm:ss" : "HH:mm", CultureInfo.InvariantCulture);

    private static float EstimateTabularTextWidthDip(string text, float fontSizeDip)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0f;
        }

        float total = 0f;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            total += c switch
            {
                >= '0' and <= '9' => fontSizeDip * 0.58f,
                ':' or '.' or '·' => fontSizeDip * 0.29f,
                ' ' => fontSizeDip * 0.27f,
                'M' or 'W' => fontSizeDip * 0.80f,
                _ => fontSizeDip * 0.58f,
            };
        }

        return total + 2f;
    }

    private static void StopTimerLocked(Timer? timer)
    {
        if (timer is not null)
        {
            _ = timer.Change(Timeout.Infinite, Timeout.Infinite);
        }
    }

    private static bool ParseBool(IReadOnlyDictionary<string, string> settings, string key, bool fallback) =>
        settings.TryGetValue(key, out string? raw) && bool.TryParse(raw, out bool value) ? value : fallback;

    private static int ParseInt(IReadOnlyDictionary<string, string> settings, string key, int fallback) =>
        settings.TryGetValue(key, out string? raw) && int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
            ? value
            : fallback;

    private static float ParseFloat(IReadOnlyDictionary<string, string> settings, string key, float fallback) =>
        settings.TryGetValue(key, out string? raw) && float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out float value)
            ? value
            : fallback;

    public async ValueTask DisposeAsync()
    {
        Timer? clock;
        Timer? sample;

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            clock = _clockTimer;
            sample = _sampleTimer;
            _clockTimer = null;
            _sampleTimer = null;
            StopTimerLocked(clock);
            StopTimerLocked(sample);
        }

        if (clock is not null)
        {
            await clock.DisposeAsync().ConfigureAwait(false);
        }

        if (sample is not null)
        {
            await sample.DisposeAsync().ConfigureAwait(false);
        }
    }
}
