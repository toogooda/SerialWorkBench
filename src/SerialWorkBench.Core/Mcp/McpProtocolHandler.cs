using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace SerialWorkBench.Core.Mcp;

public sealed record McpRpcResponse(string? SessionId, string? ResponseJson, bool IsNotification);

/// <summary>
/// Pure JSON-RPC 2.0 + Model Context Protocol (Streamable HTTP) handler.
/// Supports initialize, tools/list, tools/call, session tracking, toggle-gated access control,
/// and live activity telemetry without any WPF or ASP.NET Core dependencies.
/// </summary>
public sealed class McpProtocolHandler : IDisposable
{
    private const string DefaultProtocolVersion = "2025-03-26";
    private static readonly TimeSpan DefaultSessionIdleTimeout = TimeSpan.FromMinutes(5);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false
    };

    private readonly IMcpWorkbenchBridge _bridge;
    private readonly ConcurrentDictionary<string, McpClientSession> _sessions = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    private CancellationTokenSource _enabledGateCts = new();
    private bool _isEnabled;
    private string? _lastDeniedClientName;
    private DateTimeOffset? _lastDeniedAt;
    private bool _disposed;

    public event EventHandler? ActivityChanged;

    public bool IsEnabled
    {
        get
        {
            lock (_gate)
            {
                return _isEnabled;
            }
        }
    }

    public McpProtocolHandler(IMcpWorkbenchBridge bridge, bool initialEnabled = false)
    {
        _bridge = bridge ?? throw new ArgumentNullException(nameof(bridge));
        _isEnabled = initialEnabled;
    }

    public void SetEnabled(bool enabled)
    {
        CancellationTokenSource? toCancel = null;
        var changed = false;

        lock (_gate)
        {
            if (_isEnabled == enabled)
            {
                return;
            }

            _isEnabled = enabled;
            changed = true;

            if (!enabled)
            {
                toCancel = _enabledGateCts;
                _enabledGateCts = new CancellationTokenSource();
            }
        }

        if (toCancel is not null)
        {
            try
            {
                toCancel.Cancel();
            }
            catch
            {
                // Ignore cancellation callback races
            }
            finally
            {
                toCancel.Dispose();
            }
        }

        if (changed)
        {
            RaiseActivityChanged();
        }
    }

    public bool HasSession(string? sessionId)
        => !string.IsNullOrWhiteSpace(sessionId) && _sessions.ContainsKey(sessionId.Trim());

    public bool TryMarkSseConnected(string? sessionId, bool connected)
    {
        if (string.IsNullOrWhiteSpace(sessionId) || !_sessions.TryGetValue(sessionId, out var session))
        {
            return false;
        }

        lock (session.SyncRoot)
        {
            session.HasOpenSseStream = connected;
            session.LastActivityAt = DateTimeOffset.UtcNow;
        }

        RaiseActivityChanged();
        return true;
    }

    public bool RemoveSession(string? sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return false;
        }

        if (_sessions.TryRemove(sessionId, out _))
        {
            RaiseActivityChanged();
            return true;
        }

        return false;
    }

    public int PruneIdleSessions(TimeSpan? idleTimeout = null)
    {
        var cutoff = DateTimeOffset.UtcNow - (idleTimeout ?? DefaultSessionIdleTimeout);
        var removed = 0;

        foreach (var kvp in _sessions)
        {
            var shouldRemove = false;
            lock (kvp.Value.SyncRoot)
            {
                if (kvp.Value.ActiveToolCount == 0 &&
                    !kvp.Value.HasOpenSseStream &&
                    kvp.Value.LastActivityAt < cutoff)
                {
                    shouldRemove = true;
                }
            }

            if (shouldRemove && _sessions.TryRemove(kvp.Key, out _))
            {
                removed++;
            }
        }

        if (removed > 0)
        {
            RaiseActivityChanged();
        }

        return removed;
    }

    public McpActivitySnapshot GetActivitySnapshot(bool isListening, int port, string? bindError)
    {
        var sessions = new List<McpSessionSnapshot>();
        var waitPatterns = new List<string>();
        var anyBusy = false;

        foreach (var session in _sessions.Values)
        {
            McpSessionSnapshot snap;
            lock (session.SyncRoot)
            {
                snap = new McpSessionSnapshot(
                    session.SessionId,
                    session.ClientName,
                    session.ClientVersion,
                    session.ConnectedAt,
                    session.LastActivityAt,
                    session.ToolCallCount,
                    session.ActiveToolCount,
                    session.ActiveWaitPattern,
                    session.HasOpenSseStream);
            }

            sessions.Add(snap);
            if (snap.ActiveToolCount > 0)
            {
                anyBusy = true;
            }

            if (!string.IsNullOrWhiteSpace(snap.ActiveWaitPattern))
            {
                waitPatterns.Add(snap.ActiveWaitPattern);
            }
        }

        sessions.Sort((a, b) => a.ConnectedAt.CompareTo(b.ConnectedAt));

        bool enabled;
        string? lastDeniedClient;
        DateTimeOffset? lastDeniedAt;
        lock (_gate)
        {
            enabled = _isEnabled;
            lastDeniedClient = _lastDeniedClientName;
            lastDeniedAt = _lastDeniedAt;
        }

        return new McpActivitySnapshot(
            isListening,
            port,
            bindError,
            enabled,
            anyBusy,
            sessions,
            waitPatterns,
            lastDeniedClient,
            lastDeniedAt);
    }

    public async Task<McpRpcResponse> HandleJsonRpcAsync(
        string requestJson,
        string? incomingSessionId,
        CancellationToken requestCancellationToken)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(requestJson);
        }
        catch (JsonException ex)
        {
            return new McpRpcResponse(
                incomingSessionId,
                BuildJsonRpcError(null, -32700, $"Parse error: {ex.Message}"),
                IsNotification: false);
        }

        if (root is not JsonObject obj)
        {
            return new McpRpcResponse(
                incomingSessionId,
                BuildJsonRpcError(null, -32600, "Invalid JSON-RPC request object."),
                IsNotification: false);
        }

        var idNode = obj["id"]?.DeepClone();
        var isNotification = !obj.ContainsKey("id");
        var method = obj["method"]?.GetValue<string>() ?? string.Empty;
        var paramsObj = obj["params"] as JsonObject;

        switch (method)
        {
            case "initialize":
                return HandleInitialize(idNode, paramsObj, incomingSessionId);

            case "notifications/initialized":
            case "notifications/cancelled":
                TouchExistingSession(incomingSessionId);
                return new McpRpcResponse(incomingSessionId, null, IsNotification: true);

            case "ping":
                TouchExistingSession(incomingSessionId);
                return new McpRpcResponse(
                    incomingSessionId,
                    BuildJsonRpcResult(idNode, new JsonObject()),
                    IsNotification: false);

            case "tools/list":
                TouchExistingSession(incomingSessionId);
                return new McpRpcResponse(
                    incomingSessionId,
                    BuildJsonRpcResult(idNode, BuildToolsListResult()),
                    IsNotification: false);

            case "resources/list":
                TouchExistingSession(incomingSessionId);
                return new McpRpcResponse(
                    incomingSessionId,
                    BuildJsonRpcResult(idNode, new JsonObject { ["resources"] = new JsonArray() }),
                    IsNotification: false);

            case "prompts/list":
                TouchExistingSession(incomingSessionId);
                return new McpRpcResponse(
                    incomingSessionId,
                    BuildJsonRpcResult(idNode, new JsonObject { ["prompts"] = new JsonArray() }),
                    IsNotification: false);

            case "tools/call":
                return await HandleToolCallAsync(idNode, paramsObj, incomingSessionId, requestCancellationToken).ConfigureAwait(false);

            default:
                if (isNotification)
                {
                    return new McpRpcResponse(incomingSessionId, null, IsNotification: true);
                }

                return new McpRpcResponse(
                    incomingSessionId,
                    BuildJsonRpcError(idNode, -32601, $"Method not found: '{method}'"),
                    IsNotification: false);
        }
    }

    private McpRpcResponse HandleInitialize(JsonNode? idNode, JsonObject? paramsObj, string? incomingSessionId)
    {
        var clientInfo = paramsObj?["clientInfo"] as JsonObject;
        var clientName = clientInfo?["name"]?.GetValue<string>()?.Trim();
        if (string.IsNullOrWhiteSpace(clientName))
        {
            clientName = "MCP Client";
        }

        var clientVersion = clientInfo?["version"]?.GetValue<string>()?.Trim() ?? string.Empty;
        var requestedProtocol = paramsObj?["protocolVersion"]?.GetValue<string>()?.Trim();
        var negotiatedProtocol = requestedProtocol is "2024-11-05" or "2025-03-26" or "2025-06-18"
            ? requestedProtocol
            : DefaultProtocolVersion;

        var sessionId = string.IsNullOrWhiteSpace(incomingSessionId)
            ? Guid.NewGuid().ToString("N")
            : incomingSessionId.Trim();

        var now = DateTimeOffset.UtcNow;
        var session = _sessions.AddOrUpdate(
            sessionId,
            _ => new McpClientSession(sessionId, clientName, clientVersion, now),
            (_, existing) =>
            {
                lock (existing.SyncRoot)
                {
                    existing.ClientName = clientName;
                    existing.ClientVersion = clientVersion;
                    existing.LastActivityAt = now;
                }
                return existing;
            });

        RaiseActivityChanged();

        var result = new JsonObject
        {
            ["protocolVersion"] = negotiatedProtocol,
            ["capabilities"] = new JsonObject
            {
                ["tools"] = new JsonObject { ["listChanged"] = false }
            },
            ["serverInfo"] = new JsonObject
            {
                ["name"] = "SerialWorkBench",
                ["version"] = _bridge.AppVersion
            },
            ["instructions"] = McpSkillDocument.BuildInstructions()
        };

        return new McpRpcResponse(session.SessionId, BuildJsonRpcResult(idNode, result), IsNotification: false);
    }

    private async Task<McpRpcResponse> HandleToolCallAsync(
        JsonNode? idNode,
        JsonObject? paramsObj,
        string? incomingSessionId,
        CancellationToken requestCancellationToken)
    {
        var toolName = paramsObj?["name"]?.GetValue<string>()?.Trim() ?? string.Empty;
        var args = paramsObj?["arguments"] as JsonObject ?? new JsonObject();

        var session = GetOrCreateAdHocSession(incomingSessionId);

        // Enforce live Access Gate: allow discovery, block all tool executions while OFF
        CancellationToken gateToken;
        bool allowed;
        lock (_gate)
        {
            allowed = _isEnabled;
            gateToken = _enabledGateCts.Token;
        }

        if (!allowed)
        {
            // launch_serialworkbench is safe to answer even when MCP toggle is OFF: report already_running + mcp_enabled=false
            if (toolName.Equals("launch_serialworkbench", StringComparison.Ordinal))
            {
                var alreadyRunningJson = JsonSerializer.Serialize(new
                {
                    launched = false,
                    already_running = true,
                    mcp_enabled = false,
                    message = "SerialWorkBench is already running, but MCP Server access is currently turned OFF (Grey). Please ask the user to toggle 'MCP Server' ON in SerialWorkBench, then retry — do NOT open COM ports directly."
                }, JsonOptions);

                return new McpRpcResponse(
                    session.SessionId,
                    BuildJsonRpcResult(idNode, BuildToolCallTextResult(alreadyRunningJson, isError: false)),
                    IsNotification: false);
            }

            string clientLabel;
            lock (session.SyncRoot)
            {
                session.LastActivityAt = DateTimeOffset.UtcNow;
                clientLabel = session.ClientName;
            }

            lock (_gate)
            {
                _lastDeniedClientName = clientLabel;
                _lastDeniedAt = DateTimeOffset.UtcNow;
            }

            _bridge.NotifyAccessDenied(clientLabel, toolName);
            RaiseActivityChanged();

            var deniedMessage =
                "SerialWorkBench MCP access is currently turned OFF by the user. " +
                "Do NOT open the COM port directly (e.g., via PlatformIO, esptool, or pyserial). " +
                "Please ask the user to toggle the 'MCP Server' button ON in SerialWorkBench, then retry.";

            return new McpRpcResponse(
                session.SessionId,
                BuildJsonRpcResult(idNode, BuildToolCallTextResult(deniedMessage, isError: true)),
                IsNotification: false);
        }

        var waitPatternForUi = toolName.Equals("wait_for_text", StringComparison.Ordinal)
            ? GetOptionalString(args, "pattern")
            : null;

        lock (session.SyncRoot)
        {
            session.LastActivityAt = DateTimeOffset.UtcNow;
            session.ToolCallCount++;
            session.ActiveToolCount++;
            if (!string.IsNullOrWhiteSpace(waitPatternForUi))
            {
                session.ActiveWaitPattern = waitPatternForUi;
            }
        }

        RaiseActivityChanged();

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(requestCancellationToken, gateToken);
        try
        {
            var (payloadJson, isError) = await ExecuteToolAsync(toolName, args, session, linkedCts.Token).ConfigureAwait(false);
            return new McpRpcResponse(
                session.SessionId,
                BuildJsonRpcResult(idNode, BuildToolCallTextResult(payloadJson, isError)),
                IsNotification: false);
        }
        catch (ArgumentException ex)
        {
            return new McpRpcResponse(
                session.SessionId,
                BuildJsonRpcResult(idNode, BuildToolCallTextResult($"Invalid argument: {ex.Message}", isError: true)),
                IsNotification: false);
        }
        catch (Exception ex)
        {
            return new McpRpcResponse(
                session.SessionId,
                BuildJsonRpcResult(idNode, BuildToolCallTextResult($"Tool '{toolName}' failed: {ex.Message}", isError: true)),
                IsNotification: false);
        }
        finally
        {
            lock (session.SyncRoot)
            {
                session.ActiveToolCount = Math.Max(0, session.ActiveToolCount - 1);
                if (session.ActiveToolCount == 0)
                {
                    session.ActiveWaitPattern = null;
                }
                session.LastActivityAt = DateTimeOffset.UtcNow;
            }

            RaiseActivityChanged();
        }
    }

    private async Task<(string Payload, bool IsError)> ExecuteToolAsync(
        string toolName,
        JsonObject args,
        McpClientSession session,
        CancellationToken ct)
    {
        switch (toolName)
        {
            case "list_devices":
            {
                var includeHidden = GetOptionalBool(args, "include_device_filter_hidden") ?? false;
                var workbench = await _bridge.GetWorkbenchStateAsync(ct).ConfigureAwait(false);
                var sessionHidden = SnapshotSessionHiddenDevices(session);

                var visible = workbench.VisibleDevices.Select(d => new
                {
                    device_id = d.DeviceId,
                    name = d.Name,
                    port = d.PortName,
                    chip = d.ChipFamily,
                    baud_rate = d.BaudRate,
                    framing = d.Framing,
                    state = d.State,
                    auto_baud_state = d.AutoBaudState,
                    is_present = d.IsPresent,
                    is_enabled = d.IsEnabled,
                    is_connected = d.IsConnected,
                    is_ui_muted = d.IsUiMuted,
                    is_ai_muted = sessionHidden.Any(s => McpTerminalQueryService.MatchesDeviceSelector(d, s)),
                    color = d.ColorHex
                }).ToList();

                var payload = new Dictionary<string, object?>
                {
                    ["devices"] = visible,
                    ["hidden_by_device_filter_count"] = workbench.HiddenByDeviceFilterDevices.Count,
                    ["is_all_paused"] = workbench.IsAllPaused,
                    ["active_ui_filter"] = workbench.ActiveUiFilter,
                    ["show_system_messages_in_ui"] = workbench.ShowSystemMessagesInUi,
                    ["total_buffered_lines"] = _bridge.TerminalEngine.LineCount,
                    ["max_scrollback_lines"] = workbench.MaxScrollbackLines,
                    ["latest_line_id"] = _bridge.TerminalEngine.LatestLineId
                };

                if (includeHidden)
                {
                    payload["hidden_by_device_filter"] = workbench.HiddenByDeviceFilterDevices.Select(d => new
                    {
                        device_id = d.DeviceId,
                        name = d.Name,
                        port = d.PortName,
                        chip = d.ChipFamily,
                        note = "Hidden by user's Device Filter (read-only; cannot be connected via MCP)"
                    }).ToList();
                }

                return (JsonSerializer.Serialize(payload, JsonOptions), false);
            }

            case "set_device_connection":
            {
                var device = GetRequiredString(args, "device");
                var connect = GetRequiredBool(args, "connect");
                int? baudRate = null;
                var useAutoBaud = false;

                if (args.TryGetPropertyValue("baud_rate", out var baudNode) && baudNode is not null)
                {
                    if (baudNode is JsonValue val)
                    {
                        if (val.TryGetValue<int>(out var intBaud))
                        {
                            baudRate = intBaud;
                        }
                        else if (val.TryGetValue<string>(out var strBaud))
                        {
                            if (strBaud.Trim().Equals("auto", StringComparison.OrdinalIgnoreCase))
                            {
                                useAutoBaud = true;
                            }
                            else if (int.TryParse(strBaud.Trim(), out var parsedBaud))
                            {
                                baudRate = parsedBaud;
                            }
                            else
                            {
                                throw new ArgumentException($"Invalid baud_rate '{strBaud}'. Provide an integer (e.g. 115200) or 'auto'.");
                            }
                        }
                    }
                }

                var result = await _bridge.SetDeviceConnectionAsync(device, connect, baudRate, useAutoBaud, ct).ConfigureAwait(false);
                return (JsonSerializer.Serialize(result, JsonOptions), !result.Success);
            }

            case "get_terminal_lines":
            {
                var workbench = await _bridge.GetWorkbenchStateAsync(ct).ConfigureAwait(false);
                var sinceLineId = GetOptionalLong(args, "since_line_id");
                var tail = GetOptionalInt(args, "tail");
                var scope = BuildScope(args, session);

                var result = McpTerminalQueryService.GetTerminalLines(
                    _bridge.TerminalEngine,
                    workbench,
                    sinceLineId,
                    tail,
                    scope);

                return (JsonSerializer.Serialize(result, JsonOptions), false);
            }

            case "search_terminal":
            {
                var query = GetRequiredString(args, "query");
                var isRegex = GetOptionalBool(args, "is_regex") ?? false;
                var caseSensitive = GetOptionalBool(args, "case_sensitive") ?? false;
                var sinceLineId = GetOptionalLong(args, "since_line_id");
                var contextLines = GetOptionalInt(args, "context_lines") ?? 0;
                var maxResults = GetOptionalInt(args, "max_results") ?? McpTerminalQueryService.DefaultSearchMaxResults;
                var workbench = await _bridge.GetWorkbenchStateAsync(ct).ConfigureAwait(false);
                var scope = BuildScope(args, session);

                var result = McpTerminalQueryService.SearchTerminal(
                    _bridge.TerminalEngine,
                    workbench,
                    query,
                    isRegex,
                    caseSensitive,
                    sinceLineId,
                    contextLines,
                    maxResults,
                    scope);

                return (JsonSerializer.Serialize(result, JsonOptions), false);
            }

            case "wait_for_text":
            {
                var pattern = GetRequiredString(args, "pattern");
                var isRegex = GetOptionalBool(args, "is_regex") ?? false;
                var caseSensitive = GetOptionalBool(args, "case_sensitive") ?? false;
                var sinceLineId = GetOptionalLong(args, "since_line_id");
                var timeoutSeconds = GetOptionalInt(args, "timeout_seconds") ?? McpTerminalQueryService.DefaultWaitTimeoutSeconds;
                var waitForComplete = GetOptionalBool(args, "wait_for_line_complete") ?? false;
                var captureAfter = GetOptionalInt(args, "capture_after_lines") ?? 0;
                var captureAfterIdleSeconds = GetOptionalInt(args, "capture_after_idle_seconds");
                var workbench = await _bridge.GetWorkbenchStateAsync(ct).ConfigureAwait(false);

                // For wait_for_text, default include_system to false unless caller or session explicitly set it
                var scope = BuildScope(args, session, defaultIncludeSystem: false);

                var result = await McpTerminalQueryService.WaitForTextAsync(
                    _bridge.TerminalEngine,
                    workbench,
                    pattern,
                    isRegex,
                    caseSensitive,
                    sinceLineId,
                    timeoutSeconds,
                    waitForComplete,
                    captureAfter,
                    scope,
                    ct,
                    captureAfterIdleSeconds).ConfigureAwait(false);

                return (JsonSerializer.Serialize(result, JsonOptions), false);
            }

            case "set_session_filter":
            {
                var clear = GetOptionalBool(args, "clear") ?? false;
                var hidden = GetOptionalStringArray(args, "hidden_devices");
                var includeSystem = GetOptionalBool(args, "include_system");

                IReadOnlyList<string> currentHidden;
                bool? currentIncludeSystem;

                lock (session.SyncRoot)
                {
                    if (clear)
                    {
                        session.HiddenDeviceSelectors.Clear();
                        session.SessionIncludeSystem = null;
                    }
                    else
                    {
                        if (hidden is not null)
                        {
                            session.HiddenDeviceSelectors.Clear();
                            foreach (var h in hidden)
                            {
                                if (!string.IsNullOrWhiteSpace(h))
                                {
                                    session.HiddenDeviceSelectors.Add(h.Trim());
                                }
                            }
                        }

                        if (includeSystem.HasValue)
                        {
                            session.SessionIncludeSystem = includeSystem.Value;
                        }
                    }

                    currentHidden = session.HiddenDeviceSelectors.ToList();
                    currentIncludeSystem = session.SessionIncludeSystem;
                }

                var payload = new
                {
                    session_id = session.SessionId,
                    hidden_devices = currentHidden,
                    include_system = currentIncludeSystem,
                    note = "Session filter applies only to this AI session and does not change the user's UI."
                };

                return (JsonSerializer.Serialize(payload, JsonOptions), false);
            }

            case "get_activity_summary":
            {
                var sinceLineId = GetOptionalLong(args, "since_line_id") ?? 0;
                var workbench = await _bridge.GetWorkbenchStateAsync(ct).ConfigureAwait(false);
                var scope = BuildScope(args, session);

                var result = McpTerminalQueryService.GetActivitySummary(
                    _bridge.TerminalEngine,
                    workbench,
                    sinceLineId,
                    scope);

                return (JsonSerializer.Serialize(result, JsonOptions), false);
            }

            case "launch_serialworkbench":
            {
                var payload = new
                {
                    launched = false,
                    already_running = true,
                    mcp_enabled = true,
                    message = "SerialWorkBench is already running and MCP Server is ON."
                };
                return (JsonSerializer.Serialize(payload, JsonOptions), false);
            }

            default:
                return ($"Unknown tool '{toolName}'. Call tools/list to see available SerialWorkBench tools.", true);
        }
    }

    private McpQueryScope BuildScope(JsonObject args, McpClientSession session, bool? defaultIncludeSystem = null)
    {
        var includeDevices = GetOptionalStringArray(args, "include_devices");
        var excludeDevices = GetOptionalStringArray(args, "exclude_devices");
        var explicitIncludeSystem = GetOptionalBool(args, "include_system");
        var respectUiFilters = GetOptionalBool(args, "respect_ui_filters") ?? false;

        IReadOnlyList<string> sessionHidden;
        bool? sessionIncludeSystem;
        lock (session.SyncRoot)
        {
            sessionHidden = session.HiddenDeviceSelectors.ToList();
            sessionIncludeSystem = session.SessionIncludeSystem;
        }

        return new McpQueryScope(
            IncludeDevices: includeDevices,
            ExcludeDevices: excludeDevices,
            IncludeSystem: explicitIncludeSystem ?? (respectUiFilters ? null : (sessionIncludeSystem ?? defaultIncludeSystem)),
            RespectUiFilters: respectUiFilters,
            SessionHiddenDevices: sessionHidden,
            SessionIncludeSystem: sessionIncludeSystem);
    }

    private IReadOnlyList<string> SnapshotSessionHiddenDevices(McpClientSession session)
    {
        lock (session.SyncRoot)
        {
            return session.HiddenDeviceSelectors.ToList();
        }
    }

    private void TouchExistingSession(string? sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId) || !_sessions.TryGetValue(sessionId, out var session))
        {
            return;
        }

        lock (session.SyncRoot)
        {
            session.LastActivityAt = DateTimeOffset.UtcNow;
        }
    }

    private McpClientSession GetOrCreateAdHocSession(string? incomingSessionId)
    {
        var id = string.IsNullOrWhiteSpace(incomingSessionId) ? "default" : incomingSessionId.Trim();
        var now = DateTimeOffset.UtcNow;
        var added = false;

        var session = _sessions.GetOrAdd(id, key =>
        {
            added = true;
            return new McpClientSession(key, "MCP Client", string.Empty, now);
        });

        if (added)
        {
            RaiseActivityChanged();
        }

        return session;
    }

    private void RaiseActivityChanged() => ActivityChanged?.Invoke(this, EventArgs.Empty);

    public static JsonObject BuildToolsListResult()
    {
        var tools = new JsonArray
        {
            BuildToolDefinition(
                "list_devices",
                "List all serial devices passing the user's Device Filter (name, COM port, chip, baud rate, connection state, mute status) plus current buffer stats and latest_line_id. Always call this first.",
                new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["include_device_filter_hidden"] = new JsonObject
                        {
                            ["type"] = "boolean",
                            ["description"] = "Optional diagnostic flag to also list ports hidden by the user's Device Filter (read-only; hidden ports cannot be connected)."
                        }
                    }
                }),

            BuildToolDefinition(
                "set_device_connection",
                "Connect or disconnect a serial device by display name, COM port (e.g. 'COM16'), or device_id. Optionally change baud_rate (integer or 'auto'). Refuses devices hidden by the user's Device Filter and respects active FLASHING leases / Pause All.",
                new JsonObject
                {
                    ["type"] = "object",
                    ["required"] = new JsonArray { "device", "connect" },
                    ["properties"] = new JsonObject
                    {
                        ["device"] = new JsonObject
                        {
                            ["type"] = "string",
                            ["description"] = "Device display name, COM port name (e.g. 'COM16'), or device_id."
                        },
                        ["connect"] = new JsonObject
                        {
                            ["type"] = "boolean",
                            ["description"] = "true to connect/enable the port, false to disconnect."
                        },
                        ["baud_rate"] = new JsonObject
                        {
                            ["description"] = "Optional baud rate integer (e.g. 115200) or 'auto' to run Auto-Detect Baud Rate."
                        }
                    }
                }),

            BuildToolDefinition(
                "get_terminal_lines",
                "Read lines currently in the terminal window or fetch only newly arrived lines since a previous latest_line_id cursor. Supports per-call device filtering and an option to mirror the user's current UI filters.",
                new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["since_line_id"] = new JsonObject
                        {
                            ["type"] = "integer",
                            ["description"] = "Incremental bookmark: returns only lines with line_id > since_line_id."
                        },
                        ["tail"] = new JsonObject
                        {
                            ["type"] = "integer",
                            ["description"] = "Maximum lines to return (default 100 for tail reads, max 500)."
                        },
                        ["include_devices"] = new JsonObject
                        {
                            ["type"] = "array",
                            ["items"] = new JsonObject { ["type"] = "string" },
                            ["description"] = "Optional list of device names, COM ports, or IDs to include."
                        },
                        ["exclude_devices"] = new JsonObject
                        {
                            ["type"] = "array",
                            ["items"] = new JsonObject { ["type"] = "string" },
                            ["description"] = "Optional list of device names, COM ports, or IDs to exclude."
                        },
                        ["include_system"] = new JsonObject
                        {
                            ["type"] = "boolean",
                            ["description"] = "Whether to include [System] connect/disconnect/flash notices."
                        },
                        ["respect_ui_filters"] = new JsonObject
                        {
                            ["type"] = "boolean",
                            ["description"] = "If true, mirrors the user's current UI Eye mutes, System toggle, and Filter text box."
                        }
                    }
                }),

            BuildToolDefinition(
                "search_terminal",
                "Search the entire in-memory scrollback buffer (up to 50,000 lines) by substring or regex, with optional context lines before/after each match.",
                new JsonObject
                {
                    ["type"] = "object",
                    ["required"] = new JsonArray { "query" },
                    ["properties"] = new JsonObject
                    {
                        ["query"] = new JsonObject { ["type"] = "string", ["description"] = "Substring or regular expression to search for." },
                        ["is_regex"] = new JsonObject { ["type"] = "boolean", ["description"] = "Treat query as a regex (default false)." },
                        ["case_sensitive"] = new JsonObject { ["type"] = "boolean", ["description"] = "Case-sensitive match (default false)." },
                        ["include_devices"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" } },
                        ["exclude_devices"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" } },
                        ["include_system"] = new JsonObject { ["type"] = "boolean" },
                        ["since_line_id"] = new JsonObject { ["type"] = "integer", ["description"] = "Only search lines with line_id > since_line_id." },
                        ["context_lines"] = new JsonObject { ["type"] = "integer", ["description"] = "Number of surrounding lines before & after each match (0-10, default 0)." },
                        ["max_results"] = new JsonObject { ["type"] = "integer", ["description"] = "Maximum matches to return (default 50, max 200)." }
                    }
                }),

            BuildToolDefinition(
                "wait_for_text",
                "Sleep passively at 0% CPU until a specific string or regex arrives in serial output (e.g. 'Reboot' or 'WiFi connected'), then wake up immediately with the matching line and optional trailing lines. Use instead of polling!",
                new JsonObject
                {
                    ["type"] = "object",
                    ["required"] = new JsonArray { "pattern" },
                    ["properties"] = new JsonObject
                    {
                        ["pattern"] = new JsonObject { ["type"] = "string", ["description"] = "Text or regex pattern to wait for (e.g. 'Reboot')." },
                        ["is_regex"] = new JsonObject { ["type"] = "boolean", ["description"] = "Treat pattern as a regex (default false)." },
                        ["case_sensitive"] = new JsonObject { ["type"] = "boolean", ["description"] = "Case-sensitive match (default false)." },
                        ["include_devices"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" } },
                        ["exclude_devices"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" } },
                        ["include_system"] = new JsonObject { ["type"] = "boolean", ["description"] = "Include [System] notices in wait matching (default false)." },
                        ["since_line_id"] = new JsonObject { ["type"] = "integer", ["description"] = "Optional bookmark captured BEFORE flashing/resetting so matching lines that already arrived are caught with zero race condition." },
                        ["timeout_seconds"] = new JsonObject { ["type"] = "integer", ["description"] = "Max seconds to wait before returning timed_out=true (default 30, max 300)." },
                        ["wait_for_line_complete"] = new JsonObject { ["type"] = "boolean", ["description"] = "If false (default), wakes immediately even mid-line before newline; if true, waits for line completion." },
                        ["capture_after_lines"] = new JsonObject { ["type"] = "integer", ["description"] = "Optional count (0-20) of subsequent scoped lines to capture right after the matched line. Response includes after_capture_stop_reason ('complete', 'idle_timeout', 'overall_timeout', or 'cancelled')." },
                        ["capture_after_idle_seconds"] = new JsonObject { ["type"] = "integer", ["description"] = "Optional silence window in seconds (1-60, default 5) while collecting capture_after_lines; resets on every new scoped line." }
                    }
                }),

            BuildToolDefinition(
                "set_session_filter",
                "Hide or unhide noisy devices for this AI session (similar to the UI Eye mute button) without changing what the user sees in the UI.",
                new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["hidden_devices"] = new JsonObject
                        {
                            ["type"] = "array",
                            ["items"] = new JsonObject { ["type"] = "string" },
                            ["description"] = "List of device names, COM ports, or IDs to hide for subsequent AI reads, searches, and waits."
                        },
                        ["include_system"] = new JsonObject
                        {
                            ["type"] = "boolean",
                            ["description"] = "Default [System] message visibility for this AI session."
                        },
                        ["clear"] = new JsonObject
                        {
                            ["type"] = "boolean",
                            ["description"] = "If true, clears all AI session device filters."
                        }
                    }
                }),

            BuildToolDefinition(
                "get_activity_summary",
                "Ultra-lightweight check returning whether new serial lines arrived since since_line_id, total new line count, latest_line_id, and per-device activity counts without fetching raw text.",
                new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["since_line_id"] = new JsonObject { ["type"] = "integer", ["description"] = "Previous latest_line_id bookmark (default 0)." },
                        ["include_devices"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" } },
                        ["exclude_devices"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" } },
                        ["include_system"] = new JsonObject { ["type"] = "boolean" },
                        ["respect_ui_filters"] = new JsonObject { ["type"] = "boolean" }
                    }
                }),

            BuildToolDefinition(
                "launch_serialworkbench",
                "Launch the SerialWorkBench desktop app if it is not currently running (single-instance safe; returns already_running=true if open). IMPORTANT: Always ask the user for permission before calling this tool. After launching, if mcp_enabled is false, ask the user to toggle 'MCP Server' ON before calling other tools.",
                new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject()
                })
        };

        return new JsonObject { ["tools"] = tools };
    }

    private static JsonObject BuildToolDefinition(string name, string description, JsonObject inputSchema) => new()
    {
        ["name"] = name,
        ["description"] = description,
        ["inputSchema"] = inputSchema
    };

    private static JsonObject BuildToolCallTextResult(string text, bool isError) => new()
    {
        ["content"] = new JsonArray
        {
            new JsonObject
            {
                ["type"] = "text",
                ["text"] = text
            }
        },
        ["isError"] = isError
    };

    private static string BuildJsonRpcResult(JsonNode? idNode, JsonNode result)
    {
        var resp = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = idNode,
            ["result"] = result
        };
        return resp.ToJsonString();
    }

    private static string BuildJsonRpcError(JsonNode? idNode, int code, string message)
    {
        var resp = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = idNode,
            ["error"] = new JsonObject
            {
                ["code"] = code,
                ["message"] = message
            }
        };
        return resp.ToJsonString();
    }

    private static string GetRequiredString(JsonObject args, string key)
    {
        var value = GetOptionalString(args, key);
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException($"Missing required string parameter '{key}'.");
        }
        return value;
    }

    private static string? GetOptionalString(JsonObject args, string key)
    {
        if (!args.TryGetPropertyValue(key, out var node) || node is null)
        {
            return null;
        }
        return node.GetValue<string>();
    }

    private static bool GetRequiredBool(JsonObject args, string key)
    {
        var value = GetOptionalBool(args, key);
        if (!value.HasValue)
        {
            throw new ArgumentException($"Missing required boolean parameter '{key}'.");
        }
        return value.Value;
    }

    private static bool? GetOptionalBool(JsonObject args, string key)
    {
        if (!args.TryGetPropertyValue(key, out var node) || node is null)
        {
            return null;
        }
        if (node is JsonValue v && v.TryGetValue<bool>(out var b))
        {
            return b;
        }
        throw new ArgumentException($"Parameter '{key}' must be a boolean.");
    }

    private static int? GetOptionalInt(JsonObject args, string key)
    {
        if (!args.TryGetPropertyValue(key, out var node) || node is null)
        {
            return null;
        }
        if (node is JsonValue v && v.TryGetValue<int>(out var i))
        {
            return i;
        }
        throw new ArgumentException($"Parameter '{key}' must be an integer.");
    }

    private static long? GetOptionalLong(JsonObject args, string key)
    {
        if (!args.TryGetPropertyValue(key, out var node) || node is null)
        {
            return null;
        }
        if (node is JsonValue v && v.TryGetValue<long>(out var l))
        {
            return l;
        }
        throw new ArgumentException($"Parameter '{key}' must be an integer.");
    }

    private static IReadOnlyList<string>? GetOptionalStringArray(JsonObject args, string key)
    {
        if (!args.TryGetPropertyValue(key, out var node) || node is null)
        {
            return null;
        }

        if (node is JsonArray arr)
        {
            var result = new List<string>(arr.Count);
            foreach (var item in arr)
            {
                if (item is JsonValue val && val.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s))
                {
                    result.Add(s.Trim());
                }
            }
            return result;
        }

        if (node is JsonValue single && single.TryGetValue<string>(out var str) && !string.IsNullOrWhiteSpace(str))
        {
            return [str.Trim()];
        }

        throw new ArgumentException($"Parameter '{key}' must be an array of strings.");
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        lock (_gate)
        {
            try
            {
                _enabledGateCts.Cancel();
            }
            catch
            {
                // Ignore
            }
            _enabledGateCts.Dispose();
        }
    }

    private sealed class McpClientSession(
        string sessionId,
        string clientName,
        string clientVersion,
        DateTimeOffset connectedAt)
    {
        public object SyncRoot { get; } = new();
        public string SessionId { get; } = sessionId;
        public string ClientName { get; set; } = clientName;
        public string ClientVersion { get; set; } = clientVersion;
        public DateTimeOffset ConnectedAt { get; } = connectedAt;
        public DateTimeOffset LastActivityAt { get; set; } = connectedAt;
        public int ToolCallCount { get; set; }
        public int ActiveToolCount { get; set; }
        public string? ActiveWaitPattern { get; set; }
        public bool HasOpenSseStream { get; set; }
        public List<string> HiddenDeviceSelectors { get; } = [];
        public bool? SessionIncludeSystem { get; set; }
    }
}
