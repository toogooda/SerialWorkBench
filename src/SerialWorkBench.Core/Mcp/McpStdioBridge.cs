using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SerialWorkBench.Core.Models;
using SerialWorkBench.Core.Persistence;

namespace SerialWorkBench.Core.Mcp;

/// <summary>
/// Resilient headless stdio-to-HTTP MCP bridge (`SerialWorkBench.App.exe --mcp-bridge`).
/// Stays alive for the entire AI IDE session so tools never detach when SerialWorkBench is closed,
/// opened late, restarted, or rebuilt. Automatically tracks McpPort from settings.json, replays the
/// AI client's identity on reconnect, and sends DELETE /mcp on clean exit.
/// </summary>
public sealed class McpStdioBridge : IDisposable
{
    private const string DefaultProtocolVersion = "2025-03-26";

    private readonly Func<int> _portProvider;
    private readonly string _appVersion;
    private readonly Func<bool> _appLauncher;
    private readonly HttpClient _httpClient;
    private readonly HttpClient _sseClient;
    private readonly SemaphoreSlim _stdoutLock = new(1, 1);
    private readonly SemaphoreSlim _sessionLock = new(1, 1);
    private readonly object _stateLock = new();

    private string _cachedClientName = "MCP Client";
    private string _cachedClientVersion = string.Empty;
    private string _cachedProtocolVersion = DefaultProtocolVersion;
    private string? _upstreamSessionId;
    private int _upstreamPort;
    private bool _clientInitialized;
    private bool _disposed;

    public McpStdioBridge(Func<int> portProvider, string appVersion, Func<bool>? appLauncher = null)
    {
        _portProvider = portProvider ?? throw new ArgumentNullException(nameof(portProvider));
        _appVersion = string.IsNullOrWhiteSpace(appVersion) ? "1.1.0" : appVersion;
        _appLauncher = appLauncher ?? LaunchCurrentAppExecutable;

        _httpClient = new HttpClient
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        _sseClient = new HttpClient
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
    }

