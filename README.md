# SerialWorkBench

[![Latest Release](https://img.shields.io/github/v/release/toogooda/SerialWorkBench?style=flat-square&color=34D399)](https://github.com/toogooda/SerialWorkBench/releases/latest)
[![License: GPL v3](https://img.shields.io/badge/License-GPLv3-60A5FA?style=flat-square)](LICENSE)
[![Platform: Windows](https://img.shields.io/badge/Platform-Windows%2010%20%2F%2011-22D3EE?style=flat-square)](https://github.com/toogooda/SerialWorkBench/releases/latest)
[![.NET 10](https://img.shields.io/badge/.NET-10.0-C084FC?style=flat-square)](https://dotnet.microsoft.com/download/dotnet/10.0)

<img width="1822" height="945" alt="image" src="https://github.com/user-attachments/assets/d6bc086f-089f-450c-98d5-72202699a8b1" />

![SerialWorkBench Key Features](docs/assets/feature_tiles_grid.png)

A modern, dark-themed **.NET 10 (WPF + WPF-UI)** Windows serial terminal for embedded and hardware developers monitoring **multiple microcontrollers simultaneously**.

## Download & Install (Windows)

Download the latest self-contained Windows installer (`.msi`) from **[GitHub Releases](https://github.com/toogooda/SerialWorkBench/releases/latest)**.

- **Per-user install** — no Administrator/UAC prompt required.
- **Self-contained** — no separate .NET runtime installation needed.
- **Seamless upgrades** — newer MSI versions install cleanly over existing versions while preserving your saved device profiles, colors, and filters.

## Key Features
- **Interleaved Live-Line Terminal**: Displays output from multiple COM ports inline, color-coded per device, updating concurrent open lines character-by-character in the order each line started (with a configurable 512-character Runaway Line Guard).
- **Auto-Detect Baud Rate**: New devices default to `Auto`, sweeping standard UART rates (`115200` down to `4800`), verifying clean ASCII output over a 3-second sanity window, and locking in + saving the detected baud rate automatically.
- **Per-Port Inline Controls**: Toggle ports ON/OFF, assign high-contrast dark-theme colors, rename devices inline, switch baud rates, visually Mute/Solo ports without disconnecting, and tweak advanced serial settings (data bits, parity, stop bits, flow control, DTR/RTS, line endings).
- **Interactive Device Filter**: Separate modeless **Device Filter** window to filter out non-serial clutter (Bluetooth SPP, Intel AMT/SOL, modems, ACPI, or lab instruments) using live rules and per-device overrides.
- **3-Tier Hardware Identity & Auto-Reconnect**: Tracks USB devices across COM port changes via unique USB serial numbers, physical USB location paths, and chip-type fallbacks (CH340, FTDI, CP210x, ST-LINK, ESP32), with offline/waiting cards, moved-port profile adoption, and one-click `Pause All` / `Resume`.
- **Auto-Release for Firmware Flashing**: Lightweight Win32 Flasher Watcher (zero-config, 0% CPU when idle) + local Named Pipe (`\\.\pipe\SerialWorkBench`) and optional PlatformIO pre/post-upload hook (`tools/platformio/serialworkbench_hook.py`) so uploads never fail with `Access Denied`.
- **Built-In MCP Server for AI Agents**: Localhost Streamable HTTP MCP server (`http://127.0.0.1:47291/mcp`, configurable port) allowing Antigravity, Claude Code, Cursor, VS Code Copilot, or any MCP agent to list/connect filtered ports, read incremental lines (`since_line_id`), search the full in-memory scrollback buffer, and sleep at 0% CPU via `wait_for_text` until a string like `"Reboot"` arrives—with a Grey/Green/Red toggle button, live status bar AI badge, and one-click AI Setup Prompt + universal [SKILL.md](docs/mcp/SKILL.md).
- **Live Daily Rolling Logs & Timing Tools**: Continuous daily log files (`SerialWorkBench_YYYY-MM-DD.log`) with midnight rollover, live filter with System-color match highlighting (`Ctrl+F`), click-and-drag multi-line selection, `Time` / `+Δms` / `Time+Δ` timestamp modes, font zoom, and non-overlapping dark scrollbars.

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

## Contributing
Contributions, hardware compatibility reports, and pull requests are welcome — see [CONTRIBUTING.md](CONTRIBUTING.md).

## License
Copyright © 2026 Andrew Toogood.

SerialWorkBench is free software: you can redistribute it and/or modify it under the terms of the **GNU General Public License v3.0** as published by the Free Software Foundation. See [LICENSE](LICENSE) for full details and [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) for third-party attributions.
