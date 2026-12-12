# Track Spec: Phase 0 — Hardware ID Investigation & Solution Scaffolding

## Goal
Establish the `.NET 10` solution foundation for SerialWorkBench (`Core`, `Hardware`, `App`, `Tests`) and build a Win32 SetupAPI/CfgMgr32 PnP device probe to inspect real COM/USB serial hardware properties (VID, PID, USB Serial Number, USB Location Paths, Manufacturer, Enumerator) and verify the 3-tier hardware identity matching algorithm.

## Deliverables
1. Solution `SerialWorkBench.sln` with 4 projects targeting `.NET 10`:
   - `src/SerialWorkBench.Core` (`net10.0`) — Device info & identity models, 3-tier identity resolver.
   - `src/SerialWorkBench.Hardware` (`net10.0-windows`) — Win32 SetupAPI/CfgMgr32 PnP serial port enumerator.
   - `src/SerialWorkBench.App` (`net10.0-windows`, WPF + WPF-UI) — Initial minimal dark Fluent window shell so the app builds and runs cleanly.
   - `tests/SerialWorkBench.Tests` (`net10.0`, xUnit) — Unit tests for VID/PID parsing, serial number validation, and 3-tier identity matching.
   - `tools/SerialWorkBench.Probe` (`net10.0-windows`, Console) — Lightweight diagnostic utility using `SerialWorkBench.Hardware` + `SerialWorkBench.Core` to dump detailed PnP properties and resolved Tier 1/2/3 identities for all COM devices on this PC.
2. Clean `dotnet build` and passing `dotnet test`.
3. Live probe output captured from currently connected devices to verify hardware ID behavior before Phase 1.
