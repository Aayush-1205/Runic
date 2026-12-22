using Runic.Core.Contracts;
using Runic.Core.Models;

namespace Runic.Modules.AiAgentModule;

/// <summary>
/// Pure net10.0 zero-polling AI Agent status pill driven by FileWatchAiAgentStatusService.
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

        string label = _statusService.Current.Label;
        float w = 22f + (Math.Min(16, label.Length) * 6.5f);
        return new ModuleSize(Math.Min(maxWidth, Math.Max(46f, w)), Math.Min(maxHeight, 24f));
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
            string label = s.Label.Length > 16 ? s.Label[..16] + "…" : s.Label;
            context.DrawText(label, bounds.X + (16f * dpi), midY, tokens.TextPrimaryHex, 0.94f, Math.Max(10f, tokens.BaseFontSizeDip - 1.5f), 500, false);
        }
    }

    public PointerResult OnPointerEvent(PointerInput input) =>
        input.Kind == PointerEventKind.Down && input.Button == 0
            ? new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false)
            : default;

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
    private const float PreferredWidthDip = 304f;
    private readonly IAiAgentStatusService _statusService;

    public string Id => AiAgentModule.PopoverId;

    public AiAgentPopoverContent(IAiAgentStatusService statusService)
    {
        ArgumentNullException.ThrowIfNull(statusService);
        _statusService = statusService;
    }

    public ModuleSize Measure(float maxWidthDip, float maxHeightDip, float dpiScale)
    {
        _ = dpiScale;
        return new ModuleSize(Math.Min(maxWidthDip, PreferredWidthDip), Math.Min(maxHeightDip, 128f));
    }

    public void Render(IRenderContext context, RectF contentBoundsPx)
    {
        ArgumentNullException.ThrowIfNull(context);
        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        AiAgentStatusSnapshot s = _statusService.Current;
        float font = tokens.BaseFontSizeDip;
        float y = contentBoundsPx.Y;

        context.DrawCircle(contentBoundsPx.X + (5f * dpi), y + (10f * dpi), 4.5f * dpi, AiAgentModule.StatusColor(s.Status, tokens), 1f);
        context.DrawText($"Agent · {s.Label}", contentBoundsPx.X + (16f * dpi), y + (10f * dpi), tokens.TextPrimaryHex, 1f, Math.Max(12f, font + 0.5f), 600, false);
        y += 28f * dpi;

        string detail = string.IsNullOrWhiteSpace(s.Detail) ? "Write JSON to agent-status.json to update." : s.Detail;
        context.DrawText(detail.Length > 48 ? detail[..48] + "…" : detail, contentBoundsPx.X, y + (8f * dpi), tokens.TextSecondaryHex, 0.90f, font - 1f, 400, false);
        y += 24f * dpi;

        if (!string.IsNullOrWhiteSpace(s.SourceName))
        {
            context.DrawText($"Source: {s.SourceName}", contentBoundsPx.X, y + (8f * dpi), tokens.TextSecondaryHex, 0.78f, Math.Max(9.5f, font - 2f), 500, false);
            y += 20f * dpi;
        }

        context.DrawText("Schema: { status, label, detail, source }", contentBoundsPx.X, y + (8f * dpi), tokens.TextSecondaryHex, 0.62f, Math.Max(9f, font - 2.5f), 400, true);
    }

    public PointerResult OnPointerEvent(PointerInput input) => default;
}
