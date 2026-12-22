using System.Globalization;
using Runic.Core.Contracts;
using Runic.Core.Models;

namespace Runic.Modules.DebugStatusModule;

/// <summary>
/// Pure net10.0 runtime metrics snapshot displayed inside debug.status's System Snapshot popover.
/// Sampled on demand when opened or after Trim GC (zero polling when closed).
/// </summary>
public sealed record DebugRuntimeMetrics(
    double WorkingSetMb,
    double GcHeapMb,
    float CurrentFps,
    bool IsAnimating,
    float DpiScale,
    int RefreshRateHz,
    int MonitorWidthPx,
    int MonitorHeightPx,
    TimeSpan Uptime,
    int ThreadCount,
    string RendererBackend);

/// <summary>
/// Redesigned pure net10.0 System Snapshot popover:
/// - Header with live state pill (IDLE · 0 FPS / ACTIVE · N FPS)
/// - 2x2 rounded elevated metric cards (Working Set, Scheduler, Monitor, Process)
/// - Compact Renderer &amp; Engine readout row
/// - Bottom quick action bar (Copy Snapshot, Open Log, Trim GC)
/// Zero polling when closed.
/// </summary>
public sealed class SystemSnapshotPopoverContent : IPopoverContent
{
    private const float PreferredWidthDip = 314f;
    private const float HeaderHeightDip = 28f;
    private const float CardHeightDip = 56f;
    private const float CardGapDip = 8f;
    private const float RendererRowDip = 26f;
    private const float ActionBarDip = 28f;
    private const string IdleBadgeHex = "#34D399";

    private readonly Func<DebugRuntimeMetrics> _getMetrics;
    private readonly Action<string>? _copyToClipboard;
    private readonly Action? _openLogFile;
    private readonly Action? _trimGc;

    private RectF _copyBtnBounds = RectF.Empty;
    private RectF _logBtnBounds = RectF.Empty;
    private RectF _trimBtnBounds = RectF.Empty;
    private int _hoveredBtn = -1;
    private DateTimeOffset _copiedUntilUtc;

    public string Id => "debug.status.popover";

    public SystemSnapshotPopoverContent(
        Func<DebugRuntimeMetrics> getMetrics,
        Action<string>? copyToClipboard = null,
        Action? openLogFile = null,
        Action? trimGc = null)
    {
        ArgumentNullException.ThrowIfNull(getMetrics);
        _getMetrics = getMetrics;
        _copyToClipboard = copyToClipboard;
        _openLogFile = openLogFile;
        _trimGc = trimGc;
    }

    public void OnOpened()
    {
        _hoveredBtn = -1;
        _copiedUntilUtc = DateTimeOffset.MinValue;
    }

    public ModuleSize Measure(float maxWidthDip, float maxHeightDip, float dpiScale)
    {
        _ = dpiScale;
        float height = HeaderHeightDip + 8f + (CardHeightDip * 2f) + CardGapDip + 8f + RendererRowDip + 10f + ActionBarDip + 2f;
        return new ModuleSize(Math.Min(maxWidthDip, PreferredWidthDip), Math.Min(maxHeightDip, height));
    }

