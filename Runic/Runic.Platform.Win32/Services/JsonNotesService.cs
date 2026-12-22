using System.IO;
using Runic.Core.Contracts;

namespace Runic.Platform.Win32.Services;

/// <summary>
/// Lightweight Markdown scratchpad persisted atomically with 400 ms debounced writes
/// to %APPDATA%\Runic\notes.md.
/// </summary>
public sealed class JsonNotesService : INotesService
{
    private readonly Lock _gate = new();
    private readonly Timer _saveTimer;
    private readonly string _filePath;
    private string _content = string.Empty;
    private int _maxLength = 8000;
    private bool _dirty;
    private bool _started;
    private bool _disposed;

    public string FilePath => _filePath;

    public string Content
    {
        get
        {
            lock (_gate)
            {
                return _content;
            }
        }
    }

    public int MaxLength
    {
        get
        {
            lock (_gate)
            {
                return _maxLength;
            }
        }
        set
        {
            lock (_gate)
            {
                _maxLength = Math.Clamp(value, 500, 64_000);
            }
        }
    }

    public event EventHandler<string>? Changed;

    public JsonNotesService()
    {
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Runic");
        _filePath = Path.Combine(dir, "notes.md");
        _saveTimer = new Timer(_ => SaveNow(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        string loaded;
        lock (_gate)
        {
            if (_started)
            {
                return;
            }

            _started = true;
            try
            {
                _content = File.Exists(_filePath) ? File.ReadAllText(_filePath) : string.Empty;
            }
            catch (IOException)
            {
                _content = string.Empty;
            }
            catch (UnauthorizedAccessException)
            {
                _content = string.Empty;
            }

            loaded = _content;
        }

        Changed?.Invoke(this, loaded);
    }

    public void UpdateContent(string text)
    {
        string normalized = text ?? string.Empty;
        lock (_gate)
        {
            if (normalized.Length > _maxLength)
            {
                normalized = normalized[.._maxLength];
            }

            if (string.Equals(_content, normalized, StringComparison.Ordinal))
            {
                return;
            }

            _content = normalized;
            _dirty = true;
            if (!_disposed)
            {
                _ = _saveTimer.Change(400, Timeout.Infinite);
            }
        }

        Changed?.Invoke(this, normalized);
    }

    public void SaveNow()
    {
        string toWrite;
        lock (_gate)
        {
            if (!_dirty)
            {
                return;
            }

            _dirty = false;
            toWrite = _content;
        }

        try
        {
            string? dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir))
            {
                _ = Directory.CreateDirectory(dir);
            }

            string tmp = _filePath + ".tmp";
            File.WriteAllText(tmp, toWrite);
            File.Move(tmp, _filePath, overwrite: true);
        }
        catch (IOException)
        {
            // Best-effort save.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort save.
        }
    }

    public void Dispose()
    {
        bool flush;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            flush = _dirty;
        }

        if (flush)
        {
            SaveNow();
        }

        _saveTimer.Dispose();
    }
}
