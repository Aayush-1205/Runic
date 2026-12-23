using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using Runic.Core.Contracts;

namespace Runic.Platform.Win32.Services;

/// <summary>
/// Manages pinned bookmarks for the Web Drawer Rune, caches favicons + extracted dominant tint colors
/// under %LocalAppData%\Runic\favicons\, and emits open-drawer requests for the lazy WPF mini drawer.
/// </summary>
public sealed class Win32WebDrawerService : IWebDrawerService, IDisposable
{
    private const int MaxFaviconBytes = 65_536;

    private readonly Lock _gate = new();
    private readonly string _faviconCacheDir;
    private readonly HttpClient _httpClient;
    private readonly HashSet<string> _inFlightHosts = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _failedHosts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string?> _tintByHost = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string?> _pathByHost = new(StringComparer.OrdinalIgnoreCase);
    private Func<byte[]?, (string AccentHex, string SurfaceTintHex)?>? _tintExtractor;
    private List<BookmarkEntry> _bookmarks = [];
    private bool _disposed;

    public IReadOnlyList<BookmarkEntry> Bookmarks
    {
        get
        {
            lock (_gate)
            {
                return [.. _bookmarks];
            }
        }
    }

    public event EventHandler<IReadOnlyList<BookmarkEntry>>? Changed;
    public event Action<string?>? DrawerOpenRequested;

