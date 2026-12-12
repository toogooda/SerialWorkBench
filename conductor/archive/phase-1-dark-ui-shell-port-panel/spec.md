# Track Spec: Phase 1 — Modern Dark UI Shell & Live Port Panel

## Goal
Build the modern dark Fluent WPF + WPF-UI main window with a resizable left port control sidebar, instant Windows USB hot-plug detection (`WM_DEVICECHANGE`), inline per-port controls (On/Off toggle, high-contrast color swatch picker, inline rename, baud rate selector, COM + chip badge with PnP tooltip, gear button to Advanced Serial Settings dialog), and JSON profile persistence keyed by each device's 3-tier `StableId`.

## Deliverables
1. **Core Models & Persistence** (`SerialWorkBench.Core`):
   - `SerialPortSettings` (baud rate, data bits, parity, stop bits, handshake, DTR/RTS, line ending mode, auto-reconnect).
   - `DeviceProfile` keyed by `StableId`.
   - `PortColorPalette` curated for dark-theme full-line readability (~7:1+ contrast on `#121212`).
   - `JsonDeviceProfileStore` saving to `%AppData%\SerialWorkBench\devices.json`.
2. **Hot-Plug Monitor** (`SerialWorkBench.Hardware`):
   - `WindowsDeviceChangeMonitor` listening to `WM_DEVICECHANGE` with debounce for instant plug/unplug updates.
3. **Dark Fluent UI** (`SerialWorkBench.App`):
   - Split-pane `MainWindow` (left port sidebar + draggable splitter + right dark terminal color-preview pane).
   - Inline port cards with Power toggle, Color swatch picker popup, editable Name, Baud dropdown, COM/chip badge + tooltip, and Settings gear button.
   - `PortSettingsWindow` modal dialog for less-common serial parameters.
4. **Tests** (`SerialWorkBench.Tests`):
   - Unit tests for `PortColorPalette` and `JsonDeviceProfileStore`.
