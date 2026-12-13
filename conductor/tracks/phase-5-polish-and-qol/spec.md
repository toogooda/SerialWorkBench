# Track Spec: Phase 5 — Developer Polish & Quality-of-Life Features

## Goal
Complete SerialWorkBench with high-value embedded developer ergonomics: live terminal search/filter, per-port visual Mute/Solo (without disconnecting), wall-clock vs `+Δms` relative timestamp display modes, `.log` / `.csv` session export, right-click copy context menu, font zoom, and persisted app layout/preferences (`settings.json`).

## Deliverables
1. **Core Services & App Settings** (`SerialWorkBench.Core`):
   - `AppSettings` & `JsonAppSettingsStore` (`%AppData%\SerialWorkBench\settings.json`) persisting terminal font size, timestamp mode, Runaway Line Guard length (default `512`), sidebar width, and window bounds.
   - `TimestampDisplayMode` (`WallClock`, `DeltaMs`, `WallClockAndDelta`) and `TimestampFormatter`.
   - `TerminalLogExporter` supporting `.log` plain text export and RFC-4180 `.csv` export with ISO timestamps and `DeltaMs`.
2. **Developer QoL UI** (`SerialWorkBench.App`):
   - Live search/filter bar in the terminal toolbar (`Ctrl+F` focus, `Esc` clear) showing `matched / total` count without losing buffered lines.
   - Per-port visual Mute/Solo (`👁`) button on sidebar cards (click = mute/unmute visually without closing the COM port; `Ctrl+Click` = Solo).
   - Timestamp mode toggle button (`Time` -> `+Δms` -> `Time + Δ`).
   - Export button (`SaveFileDialog` for `.log` and `.csv`), right-click terminal context menu (`Copy Selected`, `Copy All Visible`, `Clear`), and terminal font zoom (`Ctrl++` / `Ctrl+-` / `Ctrl+0` / `Ctrl+MouseWheel`).
3. **Tests** (`SerialWorkBench.Tests`):
   - Unit tests for `TimestampFormatter`, `TerminalLogExporter`, and `JsonAppSettingsStore`.