    public static async Task<int> RunStdioAsync(string[] args, string appVersion, CancellationToken cancellationToken = default)
    {
        int? portOverride = ParsePortArg(args);
        var settingsStore = new JsonAppSettingsStore();

        int ResolvePort()
        {
            if (portOverride is >= AppSettings.MinMcpPort and <= AppSettings.MaxMcpPort)
            {
                return portOverride.Value;
            }

            try
            {
                return settingsStore.Load().McpPort;
            }
            catch
            {
                return AppSettings.DefaultMcpPort;
            }
        }

        using var bridge = new McpStdioBridge(ResolvePort, appVersion);
        using var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false), detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);
        using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false), bufferSize: 4096, leaveOpen: true)
        {
            AutoFlush = true,
            NewLine = "\n"
        };

        await bridge.RunAsync(input, output, cancellationToken).ConfigureAwait(false);
        return 0;
    }

    public async Task RunAsync(TextReader input, TextWriter output, CancellationToken cancellationToken = default)
    {
        using var presenceCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var presenceTask = Task.Run(() => RunBackgroundPresenceLoopAsync(presenceCts.Token), presenceCts.Token);
        var inFlightTasks = new List<Task>();

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var line = await input.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (line is null)
                {
                    break; // Parent IDE closed stdin -> drain pending replies, then exit cleanly
                }

                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                // Process each JSON-RPC message concurrently so long wait_for_text calls don't block ping or other calls
                var task = Task.Run(async () =>
                {
                    var responseJson = await HandleIncomingMessageAsync(line, cancellationToken).ConfigureAwait(false);
                    if (responseJson is not null)
                    {
                        await WriteLineLockedAsync(output, responseJson, cancellationToken).ConfigureAwait(false);
                    }
                }, cancellationToken);

                lock (inFlightTasks)
                {
                    inFlightTasks.RemoveAll(t => t.IsCompleted);
                    inFlightTasks.Add(task);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Clean shutdown
        }
        catch (IOException)
        {
            // Parent closed pipe
        }
        finally
        {
            Task[] pending;
            lock (inFlightTasks)
            {
                pending = inFlightTasks.Where(t => !t.IsCompleted).ToArray();
            }

            if (pending.Length > 0 && !cancellationToken.IsCancellationRequested)
            {
                try
                {
                    await Task.WhenAll(pending).WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
                }
                catch
                {
                    // Best-effort drain on EOF
                }
            }

            presenceCts.Cancel();
            await TryCloseUpstreamSessionAsync().ConfigureAwait(false);

            try
            {
                await presenceTask.WaitAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false);
            }
            catch
            {
                // Best-effort presence loop drain
            }
        }
    }

    private async Task<string?> HandleIncomingMessageAsync(string rawJson, CancellationToken ct)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(rawJson);
        }
        catch (JsonException ex)
        {
            return BuildJsonRpcError(null, -32700, $"Parse error: {ex.Message}");
        }

        if (root is not JsonObject obj)
        {
            return BuildJsonRpcError(null, -32600, "Invalid JSON-RPC request object.");
        }

        var idNode = obj["id"]?.DeepClone();
        var isNotification = !obj.ContainsKey("id");
        var method = obj["method"]?.GetValue<string>() ?? string.Empty;
        var paramsObj = obj["params"] as JsonObject;

        switch (method)
        {
            case "initialize":
                return await HandleLocalInitializeAsync(idNode, paramsObj, ct).ConfigureAwait(false);

            case "notifications/initialized":
            case "notifications/cancelled":
                return null;

            case "ping":
                return BuildJsonRpcResult(idNode, new JsonObject());

            case "tools/list":
                return BuildJsonRpcResult(idNode, McpProtocolHandler.BuildToolsListResult());

            case "resources/list":
                return BuildJsonRpcResult(idNode, new JsonObject { ["resources"] = new JsonArray() });

            case "prompts/list":
                return BuildJsonRpcResult(idNode, new JsonObject { ["prompts"] = new JsonArray() });

            case "tools/call":
            {
                var toolName = paramsObj?["name"]?.GetValue<string>()?.Trim();
                if (string.Equals(toolName, "launch_serialworkbench", StringComparison.Ordinal))
                {
                    return await HandleLaunchSerialWorkBenchAsync(idNode, ct).ConfigureAwait(false);
                }

                return await ForwardToolCallAsync(idNode, rawJson, ct).ConfigureAwait(false);
            }

            default:
                return isNotification
                    ? null
                    : BuildJsonRpcError(idNode, -32601, $"Method not found: '{method}'");
        }
    }

    private Task<string> HandleLocalInitializeAsync(JsonNode? idNode, JsonObject? paramsObj, CancellationToken ct)
    {
        var clientInfo = paramsObj?["clientInfo"] as JsonObject;
        var clientName = clientInfo?["name"]?.GetValue<string>()?.Trim();
        var clientVersion = clientInfo?["version"]?.GetValue<string>()?.Trim() ?? string.Empty;
        var requestedProtocol = paramsObj?["protocolVersion"]?.GetValue<string>()?.Trim();
        var negotiatedProtocol = requestedProtocol is "2024-11-05" or "2025-03-26" or "2025-06-18"
            ? requestedProtocol
            : DefaultProtocolVersion;

        lock (_stateLock)
        {
            _cachedClientName = string.IsNullOrWhiteSpace(clientName) ? "MCP Client" : clientName;
            _cachedClientVersion = clientVersion;
            _cachedProtocolVersion = negotiatedProtocol;
            _clientInitialized = true;
        }

        // Background presence loop will attach immediately if SerialWorkBench is open (keeps initialize instant!)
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
                ["version"] = _appVersion
            },
            ["instructions"] = McpSkillDocument.BuildInstructions()
        };

        return Task.FromResult(BuildJsonRpcResult(idNode, result));
    }

    private async Task<string> ForwardToolCallAsync(JsonNode? idNode, string rawJson, CancellationToken ct)
    {
        // Attempt up to 2 times: if SerialWorkBench restarted mid-session (HTTP 404 or reset), re-initialize transparently once.
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var forceReinit = attempt > 0;
            var (port, sessionId) = await EnsureUpstreamSessionAsync(forceReinit, ct).ConfigureAwait(false);
            if (sessionId is null)
            {
                return BuildNotRunningToolError(idNode, port);
            }

            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, McpSkillDocument.GetEndpointUrl(port))
                {
                    Content = new StringContent(rawJson, Encoding.UTF8, "application/json")
                };
                req.Headers.Add("Mcp-Session-Id", sessionId);

                using var resp = await _httpClient.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
                if (resp.StatusCode == HttpStatusCode.NotFound && attempt == 0)
                {
                    InvalidateUpstreamSession(sessionId);
                    continue;
                }

                var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(body))
                {
                    return body;
                }

                return BuildToolError(idNode, $"SerialWorkBench returned empty HTTP {(int)resp.StatusCode} response.");
            }
            catch (HttpRequestException)
            {
                InvalidateUpstreamSession(sessionId);
                if (attempt == 0)
                {
                    continue;
                }

                return BuildNotRunningToolError(idNode, port);
            }
            catch (IOException)
            {
                InvalidateUpstreamSession(sessionId);
                if (attempt == 0)
                {
                    continue;
                }

                return BuildNotRunningToolError(idNode, port);
            }
        }

        return BuildNotRunningToolError(idNode, _portProvider());
    }

    private async Task<(int Port, string? SessionId)> EnsureUpstreamSessionAsync(bool forceReinit, CancellationToken ct)
    {
        var targetPort = _portProvider();

        if (!forceReinit)
        {
            lock (_stateLock)
            {
                if (!string.IsNullOrWhiteSpace(_upstreamSessionId) && _upstreamPort == targetPort)
                {
                    return (targetPort, _upstreamSessionId);
                }
            }
        }

        await _sessionLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            targetPort = _portProvider();
            if (!forceReinit)
            {
                lock (_stateLock)
                {
                    if (!string.IsNullOrWhiteSpace(_upstreamSessionId) && _upstreamPort == targetPort)
                    {
                        return (targetPort, _upstreamSessionId);
                    }
                }
            }

            string clientName;
            string clientVersion;
            string protocolVersion;
            lock (_stateLock)
            {
                clientName = _cachedClientName;
                clientVersion = _cachedClientVersion;
                protocolVersion = _cachedProtocolVersion;
            }

            var initPayload = new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = 1,
                ["method"] = "initialize",
                ["params"] = new JsonObject
                {
                    ["protocolVersion"] = protocolVersion,
                    ["capabilities"] = new JsonObject(),
                    ["clientInfo"] = new JsonObject
                    {
                        ["name"] = clientName,
                        ["version"] = clientVersion
                    }
                }
            };

            try
            {
                using var initCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                initCts.CancelAfter(TimeSpan.FromSeconds(2));

                using var req = new HttpRequestMessage(HttpMethod.Post, McpSkillDocument.GetEndpointUrl(targetPort))
                {
                    Content = new StringContent(initPayload.ToJsonString(), Encoding.UTF8, "application/json")
                };

                using var resp = await _httpClient.SendAsync(req, initCts.Token).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    return (targetPort, null);
                }

                if (resp.Headers.TryGetValues("Mcp-Session-Id", out var values))
                {
                    var newSessionId = values.FirstOrDefault()?.Trim();
                    if (!string.IsNullOrWhiteSpace(newSessionId))
                    {
                        lock (_stateLock)
                        {
                            _upstreamSessionId = newSessionId;
                            _upstreamPort = targetPort;
                        }
                        return (targetPort, newSessionId);
                    }
                }

                return (targetPort, null);
            }
            catch
            {
                return (targetPort, null);
            }
        }
        finally
        {
            _sessionLock.Release();
        }
    }

    private void InvalidateUpstreamSession(string? sessionId)
    {
        lock (_stateLock)
        {
            if (sessionId is null || string.Equals(_upstreamSessionId, sessionId, StringComparison.Ordinal))
            {
                _upstreamSessionId = null;
            }
        }
    }

    /// <summary>
    /// Quietly maintains presence with SerialWorkBench whenever the GUI app is open so the status bar
    /// automatically shows the connected AI client, and silently reconnects whenever SerialWorkBench restarts.
    /// </summary>
    private async Task RunBackgroundPresenceLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                bool initialized;
                lock (_stateLock)
                {
                    initialized = _clientInitialized;
                }

                if (!initialized)
                {
                    await Task.Delay(250, ct).ConfigureAwait(false);
                    continue;
                }

                var (port, sessionId) = await EnsureUpstreamSessionAsync(forceReinit: false, ct).ConfigureAwait(false);
                if (sessionId is null)
                {
                    await Task.Delay(2500, ct).ConfigureAwait(false);
                    continue;
                }

                using var req = new HttpRequestMessage(HttpMethod.Get, McpSkillDocument.GetEndpointUrl(port));
                req.Headers.Add("Accept", "text/event-stream");
                req.Headers.Add("Mcp-Session-Id", sessionId);

                using var resp = await _sseClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                if (resp.StatusCode == HttpStatusCode.NotFound)
                {
                    InvalidateUpstreamSession(sessionId);
                    continue;
                }

                if (!resp.IsSuccessStatusCode)
                {
                    await Task.Delay(2500, ct).ConfigureAwait(false);
                    continue;
                }

                using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                var buffer = new byte[512];
                while (!ct.IsCancellationRequested)
                {
                    var read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
                    if (read == 0)
                    {
                        break; // SerialWorkBench closed -> clear session and wait calmly for it to reopen
                    }

                    // If user changed McpPort in settings.json, reconnect to new port
                    if (_portProvider() != port)
                    {
                        break;
                    }
                }

                InvalidateUpstreamSession(sessionId);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                InvalidateUpstreamSession(null);
            }

            try
            {
                await Task.Delay(2500, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task TryCloseUpstreamSessionAsync()
    {
        string? sessionId;
        int port;
        lock (_stateLock)
        {
            sessionId = _upstreamSessionId;
            port = _upstreamPort;
            _upstreamSessionId = null;
        }

        if (string.IsNullOrWhiteSpace(sessionId) || port <= 0)
        {
            return;
        }

        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
            using var req = new HttpRequestMessage(HttpMethod.Delete, McpSkillDocument.GetEndpointUrl(port));
            req.Headers.Add("Mcp-Session-Id", sessionId);
            using var _ = await _httpClient.SendAsync(req, cts.Token).ConfigureAwait(false);
        }
        catch
        {
            // Best-effort cleanup
        }
    }

    private async Task WriteLineLockedAsync(TextWriter output, string line, CancellationToken ct)
    {
        await _stdoutLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await output.WriteLineAsync(line).ConfigureAwait(false);
            await output.FlushAsync().ConfigureAwait(false);
        }
        finally
        {
            _stdoutLock.Release();
        }
    }

    private async Task<string> HandleLaunchSerialWorkBenchAsync(JsonNode? idNode, CancellationToken ct)
    {
        var port = _portProvider();

        // 1. Single-instance check: never spawn a second SerialWorkBench window if one is already up
        var existingHealth = await ProbeHealthAsync(port, TimeSpan.FromMilliseconds(500), ct).ConfigureAwait(false);
        if (existingHealth.IsReachable)
        {
            await EnsureUpstreamSessionAsync(forceReinit: false, ct).ConfigureAwait(false);
            var alreadyMsg = existingHealth.McpEnabled
                ? "SerialWorkBench is already running and MCP Server is ON — ready for tool calls."
                : "SerialWorkBench is already running, but MCP Server access is currently turned OFF (Grey). Please ask the user to toggle 'MCP Server' ON in SerialWorkBench, then retry — do NOT open COM ports directly.";

            return BuildToolSuccess(idNode, JsonSerializer.Serialize(new
            {
                launched = false,
                already_running = true,
                mcp_enabled = existingHealth.McpEnabled,
                endpoint = McpSkillDocument.GetEndpointUrl(port),
                message = alreadyMsg
            }));
        }

        // 2. Launch the desktop app executable (same binary without --mcp-bridge)
        bool started;
        try
        {
            started = _appLauncher();
        }
        catch (Exception ex)
        {
            return BuildToolError(idNode, $"Failed to launch SerialWorkBench ({ex.Message}). Please ask the user to open SerialWorkBench manually.");
        }

        if (!started)
        {
            return BuildToolError(idNode, "Could not locate or start SerialWorkBench.App.exe. Please ask the user to open SerialWorkBench manually.");
        }

        // 3. Wait up to 10s for SerialWorkBench's local MCP listener to become ready
        var deadline = DateTimeOffset.UtcNow.AddSeconds(10);
        HealthProbeResult health = new(false, false);

        while (DateTimeOffset.UtcNow < deadline && !ct.IsCancellationRequested)
        {
            await Task.Delay(250, ct).ConfigureAwait(false);
            port = _portProvider();
            health = await ProbeHealthAsync(port, TimeSpan.FromMilliseconds(500), ct).ConfigureAwait(false);
            if (health.IsReachable)
            {
                break;
            }
        }

        if (!health.IsReachable)
        {
            return BuildToolError(
                idNode,
                $"SerialWorkBench was started, but its local MCP endpoint on 127.0.0.1:{port} did not respond within 10 seconds. Please check the SerialWorkBench window and retry.");
        }

        // 4. Attach our session immediately so the status bar shows the AI client name
        await EnsureUpstreamSessionAsync(forceReinit: true, ct).ConfigureAwait(false);

        var launchedMsg = health.McpEnabled
            ? "SerialWorkBench launched and MCP Server is ON — ready for tool calls."
            : "SerialWorkBench launched, but MCP Server access is currently turned OFF (Grey). Please ask the user to toggle 'MCP Server' ON in SerialWorkBench, then retry — do NOT open COM ports directly.";

        return BuildToolSuccess(idNode, JsonSerializer.Serialize(new
        {
            launched = true,
            already_running = false,
            mcp_enabled = health.McpEnabled,
            endpoint = McpSkillDocument.GetEndpointUrl(port),
            message = launchedMsg
        }));
    }

    private async Task<HealthProbeResult> ProbeHealthAsync(int port, TimeSpan timeout, CancellationToken ct)
    {
        try
        {
            using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            probeCts.CancelAfter(timeout);

            using var resp = await _httpClient.GetAsync($"http://127.0.0.1:{port}/health", probeCts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return new HealthProbeResult(false, false);
            }

            var json = await resp.Content.ReadAsStringAsync(probeCts.Token).ConfigureAwait(false);
            var root = JsonNode.Parse(json) as JsonObject;
            var appName = root?["app"]?.GetValue<string>();
            if (!string.Equals(appName, "SerialWorkBench", StringComparison.OrdinalIgnoreCase))
            {
                return new HealthProbeResult(false, false);
            }

            var mcpEnabled = root?["mcp_enabled"]?.GetValue<bool>() ?? false;
            return new HealthProbeResult(true, mcpEnabled);
        }
        catch
        {
            return new HealthProbeResult(false, false);
        }
    }

    private static bool LaunchCurrentAppExecutable()
    {
        var exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath) ||
            !exePath.EndsWith("SerialWorkBench.App.exe", StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(exePath))
        {
            var fallback = Path.Combine(AppContext.BaseDirectory, "SerialWorkBench.App.exe");
            if (!File.Exists(fallback))
            {
                return false;
            }
            exePath = fallback;
        }

        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            UseShellExecute = true,
            WorkingDirectory = Path.GetDirectoryName(exePath) ?? AppContext.BaseDirectory
        };
        return Process.Start(psi) is not null;
    }

    private sealed record HealthProbeResult(bool IsReachable, bool McpEnabled);

    private static string BuildNotRunningToolError(JsonNode? idNode, int port) =>
        BuildToolError(
            idNode,
            $"SerialWorkBench is not currently running (nothing listening on 127.0.0.1:{port}). " +
            "Do NOT open the COM port directly (e.g., via PlatformIO, esptool, or pyserial). " +
            "First ask the user for permission to launch SerialWorkBench via `launch_serialworkbench` (or let them open it), ensure the 'MCP Server' button is toggled ON, and then retry.");

    private static string BuildToolSuccess(JsonNode? idNode, string text)
    {
        var result = new JsonObject
        {
            ["content"] = new JsonArray
            {
                new JsonObject
                {
                    ["type"] = "text",
                    ["text"] = text
                }
            },
            ["isError"] = false
        };
        return BuildJsonRpcResult(idNode, result);
    }

    private static string BuildToolError(JsonNode? idNode, string message)
    {
        var result = new JsonObject
        {
            ["content"] = new JsonArray
            {
                new JsonObject
                {
                    ["type"] = "text",
                    ["text"] = message
                }
            },
            ["isError"] = true
        };
        return BuildJsonRpcResult(idNode, result);
    }

    private static string BuildJsonRpcResult(JsonNode? idNode, JsonNode result) =>
        new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = idNode,
            ["result"] = result
        }.ToJsonString();

    private static string BuildJsonRpcError(JsonNode? idNode, int code, string message) =>
        new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = idNode,
            ["error"] = new JsonObject
            {
                ["code"] = code,
                ["message"] = message
            }
        }.ToJsonString();

    private static int? ParsePortArg(string[] args)
    {
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i].Equals("--port", StringComparison.OrdinalIgnoreCase) &&
                i + 1 < args.Length &&
                int.TryParse(args[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            {
                return parsed;
            }
        }

        return null;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _httpClient.Dispose();
        _sseClient.Dispose();
        _stdoutLock.Dispose();
        _sessionLock.Dispose();
    }
}
