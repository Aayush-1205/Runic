using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using Runic.Core.Models;
using Runic.Rendering.Animation;

namespace Runic.Rendering.Scheduler;

/// <summary>
/// Pluggable display-paced frame callback (implemented by WpfFrameClock in Runic.App)
/// so Runic.Rendering stays completely WPF-free.
/// </summary>
public interface IFrameClock : IDisposable
{
    bool IsRunning { get; }
    void Start(Action tickCallback);
    [SuppressMessage("Naming", "CA1716:Identifiers should not match keywords",
        Justification = "Matches standard Start/Stop frame-clock lifecycle API.")]
    void Stop();
}

/// <summary>
/// Strict 3-state zero-idle frame scheduler:
/// - Suspended (0 FPS): locked, sleeping, battery saver, fullscreen hidden, or manually paused.
/// - Idle (0 FPS): frame callback fully unsubscribed; supports one-shot InvalidateRect repaints.
/// - Animating (monitor Hz, capped by maxRefreshHz): monotonic dt clamped &lt;= 0.033s; auto-returns
///   to Idle when zero animation leases remain and every tracked spring has settled.
/// </summary>
public sealed class ZeroIdleRenderScheduler : IDisposable
{
    private readonly IFrameClock _frameClock;
    private readonly Action<float, RectI> _renderFrameCallback;
    private readonly List<SpringTrack> _springs = [];
    private readonly HashSet<object> _activeLeases = [];

    private RenderSchedulerState _state = RenderSchedulerState.Idle;
    private RectI _pendingDirtyRect = RectI.Empty;
    private bool _hasPendingDirty;
    private long _lastTickTimestamp;
    private int _maxRefreshHz = 120;
    private float _minFrameIntervalSeconds = 1f / 120f;
    private float _fpsAccumulator;
    private int _fpsFrameCount;
    private float _currentFps;
    private bool _disposed;

    public RenderSchedulerState State => _state;
    public float CurrentFps => _state == RenderSchedulerState.Animating ? _currentFps : 0f;

    public event Action<RenderSchedulerState, RenderSchedulerState>? StateChanged;

    public ZeroIdleRenderScheduler(IFrameClock frameClock, Action<float, RectI> renderFrameCallback)
    {
        ArgumentNullException.ThrowIfNull(frameClock);
        ArgumentNullException.ThrowIfNull(renderFrameCallback);

        _frameClock = frameClock;
        _renderFrameCallback = renderFrameCallback;
    }

    public void SetMaxRefreshHz(int maxRefreshHz)
    {
        _maxRefreshHz = Math.Clamp(maxRefreshHz, 30, 360);
        _minFrameIntervalSeconds = 1f / _maxRefreshHz;
    }

    public void TrackSpring(SpringTrack spring)
    {
        ArgumentNullException.ThrowIfNull(spring);
        if (!_springs.Contains(spring))
        {
            _springs.Add(spring);
        }
    }

    public void UntrackSpring(SpringTrack spring)
    {
        ArgumentNullException.ThrowIfNull(spring);
        _ = _springs.Remove(spring);
    }

    public void SetSuspended(bool suspended)
    {
        if (_disposed)
        {
            return;
        }

        if (suspended)
        {
            StopClock();
            _currentFps = 0f;
            _fpsAccumulator = 0f;
            _fpsFrameCount = 0;
            TransitionTo(RenderSchedulerState.Suspended);
            return;
        }

        if (_state == RenderSchedulerState.Suspended)
        {
            if (HasActiveMotion())
            {
                EnterAnimating();
            }
            else
            {
                TransitionTo(RenderSchedulerState.Idle);
                if (_hasPendingDirty)
                {
                    FlushOneShotDirtyFrame();
                }
            }
        }
    }

    public IDisposable AcquireAnimationLease(string reason)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _ = reason;

        object token = new();
        _ = _activeLeases.Add(token);

        if (_state == RenderSchedulerState.Idle)
        {
            EnterAnimating();
        }

