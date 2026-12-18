namespace Runic.Core.Events;

public interface IEventBus
{
    IDisposable Subscribe<TEvent>(Action<TEvent> handler);
    void Publish<TEvent>(TEvent message);
}

/// <summary>
/// Minimal thread-safe synchronous pub/sub event bus for decoupled core signaling.
/// Handlers are copied under lock before invocation to prevent deadlocks and re-entrancy issues.
/// </summary>
public sealed class EventBus : IEventBus
{
    private readonly Lock _gate = new();
    private readonly Dictionary<Type, List<Delegate>> _subscribers = [];

    public IDisposable Subscribe<TEvent>(Action<TEvent> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);

        lock (_gate)
        {
            Type key = typeof(TEvent);
            if (!_subscribers.TryGetValue(key, out List<Delegate>? list))
            {
                list = [];
                _subscribers[key] = list;
            }

            list.Add(handler);
        }

        return new Subscription(this, typeof(TEvent), handler);
    }

    public void Publish<TEvent>(TEvent message)
    {
        Delegate[] snapshot;
        lock (_gate)
        {
            if (!_subscribers.TryGetValue(typeof(TEvent), out List<Delegate>? list) || list.Count == 0)
            {
                return;
            }

            snapshot = list.ToArray();
        }

        foreach (Delegate entry in snapshot)
        {
            if (entry is Action<TEvent> typed)
            {
                typed(message);
            }
        }
    }

    private void Unsubscribe(Type key, Delegate handler)
    {
        lock (_gate)
        {
            if (_subscribers.TryGetValue(key, out List<Delegate>? list))
            {
                list.Remove(handler);
                if (list.Count == 0)
                {
                    _subscribers.Remove(key);
                }
            }
        }
    }

    private sealed class Subscription(EventBus owner, Type key, Delegate handler) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                owner.Unsubscribe(key, handler);
            }
        }
    }
}
