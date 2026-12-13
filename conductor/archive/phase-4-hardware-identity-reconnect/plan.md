# Implementation Plan: Phase 4 — Persistent Hardware Identity & Auto-Reconnect

## Section 1: Core Profile Metadata & DeviceProfileMatcher
- [x] Add `Vid` and `Pid` properties to `DeviceProfile`.
- [x] Implement `DeviceProfileMatcher` in `SerialWorkBench.Core/Identity/` (exact StableId match, compatible offline profile discovery by VID:PID / chip family with backwards-compatible StableId parsing, and profile adoption/migration).

## Section 2: Offline/Waiting Cards, Auto-Reconnect & Pause All
- [x] Extend `PortItemViewModel` with online/offline presence (`IsPresent`, `IsWaitingBadgeVisible`, `IsOfflineBadgeVisible`, `IsPausedBadgeVisible`), `PortBadgeText` (`COM16` vs `was COM16`), dimmed card styling, and `ForgetCommand`.
- [x] Update `MainViewModel` to retain remembered non-hidden offline devices in the sidebar (online first, offline below), implement non-spammy 1-second auto-reconnect retries for `WAITING` / transient-busy ports when `AutoReconnect` is enabled, and log single clean unplug/reconnect terminal notes.
- [x] Add `Pause All` / `Resume` command in `MainViewModel` and button in the sidebar header for one-click port release during firmware flashing.

## Section 3: Adopt Offline Profile UI in PortSettingsWindow
- [x] Extend `PortSettingsViewModel` and `PortSettingsWindow.xaml` with an optional "Adopt Offline Profile" section when compatible offline profiles exist for that board's chip type.
- [x] Wire profile adoption in `MainViewModel` so adopting transfers DisplayName, ColorHex, SerialPortSettings, and removes the old offline duplicate seamlessly.

## Section 4: Verification & Manual Testing
- [x] Write xUnit unit tests for `DeviceProfileMatcher` (43/43 total tests passing).
- [x] Run `dotnet build` (0 warnings, 0 errors) and `dotnet test`.
- [x] Manual user verification confirmed (auto-reconnect, Pause All / Resume with reserved `#949BA8` System color, per-device connect/disconnect notes, offline cards, and cleaned toolbar).
- [x] Pull Request review & merge (PR #11).
