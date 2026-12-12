# Implementation Plan: Phase 1 — Modern Dark UI Shell & Live Port Panel

## Section 1: Core Models, Color Palette & JSON Persistence
- [x] Add `SerialPortSettings` and serial parameter enums (`SerialParity`, `SerialStopBits`, `SerialHandshake`, `SerialLineEndingMode`).
- [x] Add `DeviceProfile` model keyed by `StableId`.
- [x] Add `PortColorPalette` with 12 WCAG-verified (>= 7:1 contrast on `#0E1014`) dark-theme colors and deterministic next-color assignment.
- [x] Add `IDeviceProfileStore` and `JsonDeviceProfileStore` with atomic file writes to `%AppData%\SerialWorkBench\devices.json`.

## Section 2: Windows Hot-Plug Detection
- [x] Implement `WindowsDeviceChangeMonitor` in `SerialWorkBench.Hardware` (`RegisterDeviceNotificationW` + `WM_DEVICECHANGE` hook with 250ms debounce).

## Section 3: Dark Fluent WPF UI & Advanced Settings Dialog
- [x] Build MVVM ViewModels (`MainViewModel`, `PortItemViewModel`, `PortSettingsViewModel`) using `CommunityToolkit.Mvvm`.
- [x] Build split-pane dark Fluent `MainWindow` with resizable left sidebar and right dark terminal shell (including full-line color readability preview for enabled ports).
- [x] Implement inline port card controls: ON/OFF toggle, color swatch picker popup (12 presets + custom hex), inline name editing, editable baud rate ComboBox, COM + chip badge with PnP details tooltip, and `⚙` settings button.
- [x] Implement `PortSettingsWindow` dialog for Data Bits, Parity, Stop Bits, Handshake, DTR/RTS, Line Ending Mode, and Auto-Reconnect.
- [x] Wire automatic JSON persistence whenever any port name, color, baud rate, toggle, or advanced setting changes.

## Section 4: Verification & Manual Testing
- [x] Add xUnit tests for `PortColorPalette` (including WCAG contrast checks) and `JsonDeviceProfileStore` (24/24 total passing).
- [x] Run `dotnet build` (0 warnings, 0 errors) and `dotnet test`.
- [x] Manual user verification confirmed (dark Fluent UI, hot-plugging, inline editing, color contrast, settings dialog, and restart persistence).
- [x] Pull Request review & merge (PR #8).
