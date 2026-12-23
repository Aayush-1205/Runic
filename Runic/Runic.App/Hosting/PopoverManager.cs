using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.Logging;
using Runic.Config;
using Runic.Config.Schema;
using Runic.Core.Contracts;
using Runic.Core.Models;
using Runic.Platform.Win32.Windowing;
using Runic.Rendering.Animation;
using Runic.Rendering.Painting;
using Runic.Rendering.Scheduler;
using Runic.Rendering.Surface;

namespace Runic.App.Hosting;

/// <summary>
/// Single-active native popover panel host implementing <see cref="IPopoverHost"/>.
/// Lazily owns a LayeredPopoverWindow + PopoverRenderer driven by SpringTrack on a
/// zero-idle scheduler (0 FPS when closed or settled), with rcWork clamping,
/// temporary WH_MOUSE_LL outside-click dismissal, Esc close, and controlled focus elevation.
/// </summary>
public sealed class PopoverManager : IPopoverHost
{
    private readonly ILogger<PopoverManager> _logger;
    private readonly RunicConfigService _configService;
    private readonly IThemeProvider _themeProvider;
    private readonly ThemePainter _themePainter;
    private readonly Dispatcher _dispatcher;
    private readonly ZeroIdleRenderScheduler _scheduler;
    private readonly SpringTrack _openSpring;

    private LayeredPopoverWindow? _window;
    private PopoverRenderer? _renderer;
    private IPopoverContent? _activeContent;
    private MonitorSnapshot? _activeMonitor;
    private string? _activeOwnerId;
    private RectI _anchorRectPx = RectI.Empty;
    private bool _isClosing;
    private bool _isOpen;
    private bool _isPinned;
    private bool _needsPaint;
    private bool _disposed;

    public bool IsOpen => _isOpen;
    public bool IsPinned => _isOpen && _isPinned;
    public string? ActiveOwnerId => _isOpen ? _activeOwnerId : null;

    public event EventHandler<string?>? ActivePopoverChanged;
    public event Action<IReadOnlyList<string>>? FilesDropped;

    public PopoverManager(
        ILogger<PopoverManager> logger,
        RunicConfigService configService,
        IThemeProvider themeProvider,
        ThemePainter themePainter,
        Application application)
    {
        _logger = logger;
        _configService = configService;
        _themeProvider = themeProvider;
        _themePainter = themePainter;
        _dispatcher = application.Dispatcher;

        AnimationConfig anim = _configService.Current.Animation;
        bool reduced = ShouldReduceMotion(_configService.Current);
        _openSpring = new SpringTrack(0f, anim.SpringStiffness, anim.SpringDamping, anim.SpringMass, reduced);

        _scheduler = new ZeroIdleRenderScheduler(new WpfFrameClock(), OnRenderFrame);
        _scheduler.SetMaxRefreshHz(anim.MaxRefreshHz);
        _scheduler.TrackSpring(_openSpring);
        _scheduler.StateChanged += OnSchedulerStateChanged;

        _themeProvider.ThemeChanged += OnThemeChanged;
    }

    public void Open(PopoverOpenRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_disposed)
        {
            return;
        }

        if (!_dispatcher.CheckAccess())
        {
            _ = _dispatcher.BeginInvoke(() => Open(request));
            return;
        }

        RunicConfig config = _configService.Current;
        EnsureWindowAndRenderer(request.Monitor);

        if (_activeContent is not null && !ReferenceEquals(_activeContent, request.Content))
        {
            _activeContent.OnClosed();
            (_activeContent as IDisposable)?.Dispose();
        }

        if (!string.Equals(_activeOwnerId, request.OwnerId, StringComparison.OrdinalIgnoreCase))
        {
            _isPinned = false;
        }

        _activeOwnerId = request.OwnerId;
        _activeContent = request.Content;
        _activeMonitor = request.Monitor;
        _anchorRectPx = request.AnchorScreenRectPx;
        _isClosing = false;
        _isOpen = true;

        ApplyPopoverBounds(request.Monitor, request.AnchorScreenRectPx, request.Content, config.Popover);
        _renderer!.ResetDirtyTracking();

        bool takeFocus = request.RequestTemporaryFocus || request.Content.RequestTemporaryFocusOnOpen;
        _window!.SetVisibility(visible: true, allowFocus: takeFocus);
        _window.SetOutsideClickHook(!_isPinned && config.Popover.CloseOnOutsideClick, request.AnchorScreenRectPx);

