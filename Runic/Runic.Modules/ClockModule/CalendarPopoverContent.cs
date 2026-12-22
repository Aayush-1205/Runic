using System.Globalization;
using Runic.Core.Contracts;
using Runic.Core.Models;

namespace Runic.Modules.ClockModule;

/// <summary>
/// Pure net10.0 month calendar popover with prev/next month navigation and today highlight.
/// </summary>
public sealed class CalendarPopoverContent : IPopoverContent
{
    private const float PreferredWidthDip = 252f;
    private const float HeaderHeightDip = 30f;
    private const float WeekdayRowHeightDip = 22f;
    private const float DayCellHeightDip = 26f;
    private const float NavButtonSizeDip = 22f;

    private static readonly string[] s_weekdays = ["Mo", "Tu", "We", "Th", "Fr", "Sa", "Su"];

    private readonly IReadOnlyList<(string Label, string TimeZoneId)> _worldClocks;
    private readonly bool _use24Hour;
    private int _displayYear;
    private int _displayMonth;
    private RectF _prevButtonBoundsPx = RectF.Empty;
    private RectF _nextButtonBoundsPx = RectF.Empty;

    public string Id => "runic.clock.calendar";

    public CalendarPopoverContent(
        IReadOnlyList<(string Label, string TimeZoneId)>? worldClocks = null,
        bool use24Hour = true)
    {
        _worldClocks = worldClocks ?? [];
        _use24Hour = use24Hour;
        DateTime today = DateTime.Today;
        _displayYear = today.Year;
        _displayMonth = today.Month;
    }

    public void OnOpened()
    {
        DateTime today = DateTime.Today;
        _displayYear = today.Year;
        _displayMonth = today.Month;
    }

    public ModuleSize Measure(float maxWidthDip, float maxHeightDip, float dpiScale)
    {
        _ = dpiScale;
        float worldHeight = _worldClocks.Count > 0 ? 12f + (_worldClocks.Count * 20f) : 0f;
        float height = HeaderHeightDip + WeekdayRowHeightDip + (6f * DayCellHeightDip) + 4f + worldHeight;
        return new ModuleSize(Math.Min(maxWidthDip, PreferredWidthDip), Math.Min(maxHeightDip, height));
    }

    public void Render(IRenderContext context, RectF contentBoundsPx)
    {
        ArgumentNullException.ThrowIfNull(context);

        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        DateTime firstOfMonth = new(_displayYear, _displayMonth, 1);
        DateTime today = DateTime.Today;

        float headerH = HeaderHeightDip * dpi;
        float headerMidY = contentBoundsPx.Y + (headerH * 0.44f);
        string title = firstOfMonth.ToString("MMMM yyyy", CultureInfo.InvariantCulture);
        context.DrawText(title, contentBoundsPx.X + (2f * dpi), headerMidY, tokens.TextPrimaryHex, 1f, Math.Max(12.5f, tokens.BaseFontSizeDip + 1f), 600, false);

        float btnSize = NavButtonSizeDip * dpi;
        float btnY = headerMidY - (btnSize * 0.5f);
        _nextButtonBoundsPx = new RectF(contentBoundsPx.Right - btnSize, btnY, btnSize, btnSize);
        _prevButtonBoundsPx = new RectF(_nextButtonBoundsPx.X - btnSize - (4f * dpi), btnY, btnSize, btnSize);

        DrawNavChevron(context, _prevButtonBoundsPx, isNext: false, tokens);
        DrawNavChevron(context, _nextButtonBoundsPx, isNext: true, tokens);

        float cellW = contentBoundsPx.Width / 7f;
        float weekdayY = contentBoundsPx.Y + headerH;
        float weekdayH = WeekdayRowHeightDip * dpi;
        float smallFont = Math.Max(10.5f, tokens.BaseFontSizeDip - 1.5f);

        for (int col = 0; col < 7; col++)
        {
            string label = s_weekdays[col];
            float labelW = context.MeasureTextWidth(label, smallFont, 500, false);
            float cx = contentBoundsPx.X + (col * cellW) + ((cellW - labelW) * 0.5f);
            context.DrawText(label, cx, weekdayY + (weekdayH * 0.5f), tokens.TextSecondaryHex, 0.78f, smallFont, 500, false);
        }

        // Monday-first grid offset (0 = Mon, 6 = Sun).
        int offset = ((int)firstOfMonth.DayOfWeek + 6) % 7;
        DateTime gridStart = firstOfMonth.AddDays(-offset);
        float dayStartY = weekdayY + weekdayH;
        float dayH = DayCellHeightDip * dpi;
        float dayFont = Math.Max(11f, tokens.BaseFontSizeDip - 0.5f);

        for (int row = 0; row < 6; row++)
        {
            for (int col = 0; col < 7; col++)
            {
                DateTime date = gridStart.AddDays((row * 7) + col);
                bool inCurrentMonth = date.Month == _displayMonth && date.Year == _displayYear;
                bool isToday = date == today;

                float cellX = contentBoundsPx.X + (col * cellW);
                float cellY = dayStartY + (row * dayH);
                float centerX = cellX + (cellW * 0.5f);
                float centerY = cellY + (dayH * 0.5f);

                if (isToday)
                {
                    float r = Math.Min(cellW, dayH) * 0.42f;
                    context.DrawCircle(centerX, centerY, r, tokens.AccentHex, 1f);
                }

                string dayText = date.Day.ToString(CultureInfo.InvariantCulture);
                float textW = context.MeasureTextWidth(dayText, dayFont, isToday ? 600 : tokens.FontWeight, true);
                string textHex = isToday ? "#0B0D12" : tokens.TextPrimaryHex;
                float opacity = isToday ? 1f : (inCurrentMonth ? 0.96f : 0.34f);

                context.DrawText(dayText, centerX - (textW * 0.5f), centerY, textHex, opacity, dayFont, isToday ? 600 : tokens.FontWeight, true);
            }
        }

        if (_worldClocks.Count > 0)
        {
            float wcY = dayStartY + (6f * dayH) + (6f * dpi);
            context.DrawLine(contentBoundsPx.X, wcY, contentBoundsPx.Right, wcY, Math.Max(1f, dpi * 0.8f), tokens.BorderColorHex, 0.16f);
            wcY += 8f * dpi;
            DateTimeOffset utcNow = DateTimeOffset.UtcNow;
            string timeFmt = _use24Hour ? "HH:mm" : "h:mm tt";
            float wcFont = Math.Max(10.5f, tokens.BaseFontSizeDip - 1f);

            for (int i = 0; i < _worldClocks.Count; i++)
            {
                (string label, string tzId) = _worldClocks[i];
                string formatted = FormatWorldTime(utcNow, tzId, timeFmt);
                float rowMidY = wcY + (9f * dpi);
                context.DrawText(label, contentBoundsPx.X + (2f * dpi), rowMidY, tokens.TextSecondaryHex, 0.92f, wcFont, 500, false);
                float tw = context.MeasureTextWidth(formatted, wcFont, 600, true);
                context.DrawText(formatted, contentBoundsPx.Right - tw - (2f * dpi), rowMidY, tokens.TextPrimaryHex, 0.96f, wcFont, 600, true);
                wcY += 20f * dpi;
            }
        }
    }

