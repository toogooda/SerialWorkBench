# SerialWorkBench

[![Latest Release](https://img.shields.io/github/v/release/toogooda/SerialWorkBench?style=flat-square&color=34D399)](https://github.com/toogooda/SerialWorkBench/releases/latest)
[![License: GPL v3](https://img.shields.io/badge/License-GPLv3-60A5FA?style=flat-square)](LICENSE)
[![Platform: Windows](https://img.shields.io/badge/Platform-Windows%2010%20%2F%2011-22D3EE?style=flat-square)](https://github.com/toogooda/SerialWorkBench/releases/latest)
[![.NET 10](https://img.shields.io/badge/.NET-10.0-C084FC?style=flat-square)](https://dotnet.microsoft.com/download/dotnet/10.0)

<img width="1288" height="1417" alt="image" src="https://github.com/user-attachments/assets/2036b46f-3bad-40a6-869c-31fac3b6ea12" />


A modern, dark-themed **.NET 10 (WPF + WPF-UI)** Windows serial terminal for embedded and hardware developers monitoring **multiple microcontrollers simultaneously**.

## Download & Install (Windows)

Download the latest self-contained Windows installer (`.msi`) from **[GitHub Releases](https://github.com/toogooda/SerialWorkBench/releases/latest)**.

- **Per-user install** — no Administrator/UAC prompt required.
- **Self-contained** — no separate .NET runtime installation needed.
- **Seamless upgrades** — newer MSI versions install cleanly over existing versions while preserving your saved device profiles, colors, and filters.
- **Windows SmartScreen note**: Because this is an indie open-source installer without a paid code-signing certificate, Windows SmartScreen may prompt on first run—click **More info → Run anyway**, or build directly from source below.

## Key Features
- **Interleaved Live-Line Terminal**: Displays output from multiple COM ports inline, color-coded per device, updating concurrent open lines character-by-character in the order each line started (with a configurable 512-character Runaway Line Guard).
- **Auto-Detect Baud Rate**: New devices default to `Auto`, sweeping standard UART rates (`115200` down to `4800`), verifying clean ASCII output over a 3-second sanity window, and locking in + saving the detected baud rate automatically.
- **Per-Port Inline Controls**: Toggle ports ON/OFF, assign high-contrast dark-theme colors, rename devices inline, switch baud rates, visually Mute/Solo ports without disconnecting, and tweak advanced serial settings (data bits, parity, stop bits, flow control, DTR/RTS, line endings).
- **Interactive Device Filter**: Separate modeless **Device Filter** window to filter out non-serial clutter (Bluetooth SPP, Intel AMT/SOL, modems, ACPI, or lab instruments) using live rules and per-device overrides.
- **3-Tier Hardware Identity & Auto-Reconnect**: Tracks USB devices across COM port changes via unique USB serial numbers, physical USB location paths, and chip-type fallbacks (CH340, FTDI, CP210x, ST-LINK, ESP32), with offline/waiting cards, moved-port profile adoption, and one-click `Pause All` / `Resume`.
- **Auto-Release for Firmware Flashing**: Lightweight Win32 Flasher Watcher (zero-config, 0% CPU when idle) + local Named Pipe (`\\.\pipe\SerialWorkBench`) and optional PlatformIO pre/post-upload hook (`tools/platformio/serialworkbench_hook.py`) so uploads never fail with `Access Denied`.
- **Built-In MCP Server for AI Agents**: Localhost MCP server (`127.0.0.1:47291`, configurable port) + resilient headless `--mcp-bridge` `stdio` proxy so Antigravity, Claude Code, Cursor, VS Code Copilot, Windsurf, Codex, or Gemini CLI can monitor filtered ports, search the full in-memory scrollback buffer, sleep at 0% CPU via `wait_for_text`, and even launch SerialWorkBench (after asking permission)—without ever dropping tools when you open, close, or restart SerialWorkBench.
- **Terminal Filtering, Drag-Selection & Daily Rolling Logs**: Live `Filter... (Ctrl+F)` with System-color match highlighting, click-and-drag multi-line whole-row selection (with viewport-edge auto-scroll), selection & on-screen context preservation across device visibility toggles and filter clears (`×`/`Esc`), continuous daily log files (`SerialWorkBench_YYYY-MM-DD.log`) with midnight rollover, `Time` / `+Δms` / `Time+Δ` timestamp modes, font zoom, and non-overlapping dark scrollbars.

## AI Agent Integration (Built-In MCP Server)

SerialWorkBench lets any MCP-compatible AI coding agent debug multi-microcontroller serial output right alongside you—without opening COM ports directly or blocking firmware flashes.

### Quick Setup
1. Open SerialWorkBench and click the **`⚙`** gear icon next to **MCP Server** in the bottom-left sidebar.
2. Click **Copy AI Setup Prompt** (easiest—paste straight into your AI chat) or **Copy Config** to configure the recommended resilient bridge (`SerialWorkBench.App.exe --mcp-bridge`).
3. Toggle **MCP Server** ON (**Grey** = Off/Blocked safeguard, **Green** = Ready, steady **Red** = Actively in use). Connected AI clients appear automatically with a live bot badge in the bottom status bar.

> **Why `--mcp-bridge`?** SerialWorkBench is a desktop UI app you open and close whenever you want. The tiny headless `--mcp-bridge` proxy stays alive for your IDE session (0% CPU, zero console window) so your AI tools **never detach** when SerialWorkBench is closed or restarted, automatically track your configured port, and gracefully ask you before launching SerialWorkBench if it isn't open.

### Available MCP Tools (8 Tools)
| Tool | What It Does |
| :--- | :--- |
| **`list_devices`** | Lists devices passing your **Device Filter** (names, COM ports, baud, live states, `latest_line_id`). |
| **`set_device_connection`** | Connects/disconnects a filtered port or switches baud (`Auto` or numeric); respects `FLASHING` & `Pause All`. |
| **`get_terminal_lines`** | Reads the latest window lines or incremental updates (`since_line_id`), with optional `respect_ui_filters`. |
| **`search_terminal`** | Searches the full in-memory scrollback buffer (substring or regex) with optional `context_lines`. |
| **`wait_for_text`** | Sleeps at 0% CPU until a target string/regex arrives (e.g. `"Reboot"`), with sliding `capture_after_lines` silence timer and explicit `after_capture_stop_reason`. |
| **`set_session_filter`** | Hides noisy devices for the AI's session without changing your UI Eye icons. |
| **`get_activity_summary`** | Lightweight new-line check per device without pulling raw text. |
| **`launch_serialworkbench`** | Launches SerialWorkBench when closed (skill instructs AI to **ask permission first**; respects the Grey/OFF toggle safeguard). |

See [docs/mcp/SKILL.md](docs/mcp/SKILL.md) (also served live at `http://127.0.0.1:47291/skill.md`) for the full universal AI skill playbook.

## Building & Running from Source
```powershell
dotnet build SerialWorkBench.sln
dotnet test SerialWorkBench.sln
dotnet run --project src/SerialWorkBench.App
```

## Building a Versioned Windows MSI Installer
SerialWorkBench uses `WixToolset.Sdk` (restored automatically via NuGet — no external WiX install required) to package a self-contained `win-x64` per-user MSI (no Admin/UAC prompt required) with Start Menu & Desktop shortcuts and seamless in-place upgrades over existing versions without manual uninstalling:

```powershell
# Uses <Version> from Directory.Build.props (e.g. dist\SerialWorkBench-1.2.0-win-x64.msi)
.\scripts\build-msi.ps1

# Or specify a new version number (upgrades cleanly over older/same versions):
.\scripts\build-msi.ps1 -Version 1.2.1
```

## Specification
See [docs/spec.md](docs/spec.md) for the full high-level specification and phased roadmap.

## Contributing
Contributions, hardware compatibility reports, and pull requests are welcome — see [CONTRIBUTING.md](CONTRIBUTING.md).

## License
Copyright © 2026 Andrew Toogood.

SerialWorkBench is free software: you can redistribute it and/or modify it under the terms of the **GNU General Public License v3.0** as published by the Free Software Foundation. See [LICENSE](LICENSE) for full details and [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) for third-party attributions.
