namespace SerialWorkBench.Core.Mcp;

/// <summary>
/// Single source of truth for SerialWorkBench's MCP handshake instructions,
/// universal SKILL.md playbook, AI setup prompt, and agent configuration snippets.
/// </summary>
public static class McpSkillDocument
{
    public static string GetEndpointUrl(int port) => $"http://127.0.0.1:{port}/mcp";
    public static string GetSkillUrl(int port) => $"http://127.0.0.1:{port}/skill.md";

    /// <summary>
    /// Concise built-in MCP initialize instructions so any AI agent knows best practices
    /// immediately on connect—even without installing SKILL.md.
    /// </summary>
    public static string BuildInstructions() =>
        """
        SerialWorkBench is a live Windows multi-COM interleaved serial terminal.
        Follow these rules whenever monitoring or debugging microcontrollers:
        1. NEVER open COM ports directly with PlatformIO (`pio device monitor`), pyserial, or PowerShell while SerialWorkBench is running—use these MCP tools instead so you do not block firmware flashing.
        2. Call `list_devices` first to see available devices, their names/COM ports/states, and the current `latest_line_id`.
        3. Track `latest_line_id` across calls and pass `since_line_id` to `get_terminal_lines` or `get_activity_summary` to read only new data without re-reading the entire buffer.
        4. When waiting for a specific event (such as "Reboot", "Ready", or a boot banner), ALWAYS call `wait_for_text` instead of polling in a loop. Record `latest_line_id` BEFORE triggering a flash/reset and pass it as `since_line_id` to avoid race conditions.
        5. Use `search_terminal` (with optional `context_lines` or `is_regex`) to search the full in-memory scrollback buffer.
        6. Use `set_session_filter` to hide noisy devices for your session without altering the user's UI, or pass `respect_ui_filters: true` to `get_terminal_lines` to see exactly what is visible in the user's window.
        7. If SerialWorkBench is not currently running, ask the user for permission FIRST before calling `launch_serialworkbench` (never fall back to opening COM ports directly).
        8. If a tool returns that MCP access is turned OFF (Grey), stop and ask the user to toggle the 'MCP Server' button ON in SerialWorkBench—do NOT open the COM port directly.
        """;

    public static string BuildSetupPrompt(int port, string? bridgeExePath = null)
    {
        var skillUrl = GetSkillUrl(port);
        if (!string.IsNullOrWhiteSpace(bridgeExePath))
        {
            return $"Please add SerialWorkBench as a local stdio MCP server running command \"{bridgeExePath}\" with argument \"--mcp-bridge\" (so it stays connected even when I open, close, or restart SerialWorkBench), and install the skill instructions from {skillUrl}. Ask me to approve any config change or let me know if I need to click Reload.";
        }

        var endpoint = GetEndpointUrl(port);
        return $"Please add my local SerialWorkBench MCP server at {endpoint} (Streamable HTTP) to your MCP configuration and install the skill instructions from {skillUrl}. Ask me to approve any config change or let me know if I need to click Reload.";
    }

    public static string BuildAgentConfigSnippet(McpAgentConfigFormat format, int port, string? bridgeExePath = null)
    {
        var endpoint = GetEndpointUrl(port);
        var exe = string.IsNullOrWhiteSpace(bridgeExePath)
            ? @"%LocalAppData%\Programs\SerialWorkBench\SerialWorkBench.App.exe"
            : bridgeExePath.Trim();
        var jsonEscapedExe = exe.Replace("\\", "\\\\").Replace("\"", "\\\"");

        return format switch
        {
            McpAgentConfigFormat.ClaudeCodeStdioCli =>
                $"claude mcp add serialworkbench -- \"{exe}\" --mcp-bridge",

            McpAgentConfigFormat.VsCodeStdioJson =>
                $$"""
                {
                  "servers": {
                    "serialworkbench": {
                      "type": "stdio",
                      "command": "{{jsonEscapedExe}}",
                      "args": ["--mcp-bridge"]
                    }
                  }
                }
                """,

            McpAgentConfigFormat.DirectHttpJson =>
                $$"""
                {
                  "mcpServers": {
                    "serialworkbench": {
                      "serverUrl": "{{endpoint}}"
                    }
                  }
                }
                """,

            _ =>
                $$"""
                {
                  "mcpServers": {
                    "serialworkbench": {
                      "command": "{{jsonEscapedExe}}",
                      "args": ["--mcp-bridge"]
                    }
                  }
                }
                """
        };
    }

