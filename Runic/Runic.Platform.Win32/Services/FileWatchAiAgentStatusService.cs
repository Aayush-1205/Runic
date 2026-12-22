using System.IO;
using System.Text.Json;
using Runic.Core.Contracts;

namespace Runic.Platform.Win32.Services;

/// <summary>
/// Zero-polling FileSystemWatcher monitoring %APPDATA%\Runic\agent-status.json
/// (or a user-configured path) so any local CLI or coding agent can update the bar
/// with a single JSON write.
/// </summary>
public sealed class FileWatchAiAgentStatusService : IAiAgentStatusService
{
    private readonly Lock _gate = new();
    private readonly Timer _debounceTimer;
    private readonly string _defaultPath;
    private FileSystemWatcher? _watcher;
    private string _statusFilePath;
    private AiAgentStatusSnapshot _current = AiAgentStatusSnapshot.Idle;
    private bool _started;
    private bool _disposed;

    public AiAgentStatusSnapshot Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    public string StatusFilePath
    {
        get
        {
            lock (_gate)
            {
                return _statusFilePath;
            }
        }
    }

    public event EventHandler<AiAgentStatusSnapshot>? Changed;

    public FileWatchAiAgentStatusService()
    {
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Runic");
        _defaultPath = Path.Combine(dir, "agent-status.json");
        _statusFilePath = _defaultPath;
        _debounceTimer = new Timer(_ => ReloadNow(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        lock (_gate)
        {
            if (_started)
            {
                return;
            }

            _started = true;
            AttachWatcherUnsafe();
        }

        ReloadNow();
    }

    public void ConfigurePath(string? customFilePath)
    {
        string target = string.IsNullOrWhiteSpace(customFilePath) ? _defaultPath : customFilePath.Trim();
        lock (_gate)
        {
            if (string.Equals(_statusFilePath, target, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            _statusFilePath = target;
            if (_started && !_disposed)
            {
                AttachWatcherUnsafe();
            }
        }

        if (_started)
        {
            ReloadNow();
        }
    }

    private void AttachWatcherUnsafe()
    {
        DetachWatcherUnsafe();
        try
        {
            string? dir = Path.GetDirectoryName(_statusFilePath);
            string fileName = Path.GetFileName(_statusFilePath);
            if (string.IsNullOrWhiteSpace(dir) || string.IsNullOrWhiteSpace(fileName))
            {
                return;
            }

            _ = Directory.CreateDirectory(dir);
            _watcher = new FileSystemWatcher(dir, fileName)
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.CreationTime | NotifyFilters.Size,
                EnableRaisingEvents = true,
            };
            _watcher.Changed += OnFileEvent;
            _watcher.Created += OnFileEvent;
            _watcher.Renamed += OnFileRenamed;
            _watcher.Deleted += OnFileDeleted;
        }
        catch (IOException)
        {
            DetachWatcherUnsafe();
        }
        catch (ArgumentException)
        {
            DetachWatcherUnsafe();
        }
        catch (UnauthorizedAccessException)
        {
            DetachWatcherUnsafe();
        }
    }

    private void DetachWatcherUnsafe()
    {
        if (_watcher is not null)
        {
            _watcher.EnableRaisingEvents = false;
            _watcher.Changed -= OnFileEvent;
            _watcher.Created -= OnFileEvent;
            _watcher.Renamed -= OnFileRenamed;
            _watcher.Deleted -= OnFileDeleted;
            _watcher.Dispose();
            _watcher = null;
        }
    }

    private void OnFileEvent(object sender, FileSystemEventArgs e) => ScheduleDebounce();

    private void OnFileRenamed(object sender, RenamedEventArgs e) => ScheduleDebounce();

    private void OnFileDeleted(object sender, FileSystemEventArgs e)
    {
        Publish(AiAgentStatusSnapshot.Idle);
    }

    private void ScheduleDebounce()
    {
        lock (_gate)
        {
            if (!_disposed)
            {
                _ = _debounceTimer.Change(200, Timeout.Infinite);
            }
        }
    }

    private void ReloadNow()
    {
        if (_disposed)
        {
            return;
        }

        string path;
        lock (_gate)
        {
            path = _statusFilePath;
        }

        if (!File.Exists(path))
        {
            Publish(AiAgentStatusSnapshot.Idle);
            return;
        }

        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                string json = File.ReadAllText(path);
                using JsonDocument doc = JsonDocument.Parse(json);
                JsonElement root = doc.RootElement;

                string rawStatus = root.TryGetProperty("status", out JsonElement sEl) && sEl.ValueKind == JsonValueKind.String
                    ? sEl.GetString() ?? "idle"
                    : "idle";
                AiAgentStatusKind kind = ParseStatus(rawStatus);

                string label = root.TryGetProperty("label", out JsonElement lEl) && lEl.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(lEl.GetString())
                    ? lEl.GetString()!.Trim()
                    : DefaultLabel(kind);

                string detail = root.TryGetProperty("detail", out JsonElement dEl) && dEl.ValueKind == JsonValueKind.String
                    ? dEl.GetString()?.Trim() ?? string.Empty
                    : string.Empty;

                string source = root.TryGetProperty("source", out JsonElement srcEl) && srcEl.ValueKind == JsonValueKind.String
                    ? srcEl.GetString()?.Trim() ?? string.Empty
                    : string.Empty;

                Publish(new AiAgentStatusSnapshot(kind, label, detail, source, DateTimeOffset.UtcNow));
                return;
            }
            catch (IOException)
            {
                Thread.Sleep(40);
            }
            catch (JsonException)
            {
                // Keep last valid snapshot on malformed JSON.
                return;
            }
            catch (UnauthorizedAccessException)
            {
                return;
            }
        }
    }

    private void Publish(AiAgentStatusSnapshot next)
    {
        bool changed;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            changed = next != _current;
            _current = next;
        }

        if (changed)
        {
            Changed?.Invoke(this, next);
        }
    }

    private static AiAgentStatusKind ParseStatus(string raw) => raw.Trim().ToUpperInvariant() switch
    {
        "RUNNING" or "BUSY" or "WORKING" or "THINKING" => AiAgentStatusKind.Running,
        "WAITING" or "INPUT" or "NEEDS_INPUT" or "BLOCKED" => AiAgentStatusKind.Waiting,
        "DONE" or "COMPLETED" or "READY" or "SUCCESS" => AiAgentStatusKind.Done,
        "ERROR" or "FAILED" => AiAgentStatusKind.Error,
        _ => AiAgentStatusKind.Idle,
    };

    private static string DefaultLabel(AiAgentStatusKind kind) => kind switch
    {
        AiAgentStatusKind.Running => "Running",
        AiAgentStatusKind.Waiting => "Waiting",
        AiAgentStatusKind.Done => "Done",
        AiAgentStatusKind.Error => "Error",
        _ => "Idle",
    };

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            DetachWatcherUnsafe();
        }

        _debounceTimer.Dispose();
    }
}
