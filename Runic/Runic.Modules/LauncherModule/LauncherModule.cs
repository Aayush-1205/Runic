using Runic.Core.Contracts;
using Runic.Core.Models;

namespace Runic.Modules.LauncherModule;

/// <summary>
/// Pure net10.0 app/folder/URL shortcut launcher Rune with switchable presets rendered as a sleek grid.
/// </summary>
public sealed class LauncherModule : IRunicModule, IPopoverModule
{
    public const string ModuleId = "runic.launcher";
    public const string PopoverId = "runic.launcher.popover";

    private readonly IAppLauncherService _launcher;
    public string Id => ModuleId;
    public LayoutZone Zone => LayoutZone.Left;
    public int Order => 1;
    public string PopoverOwnerId => PopoverId;

    public LauncherModule(IAppLauncherService launcher)
    {
        ArgumentNullException.ThrowIfNull(launcher);
        _launcher = launcher;
    }

    public IPopoverContent CreatePopoverContent() => new LauncherPopoverContent(_launcher);

    public void Initialize(IModuleContext context) { }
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
        float s = 4.6f * dpi;
        float g = 2.2f * dpi;
        context.DrawRoundedRect(new RectF(cx - s - (g * 0.5f), cy - s - (g * 0.5f), s, s), 1.3f * dpi, tokens.TextPrimaryHex, 0.92f);
        context.DrawRoundedRect(new RectF(cx + (g * 0.5f), cy - s - (g * 0.5f), s, s), 1.3f * dpi, tokens.AccentHex, 0.92f);
        context.DrawRoundedRect(new RectF(cx - s - (g * 0.5f), cy + (g * 0.5f), s, s), 1.3f * dpi, tokens.TextPrimaryHex, 0.72f);
        context.DrawRoundedRect(new RectF(cx + (g * 0.5f), cy + (g * 0.5f), s, s), 1.3f * dpi, tokens.TextPrimaryHex, 0.92f);
    }

    public PointerResult OnPointerEvent(PointerInput input) =>
        input.Kind == PointerEventKind.Down && input.Button == 0
            ? new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false)
            : default;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

public sealed class LauncherPopoverContent : IPopoverContent
{
    private const float PreferredWidthDip = 304f;
    private readonly IAppLauncherService _launcher;
    private readonly List<(RectF Bounds, string PresetId)> _tabs = [];
    private readonly List<(RectF Bounds, LauncherEntry Entry)> _tiles = [];

    public string Id => LauncherModule.PopoverId;

    public LauncherPopoverContent(IAppLauncherService launcher)
    {
        ArgumentNullException.ThrowIfNull(launcher);
        _launcher = launcher;
    }

    public ModuleSize Measure(float maxWidthDip, float maxHeightDip, float dpiScale)
    {
        _ = dpiScale;
        LauncherPreset? active = FindActivePreset();
        int count = active?.Entries.Count ?? 0;
        int rows = Math.Max(1, (int)Math.Ceiling(count / 2d));
        float h = 58f + (rows * 38f);
        return new ModuleSize(Math.Min(maxWidthDip, PreferredWidthDip), Math.Min(maxHeightDip, h));
    }

    public void Render(IRenderContext context, RectF contentBoundsPx)
    {
        ArgumentNullException.ThrowIfNull(context);
        _tabs.Clear();
        _tiles.Clear();
        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float font = tokens.BaseFontSizeDip;
        float y = contentBoundsPx.Y;

        context.DrawText("Launcher", contentBoundsPx.X, y + (10f * dpi), tokens.TextPrimaryHex, 1f, Math.Max(12f, font + 0.5f), 600, false);
        y += 26f * dpi;

        IReadOnlyList<LauncherPreset> presets = _launcher.Presets;
        float tx = contentBoundsPx.X;
        for (int i = 0; i < presets.Count && i < 4; i++)
        {
            LauncherPreset p = presets[i];
            bool active = string.Equals(p.Id, _launcher.ActivePresetId, StringComparison.OrdinalIgnoreCase);
            float tw = Math.Max(52f * dpi, context.MeasureTextWidth(p.Name, font - 1.5f, active ? 600 : 500, false) + (16f * dpi));
            RectF tr = new(tx, y, tw, 22f * dpi);
            _tabs.Add((tr, p.Id));
            context.DrawRoundedRect(tr, 5f * dpi, active ? tokens.AccentHex : tokens.BorderColorHex, active ? 0.25f : 0.10f);
            float lw = context.MeasureTextWidth(p.Name, font - 1.5f, active ? 600 : 500, false);
            context.DrawText(p.Name, tr.X + ((tw - lw) * 0.5f), tr.Y + (11f * dpi), active ? tokens.AccentHex : tokens.TextSecondaryHex, 0.96f, font - 1.5f, active ? 600 : 500, false);
            tx += tw + (6f * dpi);
        }

        y += 30f * dpi;
        LauncherPreset? current = FindActivePreset();
        if (current is null || current.Entries.Count == 0)
        {
            context.DrawText("No shortcuts in this preset.", contentBoundsPx.X, y + (14f * dpi), tokens.TextSecondaryHex, 0.72f, font - 1f, 400, false);
            return;
        }

        float gap = 8f * dpi;
        float tileW = (contentBoundsPx.Width - gap) * 0.5f;
        float tileH = 32f * dpi;
        for (int i = 0; i < current.Entries.Count; i++)
        {
            int col = i % 2;
            int row = i / 2;
            LauncherEntry entry = current.Entries[i];
            RectF tile = new(contentBoundsPx.X + (col * (tileW + gap)), y + (row * (tileH + (6f * dpi))), tileW, tileH);
            _tiles.Add((tile, entry));
            context.DrawRoundedRect(tile, 7f * dpi, tokens.BorderColorHex, 0.12f);
            context.DrawText(entry.Label, tile.X + (10f * dpi), tile.Y + (16f * dpi), tokens.TextPrimaryHex, 0.96f, font - 1f, 500, false);
            float kw = context.MeasureTextWidth(entry.Kind, 8.5f, 600, false);
            context.DrawText(entry.Kind, tile.Right - kw - (8f * dpi), tile.Y + (16f * dpi), tokens.TextSecondaryHex, 0.65f, 8.5f, 600, false);
        }
    }

    public PointerResult OnPointerEvent(PointerInput input)
    {
        if (input.Kind != PointerEventKind.Down || input.Button != 0)
        {
            return default;
        }

        for (int i = 0; i < _tabs.Count; i++)
        {
            if (Contains(_tabs[i].Bounds, input.X, input.Y))
            {
                _launcher.SelectPreset(_tabs[i].PresetId);
                return new PointerResult(Handled: true, RequestRepaint: true, RequestFocus: false);
            }
        }

        for (int i = 0; i < _tiles.Count; i++)
        {
            if (Contains(_tiles[i].Bounds, input.X, input.Y))
            {
                _ = _launcher.Launch(_tiles[i].Entry, out _);
                return new PointerResult(Handled: true, RequestRepaint: false, RequestFocus: false);
            }
        }

        return default;
    }

    private LauncherPreset? FindActivePreset()
    {
        IReadOnlyList<LauncherPreset> presets = _launcher.Presets;
        for (int i = 0; i < presets.Count; i++)
        {
            if (string.Equals(presets[i].Id, _launcher.ActivePresetId, StringComparison.OrdinalIgnoreCase))
            {
                return presets[i];
            }
        }

        return presets.Count > 0 ? presets[0] : null;
    }

    private static bool Contains(RectF r, float x, float y) =>
        !r.IsEmpty && x >= r.X && x < r.Right && y >= r.Y && y < r.Bottom;
}
