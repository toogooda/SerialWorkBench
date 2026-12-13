# Track Spec: Phase 6 — Auto-Release for Firmware Flashing

## Goal
Automatically release serial COM ports when flashing ESP32, ATmel/AVR, or STM32 microcontrollers and immediately reconnect after upload completes, using a zero-config MSI-friendly two-layer architecture with zero kernel drivers and zero Admin rights.

## Deliverables
1. **Core Lease & Parser Engine** (`SerialWorkBench.Core/Flashing/`):
   - `FlasherCommandParser` detecting PlatformIO, `esptool`, `avrdude`, `stm32flash`, `STM32_Programmer_CLI`, `arduino-cli`, `idf.py`, `bossac`, `picotool`, extracting targeted `COMx` ports and skipping non-COM programmers (ST-LINK SWD, AVRISP mkII ISP).
   - `PortLeaseCoordinator` with thread-safe reference-counted targeted (`COMx`) and global (`*`) leases + safety TTL expiration.
   - `AutoReleaseOnFlash` setting (default `true`) persisted in `AppSettings`.
2. **Win32 Flasher Watcher & Named Pipe IPC** (`SerialWorkBench.Hardware/Flashing/`):
   - `WindowsFlasherWatcher` using native `CreateToolhelp32Snapshot` + cached PEB command-line reading + zero-CPU `WaitForExitAsync` exit detection; sleeps at 0.00% CPU when idle or when no COM ports are connected.
   - `NamedPipeLeaseServer` on `\\.\pipe\SerialWorkBench` (`PING`, `RELEASE COMx`, `RESUME COMx`, `RELEASE ALL`, `RESUME ALL`) synchronously confirming port release for 100% race-free flashing.
3. **Reusable PlatformIO Hook** (`tools/platformio/serialworkbench_hook.py`):
   - Pure Python stdlib `AddPreAction("upload")` / `AddPostAction("upload")` hook targeting resolved `UPLOAD_PORT` (`COM*` only) with silent `<5ms` no-op when SerialWorkBench isn't running or when flashing non-COM programmers.
4. **App UI Integration** (`SerialWorkBench.App`):
   - `FLASHING` port card pill badge (amber/violet) while untouched sibling ports remain `LIVE`.
   - Compact `Auto-Flash` toggle in the terminal toolbar / header + `[System]` notices on release and reconnect.
5. **Tests** (`SerialWorkBench.Tests`):
   - Unit tests for `FlasherCommandParser`, `PortLeaseCoordinator`, and end-to-end `NamedPipeLeaseServer` IPC.
