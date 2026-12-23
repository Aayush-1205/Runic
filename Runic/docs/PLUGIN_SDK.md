# Runic Plugin SDK (`apiVersion: 1`)

External Runes are pure `.NET 10` (`net10.0`) class libraries loaded dynamically from `%APPDATA%\Runic\plugins\<your-plugin>\` inside an isolated collectible `AssemblyLoadContext`.

## Folder Layout

```text
%APPDATA%\Runic\plugins\
└── my.plugin\
    ├── plugin.json
    ├── MyCompany.RunicPlugin.dll
    └── (optional plugin-only dependencies)
```

> **Important:** Do **not** ship `Runic.Core.dll` inside your plugin folder. Reference `Runic.Core` with `<Private>false</Private>` and `<ExcludeAssets>runtime</ExcludeAssets>` so type identity for `IRunicModule` matches the host.

## `plugin.json` Schema

| Field | Required | Type | Description |
| --- | --- | --- | --- |
| `id` | Yes | `string` | Unique Rune ID (must not collide with built-in IDs like `runic.clock`, `runic.system`, `runic.media`, or `debug.status`). |
| `name` | Yes | `string` | Display name shown in the Runic Customizer. |
| `version` | No | `string` | Semantic version string (default `"0.1.0"`). |
| `author` | No | `string` | Author label shown in the Customizer. |
| `description` | No | `string` | Short summary shown under the plugin name. |
| `entryAssembly` | Yes | `string` | Relative path to the entry `.dll` inside the plugin folder (path traversal is rejected). |
| `entryType` | Yes | `string` | Full type name of a concrete class implementing `Runic.Core.Contracts.IRunicModule`. |
| `defaultZone` | No | `"Left" \| "Center" \| "Right"` | Initial bar zone when enabled. |
| `apiVersion` | Yes | `int` | Must match the host API version (`1`). |
| `settingsSchema` | No | `array` | Optional descriptors used by the Customizer to generate settings controls automatically. |

### `settingsSchema` Entry Fields

| Field | Type | Notes |
| --- | --- | --- |
| `key` | `string` | Key passed in `IModuleContext.Settings`. |
| `label` | `string` | Control label in the Customizer. |
| `kind` | `"Bool" \| "Int" \| "Float" \| "String" \| "Color"` | Selects toggle, slider, text box, or hex color input. |
| `defaultValue` | `string?` | Default value serialized as a string (`CultureInfo.InvariantCulture`). |
| `description` | `string?` | Optional helper text for toggles. |
| `min`, `max`, `step` | `number?` | Optional bounds for `Int` / `Float` sliders. |

## Build & Install a Custom Plugin (Windows 11)

Build your `net10.0` class library project referencing `Runic.Core` (with `<Private>false</Private>` and `<ExcludeAssets>runtime</ExcludeAssets>`):

```powershell
dotnet build .\MyCompany.RunicPlugin\MyCompany.RunicPlugin.csproj -c Debug -p:Platform=x64
```

Copy the built folder contents and your `plugin.json` into `%APPDATA%\Runic\plugins\my.plugin\`:

```powershell
$dest = "$env:APPDATA\Runic\plugins\my.plugin"
New-Item -ItemType Directory -Force -Path $dest | Out-Null
Copy-Item ".\MyCompany.RunicPlugin\bin\x64\Debug\net10.0\*" $dest -Force
```

Then open **Runic Customizer → Layout & Runes**, click **Rescan Plugins**, enable your plugin, and drag it into any zone.

## Lifecycle & Safety Notes

- All plugin calls (`Initialize`, `Measure`, `Render`, `OnPointerEvent`, `DisposeAsync`) are wrapped in fault isolation. If a plugin throws, it is marked **Faulted** inside the Customizer and skipped without crashing Runic.
- Plugins may implement `IPopoverModule` in addition to `IRunicModule` to open a native themed popover on click.
- Constructors may be parameterless or request `Runic.Core` contract services (e.g., `IMediaService`, `IAudioService`, `INetworkService`, `IBatteryService`, `IPrivacyIndicatorService`, `IThemeProvider`).
- Primary plugin DLLs are loaded via `MemoryStream` into a collectible `AssemblyLoadContext`, so Windows does not lock your DLL while you rebuild and click **Rescan Plugins**.
