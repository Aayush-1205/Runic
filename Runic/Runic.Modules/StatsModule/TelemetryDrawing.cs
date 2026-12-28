using System.Globalization;
using Runic.Core.Contracts;
using Runic.Core.Models;
using Runic.Modules.Common;

namespace Runic.Modules.StatsModule;

/// <summary>
/// Shared pure net10.0 drawing and formatting primitives for runic.cpu, runic.ram,
/// runic.gpu, runic.traffic, and the grouped runic.stats dialog.
/// </summary>
internal static class TelemetryDrawing
{
    public const string GreenHex = "#34D399";
    public const string BlueHex = "#38BDF8";
    public const string AmberHex = "#F59E0B";
    public const string PurpleHex = "#A78BFA";

    public static string FormatRateShort(float bps)
    {
        float safe = Math.Max(0f, bps);
        if (safe >= 1_073_741_824f)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{safe / 1_073_741_824f:0.0}G");
        }

        if (safe >= 1_048_576f)
        {
            float mb = safe / 1_048_576f;
            return mb >= 10f
                ? string.Create(CultureInfo.InvariantCulture, $"{mb:0}M")
                : string.Create(CultureInfo.InvariantCulture, $"{mb:0.0}M");
        }

        if (safe >= 1024f)
        {
            float kb = safe / 1024f;
            return kb >= 100f
                ? string.Create(CultureInfo.InvariantCulture, $"{kb:0}K")
                : string.Create(CultureInfo.InvariantCulture, $"{kb:0.#}K");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{safe:0}B");
    }

    public static string FormatRateBytesPerSec(float bytesPerSecond)
    {
        double safe = Math.Max(0d, bytesPerSecond);
        if (safe >= 1_073_741_824d)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{safe / 1_073_741_824d:0.00} GB/s");
        }