    private static string FormatWorldTime(DateTimeOffset utcNow, string tzId, string timeFormat)
    {
        try
        {
            TimeZoneInfo tz = TimeZoneInfo.FindSystemTimeZoneById(tzId);
            DateTimeOffset local = TimeZoneInfo.ConvertTime(utcNow, tz);
            string dayTag = local.Date == DateTime.Today ? string.Empty
                : local.Date > DateTime.Today ? " +1d" : " -1d";
            return local.ToString(timeFormat, CultureInfo.InvariantCulture) + dayTag;
        }
        catch (TimeZoneNotFoundException)
        {
            return "—";
        }
        catch (InvalidTimeZoneException)
        {
            return "—";
        }
    }

    public PointerResult OnPointerEvent(PointerInput input)
    {
        if (input.Kind != PointerEventKind.Down || input.Button != 0)
        {
            return default;
        }

        if (Contains(_prevButtonBoundsPx, input.X, input.Y))
        {
            ShiftMonth(-1);
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        if (Contains(_nextButtonBoundsPx, input.X, input.Y))
        {
            ShiftMonth(1);
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        return default;
    }

    private void ShiftMonth(int delta)
    {
        DateTime next = new DateTime(_displayYear, _displayMonth, 1).AddMonths(delta);
        _displayYear = next.Year;
        _displayMonth = next.Month;
    }

    private static void DrawNavChevron(IRenderContext context, RectF rect, bool isNext, ThemeTokens tokens)
    {
        float dpi = context.DpiScale;
        context.DrawRoundedRect(rect, 6f * dpi, tokens.BorderColorHex, 0.08f);

        float cx = rect.X + (rect.Width * 0.5f);
        float cy = rect.Y + (rect.Height * 0.5f);
        float dx = 3.2f * dpi;
        float dy = 4.2f * dpi;

        Span<float> pts = isNext
            ? [cx - (dx * 0.6f), cy - dy, cx + (dx * 0.8f), cy, cx - (dx * 0.6f), cy + dy]
            : [cx + (dx * 0.6f), cy - dy, cx - (dx * 0.8f), cy, cx + (dx * 0.6f), cy + dy];

        context.DrawPolygon(pts, tokens.TextPrimaryHex, 0.90f, fill: false, strokeWidthPx: Math.Max(1.2f, 1.5f * dpi));
    }

    private static bool Contains(RectF rect, float x, float y) =>
        !rect.IsEmpty && x >= rect.X && x < rect.Right && y >= rect.Y && y < rect.Bottom;
}