    public Win32WebDrawerService()
    {
        _faviconCacheDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Runic",
            "favicons");
        _httpClient = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(4),
        };
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("RunicBar/1.0");
    }

    public void SetTintExtractor(Func<byte[]?, (string AccentHex, string SurfaceTintHex)?> extractor)
    {
        lock (_gate)
        {
            _tintExtractor = extractor;
        }
    }

    public void Configure(IReadOnlyList<BookmarkEntry> bookmarks)
    {
        List<BookmarkEntry> next = [];
        if (bookmarks is not null)
        {
            for (int i = 0; i < bookmarks.Count; i++)
            {
                if (!string.IsNullOrWhiteSpace(bookmarks[i].Url))
                {
                    next.Add(bookmarks[i]);
                }
            }
        }

        lock (_gate)
        {
            _bookmarks = next;
        }

        Changed?.Invoke(this, [.. next]);
    }

    public void AddBookmark(BookmarkEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (string.IsNullOrWhiteSpace(entry.Url))
        {
            return;
        }

        BookmarkEntry normalized = entry with
        {
            Id = string.IsNullOrWhiteSpace(entry.Id) ? Guid.NewGuid().ToString("N")[..10] : entry.Id.Trim(),
            Title = string.IsNullOrWhiteSpace(entry.Title) ? entry.Url.Trim() : entry.Title.Trim(),
            Url = NormalizeUrl(entry.Url),
            Category = string.IsNullOrWhiteSpace(entry.Category) ? "General" : entry.Category.Trim(),
            ColorHex = string.IsNullOrWhiteSpace(entry.ColorHex) ? null : entry.ColorHex.Trim(),
        };

        List<BookmarkEntry> snapshot;
        lock (_gate)
        {
            _bookmarks.Add(normalized);
            snapshot = [.. _bookmarks];
        }

        Changed?.Invoke(this, snapshot);
    }

    public void UpdateBookmark(BookmarkEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (string.IsNullOrWhiteSpace(entry.Id) || string.IsNullOrWhiteSpace(entry.Url))
        {
            return;
        }

        List<BookmarkEntry>? snapshot = null;
        lock (_gate)
        {
            for (int i = 0; i < _bookmarks.Count; i++)
            {
                if (string.Equals(_bookmarks[i].Id, entry.Id, StringComparison.OrdinalIgnoreCase))
                {
                    _bookmarks[i] = entry with
                    {
                        Title = string.IsNullOrWhiteSpace(entry.Title) ? entry.Url.Trim() : entry.Title.Trim(),
                        Url = NormalizeUrl(entry.Url),
                        Category = string.IsNullOrWhiteSpace(entry.Category) ? "General" : entry.Category.Trim(),
                        ColorHex = string.IsNullOrWhiteSpace(entry.ColorHex) ? null : entry.ColorHex.Trim(),
                    };
                    snapshot = [.. _bookmarks];
                    break;
                }
            }
        }

        if (snapshot is not null)
        {
            Changed?.Invoke(this, snapshot);
        }
    }

    public void RemoveBookmark(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return;
        }

        List<BookmarkEntry>? snapshot = null;
        lock (_gate)
        {
            int removed = _bookmarks.RemoveAll(b => string.Equals(b.Id, id, StringComparison.OrdinalIgnoreCase));
            if (removed > 0)
            {
                snapshot = [.. _bookmarks];
            }
        }

        if (snapshot is not null)
        {
            Changed?.Invoke(this, snapshot);
        }
    }

    public string? GetFaviconPath(string url)
    {
        string? host = TryGetPublicHost(url);
        if (host is null)
        {
            return null;
        }

        lock (_gate)
        {
            if (_pathByHost.TryGetValue(host, out string? cachedPath))
            {
                return cachedPath;
            }
        }

        string diskPath = BuildFaviconFilePath(host);
        if (File.Exists(diskPath))
        {
            string? tint = TryExtractTintFromFile(diskPath);
            lock (_gate)
            {
                _pathByHost[host] = diskPath;
                _tintByHost[host] = tint;
            }

            return diskPath;
        }

        QueueFaviconFetch(host);
        return null;
    }

    public string? GetFaviconTintHex(string url)
    {
        string? host = TryGetPublicHost(url);
        if (host is null)
        {
            return null;
        }

        lock (_gate)
        {
            if (_tintByHost.TryGetValue(host, out string? tint))
            {
                return tint;
            }
        }

        _ = GetFaviconPath(url);
        return null;
    }

    private void QueueFaviconFetch(string host)
    {
        lock (_gate)
        {
            if (_disposed || _failedHosts.Contains(host) || !_inFlightHosts.Add(host))
            {
                return;
            }
        }

        _ = Task.Run(() => FetchFaviconAsync(host));
    }

    private async Task FetchFaviconAsync(string host)
    {
        try
        {
            string fetchUrl = $"https://www.google.com/s2/favicons?domain={Uri.EscapeDataString(host)}&sz=64";
            using HttpResponseMessage response = await _httpClient.GetAsync(fetchUrl, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                MarkHostFailed(host);
                return;
            }

            if (response.Content.Headers.ContentLength is > MaxFaviconBytes)
            {
                MarkHostFailed(host);
                return;
            }

            byte[] bytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            if (bytes.Length == 0 || bytes.Length > MaxFaviconBytes)
            {
                MarkHostFailed(host);
                return;
            }

            _ = Directory.CreateDirectory(_faviconCacheDir);
            string diskPath = BuildFaviconFilePath(host);
            string tempPath = diskPath + ".tmp";
            await File.WriteAllBytesAsync(tempPath, bytes).ConfigureAwait(false);
            File.Move(tempPath, diskPath, overwrite: true);

            string? tint = TryExtractTintFromBytes(bytes);
            List<BookmarkEntry> snapshot;
            lock (_gate)
            {
                _pathByHost[host] = diskPath;
                _tintByHost[host] = tint;
                snapshot = [.. _bookmarks];
            }

            if (!_disposed)
            {
                Changed?.Invoke(this, snapshot);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException)
        {
            MarkHostFailed(host);
        }
        finally
        {
            lock (_gate)
            {
                _ = _inFlightHosts.Remove(host);
            }
        }
    }

    private void MarkHostFailed(string host)
    {
        lock (_gate)
        {
            _ = _failedHosts.Add(host);
        }
    }

    private string? TryExtractTintFromFile(string diskPath)
    {
        try
        {
            byte[] bytes = File.ReadAllBytes(diskPath);
            return TryExtractTintFromBytes(bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private string? TryExtractTintFromBytes(byte[] bytes)
    {
        Func<byte[]?, (string AccentHex, string SurfaceTintHex)?>? extractor;
        lock (_gate)
        {
            extractor = _tintExtractor;
        }

        if (extractor is null || bytes.Length == 0)
        {
            return null;
        }

        try
        {
            (string AccentHex, string SurfaceTintHex)? extracted = extractor(bytes);
            return extracted?.AccentHex;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            return null;
        }
    }

    private string BuildFaviconFilePath(string host)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(host.ToLowerInvariant()));
        string key = Convert.ToHexStringLower(hash.AsSpan(0, 10));
        return Path.Combine(_faviconCacheDir, key + ".png");
    }

    private static string? TryGetPublicHost(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        string candidate = NormalizeUrl(url);
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out Uri? uri))
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(uri.Host)
            || string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase)
            || string.Equals(uri.Host, "127.0.0.1", StringComparison.OrdinalIgnoreCase)
            || uri.Host.StartsWith("192.168.", StringComparison.Ordinal)
            || uri.Host.StartsWith("10.", StringComparison.Ordinal))
        {
            return null;
        }

        return uri.Host;
    }

    private static string NormalizeUrl(string raw)
    {
        string trimmed = raw.Trim();
        if (!trimmed.Contains("://", StringComparison.Ordinal))
        {
            return "https://" + trimmed;
        }

        return trimmed;
    }

    public bool OpenUrl(string url, out string? errorMessage)
    {
        errorMessage = null;
        if (string.IsNullOrWhiteSpace(url))
        {
            errorMessage = "URL is empty.";
            return false;
        }

        string trimmed = NormalizeUrl(url);
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri)
            || (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)))
        {
            errorMessage = "Only http/https URLs are supported.";
            return false;
        }

        try
        {
            _ = Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            errorMessage = ex.Message;
            return false;
        }
    }

    public void RequestOpenDrawer(string? url = null) => DrawerOpenRequested?.Invoke(url);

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

        _httpClient.Dispose();
    }
}

