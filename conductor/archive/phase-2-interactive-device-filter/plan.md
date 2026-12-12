# Implementation Plan: Phase 2 — Interactive Device Filter Window

## Section 1: Core Filter Engine & JSON Persistence
- [x] Add `DeviceFilterModels` and built-in default rule factory in `SerialWorkBench.Core/Filtering/`.
- [x] Implement `DeviceFilterEvaluator` supporting plain substring and Regex matching across `DescriptionOrName`, `BusReportedDescription`, `Enumerator`, `Manufacturer`, `VidPid`, and `InstanceId`.
- [x] Implement `IFilterConfigStore` and `JsonFilterConfigStore` (`%AppData%\SerialWorkBench\filters.json`).

## Section 2: Main Window Live Filtering Integration
- [x] Inject `IFilterConfigStore` into `MainViewModel` and evaluate every detected device against the active filter config.
- [x] Track `HiddenPortCount` and `AllDetectedDevices` so the sidebar shows filtered ports and displays the hidden count badge on the `Filter Settings…` button.
- [x] Open `FilterSettingsWindow` as a live modeless interactive window synced with hot-plug updates and immediate sidebar refresh.

## Section 3: Interactive Dark Fluent Filter Settings Window
- [x] Build `FilterSettingsViewModel`, `DetectedDeviceFilterRowViewModel`, and `FilterRuleItemViewModel`.
- [x] Build `Views/FilterSettingsWindow.xaml` with live detected devices table, per-device overrides, quick "Hide Type" rule creation, built-in/custom rules toggle/delete, inline rule builder, and Reset Defaults.

## Section 4: Verification & Manual Testing
- [x] Add xUnit unit tests for `DeviceFilterEvaluator` and `JsonFilterConfigStore` (33/33 passing).
- [x] Run `dotnet build` (0 warnings, 0 errors) and `dotnet test`.
- [x] Manual user verification confirmed (interactive filter window, live sidebar sync, per-device overrides, custom rules, and JSON persistence).
- [x] Pull Request review & merge (PR #9).
