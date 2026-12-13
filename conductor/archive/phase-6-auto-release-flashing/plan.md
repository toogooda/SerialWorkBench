# Implementation Plan: Phase 6 — Auto-Release for Firmware Flashing

## Section 1: Core Flasher Parser, Lease Coordinator & Settings
- [x] Add `AutoReleaseOnFlash` (default `true`) to `AppSettings`.
- [x] Implement `FlasherCommandParser` in `SerialWorkBench.Core/Flashing/` (PlatformIO, esptool, avrdude serial vs ISP, STM32 UART vs SWD, arduino-cli, idf.py, bossac).
- [x] Implement `PortLeaseCoordinator` (ref-counted targeted `COMx` and global `*` leases, TTL expiry, change notifications).

## Section 2: Win32 Flasher Watcher & Local Named Pipe Server
- [x] Implement `WindowsFlasherWatcher` in `SerialWorkBench.Hardware/Flashing/` (native `CreateToolhelp32Snapshot`, one-time PEB command-line read per PID, `WaitForExitAsync`, idle auto-sleep when no ports are connected).
- [x] Implement `NamedPipeLeaseServer` on `\\.\pipe\SerialWorkBench` with synchronous release callback so callers get `OK` only after the COM handle is closed.

## Section 3: PlatformIO Hook Script & App UI Integration
- [x] Create `tools/platformio/serialworkbench_hook.py` (stdlib-only pre/post upload hook with safe no-op).
- [x] Wire `PortLeaseCoordinator`, `WindowsFlasherWatcher`, and `NamedPipeLeaseServer` into `MainViewModel` and `MainWindow`.
- [x] Add `FLASHING` card badge on released ports, `Auto-Flash` toggle in the UI, `[System]` release/reconnect notices, and post-exit settle reconnect.

## Section 4: Verification & Live Hardware Testing
- [x] Write xUnit unit tests for `FlasherCommandParser`, `PortLeaseCoordinator`, and end-to-end `NamedPipeLeaseServer` IPC (61/61 total tests passing).
- [x] Run `dotnet build` (0 warnings, 0 errors) and `dotnet test`.
- [x] UI verification confirmed by user (live flashing verification deferred to user's next upload session).
- [x] Pull Request review & merge (PR #14).
