using System.Globalization;
using Runic.Core.Contracts;
using Runic.Core.Models;

namespace Runic.Modules.DebugStatusModule;

/// <summary>
/// Compact diagnostic status pill showing a live scheduler indicator dot
/// (soft green when idle at 0 FPS, accent blue when actively animating) plus
/// tabular FPS/RAM readout. Preserves the 0-FPS idle scheduler by waking strictly on
/// minute boundaries (or second boundaries if showSeconds is enabled) and sampling
/// rapidly only while hovered.
/// </summary>
public sealed class DebugStatusModule : IRunicModule
{
    public const string ModuleId = "debug.status";
    private const string IdleDotHex = "#34D399";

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
    private bool _lastAnimating;
    private string _cachedText = string.Empty;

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

            UpdateCachedReadoutLocked(context);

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
            changed = UpdateCachedReadoutLocked(_context);

            if (_isHovered && (_showRamOnHover || _showFpsOnHover))
            {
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
        string display;
        float fontDip;
        lock (_gate)
        {
            display = _cachedText;
            fontDip = _fontSizeDip;
        }

        float dotReserve = 12f;
        float widthDip = dotReserve + EstimateTabularTextWidthDip(display, fontDip);
        return new ModuleSize(Math.Min(maxWidth, widthDip), Math.Min(maxHeight, 24f));
    }

    public void Render(IRenderContext context, RectF bounds)
    {
        ArgumentNullException.ThrowIfNull(context);

        string text;
        float fontSizeDip;
        bool animating;

        lock (_gate)
        {
            text = _cachedText;
            fontSizeDip = _fontSizeDip;
            animating = _lastAnimating;
        }

        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float centerY = bounds.Y + (bounds.Height * 0.5f);

        float dotR = 3f * dpi;
        float dotCx = bounds.X + dotR + (1f * dpi);
        string dotHex = animating ? tokens.AccentHex : IdleDotHex;
        context.DrawCircle(dotCx, centerY, dotR + (1.6f * dpi), dotHex, 0.22f);
        context.DrawCircle(dotCx, centerY, dotR, dotHex, 1f);

        float textX = bounds.X + (12f * dpi);
        context.DrawText(text, textX, centerY, tokens.TextPrimaryHex, 0.96f, Math.Max(10.5f, fontSizeDip - 0.5f), tokens.FontWeight, true);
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
                        _ = UpdateCachedReadoutLocked(ctx);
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
                        StopTimerLocked(_sampleTimer);
                        requestRepaint = UpdateCachedReadoutLocked(ctx);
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

            changed = UpdateCachedReadoutLocked(_context);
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

            changed = UpdateCachedReadoutLocked(_context);
            ctx = _context;
        }

        if (changed)
        {
            ctx?.RequestInvalidate();
        }
    }

    private bool UpdateCachedReadoutLocked(IModuleContext? ctx)
    {
        if (ctx is null)
        {
            return false;
        }

        float fps = ctx.CurrentFps;
        bool animating = fps >= 0.5f;
        double ramMb = ctx.WorkingSetBytes / (1024d * 1024d);

        string next = (_showFpsOnHover, _showRamOnHover) switch
        {
            (true, true) => string.Create(CultureInfo.InvariantCulture, $"UI {fps:0} FPS · {ramMb:0} MB"),
            (true, false) => string.Create(CultureInfo.InvariantCulture, $"UI {fps:0} FPS"),
            (false, true) => string.Create(CultureInfo.InvariantCulture, $"{ramMb:0} MB"),
            (false, false) => animating ? "ACTIVE" : "IDLE",
        };

        bool changed = !string.Equals(_cachedText, next, StringComparison.Ordinal) || animating != _lastAnimating;
        _cachedText = next;
        _lastAnimating = animating;
        return changed;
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

        _ = _clockTimer.Change(Math.Max(50, delayMs), Timeout.Infinite);
    }

    private static float EstimateTabularTextWidthDip(string text, float fontSizeDip)
    {
        float size = Math.Max(10.5f, fontSizeDip - 0.5f);
        float total = 0f;
        for (int i = 0; i < text.Length; i++)
        {
            total += text[i] switch
            {
                >= '0' and <= '9' => size * 0.59f,
                ':' or '.' or '·' => size * 0.30f,
                ' ' => size * 0.28f,
                'M' or 'W' => size * 0.80f,
                _ => size * 0.58f,
            };
        }

        return total + 3f;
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
