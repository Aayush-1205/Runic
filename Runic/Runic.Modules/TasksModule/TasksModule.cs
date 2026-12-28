using System.Globalization;
using Runic.Core.Contracts;
using Runic.Core.Models;
using Runic.Modules.Common;

namespace Runic.Modules.TasksModule;

/// <summary>
/// Pure net10.0 checkable todo &amp; due-reminder Rune backed by atomic tasks.json.
/// Supports inline task entry, quick +15m/+1h due reminders, Snooze (10m), and Done.
/// </summary>
public sealed class TasksModule : IRunicModule, IPopoverModule
{
    public const string ModuleId = "runic.tasks";
    public const string PopoverId = "runic.tasks.popover";

    private readonly ITaskStoreService _taskStore;
    private IModuleContext? _context;
    private int _snoozeMinutes = 10;
    private bool _suspended;

    public string Id => ModuleId;
    public LayoutZone Zone => LayoutZone.Right;
    public int Order => 3;
    public string PopoverOwnerId => PopoverId;

    public TasksModule(ITaskStoreService taskStore)
    {
        ArgumentNullException.ThrowIfNull(taskStore);
        _taskStore = taskStore;
    }

    public IPopoverContent CreatePopoverContent() => new TasksPopoverContent(_taskStore, _snoozeMinutes);

    public void Initialize(IModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        if (context.Settings.TryGetValue("defaultSnoozeMinutes", out string? raw)
            && int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int m))
        {
            _snoozeMinutes = Math.Clamp(m, 1, 120);
        }

        _taskStore.Changed += OnTasksChanged;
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
        int openCount = CountOpenTasks(_taskStore.Tasks);
        return new ModuleSize(Math.Min(maxWidth, openCount > 0 ? 40f : 24f), Math.Min(maxHeight, 24f));
    }

    public void Render(IRenderContext context, RectF bounds)
    {
        ArgumentNullException.ThrowIfNull(context);
        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float midY = bounds.Y + (bounds.Height * 0.5f);
        float s = 12f * dpi;
        RectF box = new(bounds.X + (5f * dpi), midY - (s * 0.5f), s, s);
        context.DrawRoundedRect(box, 3f * dpi, tokens.BorderColorHex, 0.22f);
        context.DrawLine(box.X + (2.8f * dpi), midY, box.X + (5f * dpi), midY + (2.4f * dpi), Math.Max(1.2f, 1.3f * dpi), tokens.AccentHex, 0.96f);
        context.DrawLine(box.X + (5f * dpi), midY + (2.4f * dpi), box.X + (9.2f * dpi), midY - (2.4f * dpi), Math.Max(1.2f, 1.3f * dpi), tokens.AccentHex, 0.96f);

        int openCount = CountOpenTasks(_taskStore.Tasks);
        if (openCount > 0)
        {
            string label = openCount > 99 ? "99" : openCount.ToString(CultureInfo.InvariantCulture);
            context.DrawText(label, box.Right + (4f * dpi), midY, tokens.TextPrimaryHex, 0.92f, Math.Max(10f, tokens.BaseFontSizeDip - 2f), 600, true);
        }
    }

    public PointerResult OnPointerEvent(PointerInput input) =>
        input.Kind == PointerEventKind.Down && input.Button == 0
            ? new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false)
            : default;

    private static int CountOpenTasks(IReadOnlyList<TaskEntry> items)
    {
        int count = 0;
        for (int i = 0; i < items.Count; i++)
        {
            if (!items[i].IsCompleted) count++;
        }

        return count;
    }

    private void OnTasksChanged(object? sender, IReadOnlyList<TaskEntry> items)
    {
        if (!_suspended)
        {
            _context?.RequestInvalidate();
        }
    }

    public ValueTask DisposeAsync()
    {
        _taskStore.Changed -= OnTasksChanged;
        return ValueTask.CompletedTask;
    }
}

public sealed class TasksPopoverContent : IPopoverContent
{
    private const float PreferredWidthDip = 336f;
    private const int MaxVisible = 8;
    private const int VkBack = 0x08;
    private const int VkReturn = 0x0D;
    private const int VkEscape = 0x1B;

    private readonly ITaskStoreService _taskStore;
    private readonly int _snoozeMinutes;
    private string _draft = string.Empty;
    private int _draftDueOffsetMinutes;
    private RectF _inputPx = RectF.Empty;
    private RectF _addBtnPx = RectF.Empty;
    private RectF _due15Px = RectF.Empty;
    private RectF _due60Px = RectF.Empty;
    private RectF _clearBtnPx = RectF.Empty;
    private readonly List<TaskRowHit> _rows = [];

