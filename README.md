# SerialWorkBench

A modern, dark-themed **.NET 10 (WPF + WPF-UI)** Windows serial terminal for embedded and hardware developers monitoring **multiple microcontrollers simultaneously**.

## Key Features
- **Interleaved Live-Line Terminal**: Displays output from multiple COM ports inline, color-coded per device, updating concurrent open lines character-by-character in the order each line started.
- **Per-Port Inline Controls**: Toggle ports ON/OFF, assign high-contrast dark-theme colors, rename devices inline, switch baud rates, and tweak advanced serial settings (data bits, parity, stop bits, flow control, DTR/RTS).
- **Interactive Device Filter**: Separate settings window to filter out non-serial clutter (Bluetooth SPP, virtual ports, modems) using live rules and per-device overrides.
- **3-Tier Hardware Identity**: Tracks USB devices across COM port changes via unique USB serial numbers, physical USB location paths, and chip-type fallbacks (e.g., CH340, FTDI, CP210x, ESP32).
- **Receive-Only Focus & Safety**: Includes a configurable 512-character Runaway Line Guard and bounded scrollback for smooth multi-port streaming.

## Specification
See [docs/spec.md](docs/spec.md) for the full high-level specification and phased roadmap.
