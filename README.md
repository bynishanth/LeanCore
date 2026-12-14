# LeanCore

> **🚧 Status: In Development** — Core 3-layer engine, Tier 1 OS Shield, translucent HUD pill, and 3-tab popover are implemented and tested; next-generation background freezing and app-group controls are actively planned below.

Ultra-lightweight native Windows 11 CPU & RAM workload optimizer written in C# (`.NET 8`, WinForms + Win32) with `< 20 MB` steady-state RAM working set and `< 0.3%` average CPU overhead.

## Implemented Architecture

- `src/LeanCore/Core/Shield/Tier1OsShield.cs` — Immutable OS shield protecting Session 0, `SYSTEM`/`SERVICE` accounts, `System32`/`SysWOW64`/`WinSxS`/`SystemApps`, Windows Defender, GPU/audio/network drivers, anti-cheat services, and active Core Audio streams.
- `src/LeanCore/Core/EcoQoS/` — **Layer 1:** Event-driven `SetWinEventHook` (`EVENT_SYSTEM_FOREGROUND`) tracker + automatic Windows Efficiency Mode (`SetProcessInformation` `ProcessPowerThrottling`) and priority scaling (`BelowNormal` / `Idle` for updaters), with instant foreground restore and persistent `Always EcoQoS` rules.
- `src/LeanCore/Core/Memory/RamTrimmerEngine.cs` — **Layer 2:** Pressure-triggered working set trimmer (`GlobalMemoryStatusEx` + `EmptyWorkingSet` / `SetProcessWorkingSetSizeEx`) strictly for idle/minimized Tier 2/3 apps with a 5-minute per-process cooldown.
- `src/LeanCore/Core/Watcher/OrphanBloatWatcher.cs` — **Layer 3:** Parent–Child orphan rules, idle headless Ghost-App detector (`>150 MB`, no window, no audio, `>10m`), Dry-Run default mode, and Anti-Respawn Loop Guard (halts termination after 2 respawns within 60s and falls back to EcoQoS).
- `src/LeanCore/UI/` — Translucent DWM frosted-glass `MiniPillForm` (`WS_EX_TOOLWINDOW`, `Ctrl+Shift+K` show/hide, `Ctrl+Shift+L` click-through lock), 3-tab `PopoverForm` (**Active Optimizations**, **Startup Auditor**, **Settings & Rules**), and `TrayApplicationContext`.
- `src/LeanCore/Services/` — Low-overhead Win32 process snapshotter, Core Audio session detector, config persistence (`%AppData%\LeanCore\config.json`), Startup Auditor (`HKCU`/`HKLM` Run + Startup folders), and Task Scheduler boot persistence.

## 🚧 Planned Improvements (In Development Roadmap)

These upgrades are designed to address real-world background CPU burn (e.g., multi-process browsers still consuming high CPU under `BelowNormal`/EcoQoS):

1. **Auto-Freeze Background Apps (`0%` CPU, Zero Lost Work):** Suspend (`NtSuspendProcess`) unused/minimized non-audio apps after a grace period so background CPU drops to `0.0%`, and resume (`NtResumeProcess`) instantaneously when focused.
2. **App-Group Aggregation:** Group multi-process apps (e.g., `chrome.exe`, `msedge.exe`, Electron apps) as a single logical entry with combined CPU/RAM totals and 1-click group Freeze / Throttle / End actions.
3. **Runaway Background Hog Alert:** Detect unfocused apps sustaining `> 15%` CPU for `20s+` and surface a 1-click `[Freeze] [End] [Ignore]` action.
4. **Deep Focus / Gaming Boost:** Temporarily freeze all non-essential background apps during full-screen games/apps or **Focus Boost**, then unfreeze automatically on exit.
5. **Graceful Close Before Force-Kill:** Send `WM_CLOSE` / `CloseMainWindow` first when ending user apps so browsers preserve open tabs without triggering crash-restore prompts.
6. **Thermal & Battery-Aware Profiles:** Tighten background freeze/throttle thresholds automatically when unplugged on battery or under sustained high CPU load.

## Build, Test & Publish

```powershell
# Run unit tests
dotnet test LeanCore.sln

# Publish single-file trimmed executable to .\dist\LeanCore.exe
.\publish.ps1
```

## Hotkeys

- `Ctrl + Shift + K` — Show / Hide translucent HUD pill
- `Ctrl + Shift + L` — Toggle click-through lock on the HUD pill
