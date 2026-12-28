using System.Globalization;
using Runic.Core.Contracts;
using Runic.Core.Models;

namespace Runic.Modules.AiAgentModule;

/// <summary>
/// Pure net10.0 hybrid AI Agent status pill driven by FileWatchAiAgentStatusService
/// (combining multi-task agent-status.json watcher + active IDE/CLI tool detection).
/// </summary>
public sealed class AiAgentModule : IRunicModule, IPopoverModule
{
    public const string ModuleId = "runic.aiagent";
    public const string PopoverId = "runic.aiagent.popover";

    private readonly IAiAgentStatusService _statusService;
    private IModuleContext? _context;
    private bool _showLabel = true;
    private bool _suspended;

    public string Id => ModuleId;
    public LayoutZone Zone => LayoutZone.Center;
    public int Order => 30;
    public string PopoverOwnerId => PopoverId;

    public AiAgentModule(IAiAgentStatusService statusService)
    {
        ArgumentNullException.ThrowIfNull(statusService);
        _statusService = statusService;
    }

    public IPopoverContent CreatePopoverContent() => new AiAgentPopoverContent(_statusService);

    public void Initialize(IModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        if (context.Settings.TryGetValue("showLabel", out string? raw) && bool.TryParse(raw, out bool show))
        {
            _showLabel = show;
        }

        _statusService.Changed += OnStatusChanged;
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
        if (!_showLabel)
        {
            return new ModuleSize(Math.Min(maxWidth, 22f), Math.Min(maxHeight, 24f));
        }

        string label = BuildPillLabel(_statusService.Current);
        float w = 22f + (Math.Min(18, label.Length) * 6.4f);
        return new ModuleSize(Math.Min(maxWidth, Math.Max(52f, w)), Math.Min(maxHeight, 24f));
    }

    public void Render(IRenderContext context, RectF bounds)
    {
        ArgumentNullException.ThrowIfNull(context);
        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        AiAgentStatusSnapshot s = _statusService.Current;
        float midY = bounds.Y + (bounds.Height * 0.5f);
        string dotHex = StatusColor(s.Status, tokens);

        context.DrawCircle(bounds.X + (8f * dpi), midY, 3.6f * dpi, dotHex, s.Status == AiAgentStatusKind.Idle ? 0.65f : 1f);
        if (_showLabel)
        {
            string label = BuildPillLabel(s);
            if (label.Length > 18)
            {
                label = label[..17] + "…";
            }

            context.DrawText(label, bounds.X + (16f * dpi), midY, tokens.TextPrimaryHex, 0.94f, Math.Max(10f, tokens.BaseFontSizeDip - 1.5f), 500, false);
        }
    }

    public PointerResult OnPointerEvent(PointerInput input) =>
        input.Kind == PointerEventKind.Down && input.Button == 0
            ? new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false)
            : default;

    private static string BuildPillLabel(AiAgentStatusSnapshot s)
    {
        IReadOnlyList<AiAgentTaskEntry> items = s.TaskItems;
        int needsYou = 0;
        int working = 0;
        for (int i = 0; i < items.Count; i++)
        {
            if (items[i].Status == AiAgentStatusKind.Waiting) needsYou++;
            else if (items[i].Status == AiAgentStatusKind.Running) working++;
        }

        if (needsYou > 0)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{needsYou} needs you");
        }

        if (working > 0)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{working} working");
        }

        return string.IsNullOrWhiteSpace(s.Label) ? "Idle" : s.Label;
    }

    internal static string StatusColor(AiAgentStatusKind status, ThemeTokens tokens) => status switch
    {
        AiAgentStatusKind.Running => tokens.AccentHex,
        AiAgentStatusKind.Waiting => tokens.AlertWarningHex,
        AiAgentStatusKind.Done => "#34D399",
        AiAgentStatusKind.Error => tokens.AlertCriticalHex,
        _ => tokens.TextSecondaryHex,
    };

    private void OnStatusChanged(object? sender, AiAgentStatusSnapshot snapshot)
    {
        if (!_suspended)
        {
            _context?.RequestInvalidate();
        }
    }

    public ValueTask DisposeAsync()
    {
        _statusService.Changed -= OnStatusChanged;
        return ValueTask.CompletedTask;
    }
}

public sealed class AiAgentPopoverContent : IPopoverContent
{
    private const float PreferredWidthDip = 396f;
    private const int VisibleCardSlots = 3;

    private readonly IAiAgentStatusService _statusService;
    private readonly List<(AgentFilter Filter, RectF Bounds)> _filterHits = [];
    private RectF _clearBtnPx = RectF.Empty;
    private AgentFilter _activeFilter = AgentFilter.All;
    private int _scrollOffset;

