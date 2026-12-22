using System.Globalization;
using Runic.Core.Contracts;
using Runic.Core.Models;

namespace Runic.Modules.ClockModule;

/// <summary>
/// Pure net10.0 redesigned Clock &amp; Calendar popover featuring:
/// - Hero digital clock (tabular-nums) with AM/PM badge, full date, and quick 24h/12h + Sec chips
/// - Month calendar grid with prev/next nav, Today jump chip, and muted adjacent-month dates
/// - Custom World Clocks list (add/remove, offset, Tomorrow/Yesterday pill, synced format/seconds)
/// - Inline searchable timezone picker using OnTextInput/OnKeyDown + RequestFocus
/// </summary>
public sealed class CalendarPopoverContent : IPopoverContent
{
    private const float PreferredWidthDip = 290f;
    private const float HeroHeightDip = 46f;
    private const float CalendarHeaderDip = 26f;
    private const float WeekdayRowDip = 18f;
    private const float DayCellDip = 23f;
    private const float WorldHeaderDip = 24f;
    private const float WorldRowDip = 32f;
    private const float WorldRowGapDip = 4f;
    private const float PickerSearchDip = 24f;
    private const float PickerItemDip = 22f;
    private const int MaxWorldClocks = 8;

    private const int VkBack = 0x08;
    private const int VkReturn = 0x0D;
    private const int VkEscape = 0x1B;
    private const int VkUp = 0x26;
    private const int VkDown = 0x28;

    private static readonly string[] s_weekdays = ["Mo", "Tu", "We", "Th", "Fr", "Sa", "Su"];

    private static readonly (string Label, string SearchTerms, string TimeZoneId)[] s_commonZones =
    [
        ("UTC", "utc coordinated universal", "UTC"),
        ("IST · India", "ist india kolkata mumbai delhi bangalore chennai", "India Standard Time"),
        ("EST · New York", "est edt nyc new york us eastern", "Eastern Standard Time"),
        ("PST · Los Angeles", "pst pdt lax los angeles sf san francisco seattle pacific", "Pacific Standard Time"),
        ("GMT · London", "gmt bst london uk britain", "GMT Standard Time"),
        ("CET · Berlin", "cet cest berlin paris europe central amsterdam", "W. Europe Standard Time"),
        ("JST · Tokyo", "jst tokyo japan osaka", "Tokyo Standard Time"),
        ("SGT · Singapore", "sgt singapore", "Singapore Standard Time"),
        ("AEST · Sydney", "aest aedt sydney australia melbourne", "AUS Eastern Standard Time"),
        ("GST · Dubai", "gst dubai uae arabian", "Arabian Standard Time"),
    ];

    private readonly List<(string Label, string TimeZoneId)> _worldClocks;
    private readonly Action<bool>? _onToggle24Hour;
    private readonly Action<bool>? _onToggleSeconds;
    private readonly Action<IReadOnlyList<(string Label, string TimeZoneId)>>? _onWorldClocksChanged;
    private readonly Action? _onRequestRelayout;

    private bool _use24Hour;
    private bool _showSeconds;
    private int _displayYear;
    private int _displayMonth;

    private bool _pickerOpen;
    private string _pickerQuery = string.Empty;
    private int _pickerSelectedIndex;
    private int _hoveredWorldIndex = -1;
    private int _hoveredPickerIndex = -1;

    private RectF _chip24hBounds = RectF.Empty;
    private RectF _chipSecBounds = RectF.Empty;
    private RectF _prevBounds = RectF.Empty;
    private RectF _nextBounds = RectF.Empty;
    private RectF _todayBounds = RectF.Empty;
    private RectF _addClockBounds = RectF.Empty;
    private RectF _searchBoxBounds = RectF.Empty;
    private readonly List<(RectF RowBounds, RectF RemoveBounds, int Index)> _worldHits = [];
    private readonly List<(RectF Bounds, string Label, string TimeZoneId)> _pickerHits = [];

    public string Id => ClockModule.PopoverId;

