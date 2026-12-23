using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Runic.Core.Contracts;

namespace Runic.Platform.Win32.Services;

/// <summary>
/// Hybrid AI Agent status engine combining:
/// 1. Zero-polling FileSystemWatcher on %APPDATA%\Runic\agent-status.json supporting both
///    legacy single-object JSON and rich multi-task JSON arrays.
/// 2. Lightweight on-demand detection of active local IDEs and CLI coding agents
///    (VS Code, Cursor, Windsurf, Claude Code, Gemini CLI, Codex).
/// </summary>
public sealed class FileWatchAiAgentStatusService : IAiAgentStatusService
{
    private static readonly (string ProcessName, string ToolName, string Title, bool IsCliAgent)[] KnownAgentProcesses =
    [
        ("claude", "Claude Code", "Claude Code session", true),
        ("gemini", "Gemini CLI", "Gemini CLI session", true),
        ("codex", "Codex", "Codex CLI session", true),
        ("aider", "Aider", "Aider CLI session", true),
        ("goose", "Goose", "Goose CLI session", true),
        ("opencode", "OpenCode", "OpenCode CLI session", true),
        ("qwen", "Qwen Code", "Qwen CLI session", true),
        ("ollama", "Ollama", "Ollama local runtime", true),
        ("cursor", "Cursor", "Cursor IDE", false),
        ("windsurf", "Windsurf", "Windsurf IDE", false),
        ("code", "VS Code", "VS Code", false),
        ("zed", "Zed", "Zed Editor", false),
        ("antigravity", "Antigravity", "Antigravity IDE", false),
        ("trae", "Trae", "Trae IDE", false),
        ("kiro", "Kiro", "Kiro IDE", false),
        ("devin", "Devin", "Devin", false),
        ("lmstudio", "LM Studio", "LM Studio", false),
    ];

    private static readonly TimeSpan StaleTransientTaskAge = TimeSpan.FromHours(2);

    private readonly Lock _gate = new();
    private readonly Timer _debounceTimer;
    private readonly string _defaultPath;
    private readonly HashSet<string> _clearedTaskIds = new(StringComparer.OrdinalIgnoreCase);
    private FileSystemWatcher? _watcher;
    private string _statusFilePath;
    private bool _autoDetectEnabled = true;
    private List<AiAgentTaskEntry> _fileTasks = [];
    private List<AiAgentTaskEntry> _detectedTasks = [];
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

