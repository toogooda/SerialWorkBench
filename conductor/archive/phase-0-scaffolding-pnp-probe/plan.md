# Implementation Plan: Phase 0 — Hardware ID Investigation & Solution Scaffolding

## Section 1: Solution Scaffolding
- [x] Create `SerialWorkBench.sln` and projects (`Core`, `Hardware`, `App`, `Tests`, `Probe`).
- [x] Configure project references and NuGet packages (`WPF-UI`, `CommunityToolkit.Mvvm`, `System.IO.Ports`, `xUnit`).
- [x] Verify initial build succeeds (0 warnings, 0 errors).

## Section 2: Core Models & 3-Tier Identity Resolver
- [x] Define `SerialDeviceInfo` model (PortName, FriendlyName, Description, Manufacturer, Enumerator, InstanceId, ParentInstanceId, HardwareIds, LocationPath, LocationInfo, BusReportedDescription).
- [x] Define `DeviceIdentity` and `IdentityTier` (`UniqueUsbSerial`, `UsbLocationPath`, `DeviceTypeFallback`).
- [x] Implement `DeviceIdentityResolver` with VID/PID extraction, real vs. Windows-synthesized/dummy serial filtering, known USB-UART chip label mapping, and deterministic Tier 1/2/3 ID generation.

## Section 3: Windows PnP (SetupAPI / CfgMgr32) Enumerator & Probe Tool
- [x] Implement `WindowsSerialPortEnumerator` using `setupapi.dll` + `cfgmgr32.dll` P/Invoke (`GUID_DEVCLASS_PORTS` / `GUID_DEVINTERFACE_COMPORT`).
- [x] Extract `DEVPKEY_Device_*` properties and registry `PortName`.
- [x] Walk parent devnode (`CM_Get_Parent`) to recover USB composite/CDC parent serial number and inherited `LocationPaths`.
- [x] Implement `SerialWorkBench.Probe` CLI to display summary + detailed PnP diagnostics.

## Section 4: Verification & Hardware Testing
- [x] Write xUnit tests covering VID/PID parsing, composite USB serial parsing, dummy serial rejection, and Tier 1/2/3 resolution (11/11 passing).
- [x] Run `dotnet build` and `dotnet test`.
- [x] Execute `SerialWorkBench.Probe` against live workbench hardware (6 COM devices detected: PPK2 x2, FTDI FT232R, ST-LINK VCP, CH340 x2).
- [x] Manual user verification confirmed (`SerialWorkBench.App` and `SerialWorkBench.Probe`).
- [x] Pull Request review & merge (PR #7).