    public CalendarPopoverContent(
        IReadOnlyList<(string Label, string TimeZoneId)>? worldClocks = null,
        bool use24Hour = true,
        bool showSeconds = false,
        Action<bool>? onToggle24Hour = null,
        Action<bool>? onToggleSeconds = null,
        Action<IReadOnlyList<(string Label, string TimeZoneId)>>? onWorldClocksChanged = null,
        Action? onRequestRelayout = null)
    {
        _worldClocks = worldClocks is not null ? [.. worldClocks] : [];
        _use24Hour = use24Hour;
        _showSeconds = showSeconds;
        _onToggle24Hour = onToggle24Hour;
        _onToggleSeconds = onToggleSeconds;
        _onWorldClocksChanged = onWorldClocksChanged;
        _onRequestRelayout = onRequestRelayout;

        DateTime today = DateTime.Today;
        _displayYear = today.Year;
        _displayMonth = today.Month;
    }

    public void OnOpened()
    {
        DateTime today = DateTime.Today;
        _displayYear = today.Year;
        _displayMonth = today.Month;
        _pickerOpen = false;
        _pickerQuery = string.Empty;
        _pickerSelectedIndex = 0;
        _hoveredWorldIndex = -1;
        _hoveredPickerIndex = -1;
    }

    public ModuleSize Measure(float maxWidthDip, float maxHeightDip, float dpiScale)
    {
        _ = dpiScale;
        float worldRowsH = _worldClocks.Count > 0
            ? (_worldClocks.Count * WorldRowDip) + ((_worldClocks.Count - 1) * WorldRowGapDip) + 4f
            : 20f;

        float pickerH = 0f;
        if (_pickerOpen)
        {
            int count = Math.Min(GetMaxPickerRows(), FilterTimeZones(_pickerQuery).Count);
            pickerH = 6f + PickerSearchDip + 4f + (Math.Max(1, count) * PickerItemDip) + 4f;
        }

        float height = HeroHeightDip + 8f + CalendarHeaderDip + WeekdayRowDip + (6f * DayCellDip) + 8f + WorldHeaderDip + worldRowsH + pickerH + 2f;
        return new ModuleSize(Math.Min(maxWidthDip, PreferredWidthDip), Math.Min(maxHeightDip, height));
    }