    public static string BuildSkillMarkdown(int port, string appVersion = "1.1.0")
    {
        var endpoint = GetEndpointUrl(port);
        var skillUrl = GetSkillUrl(port);
        var healthUrl = $"http://127.0.0.1:{port}/health";
        var safeVersion = string.IsNullOrWhiteSpace(appVersion) ? "1.1.0" : appVersion.Trim();
        return $$"""
        ---
        name: serialworkbench
        version: {{safeVersion}}
        description: Monitor, search, filter, control, and wait on live multi-microcontroller serial output via SerialWorkBench's built-in local MCP server. Use whenever inspecting COM port logs, waiting for a board to reboot, or debugging multiple MCUs simultaneously.
        ---

        # SerialWorkBench MCP Skill (v{{safeVersion}})

        SerialWorkBench exposes a local Streamable HTTP MCP server at `{{endpoint}}`.

        ## Keeping This Skill Up To Date

        - Tool schemas and parameters are always discovered live from the running SerialWorkBench instance via MCP `tools/list`.
        - If SerialWorkBench reports a newer `serverInfo.version` during MCP `initialize` (or via `GET {{healthUrl}}`) than this skill's version (`{{safeVersion}}`), fetch `{{skillUrl}}` and offer to refresh this local `SKILL.md` file.

        ## Golden Rules

        1. **Never grab COM ports directly**: Do **not** run `pio device monitor`, `pyserial`, `mode`, or PuTTY while SerialWorkBench is open—use the `serialworkbench` MCP tools so firmware flashing stays conflict-free.
        2. **If SerialWorkBench is closed**: Do NOT fall back to `pio device monitor` or `pyserial`. **Ask the user for permission first**, then call `launch_serialworkbench` to start it cleanly.
        3. **If MCP access is turned OFF (Grey safeguard)**: Stop immediately and politely ask the user to click the **MCP Server** toggle ON in SerialWorkBench (grey → green), then retry. Do not fall back to opening the COM port directly.
        4. **Always start with `list_devices`**: Discover friendly device names, COM ports, baud rates, connection states (`LIVE`, `DISCONNECTED`, `FLASHING`, `OFFLINE`), and the current `latest_line_id`.
        5. **Use `since_line_id` for incremental reads**: Every read response includes `latest_line_id`. Pass it back as `since_line_id` on subsequent `get_terminal_lines` or `get_activity_summary` calls to fetch only newly arrived lines.
        6. **Use `wait_for_text` instead of polling**: Never loop calling `get_terminal_lines` while waiting for a reboot or log event. Instead:
           - Call `list_devices` (or `get_activity_summary`) to capture `latest_line_id` *before* flashing or resetting.
           - Trigger the flash/reset.
           - Call `wait_for_text(pattern="Reboot", since_line_id=<captured_id>, timeout_seconds=45, capture_after_lines=5)`.
           - SerialWorkBench sleeps at 0% CPU and wakes you the instant the text arrives.

        ## Available Tools

        - **`list_devices`**: Lists devices passing the user's Device Filter, their live states, and `latest_line_id`.
        - **`set_device_connection`**: Connect or disconnect a device by name, COM port (`COM16`), or ID (optionally setting `baud_rate` or `"auto"`). Respects Device Filter and active `FLASHING` leases.
        - **`get_terminal_lines`**: Read the latest window lines (`tail`) or incremental updates (`since_line_id`), with optional `include_devices`, `exclude_devices`, `include_system`, and `respect_ui_filters`.
        - **`search_terminal`**: Search the entire in-memory scrollback buffer (substring or `is_regex: true`) with optional `context_lines` (like `grep -C`).
        - **`wait_for_text`**: Block passively until a target string/regex arrives (triggers immediately even mid-line unless `wait_for_line_complete: true`), with optional `capture_after_lines`, `capture_after_idle_seconds` (default 5s sliding silence timer), and `timeout_seconds`. Check `after_capture_stop_reason` (`complete`, `idle_timeout`, `overall_timeout`, `cancelled`) to know why trailing capture stopped.
        - **`set_session_filter`**: Hide noisy devices for your MCP session without changing the user's UI Eye icons.
        - **`get_activity_summary`**: Ultra-lightweight check returning whether new lines arrived since `since_line_id` and per-device counts without pulling text.
        - **`launch_serialworkbench`**: Launch the SerialWorkBench desktop app if it isn't running yet (always **ask the user first** before calling; single-instance safe and respects the MCP Server ON/OFF toggle safeguard).

        ## Typical Workflows

        ### Flash & Verify Boot Output
        1. Call `get_activity_summary` to capture `latest_line_id`.
        2. Run firmware upload (SerialWorkBench's Auto-Flash automatically pauses/reconnects the COM port).
        3. Call `wait_for_text(pattern="Reboot", include_devices=["Test Gateway"], since_line_id=<id>, capture_after_lines=8, timeout_seconds=45)`.

        ### Inspect What's Currently On Screen
        1. Call `get_terminal_lines(tail=80, respect_ui_filters=true)`.

        ### Focus On One Noisy Pair of Boards
        1. Call `set_session_filter(hidden_devices=["Prod Gateway"])` so all subsequent reads, searches, and waits ignore `Prod Gateway` without hiding it in the user's UI.
        """;
    }
}