    public string Id => AiAgentModule.PopoverId;
    public float? PreferredMaxWidthDip => PreferredWidthDip;

    public AiAgentPopoverContent(IAiAgentStatusService statusService)
    {
        ArgumentNullException.ThrowIfNull(statusService);
        _statusService = statusService;
    }

    public void OnOpened()
    {
        _scrollOffset = 0;
        _statusService.RefreshDetected();
    }

    public ModuleSize Measure(float maxWidthDip, float maxHeightDip, float dpiScale)
    {
        _ = dpiScale;
        List<AiAgentTaskEntry> filtered = GetFilteredTasks(out _, out _, out _);
        int shown = Math.Min(VisibleCardSlots, Math.Max(1, filtered.Count));
        float h = 42f + (shown * 68f) + 12f;
        return new ModuleSize(Math.Min(maxWidthDip, PreferredWidthDip), Math.Min(maxHeightDip, h));
    }

    public void Render(IRenderContext context, RectF contentBoundsPx)
    {
        ArgumentNullException.ThrowIfNull(context);
        _filterHits.Clear();
        _clearBtnPx = RectF.Empty;

        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float font = tokens.BaseFontSizeDip;
        float x = contentBoundsPx.X;
        float y = contentBoundsPx.Y;
        float w = contentBoundsPx.Width;

        List<AiAgentTaskEntry> filtered = GetFilteredTasks(out int needsYou, out int working, out int done);

        // Top summary filter bar
        float chipX = x;
        float chipH = 22f * dpi;
        float chipFs = Math.Max(9.5f, font - 2.3f);

        chipX = DrawSummaryChip(context, chipX, y, chipH, chipFs, AgentFilter.NeedsYou, string.Create(CultureInfo.InvariantCulture, $"{needsYou} needs you"), tokens.AlertWarningHex, tokens);
        chipX = DrawSummaryChip(context, chipX, y, chipH, chipFs, AgentFilter.Working, string.Create(CultureInfo.InvariantCulture, $"{working} working"), tokens.AccentHex, tokens);
        _ = DrawSummaryChip(context, chipX, y, chipH, chipFs, AgentFilter.Done, string.Create(CultureInfo.InvariantCulture, $"{done} done"), "#34D399", tokens);

        float rightX = contentBoundsPx.Right;
        if (done > 0)
        {
            float cw = 42f * dpi;
            _clearBtnPx = new RectF(rightX - cw, y, cw, chipH);
            context.DrawRoundedRect(_clearBtnPx, 6f * dpi, tokens.BorderColorHex, 0.14f);
            float ctw = context.MeasureTextWidth("Clear", chipFs, 600, false);
            context.DrawText("Clear", _clearBtnPx.X + ((cw - ctw) * 0.5f), _clearBtnPx.Y + (chipH * 0.5f), tokens.TextSecondaryHex, 0.94f, chipFs, 600, false);
            rightX = _clearBtnPx.X - (8f * dpi);
        }

        if (filtered.Count > 0)
        {
            int maxOffset = Math.Max(0, filtered.Count - VisibleCardSlots);
            if (_scrollOffset > maxOffset) _scrollOffset = maxOffset;
            int start = _scrollOffset + 1;
            int end = Math.Min(filtered.Count, _scrollOffset + VisibleCardSlots);
            string rangeText = string.Create(CultureInfo.InvariantCulture, $"{start}–{end} of {filtered.Count}");
            float rw = context.MeasureTextWidth(rangeText, chipFs, 500, true);
            context.DrawText(rangeText, rightX - rw, y + (chipH * 0.5f), tokens.TextSecondaryHex, 0.72f, chipFs, 500, true);
        }

        y += 32f * dpi;

        if (filtered.Count == 0)
        {
            RectF emptyCard = new(x, y, w, 58f * dpi);
            context.DrawRoundedRect(emptyCard, 9f * dpi, tokens.BorderColorHex, 0.06f);
            context.DrawText("No active AI agent tasks detected.", x + (12f * dpi), y + (22f * dpi), tokens.TextPrimaryHex, 0.85f, Math.Max(11f, font - 0.5f), 500, false);
            context.DrawText("Monitors agent-status.json + local IDEs / CLI tools.", x + (12f * dpi), y + (40f * dpi), tokens.TextSecondaryHex, 0.68f, Math.Max(9.5f, font - 2.2f), 400, false);
            return;
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        int endIndex = Math.Min(filtered.Count, _scrollOffset + VisibleCardSlots);
        for (int i = _scrollOffset; i < endIndex; i++)
        {
            AiAgentTaskEntry task = filtered[i];
            RectF card = new(x, y, w, 60f * dpi);
            string statusHex = AiAgentModule.StatusColor(task.Status, tokens);

            context.DrawRoundedRect(card, 9f * dpi, statusHex, task.Status == AiAgentStatusKind.Idle ? 0.06f : 0.11f);
            context.DrawRoundedRectStroke(card, 9f * dpi, Math.Max(1f, dpi * 0.9f), statusHex, task.Status == AiAgentStatusKind.Idle ? 0.18f : 0.42f);

            // Tool/IDE icon badge + corner status glyph
            RectF badge = new(card.X + (10f * dpi), card.Y + (12f * dpi), 34f * dpi, 34f * dpi);
            (string code, string toolHex) = ToolBadge(task.ToolName, tokens);
            context.DrawRoundedRect(badge, 8f * dpi, toolHex, 0.22f);
            float cfs = Math.Max(10f, font - 1.5f);
            float ctw = context.MeasureTextWidth(code, cfs, 700, false);
            context.DrawText(code, badge.X + ((badge.Width - ctw) * 0.5f), badge.Y + (badge.Height * 0.5f), toolHex, 1f, cfs, 700, false);

            // Corner status pill dot
            float sx = badge.Right - (2f * dpi);
            float sy = badge.Bottom - (2f * dpi);
            context.DrawCircle(sx, sy, 6.5f * dpi, statusHex, 1f);
            string glyph = task.Status switch
            {
                AiAgentStatusKind.Waiting => "!",
                AiAgentStatusKind.Done => "✓",
                AiAgentStatusKind.Error => "×",
                _ => "•",
            };
            float gfs = Math.Max(8f, font - 3.5f);
            float gw = context.MeasureTextWidth(glyph, gfs, 700, false);
            context.DrawText(glyph, sx - (gw * 0.5f), sy, "#FFFFFF", 1f, gfs, 700, false);

            // Title + elapsed time
            float tx = badge.Right + (12f * dpi);
            string elapsed = FormatElapsed(now - task.StartedAtUtc);
            float efs = Math.Max(9.5f, font - 2f);
            float ew = context.MeasureTextWidth(elapsed, efs, 500, true);
            context.DrawText(elapsed, card.Right - (12f * dpi) - ew, card.Y + (17f * dpi), tokens.TextSecondaryHex, 0.78f, efs, 500, true);

            string title = Truncate(task.Title, 32);
            context.DrawText(title, tx, card.Y + (17f * dpi), tokens.TextPrimaryHex, 0.98f, Math.Max(11.5f, font - 0.3f), 600, false);

            // Active prompt/action
            string action = string.IsNullOrWhiteSpace(task.ActionText) ? task.ToolName : task.ActionText;
            context.DrawText(Truncate(action, 44), tx, card.Y + (34f * dpi), tokens.TextSecondaryHex, 0.88f, Math.Max(9.5f, font - 1.8f), 400, false);

            // Workspace folder + tool tag
            string meta = string.IsNullOrWhiteSpace(task.WorkspaceFolder)
                ? task.ToolName
                : string.Create(CultureInfo.InvariantCulture, $"{task.WorkspaceFolder} · {task.ToolName}");
            context.DrawText(Truncate(meta, 46), tx, card.Y + (49f * dpi), statusHex, 0.80f, Math.Max(9f, font - 2.6f), 500, false);

            y += 68f * dpi;
        }
    }

    private float DrawSummaryChip(
        IRenderContext context,
        float x,
        float y,
        float h,
        float fs,
        AgentFilter filter,
        string label,
        string dotHex,
        ThemeTokens tokens)
    {
        float dpi = context.DpiScale;
        float tw = context.MeasureTextWidth(label, fs, 600, true);
        float w = tw + (22f * dpi);
        RectF chip = new(x, y, w, h);
        bool active = _activeFilter == filter;
        context.DrawRoundedRect(chip, 6f * dpi, active ? dotHex : tokens.BorderColorHex, active ? 0.24f : 0.10f);
        if (active)
        {
            context.DrawRoundedRectStroke(chip, 6f * dpi, Math.Max(1f, dpi * 0.8f), dotHex, 0.55f);
        }

        context.DrawCircle(chip.X + (8f * dpi), chip.Y + (h * 0.5f), 2.8f * dpi, dotHex, 1f);
        context.DrawText(label, chip.X + (14f * dpi), chip.Y + (h * 0.5f), active ? dotHex : tokens.TextPrimaryHex, active ? 1f : 0.86f, fs, 600, true);
        _filterHits.Add((filter, chip));
        return x + w + (6f * dpi);
    }

    private List<AiAgentTaskEntry> GetFilteredTasks(out int needsYou, out int working, out int done)
    {
        IReadOnlyList<AiAgentTaskEntry> all = _statusService.Current.TaskItems;
        needsYou = 0;
        working = 0;
        done = 0;

        for (int i = 0; i < all.Count; i++)
        {
            switch (all[i].Status)
            {
                case AiAgentStatusKind.Waiting:
                case AiAgentStatusKind.Error:
                    needsYou++;
                    break;
                case AiAgentStatusKind.Running:
                    working++;
                    break;
                case AiAgentStatusKind.Done:
                    done++;
                    break;
            }
        }

        if (_activeFilter == AgentFilter.All)
        {
            return [.. all];
        }

        List<AiAgentTaskEntry> filtered = [];
        for (int i = 0; i < all.Count; i++)
        {
            AiAgentTaskEntry t = all[i];
            bool match = _activeFilter switch
            {
                AgentFilter.NeedsYou => t.Status is AiAgentStatusKind.Waiting or AiAgentStatusKind.Error,
                AgentFilter.Working => t.Status == AiAgentStatusKind.Running,
                AgentFilter.Done => t.Status == AiAgentStatusKind.Done,
                _ => true,
            };
            if (match) filtered.Add(t);
        }

        return filtered;
    }

    public PointerResult OnPointerEvent(PointerInput input)
    {
        if (input.Kind == PointerEventKind.Wheel && input.WheelDelta != 0)
        {
            List<AiAgentTaskEntry> filtered = GetFilteredTasks(out _, out _, out _);
            int maxOffset = Math.Max(0, filtered.Count - VisibleCardSlots);
            int delta = input.WheelDelta > 0 ? -1 : 1;
            int next = Math.Clamp(_scrollOffset + delta, 0, maxOffset);
            if (next != _scrollOffset)
            {
                _scrollOffset = next;
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }

            return default;
        }

        if (input.Kind != PointerEventKind.Down || input.Button != 0)
        {
            return default;
        }

        if (Contains(_clearBtnPx, input.X, input.Y))
        {
            _statusService.ClearCompleted();
            _scrollOffset = 0;
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        for (int i = 0; i < _filterHits.Count; i++)
        {
            if (Contains(_filterHits[i].Bounds, input.X, input.Y))
            {
                _activeFilter = _activeFilter == _filterHits[i].Filter ? AgentFilter.All : _filterHits[i].Filter;
                _scrollOffset = 0;
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }
        }

        return default;
    }

    private static (string Code, string Hex) ToolBadge(string toolName, ThemeTokens tokens)
    {
        bool isStoneCore = string.Equals(tokens.ThemePresetId, "stone-core", StringComparison.OrdinalIgnoreCase);
        string lower = toolName.ToLowerInvariant();
        if (lower.Contains("claude", StringComparison.Ordinal)) return ("CC", "#F59E0B");
        if (lower.Contains("gemini", StringComparison.Ordinal)) return ("GM", isStoneCore ? "#FDE047" : "#38BDF8");
        if (lower.Contains("codex", StringComparison.Ordinal)) return ("CX", isStoneCore ? "#65A30D" : "#34D399");
        if (lower.Contains("cursor", StringComparison.Ordinal)) return ("Cu", isStoneCore ? "#84CC16" : "#A78BFA");
        if (lower.Contains("windsurf", StringComparison.Ordinal)) return ("WS", isStoneCore ? "#A3AAA2" : "#2DD4BF");
        if (lower.Contains("vs code", StringComparison.Ordinal) || lower.Contains("code", StringComparison.Ordinal)) return ("VS", isStoneCore ? "#D97706" : "#60A5FA");
        string code = string.IsNullOrWhiteSpace(toolName) ? "AI" : toolName[..Math.Min(2, toolName.Length)].ToUpperInvariant();
        return (code, "#94A3B8");
    }

    private static string FormatElapsed(TimeSpan span)
    {
        if (span.TotalSeconds < 0) return "0s";
        if (span.TotalHours >= 1) return string.Create(CultureInfo.InvariantCulture, $"{(int)span.TotalHours}h");
        if (span.TotalMinutes >= 1) return string.Create(CultureInfo.InvariantCulture, $"{(int)span.TotalMinutes}m");
        return string.Create(CultureInfo.InvariantCulture, $"{Math.Max(1, (int)span.TotalSeconds)}s");
    }

    private static string Truncate(string text, int maxLen) =>
        text.Length > maxLen ? text[..(maxLen - 1)] + "…" : text;

    private static bool Contains(RectF r, float x, float y) =>
        !r.IsEmpty && x >= r.X && x < r.Right && y >= r.Y && y < r.Bottom;

    private enum AgentFilter
    {
        All,
        NeedsYou,
        Working,
        Done,
    }
}