    public void Render(IRenderContext context, RectF contentBoundsPx)
    {
        ArgumentNullException.ThrowIfNull(context);

        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float baseFont = tokens.BaseFontSizeDip;
        DebugRuntimeMetrics m = _getMetrics();

        // Header
        float headerH = HeaderHeightDip * dpi;
        float headerMidY = contentBoundsPx.Y + (headerH * 0.44f);
        context.DrawText("System Snapshot", contentBoundsPx.X + (2f * dpi), headerMidY, tokens.TextPrimaryHex, 1f, Math.Max(12.5f, baseFont + 1f), 600, false);

        bool active = m.IsAnimating || m.CurrentFps >= 0.5f;
        string stateHex = active ? tokens.AccentHex : IdleBadgeHex;
        string badgeText = active
            ? string.Create(CultureInfo.InvariantCulture, $"ACTIVE · {m.CurrentFps:0} FPS")
            : "IDLE · 0 FPS";
        float badgeFont = Math.Max(9f, baseFont - 3f);
        float badgeW = context.MeasureTextWidth(badgeText, badgeFont, 600, true) + (18f * dpi);
        float badgeH = 19f * dpi;
        RectF badgeRect = new(contentBoundsPx.Right - badgeW, headerMidY - (badgeH * 0.5f), badgeW, badgeH);
        context.DrawRoundedRect(badgeRect, 9.5f * dpi, stateHex, 0.16f);
        context.DrawRoundedRectStroke(badgeRect, 9.5f * dpi, Math.Max(1f, dpi * 0.9f), stateHex, 0.42f);
        context.DrawCircle(badgeRect.X + (8f * dpi), headerMidY, 2.5f * dpi, stateHex, 1f);
        context.DrawText(badgeText, badgeRect.X + (14f * dpi), headerMidY, stateHex, 1f, badgeFont, 600, true);

        // 2x2 Metric Cards
        float y = contentBoundsPx.Y + headerH + (8f * dpi);
        float gap = CardGapDip * dpi;
        float cardW = (contentBoundsPx.Width - gap) * 0.5f;
        float cardH = CardHeightDip * dpi;

        string wsVal = string.Create(CultureInfo.InvariantCulture, $"{m.WorkingSetMb:0.0} MB");
        string wsSub = string.Create(CultureInfo.InvariantCulture, $"GC heap: {m.GcHeapMb:0.0} MB");
        DrawMetricCard(context, new RectF(contentBoundsPx.X, y, cardW, cardH), "Working Set", wsVal, wsSub, tokens, baseFont, null);

        string fpsVal = string.Create(CultureInfo.InvariantCulture, $"{m.CurrentFps:0} FPS");
        string fpsSub = active ? "Active animations" : "Idle (0-FPS wake)";
        DrawMetricCard(context, new RectF(contentBoundsPx.X + cardW + gap, y, cardW, cardH), "Scheduler", fpsVal, fpsSub, tokens, baseFont, stateHex);

        y += cardH + gap;

        int dpiPct = (int)Math.Round(m.DpiScale * 100f);
        string monVal = string.Create(CultureInfo.InvariantCulture, $"{dpiPct}% · {m.RefreshRateHz} Hz");
        string monSub = string.Create(CultureInfo.InvariantCulture, $"{m.MonitorWidthPx}×{m.MonitorHeightPx}");
        DrawMetricCard(context, new RectF(contentBoundsPx.X, y, cardW, cardH), "Monitor", monVal, monSub, tokens, baseFont, null);

        string procVal = FormatUptime(m.Uptime);
        string procSub = string.Create(CultureInfo.InvariantCulture, $"Threads: {m.ThreadCount}");
        DrawMetricCard(context, new RectF(contentBoundsPx.X + cardW + gap, y, cardW, cardH), "Process", procVal, procSub, tokens, baseFont, null);

        // Renderer & Engine row
        y += cardH + (8f * dpi);
        float rendH = RendererRowDip * dpi;
        RectF rendRect = new(contentBoundsPx.X, y, contentBoundsPx.Width, rendH);
        context.DrawRoundedRect(rendRect, 8f * dpi, tokens.BorderColorHex, 0.06f);
        context.DrawRoundedRectStroke(rendRect, 8f * dpi, Math.Max(1f, dpi * 0.85f), tokens.BorderColorHex, 0.12f);

        float rendMidY = rendRect.Y + (rendH * 0.5f);
        float rendFont = Math.Max(10f, baseFont - 1.5f);
        context.DrawText("Renderer", rendRect.X + (10f * dpi), rendMidY, tokens.TextSecondaryHex, 0.86f, rendFont, 500, false);
        string backendText = string.IsNullOrWhiteSpace(m.RendererBackend) ? "SoftwareLayered" : m.RendererBackend;
        float bw = context.MeasureTextWidth(backendText, rendFont, 600, true);
        context.DrawText(backendText, rendRect.Right - bw - (10f * dpi), rendMidY, tokens.TextPrimaryHex, 0.96f, rendFont, 600, true);

        // Bottom Quick Action Bar
        y += rendH + (10f * dpi);
        float barH = ActionBarDip * dpi;
        float btnGap = 6f * dpi;
        float btnW = (contentBoundsPx.Width - (btnGap * 2f)) / 3f;

        _copyBtnBounds = new RectF(contentBoundsPx.X, y, btnW, barH);
        _logBtnBounds = new RectF(contentBoundsPx.X + btnW + btnGap, y, btnW, barH);
        _trimBtnBounds = new RectF(contentBoundsPx.X + ((btnW + btnGap) * 2f), y, btnW, barH);

        bool copied = DateTimeOffset.UtcNow <= _copiedUntilUtc;
        DrawActionChip(context, _copyBtnBounds, copied ? "Copied" : "Copy Snapshot", hovered: _hoveredBtn == 0, accent: copied, tokens, baseFont);
        DrawActionChip(context, _logBtnBounds, "Open Log", hovered: _hoveredBtn == 1, accent: false, tokens, baseFont);
        DrawActionChip(context, _trimBtnBounds, "Trim GC", hovered: _hoveredBtn == 2, accent: false, tokens, baseFont);
    }

