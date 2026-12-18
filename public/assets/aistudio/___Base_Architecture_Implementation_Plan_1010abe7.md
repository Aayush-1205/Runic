## Base Architecture Implementation Plan

**Goal:** Build a lightweight, rock-solid **Windows 11+ topbar foundation** using **C# / .NET + WPF host + Win32/DWM + SkiaSharp**, with zero feature bloat yet and clean interfaces so heavy modules can later be swapped to **Rust** `.dll` native libraries via P/Invoke.

### 1. Stack & Dependency Layering

- **Host & Runtime:** C# on modern .NET Desktop (e.g., .NET 8/9 `net8.0-windows` or newer LTS, `UseWPF=true`, `UseWindowsForms=false` unless needed for notify icon fallback).
- **Rendering Engine:** **SkiaSharp** (`SkiaSharp.Views.WPF` / GPU-backed surface with clean software fallback) for crisp rounded pills, spring morph animations, and custom glass/tint drawing.
- **Win32 & DWM Interop:** `Microsoft.Windows.CsWin32` (source-generated P/Invoke) or well-isolated hand-written `NativeMethods` wrappers—kept strictly inside the `Platform.Win32` project.
- **Configuration & DI:** `System.Text.Json` (with source generation or schema validation) + `Microsoft.Extensions.DependencyInjection` for wiring services and modules cleanly.
- **Logging:** Lightweight rolling file logger (e.g., Serilog minimal sink or custom async writer) so background hook failures are diagnosable without crashing the bar.

### 2. Solution & Folder Structure

Keeping the solution split into small, strict projects makes it easy for AI Studio to generate and modify one layer at a time without breaking others:

  


```
TopBar/
├── TopBar.Core/                # Pure contracts, models, state store, event bus (NO Win32/WPF deps)
│   ├── Contracts/              # ITopBarModule, IOverlaySurface, INativeEngine, IConfigService
│   ├── Models/                 # MonitorInfo, BarMode, LayoutZone, AlertItem, ThemeTokens
│   ├── State/                  # Central immutable/reactive state store + PriorityAlertQueue
│   └── Events/                 # Lightweight pub/sub event bus
│
├── TopBar.Platform.Win32/      # Isolated OS integration, hooks, DWM, AppBar, display/power listeners
│   ├── Interop/                # CsWin32 / NativeMethods wrappers
│   ├── Windowing/              # Layered window flags, WS_EX_TOOLWINDOW, hit-testing, click-through
│   ├── Dwm/                    # Rounded corners, Backdrop/Acrylic/Mica, border attributes
│   ├── AppBar/                 # Optional SHAppBarMessage top-edge screen reservation
│   ├── Hooks/                  # Foreground/fullscreen detector (SetWinEventHook), display/DPI/power
│   └── NativeBridge/           # Adapters implementing Core interfaces (ready to swap for Rust DLLs later)
│
├── TopBar.Rendering/           # SkiaSharp canvas, layout engine, theme token renderer, animation loop
│   ├── Scheduler/              # Zero-idle frame scheduler (0 FPS idle -> display Hz during animation)
│   ├── Layout/                 # Topbar zones (Left / Center / Right), floating pill vs docked bar
│   ├── Animation/              # Spring & easing physics primitives
│   └── Painting/               # Surface blur/tint fallback, rounded geometry, typography cache
│
├── TopBar.Config/              # JSON config loader, default generator, FileSystemWatcher hot-reload
│   ├── Schema/                 # BarConfig, ThemeConfig, ModuleToggleConfig
│   └── Defaults/               # Default Windows 11-styled dark/light token presets
│
├── TopBar.Modules/             # Future home for widgets (EMPTY skeleton + 1 dummy clock/pill test module)
│   └── DebugStatusModule/      # Minimal proof-of-life module verifying lifecycle & hover expansion
│
└── TopBar.App/                 # Entry point, DI bootstrap, tray icon, crash guard, multi-monitor manager
    ├── Hosting/                # WPF transparent window host + SkiaSharp surface bridge
    ├── Monitors/               # Per-monitor overlay lifecycle & DPI handling
    └── Diagnostics/            # Unhandled exception guards, FPS/RAM debug overlay toggle

```

### 3. The 6 Core Foundation Subsystems

