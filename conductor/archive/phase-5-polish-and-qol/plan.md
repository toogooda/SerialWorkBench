# Implementation Plan: Phase 5 — Developer Polish & Quality-of-Life Features

## Section 1: Core AppSettings, TimestampFormatter & Live Daily Rolling Logger
- [x] Add `TimestampDisplayMode`, `AppSettings` (5,000-line in-app display buffer, `ShowSystemMessages`, `LogDirectory`), and `JsonAppSettingsStore` (`%AppData%\SerialWorkBench\settings.json`).
- [x] Add `TimestampFormatter` formatting `WallClock`, `DeltaMs`, and `WallClockAndDelta` cleanly.
- [x] Add `DailyRollingSessionLogger` (backfills current lines on start, streams completed lines live, rolls over to a new `SerialWorkBench_YYYY-MM-DD.log` file at midnight, appends safely on same-day restarts, flushes open lines on stop) and `TerminalLogExporter`.

## Section 2: Terminal Polish, Non-Overlapping ScrollBars & Bottom Bar Badges
- [x] Move all connect/disconnect/unplug/reconnect/error lifecycle messages to `[System]` (`#949BA8`) with a clickable **`System: On/Off`** bottom-bar badge so they can be hidden anytime.
- [x] Replace `TerminalListBox`'s overlay scrollbar template with a non-overlapping 2×2 `ScrollViewer` grid so horizontal and vertical scrollbars never cover text.
- [x] Replace one-shot Export with live **Log** toggle + folder picker in the top toolbar.
- [x] Move **Timestamp Mode** (`Time` / `+Δms` / `Time+Δ`), **Lines** (`N / 5,000 lines`), and **Guard: 512** into neat bottom status bar badges.
- [x] Rename **Filter Settings** → **Device Filter** (button and window title).
- [x] Wire live search (`Ctrl+F` / `Esc`), per-port visual Mute/Solo (`👁` click / `Ctrl+Click`), terminal right-click context menu, and font zoom (`Ctrl++`/`-`/`0`/`Ctrl+Wheel`).

## Section 3: Verification & Manual Testing
- [x] Add xUnit unit tests for `DailyRollingSessionLogger`, `TimestampFormatter`, `TerminalLogExporter`, and `JsonAppSettingsStore` (52/52 total tests passing).
- [x] Run `dotnet build` (0 warnings, 0 errors) and `dotnet test`.
- [x] Manual user verification confirmed (live search, Mute/Solo, `Timestamp Mode`, daily rolling logging, non-overlapping scrollbars, DB9 titlebar icon, bottom status bar badges, `Device Filter`, and sidebar layout).
- [x] Pull Request review & merge (PR #12).