    public void Render(IRenderContext context, RectF contentBoundsPx)
    {
        ArgumentNullException.ThrowIfNull(context);
        _worldHits.Clear();
        _pickerHits.Clear();

        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float baseFont = tokens.BaseFontSizeDip;
        DateTimeOffset now = DateTimeOffset.Now;
        DateTime today = now.Date;

        // 1. Hero Clock
        float heroY = contentBoundsPx.Y;
        string heroFmt = (_use24Hour, _showSeconds) switch
        {
            (true, true) => "HH:mm:ss",
            (true, false) => "HH:mm",
            (false, true) => "h:mm:ss",
            (false, false) => "h:mm",
        };
        string heroTime = now.ToString(heroFmt, CultureInfo.InvariantCulture);
        float heroFont = Math.Max(21f, baseFont + 10.5f);
        float heroMidY = heroY + (15f * dpi);
        context.DrawText(heroTime, contentBoundsPx.X + (1f * dpi), heroMidY, tokens.TextPrimaryHex, 1f, heroFont, 600, true);

        if (!_use24Hour)
        {
            string ampm = now.ToString("tt", CultureInfo.InvariantCulture).ToUpperInvariant();
            float timeW = context.MeasureTextWidth(heroTime, heroFont, 600, true);
            float badgeFont = Math.Max(8.5f, baseFont - 3.5f);
            float badgeW = context.MeasureTextWidth(ampm, badgeFont, 600, false) + (8f * dpi);
            float badgeH = 15f * dpi;
            RectF badgeRect = new(contentBoundsPx.X + timeW + (7f * dpi), heroMidY - (badgeH * 0.5f) + (2f * dpi), badgeW, badgeH);
            context.DrawRoundedRect(badgeRect, 5f * dpi, tokens.AccentHex, 0.20f);
            context.DrawText(ampm, badgeRect.X + (4f * dpi), badgeRect.Y + (badgeH * 0.5f), tokens.AccentHex, 1f, badgeFont, 600, false);
        }

        string fullDate = now.ToString("dddd, MMMM d, yyyy", CultureInfo.InvariantCulture);
        context.DrawText(fullDate, contentBoundsPx.X + (2f * dpi), heroY + (36f * dpi), tokens.TextSecondaryHex, 0.88f, Math.Max(10f, baseFont - 1.5f), 400, false);

        // Quick format chips on the right of the hero clock.
        float chipH = 20f * dpi;
        float chipFont = Math.Max(9.5f, baseFont - 2.5f);
        float chipY = heroY + (4f * dpi);

        string secLabel = "Sec";
        float secW = context.MeasureTextWidth(secLabel, chipFont, 600, false) + (14f * dpi);
        _chipSecBounds = new RectF(contentBoundsPx.Right - secW, chipY, secW, chipH);
        DrawChip(context, _chipSecBounds, secLabel, _showSeconds, tokens, chipFont);

        string fmtLabel = _use24Hour ? "24h" : "12h";
        float fmtW = context.MeasureTextWidth(fmtLabel, chipFont, 600, true) + (14f * dpi);
        _chip24hBounds = new RectF(_chipSecBounds.X - fmtW - (4f * dpi), chipY, fmtW, chipH);
        DrawChip(context, _chip24hBounds, fmtLabel, _use24Hour, tokens, chipFont);

        // Divider below hero
        float y = heroY + (HeroHeightDip * dpi);
        context.DrawLine(contentBoundsPx.X, y + (3f * dpi), contentBoundsPx.Right, y + (3f * dpi), Math.Max(1f, dpi * 0.75f), tokens.BorderColorHex, 0.14f);
        y += 8f * dpi;

        // 2. Month Calendar Header
        DateTime firstOfMonth = new(_displayYear, _displayMonth, 1);
        float calHeaderH = CalendarHeaderDip * dpi;
        float calMidY = y + (calHeaderH * 0.48f);
        string monthTitle = firstOfMonth.ToString("MMMM yyyy", CultureInfo.InvariantCulture);
        context.DrawText(monthTitle, contentBoundsPx.X + (2f * dpi), calMidY, tokens.TextPrimaryHex, 1f, Math.Max(12f, baseFont + 0.5f), 600, false);

        float btnSize = 20f * dpi;
        float btnY = calMidY - (btnSize * 0.5f);
        _nextBounds = new RectF(contentBoundsPx.Right - btnSize, btnY, btnSize, btnSize);
        _prevBounds = new RectF(_nextBounds.X - btnSize - (4f * dpi), btnY, btnSize, btnSize);
        DrawNavChevron(context, _prevBounds, isNext: false, tokens);
        DrawNavChevron(context, _nextBounds, isNext: true, tokens);

        bool viewingOtherMonth = _displayYear != today.Year || _displayMonth != today.Month;
        if (viewingOtherMonth)
        {
            float tFont = Math.Max(9.5f, baseFont - 2.5f);
            float tW = context.MeasureTextWidth("Today", tFont, 600, false) + (12f * dpi);
            _todayBounds = new RectF(_prevBounds.X - tW - (6f * dpi), btnY, tW, btnSize);
            context.DrawRoundedRect(_todayBounds, 6f * dpi, tokens.AccentHex, 0.20f);
            context.DrawText("Today", _todayBounds.X + (6f * dpi), calMidY, tokens.AccentHex, 1f, tFont, 600, false);
        }
        else
        {
            _todayBounds = RectF.Empty;
        }

        // Weekday row
        y += calHeaderH;
        float cellW = contentBoundsPx.Width / 7f;
        float wdH = WeekdayRowDip * dpi;
        float wdFont = Math.Max(9.5f, baseFont - 2.2f);
        for (int col = 0; col < 7; col++)
        {
            string lbl = s_weekdays[col];
            float lw = context.MeasureTextWidth(lbl, wdFont, 500, false);
            context.DrawText(lbl, contentBoundsPx.X + (col * cellW) + ((cellW - lw) * 0.5f), y + (wdH * 0.5f), tokens.TextSecondaryHex, 0.72f, wdFont, 500, false);
        }

        // 6x7 day grid (Monday-first)
        y += wdH;
        int offset = ((int)firstOfMonth.DayOfWeek + 6) % 7;
        DateTime gridStart = firstOfMonth.AddDays(-offset);
        float dayH = DayCellDip * dpi;
        float dayFont = Math.Max(10.5f, baseFont - 1f);

        for (int row = 0; row < 6; row++)
        {
            for (int col = 0; col < 7; col++)
            {
                DateTime date = gridStart.AddDays((row * 7) + col);
                bool inMonth = date.Month == _displayMonth && date.Year == _displayYear;
                bool isToday = date == today;

                float cellX = contentBoundsPx.X + (col * cellW);
                float cellY = y + (row * dayH);
                float cx = cellX + (cellW * 0.5f);
                float cy = cellY + (dayH * 0.5f);

                if (isToday)
                {
                    float r = Math.Min(cellW, dayH) * 0.43f;
                    context.DrawCircle(cx, cy, r, tokens.AccentHex, 0.22f);
                    context.DrawRoundedRectStroke(new RectF(cx - r, cy - r, r * 2f, r * 2f), r, Math.Max(1.1f, 1.3f * dpi), tokens.AccentHex, 0.95f);
                }

                string dayText = date.Day.ToString(CultureInfo.InvariantCulture);
                float tw = context.MeasureTextWidth(dayText, dayFont, isToday ? 700 : tokens.FontWeight, true);
                string hex = isToday ? tokens.AccentHex : tokens.TextPrimaryHex;
                float op = isToday ? 1f : (inMonth ? 0.94f : 0.30f);
                context.DrawText(dayText, cx - (tw * 0.5f), cy, hex, op, dayFont, isToday ? 700 : tokens.FontWeight, true);
            }
        }

        // Divider above World Clocks
        y += 6f * dayH;
        context.DrawLine(contentBoundsPx.X, y + (3f * dpi), contentBoundsPx.Right, y + (3f * dpi), Math.Max(1f, dpi * 0.75f), tokens.BorderColorHex, 0.14f);
        y += 8f * dpi;

        // 3. Custom World Clocks Header
        float whH = WorldHeaderDip * dpi;
        float whMidY = y + (whH * 0.44f);
        context.DrawText("World Clocks", contentBoundsPx.X + (2f * dpi), whMidY, tokens.TextSecondaryHex, 0.88f, Math.Max(10f, baseFont - 1.8f), 600, false);

        if (_worldClocks.Count < MaxWorldClocks)
        {
            string addLabel = _pickerOpen ? "Close" : "+ Add clock";
            float addFont = Math.Max(9.5f, baseFont - 2.5f);
            float addW = context.MeasureTextWidth(addLabel, addFont, 600, false) + (12f * dpi);
            float addH = 18f * dpi;
            _addClockBounds = new RectF(contentBoundsPx.Right - addW, whMidY - (addH * 0.5f), addW, addH);
            DrawChip(context, _addClockBounds, addLabel, _pickerOpen, tokens, addFont);
        }
        else
        {
            _addClockBounds = RectF.Empty;
        }

        y += whH;

        // World Clock Rows
        if (_worldClocks.Count == 0)
        {
            context.DrawText("No clocks pinned yet.", contentBoundsPx.X + (2f * dpi), y + (9f * dpi), tokens.TextSecondaryHex, 0.56f, Math.Max(9.5f, baseFont - 2f), 400, false);
            y += 20f * dpi;
        }
        else
        {
            DateTimeOffset utcNow = DateTimeOffset.UtcNow;
            TimeSpan localOffset = now.Offset;
            string wcTimeFmt = (_use24Hour, _showSeconds) switch
            {
                (true, true) => "HH:mm:ss",
                (true, false) => "HH:mm",
                (false, true) => "h:mm:ss tt",
                (false, false) => "h:mm tt",
            };

            float rowH = WorldRowDip * dpi;
            float rowGap = WorldRowGapDip * dpi;

            for (int i = 0; i < _worldClocks.Count; i++)
            {
                (string label, string tzId) = _worldClocks[i];
                RectF rowRect = new(contentBoundsPx.X, y, contentBoundsPx.Width, rowH);
                bool hovered = _hoveredWorldIndex == i;

                context.DrawRoundedRect(rowRect, 8f * dpi, tokens.BorderColorHex, hovered ? 0.14f : 0.07f);
                context.DrawRoundedRectStroke(rowRect, 8f * dpi, Math.Max(1f, dpi * 0.85f), tokens.BorderColorHex, hovered ? 0.24f : 0.12f);

                RectF removeRect = new(rowRect.Right - (22f * dpi), rowRect.Y + ((rowH - (18f * dpi)) * 0.5f), 18f * dpi, 18f * dpi);
                _worldHits.Add((rowRect, removeRect, i));

                ResolveWorldInfo(utcNow, today, localOffset, tzId, wcTimeFmt, out string formattedTime, out string offsetText, out string? dayPill);

                // Label + offset/day pill on left
                float labelFont = Math.Max(10.5f, baseFont - 1f);
                float subFont = Math.Max(9f, baseFont - 3f);
                context.DrawText(label, rowRect.X + (9f * dpi), rowRect.Y + (rowH * 0.34f), tokens.TextPrimaryHex, 0.96f, labelFont, 600, false);

                float subY = rowRect.Y + (rowH * 0.72f);
                context.DrawText(offsetText, rowRect.X + (9f * dpi), subY, tokens.TextSecondaryHex, 0.76f, subFont, 400, true);
                if (dayPill is not null)
                {
                    float offW = context.MeasureTextWidth(offsetText, subFont, 400, true);
                    float pillW = context.MeasureTextWidth(dayPill, subFont - 0.5f, 600, false) + (8f * dpi);
                    float pillH = 12.5f * dpi;
                    RectF pillRect = new(rowRect.X + (14f * dpi) + offW, subY - (pillH * 0.5f), pillW, pillH);
                    context.DrawRoundedRect(pillRect, 4f * dpi, tokens.AccentHex, 0.20f);
                    context.DrawText(dayPill, pillRect.X + (4f * dpi), subY, tokens.AccentHex, 0.98f, subFont - 0.5f, 600, false);
                }

                // Live time on right + remove × icon
                float timeFont = Math.Max(11f, baseFont - 0.5f);
                float timeW = context.MeasureTextWidth(formattedTime, timeFont, 600, true);
                context.DrawText(formattedTime, removeRect.X - timeW - (6f * dpi), rowRect.Y + (rowH * 0.5f), tokens.TextPrimaryHex, 0.98f, timeFont, 600, true);

                float rx = removeRect.X + (removeRect.Width * 0.5f);
                float ry = removeRect.Y + (removeRect.Height * 0.5f);
                float cr = 3.2f * dpi;
                string xHex = hovered ? tokens.AlertCriticalHex : tokens.TextSecondaryHex;
                float xOp = hovered ? 0.96f : 0.45f;
                float xSw = Math.Max(1f, 1.3f * dpi);
                context.DrawLine(rx - cr, ry - cr, rx + cr, ry + cr, xSw, xHex, xOp);
                context.DrawLine(rx + cr, ry - cr, rx - cr, ry + cr, xSw, xHex, xOp);

                y += rowH + rowGap;
            }
        }

        // 4. Inline Searchable Timezone Picker
        if (_pickerOpen)
        {
            y += 6f * dpi;
            float searchH = PickerSearchDip * dpi;
            _searchBoxBounds = new RectF(contentBoundsPx.X, y, contentBoundsPx.Width, searchH);
            context.DrawRoundedRect(_searchBoxBounds, 7f * dpi, tokens.BorderColorHex, 0.12f);
            context.DrawRoundedRectStroke(_searchBoxBounds, 7f * dpi, Math.Max(1f, dpi), tokens.AccentHex, 0.55f);

            string queryText = _pickerQuery.Length == 0 ? "Search city or timezone..." : _pickerQuery;
            string queryHex = _pickerQuery.Length == 0 ? tokens.TextSecondaryHex : tokens.TextPrimaryHex;
            context.DrawText(queryText, _searchBoxBounds.X + (8f * dpi), _searchBoxBounds.Y + (searchH * 0.5f), queryHex, _pickerQuery.Length == 0 ? 0.65f : 0.98f, Math.Max(10f, baseFont - 1.5f), 400, false);

            y += searchH + (4f * dpi);
            List<(string Label, string TimeZoneId)> matches = FilterTimeZones(_pickerQuery);
            int maxRows = Math.Min(GetMaxPickerRows(), matches.Count);
            if (_pickerSelectedIndex >= maxRows)
            {
                _pickerSelectedIndex = Math.Max(0, maxRows - 1);
            }

            if (matches.Count == 0)
            {
                context.DrawText("No matching timezones", contentBoundsPx.X + (8f * dpi), y + (10f * dpi), tokens.TextSecondaryHex, 0.62f, Math.Max(9.5f, baseFont - 2f), 400, false);
            }
            else
            {
                float itemH = PickerItemDip * dpi;
                float itemFont = Math.Max(10f, baseFont - 1.6f);
                for (int i = 0; i < maxRows; i++)
                {
                    (string lbl, string tzId) = matches[i];
                    RectF itemRect = new(contentBoundsPx.X, y, contentBoundsPx.Width, itemH);
                    _pickerHits.Add((itemRect, lbl, tzId));
                    bool active = i == _pickerSelectedIndex || i == _hoveredPickerIndex;
                    if (active)
                    {
                        context.DrawRoundedRect(itemRect, 6f * dpi, tokens.AccentHex, 0.20f);
                    }

                    context.DrawText(lbl, itemRect.X + (8f * dpi), itemRect.Y + (itemH * 0.5f), active ? tokens.TextPrimaryHex : tokens.TextSecondaryHex, active ? 1f : 0.90f, itemFont, active ? 600 : 400, false);
                    string shortOff = FormatUtcOffsetShort(tzId);
                    float ow = context.MeasureTextWidth(shortOff, Math.Max(9f, baseFont - 3f), 400, true);
                    context.DrawText(shortOff, itemRect.Right - ow - (8f * dpi), itemRect.Y + (itemH * 0.5f), tokens.TextSecondaryHex, 0.72f, Math.Max(9f, baseFont - 3f), 400, true);
                    y += itemH;
                }
            }
        }
        else
        {
            _searchBoxBounds = RectF.Empty;
        }
    }