        _activeContent.OnOpened();
        ActivePopoverChanged?.Invoke(this, _activeOwnerId);

        ThemeTokens tokens = _themeProvider.ActiveTokens;
        _ = DwmBackdropHelper.TryApplyBackdrop(
            _window.Handle,
            tokens.BackdropMode,
            tokens.IsDarkMode,
            isLayeredPerPixelAlpha: true);

        ConfigurePopoverSpring(config);
        _ = _openSpring.SetTarget(1f);
        _needsPaint = true;
        _scheduler.SetSuspended(false);
        _scheduler.NotifyMotionStarted();
        _scheduler.InvalidateRect(RectI.Empty);

        _logger.LogInformation(
            "Popover opened for owner '{OwnerId}' at {X},{Y} {W}x{H} (Focus={TakeFocus}).",
            request.OwnerId,
            _window.WindowBounds.X,
            _window.WindowBounds.Y,
            _window.WindowBounds.Width,
            _window.WindowBounds.Height,
            takeFocus);
    }

    public void Toggle(PopoverOpenRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_disposed)
        {
            return;
        }

        if (_isOpen && !_isClosing && string.Equals(_activeOwnerId, request.OwnerId, StringComparison.Ordinal))
        {
            Close(request.OwnerId);
        }
        else
        {
            Open(request);
        }
    }

    public void Close(string? ownerId = null)
    {
        if (_disposed)
        {
            return;
        }

        if (!_dispatcher.CheckAccess())
        {
            _ = _dispatcher.BeginInvoke(() => Close(ownerId));
            return;
        }

        if (!_isOpen || _isClosing)
        {
            return;
        }

        if (ownerId is not null && !string.Equals(_activeOwnerId, ownerId, StringComparison.Ordinal))
        {
            return;
        }

        _isClosing = true;
        _window?.SetOutsideClickHook(enabled: false, RectI.Empty);

        _ = _openSpring.SetTarget(0f);
        _needsPaint = true;
        if (_openSpring.IsSettled)
        {
            FinalizeClose();
        }
        else
        {
            _scheduler.NotifyMotionStarted();
        }
    }

    public void Invalidate()
    {
        if (_disposed || !_isOpen)
        {
            return;
        }

        if (!_dispatcher.CheckAccess())
        {
            _ = _dispatcher.BeginInvoke(Invalidate);
            return;
        }

        _needsPaint = true;
        _scheduler.InvalidateRect(RectI.Empty);
    }

    public void RefreshLayout()
    {
        if (_disposed || !_isOpen || _isClosing)
        {
            return;
        }

        if (!_dispatcher.CheckAccess())
        {
            _ = _dispatcher.BeginInvoke(RefreshLayout);
            return;
        }

        if (_activeMonitor is not null && _activeContent is not null)
        {
            ApplyPopoverBounds(_activeMonitor, _anchorRectPx, _activeContent, _configService.Current.Popover);
            _needsPaint = true;
            _scheduler.InvalidateRect(RectI.Empty);
        }
    }

    public void RequestTemporaryFocus(bool enable)
    {
        if (_disposed)
        {
            return;
        }

        if (!_dispatcher.CheckAccess())
        {
            _ = _dispatcher.BeginInvoke(() => RequestTemporaryFocus(enable));
            return;
        }

        _window?.SetTemporaryFocus(enable);
    }

    public void ApplyConfig()
    {
        if (_disposed)
        {
            return;
        }

        RunicConfig config = _configService.Current;
        _scheduler.SetMaxRefreshHz(config.Animation.MaxRefreshHz);
        ConfigurePopoverSpring(config);

        if (_isOpen && !_isClosing && _activeMonitor is not null && _activeContent is not null)
        {
            ApplyPopoverBounds(_activeMonitor, _anchorRectPx, _activeContent, config.Popover);
            _window?.SetOutsideClickHook(config.Popover.CloseOnOutsideClick, _anchorRectPx);
            Invalidate();
        }
    }

    private void EnsureWindowAndRenderer(MonitorSnapshot monitor)
    {
        if (_window is null)
        {
            _window = new LayeredPopoverWindow(monitor);
            _window.OutsideClicked += OnWindowOutsideClicked;
            _window.EscapePressed += OnWindowEscapePressed;
            _window.TextInput += OnWindowTextInput;
            _window.KeyDown += OnWindowKeyDown;
            _window.PointerEvent += OnWindowPointerEvent;
            _window.FilesDropped += OnWindowFilesDropped;
        }
        else
        {
            _window.UpdateMonitor(monitor);
        }

        _renderer ??= new PopoverRenderer(_themePainter);
    }

    private void ApplyPopoverBounds(
        MonitorSnapshot monitor,
        RectI anchorScreenRect,
        IPopoverContent content,
        PopoverConfig popoverConfig)
    {
        float dpi = Math.Max(0.5f, monitor.DpiScale);
        float workMaxWidthDip = Math.Max(180f, (monitor.WorkAreaBounds.Width / dpi) - 24f);
        float effectiveMaxWidthDip = content.PreferredMaxWidthDip.HasValue
            ? Math.Min(workMaxWidthDip, Math.Max(popoverConfig.MaxWidthDip, content.PreferredMaxWidthDip.Value))
            : Math.Min(workMaxWidthDip, popoverConfig.MaxWidthDip);
        float maxContentW = Math.Max(120f, effectiveMaxWidthDip - (popoverConfig.PaddingDip * 2f));
        float maxContentH = Math.Max(60f, popoverConfig.MaxHeightDip - (popoverConfig.PaddingDip * 2f));
        ModuleSize contentSizeDip = content.Measure(maxContentW, maxContentH, dpi);

        int apronPx = PopoverRenderer.ComputeShadowApronPx(dpi);
        int cardWidthPx = Math.Max(120, (int)MathF.Ceiling((contentSizeDip.Width + (popoverConfig.PaddingDip * 2f)) * dpi));
        int cardHeightPx = Math.Max(60, (int)MathF.Ceiling((contentSizeDip.Height + (popoverConfig.PaddingDip * 2f)) * dpi));
        int winWidthPx = cardWidthPx + (apronPx * 2);
        int winHeightPx = cardHeightPx + (apronPx * 2);
        int gapPx = (int)MathF.Round(popoverConfig.GapDip * dpi);

        RectI work = monitor.WorkAreaBounds;
        int anchorCenterX = anchorScreenRect.IsEmpty
            ? work.X + (work.Width / 2)
            : anchorScreenRect.X + (anchorScreenRect.Width / 2);

        int desiredX = anchorCenterX - (winWidthPx / 2);
        int desiredY = anchorScreenRect.IsEmpty
            ? work.Y + gapPx
            : anchorScreenRect.Bottom + gapPx - apronPx;

        // Clamp strictly inside the target monitor's rcWork so edge Runes never clip off-screen.
        int minX = work.X;
        int maxX = Math.Max(work.X, work.Right - winWidthPx);
        int minY = work.Y;
        int maxY = Math.Max(work.Y, work.Bottom - winHeightPx);

        int clampedX = Math.Clamp(desiredX, minX, maxX);
        int clampedY = Math.Clamp(desiredY, minY, maxY);

        _window!.SetWindowBounds(new RectI(clampedX, clampedY, winWidthPx, winHeightPx));
    }

    private void OnRenderFrame(float dtSeconds, RectI requestedDirty)
    {
        _ = dtSeconds;
        _ = requestedDirty;

        if (_disposed || !_isOpen || _window is null || _renderer is null || _activeContent is null)
        {
            return;
        }

        bool isAnimating = _scheduler.State == RenderSchedulerState.Animating;
        if (!isAnimating && !_needsPaint)
        {
            return;
        }

        _needsPaint = false;
        PopoverConfig cfg = _configService.Current.Popover;
        RectI bounds = _window.WindowBounds;

        _ = _renderer.RenderAndPresent(
            _window,
            bounds.Width,
            bounds.Height,
            _themeProvider.ActiveTokens,
            cfg.CornerRadiusDip,
            cfg.PaddingDip,
            Math.Clamp(_openSpring.Value, 0f, 1f),
            _activeContent);
    }

    private void OnSchedulerStateChanged(RenderSchedulerState previous, RenderSchedulerState next)
    {
        if (previous == RenderSchedulerState.Animating && next == RenderSchedulerState.Idle && !_disposed)
        {
            if (_isClosing)
            {
                FinalizeClose();
            }
            else if (_isOpen)
            {
                _needsPaint = true;
                _scheduler.InvalidateRect(RectI.Empty);
            }
        }
    }

    private void FinalizeClose()
    {
        string? closedOwner = _activeOwnerId;
        IPopoverContent? closingContent = _activeContent;

        _isOpen = false;
        _isClosing = false;
        _isPinned = false;
        _activeOwnerId = null;
        _activeContent = null;
        _activeMonitor = null;
        _anchorRectPx = RectI.Empty;

        _window?.SetVisibility(visible: false, allowFocus: false);
        _scheduler.SetSuspended(true);
        closingContent?.OnClosed();
        (closingContent as IDisposable)?.Dispose();
        ActivePopoverChanged?.Invoke(this, null);

        _logger.LogInformation("Popover closed for owner '{OwnerId}'.", closedOwner ?? "<none>");
    }

    public void SetPinned(bool pinned)
    {
        if (_disposed || !_isOpen)
        {
            return;
        }

        if (!_dispatcher.CheckAccess())
        {
            _ = _dispatcher.BeginInvoke(() => SetPinned(pinned));
            return;
        }

        _isPinned = pinned;
        _window?.SetOutsideClickHook(!pinned && _configService.Current.Popover.CloseOnOutsideClick, _anchorRectPx);
        Invalidate();
    }

    private void OnThemeChanged(object? sender, ThemeTokens tokens) => Invalidate();

    private void OnWindowOutsideClicked()
    {
        if (_isPinned)
        {
            return;
        }

        Close();
    }

    private void OnWindowEscapePressed() => Close();

    private void OnWindowTextInput(char ch)
    {
        if (!_isOpen || _isClosing || _activeContent is null)
        {
            return;
        }

        if (_activeContent.OnTextInput(ch))
        {
            Invalidate();
        }
    }

    private bool OnWindowKeyDown(int virtualKey)
    {
        if (!_isOpen || _isClosing || _activeContent is null)
        {
            return false;
        }

        bool handled = _activeContent.OnKeyDown(virtualKey);
        if (handled)
        {
            Invalidate();
        }

        return handled;
    }

    private void OnWindowFilesDropped(IReadOnlyList<string> paths) => FilesDropped?.Invoke(paths);

    private void OnWindowPointerEvent(PointerInput input)
    {
        if (!_isOpen || _isClosing || _activeContent is null)
        {
            return;
        }

        PointerResult result = _activeContent.OnPointerEvent(input);
        if (result.RequestFocus)
        {
            RequestTemporaryFocus(true);
        }

        if (result.RequestRepaint)
        {
            Invalidate();
        }
    }

    private void ConfigurePopoverSpring(RunicConfig config)
    {
        bool reduced = ShouldReduceMotion(config) || config.Animation.PopoverTransitionMs <= 0;
        float speedScale = config.Animation.PopoverTransitionMs > 0
            ? Math.Clamp(180f / config.Animation.PopoverTransitionMs, 0.35f, 3.0f)
            : 1f;
        _openSpring.Configure(
            Math.Clamp(config.Animation.SpringStiffness * speedScale, 50f, 1800f),
            config.Animation.SpringDamping,
            config.Animation.SpringMass,
            reduced);
    }

    private static bool ShouldReduceMotion(RunicConfig config) =>
        config.Animation.RespectSystemReducedMotion && !SystemParameters.ClientAreaAnimation;

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _themeProvider.ThemeChanged -= OnThemeChanged;
        _scheduler.StateChanged -= OnSchedulerStateChanged;

        if (_activeContent is not null)
        {
            _activeContent.OnClosed();
            (_activeContent as IDisposable)?.Dispose();
            _activeContent = null;
        }

        if (_window is not null)
        {
            _window.OutsideClicked -= OnWindowOutsideClicked;
            _window.EscapePressed -= OnWindowEscapePressed;
            _window.TextInput -= OnWindowTextInput;
            _window.KeyDown -= OnWindowKeyDown;
            _window.PointerEvent -= OnWindowPointerEvent;
            _window.FilesDropped -= OnWindowFilesDropped;
            _window.Dispose();
            _window = null;
        }

        _renderer?.Dispose();
        _renderer = null;
        _scheduler.Dispose();
    }
}
