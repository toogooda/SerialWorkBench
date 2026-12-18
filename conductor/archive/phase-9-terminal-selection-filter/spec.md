# Phase 9: Terminal Drag-Selection, Filter Highlighting & Context Preservation

## Goals
1. **Drag-to-Select Multiple Whole Lines**: Left-click and drag vertically across terminal rows to sweep-select contiguous whole lines (with gentle viewport-edge auto-scrolling), while keeping Shift+Click, Ctrl+Click, Ctrl+A, and chronological `Ctrl+C` copy intact.
2. **Preserve Selection & Scroll Position on Device Visibility Changes**: When one or more rows are selected and the user mutes/unmutes/solos other devices or toggles `[System]` messages, all still-visible selected rows remain selected and the primary selected row remains visible on-screen.
3. **Rename Search → Filter & System-Color Match Highlighting**: Rename the terminal box from `Search` to `Filter` (`Filter... (Ctrl+F)`, `Clear filter (Esc)`), and highlight matched substrings in the System color (`#949BA8`) with bold weight and subtle dark pill emphasis (`#2A303E`) across timestamp, port tag, and text segments.
4. **Preserve Selection & Jump to Context on Filter Clear**: When a row is selected while filtered and the user clears the filter (`×` or `Esc`), that row stays selected, `Auto-Scroll` pauses so live output doesn't pull it away, and the terminal scrolls smoothly so the row is centered/visible on-screen.
5. **Selection Hover Polish**: Ensure `ListBoxItem` hover does not override `IsSelected` background while hovering or dragging across selected rows.
