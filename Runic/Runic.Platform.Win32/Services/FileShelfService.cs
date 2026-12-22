using System.IO;
using Runic.Core.Contracts;

namespace Runic.Platform.Win32.Services;

/// <summary>
/// Lightweight in-memory file shelf storing validated file and directory paths only (zero copying).
/// Deduplicates entries case-insensitively and enforces a configurable maximum item count.
/// </summary>
public sealed class FileShelfService : IFileShelfService
{
    private readonly Lock _gate = new();
    private readonly List<FileShelfItem> _items = [];
    private int _maxItems = 25;

    public event EventHandler<IReadOnlyList<FileShelfItem>>? Changed;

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
            int clamped = Math.Clamp(value, 5, 100);
            IReadOnlyList<FileShelfItem>? snapshot = null;

            lock (_gate)
            {
                if (_maxItems == clamped)
                {
                    return;
                }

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

    public IReadOnlyList<FileShelfItem> Items
    {
        get
        {
            lock (_gate)
            {
                return [.. _items];
            }
        }
    }

    public bool AddPath(string path) => AddPaths([path]) > 0;

    public int AddPaths(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);

        int added = 0;
        IReadOnlyList<FileShelfItem>? snapshot = null;

        lock (_gate)
        {
            foreach (string rawPath in paths)
            {
                if (string.IsNullOrWhiteSpace(rawPath))
                {
                    continue;
                }

                string fullPath;
                try
                {
                    fullPath = Path.GetFullPath(rawPath.Trim());
                }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    continue;
                }

                bool isDirectory = Directory.Exists(fullPath);
                bool isFile = !isDirectory && File.Exists(fullPath);
                if (!isDirectory && !isFile)
                {
                    continue;
                }

                bool exists = false;
                for (int i = 0; i < _items.Count; i++)
                {
                    if (string.Equals(_items[i].FullPath, fullPath, StringComparison.OrdinalIgnoreCase))
                    {
                        exists = true;
                        break;
                    }
                }

                if (exists)
                {
                    continue;
                }

                string trimmed = fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string fileName = Path.GetFileName(trimmed);
                if (string.IsNullOrEmpty(fileName))
                {
                    fileName = fullPath;
                }

                string extension = isDirectory ? string.Empty : Path.GetExtension(trimmed).ToLowerInvariant();
                long fileSizeBytes = 0;
                if (isFile)
                {
                    try
                    {
                        fileSizeBytes = new FileInfo(fullPath).Length;
                    }
                    catch (IOException)
                    {
                        fileSizeBytes = 0;
                    }
                    catch (UnauthorizedAccessException)
                    {
                        fileSizeBytes = 0;
                    }
                }

                _items.Insert(0, new FileShelfItem(fullPath, fileName, isDirectory, DateTimeOffset.UtcNow, extension, fileSizeBytes));
                if (_items.Count > _maxItems)
                {
                    _items.RemoveRange(_maxItems, _items.Count - _maxItems);
                }

                added++;
            }

            if (added > 0)
            {
                snapshot = [.. _items];
            }
        }

        if (snapshot is not null)
        {
            Changed?.Invoke(this, snapshot);
        }

        return added;
    }

    public bool RemovePath(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
        {
            return false;
        }

        IReadOnlyList<FileShelfItem>? snapshot = null;
        lock (_gate)
        {
            for (int i = 0; i < _items.Count; i++)
            {
                if (string.Equals(_items[i].FullPath, fullPath, StringComparison.OrdinalIgnoreCase))
                {
                    _items.RemoveAt(i);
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

    public void Clear()
    {
        IReadOnlyList<FileShelfItem>? snapshot = null;
        lock (_gate)
        {
            if (_items.Count == 0)
            {
                return;
            }

            _items.Clear();
            snapshot = [];
        }

        Changed?.Invoke(this, snapshot);
    }

    public void Dispose()
    {
        // Pure in-memory service; nothing to dispose.
    }
}
