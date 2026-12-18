using Runic.Core.Models;

namespace Runic.Core.Contracts;

/// <summary>
/// Opaque drawing context passed to <see cref="IRunicModule"/> implementations
/// without leaking SkiaSharp types into <c>Runic.Core</c>.
/// </summary>
public interface IRenderContext
{
    float DpiScale { get; }
    ThemeTokens Tokens { get; }
    void DrawRoundedRect(RectF bounds, float radius, string colorHex, float opacity);
    void DrawText(string text, float x, float y, string colorHex, float opacity, float fontSizeDip, int fontWeight, bool tabularNumerals);
}

/// <summary>
/// Host services provided to a module during initialization.
/// </summary>
public interface IModuleContext
{
    string MonitorDeviceName { get; }
    IThemeProvider Theme { get; }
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
