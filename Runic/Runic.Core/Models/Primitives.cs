namespace Runic.Core.Models;

public readonly record struct RectI(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public bool IsEmpty => Width <= 0 || Height <= 0;

    public static readonly RectI Empty = new(0, 0, 0, 0);

    public bool Contains(int px, int py) =>
        px >= X && px < Right && py >= Y && py < Bottom;

    public RectI Union(RectI other)
    {
        if (IsEmpty)
        {
            return other;
        }

        if (other.IsEmpty)
        {
            return this;
        }

        int left = Math.Min(X, other.X);
        int top = Math.Min(Y, other.Y);
        int right = Math.Max(Right, other.Right);
        int bottom = Math.Max(Bottom, other.Bottom);
        return new RectI(left, top, right - left, bottom - top);
    }

    public RectI Intersect(RectI other)
    {
        if (IsEmpty || other.IsEmpty)
        {
            return Empty;
        }

        int left = Math.Max(X, other.X);
        int top = Math.Max(Y, other.Y);
        int right = Math.Min(Right, other.Right);
        int bottom = Math.Min(Bottom, other.Bottom);
        return right <= left || bottom <= top ? Empty : new RectI(left, top, right - left, bottom - top);
    }
}

public readonly record struct RectF(float X, float Y, float Width, float Height)
{
    public float Right => X + Width;
    public float Bottom => Y + Height;
    public bool IsEmpty => Width <= 0f || Height <= 0f;

    public static readonly RectF Empty = new(0f, 0f, 0f, 0f);
}

public readonly record struct ModuleSize(float Width, float Height)
{
    public static readonly ModuleSize Zero = new(0f, 0f);
}

public enum LayoutZone
{
    Left = 0,
    Center = 1,
    Right = 2,
}

public enum BarAnchorMode
{
    FloatingPill = 0,
    DockedAppBar = 1,
}

public enum BarShapeMode
{
    FloatingPill = 0,
    TopNotch = 1,
    DockedBar = 2,
    SegmentedIslands = 3,
}

public enum MonitorTargetMode
{
    Primary = 0,
    AllMonitors = 1,
    ActiveCursor = 2,
}

public enum BackdropMode
{
    None = 0,
    FrostedNoise = 1,
    DwmAcrylic = 2,
    DwmMica = 3,
    LayeredTint = 4,
}

public enum RenderBackendMode
{
    SoftwareLayered = 0,
    D3DFallback = 1,
}

public sealed record MonitorSnapshot(
    nint Handle,
    string DeviceName,
    bool IsPrimary,
    RectI MonitorBounds,
    RectI WorkAreaBounds,
    float DpiScale,
    int RefreshRateHz);

public enum PointerEventKind
{
    Enter = 0,
    Move = 1,
    Leave = 2,
    Down = 3,
    Up = 4,
    Wheel = 5,
}

public readonly record struct PointerInput(
    PointerEventKind Kind,
    float X,
    float Y,
    int Button,
    float WheelDelta,
    bool IsShiftDown,
    bool IsCtrlDown,
    bool IsAltDown);

public readonly record struct PointerResult(
    bool Handled,
    bool RequestRepaint,
    bool RequestFocus);

public sealed record OverlaySystemEvent(
    OverlaySystemEventKind Kind,
    nint WindowHandle,
    string? Detail = null);

public enum OverlaySystemEventKind
{
    DisplayChanged = 0,
    DpiChanged = 1,
    WorkAreaChanged = 2,
    SessionLocked = 3,
    SessionUnlocked = 4,
    PowerSuspended = 5,
    PowerResumed = 6,
    TaskbarRecreated = 7,
    FullscreenChanged = 8,
}

public sealed record GradientStop(float Offset, string ColorHex);

public sealed record GradientSpec(
    bool Enabled,
    float AngleDegrees,
    IReadOnlyList<GradientStop> Stops)
{
    public static readonly GradientSpec Disabled = new(false, 90f, []);
}

public sealed record PillGroup(
    string Id,
    string Label,
    IReadOnlyList<string> ModuleIds,
    bool UseSubPills = false,
    string? SubPillTintHex = null);

public sealed record LayoutPreset(
    string Id,
    string Name,
    BarShapeMode ShapeMode,
    IReadOnlyList<string> Left,
    IReadOnlyList<string> Center,
    IReadOnlyList<string> Right,
    IReadOnlyList<PillGroup>? LeftGroups = null,
    IReadOnlyList<PillGroup>? CenterGroups = null,
    IReadOnlyList<PillGroup>? RightGroups = null,
    bool IsBuiltIn = false);

public sealed record ThemeTokens(
    string SurfaceTintHex,
    float SurfaceOpacity,
    string BorderColorHex,
    float BorderOpacity,
    float BorderWidthDip,
    float PillCornerRadiusDip,
    string TextPrimaryHex,
    string TextSecondaryHex,
    string AccentHex,
    string AlertWarningHex,
    string AlertCriticalHex,
    float BlurSigma,
    string FontFamily,
    float BaseFontSizeDip,
    int FontWeight,
    bool UseTabularNumerals,
    bool IsDarkMode,
    bool IsHighContrast,
    string ThemePresetId = "dark",
    BackdropMode BackdropMode = BackdropMode.FrostedNoise,
    GradientSpec? SurfaceGradient = null,
    GradientSpec? SubPillGradient = null,
    bool SpecularSheenEnabled = true,
    float ShadowOpacity = 0.24f,
    string SubPillTintHex = "#FFFFFF",
    float SubPillOpacity = 0.08f,
    float SubPillRadiusDip = 10f,
    string? CustomFontPath = null);
