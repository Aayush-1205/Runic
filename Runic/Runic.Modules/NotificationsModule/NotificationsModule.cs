using System.Globalization;
using Runic.Core.Contracts;
using Runic.Core.Models;
using Runic.Modules.Common;

namespace Runic.Modules.NotificationsModule;

/// <summary>
/// Pure net10.0 persistent notifications inbox Rune capturing Runic &amp; system alerts
/// with unread badge dot, expandable cards, relative timestamps, Snooze (10m), Dismiss,
/// vertical scrolling, and two-click Clear all.
/// </summary>
public sealed class NotificationsModule : IRunicModule, IPopoverModule
{
    public const string ModuleId = "runic.notifications";
    public const string PopoverId = "runic.notifications.popover";

    private readonly INotificationInboxService _inbox;
    private IModuleContext? _context;
    private bool _showUnreadBadge = true;

    public string Id => ModuleId;
    public LayoutZone Zone => LayoutZone.Right;
    public int Order => 7;
    public string PopoverOwnerId => PopoverId;

    public NotificationsModule(INotificationInboxService inbox)
    {
        ArgumentNullException.ThrowIfNull(inbox);
        _inbox = inbox;
    }

    public IPopoverContent CreatePopoverContent() => new NotificationsPopoverContent(_inbox);

    public void Initialize(IModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        if (context.Settings.TryGetValue("showUnreadBadge", out string? raw) && bool.TryParse(raw, out bool show))
        {
            _showUnreadBadge = show;
        }

        _inbox.Changed += OnInboxChanged;
    }

    public void OnSuspended() { }
    public void OnResumed() { }

    public ModuleSize Measure(float maxWidth, float maxHeight, float dpiScale)
    {
        _ = dpiScale;
        float width = _showUnreadBadge && _inbox.UnreadCount > 0 ? 28f : 26f;
        return new ModuleSize(Math.Min(maxWidth, width), Math.Min(maxHeight, 24f));
    }

    public void Render(IRenderContext context, RectF bounds)
    {
        ArgumentNullException.ThrowIfNull(context);
        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float cx = bounds.X + (bounds.Width * 0.5f);
        float cy = bounds.Y + (bounds.Height * 0.5f);

        // Clean geometric bell
        context.DrawRoundedRect(new RectF(cx - (4.8f * dpi), cy - (4.8f * dpi), 9.6f * dpi, 8.2f * dpi), 4f * dpi, tokens.TextPrimaryHex, 0.85f);
        context.DrawLine(cx - (6f * dpi), cy + (3.6f * dpi), cx + (6f * dpi), cy + (3.6f * dpi), Math.Max(1.3f, 1.4f * dpi), tokens.TextPrimaryHex, 0.92f);
        context.DrawCircle(cx, cy + (5.2f * dpi), 1.4f * dpi, tokens.TextPrimaryHex, 0.85f);

        if (_showUnreadBadge && _inbox.UnreadCount > 0)
        {
            context.DrawCircle(cx + (5.5f * dpi), cy - (5f * dpi), 3f * dpi, tokens.AlertCriticalHex, 1f);
        }
    }

    public PointerResult OnPointerEvent(PointerInput input) =>
        input.Kind == PointerEventKind.Down && input.Button == 0
            ? new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false)
            : default;

    private void OnInboxChanged(object? sender, IReadOnlyList<InboxNotification> items) =>
        _context?.RequestInvalidate();

    public ValueTask DisposeAsync()
    {
        _inbox.Changed -= OnInboxChanged;
        return ValueTask.CompletedTask;
    }
}

public sealed class NotificationsPopoverContent : IPopoverContent
{
    private const float PreferredWidthDip = 388f;
    private const float HeaderHeightDip = 28f;
    private const float FooterHeightDip = 24f;
    private const float CardBaseHeightDip = 60f;
    private const float CardGapDip = 6f;
    private const float MaxVisibleCardsHeightDip = 310f;

    private readonly INotificationInboxService _inbox;
    private readonly HashSet<Guid> _expandedIds = [];
    private readonly List<CardHit> _cards = [];

    private RectF _clearAllBtnPx = RectF.Empty;
    private RectF _footerClearBtnPx = RectF.Empty;
    private RectF _markAllReadBtnPx = RectF.Empty;
    private DateTimeOffset _clearConfirmUntilUtc = DateTimeOffset.MinValue;
    private int _scrollIndex;
    private Guid? _hoveredId;
    private bool _clearHovered;

