## Track B — Detailed Implementation Plan

**Goal:** Upgrade the four existing daily-driver Runes to match the polish and depth of YASB, PixelPerch, Notchify, and NotchPixel while keeping Runic's **~0% idle CPU** scheduler, pure `net10.0` library boundaries, and unified Track A theme/popover system intact.

  


### 1. Project Placement & Boundaries


|                                                      |                                                                                                                                                                                                                                                                                                                                                                                                                       |                                                                                                                                            |
| ---------------------------------------------------- | --------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------ |
| **Layer**                                            | **Additions in Track B**                                                                                                                                                                                                                                                                                                                                                                                              | **Boundary Rule**                                                                                                                          |
| `Runic.Core` (`net10.0`)                             | Contracts & immutable snapshots: `IBrightnessService`, `IMicService`, `IBluetoothBatteryService`, `ISystemInfoService`, `IPowerActionService`, `IAudioEffectsService`, `ILyricsService`; expanded `IClipboardService` (text/links/images/files, pinning, categories) & `IFileShelfService` (metadata, sort, drag-out trigger)                                                                                         | Pure `net10.0`; zero Win32, WinRT, Core Audio, Registry, SkiaSharp, or WPF dependencies.                                                   |
| `Runic.Config` (`net10.0`)                           | Per-Rune settings schemas for new controls (`micMuteHotkey`, `persistToDisk` / DPAPI flag, `maxItems`, `enableLyrics`, `enableVisualizer`, `showCallTimer`, `audioEffectPreset`, `showProgressHairline`, `enableCoverGlow`, `enableHoverPreview`); consolidate `Animation.OpenDelayMs` / `HideDelayMs` with `General.OledHoverOnly`                                                                                   | Backward-compatible defaults for existing `config.json` files.                                                                             |
| `Runic.Platform.Win32` (`net10.0-windows10.0.22000`) | Event-driven implementations: `Win32BrightnessService`, `Win32MicService` (+ global hotkey via `RegisterHotKey`), `Win32BluetoothBatteryService`, `Win32SystemInfoService`, `Win32PowerActionService`, `Win32LyricsService` (cached HTTP fetch to LRCLIB), `ManagedAudioEffectsStub`, upgraded `Win32ClipboardService` (images/files/links + DPAPI encryption), upgraded `FileShelfService` + OLE `DoDragDrop` helper | All `CsWin32` (`allowMarshaling: false`), COM, WinRT, DPAPI, and HTTP logic stays here. Zero `POINT` or duplicates in `NativeMethods.txt`. |
| `Runic.Rendering` (`net10.0-windows10.0.22000`)      | Shared popover helpers for: search input row (`RequestTemporaryFocus`), filter chip tabs, thumbnail/icon rendering, compact horizontal slider (brightness/volume/seek), equalizer bar visualizer drawing, and album-art cover glow / gradient backdrop                                                                                                                                                                | Reuses Track A's `ThemeTokens`, `GradientPainter`, `CustomFontCache`, `VectorIconKit`, and `prcDirty` unioning.                            |
| `Runic.Modules` (`net10.0`)                          | Upgraded `SystemModule` (`runic.system`), `ClipboardModule` (`runic.clipboard`), `FileShelfModule` (`runic.fileshelf`), and `MediaPillModule` (`runic.media`) + optional Call Timer sub-pill state                                                                                                                                                                                                                    | Strict `Runic.Core`-only references; zero polling loops when `Suspended` or closed.                                                        |
| `Runic.App` (`net10.0-windows10.0.22000`)            | DI registrations, graceful service startup/disposal, Customizer settings controls for all new Track B options, and delay-control unification                                                                                                                                                                                                                                                                          | Preserves `RollForward=Major`, `NoWarn` (`CA1848;CA1873`), and lazy-loaded Customizer lifecycle.                                           |


### 2. Per-Rune Upgrade Specification

#### A. `runic.system` — Expanded OS Controls & Details

- **Display Brightness (**`IBrightnessService`**):**
  - Primary path: WMI (`WmiMonitorBrightness` / `WmiMonitorBrightnessMethods`) for internal laptop panels.
  - Fallback path: `dxva2` DDC/CI (`GetMonitorBrightness` / `SetMonitorBrightness`) for external monitors.
  - Graceful fallback: Hide the brightness slider automatically if the target monitor reports unsupported.
- **Global Mic Mute (**`IMicService`**):**
  - Core Audio default capture endpoint (`eCapture` / `IAudioEndpointVolume`) with `IAudioEndpointVolumeCallback` so external mute changes sync instantly.
  - Configurable global hotkey (default `Ctrl+Alt+M`) via `RegisterHotKey` on the message-only `HWND`, triggering a brief confirmation alert via `PriorityAlertQueue`.