    public bool OnTextInput(char ch)
    {
        if (!_pickerOpen)
        {
            return false;
        }

        if (char.IsControl(ch))
        {
            return false;
        }

        if (_pickerQuery.Length < 40)
        {
            _pickerQuery += ch;
            _pickerSelectedIndex = 0;
            _onRequestRelayout?.Invoke();
            return true;
        }

        return false;
    }

    public bool OnKeyDown(int virtualKey)
    {
        if (!_pickerOpen)
        {
            return false;
        }

        if (virtualKey == VkEscape)
        {
            _pickerOpen = false;
            _pickerQuery = string.Empty;
            _onRequestRelayout?.Invoke();
            return true;
        }

        if (virtualKey == VkBack)
        {
            if (_pickerQuery.Length > 0)
            {
                _pickerQuery = _pickerQuery[..^1];
                _pickerSelectedIndex = 0;
                _onRequestRelayout?.Invoke();
            }

            return true;
        }

        if (virtualKey == VkDown)
        {
            int max = Math.Min(GetMaxPickerRows(), FilterTimeZones(_pickerQuery).Count);
            if (max > 0)
            {
                _pickerSelectedIndex = (_pickerSelectedIndex + 1) % max;
            }

            return true;
        }

        if (virtualKey == VkUp)
        {
            int max = Math.Min(GetMaxPickerRows(), FilterTimeZones(_pickerQuery).Count);
            if (max > 0)
            {
                _pickerSelectedIndex = (_pickerSelectedIndex - 1 + max) % max;
            }

            return true;
        }

        if (virtualKey == VkReturn)
        {
            List<(string Label, string TimeZoneId)> matches = FilterTimeZones(_pickerQuery);
            if (matches.Count > 0)
            {
                int idx = Math.Clamp(_pickerSelectedIndex, 0, matches.Count - 1);
                AddWorldClock(matches[idx].Label, matches[idx].TimeZoneId);
                return true;
            }
        }

        return false;
    }

