using System.IO;
using System.Text.Json;
using Runic.Core.Contracts;

namespace Runic.Platform.Win32.Services;

/// <summary>
/// Atomic JSON todo &amp; reminder store at %APPDATA%\Runic\tasks.json.
/// Schedules a single one-shot Timer strictly for the next upcoming due reminder (0% CPU between ticks).
/// </summary>
public sealed class JsonTaskStoreService : ITaskStoreService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly Lock _gate = new();
    private readonly List<TaskEntry> _tasks = [];
    private readonly Timer _reminderTimer;
    private readonly string _filePath;
    private bool _started;
    private bool _disposed;

    public IReadOnlyList<TaskEntry> Tasks
    {
        get
        {
            lock (_gate)
            {
                return [.. _tasks];
            }
        }
    }

    public event EventHandler<IReadOnlyList<TaskEntry>>? Changed;
    public event Action<TaskEntry>? ReminderDue;

    public JsonTaskStoreService()
    {
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Runic");
        _filePath = Path.Combine(dir, "tasks.json");
        _reminderTimer = new Timer(_ => OnReminderTimerTick(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        IReadOnlyList<TaskEntry>? snapshot;
        lock (_gate)
        {
            if (_started)
            {
                return;
            }

            _started = true;
            LoadUnsafe();
            ScheduleNextReminderUnsafe();
            snapshot = [.. _tasks];
        }

        Changed?.Invoke(this, snapshot);
    }

    public TaskEntry AddTask(string title, DateTimeOffset? dueAtUtc = null)
    {
        string clean = (title ?? string.Empty).Trim();
        if (clean.Length > 180)
        {
            clean = clean[..180];
        }

        TaskEntry entry = new(Guid.NewGuid(), clean, false, DateTimeOffset.UtcNow, dueAtUtc, false);
        IReadOnlyList<TaskEntry> snapshot;
        lock (_gate)
        {
            _tasks.Insert(0, entry);
            SaveUnsafe();
            ScheduleNextReminderUnsafe();
            snapshot = [.. _tasks];
        }

        Changed?.Invoke(this, snapshot);
        return entry;
    }

    public bool ToggleComplete(Guid taskId)
    {
        IReadOnlyList<TaskEntry>? snapshot = null;
        lock (_gate)
        {
            for (int i = 0; i < _tasks.Count; i++)
            {
                if (_tasks[i].Id == taskId)
                {
                    _tasks[i] = _tasks[i] with { IsCompleted = !_tasks[i].IsCompleted };
                    SaveUnsafe();
                    ScheduleNextReminderUnsafe();
                    snapshot = [.. _tasks];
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

    public bool RemoveTask(Guid taskId)
    {
        IReadOnlyList<TaskEntry>? snapshot = null;
        lock (_gate)
        {
            int removed = _tasks.RemoveAll(t => t.Id == taskId);
            if (removed > 0)
            {
                SaveUnsafe();
                ScheduleNextReminderUnsafe();
                snapshot = [.. _tasks];
            }
        }

        if (snapshot is not null)
        {
            Changed?.Invoke(this, snapshot);
            return true;
        }

        return false;
    }

    public bool SnoozeTask(Guid taskId, TimeSpan duration)
    {
        IReadOnlyList<TaskEntry>? snapshot = null;
        DateTimeOffset nextDue = DateTimeOffset.UtcNow + (duration > TimeSpan.Zero ? duration : TimeSpan.FromMinutes(10));
        lock (_gate)
        {
            for (int i = 0; i < _tasks.Count; i++)
            {
                if (_tasks[i].Id == taskId)
                {
                    _tasks[i] = _tasks[i] with { DueAtUtc = nextDue, ReminderFired = false, IsCompleted = false };
                    SaveUnsafe();
                    ScheduleNextReminderUnsafe();
                    snapshot = [.. _tasks];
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

    public void ClearCompleted()
    {
        IReadOnlyList<TaskEntry>? snapshot = null;
        lock (_gate)
        {
            int removed = _tasks.RemoveAll(static t => t.IsCompleted);
            if (removed > 0)
            {
                SaveUnsafe();
                ScheduleNextReminderUnsafe();
                snapshot = [.. _tasks];
            }
        }

        if (snapshot is not null)
        {
            Changed?.Invoke(this, snapshot);
        }
    }

    private void OnReminderTimerTick()
    {
        List<TaskEntry> dueNow = [];
        IReadOnlyList<TaskEntry>? snapshot = null;
        DateTimeOffset now = DateTimeOffset.UtcNow;

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            for (int i = 0; i < _tasks.Count; i++)
            {
                TaskEntry t = _tasks[i];
                if (!t.IsCompleted && !t.ReminderFired && t.DueAtUtc is { } due && due <= now)
                {
                    TaskEntry updated = t with { ReminderFired = true };
                    _tasks[i] = updated;
                    dueNow.Add(updated);
                }
            }

            if (dueNow.Count > 0)
            {
                SaveUnsafe();
                snapshot = [.. _tasks];
            }

            ScheduleNextReminderUnsafe();
        }

        if (snapshot is not null)
        {
            Changed?.Invoke(this, snapshot);
        }

        for (int i = 0; i < dueNow.Count; i++)
        {
            ReminderDue?.Invoke(dueNow[i]);
        }
    }

    private void ScheduleNextReminderUnsafe()
    {
        if (_disposed)
        {
            return;
        }

        DateTimeOffset? earliest = null;
        for (int i = 0; i < _tasks.Count; i++)
        {
            TaskEntry t = _tasks[i];
            if (!t.IsCompleted && !t.ReminderFired && t.DueAtUtc is { } due)
            {
                if (earliest is null || due < earliest.Value)
                {
                    earliest = due;
                }
            }
        }

        if (earliest is null)
        {
            _ = _reminderTimer.Change(Timeout.Infinite, Timeout.Infinite);
            return;
        }

        TimeSpan delay = earliest.Value - DateTimeOffset.UtcNow;
        if (delay < TimeSpan.FromMilliseconds(200))
        {
            delay = TimeSpan.FromMilliseconds(200);
        }
        else if (delay > TimeSpan.FromDays(1))
        {
            delay = TimeSpan.FromDays(1);
        }

        _ = _reminderTimer.Change(delay, Timeout.InfiniteTimeSpan);
    }

    private void LoadUnsafe()
    {
        try
        {
            if (!File.Exists(_filePath))
            {
                return;
            }

            string json = File.ReadAllText(_filePath);
            List<TaskEntry>? loaded = JsonSerializer.Deserialize<List<TaskEntry>>(json, JsonOptions);
            if (loaded is not null)
            {
                _tasks.Clear();
                for (int i = 0; i < loaded.Count; i++)
                {
                    if (!string.IsNullOrWhiteSpace(loaded[i].Title))
                    {
                        _tasks.Add(loaded[i]);
                    }
                }
            }
        }
        catch (IOException)
        {
            // Ignore unreadable file.
        }
        catch (JsonException)
        {
            // Ignore corrupt file.
        }
        catch (UnauthorizedAccessException)
        {
            // Ignore access error.
        }
    }

    private void SaveUnsafe()
    {
        try
        {
            string? dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir))
            {
                _ = Directory.CreateDirectory(dir);
            }

            string tmp = _filePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_tasks, JsonOptions));
            File.Move(tmp, _filePath, overwrite: true);
        }
        catch (IOException)
        {
            // Best-effort atomic save.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort atomic save.
        }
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

        _reminderTimer.Dispose();
    }
}
