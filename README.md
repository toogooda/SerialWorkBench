# SerialWorkBench

<img width="1822" height="945" alt="image" src="https://github.com/user-attachments/assets/d6bc086f-089f-450c-98d5-72202699a8b1" />

![SerialWorkBench Key Features](docs/assets/feature_tiles_grid.png)

A modern, dark-themed **.NET 10 (WPF + WPF-UI)** Windows serial terminal for embedded and hardware developers monitoring **multiple microcontrollers simultaneously**.

## Key Features
- **Interleaved Live-Line Terminal**: Displays output from multiple COM ports inline, color-coded per device, updating concurrent open lines character-by-character in the order each line started (with a configurable 512-character Runaway Line Guard).
- **Per-Port Inline Controls**: Toggle ports ON/OFF, assign high-contrast dark-theme colors, rename devices inline, switch baud rates, visually Mute/Solo ports without disconnecting, and tweak advanced serial settings (data bits, parity, stop bits, flow control, DTR/RTS, line endings).
- **Interactive Device Filter**: Separate modeless **Device Filter** window to filter out non-serial clutter (Bluetooth SPP, Intel AMT/SOL, modems, ACPI, or lab instruments) using live rules and per-device overrides.
- **3-Tier Hardware Identity & Auto-Reconnect**: Tracks USB devices across COM port changes via unique USB serial numbers, physical USB location paths, and chip-type fallbacks (CH340, FTDI, CP210x, ST-LINK, ESP32), with offline/waiting cards, moved-port profile adoption, and one-click `Pause All` / `Resume`.
- **Auto-Release for Firmware Flashing**: Lightweight Win32 Flasher Watcher (zero-config, 0% CPU when idle) + local Named Pipe (`\\.\pipe\SerialWorkBench`) and optional PlatformIO pre/post-upload hook (`tools/platformio/serialworkbench_hook.py`) so uploads never fail with `Access Denied`.
- **Live Daily Rolling Logs & Timing Tools**: Continuous daily log files (`SerialWorkBench_YYYY-MM-DD.log`) with midnight rollover, live search (`Ctrl+F`), `Time` / `+Δms` / `Time+Δ` timestamp modes, font zoom, and non-overlapping dark scrollbars.

## Building & Running from Source
```powershell
dotnet build SerialWorkBench.sln
dotnet test SerialWorkBench.sln
dotnet run --project src/SerialWorkBench.App
```

## Building a Versioned Windows MSI Installer
SerialWorkBench uses `WixToolset.Sdk` (restored automatically via NuGet — no external WiX install required) to package a self-contained `win-x64` per-user MSI (no Admin/UAC prompt required) with Start Menu & Desktop shortcuts and seamless in-place upgrades over existing versions without manual uninstalling:

```powershell
# Uses <Version> from Directory.Build.props (e.g. dist\SerialWorkBench-1.0.0-win-x64.msi)
.\scripts\build-msi.ps1

# Or specify a new version number (upgrades cleanly over older/same versions):
.\scripts\build-msi.ps1 -Version 1.0.1
```

## Specification
See [docs/spec.md](docs/spec.md) for the full high-level specification and phased roadmap.
