# Implementation Plan: Phase 7 — App Icon & WiX MSI Installer

## Section 1: Multi-Resolution DB9 App Icon
- [x] Generate crisp multi-resolution `src/SerialWorkBench.App/Assets/SerialWorkBench.ico` (`16`, `24`, `32`, `48`, `64`, `128`, `256 px` PNG-embedded ICO).
- [x] Wire `<ApplicationIcon>` and `<Resource>` in `SerialWorkBench.App.csproj` and set `Icon="pack://application:,,,/Assets/SerialWorkBench.ico"` on `MainWindow`, `FilterSettingsWindow`, and `PortSettingsWindow`.

## Section 2: Centralized Versioning & WiX MSI Installer
- [x] Add `Directory.Build.props` with single-source `<Version>1.0.0</Version>`, `Company`, `Product`, and `Copyright`.
- [x] Create `installer/SerialWorkBench.Installer/SerialWorkBench.Installer.wixproj` (`WixToolset.Sdk/6.0.2`) and `Package.wxs` (Per-User scope, single-file self-contained `win-x64` executable, fixed `UpgradeCode`, `MajorUpgrade AllowSameVersionUpgrades="yes"`, Start Menu & Desktop shortcuts, `ARPPRODUCTICON`, bundled `hooks\serialworkbench_hook.py`).
- [x] Add `dist/`, `*.msi`, `*.wixpdb` to `.gitignore`.

## Section 3: Build Script, Documentation & Verification
- [x] Create `scripts/build-msi.ps1` (supports optional `-Version` override, publishes single-file self-contained `win-x64`, builds `dist/SerialWorkBench-<Version>-win-x64.msi`).
- [x] Update `README.md` with build and MSI installer instructions.
- [x] Run `dotnet build` (0 warnings, 0 errors), `dotnet test` (61/61 passing), and build `dist/SerialWorkBench-1.0.0-win-x64.msi` (58.05 MB, 0 warnings, 0 errors).
- [x] Manual user verification confirmed (MSI installation, seamless v1.0.1 in-place upgrade over v1.0.0 without uninstall, matching DB9 icon across Start Menu, Taskbar, Desktop, and title bar header).
- [x] Pull Request review & merge (PR #16).
