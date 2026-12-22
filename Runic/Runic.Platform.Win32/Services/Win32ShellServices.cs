using System.ComponentModel;
using System.Diagnostics;
using Runic.Core.Contracts;

namespace Runic.Platform.Win32.Services;

/// <summary>
/// Manages pinned bookmarks for the Web Drawer Rune and emits open-drawer requests for the lazy WPF mini drawer.
/// </summary>
public sealed class Win32WebDrawerService : IWebDrawerService
{
    private readonly Lock _gate = new();
    private List<BookmarkEntry> _bookmarks = [];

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

    public bool OpenUrl(string url, out string? errorMessage)
    {
        errorMessage = null;
        if (string.IsNullOrWhiteSpace(url))
        {
            errorMessage = "URL is empty.";
            return false;
        }

        string trimmed = url.Trim();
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