    public PointerResult OnPointerEvent(PointerInput input)
    {
        if (input.Kind == PointerEventKind.Leave)
        {
            bool changed = _hoveredWorldIndex != -1 || _hoveredPickerIndex != -1;
            _hoveredWorldIndex = -1;
            _hoveredPickerIndex = -1;
            return changed ? new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false) : default;
        }

        if (input.Kind == PointerEventKind.Move)
        {
            int nextWorld = -1;
            for (int i = 0; i < _worldHits.Count; i++)
            {
                if (Contains(_worldHits[i].RowBounds, input.X, input.Y))
                {
                    nextWorld = _worldHits[i].Index;
                    break;
                }
            }

            int nextPicker = -1;
            for (int i = 0; i < _pickerHits.Count; i++)
            {
                if (Contains(_pickerHits[i].Bounds, input.X, input.Y))
                {
                    nextPicker = i;
                    break;
                }
            }

            if (nextWorld != _hoveredWorldIndex || nextPicker != _hoveredPickerIndex)
            {
                _hoveredWorldIndex = nextWorld;
                _hoveredPickerIndex = nextPicker;
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }

            return default;
        }

        if (input.Kind != PointerEventKind.Down || input.Button != 0)
        {
            return default;
        }

        if (Contains(_chip24hBounds, input.X, input.Y))
        {
            _use24Hour = !_use24Hour;
            _onToggle24Hour?.Invoke(_use24Hour);
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        if (Contains(_chipSecBounds, input.X, input.Y))
        {
            _showSeconds = !_showSeconds;
            _onToggleSeconds?.Invoke(_showSeconds);
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        if (Contains(_prevBounds, input.X, input.Y))
        {
            ShiftMonth(-1);
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        if (Contains(_nextBounds, input.X, input.Y))
        {
            ShiftMonth(1);
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        if (Contains(_todayBounds, input.X, input.Y))
        {
            DateTime today = DateTime.Today;
            _displayYear = today.Year;
            _displayMonth = today.Month;
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        if (Contains(_addClockBounds, input.X, input.Y))
        {
            _pickerOpen = !_pickerOpen;
            _pickerQuery = string.Empty;
            _pickerSelectedIndex = 0;
            _onRequestRelayout?.Invoke();
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: _pickerOpen);
        }

        if (_pickerOpen && Contains(_searchBoxBounds, input.X, input.Y))
        {
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: true);
        }

        for (int i = 0; i < _worldHits.Count; i++)
        {
            (_, RectF removeBounds, int idx) = _worldHits[i];
            if (Contains(removeBounds, input.X, input.Y) && idx >= 0 && idx < _worldClocks.Count)
            {
                _worldClocks.RemoveAt(idx);
                _hoveredWorldIndex = -1;
                _onWorldClocksChanged?.Invoke([.. _worldClocks]);
                _onRequestRelayout?.Invoke();
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }
        }

        for (int i = 0; i < _pickerHits.Count; i++)
        {
            (RectF bounds, string label, string tzId) = _pickerHits[i];
            if (Contains(bounds, input.X, input.Y))
            {
                AddWorldClock(label, tzId);
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }
        }

        return default;
    }

    private void AddWorldClock(string label, string tzId)
    {
        if (_worldClocks.Count >= MaxWorldClocks)
        {
            return;
        }

        for (int i = 0; i < _worldClocks.Count; i++)
        {
            if (string.Equals(_worldClocks[i].TimeZoneId, tzId, StringComparison.OrdinalIgnoreCase))
            {
                _pickerOpen = false;
                _pickerQuery = string.Empty;
                _onRequestRelayout?.Invoke();
                return;
            }
        }

        _worldClocks.Add((label, tzId));
        _pickerOpen = false;
        _pickerQuery = string.Empty;
        _pickerSelectedIndex = 0;
        _onWorldClocksChanged?.Invoke([.. _worldClocks]);
        _onRequestRelayout?.Invoke();
    }

    private int GetMaxPickerRows() => _worldClocks.Count >= 4 ? 3 : 4;

    private List<(string Label, string TimeZoneId)> FilterTimeZones(string query)
    {
        string q = query.Trim();
        List<(string Label, string TimeZoneId)> results = [];

        for (int i = 0; i < s_commonZones.Length; i++)
        {
            (string label, string terms, string tzId) = s_commonZones[i];
            if (AlreadyPinned(tzId))
            {
                continue;
            }

            if (q.Length == 0
                || label.Contains(q, StringComparison.OrdinalIgnoreCase)
                || terms.Contains(q, StringComparison.OrdinalIgnoreCase)
                || tzId.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                results.Add((label, tzId));
            }
        }

        if (q.Length >= 2 && results.Count < 4)
        {
            foreach (TimeZoneInfo tz in TimeZoneInfo.GetSystemTimeZones())
            {
                if (results.Count >= 6)
                {
                    break;
                }

                if (AlreadyPinned(tz.Id) || results.Any(r => string.Equals(r.TimeZoneId, tz.Id, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                if (tz.Id.Contains(q, StringComparison.OrdinalIgnoreCase)
                    || tz.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase))
                {
                    results.Add((tz.Id, tz.Id));
                }
            }
        }

        return results;
    }

    private bool AlreadyPinned(string tzId)
    {
        for (int i = 0; i < _worldClocks.Count; i++)
        {
            if (string.Equals(_worldClocks[i].TimeZoneId, tzId, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static void ResolveWorldInfo(
        DateTimeOffset utcNow,
        DateTime localToday,
        TimeSpan localOffset,
        string tzId,
        string timeFormat,
        out string formattedTime,
        out string offsetText,
        out string? dayPill)
    {
        try
        {
            TimeZoneInfo tz = TimeZoneInfo.FindSystemTimeZoneById(tzId);
            DateTimeOffset zoned = TimeZoneInfo.ConvertTime(utcNow, tz);
            formattedTime = zoned.ToString(timeFormat, CultureInfo.InvariantCulture);

            TimeSpan diff = zoned.Offset - localOffset;
            if (diff == TimeSpan.Zero)
            {
                offsetText = FormatUtcOffsetShort(tz.BaseUtcOffset);
            }
            else
            {
                string sign = diff >= TimeSpan.Zero ? "+" : "-";
                TimeSpan abs = diff.Duration();
                offsetText = abs.Minutes == 0
                    ? string.Create(CultureInfo.InvariantCulture, $"{sign}{(int)abs.TotalHours}h")
                    : string.Create(CultureInfo.InvariantCulture, $"{sign}{(int)abs.TotalHours}h {abs.Minutes}m");
            }

            dayPill = zoned.Date == localToday
                ? null
                : (zoned.Date > localToday ? "Tomorrow" : "Yesterday");
        }
        catch (TimeZoneNotFoundException)
        {
            formattedTime = "—";
            offsetText = tzId;
            dayPill = null;
        }
        catch (InvalidTimeZoneException)
        {
            formattedTime = "—";
            offsetText = tzId;
            dayPill = null;
        }
    }

    private static string FormatUtcOffsetShort(string tzId)
    {
        try
        {
            return FormatUtcOffsetShort(TimeZoneInfo.FindSystemTimeZoneById(tzId).BaseUtcOffset);
        }
        catch (TimeZoneNotFoundException)
        {
            return "UTC";
        }
        catch (InvalidTimeZoneException)
        {
            return "UTC";
        }
    }

    private static string FormatUtcOffsetShort(TimeSpan offset)
    {
        if (offset == TimeSpan.Zero)
        {
            return "UTC+0";
        }

        string sign = offset >= TimeSpan.Zero ? "+" : "-";
        TimeSpan abs = offset.Duration();
        return abs.Minutes == 0
            ? string.Create(CultureInfo.InvariantCulture, $"UTC{sign}{(int)abs.TotalHours}")
            : string.Create(CultureInfo.InvariantCulture, $"UTC{sign}{(int)abs.TotalHours}:{abs.Minutes:00}");
    }

    private static void DrawChip(IRenderContext ctx, RectF rect, string label, bool active, ThemeTokens tokens, float fontSizeDip)
    {
        float dpi = ctx.DpiScale;
        ctx.DrawRoundedRect(rect, 6f * dpi, active ? tokens.AccentHex : tokens.BorderColorHex, active ? 0.22f : 0.09f);
        ctx.DrawRoundedRectStroke(rect, 6f * dpi, Math.Max(1f, dpi * 0.85f), active ? tokens.AccentHex : tokens.BorderColorHex, active ? 0.55f : 0.16f);
        float lw = ctx.MeasureTextWidth(label, fontSizeDip, 600, true);
        ctx.DrawText(label, rect.X + ((rect.Width - lw) * 0.5f), rect.Y + (rect.Height * 0.5f), active ? tokens.AccentHex : tokens.TextSecondaryHex, active ? 1f : 0.88f, fontSizeDip, 600, true);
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
        context.DrawRoundedRect(rect, 6f * dpi, tokens.BorderColorHex, 0.09f);
        context.DrawRoundedRectStroke(rect, 6f * dpi, Math.Max(1f, dpi * 0.85f), tokens.BorderColorHex, 0.14f);

        float cx = rect.X + (rect.Width * 0.5f);
        float cy = rect.Y + (rect.Height * 0.5f);
        float dx = 2.8f * dpi;
        float dy = 3.8f * dpi;

        Span<float> pts = isNext
            ? [cx - (dx * 0.55f), cy - dy, cx + (dx * 0.75f), cy, cx - (dx * 0.55f), cy + dy]
            : [cx + (dx * 0.55f), cy - dy, cx - (dx * 0.75f), cy, cx + (dx * 0.55f), cy + dy];

        context.DrawPolygon(pts, tokens.TextPrimaryHex, 0.90f, fill: false, strokeWidthPx: Math.Max(1.1f, 1.4f * dpi));
    }

    private static bool Contains(RectF rect, float x, float y) =>
        !rect.IsEmpty && x >= rect.X && x < rect.Right && y >= rect.Y && y < rect.Bottom;
}
