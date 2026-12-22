using Runic.Core.Contracts;
using Runic.Core.Models;

namespace Runic.Platform.Win32.Services;

/// <summary>
/// In-memory unified notification inbox capturing Runic/PriorityAlertQueue alerts
/// with unread badge count, Dismiss, Snooze (single-timer zero-idle), and Clear All.
/// </summary>
public sealed class NotificationInboxService : INotificationInboxService
{
    private readonly Lock _gate = new();
    private readonly List<InboxNotification> _items = [];
    private readonly List<(InboxNotification Item, DateTimeOffset WakeAtUtc)> _snoozed = [];
    private readonly Timer _snoozeTimer;
    private int _maxItems = 40;
    private bool _suspended;
    private bool _disposed;

    public IReadOnlyList<InboxNotification> Items
    {
        get
        {
            lock (_gate)
            {
                return [.. _items];
            }
        }
    }

    public int UnreadCount
    {
        get
        {
            lock (_gate)
            {
                int count = 0;
                for (int i = 0; i < _items.Count; i++)
                {
                    if (!_items[i].IsRead)
                    {
                        count++;
                    }
                }

                return count;
            }
        }
    }

    public int MaxItems
    {
        get
        {
            lock (_gate)
            {
                return _maxItems;
            }
        }
        set
        {
            int clamped = Math.Clamp(value, 10, 200);
            IReadOnlyList<InboxNotification>? snapshot = null;
            lock (_gate)
            {
                _maxItems = clamped;
                if (_items.Count > clamped)
                {
                    _items.RemoveRange(clamped, _items.Count - clamped);
                    snapshot = [.. _items];
                }
            }

            if (snapshot is not null)
            {
                Changed?.Invoke(this, snapshot);
            }
        }
    }

    public event EventHandler<IReadOnlyList<InboxNotification>>? Changed;
    public event Action<InboxNotification>? SnoozeExpired;

    public NotificationInboxService()
    {
        _snoozeTimer = new Timer(_ => OnSnoozeTick(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    public void SetSuspended(bool suspended)
    {
        lock (_gate)
        {
            _suspended = suspended;
            if (!_disposed)
            {
                if (suspended)
                {
                    _ = _snoozeTimer.Change(Timeout.Infinite, Timeout.Infinite);
                }
                else
                {
                    ScheduleNextSnoozeUnsafe();
                }
            }
        }
    }

    public void Add(string title, string? subtitle, AlertPriority priority, string source = "Runic")
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return;
        }

        InboxNotification entry = new(
            Guid.NewGuid(),
            title.Trim(),
            string.IsNullOrWhiteSpace(subtitle) ? null : subtitle.Trim(),
            priority,
            string.IsNullOrWhiteSpace(source) ? "Runic" : source.Trim(),
            DateTimeOffset.UtcNow,
            IsRead: false);

        IReadOnlyList<InboxNotification> snapshot;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _items.Insert(0, entry);
            if (_items.Count > _maxItems)
            {
                _items.RemoveRange(_maxItems, _items.Count - _maxItems);
            }

            snapshot = [.. _items];
        }

        Changed?.Invoke(this, snapshot);
    }

    public void MarkAllRead()
    {
        IReadOnlyList<InboxNotification>? snapshot = null;
        lock (_gate)
        {
            bool any = false;
            for (int i = 0; i < _items.Count; i++)
            {
                if (!_items[i].IsRead)
                {
                    _items[i] = _items[i] with { IsRead = true };
                    any = true;
                }
            }

            if (any)
            {
                snapshot = [.. _items];
            }
        }

        if (snapshot is not null)
        {
            Changed?.Invoke(this, snapshot);
        }
    }

    public bool Dismiss(Guid id)
    {
        IReadOnlyList<InboxNotification>? snapshot = null;
        lock (_gate)
        {
            if (_items.RemoveAll(n => n.Id == id) > 0)
            {
                snapshot = [.. _items];
            }
        }

        if (snapshot is not null)
        {
            Changed?.Invoke(this, snapshot);
            return true;
        }

        return false;
    }

    public bool Snooze(Guid id, TimeSpan duration)
    {
        IReadOnlyList<InboxNotification>? snapshot = null;
        lock (_gate)
        {
            for (int i = 0; i < _items.Count; i++)
            {
                if (_items[i].Id == id)
                {
                    InboxNotification item = _items[i] with { IsRead = false };
                    _items.RemoveAt(i);
                    _snoozed.Add((item, DateTimeOffset.UtcNow + (duration > TimeSpan.Zero ? duration : TimeSpan.FromMinutes(10))));
                    ScheduleNextSnoozeUnsafe();
                    snapshot = [.. _items];
                    break;
                }
            }
        }

        if (snapshot is not null)
        {
            Changed?.Invoke(this, snapshot);
            return true;
        }

        return false;
    }

    public void ClearAll()
    {
        IReadOnlyList<InboxNotification>? snapshot = null;
        lock (_gate)
        {
            if (_items.Count == 0 && _snoozed.Count == 0)
            {
                return;
            }

            _items.Clear();
            _snoozed.Clear();
            _ = _snoozeTimer.Change(Timeout.Infinite, Timeout.Infinite);
            snapshot = [];
        }

        Changed?.Invoke(this, snapshot);
    }

    private void OnSnoozeTick()
    {
        List<InboxNotification> woke = [];
        IReadOnlyList<InboxNotification>? snapshot = null;
        DateTimeOffset now = DateTimeOffset.UtcNow;

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            for (int i = _snoozed.Count - 1; i >= 0; i--)
            {
                if (_snoozed[i].WakeAtUtc <= now)
                {
                    InboxNotification item = _snoozed[i].Item with { CreatedAtUtc = now, IsRead = false };
                    _snoozed.RemoveAt(i);
                    _items.Insert(0, item);
                    woke.Add(item);
                }
            }

            if (_items.Count > _maxItems)
            {
                _items.RemoveRange(_maxItems, _items.Count - _maxItems);
            }

            if (woke.Count > 0)
            {
                snapshot = [.. _items];
            }

            ScheduleNextSnoozeUnsafe();
        }

        if (snapshot is not null)
        {
            Changed?.Invoke(this, snapshot);
        }

        for (int i = 0; i < woke.Count; i++)
        {
            SnoozeExpired?.Invoke(woke[i]);
        }
    }

    private void ScheduleNextSnoozeUnsafe()
    {
        if (_disposed || _suspended || _snoozed.Count == 0)
        {
            _ = _snoozeTimer.Change(Timeout.Infinite, Timeout.Infinite);
            return;
        }

        DateTimeOffset earliest = _snoozed[0].WakeAtUtc;
        for (int i = 1; i < _snoozed.Count; i++)
        {
            if (_snoozed[i].WakeAtUtc < earliest)
            {
                earliest = _snoozed[i].WakeAtUtc;
            }
        }

        TimeSpan delay = earliest - DateTimeOffset.UtcNow;
        if (delay < TimeSpan.FromMilliseconds(200))
        {
            delay = TimeSpan.FromMilliseconds(200);
        }

        _ = _snoozeTimer.Change(delay, Timeout.InfiniteTimeSpan);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        _snoozeTimer.Dispose();
    }
}