        return new AnimationLease(this, token);
    }

    public void NotifyMotionStarted()
    {
        if (_disposed || _state == RenderSchedulerState.Suspended)
        {
            return;
        }

        if (HasActiveMotion())
        {
            EnterAnimating();
        }
        else
        {
            InvalidateRect(RectI.Empty);
        }
    }

    /// <summary>
    /// Requests a repaint. In Idle, performs a single one-shot frame and returns straight to Idle (0 FPS).
    /// In Animating, merges into the next scheduled frame. In Suspended, defers until resumed.
    /// </summary>
    public void InvalidateRect(RectI dirtyRect)
    {
        if (_disposed)
        {
            return;
        }

        if (!_hasPendingDirty)
        {
            _pendingDirtyRect = dirtyRect;
            _hasPendingDirty = true;
        }
        else if (dirtyRect.IsEmpty || _pendingDirtyRect.IsEmpty)
        {
            _pendingDirtyRect = RectI.Empty;
        }
        else
        {
            _pendingDirtyRect = _pendingDirtyRect.Union(dirtyRect);
        }

        if (_state == RenderSchedulerState.Idle)
        {
            FlushOneShotDirtyFrame();
        }
    }

    private void FlushOneShotDirtyFrame()
    {
        RectI dirty = _pendingDirtyRect;
        _pendingDirtyRect = RectI.Empty;
        _hasPendingDirty = false;
        _renderFrameCallback(0f, dirty);
    }

    private void EnterAnimating()
    {
        if (_state == RenderSchedulerState.Animating)
        {
            return;
        }

        _lastTickTimestamp = Stopwatch.GetTimestamp();
        _fpsAccumulator = 0f;
        _fpsFrameCount = 0;
        _currentFps = 0f;
        TransitionTo(RenderSchedulerState.Animating);
        _frameClock.Start(OnFrameTick);
    }

    private void OnFrameTick()
    {
        if (_disposed || _state != RenderSchedulerState.Animating)
        {
            StopClock();
            return;
        }

        long now = Stopwatch.GetTimestamp();
        double rawElapsed = (double)(now - _lastTickTimestamp) / Stopwatch.Frequency;

        if (rawElapsed < _minFrameIntervalSeconds * 0.90)
        {
            return;
        }

        _lastTickTimestamp = now;
        float dt = (float)Math.Clamp(rawElapsed, 0.0, SpringTrack.MaxDeltaSeconds);

        _fpsAccumulator += (float)rawElapsed;
        _fpsFrameCount++;
        if (_fpsAccumulator >= 0.25f)
        {
            _currentFps = _fpsFrameCount / _fpsAccumulator;
            _fpsAccumulator = 0f;
            _fpsFrameCount = 0;
        }

        bool anySpringAnimating = false;
        for (int i = 0; i < _springs.Count; i++)
        {
            if (_springs[i].Step(dt))
            {
                anySpringAnimating = true;
            }
        }

        RectI dirty = _pendingDirtyRect;
        _pendingDirtyRect = RectI.Empty;
        _hasPendingDirty = false;

        _renderFrameCallback(dt, dirty);

        if (!anySpringAnimating && _activeLeases.Count == 0 && !_hasPendingDirty)
        {
            StopClock();
            _currentFps = 0f;
            TransitionTo(RenderSchedulerState.Idle);
        }
    }

    private bool HasActiveMotion()
    {
        if (_activeLeases.Count > 0)
        {
            return true;
        }

        for (int i = 0; i < _springs.Count; i++)
        {
            if (!_springs[i].IsSettled)
            {
                return true;
            }
        }

        return false;
    }

    private void ReleaseLease(object token)
    {
        _ = _activeLeases.Remove(token);
        if (_state == RenderSchedulerState.Animating && !HasActiveMotion() && !_hasPendingDirty)
        {
            StopClock();
            _currentFps = 0f;
            TransitionTo(RenderSchedulerState.Idle);
        }
    }

    private void StopClock()
    {
        if (_frameClock.IsRunning)
        {
            _frameClock.Stop();
        }
    }

    private void TransitionTo(RenderSchedulerState next)
    {
        if (_state == next)
        {
            return;
        }

        RenderSchedulerState previous = _state;
        _state = next;
        StateChanged?.Invoke(previous, next);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        StopClock();
        _springs.Clear();
        _activeLeases.Clear();
        _frameClock.Dispose();
    }

    private sealed class AnimationLease(ZeroIdleRenderScheduler owner, object token) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                owner.ReleaseLease(token);
            }
        }
    }
}
