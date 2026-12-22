## Track A — Detailed Implementation Plan

### 1. Project Placement & Boundaries


|                                                      |                                                                                                                                                                                                                                                                                                                                                                                                                                                                          |                                                                                                                                           |
| ---------------------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------ | ----------------------------------------------------------------------------------------------------------------------------------------- |
| **Layer**                                            | **Additions in Track A**                                                                                                                                                                                                                                                                                                                                                                                                                                                 | **Boundary Rule**                                                                                                                         |
| `Runic.Core` (`net10.0`)                             | Expanded `ThemeTokens` (gradients, blur mode, font family/path, corner radius, shadow/glow, nested sub-pill tokens), `BarShapeMode` enum, `LayoutPreset` & `PillGroup` models, `IWallpaperAccentService`, `IFontLibraryService`                                                                                                                                                                                                                                          | Pure `net10.0`; zero Win32, SkiaSharp, or WPF dependencies.                                                                               |
| `Runic.Config` (`net10.0`)                           | `shapeMode`, `layoutGroups` (`left`, `center`, `right` supporting grouped + standalone Runes), `animation` timing block (`openDelayMs`, `closeDelayMs`, `hoverExpandDurationMs`, `popoverTransitionMs`), `themePresetId`, custom gradient stops, `customFontPath`, saved user layout presets                                                                                                                                                                             | Backward-compatible migration: existing `layout.left`/`center`/`right` arrays auto-map into default groups if `layoutGroups` is absent.   |
| `Runic.Platform.Win32` (`net10.0-windows10.0.22000`) | `Win32WallpaperAccentService` (reads active wallpaper path via `IDesktopWallpaper` / `SPI_GETDESKWALLPAPER`, extracts dominant/accent color on a background thread when wallpaper changes via `WM_SETTINGCHANGE`), optional DWM composition blur helper for `Acrylic`/`Liquid Glass` modes, Windows accent color reader                                                                                                                                                  | Keeps all `CsWin32` (`allowMarshaling: false`) and Win32 calls isolated; zero `POINT` or duplicates in `NativeMethods.txt`.               |
| `Runic.Rendering` (`net10.0-windows10.0.22000`)      | `ThemeCatalog` (20 curated built-in themes), `BarShapePainter` (4 shape geometries including concave `TopNotch` ears), `GradientPainter` (multi-stop linear/radial bar & widget gradients), `CustomFontCache` (loads preset + uploaded `.ttf`/`.otf` via `SKTypeface.FromFile` with safe fallback), `VectorIconKit` (crisp SkiaSharp paths for common UI icons), updated `ZoneLayoutEngine` (supports nested `PillGroup`s & sub-pills), unified `PopoverRenderer` tokens | Shares one `ThemeTokens` snapshot across bar, nested sub-pills, and popovers. Keeps `prcDirty` unioning and 0-FPS idle settlement intact. |
| `Runic.App` (`net10.0-windows10.0.22000`)            | DI wiring for wallpaper accent & custom fonts, Customizer upgrades: **Shape & Presets** picker, **20-Theme Gallery** with live swatch cards, **Gradient Editor**, **Font Uploader** (`.ttf`/`.otf` copied to `%APPDATA%\Runic\fonts\`), **Timing & Delays** sliders, and **Group Organizer** for multi-island layouts                                                                                                                                                    | Keeps lazy-loaded WPF Customizer, `RollForward=Major`, `NoWarn` (`CA1848;CA1873`), and 0-FPS idle when closed.                            |


### 2. Core Track A Deliverables

#### A. Bar Shape Modes & Nested Multi-Island Layout

- `BarShapeMode`**:**
  1. `FloatingPill` — Single detached rounded pill centered at the top edge.
  2. `TopNotch` — Flush to `y = 0` with smooth concave outer shoulders/ears and rounded bottom corners (macOS-style notch geometry).
  3. `DockedBar` — Full-width edge-to-edge bar (works naturally with `DockedAppBar` work-area reservation).
  4. `SegmentedIslands` — Distinct rounded islands across `Left`, `Center`, and `Right` zones separated by transparent click-through desktop space, matching your reference screenshot.
- **Nested Pill Groups:** Within a zone, modules can either sit inside a shared **Island Group** (e.g., `CPU | GPU | RAM | Net | Vol | Mic | Power`) or as a **nested sub-pill** inside a group (like the rounded Focus Timer pill inside the right utility island).
- **Layout Presets:** Ship 4 built-in one-click presets (*Segmented Islands*, *Centered Notch*, *Minimal Right*, *Full Width Dock*) plus **Save Current Layout as Preset**.
- **Timing & Delay Controls:** Expose `openDelayMs`, `hideDelayMs`, `hoverExpandDurationMs`, `popoverTransitionMs`, plus `springStiffness` / `springDamping` / `springMass` and `respectSystemReducedMotion` in one clean **Motion & Delays** section.

#### B. 20 Built-In Themes, Gradients, Glass & Adaptive Wallpaper

- **20 Built-In Themes** (applied identically to bar, islands, widgets, popovers, and Customizer):
  1. `Obsidian` (pure deep black)
  2. `Graphite` (neutral dark slate)
  3. `Liquid Glass` (translucent sheen, bright specular hairline border, high blur/noise)
  4. `Acrylic Dark`
  5. `Acrylic Light`
  6. `Dark` (classic Runic default)
  7. `Light` (crisp frosted light)
  8. `Catppuccin Mocha`
  9. `Catppuccin Latte`
  10. `Nord`
  11. `Tokyo Night`
  12. `Rosé Pine`
  13. `Dracula`
  14. `Gruvbox Dark`
  15. `One Dark Pro`
  16. `Solarized Dark`
  17. `Midnight Blue`
  18. `Everforest`
  19. `Kanagawa`
  20. `Monochrome Slate`
- **Multi-Stop Gradients:** Optional `GradientSpec` (`enabled`, `angleDegrees`, `stops[]`) on both the **bar/island background** and **individual widget/sub-pill accents**.
- **Adaptive Wallpaper Color:** Toggle `followWallpaperAccent` (and optional `followWindowsAccent`). When the desktop wallpaper changes, sample a downscaled copy once on a background thread (k-means / quantized dominant vibrant color, clamped for readable text contrast) and update the active theme tokens cleanly with **0% ongoing CPU cost**.
- **Backdrop Blur & Opacity:** Opacity slider (`0.10..1.00`), border luminosity/width sliders, specular top-edge sheen toggle, and `BackdropMode` (`None`, `FrostedNoise`, `DwmAcrylic`, `DwmMica`).

#### C. Custom Fonts, Vector Icons & Unified Popover Design System

- **Custom Font Upload:** Built-in presets (`Segoe UI Variable Text`, `Cascadia Code`, `JetBrains Mono` if installed, `Inter` if installed, `Segoe UI`) plus an **Upload Font (**`.ttf`**/**`.otf`**)** button in the Customizer that copies the selected file into `%APPDATA%\Runic\fonts\`, registers it in `CustomFontCache`, and applies it live across the bar, widgets, and popovers (with automatic fallback to `Segoe UI Variable Text` if a file is missing/corrupt).
- **Unified** `VectorIconKit`**:** Consistent SkiaSharp vector glyphs (`SKPath`) for clock, calendar, volume/mute, network, battery, mic, camera, power, pin, search, play/pause/skip, and chevrons so Runes look crisp at 100%, 125%, and 150%+ DPI without font-glyph mismatches.
- **Unified Popover Design System:** `PopoverRenderer` reads the exact same `ThemeTokens`, `GradientSpec`, `CustomFontCache`, corner radius, hairline border, and `BackdropMode` as the main bar, so switching themes or fonts updates every popover immediately.

#### D. Runic Customizer Upgrades

- **Layout & Presets tab:** Bar shape selector (4 visual cards), layout preset dropdown + Save Preset, and group-aware Left / Center / Right organizer.
- **Theme Gallery tab:** Visual 20-theme swatch grid, custom theme color pickers, gradient stop editor, opacity/blur/border sliders, and wallpaper/Windows accent toggles.
- **Typography tab:** Font preset dropdown, **Upload Custom Font (**`.ttf`**/**`.otf`**)**, base font size, and tabular numerals toggle.
- **Motion & Delays tab:** `openDelayMs`, `hideDelayMs`, `hoverExpandDurationMs`, `popoverTransitionMs`, spring sliders, and `respectSystemReducedMotion`.

 