/// <summary>
/// Stores switchable app/folder/URL shortcut presets and launches entries safely via the Windows shell.
/// </summary>
public sealed class Win32AppLauncherService : IAppLauncherService
{
    private readonly Lock _gate = new();
    private List<LauncherPreset> _presets = [];
    private string _activePresetId = string.Empty;

    public IReadOnlyList<LauncherPreset> Presets
    {
        get
        {
            lock (_gate)
            {
                return [.. _presets];
            }
        }
    }

    public string ActivePresetId
    {
        get
        {
            lock (_gate)
            {
                return _activePresetId;
            }
        }
    }

    public event EventHandler<string>? ActivePresetChanged;
    public event EventHandler<IReadOnlyList<LauncherPreset>>? PresetsChanged;

    public void Configure(IReadOnlyList<LauncherPreset> presets, string? activePresetId)
    {
        List<LauncherPreset> nextPresets = presets is not null ? [.. presets] : [];
        string nextActive = activePresetId?.Trim() ?? string.Empty;
        if (nextPresets.Count > 0 && !nextPresets.Exists(p => string.Equals(p.Id, nextActive, StringComparison.OrdinalIgnoreCase)))
        {
            nextActive = nextPresets[0].Id;
        }

        lock (_gate)
        {
            _presets = nextPresets;
            _activePresetId = nextActive;
        }

        PresetsChanged?.Invoke(this, [.. nextPresets]);
        ActivePresetChanged?.Invoke(this, nextActive);
    }

    public void SelectPreset(string presetId)
    {
        if (string.IsNullOrWhiteSpace(presetId))
        {
            return;
        }

        bool changed = false;
        string resolved = presetId.Trim();
        lock (_gate)
        {
            for (int i = 0; i < _presets.Count; i++)
            {
                if (string.Equals(_presets[i].Id, resolved, StringComparison.OrdinalIgnoreCase))
                {
                    if (!string.Equals(_activePresetId, _presets[i].Id, StringComparison.Ordinal))
                    {
                        _activePresetId = _presets[i].Id;
                        resolved = _activePresetId;
                        changed = true;
                    }

                    break;
                }
            }
        }

        if (changed)
        {
            ActivePresetChanged?.Invoke(this, resolved);
        }
    }

    public bool Launch(LauncherEntry entry, out string? errorMessage)
    {
        ArgumentNullException.ThrowIfNull(entry);
        errorMessage = null;
        if (string.IsNullOrWhiteSpace(entry.Target))
        {
            errorMessage = "Shortcut target is empty.";
            return false;
        }

        try
        {
            _ = Process.Start(new ProcessStartInfo(entry.Target.Trim()) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            errorMessage = ex.Message;
            return false;
        }
    }
}
