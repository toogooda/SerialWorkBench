# Implementation Plan: Phase 8 — Standard-Rate Auto-Baud Detection

## Section 1: Core Auto-Baud Scorer & State Machine
- [x] Add `AutoBaudPending` (`bool`, default `false` on existing profiles; `true` for brand-new devices passing Device Filter and when user picks `Auto`) to `SerialPortSettings`.
- [x] Implement `AsciiBaudScorer` in `SerialWorkBench.Core/Serial/`.
- [x] Implement `AutoBaudDetector` state machine (`Probing` -> `Verifying (3s)` -> `Locked` / `Exhausted`) with 10-rate priority list, 2-pass sweep, clean burst replay, quiet-gap evaluation, and 3-second sanity check.

## Section 2: Hardware Live Baud Switch & Framing Errors
- [x] Add `FramingErrorReceived` event and `TrySwitchBaudRate(string deviceId, int newBaudRate)` to `ISerialSessionManager` and `SerialPortSessionManager` (updates `SerialPort.BaudRate` + `DiscardInBuffer()` without toggling DTR/RTS).

## Section 3: App UI Wiring & Version 1.1.0
- [x] Add `"Auto"` at the top of `PortItemViewModel.BaudRateOptions` (overriding any saved baud rate until locked) and expose `IsAutoBaudPending` / `AutoBaudBadgeText` / `IsAutoBaudBadgeVisible`.
- [x] Default brand-new devices passing the Device Filter to `AutoBaudPending = true` in `MainViewModel`.
- [x] Wire RX bytes, framing errors, and periodic quiet/3s-verify ticks through `AutoBaudDetector`: hold back garbage while `Probing`, display clean ASCII immediately while `Verifying (3s)`, unlock if garbage appears mid-verify, and switch `Auto` -> confirmed baud rate + persist to `devices.json` after 3s clean!
- [x] Add cyan `AUTO` / `VERIFY` card pill in `MainWindow.xaml` and bump `Directory.Build.props` to `1.1.0`.

## Section 4: Verification & Live Hardware Testing
- [x] Add xUnit tests in `AutoBaudDetectionTests.cs` covering `AsciiBaudScorer` and `AutoBaudDetector` (68/68 total tests passing).
- [x] Run `dotnet build` (0 warnings, 0 errors) and `dotnet test`.
- [x] Manual live hardware verification confirmed on `9600` (FTDI `COM7`) and `115200` (CH340 `COM16`/`COM17`) boards.
- [ ] Pull Request review & merge.
