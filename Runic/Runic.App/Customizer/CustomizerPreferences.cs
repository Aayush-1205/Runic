using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Runic.App.Customizer;

internal sealed record CustomizerPreferences
{
    public string CustomizerTheme { get; init; } = "Stone Core";
    public string ModuleSettingsView { get; init; } = "Drawer";
    public bool LivePreviewExpanded { get; init; } = true;
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    WriteIndented = true,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true)]
[JsonSerializable(typeof(CustomizerPreferences))]
internal sealed partial class CustomizerPreferencesJsonContext : JsonSerializerContext;

internal static class CustomizerPreferencesStore
{
    private static readonly string PrefsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Runic",
        "customizer-prefs.json");

    public static CustomizerPreferences Load()
    {
        try
        {
            if (!File.Exists(PrefsPath))
            {
                return new CustomizerPreferences();
            }

            string json = File.ReadAllText(PrefsPath);
            CustomizerPreferences? parsed = JsonSerializer.Deserialize(
                json,
                CustomizerPreferencesJsonContext.Default.CustomizerPreferences);
            if (parsed is null)
            {
                return new CustomizerPreferences();
            }

            string theme = parsed.CustomizerTheme switch
            {
                "Light Parchment-Stone" => "Light Parchment-Stone",
                "Follow Bar Theme" => "Follow Bar Theme",
                _ => "Stone Core",
            };
            string settingsView = string.Equals(parsed.ModuleSettingsView, "Inline", StringComparison.OrdinalIgnoreCase)
                ? "Inline"
                : "Drawer";

            return parsed with
            {
                CustomizerTheme = theme,
                ModuleSettingsView = settingsView,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new CustomizerPreferences();
        }
    }

    public static void Save(CustomizerPreferences prefs)
    {
        ArgumentNullException.ThrowIfNull(prefs);
        try
        {
            string? dir = Path.GetDirectoryName(PrefsPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string json = JsonSerializer.Serialize(
                prefs,
                CustomizerPreferencesJsonContext.Default.CustomizerPreferences);
            File.WriteAllText(PrefsPath, json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Non-critical UI preference save failure.
        }
    }
}