    public string Id => NotificationsModule.PopoverId;
    public float? PreferredMaxWidthDip => PreferredWidthDip;

    public NotificationsPopoverContent(INotificationInboxService inbox)
    {
        ArgumentNullException.ThrowIfNull(inbox);
        _inbox = inbox;
    }

    public ModuleSize Measure(float maxWidthDip, float maxHeightDip, float dpiScale)
    {
        _ = dpiScale;
        IReadOnlyList<InboxNotification> items = _inbox.Items;
        if (items.Count == 0)
        {
            return new ModuleSize(Math.Min(maxWidthDip, PreferredWidthDip), Math.Min(maxHeightDip, HeaderHeightDip + 78f));
        }

        float totalCardsH = 0f;
        int start = Math.Clamp(_scrollIndex, 0, Math.Max(0, items.Count - 1));
        for (int i = start; i < items.Count; i++)
        {
            float cardH = EstimateCardHeightDip(items[i]);
            if (i > start && totalCardsH + cardH > MaxVisibleCardsHeightDip)
            {
                break;
            }

            totalCardsH += cardH + CardGapDip;
        }

        float height = HeaderHeightDip + 8f + Math.Min(MaxVisibleCardsHeightDip + 12f, totalCardsH) + FooterHeightDip + 6f;
        return new ModuleSize(Math.Min(maxWidthDip, PreferredWidthDip), Math.Min(maxHeightDip, height));
    }

