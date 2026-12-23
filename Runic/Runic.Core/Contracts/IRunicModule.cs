using Runic.Core.Models;

namespace Runic.Core.Contracts;

/// <summary>
/// Opaque drawing context passed to <see cref="IRunicModule"/> implementations
/// without leaking SkiaSharp types into <c>Runic.Core</c> or <c>Runic.Modules</c>.
/// </summary>
public interface IRenderContext
{
    float DpiScale { get; }
    ThemeTokens Tokens { get; }
    void DrawRoundedRect(RectF bounds, float radius, string colorHex, float opacity);
    void DrawRoundedRectStroke(RectF bounds, float radius, float strokeWidthPx, string colorHex, float opacity);
    void DrawCircle(float centerX, float centerY, float radius, string colorHex, float opacity);
    void DrawLine(float x1, float y1, float x2, float y2, float strokeWidthPx, string colorHex, float opacity);
    void DrawPolygon(ReadOnlySpan<float> xyPoints, string colorHex, float opacity, bool fill = true, float strokeWidthPx = 1f);
    void DrawImageRounded(string cacheKey, byte[] imageBytes, RectF bounds, float radius, float opacity);
    void DrawImageFitRounded(string cacheKey, byte[] imageBytes, RectF bounds, float radius, float opacity) =>
        DrawImageRounded(cacheKey, imageBytes, bounds, radius, opacity);
    float MeasureTextWidth(string text, float fontSizeDip, int fontWeight, bool tabularNumerals);
    void DrawText(string text, float x, float centerY, string colorHex, float opacity, float fontSizeDip, int fontWeight, bool tabularNumerals);
}

/// <summary>
/// Optional interface implemented by modules that expose a clickable popover panel.
/// </summary>
public interface IPopoverModule
{
    string PopoverOwnerId { get; }
    IPopoverContent CreatePopoverContent();
}

/// <summary>
/// Host services provided to a module during initialization.
/// </summary>
public interface IModuleContext
{
    string MonitorDeviceName { get; }
    IThemeProvider Theme { get; }
    IReadOnlyDictionary<string, string> Settings { get; }
    float CurrentFps { get; }
    long WorkingSetBytes { get; }

    void RequestInvalidate();
    IDisposable RequestAnimationLease(string reason);
    IDisposable EnqueueAlert(AlertItem alert);
}

/// <summary>
/// Pure widget plugin contract for Runic topbar modules.
/// </summary>
public interface IRunicModule : IAsyncDisposable
{
    string Id { get; }
    LayoutZone Zone { get; }
    int Order { get; }

    void Initialize(IModuleContext context);
    void OnSuspended();
    void OnResumed();
    ModuleSize Measure(float maxWidth, float maxHeight, float dpiScale);
    void Render(IRenderContext context, RectF bounds);
    PointerResult OnPointerEvent(PointerInput input);
}
