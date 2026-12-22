using System.Globalization;
using Runic.Core.Contracts;
using Runic.Core.Models;

namespace Runic.Modules.StatsModule;

/// <summary>
/// Pure net10.0 live hardware telemetry Rune (CPU, RAM, Disk, Net ↓/↑, optional GPU/Temps).
/// Displays compact sparkline graphs in its popover.
/// </summary>
public sealed class StatsModule : IRunicModule, IPopoverModule
{
    public const string ModuleId = "runic.stats";
    public const string PopoverId = "runic.stats.popover";

    private readonly ISystemStatsService _statsService;
    private IModuleContext? _context;
    private bool _showRam = true;
    private bool _showDisk;
    private bool _showNetwork = true;
    private bool _showGpu;
    private bool _showTemps;
    private bool _suspended;

    public string Id => ModuleId;
    public LayoutZone Zone => LayoutZone.Left;
    public int Order => 10;
    public string PopoverOwnerId => PopoverId;

    public StatsModule(ISystemStatsService statsService)
    {
        ArgumentNullException.ThrowIfNull(statsService);
        _statsService = statsService;
    }

    public IPopoverContent CreatePopoverContent() => new StatsPopoverContent(_statsService);

    public void Initialize(IModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        _showRam = ParseBool(context.Settings, "showRam", true);
        _showDisk = ParseBool(context.Settings, "showDisk", false);
        _showNetwork = ParseBool(context.Settings, "showNetwork", true);
        _showGpu = ParseBool(context.Settings, "showGpu", false);
        _showTemps = ParseBool(context.Settings, "showTemps", false);
        _statsService.Changed += OnStatsChanged;
        _statsService.SetSuspended(false);
    }

    public void OnSuspended()
    {
        _suspended = true;
        _statsService.SetSuspended(true);
    }

    public void OnResumed()
    {
        _suspended = false;
        _statsService.SetSuspended(false);
        _context?.RequestInvalidate();
    }

    public ModuleSize Measure(float maxWidth, float maxHeight, float dpiScale)
    {
        _ = dpiScale;
        string text = FormatBarText(_statsService.Current);
        float estWidth = (text.Length * 6.4f) + 10f;
        return new ModuleSize(Math.Min(maxWidth, Math.Max(54f, estWidth)), Math.Min(maxHeight, 24f));
    }

    public void Render(IRenderContext context, RectF bounds)
    {
        ArgumentNullException.ThrowIfNull(context);
        ThemeTokens tokens = context.Tokens;
        string text = FormatBarText(_statsService.Current);
        float font = Math.Max(10f, tokens.BaseFontSizeDip - 1.5f);
        context.DrawText(text, bounds.X + (2f * context.DpiScale), bounds.Y + (bounds.Height * 0.5f), tokens.TextPrimaryHex, 0.94f, font, tokens.FontWeight, tabularNumerals: true);
    }

    public PointerResult OnPointerEvent(PointerInput input) =>
        input.Kind == PointerEventKind.Down && input.Button == 0
            ? new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false)
            : default;

    private string FormatBarText(SystemStatsSnapshot s)
    {
        List<string> parts =
        [
            string.Create(CultureInfo.InvariantCulture, $"CPU {s.CpuPercent:0}%"),
        ];

        if (_showGpu)
        {
            parts.Add(s.GpuPercent.HasValue
                ? string.Create(CultureInfo.InvariantCulture, $"GPU {s.GpuPercent.Value:0}%")
                : "GPU —");
        }

        if (_showRam)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"RAM {s.RamPercent:0}%"));
        }

        if (_showDisk)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"DSK {s.DiskUsedPercent:0}%"));
        }

        if (_showNetwork)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"↓{FormatRate(s.NetDownBps)} ↑{FormatRate(s.NetUpBps)}"));
        }

        if (_showTemps && s.CpuTempCelsius.HasValue)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{s.CpuTempCelsius.Value:0}°C"));
        }

        return string.Join("  ", parts);
    }

    internal static string FormatRate(float bps)
    {
        if (bps >= 1_048_576f)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bps / 1_048_576f:0.#}M");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{bps / 1024f:0}K");
    }

    private void OnStatsChanged(object? sender, SystemStatsSnapshot snapshot)
    {
        if (!_suspended)
        {
            _context?.RequestInvalidate();
        }
    }

    private static bool ParseBool(IReadOnlyDictionary<string, string> settings, string key, bool fallback) =>
        settings.TryGetValue(key, out string? raw) && bool.TryParse(raw, out bool value) ? value : fallback;

    public ValueTask DisposeAsync()
    {
        _statsService.Changed -= OnStatsChanged;
        _statsService.SetSuspended(true);
        return ValueTask.CompletedTask;
    }
}

public sealed class StatsPopoverContent : IPopoverContent
{
    private const float PreferredWidthDip = 304f;
    private readonly ISystemStatsService _statsService;

    public string Id => StatsModule.PopoverId;

    public StatsPopoverContent(ISystemStatsService statsService)
    {
        ArgumentNullException.ThrowIfNull(statsService);
        _statsService = statsService;
    }

    public void OnOpened() => _statsService.SampleNow();