        if (safe >= 1_048_576d)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{safe / 1_048_576d:0.0} MB/s");
        }

        if (safe >= 1024d)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{safe / 1024d:0.0} KB/s");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{safe:0} B/s");
    }

    public static string FormatRateBits(float bytesPerSecond)
    {
        double bitsPerSecond = Math.Max(0d, bytesPerSecond) * 8d;
        if (bitsPerSecond >= 1_000_000_000d)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bitsPerSecond / 1_000_000_000d:0.00} Gbps");
        }

        if (bitsPerSecond >= 1_000_000d)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bitsPerSecond / 1_000_000d:0.0} Mbps");
        }

        if (bitsPerSecond >= 1_000d)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bitsPerSecond / 1_000d:0} Kbps");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{bitsPerSecond:0} bps");
    }

    public static string FormatBytes(ulong bytes)
    {
        const double kb = 1024d;
        const double mb = kb * 1024d;
        const double gb = mb * 1024d;
        const double tb = gb * 1024d;

        if (bytes >= tb)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bytes / tb:0.00} TB");
        }

        if (bytes >= gb)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bytes / gb:0.00} GB");
        }

        if (bytes >= mb)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bytes / mb:0.0} MB");
        }

        if (bytes >= kb)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bytes / kb:0} KB");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{bytes} B");
    }

    public static string FormatDuration(double totalSeconds)
    {
        TimeSpan span = TimeSpan.FromSeconds(Math.Max(0d, totalSeconds));
        if (span.TotalHours >= 1d)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{(int)span.TotalHours}h {span.Minutes:00}m");
        }

        if (span.TotalMinutes >= 1d)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{span.Minutes}m {span.Seconds:00}s");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{span.Seconds}s");
    }

    public static RectF DrawPinButton(
        IRenderContext context,
        float rightX,
        float topY,
        bool isPinned,
        ThemeTokens tokens)
    {
        float dpi = context.DpiScale;
        float size = 22f * dpi;
        RectF btn = new(rightX - size, topY, size, size);
        context.DrawRoundedRect(btn, 6f * dpi, isPinned ? tokens.AccentHex : tokens.BorderColorHex, isPinned ? 0.28f : 0.12f);
        context.DrawRoundedRectStroke(btn, 6f * dpi, Math.Max(1f, dpi * 0.85f), isPinned ? tokens.AccentHex : tokens.BorderColorHex, isPinned ? 0.65f : 0.20f);

        float cx = btn.X + (btn.Width * 0.5f);
        float cy = btn.Y + (btn.Height * 0.5f);
        string color = isPinned ? tokens.AccentHex : tokens.TextSecondaryHex;
        float op = isPinned ? 1f : 0.85f;
        float sw = Math.Max(1.1f, 1.2f * dpi);

        // Minimalist pushpin glyph
        context.DrawRoundedRect(new RectF(cx - (3.5f * dpi), cy - (5f * dpi), 7f * dpi, 3f * dpi), 1f * dpi, color, op);
        context.DrawLine(cx - (2.2f * dpi), cy - (2f * dpi), cx + (2.2f * dpi), cy - (2f * dpi), sw, color, op);
        context.DrawLine(cx - (4f * dpi), cy + (1.5f * dpi), cx + (4f * dpi), cy + (1.5f * dpi), sw, color, op);
        context.DrawLine(cx, cy + (1.5f * dpi), cx, cy + (5.5f * dpi), sw, color, op);
        return btn;
    }

    public static RectF DrawCloseButton(
        IRenderContext context,
        float rightX,
        float topY,
        ThemeTokens tokens)
    {
        float dpi = context.DpiScale;
        float size = 22f * dpi;
        RectF btn = new(rightX - size, topY, size, size);
        context.DrawRoundedRect(btn, 6f * dpi, tokens.BorderColorHex, 0.12f);
        context.DrawRoundedRectStroke(btn, 6f * dpi, Math.Max(1f, dpi * 0.85f), tokens.BorderColorHex, 0.20f);
        ModuleVectorIcons.DrawClose(context, btn.X + (btn.Width * 0.5f), btn.Y + (btn.Height * 0.5f), 10f * dpi, tokens.TextSecondaryHex, 0.90f);
        return btn;
    }

    public static void DrawAreaGraph(
        IRenderContext context,
        RectF bounds,
        IReadOnlyList<float> history,
        float maxValue,
        string accentHex,
        ThemeTokens tokens,
        string? emptyHint = null)
    {
        float dpi = context.DpiScale;
        context.DrawRoundedRect(bounds, 8f * dpi, tokens.BorderColorHex, 0.08f);
        context.DrawRoundedRectStroke(bounds, 8f * dpi, Math.Max(1f, dpi * 0.8f), tokens.BorderColorHex, 0.16f);

        float padX = 8f * dpi;
        float padY = 8f * dpi;
        float gx = bounds.X + padX;
        float gy = bounds.Y + padY;
        float gw = Math.Max(10f, bounds.Width - (padX * 2f));
        float gh = Math.Max(10f, bounds.Height - (padY * 2f));

        // Subtle horizontal gridlines (25%, 50%, 75%)
        for (int g = 1; g <= 3; g++)
        {
            float lineY = gy + (gh * g / 4f);
            context.DrawLine(gx, lineY, gx + gw, lineY, Math.Max(0.75f, 0.75f * dpi), tokens.BorderColorHex, 0.12f);
        }

        if (history.Count < 2)
        {
            float baseY = gy + gh;
            context.DrawLine(gx, baseY, gx + gw, baseY, Math.Max(1.2f, 1.3f * dpi), accentHex, 0.45f);
            if (!string.IsNullOrEmpty(emptyHint))
            {
                float fs = Math.Max(9.5f, tokens.BaseFontSizeDip - 2f);
                float tw = context.MeasureTextWidth(emptyHint, fs, 400, false);
                context.DrawText(emptyHint, gx + ((gw - tw) * 0.5f), gy + (gh * 0.5f), tokens.TextSecondaryHex, 0.65f, fs, 400, false);
            }

            return;
        }

        float denom = Math.Max(1f, maxValue);
        int count = history.Count;
        float stepX = gw / Math.Max(1, count - 1);

        // Build closed polygon for translucent area fill (outside any loop: single array).
        float[] fillPoints = new float[(count + 2) * 2];
        for (int i = 0; i < count; i++)
        {
            float v = Math.Clamp(history[i] / denom, 0f, 1f);
            fillPoints[i * 2] = gx + (i * stepX);
            fillPoints[(i * 2) + 1] = gy + gh - (v * gh);
        }

        fillPoints[count * 2] = gx + gw;
        fillPoints[(count * 2) + 1] = gy + gh;
        fillPoints[(count + 1) * 2] = gx;
        fillPoints[(count + 1) * 2 + 1] = gy + gh;

        context.DrawPolygon(fillPoints, accentHex, 0.18f, fill: true);

        // Crisp stroke on top
        float strokeW = Math.Max(1.5f, 1.75f * dpi);
        for (int i = 1; i < count; i++)
        {
            float x0 = fillPoints[(i - 1) * 2];
            float y0 = fillPoints[((i - 1) * 2) + 1];
            float x1 = fillPoints[i * 2];
            float y1 = fillPoints[(i * 2) + 1];
            context.DrawLine(x0, y0, x1, y1, strokeW, accentHex, 0.96f);
        }

        // Latest sample dot
        float lastX = fillPoints[(count - 1) * 2];
        float lastY = fillPoints[((count - 1) * 2) + 1];
        context.DrawCircle(lastX, lastY, 3.2f * dpi, accentHex, 1f);
    }

    public static void DrawStatCard(
        IRenderContext context,
        RectF bounds,
        string label,
        string value,
        string? valueColorHex,
        ThemeTokens tokens)
    {
        float dpi = context.DpiScale;
        context.DrawRoundedRect(bounds, 7f * dpi, tokens.BorderColorHex, 0.08f);
        context.DrawRoundedRectStroke(bounds, 7f * dpi, Math.Max(1f, dpi * 0.7f), tokens.BorderColorHex, 0.14f);

        float pad = 9f * dpi;
        float labelFont = Math.Max(9.5f, tokens.BaseFontSizeDip - 2.2f);
        float valueFont = Math.Max(12f, tokens.BaseFontSizeDip + 0.5f);

        context.DrawText(label, bounds.X + pad, bounds.Y + (13f * dpi), tokens.TextSecondaryHex, 0.78f, labelFont, 500, false);
        context.DrawText(value, bounds.X + pad, bounds.Y + (30f * dpi), valueColorHex ?? tokens.TextPrimaryHex, 0.98f, valueFont, 600, true);
    }

    public static void RenderCpuPanel(
        IRenderContext context,
        float x,
        float y,
        float w,
        ISystemStatsService statsService,
        ThemeTokens tokens)
    {
        float dpi = context.DpiScale;
        SystemStatsSnapshot s = statsService.Current;

        DrawAreaGraph(
            context,
            new RectF(x, y, w, 74f * dpi),
            statsService.CpuHistory,
            100f,
            tokens.AccentHex,
            tokens);
        y += 82f * dpi;

        float gap = 8f * dpi;
        float cw = (w - gap) * 0.5f;
        float ch = 44f * dpi;

        string freq = s.CpuFreqMhz > 0f
            ? string.Create(CultureInfo.InvariantCulture, $"{s.CpuFreqMhz:0} MHz")
            : "—";
        string maxFreq = s.CpuMaxFreqMhz > 0f
            ? string.Create(CultureInfo.InvariantCulture, $"{s.CpuMaxFreqMhz:0} MHz")
            : "—";
        string cores = s.PhysicalCores > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{s.PhysicalCores}P / {s.LogicalCores}L")
            : string.Create(CultureInfo.InvariantCulture, $"{Math.Max(1, Environment.ProcessorCount)}L");

        DrawStatCard(context, new RectF(x, y, cw, ch), "Usage", string.Create(CultureInfo.InvariantCulture, $"{s.CpuPercent:0.0}%"), tokens.AccentHex, tokens);
        DrawStatCard(context, new RectF(x + cw + gap, y, cw, ch), "Frequency", freq, null, tokens);
        y += ch + gap;
        DrawStatCard(context, new RectF(x, y, cw, ch), "Cores (P / L)", cores, null, tokens);
        DrawStatCard(context, new RectF(x + cw + gap, y, cw, ch), "Max frequency", maxFreq, null, tokens);
    }

    public static void RenderRamPanel(
        IRenderContext context,
        float x,
        float y,
        float w,
        ISystemStatsService statsService,
        ThemeTokens tokens)
    {
        float dpi = context.DpiScale;
        SystemStatsSnapshot s = statsService.Current;

        DrawAreaGraph(
            context,
            new RectF(x, y, w, 66f * dpi),
            statsService.RamHistory,
            100f,
            GreenHex,
            tokens);
        y += 74f * dpi;

        float gap = 8f * dpi;
        float cw = (w - gap) * 0.5f;
        float ch = 42f * dpi;

        string inUse = string.Create(CultureInfo.InvariantCulture, $"{s.RamUsedGb:0.0} GB");
        string allMem = s.RamTotalGb > 0f ? string.Create(CultureInfo.InvariantCulture, $"{s.RamTotalGb:0.0} GB") : "—";
        string cached = s.RamCachedGb > 0f ? string.Create(CultureInfo.InvariantCulture, $"{s.RamCachedGb:0.0} GB") : "—";
        string avail = s.RamAvailableGb > 0f ? string.Create(CultureInfo.InvariantCulture, $"{s.RamAvailableGb:0.0} GB") : "—";
        string swap = s.SwapTotalGb > 0f
            ? string.Create(CultureInfo.InvariantCulture, $"{s.SwapUsedGb:0.0} / {s.SwapTotalGb:0.0} GB")
            : "—";

        DrawStatCard(context, new RectF(x, y, cw, ch), "In use", inUse, GreenHex, tokens);
        DrawStatCard(context, new RectF(x + cw + gap, y, cw, ch), "All memory", allMem, null, tokens);
        y += ch + gap;
        DrawStatCard(context, new RectF(x, y, cw, ch), "Cached", cached, null, tokens);
        DrawStatCard(context, new RectF(x + cw + gap, y, cw, ch), "Available", avail, null, tokens);
        y += ch + gap;
        DrawStatCard(context, new RectF(x, y, cw, ch), "Commit", swap, null, tokens);
        DrawStatCard(context, new RectF(x + cw + gap, y, cw, ch), "Utilization", string.Create(CultureInfo.InvariantCulture, $"{s.RamPercent:0}%"), GreenHex, tokens);
    }

    public static void RenderGpuPanel(
        IRenderContext context,
        float x,
        float y,
        float w,
        ISystemStatsService statsService,
        ThemeTokens tokens)
    {
        float dpi = context.DpiScale;
        SystemStatsSnapshot s = statsService.Current;
        bool hasLiveGpu = s.GpuPercent.HasValue;

        string gpuAccent = string.Equals(tokens.ThemePresetId, "stone-core", StringComparison.OrdinalIgnoreCase)
            ? AmberHex
            : PurpleHex;

        DrawAreaGraph(
            context,
            new RectF(x, y, w, 74f * dpi),
            hasLiveGpu ? statsService.GpuHistory : [],
            100f,
            gpuAccent,
            tokens,
            emptyHint: hasLiveGpu ? null : "No dedicated GPU utilization counter available");
        y += 82f * dpi;

        float gap = 8f * dpi;
        float cw = (w - gap) * 0.5f;
        float ch = 44f * dpi;

        string usageText = s.GpuPercent.HasValue
            ? string.Create(CultureInfo.InvariantCulture, $"{s.GpuPercent.Value:0.0}%")
            : "Unavailable";

        string vramText = s.GpuVramTotalGb.HasValue
            ? (s.GpuVramUsedGb.HasValue
                ? string.Create(CultureInfo.InvariantCulture, $"{s.GpuVramUsedGb.Value:0.0} / {s.GpuVramTotalGb.Value:0.0} GB")
                : string.Create(CultureInfo.InvariantCulture, $"{s.GpuVramTotalGb.Value:0.0} GB total"))
            : "N/A";

        string sharedText = s.GpuSharedTotalGb.HasValue
            ? (s.GpuSharedUsedGb.HasValue
                ? string.Create(CultureInfo.InvariantCulture, $"{s.GpuSharedUsedGb.Value:0.0} / {s.GpuSharedTotalGb.Value:0.0} GB")
                : string.Create(CultureInfo.InvariantCulture, $"{s.GpuSharedTotalGb.Value:0.0} GB max"))
            : "N/A";

        DrawStatCard(context, new RectF(x, y, cw, ch), "Usage", usageText, hasLiveGpu ? gpuAccent : tokens.TextSecondaryHex, tokens);
        DrawStatCard(context, new RectF(x + cw + gap, y, cw, ch), "Dedicated Memory", vramText, null, tokens);
        y += ch + gap;
        DrawStatCard(context, new RectF(x, y, w, ch), "Shared Memory", sharedText, null, tokens);
    }

    public static void RenderTrafficPanel(
        IRenderContext context,
        float x,
        float y,
        float w,
        ISystemStatsService statsService,
        ThemeTokens tokens)
    {
        float dpi = context.DpiScale;
        SystemStatsSnapshot s = statsService.Current;
        float gap = 8f * dpi;
        float cw = (w - gap) * 0.5f;

        // Hero Download & Upload readouts (consistent bytes/sec primary + bits/sec secondary)
        RectF downCard = new(x, y, cw, 60f * dpi);
        RectF upCard = new(x + cw + gap, y, cw, 60f * dpi);
        context.DrawRoundedRect(downCard, 8f * dpi, GreenHex, 0.10f);
        context.DrawRoundedRectStroke(downCard, 8f * dpi, Math.Max(1f, dpi * 0.8f), GreenHex, 0.25f);
        context.DrawRoundedRect(upCard, 8f * dpi, BlueHex, 0.10f);
        context.DrawRoundedRectStroke(upCard, 8f * dpi, Math.Max(1f, dpi * 0.8f), BlueHex, 0.25f);

        float lblFs = Math.Max(9.5f, tokens.BaseFontSizeDip - 2f);
        float heroFs = Math.Max(14f, tokens.BaseFontSizeDip + 2.5f);
        float subFs = Math.Max(8.5f, tokens.BaseFontSizeDip - 3f);
        context.DrawText("↓ Download", downCard.X + (10f * dpi), downCard.Y + (14f * dpi), GreenHex, 0.90f, lblFs, 600, false);
        context.DrawText(FormatRateBytesPerSec(s.NetDownBps), downCard.X + (10f * dpi), downCard.Y + (33f * dpi), GreenHex, 1f, heroFs, 700, true);
        context.DrawText(FormatRateBits(s.NetDownBps), downCard.X + (10f * dpi), downCard.Y + (49f * dpi), tokens.TextSecondaryHex, 0.72f, subFs, 500, true);
        context.DrawText("↑ Upload", upCard.X + (10f * dpi), upCard.Y + (14f * dpi), BlueHex, 0.90f, lblFs, 600, false);
        context.DrawText(FormatRateBytesPerSec(s.NetUpBps), upCard.X + (10f * dpi), upCard.Y + (33f * dpi), BlueHex, 1f, heroFs, 700, true);
        context.DrawText(FormatRateBits(s.NetUpBps), upCard.X + (10f * dpi), upCard.Y + (49f * dpi), tokens.TextSecondaryHex, 0.72f, subFs, 500, true);
        y += 68f * dpi;

        // 3 Summary sections
        DrawTrafficSection(
            context,
            new RectF(x, y, w, 40f * dpi),
            "Session Total",
            $"↑ {FormatBytes(s.SessionTxBytes)}   ↓ {FormatBytes(s.SessionRxBytes)}",
            FormatDuration(s.SessionDurationSeconds),
            tokens);
        y += 45f * dpi;

        DrawTrafficSection(
            context,
            new RectF(x, y, w, 40f * dpi),
            "Today's Total",
            $"↑ {FormatBytes(s.TodayTxBytes)}   ↓ {FormatBytes(s.TodayRxBytes)}",
            null,
            tokens);
        y += 45f * dpi;

        DrawTrafficSection(
            context,
            new RectF(x, y, w, 40f * dpi),
            "All-Time Total",
            $"↑ {FormatBytes(s.AllTimeTxBytes)}   ↓ {FormatBytes(s.AllTimeRxBytes)}",
            null,
            tokens);
        y += 47f * dpi;

        // Footer: active interface + connectivity status
        RectF footer = new(x, y, w, 24f * dpi);
        string statusHex = s.IsInternetConnected ? GreenHex : tokens.TextSecondaryHex;
        context.DrawRoundedRect(footer, 6f * dpi, statusHex, s.IsInternetConnected ? 0.12f : 0.08f);
        context.DrawCircle(footer.X + (10f * dpi), footer.Y + (12f * dpi), 3.4f * dpi, statusHex, 1f);
        string statusLabel = s.IsInternetConnected ? "Internet Connected" : "Offline";
        context.DrawText(statusLabel, footer.X + (19f * dpi), footer.Y + (12f * dpi), statusHex, 0.96f, lblFs, 600, false);

        string iface = string.IsNullOrWhiteSpace(s.NetworkInterfaceName) ? "Auto" : s.NetworkInterfaceName;
        if (iface.Length > 20)
        {
            iface = iface[..17] + "...";
        }

        float iw = context.MeasureTextWidth(iface, lblFs, 500, false);
        context.DrawText(iface, footer.Right - (9f * dpi) - iw, footer.Y + (12f * dpi), tokens.TextSecondaryHex, 0.80f, lblFs, 500, false);
    }

    private static void DrawTrafficSection(
        IRenderContext context,
        RectF bounds,
        string title,
        string metricsText,
        string? trailingText,
        ThemeTokens tokens)
    {
        float dpi = context.DpiScale;
        context.DrawRoundedRect(bounds, 7f * dpi, tokens.BorderColorHex, 0.07f);
        float lblFs = Math.Max(9.5f, tokens.BaseFontSizeDip - 2.2f);
        float valFs = Math.Max(11f, tokens.BaseFontSizeDip - 0.5f);

        context.DrawText(title, bounds.X + (10f * dpi), bounds.Y + (13f * dpi), tokens.TextSecondaryHex, 0.78f, lblFs, 500, false);
        if (!string.IsNullOrEmpty(trailingText))
        {
            float tw = context.MeasureTextWidth(trailingText, lblFs, 500, true);
            context.DrawText(trailingText, bounds.Right - (10f * dpi) - tw, bounds.Y + (13f * dpi), tokens.TextSecondaryHex, 0.76f, lblFs, 500, true);
        }

        context.DrawText(metricsText, bounds.X + (10f * dpi), bounds.Y + (29f * dpi), tokens.TextPrimaryHex, 0.95f, valFs, 600, true);
    }

    public static bool Contains(RectF r, float x, float y) =>
        !r.IsEmpty && x >= r.X && x < r.Right && y >= r.Y && y < r.Bottom;
}