- **Bluetooth / BLE Device Battery (**`IBluetoothBatteryService`**):**
  - Lightweight event-driven/low-frequency lookup (Windows PnP / `DEVPKEY_Bluetooth_Battery` or WinRT device watcher) listing connected headphones, mice, and controllers with battery %.
  - Emits transient `PriorityAlertQueue` alerts on device connect or low battery (default threshold `<= 20%`, deduped per device so it doesn't spam).
- **Quick-Action Tiles & System Details:**
  - Compact popover tiles: **Lock**, **Sleep**, **Restart**, **Shut Down** (with an inline two-click confirm guard for Restart/Shut Down), plus **System Theme** toggle (Dark/Light) and **Night Light** settings shortcut (`ms-settings:nightlight`).
  - Collapsible/compact **System Details** footer: OS build, system uptime, and CPU/RAM summary (`GlobalMemoryStatusEx`).

#### B. `runic.clipboard` — Full Clipboard Manager

- **Multi-Format Capture:**
  - Extend `Win32ClipboardService` (`WM_CLIPBOARDUPDATE`) to store **Text**, **Links** (HTTP/HTTPS URL detection), **Colors** (hex swatch detection), **Images** (PNG/BMP byte thumbnail capped in memory, e.g., max `2 MB` per entry / max `5` image entries), and **Files** (`CF_HDROP` path lists).
  - Continue skipping entries flagged `ExcludeClipboardContentFromMonitorProcessing` or `CanIncludeInClipboardHistory == 0`.
- **Pinning, Search & Category Filters:**
  - Add `IsPinned` toggle per entry; pinned items stay at the top and survive **Clear**.
  - Add category filter tabs: `All` · `Text` · `Links` · `Images` · `Files` · `Colors`.
  - Add a **Search** bar inside the popover using `IPopoverHost.RequestTemporaryFocus(true)` so typing filters immediately and closing restores prior foreground focus.
- **Drag-Out & Optional Encrypted Persistence:**
  - Support dragging text or file entries directly out of the popover into other apps via OLE `DoDragDrop`.
  - When `persistToDisk: true`, encrypt saved history with Windows **DPAPI** (`ProtectedData.Protect` with `DataProtectionScope.CurrentUser`) to `%APPDATA%\Runic\clipboard-history.bin` (still `persistToDisk: false` by default).

#### C. `runic.fileshelf` — Enhanced Drop Zone

- **Icons, Thumbnails & Count Badge:**
  - Render crisp file-type vector icons (and lazy cached image thumbnails for `.png`/`.jpg`/`.webp`/`.bmp`) per shelved item.
  - Show a subtle **count badge** on the bar icon when `Count > 0`.
- **Hover Preview & Popover Organization:**
  - Hovering the `runic.fileshelf` pill shows a lightweight read-only peek popover of shelved file names/count without stealing focus.
  - Clicking opens the full popover with **Search**, **Sort** (`Name`, `Type`, `Date Added`), **Open**, **Reveal in Explorer**, **Add File...** (UIPI fallback), **Remove**, and **Clear**.
- **Drag-In & Drag-Out (Paths Only):**
  - Keep paths-only storage (zero file copying). Add OLE `DoDragDrop` (`CF_HDROP`) so shelved files can be dragged straight out into Explorer, browsers, or chat apps.

#### D. `runic.media` — Sleek Player & Audio Suite

- **Collapsed Pill Polish:**
  - **Album-Art Cover Glow / Dynamic Gradient:** Extract one dominant accent color from cached album art bytes *once per track change* on a background thread (reuse the color-quantization helper from Track A's wallpaper extractor) and softly tint the pill border/background glow.
  - **Inline Progress Hairline:** Subtle 2px bottom progress edge inside the pill (updated on a low-cost timer only while playing and visible; `0 FPS` when paused or suspended).
- **Expanded Now Playing Popover:**
  - Larger song poster art, track/artist/album text, seek bar, **Previous / Play-Pause / Next**, and **Output Device Switcher** (reusing `IAudioService`).
  - **Audio Visualizer:** Compact animated bar spectrum fed by `IAudioSpectrumProvider`. While backed by `ManagedStub`, render a clean subtle idle baseline/state with zero fake CPU burn so a future native/Rust WASAPI FFT DLL drops in cleanly.
  - **LRCLIB Synced Lyrics (**`ILyricsService`**):** Lazy HTTP GET to `lrclib.net/api/get` using track title + artist + duration on track change (only when `enableLyrics: true` and popover is open or lyrics requested). Parse LRC timestamps, cache results locally per track key, and highlight the active lyric line while playing.
- **Global Mic & Call Timer:**
  - Optional live **Call Timer** readout (duration counter since `IPrivacyIndicatorService.IsMicrophoneInUse` turned true, paired with quick mic mute toggle).
- **Audio Modifications Slot (**`IAudioEffectsService`**):**
  - Clean preset selector interface (`Flat`, `Bass Boost`, `Vocal Clarity`, `Balanced`) wired as a `ManagedStub` so future custom DSP/EQ backends can attach without coupling UI code.

### 3. Track A Minor Polish Included in Track B

- **Delay Controls Unification:** Consolidate `Animation.OpenDelayMs` / `HideDelayMs` with `General.OledHoverOnly.RevealDelayMs` / `HideDelayMs` (or clearly bind/label them as one authoritative pair) so the Customizer doesn't show duplicate delay sliders.

### 4. Track B Verification Checklist (Windows 11)

1. **Build:** `dotnet build Runic\Runic.sln -c Debug -p:Platform=x64` — `0` errors, `0` warnings.
2. `runic.system`**:** Brightness slider (or graceful hide on unsupported external monitors), `Ctrl+Alt+M` global mic mute toggle + alert pulse, Bluetooth battery list (when devices are paired), two-click Restart/Shut Down confirmation guard, and System Details footer.
3. `runic.clipboard`**:** Copy text, URL, hex color, image, and file — test category filter tabs, Search typing + focus restore, Pin surviving Clear, drag-out, and confirm DPAPI file only writes when `persistToDisk: true`.
4. `runic.fileshelf`**:** Check count badge, hover peek preview, thumbnails/icons, Search + Sort (`Name` / `Type` / `Date Added`), and drag-out into Explorer/browser without copying files.
5. `runic.media`**:** Confirm album-art glow + inline progress hairline, Now Playing output switcher, visualizer stub graceful state, LRCLIB synced lyrics highlight on a known song, call timer when mic is active, and `IAudioEffectsService` preset selector.
6. **Idle CPU:** Confirm Task Manager drops back to **~0% CPU (**`0 FPS`**)** when popovers are closed and media is paused.

 