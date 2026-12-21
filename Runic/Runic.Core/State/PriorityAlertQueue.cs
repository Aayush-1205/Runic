using Runic.Core.Models;

namespace Runic.Core.State;

using System.Diagnostics.CodeAnalysis;

[SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix",
    Justification = "Represents a domain-specific alert preemption queue rather than a generic collection.")]
public sealed class PriorityAlertQueue
{
    private readonly Lock _gate = new();
    private readonly List<AlertItem> _items = [];
    private AlertItem? _activeAlert;

    public event EventHandler<AlertItem?>? ActiveAlertChanged;

    public AlertItem? ActiveAlert
    {
        get
        {
            lock (_gate)
            {
                return _activeAlert;
            }
        }
    }

    public IDisposable Enqueue(AlertItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        AlertItem? nextActive;
        bool changed;

        lock (_gate)
        {
            if (!string.IsNullOrEmpty(item.ReplaceKey))
            {
                _items.RemoveAll(existing => string.Equals(existing.ReplaceKey, item.ReplaceKey, StringComparison.Ordinal));
            }

            _items.Add(item);
            changed = RecomputeLocked(DateTimeOffset.UtcNow, out nextActive);
        }

        if (changed)
        {
            ActiveAlertChanged?.Invoke(this, nextActive);
        }

        return new AlertLease(this, item.Id);
    }

    public void Dismiss(Guid alertId)
    {
        AlertItem? nextActive;
        bool changed;

        lock (_gate)
        {
            int removed = _items.RemoveAll(item => item.Id == alertId);
            if (removed == 0)
            {
                return;
            }

            changed = RecomputeLocked(DateTimeOffset.UtcNow, out nextActive);
        }

        if (changed)
        {
            ActiveAlertChanged?.Invoke(this, nextActive);
        }
    }

    public void ClearExpired(DateTimeOffset utcNow)
    {
        AlertItem? nextActive;
        bool changed;

        lock (_gate)
        {
            int removed = _items.RemoveAll(item => item.IsExpired(utcNow));
            if (removed == 0)
            {
                return;
            }

            changed = RecomputeLocked(utcNow, out nextActive);
        }

        if (changed)
        {
            ActiveAlertChanged?.Invoke(this, nextActive);
        }
    }

    private bool RecomputeLocked(DateTimeOffset utcNow, out AlertItem? nextActive)
    {
        _items.RemoveAll(item => item.IsExpired(utcNow));

        nextActive = _items
            .OrderByDescending(item => item.Priority)
            .ThenBy(item => item.EnqueuedAt)
            .FirstOrDefault();

        bool changed = !Equals(_activeAlert, nextActive);
        _activeAlert = nextActive;
        return changed;
    }

    private sealed class AlertLease(PriorityAlertQueue owner, Guid alertId) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                owner.Dismiss(alertId);
            }
        }
    }
}
