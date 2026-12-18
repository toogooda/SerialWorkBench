# Phase 9 Implementation Plan

## Section 1: Core Highlight Splitting & ViewModel Filter Lifecycle
- [x] Add `TextHighlightSegment` and `TextHighlightSplitter` in `SerialWorkBench.Core.Terminal` (case-insensitive splitting, multi-match, edge-case safe).
- [x] Rename `SearchText` / `HasSearchText` / `ClearSearchCommand` → `FilterText` / `HasFilterText` / `ClearFilterCommand` in `MainViewModel`.
- [x] Add `BeforeTerminalViewFilterApplied` and `AfterTerminalViewFilterApplied` events around `ApplyTerminalViewFilter()` so `MainWindow` can preserve selection & viewport anchoring cleanly across visibility toggles and filter edits/clears.

## Section 2: Terminal Filter Highlighting, Drag-Selection & Context Preservation UI
- [x] Add virtualization-safe `FilterHighlightBehavior` attached behavior in `SerialWorkBench.App` rendering matched substrings in System color (`#949BA8`, bold, subtle `#2A303E` pill) and zero-overhead plain text when filter is empty.
- [x] Update `MainWindow.xaml` toolbar (`Filter... (Ctrl+F)`), terminal `DataTemplate` (bind `FilterHighlightBehavior` on timestamp, port tag, and text), and fix `ListBoxItem` hover/selection trigger order (`#243047` / `#2B3B57`).
- [x] Implement click-and-drag multi-line selection in `MainWindow.xaml.cs` with edge auto-scroll timer and smooth range selection updates (preserving Shift+Click, Ctrl+Click, right-click context menu, and chronological `Ctrl+C` copy).
- [x] Implement selection + on-screen anchoring in `MainWindow.xaml.cs` across `BeforeTerminalViewFilterApplied` / `AfterTerminalViewFilterApplied` (restoring selected rows, pausing `AutoScrollEnabled` when anchoring a selection, and scrolling the primary selected row cleanly into view).

## Section 3: Verification & Unit Tests
- [x] Add xUnit tests for `TextHighlightSplitter` and filter/selection lifecycle hooks in `tests/SerialWorkBench.Tests`.
- [x] Run `dotnet build SerialWorkBench.sln` and `dotnet test SerialWorkBench.sln` (0 warnings, 0 errors, all 79 tests passing).
- [x] Pause for user manual testing on live hardware before pushing/creating PR.