    public void Render(IRenderContext context, RectF contentBoundsPx)
    {
        ArgumentNullException.ThrowIfNull(context);
        _cards.Clear();
        _clearAllBtnPx = RectF.Empty;
        _footerClearBtnPx = RectF.Empty;
        _markAllReadBtnPx = RectF.Empty;

        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float font = tokens.BaseFontSizeDip;
        float y = contentBoundsPx.Y;

        IReadOnlyList<InboxNotification> items = _inbox.Items;
        int unread = _inbox.UnreadCount;

        // Header: title + unread badge + Read all / Clear all
        const string title = "Notifications";
        context.DrawText(title, contentBoundsPx.X, y + (11f * dpi), tokens.TextPrimaryHex, 1f, Math.Max(12.5f, font + 0.8f), 600, false);

        if (unread > 0)
        {
            float tw = context.MeasureTextWidth(title, Math.Max(12.5f, font + 0.8f), 600, false);
            string badge = unread > 99 ? "99+" : unread.ToString(CultureInfo.InvariantCulture);
            float bw = Math.Max(18f * dpi, context.MeasureTextWidth(badge, 9.5f, 700, true) + (10f * dpi));
            RectF badgeRect = new(contentBoundsPx.X + tw + (8f * dpi), y + (3f * dpi), bw, 16f * dpi);
            context.DrawRoundedRect(badgeRect, 8f * dpi, tokens.AccentHex, 0.24f);
            float btw = context.MeasureTextWidth(badge, 9.5f, 700, true);
            context.DrawText(badge, badgeRect.X + ((bw - btw) * 0.5f), badgeRect.Y + (8f * dpi), tokens.AccentHex, 1f, 9.5f, 700, true);
        }

        float right = contentBoundsPx.Right;
        if (items.Count > 0)
        {
            bool confirming = DateTimeOffset.UtcNow < _clearConfirmUntilUtc;
            string clearText = confirming ? "Confirm?" : "Clear all";
            float cw = confirming ? 62f * dpi : 58f * dpi;
            _clearAllBtnPx = new RectF(right - cw, y + (1f * dpi), cw, 21f * dpi);
            context.DrawRoundedRect(_clearAllBtnPx, 6f * dpi, confirming || _clearHovered ? tokens.AlertCriticalHex : tokens.BorderColorHex, confirming ? 0.30f : (_clearHovered ? 0.22f : 0.12f));
            float ctw = context.MeasureTextWidth(clearText, Math.Max(9.5f, font - 2f), 500, false);
            context.DrawText(clearText, _clearAllBtnPx.X + ((cw - ctw) * 0.5f), _clearAllBtnPx.Y + (10.5f * dpi), confirming || _clearHovered ? tokens.AlertCriticalHex : tokens.TextSecondaryHex, 0.96f, Math.Max(9.5f, font - 2f), 500, false);
            right -= cw + (6f * dpi);
        }

        if (unread > 0)
        {
            const string readAll = "Read all";
            float rw = 54f * dpi;
            _markAllReadBtnPx = new RectF(right - rw, y + (1f * dpi), rw, 21f * dpi);
            context.DrawRoundedRect(_markAllReadBtnPx, 6f * dpi, tokens.BorderColorHex, 0.10f);
            float rtw = context.MeasureTextWidth(readAll, Math.Max(9.5f, font - 2f), 500, false);
            context.DrawText(readAll, _markAllReadBtnPx.X + ((rw - rtw) * 0.5f), _markAllReadBtnPx.Y + (10.5f * dpi), tokens.TextSecondaryHex, 0.90f, Math.Max(9.5f, font - 2f), 500, false);
        }

        y += (HeaderHeightDip + 6f) * dpi;

        if (items.Count == 0)
        {
            string syncStatus = _inbox.WindowsSyncStatus;
            bool hasStatus = !string.IsNullOrWhiteSpace(syncStatus);
            RectF emptyRect = new(contentBoundsPx.X, y + (6f * dpi), contentBoundsPx.Width, (hasStatus ? 68f : 56f) * dpi);
            context.DrawRoundedRect(emptyRect, 10f * dpi, tokens.BorderColorHex, 0.07f);
            const string msg = "All caught up";
            float mw = context.MeasureTextWidth(msg, font, 500, false);
            context.DrawText(msg, emptyRect.X + ((emptyRect.Width - mw) * 0.5f), emptyRect.Y + ((hasStatus ? 24f : 28f) * dpi), tokens.TextSecondaryHex, 0.72f, font, 500, false);
            if (hasStatus)
            {
                float sFs = Math.Max(8.5f, font - 2.6f);
                string clipped = ClipText(context, syncStatus, emptyRect.Width - (20f * dpi), sFs, 500);
                float sw = context.MeasureTextWidth(clipped, sFs, 500, false);
                context.DrawText(clipped, emptyRect.X + ((emptyRect.Width - sw) * 0.5f), emptyRect.Y + (46f * dpi), tokens.TextSecondaryHex, 0.58f, sFs, 500, false);
            }

            return;
        }

        _scrollIndex = Math.Clamp(_scrollIndex, 0, Math.Max(0, items.Count - 1));
        float feedBottom = contentBoundsPx.Bottom - ((FooterHeightDip + 4f) * dpi);
        int drawn = 0;

        for (int i = _scrollIndex; i < items.Count; i++)
        {
            InboxNotification n = items[i];
            bool expanded = _expandedIds.Contains(n.Id);
            float cardH = EstimateCardHeightDip(n) * dpi;
            if (drawn > 0 && y + cardH > feedBottom)
            {
                break;
            }

            RectF card = new(contentBoundsPx.X, y, contentBoundsPx.Width, cardH);
            bool hovered = _hoveredId == n.Id;

            context.DrawRoundedRect(card, 10f * dpi, hovered ? tokens.BorderColorHex : tokens.BorderColorHex, hovered ? 0.16f : 0.09f);
            context.DrawRoundedRectStroke(card, 10f * dpi, Math.Max(1f, dpi), n.IsRead ? tokens.BorderColorHex : tokens.AccentHex, n.IsRead ? 0.14f : 0.34f);

            // Color-coded rounded app icon badge
            RectF iconRect = new(card.X + (10f * dpi), card.Y + (11f * dpi), 30f * dpi, 30f * dpi);
            string appTint = ResolveAppTint(n.Source, n.Priority, tokens);
            context.DrawRoundedRect(iconRect, 8f * dpi, appTint, 0.24f);
            string initials = GetAppInitials(n.Source);
            float iw = context.MeasureTextWidth(initials, 10f, 700, false);
            context.DrawText(initials, iconRect.X + ((iconRect.Width - iw) * 0.5f), iconRect.Y + (15f * dpi), appTint, 1f, 10f, 700, false);

            // Right controls: timestamp + expand chevron + hover actions
            float textX = iconRect.Right + (10f * dpi);
            RectF chevronRect = new(card.Right - (24f * dpi), card.Y + (8f * dpi), 18f * dpi, 18f * dpi);
            if (expanded)
            {
                ModuleVectorIcons.DrawChevronUp(context, chevronRect.X + (chevronRect.Width * 0.5f), chevronRect.Y + (chevronRect.Height * 0.5f), 10f * dpi, tokens.TextSecondaryHex, 0.84f);
            }
            else
            {
                ModuleVectorIcons.DrawChevronDown(context, chevronRect.X + (chevronRect.Width * 0.5f), chevronRect.Y + (chevronRect.Height * 0.5f), 10f * dpi, tokens.TextSecondaryHex, 0.84f);
            }

            RectF dismissRect = RectF.Empty;
            RectF snoozeRect = RectF.Empty;
            string relTime = FormatRelativeTime(n.CreatedAtUtc);
            float rtW = context.MeasureTextWidth(relTime, Math.Max(8.5f, font - 2.6f), 500, true);
            context.DrawText(relTime, chevronRect.X - rtW - (6f * dpi), card.Y + (17f * dpi), tokens.TextSecondaryHex, 0.68f, Math.Max(8.5f, font - 2.6f), 500, true);

            if (hovered)
            {
                dismissRect = new RectF(card.Right - (24f * dpi), card.Y + (30f * dpi), 18f * dpi, 18f * dpi);
                context.DrawRoundedRect(dismissRect, 5f * dpi, tokens.AlertCriticalHex, 0.22f);
                ModuleVectorIcons.DrawClose(
                    context,
                    dismissRect.X + (dismissRect.Width * 0.5f),
                    dismissRect.Y + (dismissRect.Height * 0.5f),
                    9.5f * dpi,
                    tokens.AlertCriticalHex,
                    0.96f);

                snoozeRect = new RectF(dismissRect.X - (38f * dpi), card.Y + (30f * dpi), 34f * dpi, 18f * dpi);
                context.DrawRoundedRect(snoozeRect, 5f * dpi, tokens.BorderColorHex, 0.16f);
                float sw = context.MeasureTextWidth("10m", 8.5f, 600, true);
                context.DrawText("10m", snoozeRect.X + ((snoozeRect.Width - sw) * 0.5f), snoozeRect.Y + (9f * dpi), tokens.TextSecondaryHex, 0.92f, 8.5f, 600, true);
            }

            // Title + subtle unread dot
            float titleMaxW = Math.Max(40f * dpi, chevronRect.X - rtW - textX - (18f * dpi));
            if (!n.IsRead)
            {
                context.DrawCircle(textX + (3f * dpi), card.Y + (17f * dpi), 2.8f * dpi, tokens.AccentHex, 1f);
                textX += 10f * dpi;
                titleMaxW = Math.Max(30f * dpi, titleMaxW - (10f * dpi));
            }

            string titleClip = ClipText(context, n.Title, titleMaxW, font - 0.8f, 600);
            context.DrawText(titleClip, textX, card.Y + (17f * dpi), tokens.TextPrimaryHex, n.IsRead ? 0.88f : 1f, font - 0.8f, 600, false);

            // Body lines (truncated when collapsed; wrapped when expanded)
            float bodyMaxW = Math.Max(60f * dpi, (hovered ? snoozeRect.X : card.Right) - (iconRect.Right + (10f * dpi)) - (8f * dpi));
            float bodyX = iconRect.Right + (10f * dpi);
            string body = string.IsNullOrWhiteSpace(n.Subtitle)
                ? (string.IsNullOrWhiteSpace(n.Details) ? n.Source : n.Details)
                : n.Subtitle;

            if (!expanded)
            {
                string line = ClipText(context, body, bodyMaxW, Math.Max(9f, font - 2.2f), 400);
                context.DrawText(line, bodyX, card.Y + (36f * dpi), tokens.TextSecondaryHex, 0.80f, Math.Max(9f, font - 2.2f), 400, false);
            }
            else
            {
                string fullText = !string.IsNullOrWhiteSpace(n.Details) && !string.Equals(n.Details, n.Subtitle, StringComparison.Ordinal)
                    ? string.Concat(body, " — ", n.Details)
                    : body;
                List<string> lines = WrapLines(context, fullText, card.Width - (62f * dpi), Math.Max(9f, font - 2.2f), maxLines: 4);
                float ly = card.Y + (34f * dpi);
                for (int li = 0; li < lines.Count; li++)
                {
                    context.DrawText(lines[li], bodyX, ly, tokens.TextSecondaryHex, 0.86f, Math.Max(9f, font - 2.2f), 400, false);
                    ly += 14f * dpi;
                }

                string meta = string.Create(
                    CultureInfo.InvariantCulture,
                    $"{n.Source} · {n.Priority} · {n.CreatedAtUtc.ToLocalTime():HH:mm:ss}");
                context.DrawText(meta, bodyX, card.Bottom - (12f * dpi), tokens.TextSecondaryHex, 0.56f, 8.5f, 500, true);
            }

            _cards.Add(new CardHit(n.Id, card, chevronRect, snoozeRect, dismissRect));
            y += cardH + (CardGapDip * dpi);
            drawn++;
        }

        // Status footer: "1–3 of 5, scroll for more" + Windows sync hint + Clear all
        int first = _scrollIndex + 1;
        int last = _scrollIndex + drawn;
        string footerLabel = last < items.Count || _scrollIndex > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{first}–{last} of {items.Count}, scroll for more")
            : string.Create(CultureInfo.InvariantCulture, $"{items.Count} notification{(items.Count == 1 ? string.Empty : "s")}");
        string syncHint = _inbox.WindowsSyncStatus;
        if (!string.IsNullOrWhiteSpace(syncHint) && last >= items.Count && _scrollIndex == 0)
        {
            footerLabel = string.Concat(footerLabel, " · ", syncHint.Contains("Synced", StringComparison.OrdinalIgnoreCase) ? "Win synced" : "Local only");
        }

        float fy = contentBoundsPx.Bottom - (11f * dpi);
        context.DrawText(footerLabel, contentBoundsPx.X + (2f * dpi), fy, tokens.TextSecondaryHex, 0.65f, Math.Max(8.5f, font - 2.6f), 500, true);

        const string fClear = "Clear all";
        float fcw = context.MeasureTextWidth(fClear, Math.Max(8.5f, font - 2.6f), 500, false);
        _footerClearBtnPx = new RectF(contentBoundsPx.Right - fcw - (6f * dpi), fy - (9f * dpi), fcw + (6f * dpi), 18f * dpi);
        context.DrawText(fClear, contentBoundsPx.Right - fcw, fy, tokens.TextSecondaryHex, 0.72f, Math.Max(8.5f, font - 2.6f), 500, false);
    }

