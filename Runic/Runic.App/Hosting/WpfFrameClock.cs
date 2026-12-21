using System.Windows.Media;
using Runic.Rendering.Scheduler;

namespace Runic.App.Hosting;

/// <summary>
/// WPF CompositionTarget.Rendering frame clock adapter.
/// Subscribes strictly during Animating state and unsubscribes completely in Idle/Suspended (0 FPS).
/// </summary>
public sealed class WpfFrameClock : IFrameClock
{
    private Action? _tickCallback;
    private bool _isRunning;
    private bool _disposed;

    public bool IsRunning => _isRunning;

    public void Start(Action tickCallback)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(tickCallback);

        _tickCallback = tickCallback;
        if (_isRunning)
        {
            return;
        }

        _isRunning = true;
        CompositionTarget.Rendering += OnRendering;
    }

    public void Stop()
    {
        if (!_isRunning)
        {
            return;
        }

        _isRunning = false;
        CompositionTarget.Rendering -= OnRendering;
        _tickCallback = null;
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        _tickCallback?.Invoke();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Stop();
    }
}
