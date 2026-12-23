using System.IO;
using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Runic.Core.Contracts;
using Runic.Core.Plugins;

namespace Runic.App.Plugins;

/// <summary>
/// Scans %APPDATA%\Runic\plugins\&lt;folder&gt;\plugin.json, validates API compatibility and
/// directory confinement (preventing path traversal), loads each plugin in a collectible
/// <see cref="PluginLoadContext"/> without locking its DLL on disk, and isolates faults.
/// </summary>
public sealed class PluginLoaderService : IPluginLoader
{
    private const long MaxManifestBytes = 256 * 1024;
    private static readonly HashSet<string> ReservedBuiltInIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "runic.clock",
        "runic.volume",
        "runic.battery",
        "runic.system",
        "runic.media",
        "runic.activewindow",
        "runic.clipboard",
        "runic.fileshelf",
        "debug.status",
    };

    private readonly ILogger<PluginLoaderService> _logger;
    private readonly IServiceProvider _serviceProvider;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, LoadedPluginEntry> _entries = new(StringComparer.OrdinalIgnoreCase);

    private bool _disposed;

    public string PluginsDirectoryPath { get; }

    public IReadOnlyList<PluginInfo> DiscoveredPlugins
    {
        get
        {
            lock (_gate)
            {
                return [.. _entries.Values.Select(e => e.Info).OrderBy(p => p.Manifest.Name, StringComparer.OrdinalIgnoreCase)];
            }
        }
    }

    public event EventHandler? PluginsChanged;

    public PluginLoaderService(ILogger<PluginLoaderService> logger, IServiceProvider serviceProvider)
        : this(
            logger,
            serviceProvider,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Runic", "plugins"))
    {
    }

    public PluginLoaderService(
        ILogger<PluginLoaderService> logger,
        IServiceProvider serviceProvider,
        string pluginsDirectoryPath)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(serviceProvider);
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginsDirectoryPath);

        _logger = logger;
        _serviceProvider = serviceProvider;
        PluginsDirectoryPath = pluginsDirectoryPath;
    }

    public async Task<IReadOnlyList<PluginInfo>> ScanAndLoadAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Directory.CreateDirectory(PluginsDirectoryPath);

        // Unload all existing contexts first so rescan picks up rebuilt DLLs cleanly.
        UnloadAllContexts();

        string[] subdirs;
        try
        {
            subdirs = Directory.GetDirectories(PluginsDirectoryPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Failed enumerating plugins directory: {Path}", PluginsDirectoryPath);
            PluginsChanged?.Invoke(this, EventArgs.Empty);
            return [];
        }

        Dictionary<string, LoadedPluginEntry> next = new(StringComparer.OrdinalIgnoreCase);
        foreach (string dir in subdirs)
        {
            cancellationToken.ThrowIfCancellationRequested();

            string manifestPath = Path.Combine(dir, "plugin.json");
            if (!File.Exists(manifestPath))
            {
                continue;
            }

            LoadedPluginEntry entry = await LoadFromDirectoryAsync(dir, manifestPath, next, cancellationToken).ConfigureAwait(false);
            string key = string.IsNullOrWhiteSpace(entry.Info.Manifest.Id)
                ? $"invalid:{Path.GetFileName(dir)}"
                : entry.Info.Manifest.Id;

            if (!next.TryAdd(key, entry))
            {
                entry.UnloadContext();
                string dupKey = $"{key}.dup.{Guid.NewGuid():N}";
                next[dupKey] = entry with
                {
                    Info = entry.Info with
                    {
                        Status = PluginLoadStatus.Faulted,
                        ErrorMessage = $"Duplicate plugin id '{key}' already loaded.",
                    },
                };
            }
        }

        lock (_gate)
        {
            _entries.Clear();
            foreach (KeyValuePair<string, LoadedPluginEntry> kvp in next)
            {
                _entries[kvp.Key] = kvp.Value;
            }
        }

        IReadOnlyList<PluginInfo> snapshot = DiscoveredPlugins;
        _logger.LogInformation(
            "Plugin scan complete: {Total} discovered ({Loaded} loaded, {Faulted} faulted/incompatible).",
            snapshot.Count,
            snapshot.Count(p => p.Status == PluginLoadStatus.Loaded),
            snapshot.Count(p => p.Status is PluginLoadStatus.Faulted or PluginLoadStatus.Incompatible));

        PluginsChanged?.Invoke(this, EventArgs.Empty);
        return snapshot;
    }

    public async Task<PluginInfo?> ReloadPluginAsync(string pluginId, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (string.IsNullOrWhiteSpace(pluginId))
        {
            return null;
        }

        string? pluginDir;
        lock (_gate)
        {
            if (!_entries.TryGetValue(pluginId, out LoadedPluginEntry? existing))
            {
                return null;
            }

            pluginDir = existing.Info.DirectoryPath;
            existing.UnloadContext();
            _ = _entries.Remove(pluginId);
        }

        string manifestPath = Path.Combine(pluginDir, "plugin.json");
        if (!File.Exists(manifestPath))
        {
            PluginsChanged?.Invoke(this, EventArgs.Empty);
            return null;
        }

        Dictionary<string, LoadedPluginEntry> existingSnapshot;
        lock (_gate)
        {
            existingSnapshot = new(_entries, StringComparer.OrdinalIgnoreCase);
        }

        LoadedPluginEntry reloaded = await LoadFromDirectoryAsync(pluginDir, manifestPath, existingSnapshot, cancellationToken)
            .ConfigureAwait(false);

        lock (_gate)
        {
            _entries[pluginId] = reloaded;
        }

        PluginsChanged?.Invoke(this, EventArgs.Empty);
        return reloaded.Info;
    }

    public Task UnloadPluginAsync(string pluginId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(pluginId))
        {
            return Task.CompletedTask;
        }

        bool removed;
        lock (_gate)
        {
            if (_entries.TryGetValue(pluginId, out LoadedPluginEntry? existing))
            {
                existing.UnloadContext();
                _entries[pluginId] = existing with
                {
                    LoadContext = null,
                    EntryType = null,
                    Info = existing.Info with { Status = PluginLoadStatus.Unloaded },
                };
                removed = true;
            }
            else
            {
                removed = false;
            }
        }

        if (removed)
        {
            _logger.LogInformation("Plugin '{PluginId}' unloaded.", pluginId);
            PluginsChanged?.Invoke(this, EventArgs.Empty);
        }

        return Task.CompletedTask;
    }

    public IRunicModule? CreateModuleInstance(string pluginId, out string? errorMessage)
    {
        errorMessage = null;
        if (_disposed || string.IsNullOrWhiteSpace(pluginId))
        {
            return null;
        }

        Type? entryType;
        lock (_gate)
        {
            if (!_entries.TryGetValue(pluginId, out LoadedPluginEntry? entry)
                || entry.Info.Status != PluginLoadStatus.Loaded
                || entry.EntryType is null)
            {
                errorMessage = "Plugin is not loaded.";
                return null;
            }

            entryType = entry.EntryType;
        }

        try
        {
            IRunicModule? instance = InstantiateModule(entryType);
            if (instance is null)
            {
                errorMessage = $"Could not construct '{entryType.FullName}' (no matching constructor).";
                ReportPluginFault(pluginId, errorMessage);
                return null;
            }

            return instance is IPopoverModule popover
                ? new FaultIsolatedPopoverModule(instance, popover, pluginId, ReportPluginFault, _logger)
                : new FaultIsolatedModule(instance, pluginId, ReportPluginFault, _logger);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            errorMessage = $"Failed instantiating '{entryType.FullName}': {ex.Message}";
            _logger.LogError(ex, "Plugin '{PluginId}' failed during instantiation.", pluginId);
            ReportPluginFault(pluginId, errorMessage);
            return null;
        }
    }

    public void ReportPluginFault(string pluginId, string errorMessage)
    {
        if (string.IsNullOrWhiteSpace(pluginId))
        {
            return;
        }

        bool changed = false;
        lock (_gate)
        {
            if (_entries.TryGetValue(pluginId, out LoadedPluginEntry? entry)
                && entry.Info.Status != PluginLoadStatus.Faulted)
            {
                _entries[pluginId] = entry with
                {
                    Info = entry.Info with
                    {
                        Status = PluginLoadStatus.Faulted,
                        ErrorMessage = errorMessage,
                    },
                };
                changed = true;
            }
        }

        if (changed && !_disposed)
        {
            PluginsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private async Task<LoadedPluginEntry> LoadFromDirectoryAsync(
        string pluginDir,
        string manifestPath,
        IReadOnlyDictionary<string, LoadedPluginEntry> alreadyLoaded,
        CancellationToken cancellationToken)
    {
        string folderName = Path.GetFileName(pluginDir);
        PluginManifest fallbackManifest = new() { Id = folderName, Name = folderName };

        PluginManifest? manifest;
        try
        {
            FileInfo fileInfo = new(manifestPath);
            if (fileInfo.Length > MaxManifestBytes)
            {
                return FaultedEntry(fallbackManifest, pluginDir, "plugin.json exceeds maximum allowed size (256 KB).");
            }

            string json = await File.ReadAllTextAsync(manifestPath, cancellationToken).ConfigureAwait(false);
            manifest = JsonSerializer.Deserialize(json, PluginManifestJsonContext.Default.PluginManifest);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger.LogWarning(ex, "Failed reading plugin manifest in '{Dir}'.", pluginDir);
            return FaultedEntry(fallbackManifest, pluginDir, $"Invalid plugin.json: {ex.Message}");
        }

        if (manifest is null
            || string.IsNullOrWhiteSpace(manifest.Id)
            || string.IsNullOrWhiteSpace(manifest.Name)
            || string.IsNullOrWhiteSpace(manifest.EntryAssembly)
            || string.IsNullOrWhiteSpace(manifest.EntryType))
        {
            return FaultedEntry(manifest ?? fallbackManifest, pluginDir, "Manifest is missing required fields (id, name, entryAssembly, entryType).");
        }

        if (ReservedBuiltInIds.Contains(manifest.Id))
        {
            return FaultedEntry(manifest, pluginDir, $"Plugin id '{manifest.Id}' conflicts with a built-in Rune.");
        }

        if (alreadyLoaded.ContainsKey(manifest.Id))
        {
            return FaultedEntry(manifest, pluginDir, $"Duplicate plugin id '{manifest.Id}'.");
        }

        if (manifest.ApiVersion != PluginManifest.CurrentApiVersion)
        {
            return new LoadedPluginEntry(
                new PluginInfo(
                    manifest,
                    pluginDir,
                    PluginLoadStatus.Incompatible,
                    $"Requires API v{manifest.ApiVersion}, host supports v{PluginManifest.CurrentApiVersion}."),
                LoadContext: null,
                EntryType: null);
        }

        // Strict path-traversal guard: entryAssembly must resolve inside pluginDir.
        string rootPrefix = Path.GetFullPath(pluginDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        string resolvedEntryPath;
        try
        {
            resolvedEntryPath = Path.GetFullPath(Path.Combine(pluginDir, manifest.EntryAssembly));
        }
        catch (ArgumentException ex)
        {
            return FaultedEntry(manifest, pluginDir, $"Invalid entryAssembly path: {ex.Message}");
        }

        if (!resolvedEntryPath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return FaultedEntry(manifest, pluginDir, "Security violation: entryAssembly escapes plugin directory.");
        }

        if (!File.Exists(resolvedEntryPath))
        {
            return FaultedEntry(manifest, pluginDir, $"Entry assembly not found: {manifest.EntryAssembly}");
        }

        PluginLoadContext? loadContext = null;
        try
        {
            loadContext = new PluginLoadContext(manifest.Id, resolvedEntryPath);

            // Load primary DLL bytes via MemoryStream so Windows doesn't file-lock plugin DLLs during rebuilds.
            byte[] assemblyBytes = await File.ReadAllBytesAsync(resolvedEntryPath, cancellationToken).ConfigureAwait(false);
            using MemoryStream stream = new(assemblyBytes, writable: false);
            Assembly assembly = loadContext.LoadFromStream(stream);

            Type? entryType = assembly.GetType(manifest.EntryType, throwOnError: false);
            if (entryType is null)
            {
                loadContext.Unload();
                return FaultedEntry(manifest, pluginDir, $"Entry type '{manifest.EntryType}' not found in {manifest.EntryAssembly}.");
            }

            if (entryType.IsAbstract || !typeof(IRunicModule).IsAssignableFrom(entryType))
            {
                loadContext.Unload();
                return FaultedEntry(manifest, pluginDir, $"Entry type '{manifest.EntryType}' must be a concrete class implementing IRunicModule.");
            }

            return new LoadedPluginEntry(
                new PluginInfo(manifest, pluginDir, PluginLoadStatus.Loaded),
                loadContext,
                entryType);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            loadContext?.Unload();
            _logger.LogWarning(ex, "Failed loading plugin '{PluginId}' from '{Path}'.", manifest.Id, resolvedEntryPath);
            return FaultedEntry(manifest, pluginDir, $"Load failed: {ex.Message}");
        }
    }

    private IRunicModule? InstantiateModule(Type entryType)
    {
        ConstructorInfo[] ctors = entryType
            .GetConstructors(BindingFlags.Public | BindingFlags.Instance)
            .OrderByDescending(static c => c.GetParameters().Length)
            .ToArray();

        foreach (ConstructorInfo ctor in ctors)
        {
            ParameterInfo[] parameters = ctor.GetParameters();
            if (parameters.Length == 0)
            {
                return Activator.CreateInstance(entryType) as IRunicModule;
            }

            object?[] args = new object?[parameters.Length];
            bool allResolved = true;
            for (int i = 0; i < parameters.Length; i++)
            {
                Type paramType = parameters[i].ParameterType;
                // Only inject Runic.Core contracts (keeps internal Win32/WPF/Config types hidden from plugins).
                if (paramType.Assembly != typeof(IRunicModule).Assembly)
                {
                    allResolved = false;
                    break;
                }

                object? resolved = _serviceProvider.GetService(paramType);
                if (resolved is null)
                {
                    allResolved = false;
                    break;
                }

                args[i] = resolved;
            }

            if (allResolved)
            {
                return ctor.Invoke(args) as IRunicModule;
            }
        }

        return null;
    }

    private static LoadedPluginEntry FaultedEntry(PluginManifest manifest, string dir, string error) =>
        new(new PluginInfo(manifest, dir, PluginLoadStatus.Faulted, error), LoadContext: null, EntryType: null);

    private void UnloadAllContexts()
    {
        List<LoadedPluginEntry> toUnload;
        lock (_gate)
        {
            toUnload = [.. _entries.Values];
            _entries.Clear();
        }

        foreach (LoadedPluginEntry entry in toUnload)
        {
            entry.UnloadContext();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        UnloadAllContexts();
    }

    private sealed record LoadedPluginEntry(PluginInfo Info, PluginLoadContext? LoadContext, Type? EntryType)
    {
        public void UnloadContext()
        {
            LoadContext?.Unload();
        }
    }
}
