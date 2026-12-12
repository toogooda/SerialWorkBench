# Implementation Plan: Phase 3 — Multi-Port Serial Engine & Interleaved Live-Line Terminal

## Section 1: Interleaved Live-Line Engine (`SerialWorkBench.Core`)
- [x] Add `TerminalLineSnapshot`, `TerminalBatchDelta`, and `InterleavedTerminalEngine`.
- [x] Implement character-by-character concurrent in-place appending with `\r\n` coalescing, `LfOnly`/`CrOnly` modes, stateful UTF-8 decoding, ANSI CSI stripping, 512-char Runaway Line Guard, and bounded 50,000-line scrollback.
- [x] Add thread-safe `DrainDelta()` and `Clear()` plus live port label/color metadata updates.

## Section 2: Multi-Port Serial Reader (`SerialWorkBench.Hardware`)
- [x] Add `SerialConnectionState`, `SerialDataReceivedEventArgs`, `SerialPortStateChangedEventArgs`, `ISerialSessionManager`, and `SerialPortSessionManager`.
- [x] Implement dedicated background `Thread` per open port with `SerialPort.Read` (`ReadTimeout = 100ms`, `ReadBufferSize = 4096`) to avoid Windows CH340 (`CH341S64.SYS`) `ERROR_OPERATION_ABORTED` issues on ThreadPool overlapped reads, with safe open/close/reconfigure and resilient busy/unplug error reporting.

## Section 3: Virtualized Dark Live Terminal & Sidebar Wiring (`SerialWorkBench.App`)
- [x] Create `TerminalLineViewModel` (lightweight observable item updated in-place on UI thread).
- [x] Wire `MainViewModel` to `ISerialSessionManager` and `InterleavedTerminalEngine` with a 33ms (~30fps) `DispatcherTimer` flush loop.
- [x] Add Smart Auto-Scroll (pauses when scrolling up, resumes on scroll-to-bottom or button toggle), working Clear button, Ctrl+C copy, line counter, and optional Simulate overlapping-MCU test mode.
- [x] Show live per-port connection state (`LIVE` / error banner + tooltip) on left sidebar cards and cleanly close ports when toggled OFF, hidden by filter, or closing app.

## Section 4: Verification & Manual Testing
- [x] Write xUnit tests for `InterleavedTerminalEngine` (40/40 total tests passing).
- [x] Run `dotnet build` (0 warnings, 0 errors) and `dotnet test`.
- [x] Manual user verification confirmed with FTDI (`COM7`) + both CH340 gateways (`COM16`, `COM17`) streaming concurrently.
- [x] Pull Request review & merge (PR #10).
