# Phase 10 Implementation Plan

## Section 1: Core MCP Engine, Query/Wait Service & Loopback HTTP Server
- [x] Extend `AppSettings` with `McpEnabled` (default `false`) and `McpPort` (default `47291`, sanitized `1024..65535`).
- [x] Add `LineUpdated` event on `InterleavedTerminalEngine` so `wait_for_text` wakes up immediately mid-line at 0% CPU.
- [x] Implement `SerialWorkBench.Core/Mcp/`:
  - `McpModels.cs` (DTOs, `IMcpWorkbenchBridge`, session & activity state models)
  - `McpSkillDocument.cs` (single source of truth for `SKILL.md`, setup prompt, and agent config snippets)
  - `McpTerminalQueryService.cs` (incremental `since_line_id`, rollover tracking, search/regex with `context_lines`, event-driven `wait_for_text` with `capture_after_lines` and cancellation)
  - `McpProtocolHandler.cs` (JSON-RPC 2.0 + MCP Streamable HTTP routing, `clientInfo` tracking, toggle-gated access control, session expiry, active-call telemetry)
  - `McpHttpServer.cs` (pure .NET loopback `TcpListener` hosting `/mcp`, `/skill.md`, `/health` with graceful port-conflict reporting)

## Section 2: MainViewModel Integration & WPF UI
- [x] Wire `McpHttpServer` + `IMcpWorkbenchBridge` in `MainViewModel` (device filter enforcement, UI-thread connection toggling, steady Red activity pulse timer, session expiry sweep, status bar AI identity & tooltip, live port rebind).
- [x] Build `McpSettingsWindow` + `McpSettingsViewModel` (port configuration with live status/validation, Copy AI Setup Prompt, Copy Endpoint URL, Agent Config Picker + Copy Config, Copy/Save `SKILL.md`).
- [x] Update `MainWindow.xaml` & `MainWindow.xaml.cs`: 2-row sidebar footer (`Device Filter` on Row 1; `Auto-Flash` + `[ MCP Server | ⚙ ]` split button on Row 2 with Grey / Green / Red states) and bottom status bar AI badge with client identity.

## Section 3: Docs, Unit/Integration Tests & Verification
- [x] Add `docs/mcp/SKILL.md` and document MCP Server usage in `README.md`.
- [x] Add comprehensive xUnit tests (`McpTerminalQueryAndWaitTests`, `McpProtocolAndHttpServerTests`).
- [x] Verify `dotnet build SerialWorkBench.sln` (0 warnings, 0 errors) and `dotnet test SerialWorkBench.sln` (91/91 tests passing).
- [x] Pause for user manual testing before pushing/creating PR.