    public PointerResult OnPointerEvent(PointerInput input)
    {
        if (input.Kind == PointerEventKind.Leave)
        {
            if (_hoveredBtn != -1)
            {
                _hoveredBtn = -1;
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }

            return default;
        }

        if (input.Kind == PointerEventKind.Move)
        {
            int next = Contains(_copyBtnBounds, input.X, input.Y) ? 0
                : Contains(_logBtnBounds, input.X, input.Y) ? 1
                : Contains(_trimBtnBounds, input.X, input.Y) ? 2
                : -1;
            if (next != _hoveredBtn)
            {
                _hoveredBtn = next;
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }

            return default;
        }

        if (input.Kind != PointerEventKind.Down || input.Button != 0)
        {
            return default;
        }

        if (Contains(_copyBtnBounds, input.X, input.Y))
        {
            DebugRuntimeMetrics m = _getMetrics();
            int dpiPct = (int)Math.Round(m.DpiScale * 100f);
            string summary = string.Create(
                CultureInfo.InvariantCulture,
                $"Runic System Snapshot | State: {(m.IsAnimating ? "ACTIVE" : "IDLE")} ({m.CurrentFps:0} FPS) | Working Set: {m.WorkingSetMb:0.0} MB | GC Heap: {m.GcHeapMb:0.0} MB | Monitor: {dpiPct}% @ {m.RefreshRateHz} Hz ({m.MonitorWidthPx}x{m.MonitorHeightPx}) | Process: {FormatUptime(m.Uptime)}, {m.ThreadCount} threads | Renderer: {m.RendererBackend}");
            _copyToClipboard?.Invoke(summary);
            _copiedUntilUtc = DateTimeOffset.UtcNow.AddSeconds(2);
            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        if (Contains(_logBtnBounds, input.X, input.Y))
        {
            _openLogFile?.Invoke();
            return new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false);
        }

        if (Contains(_trimBtnBounds, input.X, input.Y))
        {
            if (_trimGc is not null)
            {
                _trimGc();
            }
            else
            {
                GC.Collect(1, GCCollectionMode.Optimized);
            }

            return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
        }

        return default;
    }

    private static void DrawMetricCard(
        IRenderContext ctx,
        RectF rect,
        string label,
        string value,
        string subtitle,
        ThemeTokens tokens,
        float baseFont,
        string? valueAccentHex)
    {
        float dpi = ctx.DpiScale;
        ctx.DrawRoundedRect(rect, 10f * dpi, tokens.BorderColorHex, 0.08f);
        ctx.DrawRoundedRectStroke(rect, 10f * dpi, Math.Max(1f, dpi * 0.9f), tokens.BorderColorHex, 0.13f);

        float padX = 10f * dpi;
        float labelFont = Math.Max(9.5f, baseFont - 2.6f);
        float valueFont = Math.Max(13f, baseFont + 1.5f);
        float subFont = Math.Max(9f, baseFont - 2.8f);

        ctx.DrawText(label, rect.X + padX, rect.Y + (13f * dpi), tokens.TextSecondaryHex, 0.80f, labelFont, 500, false);
        ctx.DrawText(value, rect.X + padX, rect.Y + (30f * dpi), valueAccentHex ?? tokens.TextPrimaryHex, 1f, valueFont, 600, true);
        ctx.DrawText(subtitle, rect.X + padX, rect.Y + (45.5f * dpi), tokens.TextSecondaryHex, 0.72f, subFont, 400, true);
    }

    private static void DrawActionChip(
        IRenderContext ctx,
        RectF rect,
        string label,
        bool hovered,
        bool accent,
        ThemeTokens tokens,
        float baseFont)
    {
        float dpi = ctx.DpiScale;
        string bgHex = accent ? tokens.AccentHex : tokens.BorderColorHex;
        float bgAlpha = accent ? 0.22f : (hovered ? 0.16f : 0.09f);
        string borderHex = accent ? tokens.AccentHex : tokens.BorderColorHex;
        float borderAlpha = accent ? 0.55f : (hovered ? 0.28f : 0.14f);
        string fgHex = accent ? tokens.AccentHex : tokens.TextPrimaryHex;

        ctx.DrawRoundedRect(rect, 8f * dpi, bgHex, bgAlpha);
        ctx.DrawRoundedRectStroke(rect, 8f * dpi, Math.Max(1f, dpi * 0.85f), borderHex, borderAlpha);

        float font = Math.Max(9.5f, baseFont - 2.2f);
        float lw = ctx.MeasureTextWidth(label, font, 600, false);
        ctx.DrawText(label, rect.X + ((rect.Width - lw) * 0.5f), rect.Y + (rect.Height * 0.5f), fgHex, 0.96f, font, 600, false);
    }

    private static string FormatUptime(TimeSpan uptime)
    {
        if (uptime.TotalHours >= 1)
        {
            return string.Create(CultureInfo.InvariantCulture, $"Up {(int)uptime.TotalHours}h {uptime.Minutes:00}m");
        }

        if (uptime.TotalMinutes >= 1)
        {
            return string.Create(CultureInfo.InvariantCulture, $"Up {(int)uptime.TotalMinutes}m");
        }

        return string.Create(CultureInfo.InvariantCulture, $"Up {Math.Max(0, (int)uptime.TotalSeconds)}s");
    }

    private static bool Contains(RectF rect, float x, float y) =>
        !rect.IsEmpty && x >= rect.X && x < rect.Right && y >= rect.Y && y < rect.Bottom;
}
