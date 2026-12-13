# Track Spec: Phase 7 — App Icon & WiX MSI Installer

## Goal
Give SerialWorkBench a polished multi-resolution DB9 serial icon across the executable, Taskbar, Alt+Tab, Start Menu, and Installed Apps, and package it as a versioned, self-contained Windows `.msi` installer that upgrades seamlessly over existing versions without manual uninstalling.

## Deliverables
1. **Multi-Resolution App Icon** (`src/SerialWorkBench.App/Assets/SerialWorkBench.ico`):
   - High-DPI crisp PNG-encoded ICO (`16`, `24`, `32`, `48`, `64`, `128`, `256 px`) featuring a dark Fluent rounded tile (`#181B24`) and Sky Blue (`#60A5FA`) 9-pin DB9 serial connector.
   - Wired to `SerialWorkBench.App.csproj` (`<ApplicationIcon>`), `MainWindow.xaml`, `FilterSettingsWindow.xaml`, `PortSettingsWindow.xaml`, and MSI `ARPPRODUCTICON`.
2. **Centralized Versioning** (`Directory.Build.props`):
   - Single-source `<Version>1.0.0</Version>` synchronized across binaries, MSI `ProductVersion`, and output `.msi` filename (`SerialWorkBench-<Version>-win-x64.msi`).
3. **WiX SDK MSI Installer** (`installer/SerialWorkBench.Installer/`):
   - Built natively via `WixToolset.Sdk` NuGet MSBuild SDK (no separate WiX install required).
   - Self-contained `win-x64` bundle (no `.NET 10` prerequisite required on target PCs).
   - Per-User install (`%LocalAppData%\Programs\SerialWorkBench`, zero UAC prompt), Start Menu shortcut, Desktop shortcut, bundled `hooks\serialworkbench_hook.py`.
   - Fixed `UpgradeCode` + `<MajorUpgrade AllowSameVersionUpgrades="yes" />` so newer (and rebuilt same-version) MSIs install seamlessly over existing installations without uninstalling and without touching `%AppData%\SerialWorkBench\` user data.
4. **Build Script & Docs**:
   - `scripts/build-msi.ps1` supporting `-Version x.y.z` and outputting `dist/SerialWorkBench-<Version>-win-x64.msi` (plus `.gitignore` entry for `dist/`).
   - Updated `README.md` with installation & MSI build instructions.
