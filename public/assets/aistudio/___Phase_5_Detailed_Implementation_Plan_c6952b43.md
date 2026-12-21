## Phase 5 Detailed Implementation Plan

**Goal:** Build the reusable OS data services and a lightweight native popover panel host so every upcoming Rune (Media, Volume/Network/Battery, Clock/Calendar, Clipboard, File Shelf) and the future **Runic Customizer** app plug into one clean, event-driven foundation without duplicating Win32 or windowing code.

 

### 1. Project Placement & Boundaries


|                                                      |                                                                                                                                                                                                   |                                                                                                                                                                |
| ---------------------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | -------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| **Layer**                                            | **Additions in Phase 5**                                                                                                                                                                          | **Strict Rule**                                                                                                                                                |
| `Runic.Core` (`net10.0`)                             | `IMediaService`, `IAudioService`, `IBatteryService`, `INetworkService`, `IPrivacyIndicatorService`, `IPopoverHost`, `IPopoverContent`, immutable snapshot records                                 | Zero Win32, WinRT, Registry, SkiaSharp, or WPF dependencies.                                                                                                   |
| `Runic.Config` (`net10.0`)                           | `layout.left`, `layout.center`, `layout.right` ordered module-ID arrays + popover placement/animation defaults                                                                                    | Backward-compatible with existing `%APPDATA%\Runic\config.json` (auto-populates defaults when missing).                                                        |
| `Runic.Platform.Win32` (`net10.0-windows10.0.22000`) | Event-driven implementations for all 5 OS services + `LayeredPopoverWindow` (native Win32 `HWND` using `UpdateLayeredWindowIndirect`) + outside-click / `Esc` dismissal + `RequestTemporaryFocus` | Keeps all `CsWin32` (`allowMarshaling: false`), WinRT SMTC, Core Audio COM, and Registry calls isolated here. No `POINT` or duplicates in `NativeMethods.txt`. |
| `Runic.Rendering` (`net10.0-windows10.0.22000`)      | `PopoverRenderer` (rounded glass card, hairline border, shadow apron, `SpringTrack` open/close scale-and-fade, `prcDirty` union tracking)                                                         | Shares `ThemeTokens`, cached `SKTypeface`, and tabular numerals with the topbar.                                                                               |
| `Runic.Modules` (`net10.0`)                          | Minimal read-only popover snapshot view inside `DebugStatusModule`                                                                                                                                | Still **no** full feature widgets yet—strictly a proof-of-life harness for Phase 5.                                                                            |
| `Runic.App` (`net10.0-windows10.0.22000`)            | DI registrations, graceful service startup/teardown, tray menu **Test Popover** action, and layout-zone ordering wired from `RunicConfig.Layout`                                                  | Preserves `RollForward=Major`, `NoWarn` (`CA1848;CA1873`), and single-instance shutdown order.                                                                 |


### 2. Shared OS Service Layer (Event-Driven, Graceful Fallbacks)