    public PointerResult OnPointerEvent(PointerInput input)
    {
        if (input.Kind == PointerEventKind.Wheel && Math.Abs(input.WheelDelta) > 0.1f)
        {
            int maxScroll = Math.Max(0, _inbox.Items.Count - 1);
            int dir = input.WheelDelta > 0f ? -1 : 1;
            int next = Math.Clamp(_scrollIndex + dir, 0, maxScroll);
            if (next != _scrollIndex)
            {
                _scrollIndex = next;
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }
        }

        if (input.Kind == PointerEventKind.Move)
        {
            Guid? hover = null;
            for (int i = 0; i < _cards.Count; i++)
            {
                if (Contains(_cards[i].CardRect, input.X, input.Y))
                {
                    hover = _cards[i].Id;
                    break;
                }
            }

            bool clearHot = Contains(_clearAllBtnPx, input.X, input.Y) || Contains(_footerClearBtnPx, input.X, input.Y);
            if (hover != _hoveredId || clearHot != _clearHovered)
            {
                _hoveredId = hover;
                _clearHovered = clearHot;
                return new PointerResult(Handled: false, RequestRepaint: true, RequestFocus: false);
            }

            return default;
        }

        if (input.Kind == PointerEventKind.Leave)
        {
            if (_hoveredId.HasValue || _clearHovered)
            {
                _hoveredId = null;
                _clearHovered = false;
                return new PointerResult(Handled: false, RequestRepaint: true, RequestFocus: false);
            }

            return default;
        }

        if (input.Kind != PointerEventKind.Down || input.Button != 0)
        {
            return default;
        }

        if (Contains(_markAllReadBtnPx, input.X, input.Y))
        {
            _inbox.MarkAllRead();
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        if (Contains(_clearAllBtnPx, input.X, input.Y) || Contains(_footerClearBtnPx, input.X, input.Y))
        {
            if (DateTimeOffset.UtcNow < _clearConfirmUntilUtc)
            {
                _clearConfirmUntilUtc = DateTimeOffset.MinValue;
                _expandedIds.Clear();
                _scrollIndex = 0;
                _inbox.ClearAll();
            }
            else
            {
                _clearConfirmUntilUtc = DateTimeOffset.UtcNow.AddSeconds(4);
            }

            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        for (int i = 0; i < _cards.Count; i++)
        {
            CardHit card = _cards[i];
            if (Contains(card.DismissRect, input.X, input.Y))
            {
                _expandedIds.Remove(card.Id);
                _ = _inbox.Dismiss(card.Id);
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }

            if (Contains(card.SnoozeRect, input.X, input.Y))
            {
                _expandedIds.Remove(card.Id);
                _ = _inbox.Snooze(card.Id, TimeSpan.FromMinutes(10));
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }

            if (Contains(card.CardRect, input.X, input.Y))
            {
                _inbox.MarkRead(card.Id);
                if (!_expandedIds.Add(card.Id))
                {
                    _expandedIds.Remove(card.Id);
                }

                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }
        }

        return default;
    }

    private float EstimateCardHeightDip(InboxNotification n)
    {
        if (!_expandedIds.Contains(n.Id))
        {
            return CardBaseHeightDip;
        }

        int len = (n.Subtitle?.Length ?? 0) + (n.Details?.Length ?? 0);
        int extraLines = Math.Clamp((len / 46) + 1, 1, 4);
        return 52f + (extraLines * 14f) + 14f;
    }

    private static string ResolveAppTint(string source, AlertPriority priority, ThemeTokens tokens)
    {
        if (priority == AlertPriority.Critical) return tokens.AlertCriticalHex;
        if (priority == AlertPriority.High) return tokens.AlertWarningHex;

        bool isStoneCore = string.Equals(tokens.ThemePresetId, "stone-core", StringComparison.OrdinalIgnoreCase);
        string[] palette = isStoneCore
            ? ["#F59E0B", "#84CC16", "#D97706", "#65A30D", "#FBBF24", "#A3AAA2"]
            : ["#60A5FA", "#34D399", "#A78BFA", "#F472B6", "#38BDF8", "#FBBF24"];
        int hash = 0;
        for (int i = 0; i < source.Length; i++)
        {
            hash = unchecked((hash * 31) + char.ToUpperInvariant(source[i]));
        }

        return palette[(hash & 0x7FFFFFFF) % palette.Length];
    }

    private static string GetAppInitials(string source)
    {
        string clean = source.Replace("runic.", string.Empty, StringComparison.OrdinalIgnoreCase).Trim();
        if (clean.Length == 0) return "RN";
        return clean.Length == 1
            ? clean.ToUpperInvariant()
            : clean[..2].ToUpperInvariant();
    }

    private static string FormatRelativeTime(DateTimeOffset createdAtUtc)
    {
        TimeSpan delta = DateTimeOffset.UtcNow - createdAtUtc;
        if (delta.TotalSeconds < 45) return "now";
        if (delta.TotalMinutes < 60) return string.Create(CultureInfo.InvariantCulture, $"{(int)delta.TotalMinutes}m");
        if (delta.TotalHours < 24) return string.Create(CultureInfo.InvariantCulture, $"{(int)delta.TotalHours}h");
        return string.Create(CultureInfo.InvariantCulture, $"{(int)delta.TotalDays}d");
    }

    private static List<string> WrapLines(IRenderContext context, string text, float maxW, float fontDip, int maxLines)
    {
        List<string> lines = [];
        string[] words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
        {
            return lines;
        }

        string current = words[0];
        for (int i = 1; i < words.Length; i++)
        {
            string next = string.Concat(current, " ", words[i]);
            if (context.MeasureTextWidth(next, fontDip, 400, false) <= maxW)
            {
                current = next;
            }
            else
            {
                lines.Add(current);
                if (lines.Count >= maxLines - 1)
                {
                    string remainder = string.Join(' ', words.Skip(i));
                    lines.Add(ClipText(context, remainder, maxW, fontDip, 400));
                    return lines;
                }

                current = words[i];
            }
        }

        lines.Add(ClipText(context, current, maxW, fontDip, 400));
        return lines;
    }

    private static string ClipText(IRenderContext context, string text, float maxW, float fontDip, int weight)
    {
        if (context.MeasureTextWidth(text, fontDip, weight, false) <= maxW || text.Length <= 4)
        {
            return text;
        }

        int len = Math.Min(text.Length - 1, 96);
        while (len > 2)
        {
            string candidate = string.Concat(text.AsSpan(0, len), "…");
            if (context.MeasureTextWidth(candidate, fontDip, weight, false) <= maxW)
            {
                return candidate;
            }

            len--;
        }

        return "…";
    }

    private static bool Contains(RectF r, float x, float y) =>
        !r.IsEmpty && x >= r.X && x < r.Right && y >= r.Y && y < r.Bottom;

    private readonly record struct CardHit(Guid Id, RectF CardRect, RectF ChevronRect, RectF SnoozeRect, RectF DismissRect);
}