    public ModuleSize Measure(float maxWidthDip, float maxHeightDip, float dpiScale)
    {
        _ = dpiScale;
        return new ModuleSize(Math.Min(maxWidthDip, PreferredWidthDip), Math.Min(maxHeightDip, 248f));
    }

    public void Render(IRenderContext context, RectF contentBoundsPx)
    {
        ArgumentNullException.ThrowIfNull(context);
        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        SystemStatsSnapshot s = _statsService.Current;
        float y = contentBoundsPx.Y;
        float w = contentBoundsPx.Width;
        float font = tokens.BaseFontSizeDip;

        context.DrawText("System Telemetry", contentBoundsPx.X, y + (10f * dpi), tokens.TextPrimaryHex, 1f, Math.Max(12f, font + 0.5f), 600, false);
        y += 26f * dpi;

        DrawSparkCard(context, contentBoundsPx.X, y, w, 46f * dpi, "CPU", string.Create(CultureInfo.InvariantCulture, $"{s.CpuPercent:0.0}%"), _statsService.CpuHistory, 100f, tokens.AccentHex, tokens);
        y += 54f * dpi;

        string ramLabel = string.Create(CultureInfo.InvariantCulture, $"{s.RamPercent:0}%  ({s.RamUsedGb:0.0}/{s.RamTotalGb:0.0} GB)");
        DrawSparkCard(context, contentBoundsPx.X, y, w, 46f * dpi, "Memory", ramLabel, _statsService.RamHistory, 100f, "#34D399", tokens);
        y += 54f * dpi;

        string netLabel = string.Create(CultureInfo.InvariantCulture, $"↓{StatsModule.FormatRate(s.NetDownBps)}/s  ↑{StatsModule.FormatRate(s.NetUpBps)}/s");
        IReadOnlyList<float> downHist = _statsService.NetDownHistory;
        float maxNet = 1024f;
        for (int i = 0; i < downHist.Count; i++)
        {
            if (downHist[i] > maxNet) maxNet = downHist[i];
        }

        DrawSparkCard(context, contentBoundsPx.X, y, w, 46f * dpi, "Network", netLabel, downHist, maxNet, "#38BDF8", tokens);
        y += 54f * dpi;

        string diskText = string.Create(CultureInfo.InvariantCulture, $"System Disk: {s.DiskUsedPercent:0}% used · {s.DiskFreeGb:0.0} GB free");
        context.DrawText(diskText, contentBoundsPx.X, y + (10f * dpi), tokens.TextSecondaryHex, 0.90f, Math.Max(10f, font - 1.5f), 500, true);
        y += 18f * dpi;

        string gpuText = s.GpuPercent.HasValue
            ? string.Create(CultureInfo.InvariantCulture, $"GPU: {s.GpuPercent.Value:0}%  {(s.GpuTempCelsius.HasValue ? $"{s.GpuTempCelsius.Value:0}°C" : string.Empty)}")
            : "GPU / Temps: ManagedStub (plug IHardwareSensorProvider)";
        context.DrawText(gpuText, contentBoundsPx.X, y + (10f * dpi), tokens.TextSecondaryHex, 0.72f, Math.Max(9.5f, font - 2f), 400, true);
    }

    public PointerResult OnPointerEvent(PointerInput input) => default;

    private static void DrawSparkCard(
        IRenderContext context,
        float x,
        float y,
        float w,
        float h,
        string label,
        string valueText,
        IReadOnlyList<float> history,
        float maxValue,
        string accentHex,
        ThemeTokens tokens)
    {
        float dpi = context.DpiScale;
        RectF card = new(x, y, w, h);
        context.DrawRoundedRect(card, 7f * dpi, tokens.BorderColorHex, 0.08f);

        float pad = 8f * dpi;
        float topY = y + (11f * dpi);
        float font = Math.Max(10f, tokens.BaseFontSizeDip - 1.5f);
        context.DrawText(label, x + pad, topY, tokens.TextSecondaryHex, 0.90f, font, 500, false);
        float vw = context.MeasureTextWidth(valueText, font, 600, true);
        context.DrawText(valueText, x + w - pad - vw, topY, tokens.TextPrimaryHex, 0.96f, font, 600, true);

        float gx = x + pad;
        float gy = y + (22f * dpi);
        float gw = w - (pad * 2f);
        float gh = h - (28f * dpi);

        if (history.Count < 2)
        {
            context.DrawLine(gx, gy + gh, gx + gw, gy + gh, Math.Max(1f, dpi), accentHex, 0.35f);
            return;
        }

        float denom = Math.Max(1f, maxValue);
        float stepX = gw / Math.Max(1, history.Count - 1);
        for (int i = 1; i < history.Count; i++)
        {
            float v0 = Math.Clamp(history[i - 1] / denom, 0f, 1f);
            float v1 = Math.Clamp(history[i] / denom, 0f, 1f);
            float x0 = gx + ((i - 1) * stepX);
            float y0 = gy + gh - (v0 * gh);
            float x1 = gx + (i * stepX);
            float y1 = gy + gh - (v1 * gh);
            context.DrawLine(x0, y0, x1, y1, Math.Max(1.3f, 1.4f * dpi), accentHex, 0.92f);
        }
    }
}