1. **Shell Host & Multi-Monitor Overlay (**`TopBar.App` **+** `Platform.Win32`**)**
  - Creates a frameless, topmost, transparent window anchored to the top edge of the target monitor (primary, active-cursor, or all monitors).
  - Applies `WS_EX_TOOLWINDOW` (excluded from Alt+Tab) and `WS_EX_NOACTIVATE` (clicking a passive pill does not steal focus from the user's active game or app unless an input field is opened).
  - **Dynamic click-through:** Tracks pointer coordinates against active pill/panel bounds so transparent empty space passes clicks straight to windows underneath.
  - **Two anchor modes:** *Floating Overlay* (hover/pill style) and *Docked AppBar* (registers via `SHAppBarMessage` so maximized windows sit below the bar).
  - **Safe shutdown guarantee:** Always unregisters `AppBar` space on normal exit, crash, or `AppDomain.UnhandledException` so desktop space is never stuck reserved.
2. **Isolated OS Event & Hook Engine (**`TopBar.Platform.Win32/Hooks`**)**
  - Runs outside the UI paint loop and publishes throttled, immutable snapshots to `TopBar.Core`.
  - Foundation listeners:
    - **Fullscreen / Game Detector (**`SetWinEventHook`**):** Detects foreground window changes and compares bounds against the monitor rectangle to auto-hide the bar for fullscreen apps/games.
    - **Display & DPI Watcher (**`WM_DISPLAYCHANGE`**,** `WM_DPICHANGED`**):** Repositions/resizes bars cleanly on monitor plug/unplug, resolution changes, or wake from sleep.
    - **Power & Session Watcher:** Suspends timers/animations when the workstation locks, sleeps, or enters battery saver.
3. **Zero-Idle Frame & Animation Scheduler (**`TopBar.Rendering/Scheduler`**)**
  - Enforces **0 FPS rendering** when no animation, hover, drag, or active pulse is happening.
  - Switches to monitor-paced rendering during transitions (expand/collapse, hover highlight, alert slide-in), then automatically drops back to idle once spring velocities settle.
4. **Module Contract & Priority Alert Bus (**`TopBar.Core`**)**
  - `ITopBarModule` lifecycle contract: `Id`, `Zone` (`Left`/`Center`/`Right`), `Initialize()`, `OnSuspended()`, `OnResumed()`, `Measure()`, `Render()`, `OnPointerEvent()`, `Dispose()`.
  - `PriorityAlertQueue`: Allows temporary notifications or live activities to preempt idle content cleanly in the center zone with duration, priority level, and dismiss rules.
5. **Config & Theme Token Engine (**`TopBar.Config`**)**
  - Single JSON config file in `%APPDATA%/<AppName>/config.json` with `FileSystemWatcher` hot-reload (debounced) so bar height, anchor mode, OLED hover-only hide, spacing, colors, opacity, and animation stiffness can be tweaked live without recompiling.
  - Falls back safely to defaults on malformed JSON without crashing the bar.
6. **Future Rust** `.dll` **Swap Seams (**`INativeEngine`**)**
  - Define clean interfaces in `TopBar.Core` for future compute/hook-heavy subsystems (e.g., `IAudioSpectrumProvider`, `IScreenCaptureProvider`, `IHardwareSensorProvider`, `IFileConversionProvider`) with safe no-op/stub implementations in the base build so C# or Rust implementations can be dropped in later without touching UI code.

### 4. Phased Foundation Milestones

- **Phase 0 — Solution Scaffold & DI Bootstrap:** Create the 6 projects, logging, global exception handlers, single-instance mutex, and system tray exit/reload menu.
- **Phase 1 — Transparent Topbar Host & Win32 Plumbing:** Topmost click-through window, `WS_EX_TOOLWINDOW`/`WS_EX_NOACTIVATE`, DWM attributes, multi-monitor positioning, DPI scaling, and safe `AppBar` registration/cleanup.
- **Phase 2 — OS Lifecycle Hooks:** Fullscreen auto-hide (`SetWinEventHook`), display/DPI change recovery, and lock/sleep suspension.
- **Phase 3 — SkiaSharp Surface & Zero-Idle Scheduler:** Hardware-accelerated canvas, spring animation primitives, idle-to-active frame loop, and hit-test region sync with the Win32 click-through layer.
- **Phase 4 — Config Hot-Reload, Module Contract & Proof-of-Life:** JSON config + watcher, `ITopBarModule` host, `PriorityAlertQueue`, and a minimal `DebugStatusModule` (static clock + hover-expand test + RAM/FPS readout) to verify the whole pipeline end-to-end.

 