    public bool AutoDetectEnabled
    {
        get
        {
            lock (_gate)
            {
                return _autoDetectEnabled;
            }
        }
        set
        {
            bool changed;
            lock (_gate)
            {
                changed = _autoDetectEnabled != value;
                _autoDetectEnabled = value;
                if (!value)
                {
                    _detectedTasks = [];
                }
            }

            if (changed)
            {
                if (value && _started)
                {
                    RefreshDetected();
                }
                else
                {
                    RecomputeAndPublish();
                }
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
        RefreshDetected();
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

    public void ClearCompleted()
    {
        lock (_gate)
        {
            for (int i = 0; i < _fileTasks.Count; i++)
            {
                if (_fileTasks[i].Status == AiAgentStatusKind.Done)
                {
                    _ = _clearedTaskIds.Add(_fileTasks[i].Id);
                }
            }

            _ = _fileTasks.RemoveAll(t => t.Status == AiAgentStatusKind.Done);
        }

        RecomputeAndPublish();
    }

    public void RefreshDetected()
    {
        if (_disposed)
        {
            return;
        }

        bool enabled;
        lock (_gate)
        {
            enabled = _autoDetectEnabled;
        }

        if (!enabled)
        {
            lock (_gate)
            {
                _detectedTasks = [];
            }

            RecomputeAndPublish();
            return;
        }

        _ = Task.Run(() =>
        {
            if (_disposed)
            {
                return;
            }

            List<AiAgentTaskEntry> found = ScanLocalProcesses();
            lock (_gate)
            {
                if (_disposed || !_autoDetectEnabled)
                {
                    return;
                }

                _detectedTasks = found;
            }

            RecomputeAndPublish();
        });
    }

    private static List<AiAgentTaskEntry> ScanLocalProcesses()
    {
        List<AiAgentTaskEntry> result = [];
        DateTimeOffset now = DateTimeOffset.UtcNow;

        // Collect all matching processes per tool first so Electron GPU/renderer helpers
        // (empty MainWindowTitle) never shadow the real titled editor window(s).
        Dictionary<string, List<(string TargetName, string Title, bool IsCliAgent, string Folder, DateTimeOffset Started)>> byTool =
            new(StringComparer.OrdinalIgnoreCase);

        Process[]? processes = null;
        try
        {
            processes = Process.GetProcesses();
            for (int i = 0; i < processes.Length; i++)
            {
                Process proc = processes[i];
                string procName;
                try
                {
                    procName = proc.ProcessName;
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
                {
                    continue;
                }

                for (int j = 0; j < KnownAgentProcesses.Length; j++)
                {
                    (string targetName, string toolName, string title, bool isCliAgent) = KnownAgentProcesses[j];
                    if (!string.Equals(procName, targetName, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    DateTimeOffset started = now;
                    try
                    {
                        started = new DateTimeOffset(proc.StartTime.ToUniversalTime(), TimeSpan.Zero);
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
                    {
                        started = now;
                    }

                    string folder = string.Empty;
                    try
                    {
                        string winTitle = proc.MainWindowTitle;
                        if (!string.IsNullOrWhiteSpace(winTitle))
                        {
                            int dash = winTitle.LastIndexOf(" - ", StringComparison.Ordinal);
                            folder = dash > 0 ? winTitle[..dash].Trim() : winTitle.Trim();
                            if (folder.Length > 34)
                            {
                                folder = folder[..31] + "...";
                            }
                        }
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
                    {
                        folder = string.Empty;
                    }

                    if (!byTool.TryGetValue(toolName, out List<(string TargetName, string Title, bool IsCliAgent, string Folder, DateTimeOffset Started)>? list))
                    {
                        list = [];
                        byTool[toolName] = list;
                    }

                    list.Add((targetName, title, isCliAgent, folder, started));
                    break;
                }
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            // Safe fallback if process enumeration is blocked.
        }
        finally
        {
            if (processes is not null)
            {
                for (int i = 0; i < processes.Length; i++)
                {
                    processes[i].Dispose();
                }
            }
        }

        foreach (KeyValuePair<string, List<(string TargetName, string Title, bool IsCliAgent, string Folder, DateTimeOffset Started)>> kv in byTool)
        {
            string toolName = kv.Key;
            List<(string TargetName, string Title, bool IsCliAgent, string Folder, DateTimeOffset Started)> candidates = kv.Value;

            List<(string TargetName, string Title, bool IsCliAgent, string Folder, DateTimeOffset Started)> titled = [];
            HashSet<string> seenFolders = new(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < candidates.Count; i++)
            {
                if (!string.IsNullOrEmpty(candidates[i].Folder) && seenFolders.Add(candidates[i].Folder))
                {
                    titled.Add(candidates[i]);
                }
            }

            if (titled.Count > 0)
            {
                int limit = Math.Min(titled.Count, 3);
                for (int i = 0; i < limit; i++)
                {
                    var item = titled[i];
                    result.Add(new AiAgentTaskEntry(
                        Id: limit == 1 ? "auto:" + item.TargetName : $"auto:{item.TargetName}:{i}",
                        Title: item.Title,
                        ActionText: item.IsCliAgent ? "CLI process detected (no hook)" : "Editor running (no hook)",
                        WorkspaceFolder: item.Folder,
                        ToolName: toolName,
                        Status: item.IsCliAgent ? AiAgentStatusKind.Running : AiAgentStatusKind.Idle,
                        StartedAtUtc: item.Started,
                        UpdatedAtUtc: now));
                }
            }
            else if (candidates.Count > 0)
            {
                var item = candidates[0];
                result.Add(new AiAgentTaskEntry(
                    Id: "auto:" + item.TargetName,
                    Title: item.Title,
                    ActionText: item.IsCliAgent ? "CLI process detected (no hook)" : "Background process detected (no hook)",
                    WorkspaceFolder: string.Empty,
                    ToolName: toolName,
                    Status: item.IsCliAgent ? AiAgentStatusKind.Running : AiAgentStatusKind.Idle,
                    StartedAtUtc: item.Started,
                    UpdatedAtUtc: now));
            }
        }

        return result;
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
        lock (_gate)
        {
            _fileTasks = [];
            _clearedTaskIds.Clear();
        }

        RecomputeAndPublish();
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
            lock (_gate)
            {
                _fileTasks = [];
            }

            RecomputeAndPublish();
            return;
        }

        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                string json = File.ReadAllText(path).TrimStart('\uFEFF');
                using JsonDocument doc = JsonDocument.Parse(json);
                JsonElement root = doc.RootElement;
                DateTimeOffset now = DateTimeOffset.UtcNow;

                List<AiAgentTaskEntry> parsed = [];
                if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("tasks", out JsonElement tasksEl) && tasksEl.ValueKind == JsonValueKind.Array)
                {
                    int idx = 0;
                    foreach (JsonElement item in tasksEl.EnumerateArray())
                    {
                        if (item.ValueKind == JsonValueKind.Object)
                        {
                            parsed.Add(ParseTaskElement(item, string.Concat("task-", idx.ToString(System.Globalization.CultureInfo.InvariantCulture)), now));
                            idx++;
                        }
                    }
                }
                else if (root.ValueKind == JsonValueKind.Array)
                {
                    int idx = 0;
                    foreach (JsonElement item in root.EnumerateArray())
                    {
                        if (item.ValueKind == JsonValueKind.Object)
                        {
                            parsed.Add(ParseTaskElement(item, string.Concat("task-", idx.ToString(System.Globalization.CultureInfo.InvariantCulture)), now));
                            idx++;
                        }
                    }
                }
                else if (root.ValueKind == JsonValueKind.Object)
                {
                    AiAgentTaskEntry single = ParseTaskElement(root, "primary", now);
                    if (single.Status != AiAgentStatusKind.Idle || !string.IsNullOrWhiteSpace(single.ActionText))
                    {
                        parsed.Add(single);
                    }
                }

                lock (_gate)
                {
                    _fileTasks = parsed.FindAll(t =>
                    {
                        if (t.Status == AiAgentStatusKind.Done && _clearedTaskIds.Contains(t.Id))
                        {
                            return false;
                        }

                        if (t.Status is AiAgentStatusKind.Running or AiAgentStatusKind.Waiting
                            && (now - t.UpdatedAtUtc) > StaleTransientTaskAge)
                        {
                            return false;
                        }

                        return true;
                    });
                }

                RecomputeAndPublish();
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

    private static AiAgentTaskEntry ParseTaskElement(JsonElement el, string fallbackId, DateTimeOffset now)
    {
        string id = ReadString(el, "id") ?? fallbackId;
        string rawStatus = ReadString(el, "status") ?? "idle";
        AiAgentStatusKind kind = ParseStatus(rawStatus);
        string tool = ReadString(el, "tool") ?? ReadString(el, "source") ?? "Agent";
        string title = ReadString(el, "title") ?? ReadString(el, "label") ?? DefaultLabel(kind);
        string action = ReadString(el, "action") ?? ReadString(el, "prompt") ?? ReadString(el, "detail") ?? string.Empty;
        string folder = ReadString(el, "folder") ?? ReadString(el, "workspace") ?? string.Empty;

        DateTimeOffset updated = ReadTimestamp(el, "timestamp") ?? ReadTimestamp(el, "updatedAt") ?? now;
        DateTimeOffset started = ReadTimestamp(el, "startedAt") ?? updated;

        return new AiAgentTaskEntry(id, title, action, folder, tool, kind, started, updated);
    }

    private static string? ReadString(JsonElement el, string propertyName)
    {
        if (el.TryGetProperty(propertyName, out JsonElement prop) && prop.ValueKind == JsonValueKind.String)
        {
            string? val = prop.GetString();
            return string.IsNullOrWhiteSpace(val) ? null : val.Trim();
        }

        return null;
    }

    private static DateTimeOffset? ReadTimestamp(JsonElement el, string propertyName)
    {
        if (!el.TryGetProperty(propertyName, out JsonElement prop))
        {
            return null;
        }

        if (prop.ValueKind == JsonValueKind.String
            && DateTimeOffset.TryParse(
                prop.GetString(),
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal,
                out DateTimeOffset dto))
        {
            return dto.ToUniversalTime();
        }

        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt64(out long unix))
        {
            return unix > 10_000_000_000L
                ? DateTimeOffset.FromUnixTimeMilliseconds(unix)
                : DateTimeOffset.FromUnixTimeSeconds(unix);
        }

        return null;
    }

    private void RecomputeAndPublish()
    {
        AiAgentStatusSnapshot next;
        bool changed;

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            List<AiAgentTaskEntry> merged = [.. _fileTasks];
            // Avoid duplicating tools that already have explicit file-reported tasks.
            HashSet<string> fileTools = new(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < _fileTasks.Count; i++)
            {
                _ = fileTools.Add(_fileTasks[i].ToolName);
            }

            for (int i = 0; i < _detectedTasks.Count; i++)
            {
                if (!fileTools.Contains(_detectedTasks[i].ToolName))
                {
                    merged.Add(_detectedTasks[i]);
                }
            }

            // Sort priority: Waiting ("needs you") -> Error -> Running ("working") -> Done -> Idle
            merged.Sort(static (a, b) =>
            {
                int rankCompare = StatusRank(a.Status).CompareTo(StatusRank(b.Status));
                return rankCompare != 0 ? rankCompare : b.UpdatedAtUtc.CompareTo(a.UpdatedAtUtc);
            });

            if (merged.Count == 0)
            {
                next = AiAgentStatusSnapshot.Idle;
            }
            else
            {
                AiAgentTaskEntry primary = merged[0];
                next = new AiAgentStatusSnapshot(
                    primary.Status,
                    primary.Title,
                    primary.ActionText,
                    primary.ToolName,
                    primary.UpdatedAtUtc,
                    merged);
            }

            changed = !SnapshotsEqual(_current, next);
            _current = next;
        }

        if (changed)
        {
            Changed?.Invoke(this, next);
        }
    }

    private static bool SnapshotsEqual(AiAgentStatusSnapshot a, AiAgentStatusSnapshot b)
    {
        if (a.Status != b.Status || a.Label != b.Label || a.Detail != b.Detail || a.SourceName != b.SourceName)
        {
            return false;
        }

        IReadOnlyList<AiAgentTaskEntry> listA = a.TaskItems;
        IReadOnlyList<AiAgentTaskEntry> listB = b.TaskItems;
        if (listA.Count != listB.Count)
        {
            return false;
        }

        for (int i = 0; i < listA.Count; i++)
        {
            if (listA[i] != listB[i])
            {
                return false;
            }
        }

        return true;
    }

    private static int StatusRank(AiAgentStatusKind kind) => kind switch
    {
        AiAgentStatusKind.Waiting => 0,
        AiAgentStatusKind.Error => 1,
        AiAgentStatusKind.Running => 2,
        AiAgentStatusKind.Done => 3,
        _ => 4,
    };

    private static AiAgentStatusKind ParseStatus(string raw) => raw.Trim().ToUpperInvariant() switch
    {
        "RUNNING" or "BUSY" or "WORKING" or "THINKING" => AiAgentStatusKind.Running,
        "WAITING" or "INPUT" or "NEEDS_INPUT" or "NEEDS YOU" or "BLOCKED" => AiAgentStatusKind.Waiting,
        "DONE" or "COMPLETED" or "READY" or "SUCCESS" => AiAgentStatusKind.Done,
        "ERROR" or "FAILED" => AiAgentStatusKind.Error,
        _ => AiAgentStatusKind.Idle,
    };

    private static string DefaultLabel(AiAgentStatusKind kind) => kind switch
    {
        AiAgentStatusKind.Running => "Working",
        AiAgentStatusKind.Waiting => "Needs you",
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
