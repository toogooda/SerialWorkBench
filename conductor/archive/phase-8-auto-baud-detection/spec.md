# Track Spec: Phase 8 — Standard-Rate Auto-Baud Detection

## Goal
Automatically detect standard UART baud rates on the first incoming message(s) for brand-new devices (default `Auto` for any new device passing the Device Filter) and whenever a user selects `Auto` in the inline Baud Rate dropdown (overriding any previously saved baud rate until locked again), without resetting the MCU or dumping garbled bytes to the terminal.

## Deliverables
1. **Core Scorer & Detector State Machine** (`SerialWorkBench.Core/Serial/`):
   - `SerialPortSettings.AutoBaudPending` persisted flag (defaults to `true` for newly discovered devices and whenever user selects `Auto`; cleared to `false` once 3s verification locks or user manually picks a numeric baud rate).
   - `AsciiBaudScorer` evaluating printable ASCII ratio, ANSI escape tolerance, alphanumeric count, single-byte repetition, and fast-fail on framing errors / NULs / invalid high bytes.
   - `AutoBaudDetector` state machine (`Probing` -> `Verifying (3s)` -> `Locked` / `Exhausted`):
     - Tests standard rates in priority order (`115200`, `9600`, `57600`, `38400`, `19200`, `230400`, `460800`, `921600`, `74880`, `4800`) for up to **2 passes**.
     - On clean ASCII match: immediately replays captured clean burst to the terminal and streams live while running a **3-second sanity watch** (`Verifying`); if garbage appears during those 3 seconds (e.g., ESP32/ESP8266 ROM banner switching to firmware baud), unlocks and keeps probing!
     - After 3 seconds clean: locks, replaces `Auto` with the confirmed baud rate, and saves to `devices.json`.
2. **Hardware Live Baud Switching** (`SerialWorkBench.Hardware`):
   - `TrySwitchBaudRate` on `ISerialSessionManager` / `SerialPortSessionManager` updating `SerialPort.BaudRate` + `DiscardInBuffer()` without toggling DTR/RTS.
   - `FramingErrorReceived` event hooked to `SerialPort.ErrorReceived` (`SerialError.Frame` / `SerialError.RXParity`).
3. **App UI Integration & Version 1.1.0** (`SerialWorkBench.App`):
   - `Auto` option at the top of the inline Baud Rate ComboBox.
   - Cyan `AUTO-BAUD` card pill while probing/verifying, transitioning to `LIVE` and saving the discovered baud rate to `devices.json` after 3s verification.
   - Version bumped to `1.1.0` in `Directory.Build.props`.
4. **Tests** (`SerialWorkBench.Tests`):
   - Unit tests for `AsciiBaudScorer` and `AutoBaudDetector` (including 3s verification pass, ESP ROM→firmware unlock mid-verify, 2-pass wrap-around, and binary exhaustion).
