using System.Text.Json.Serialization;
using Runic.Core.Models;
using System.Diagnostics.CodeAnalysis;

namespace Runic.Core.Plugins;

// Above the enum declaration containing Int, Float, String:
[SuppressMessage("Naming", "CA1720:Identifier contains type name",
    Justification = "Represents plugin JSON settings schema field kinds, matching the manifest contract.")]
public enum PluginSettingKind // (keep the existing enum name)
{
    Bool = 0,
    Int = 1,
    Float = 2,
    String = 3,
    Color = 4,
}

public sealed record PluginSettingDescriptor
{
    public string Key { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;

    [JsonConverter(typeof(JsonStringEnumConverter<PluginSettingKind>))]
    public PluginSettingKind Kind { get; init; } = PluginSettingKind.String;

    public string? DefaultValue { get; init; }
    public string? Description { get; init; }
    public double? Min { get; init; }
    public double? Max { get; init; }
    public double? Step { get; init; }
}

public sealed record PluginManifest
{
    public const int CurrentApiVersion = 1;

    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Version { get; init; } = "0.1.0";
    public string Author { get; init; } = "Unknown";
    public string Description { get; init; } = string.Empty;
    public string EntryAssembly { get; init; } = string.Empty;
    public string EntryType { get; init; } = string.Empty;

    [JsonConverter(typeof(JsonStringEnumConverter<LayoutZone>))]
    public LayoutZone DefaultZone { get; init; } = LayoutZone.Left;

    public int ApiVersion { get; init; } = CurrentApiVersion;
    public IReadOnlyList<PluginSettingDescriptor> SettingsSchema { get; init; } = [];
}

public enum PluginLoadStatus
{
    Discovered = 0,
    Loaded = 1,
    Faulted = 2,
    Unloaded = 3,
    Incompatible = 4,
}

public sealed record PluginInfo(
    PluginManifest Manifest,
    string DirectoryPath,
    PluginLoadStatus Status,
    string? ErrorMessage = null);

public interface IPluginLoader : IDisposable
{
    string PluginsDirectoryPath { get; }
    IReadOnlyList<PluginInfo> DiscoveredPlugins { get; }

    event EventHandler? PluginsChanged;

    Task<IReadOnlyList<PluginInfo>> ScanAndLoadAsync(CancellationToken cancellationToken = default);
    Task<PluginInfo?> ReloadPluginAsync(string pluginId, CancellationToken cancellationToken = default);
    Task UnloadPluginAsync(string pluginId, CancellationToken cancellationToken = default);
    Contracts.IRunicModule? CreateModuleInstance(string pluginId, out string? errorMessage);
    void ReportPluginFault(string pluginId, string errorMessage);
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    ReadCommentHandling = System.Text.Json.JsonCommentHandling.Skip,
    AllowTrailingCommas = true)]
[JsonSerializable(typeof(PluginManifest))]
public sealed partial class PluginManifestJsonContext : JsonSerializerContext;
