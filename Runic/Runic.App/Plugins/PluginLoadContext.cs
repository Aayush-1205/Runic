using System.Reflection;
using System.Runtime.Loader;

namespace Runic.App.Plugins;

/// <summary>
/// Collectible <see cref="AssemblyLoadContext"/> isolating each external Rune plugin's
/// dependencies while sharing <c>Runic.Core</c> from <see cref="AssemblyLoadContext.Default"/>
/// so <c>IRunicModule</c> type identity matches across host and plugin boundaries.
/// </summary>
internal sealed class PluginLoadContext : AssemblyLoadContext
{
    private readonly AssemblyDependencyResolver _resolver;

    public PluginLoadContext(string pluginId, string pluginAssemblyPath)
        : base($"Runic.Plugin.{pluginId}", isCollectible: true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginAssemblyPath);
        _resolver = new AssemblyDependencyResolver(pluginAssemblyPath);
    }

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        if (string.Equals(assemblyName.Name, "Runic.Core", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string? resolvedPath = _resolver.ResolveAssemblyToPath(assemblyName);
        if (resolvedPath is not null)
        {
            return LoadFromAssemblyPath(resolvedPath);
        }

        return null;
    }

    protected override nint LoadUnmanagedDll(string unmanagedDllName)
    {
        string? libraryPath = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
        if (libraryPath is not null)
        {
            return LoadUnmanagedDllFromPath(libraryPath);
        }

        return nint.Zero;
    }
}