1. `IMediaService` **(Windows SMTC):**
  - Uses `Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager`.
  - Exposes immutable `MediaSnapshot`: `IsAvailable`, `HasSession`, `Title`, `Artist`, `AlbumTitle`, `PlaybackState`, `Position`, `Duration`, `AppId`, and lazy-loaded album art bytes (`byte[]?` cached per track key so repeated reads don't re-decode streams).
  - Subscribes to `CurrentSessionChanged`, `MediaPropertiesChanged`, `PlaybackInfoChanged`, and `TimelinePropertiesChanged` (no polling loop; position advances client-side only while playing and visible).
  - Commands: `PlayPauseAsync()`, `NextAsync()`, `PreviousAsync()`, `SeekAsync(TimeSpan)`.
  - Graceful fallback: If SMTC throws or no media player is active, returns `MediaSnapshot.Empty` without logging spam.
2. `IAudioService` **(Core Audio):**
  - Uses COM `IMMDeviceEnumerator` + `IAudioEndpointVolume` + `IMMNotificationClient` (for default-device and endpoint-list change notifications) + `IAudioEndpointVolumeCallback` (for external volume/mute changes, e.g., keyboard volume keys).
  - Exposes `AudioSnapshot`: `IsAvailable`, `VolumeScalar` (`0.0f..1.0f`), `IsMuted`, `ActiveDeviceId`, `ActiveDeviceName`, and `IReadOnlyList<AudioDeviceInfo> OutputDevices`.
  - Commands: `SetVolume(float scalar)`, `ToggleMute()`, `SetDefaultOutputDevice(string deviceId)` (via `IPolicyConfig` COM helper if supported, failing cleanly if unavailable on a specific Windows build).
3. `IBatteryService` **(Power Status):**
  - Uses `GetSystemPowerStatus` + existing Phase 2 power-setting notifications (`GUID_ACDC_POWER_SOURCE` / `GUID_BATTERY_PERCENTAGE_REMAINING`).
  - Exposes `BatterySnapshot`: `HasBattery`, `Percentage` (`0..100`), `IsCharging`, `IsOnAcPower`, `EstimatedRemaining`.
  - On desktops without a battery, `HasBattery = false` so future Runes hide the battery icon automatically.
4. `INetworkService` **(Connectivity & Interface):**
  - Uses `NetworkInformation.NetworkStatusChanged` (or `NotifyIpInterfaceChange` / `NetworkChange`) to avoid tight polling.
  - Exposes `NetworkSnapshot`: `State` (`Disconnected`, `Ethernet`, `Wifi`, `Other`), `HasInternetAccess`, `InterfaceName`, optional `Ssid`, and `SignalStrength` (`0..100` when Wi-Fi is available and permitted).
5. `IPrivacyIndicatorService` **(Mic / Camera Activity):**
  - Monitors Windows 11 `CapabilityAccessManager\ConsentStore\microphone` and `webcam` (both standard and `NonPackaged` subkeys) for active `LastUsedTimeStop == 0` entries.
  - Uses lightweight registry change notifications (`RegNotifyChangeKeyValue`) or a slow debounced fallback timer (only while the bar isn't `Suspended`) rather than rapid polling.
  - Exposes `PrivacySnapshot`: `IsMicrophoneInUse`, `IsCameraInUse`, and `IReadOnlyList<string> ActiveApps`.

### 3. Native Popover / Expanded Panel Host (`IPopoverHost`)

- **Dedicated Native Win32** `HWND` **(**`LayeredPopoverWindow`**):**
  - Same `WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_TOPMOST` + `UpdateLayeredWindowIndirect` (`prcDirty`) pipeline as the topbar.
  - Created lazily (or kept hidden with **0 FPS** when closed) so closed popovers consume minimal memory and zero CPU.
  - **Single active popover rule:** Opening a popover for Module B smoothly dismisses Module A's popover first.
- **Smart Monitor-Clamped Positioning:**
  - Anchors below the requesting module's physical screen rect with a configurable gap (`popoverGapDip`, default `6 DIP`).
  - Clamps horizontally and vertically inside the target monitor's `rcWork` (not `rcMonitor`) using that monitor's exact DPI scale so edge modules never clip off-screen.
- **Open / Close Animation:**
  - Drives height/opacity/Y-offset via the existing `SpringTrack` physics and `ZeroIdleRenderScheduler` (drops straight back to `0 FPS` idle once settled or closed).
  - Honors `respectSystemReducedMotion` by snapping immediately.
- **Dismissal & Controlled Focus Elevation:**
  - **Outside click:** While a popover is open *only*, registers a lightweight dismissal check (low-level mouse hook `WH_MOUSE_LL` or foreground-window change) that closes the popover if the user clicks outside both the popover and the triggering pill—immediately unhooked when closed.
  - `Esc` **key &** `RequestTemporaryFocus(bool)`**:** Default popovers stay `WS_EX_NOACTIVATE` (no focus steal). When an interactive popover requests typing focus, it clears `WS_EX_NOACTIVATE`, saves `GetForegroundWindow()`, accepts keyboard input + `Esc` dismiss, and restores `WS_EX_NOACTIVATE` + prior foreground focus upon closing.

### 4. Customizer-Ready Config Schema Extension (`Runic.Config`)

Add a `layout` block to `%APPDATA%\Runic\config.json` (keeping `modules.enabled` supported for backward compatibility):

  


```json
"layout": {
  "left": [],
  "center": ["debug.status"],
  "right": []
},
"popover": {
  "gapDip": 6,
  "cornerRadiusDip": 14,
  "paddingDip": 14,
  "maxWidthDip": 360,
  "maxHeightDip": 480,
  "closeOnOutsideClick": true
}

```

When the upcoming **Runic Customizer** app is built, dragging a Rune between zones or reordering it simply updates `layout.left` / `center` / `right` in `config.json`, which hot-reloads live in ~200 ms.

 

### 5. Phase 5 Verification Milestones

1. **Clean Build:** `dotnet build Runic.sln -c Debug -p:Platform=x64` — 0 errors, 0 warnings under `TreatWarningsAsErrors=true`.
2. **OS Service Snapshot Check:** Tray → **Test Popover** (or clicking `DebugStatusModule`) opens the themed popover showing live Media, Audio, Battery, Network, and Privacy snapshots without throwing on missing hardware (e.g., no battery on desktop, no media playing).
3. **Live Event Updates:** Change Windows volume with keyboard keys, play/pause a browser/Spotify track, or toggle Wi-Fi — the open popover updates without polling lag.
4. **Clamping & Multi-DPI:** Anchor/open the popover near the left/right edges of the screen — it stays cleanly inside `rcWork`.
5. **Dismissal & Focus:** Clicking outside or pressing `Esc` closes the popover cleanly and returns the scheduler to `0 FPS` idle; passive mode preserves Notepad caret focus.
6. **Clean Config Migration:** Existing `config.json` without `layout`/`popover` loads cleanly with defaults, and changing `layout` order hot-reloads module placement.

 