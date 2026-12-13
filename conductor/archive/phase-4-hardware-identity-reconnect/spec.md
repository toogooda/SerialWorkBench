# Track Spec: Phase 4 — Persistent Hardware Identity & Auto-Reconnect

## Goal
Make device identity persistence, USB unplug/replug recovery, and firmware flashing workflows effortless: remembered boards stay visible when unplugged (`WAITING` / `OFFLINE`), automatically reconnect with retry backoff when re-plugged (even on a new COM port number), can be released in one click for flashing (`Pause All` / `Resume`), and moved no-serial adapters (like CH340) can adopt an offline saved profile in one click.

## Deliverables
1. **Profile Matching & Migration** (`SerialWorkBench.Core`):
   - Extend `DeviceProfile` with `Vid` and `Pid`.
   - Implement `DeviceProfileMatcher` to resolve exact 3-tier `StableId` matches across COM renumbering, find compatible offline profiles by `VID:PID` / chip family, and cleanly adopt/migrate an offline profile to a new USB port's `StableId`.
2. **Offline Cards, Auto-Reconnect & Pause All** (`SerialWorkBench.App`):
   - Keep unplugged/remembered non-filtered devices visible (dimmed) in the left sidebar with `WAITING` or `OFFLINE` badges, `was COMx` badge, and a `×` Forget button.
   - Implement a gentle periodic reconnect loop (`DispatcherTimer` / backoff) so newly replugged devices (or temporarily busy ports during flashing) reconnect cleanly without spamming terminal errors, emitting one crisp `[+] Reconnected on COMx` note.
   - Add a `Pause All` / `Resume` button in the sidebar header to release/reacquire all COM ports with one click when flashing microcontrollers.
3. **Adopt Offline Profile UI** (`SerialWorkBench.App`):
   - In `PortSettingsWindow`, show compatible offline saved profiles (matching `VID:PID` or chip family) with a one-click `Adopt` button so a CH340 moved to a new USB port can inherit its old name, color, and settings effortlessly.
4. **Tests** (`SerialWorkBench.Tests`):
   - Unit tests for `DeviceProfileMatcher`.
