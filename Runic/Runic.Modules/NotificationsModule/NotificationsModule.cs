using System.Globalization;
using Runic.Core.Contracts;
using Runic.Core.Models;

namespace Runic.Modules.NotificationsModule;

/// <summary>
/// Pure net10.0 unified notifications inbox Rune capturing Runic &amp; priority alerts
/// with unread badge dot, Dismiss, Snooze (10m), and Clear All.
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
        return new ModuleSize(Math.Min(maxWidth, 24f), Math.Min(maxHeight, 24f));
    }

    public void Render(IRenderContext context, RectF bounds)
    {
        ArgumentNullException.ThrowIfNull(context);
        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float cx = bounds.X + (bounds.Width * 0.5f);
        float cy = bounds.Y + (bounds.Height * 0.5f);

        // Simple geometric bell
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
    private const float PreferredWidthDip = 332f;
    private readonly INotificationInboxService _inbox;
    private RectF _clearAllBtnPx = RectF.Empty;
    private readonly List<(Guid Id, RectF SnoozeRect, RectF DismissRect)> _rows = [];

    public string Id => NotificationsModule.PopoverId;

    public NotificationsPopoverContent(INotificationInboxService inbox)
    {
        ArgumentNullException.ThrowIfNull(inbox);
        _inbox = inbox;
    }

    public void OnOpened() => _inbox.MarkAllRead();

    public ModuleSize Measure(float maxWidthDip, float maxHeightDip, float dpiScale)
    {
        _ = dpiScale;
        int visible = Math.Min(7, _inbox.Items.Count);
        float h = 30f + (visible == 0 ? 48f : visible * 42f);
        return new ModuleSize(Math.Min(maxWidthDip, PreferredWidthDip), Math.Min(maxHeightDip, h));
    }

    public void Render(IRenderContext context, RectF contentBoundsPx)
    {
        ArgumentNullException.ThrowIfNull(context);
        _rows.Clear();
        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float font = tokens.BaseFontSizeDip;
        float y = contentBoundsPx.Y;

        IReadOnlyList<InboxNotification> items = _inbox.Items;
        context.DrawText("Notifications", contentBoundsPx.X, y + (10f * dpi), tokens.TextPrimaryHex, 1f, Math.Max(12f, font + 0.5f), 600, false);

        if (items.Count > 0)
        {
            float cw = 58f * dpi;
            _clearAllBtnPx = new RectF(contentBoundsPx.Right - cw, y, cw, 20f * dpi);
            context.DrawRoundedRect(_clearAllBtnPx, 5f * dpi, tokens.BorderColorHex, 0.12f);
            float tw = context.MeasureTextWidth("Clear All", font - 2f, 500, false);
            context.DrawText("Clear All", _clearAllBtnPx.X + ((cw - tw) * 0.5f), _clearAllBtnPx.Y + (10f * dpi), tokens.TextSecondaryHex, 0.92f, font - 2f, 500, false);
        }
        else
        {
            _clearAllBtnPx = RectF.Empty;
        }

        y += 28f * dpi;

        if (items.Count == 0)
        {
            context.DrawText("You're all caught up.", contentBoundsPx.X, y + (18f * dpi), tokens.TextSecondaryHex, 0.72f, font - 1f, 400, false);
            return;
        }

        for (int i = 0; i < items.Count && i < 7; i++)
        {
            InboxNotification n = items[i];
            RectF row = new(contentBoundsPx.X, y, contentBoundsPx.Width, 36f * dpi);
            context.DrawRoundedRect(row, 6f * dpi, tokens.BorderColorHex, 0.08f);

            string dotHex = n.Priority switch
            {
                AlertPriority.Critical => tokens.AlertCriticalHex,
                AlertPriority.High => tokens.AlertWarningHex,
                _ => tokens.AccentHex,
            };
            context.DrawCircle(row.X + (9f * dpi), row.Y + (12f * dpi), 3f * dpi, dotHex, 0.96f);

            string title = n.Title.Length > 26 ? n.Title[..26] + "…" : n.Title;
            context.DrawText(title, row.X + (18f * dpi), row.Y + (12f * dpi), tokens.TextPrimaryHex, 0.96f, font - 1f, 600, false);
            string sub = n.Subtitle ?? n.CreatedAtUtc.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);
            if (sub.Length > 30) sub = sub[..30] + "…";
            context.DrawText(sub, row.X + (18f * dpi), row.Y + (26f * dpi), tokens.TextSecondaryHex, 0.76f, Math.Max(9f, font - 2.5f), 400, true);

            RectF dismissRect = new(row.Right - (24f * dpi), row.Y + (8f * dpi), 20f * dpi, 20f * dpi);
            RectF snoozeRect = new(dismissRect.X - (46f * dpi), row.Y + (8f * dpi), 42f * dpi, 20f * dpi);
            context.DrawRoundedRect(snoozeRect, 4f * dpi, tokens.BorderColorHex, 0.14f);
            float sw = context.MeasureTextWidth("10m", font - 2.5f, 500, true);
            context.DrawText("10m", snoozeRect.X + ((snoozeRect.Width - sw) * 0.5f), row.Y + (18f * dpi), tokens.TextSecondaryHex, 0.92f, font - 2.5f, 500, true);

            float dw = context.MeasureTextWidth("×", font, 500, false);
            context.DrawText("×", dismissRect.X + ((dismissRect.Width - dw) * 0.5f), row.Y + (18f * dpi), tokens.TextSecondaryHex, 0.80f, font, 500, false);

            _rows.Add((n.Id, snoozeRect, dismissRect));
            y += 42f * dpi;
        }
    }

    public PointerResult OnPointerEvent(PointerInput input)
    {
        if (input.Kind != PointerEventKind.Down || input.Button != 0)
        {
            return default;
        }

        if (Contains(_clearAllBtnPx, input.X, input.Y))
        {
            _inbox.ClearAll();
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        for (int i = 0; i < _rows.Count; i++)
        {
            if (Contains(_rows[i].SnoozeRect, input.X, input.Y))
            {
                _ = _inbox.Snooze(_rows[i].Id, TimeSpan.FromMinutes(10));
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }

            if (Contains(_rows[i].DismissRect, input.X, input.Y))
            {
                _ = _inbox.Dismiss(_rows[i].Id);
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }
        }

        return default;
    }

    private static bool Contains(RectF r, float x, float y) =>
        !r.IsEmpty && x >= r.X && x < r.Right && y >= r.Y && y < r.Bottom;
}