    public string Id => TasksModule.PopoverId;
    public bool RequestTemporaryFocusOnOpen => true;

    public TasksPopoverContent(ITaskStoreService taskStore, int snoozeMinutes = 10)
    {
        ArgumentNullException.ThrowIfNull(taskStore);
        _taskStore = taskStore;
        _snoozeMinutes = snoozeMinutes;
    }

    public ModuleSize Measure(float maxWidthDip, float maxHeightDip, float dpiScale)
    {
        _ = dpiScale;
        int visible = Math.Min(MaxVisible, _taskStore.Tasks.Count);
        float h = 28f + 30f + 24f + (visible == 0 ? 44f : visible * 30f);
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

        IReadOnlyList<TaskEntry> tasks = _taskStore.Tasks;
        context.DrawText("Tasks & Reminders", contentBoundsPx.X, y + (10f * dpi), tokens.TextPrimaryHex, 1f, Math.Max(12f, font + 0.5f), 600, false);

        float cw = 48f * dpi;
        _clearBtnPx = new RectF(contentBoundsPx.Right - cw, y, cw, 20f * dpi);
        context.DrawRoundedRect(_clearBtnPx, 5f * dpi, tokens.BorderColorHex, 0.12f);
        float clw = context.MeasureTextWidth("Clear", font - 2f, 500, false);
        context.DrawText("Clear", _clearBtnPx.X + ((cw - clw) * 0.5f), _clearBtnPx.Y + (10f * dpi), tokens.TextSecondaryHex, 0.90f, font - 2f, 500, false);
        y += 28f * dpi;

        float addW = 48f * dpi;
        _inputPx = new RectF(contentBoundsPx.X, y, contentBoundsPx.Width - addW - (6f * dpi), 24f * dpi);
        _addBtnPx = new RectF(_inputPx.Right + (6f * dpi), y, addW, 24f * dpi);
        context.DrawRoundedRect(_inputPx, 6f * dpi, tokens.BorderColorHex, 0.12f);
        string inputLabel = _draft.Length == 0 ? "Add a task and press Enter..." : _draft;
        context.DrawText(inputLabel, _inputPx.X + (8f * dpi), _inputPx.Y + (12f * dpi), _draft.Length == 0 ? tokens.TextSecondaryHex : tokens.TextPrimaryHex, _draft.Length == 0 ? 0.65f : 0.96f, font - 1f, 400, false);
        context.DrawRoundedRect(_addBtnPx, 6f * dpi, tokens.AccentHex, 0.85f);
        float aw = context.MeasureTextWidth("Add", font - 1f, 600, false);
        context.DrawText("Add", _addBtnPx.X + ((addW - aw) * 0.5f), _addBtnPx.Y + (12f * dpi), "#0B0D12", 1f, font - 1f, 600, false);
        y += 30f * dpi;

        // Quick due reminder chips
        _due15Px = new RectF(contentBoundsPx.X, y, 64f * dpi, 18f * dpi);
        _due60Px = new RectF(_due15Px.Right + (6f * dpi), y, 56f * dpi, 18f * dpi);
        DrawChip(context, _due15Px, "In 15m", _draftDueOffsetMinutes == 15, tokens, font - 2f);
        DrawChip(context, _due60Px, "In 1h", _draftDueOffsetMinutes == 60, tokens, font - 2f);
        y += 24f * dpi;

        if (tasks.Count == 0)
        {
            context.DrawText("No tasks yet.", contentBoundsPx.X, y + (18f * dpi), tokens.TextSecondaryHex, 0.72f, font - 1f, 400, false);
            return;
        }

        for (int i = 0; i < tasks.Count && i < MaxVisible; i++)
        {
            TaskEntry t = tasks[i];
            float rowH = 26f * dpi;
            RectF rowRect = new(contentBoundsPx.X, y, contentBoundsPx.Width, rowH);
            RectF checkRect = new(rowRect.X, y + (5f * dpi), 16f * dpi, 16f * dpi);
            RectF delRect = new(rowRect.Right - (20f * dpi), y + (3f * dpi), 20f * dpi, 20f * dpi);
            RectF snoozeRect = new(delRect.X - (46f * dpi), y + (3f * dpi), 42f * dpi, 20f * dpi);

            context.DrawRoundedRect(checkRect, 4f * dpi, t.IsCompleted ? tokens.AccentHex : tokens.BorderColorHex, t.IsCompleted ? 0.90f : 0.20f);
            float midY = y + (rowH * 0.5f);
            string title = t.Title.Length > 28 ? t.Title[..28] + "…" : t.Title;
            context.DrawText(title, checkRect.Right + (8f * dpi), midY, t.IsCompleted ? tokens.TextSecondaryHex : tokens.TextPrimaryHex, t.IsCompleted ? 0.55f : 0.96f, font - 1f, 500, false);

            if (!t.IsCompleted)
            {
                context.DrawRoundedRect(snoozeRect, 4f * dpi, tokens.BorderColorHex, 0.12f);
                string snzLabel = string.Create(CultureInfo.InvariantCulture, $"+{_snoozeMinutes}m");
                float sw = context.MeasureTextWidth(snzLabel, font - 2.5f, 500, true);
                context.DrawText(snzLabel, snoozeRect.X + ((snoozeRect.Width - sw) * 0.5f), midY, tokens.TextSecondaryHex, 0.90f, font - 2.5f, 500, true);
            }

            ModuleVectorIcons.DrawClose(
                context,
                delRect.X + (delRect.Width * 0.5f),
                delRect.Y + (delRect.Height * 0.5f),
                10f * dpi,
                tokens.TextSecondaryHex,
                0.78f);

            _rows.Add(new TaskRowHit(t.Id, checkRect, snoozeRect, delRect, !t.IsCompleted));
            y += 30f * dpi;
        }
    }

