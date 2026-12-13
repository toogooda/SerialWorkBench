# Contributing to SerialWorkBench

Thank you for your interest in contributing to **SerialWorkBench**! Bug reports, hardware compatibility findings, feature suggestions, and pull requests are all welcome.

## Development Prerequisites

- Windows 10 or Windows 11 (x64)
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)

## Getting Started

1. Fork the repository and clone your fork:
   ```powershell
   git clone https://github.com/<your-username>/SerialWorkBench.git
   cd SerialWorkBench
   ```
2. Build and run the test suite:
   ```powershell
   dotnet build SerialWorkBench.sln
   dotnet test SerialWorkBench.sln
   ```
3. Run the desktop application:
   ```powershell
   dotnet run --project src/SerialWorkBench.App
   ```

## Architecture Overview

- `src/SerialWorkBench.Core` — Pure .NET domain models, interleaved terminal engine, device identity & filter evaluators, auto-baud detector, daily rolling logger, and flasher command parser (platform-independent, fully unit-tested).
- `src/SerialWorkBench.Hardware` — Windows PnP/SetupAPI/CfgMgr32 hardware discovery, `WM_DEVICECHANGE` hot-plug monitoring, CH340-safe dedicated-thread serial port session manager, Win32 Flasher Watcher, and Named Pipe lease server.
- `src/SerialWorkBench.App` — Dark Fluent WPF + WPF-UI desktop interface.
- `tests/SerialWorkBench.Tests` — xUnit unit test suite.
- `installer/SerialWorkBench.Installer` — WiX v6 per-user Windows MSI installer.

## Pull Request Guidelines

- Create a focused feature or bug-fix branch off `main`.
- Keep changes clean, minimal, and consistent with the existing code style.
- Add or update unit tests in `tests/SerialWorkBench.Tests` for any logic changes in `Core`.
- Ensure `dotnet test SerialWorkBench.sln` passes with zero warnings/failures before opening a PR.
- If your change involves hardware-specific behavior (e.g., CH340, FTDI, CP210x, ST-LINK, ESP32), note which chip/driver you tested with in your PR description.

## Reporting Bugs & Requesting Features

Please use the [GitHub Issues](https://github.com/toogooda/SerialWorkBench/issues) templates so we have the right hardware, driver, and reproduction details up front.

## License

By contributing to SerialWorkBench, you agree that your contributions will be licensed under the **GNU General Public License v3.0 (GPL-3.0)** as described in [LICENSE](LICENSE).
