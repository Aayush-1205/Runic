using System.Globalization;
using Runic.Core.Contracts;
using Runic.Core.Models;

namespace Runic.Modules.WeatherModule;

/// <summary>
/// Pure net10.0 Weather pill displaying a crisp vector icon + temperature from Open-Meteo
/// with a 3-day forecast popover.
/// </summary>
public sealed class WeatherModule : IRunicModule, IPopoverModule
{
    public const string ModuleId = "runic.weather";
    public const string PopoverId = "runic.weather.popover";

    private readonly IWeatherService _weatherService;
    private IModuleContext? _context;
    private bool _suspended;

    public string Id => ModuleId;
    public LayoutZone Zone => LayoutZone.Right;
    public int Order => 2;
    public string PopoverOwnerId => PopoverId;

    public WeatherModule(IWeatherService weatherService)
    {
        ArgumentNullException.ThrowIfNull(weatherService);
        _weatherService = weatherService;
    }

    public IPopoverContent CreatePopoverContent() => new WeatherPopoverContent(_weatherService);

    public void Initialize(IModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        _weatherService.Changed += OnWeatherChanged;
        _weatherService.SetSuspended(false);
    }

    public void OnSuspended()
    {
        _suspended = true;
        _weatherService.SetSuspended(true);
    }

    public void OnResumed()
    {
        _suspended = false;
        _weatherService.SetSuspended(false);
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
        WeatherSnapshot w = _weatherService.Current;
        float midY = bounds.Y + (bounds.Height * 0.5f);

        DrawWeatherIcon(context, bounds.X + (9f * dpi), midY, 6f * dpi, w.WeatherCode, tokens);
        string text = w.HasData
            ? string.Create(CultureInfo.InvariantCulture, $"{w.Temperature:0}°")
            : "—";
        context.DrawText(text, bounds.X + (20f * dpi), midY, tokens.TextPrimaryHex, 0.96f, Math.Max(10.5f, tokens.BaseFontSizeDip - 0.5f), 500, true);
    }

    public PointerResult OnPointerEvent(PointerInput input) =>
        input.Kind == PointerEventKind.Down && input.Button == 0
            ? new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false)
            : default;

    internal static void DrawWeatherIcon(IRenderContext context, float cx, float cy, float r, int wmoCode, ThemeTokens tokens)
    {
        float dpi = context.DpiScale;
        if (wmoCode is 0 or 1)
        {
            context.DrawCircle(cx, cy, r * 0.85f, "#F5A524", 0.96f);
            return;
        }

        string cloudHex = wmoCode >= 51 ? "#38BDF8" : tokens.TextSecondaryHex;
        context.DrawRoundedRect(new RectF(cx - r, cy - (r * 0.35f), r * 2f, r * 0.9f), r * 0.45f, cloudHex, 0.90f);
        if (wmoCode >= 51)
        {
            context.DrawLine(cx - (r * 0.45f), cy + (r * 0.65f), cx - (r * 0.65f), cy + (r * 1.05f), Math.Max(1f, dpi), "#38BDF8", 0.92f);
            context.DrawLine(cx + (r * 0.25f), cy + (r * 0.65f), cx + (r * 0.05f), cy + (r * 1.05f), Math.Max(1f, dpi), "#38BDF8", 0.92f);
        }
    }

    internal static string DescribeWmo(int code) => code switch
    {
        0 => "Clear",
        1 or 2 => "Partly Cloudy",
        3 => "Overcast",
        45 or 48 => "Fog",
        51 or 53 or 55 => "Drizzle",
        61 or 63 or 65 => "Rain",
        71 or 73 or 75 => "Snow",
        80 or 81 or 82 => "Showers",
        95 or 96 or 99 => "Thunderstorm",
        _ => "Cloudy",
    };

    private void OnWeatherChanged(object? sender, WeatherSnapshot snapshot)
    {
        if (!_suspended)
        {
            _context?.RequestInvalidate();
        }
    }

    public ValueTask DisposeAsync()
    {
        _weatherService.Changed -= OnWeatherChanged;
        return ValueTask.CompletedTask;
    }
}

public sealed class WeatherPopoverContent : IPopoverContent
{
    private const float PreferredWidthDip = 276f;
    private readonly IWeatherService _weatherService;
    private RectF _refreshBtnPx = RectF.Empty;

    public string Id => WeatherModule.PopoverId;

    public WeatherPopoverContent(IWeatherService weatherService)
    {
        ArgumentNullException.ThrowIfNull(weatherService);
        _weatherService = weatherService;
    }

    public ModuleSize Measure(float maxWidthDip, float maxHeightDip, float dpiScale)
    {
        _ = dpiScale;
        return new ModuleSize(Math.Min(maxWidthDip, PreferredWidthDip), Math.Min(maxHeightDip, 196f));
    }