    public bool OnTextInput(char ch)
    {
        if (char.IsControl(ch) || _draft.Length >= 100)
        {
            return false;
        }

        _draft += ch;
        return true;
    }

    public bool OnKeyDown(int virtualKey)
    {
        if (virtualKey == VkBack && _draft.Length > 0)
        {
            _draft = _draft[..^1];
            return true;
        }

        if (virtualKey == VkReturn)
        {
            CommitDraft();
            return true;
        }

        if (virtualKey == VkEscape && _draft.Length > 0)
        {
            _draft = string.Empty;
            return true;
        }

        return false;
    }

    public PointerResult OnPointerEvent(PointerInput input)
    {
        if (input.Kind != PointerEventKind.Down || input.Button != 0)
        {
            return default;
        }

        if (Contains(_addBtnPx, input.X, input.Y))
        {
            CommitDraft();
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: true);
        }

        if (Contains(_inputPx, input.X, input.Y))
        {
            return new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: true);
        }

        if (Contains(_due15Px, input.X, input.Y))
        {
            _draftDueOffsetMinutes = _draftDueOffsetMinutes == 15 ? 0 : 15;
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: true);
        }

        if (Contains(_due60Px, input.X, input.Y))
        {
            _draftDueOffsetMinutes = _draftDueOffsetMinutes == 60 ? 0 : 60;
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: true);
        }

        if (Contains(_clearBtnPx, input.X, input.Y))
        {
            _taskStore.ClearCompleted();
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        for (int i = 0; i < _rows.Count; i++)
        {
            TaskRowHit row = _rows[i];
            if (Contains(row.CheckRect, input.X, input.Y))
            {
                _ = _taskStore.ToggleComplete(row.Id);
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }

            if (row.CanSnooze && Contains(row.SnoozeRect, input.X, input.Y))
            {
                _ = _taskStore.SnoozeTask(row.Id, TimeSpan.FromMinutes(_snoozeMinutes));
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }

            if (Contains(row.DeleteRect, input.X, input.Y))
            {
                _ = _taskStore.RemoveTask(row.Id);
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }
        }

        return default;
    }

    private void CommitDraft()
    {
        if (string.IsNullOrWhiteSpace(_draft))
        {
            return;
        }

        DateTimeOffset? due = _draftDueOffsetMinutes > 0
            ? DateTimeOffset.UtcNow.AddMinutes(_draftDueOffsetMinutes)
            : null;
        _ = _taskStore.AddTask(_draft, due);
        _draft = string.Empty;
        _draftDueOffsetMinutes = 0;
    }

    private static void DrawChip(IRenderContext context, RectF rect, string label, bool active, ThemeTokens tokens, float font)
    {
        float dpi = context.DpiScale;
        context.DrawRoundedRect(rect, 5f * dpi, active ? tokens.AccentHex : tokens.BorderColorHex, active ? 0.25f : 0.10f);
        float w = context.MeasureTextWidth(label, font, active ? 600 : 500, true);
        context.DrawText(label, rect.X + ((rect.Width - w) * 0.5f), rect.Y + (rect.Height * 0.5f), active ? tokens.AccentHex : tokens.TextSecondaryHex, 0.94f, font, active ? 600 : 500, true);
    }

    private static bool Contains(RectF r, float x, float y) =>
        !r.IsEmpty && x >= r.X && x < r.Right && y >= r.Y && y < r.Bottom;

    private readonly record struct TaskRowHit(Guid Id, RectF CheckRect, RectF SnoozeRect, RectF DeleteRect, bool CanSnooze);
}
