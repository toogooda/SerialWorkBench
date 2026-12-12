# Track Spec: Phase 3 — Multi-Port Serial Engine & Interleaved Live-Line Terminal

## Goal
Implement the core multi-port async serial reception engine and the signature interleaved live-line terminal where multiple microcontrollers stream concurrently onto their own timestamped, color-coded lines character-by-character in line-start order.

## Deliverables
1. **Interleaved Terminal Engine** (`SerialWorkBench.Core/Terminal/`):
   - `TerminalLineEntry`, `TerminalLineUpdate`, `TerminalBatchDelta`, and `InterleavedTerminalEngine`.
   - Per-port active open line appended in-place character-by-character in exact line-start order; CR/LF finalizes the line so the next character opens a new timestamped line at the bottom.
   - Configurable 512-character Runaway Line Guard, `\r\n` coalescing, per-port `SerialLineEndingMode`, stateful UTF-8 decoding, ANSI escape stripping, and bounded scrollback (50,000 lines).
2. **Async Multi-Port Serial Manager** (`SerialWorkBench.Hardware/Serial/`):
   - `ISerialSessionManager` and `SerialPortSessionManager` using `SerialPort.BaseStream.ReadAsync`.
   - Live settings reconfiguration (baud/framing/handshake/DTR/RTS), clean disconnect, and resilient per-port error/unplug handling.
3. **Virtualized Dark Live Terminal** (`SerialWorkBench.App`):
   - High-performance virtualized `ListBox` with 30 Hz UI batch coalescing, full-line dark-safe port colors, live re-coloring/renaming, Smart Auto-Scroll (pauses on scroll-up), working Clear button, line counter, and a built-in Simulate test toggle.
   - Per-port live connection status (`LIVE` / `ERROR` with tooltip) on sidebar cards.
4. **Tests** (`SerialWorkBench.Tests`):
   - Comprehensive xUnit tests for `InterleavedTerminalEngine`.