    public void Render(IRenderContext context, RectF contentBoundsPx)
    {
        ArgumentNullException.ThrowIfNull(context);
        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        WeatherSnapshot w = _weatherService.Current;
        float y = contentBoundsPx.Y;
        float font = tokens.BaseFontSizeDip;

        string loc = string.IsNullOrWhiteSpace(w.LocationName) ? "Weather" : w.LocationName;
        context.DrawText(loc, contentBoundsPx.X, y + (11f * dpi), tokens.TextPrimaryHex, 1f, Math.Max(12f, font + 0.5f), 600, false);

        float rw = 54f * dpi;
        _refreshBtnPx = new RectF(contentBoundsPx.Right - rw, y, rw, 22f * dpi);
        context.DrawRoundedRect(_refreshBtnPx, 5f * dpi, tokens.BorderColorHex, 0.12f);
        float rtw = context.MeasureTextWidth("Refresh", font - 2f, 500, false);
        context.DrawText("Refresh", _refreshBtnPx.X + ((rw - rtw) * 0.5f), _refreshBtnPx.Y + (11f * dpi), tokens.TextSecondaryHex, 0.92f, font - 2f, 500, false);
        y += 30f * dpi;

        if (!w.HasData)
        {
            context.DrawText(w.ErrorMessage ?? "Loading Open-Meteo forecast...", contentBoundsPx.X, y + (22f * dpi), tokens.TextSecondaryHex, 0.85f, font - 1f, 400, false);
            return;
        }

        string unit = w.IsCelsius ? "C" : "F";
        WeatherModule.DrawWeatherIcon(context, contentBoundsPx.X + (14f * dpi), y + (18f * dpi), 10f * dpi, w.WeatherCode, tokens);
        string bigTemp = string.Create(CultureInfo.InvariantCulture, $"{w.Temperature:0}°{unit}");
        context.DrawText(bigTemp, contentBoundsPx.X + (34f * dpi), y + (18f * dpi), tokens.TextPrimaryHex, 1f, Math.Max(20f, font + 8f), 600, true);
        context.DrawText(WeatherModule.DescribeWmo(w.WeatherCode), contentBoundsPx.X + (114f * dpi), y + (12f * dpi), tokens.TextPrimaryHex, 0.92f, font - 0.5f, 500, false);
        string meta = string.Create(CultureInfo.InvariantCulture, $"Feels {w.FeelsLike:0}° · {w.HumidityPercent}% · {w.WindSpeedKmh:0} km/h");
        context.DrawText(meta, contentBoundsPx.X + (114f * dpi), y + (28f * dpi), tokens.TextSecondaryHex, 0.80f, Math.Max(9.5f, font - 2f), 400, true);
        y += 50f * dpi;

        context.DrawLine(contentBoundsPx.X, y, contentBoundsPx.Right, y, Math.Max(1f, dpi * 0.8f), tokens.BorderColorHex, 0.14f);
        y += 8f * dpi;

        for (int i = 0; i < w.DailyForecast.Count && i < 3; i++)
        {
            WeatherForecastDay d = w.DailyForecast[i];
            float rowMid = y + (13f * dpi);
            string dayName = i == 0 ? "Today" : d.Date.ToString("ddd", CultureInfo.InvariantCulture);
            context.DrawText(dayName, contentBoundsPx.X, rowMid, tokens.TextPrimaryHex, 0.90f, font - 1f, 500, false);
            WeatherModule.DrawWeatherIcon(context, contentBoundsPx.X + (78f * dpi), rowMid, 5.5f * dpi, d.WeatherCode, tokens);
            context.DrawText(WeatherModule.DescribeWmo(d.WeatherCode), contentBoundsPx.X + (94f * dpi), rowMid, tokens.TextSecondaryHex, 0.80f, Math.Max(9.5f, font - 2f), 400, false);
            string range = string.Create(CultureInfo.InvariantCulture, $"{d.TempMin:0}° / {d.TempMax:0}°");
            float rangeW = context.MeasureTextWidth(range, font - 1f, 600, true);
            context.DrawText(range, contentBoundsPx.Right - rangeW, rowMid, tokens.TextPrimaryHex, 0.94f, font - 1f, 600, true);
            y += 26f * dpi;
        }
    }

    public PointerResult OnPointerEvent(PointerInput input)
    {
        if (input.Kind == PointerEventKind.Down && input.Button == 0
            && !_refreshBtnPx.IsEmpty
            && input.X >= _refreshBtnPx.X && input.X < _refreshBtnPx.Right
            && input.Y >= _refreshBtnPx.Y && input.Y < _refreshBtnPx.Bottom)
        {
            _ = _weatherService.RefreshAsync(force: true);
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        return default;
    }
}
