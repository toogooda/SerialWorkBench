using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using SerialWorkBench.Core.Mcp;
using SerialWorkBench.Core.Terminal;
using Xunit;

namespace SerialWorkBench.Tests;

public sealed class McpProtocolAndHttpServerTests
{
    private sealed class FakeWorkbenchBridge : IMcpWorkbenchBridge
    {
        public InterleavedTerminalEngine TerminalEngine { get; } = new();
        public string AppVersion => "1.1.0";
        public List<(string Client, string Tool)> DeniedCalls { get; } = [];
        public bool DeviceConnected { get; set; } = true;

        public Task<McpWorkbenchState> GetWorkbenchStateAsync(CancellationToken ct)
        {
            var state = new McpWorkbenchState(
                VisibleDevices:
                [
                    new McpDeviceInfo("dev-com16", "Prod Gateway (COM16)", "COM16", "WCH CH340", 115200, "8N1", DeviceConnected ? "LIVE" : "DISCONNECTED", "Locked", true, DeviceConnected, DeviceConnected, false, false, "#34D399")
                ],
                HiddenByDeviceFilterDevices:
                [
                    new McpDeviceInfo("dev-com5", "Nordic PPK2 (COM5)", "COM5", "Nordic", 115200, "8N1", "HIDDEN", "N/A", true, false, false, false, true, "#949BA8")
                ],
                IsAllPaused: false,
                ActiveUiFilter: string.Empty,
                ShowSystemMessagesInUi: true,
                MaxScrollbackLines: 5000);
            return Task.FromResult(state);
        }

        public Task<McpConnectionResult> SetDeviceConnectionAsync(
            string deviceQuery,
            bool connect,
            int? baudRate,
            bool useAutoBaud,
            CancellationToken ct)
        {
            if (deviceQuery.Equals("COM5", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult(new McpConnectionResult(false, "Excluded by Device Filter", null));
            }

            DeviceConnected = connect;
            var updated = new McpDeviceInfo("dev-com16", "Prod Gateway (COM16)", "COM16", "WCH CH340", baudRate ?? 115200, "8N1", connect ? "LIVE" : "DISCONNECTED", useAutoBaud ? "Probing" : "Locked", true, connect, connect, false, false, "#34D399");
            return Task.FromResult(new McpConnectionResult(true, connect ? "Connected" : "Disconnected", updated));
        }

        public void NotifyAccessDenied(string clientName, string toolName)
            => DeniedCalls.Add((clientName, toolName));
    }

    [Fact]
    public async Task Protocol_WhenDisabled_AllowsDiscoveryButBlocksToolCallsWithUserToggleMessage()
    {
        var bridge = new FakeWorkbenchBridge();
        bridge.TerminalEngine.IngestText("Secret serial line\r\n", DateTimeOffset.UtcNow, new PortStreamMetadata("dev-com16", "Prod Gateway (COM16)", "#34D399"));

        using var handler = new McpProtocolHandler(bridge, initialEnabled: false);

        // 1. Initialize succeeds even when OFF and captures clientInfo + returns instructions
        var initResp = await handler.HandleJsonRpcAsync(
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-03-26","clientInfo":{"name":"Antigravity","version":"1.5.0"}}}""",
            null,
            CancellationToken.None);

        Assert.NotNull(initResp.SessionId);
        var initJson = JsonNode.Parse(initResp.ResponseJson!)!.AsObject();
        Assert.Equal("SerialWorkBench", initJson["result"]!["serverInfo"]!["name"]!.GetValue<string>());
        Assert.Contains("wait_for_text", initJson["result"]!["instructions"]!.GetValue<string>());

        // 2. tools/list succeeds even when OFF
        var listResp = await handler.HandleJsonRpcAsync(
            """{"jsonrpc":"2.0","id":2,"method":"tools/list"}""",
            initResp.SessionId,
            CancellationToken.None);

        var tools = JsonNode.Parse(listResp.ResponseJson!)!["result"]!["tools"]!.AsArray();
        Assert.Equal(8, tools.Count);

        // 3. tools/call is BLOCKED when OFF, leaks zero serial data, and notifies UI
        var callResp = await handler.HandleJsonRpcAsync(
            """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"get_terminal_lines","arguments":{}}}""",
            initResp.SessionId,
            CancellationToken.None);

        var callResult = JsonNode.Parse(callResp.ResponseJson!)!["result"]!.AsObject();
        Assert.True(callResult["isError"]!.GetValue<bool>());
        var text = callResult["content"]![0]!["text"]!.GetValue<string>();
        Assert.Contains("turned OFF", text);
        Assert.DoesNotContain("Secret serial line", text);
        Assert.Single(bridge.DeniedCalls);
        Assert.Equal(("Antigravity", "get_terminal_lines"), bridge.DeniedCalls[0]);

        // 4. Snapshot shows connected client identity
        var snap = handler.GetActivitySnapshot(isListening: true, port: 47291, bindError: null);
        Assert.Single(snap.ConnectedSessions);
        Assert.Equal("Antigravity", snap.ConnectedSessions[0].ClientName);
        Assert.Equal("1.5.0", snap.ConnectedSessions[0].ClientVersion);
    }

    [Fact]
    public async Task Protocol_TogglingOffCancelsActiveWaitForTextImmediately()
    {
        var bridge = new FakeWorkbenchBridge();
        using var handler = new McpProtocolHandler(bridge, initialEnabled: true);

        var waitTask = handler.HandleJsonRpcAsync(
            """{"jsonrpc":"2.0","id":10,"method":"tools/call","params":{"name":"wait_for_text","arguments":{"pattern":"Reboot","timeout_seconds":30}}}""",
            "sess-1",
            CancellationToken.None);

        await Task.Delay(50);
        var busySnap = handler.GetActivitySnapshot(true, 47291, null);
        Assert.True(busySnap.IsBusy);
        Assert.Contains("Reboot", busySnap.ActiveWaitPatterns);

        // Toggling OFF must immediately cancel the waiter
        handler.SetEnabled(false);

        var resp = await waitTask;
        var payloadText = JsonNode.Parse(resp.ResponseJson!)!["result"]!["content"]![0]!["text"]!.GetValue<string>();
        var payload = JsonNode.Parse(payloadText)!.AsObject();
        Assert.True(payload["cancelled"]!.GetValue<bool>());
        Assert.False(payload["matched"]!.GetValue<bool>());
    }

    [Fact]
    public async Task HttpServer_LoopbackIntegration_ServesHealthSkillAndMcpTools()
    {
        var bridge = new FakeWorkbenchBridge();
        bridge.TerminalEngine.IngestText("Hello from LoRa\r\n", DateTimeOffset.UtcNow, new PortStreamMetadata("dev-com16", "Prod Gateway (COM16)", "#34D399"));

        using var handler = new McpProtocolHandler(bridge, initialEnabled: true);
        using var server = new McpHttpServer(handler, "1.1.0");
        Assert.True(server.StartOrRebind(0)); // Ephemeral loopback port
        Assert.True(server.Port > 0);

        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{server.Port}") };

        // GET /health
        var healthResp = await http.GetStringAsync("/health");
        Assert.Contains("SerialWorkBench", healthResp);
        Assert.Contains("\"mcp_enabled\":true", healthResp);

        // GET /skill.md
        var skillResp = await http.GetStringAsync("/skill.md");
        Assert.Contains("# SerialWorkBench MCP Skill", skillResp);
        Assert.Contains($"127.0.0.1:{server.Port}/mcp", skillResp);

        // POST /mcp initialize
        using var initReq = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent(
                """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-03-26","clientInfo":{"name":"Claude Code","version":"2.0"}}}""",
                Encoding.UTF8,
                "application/json")
        };
        using var initRes = await http.SendAsync(initReq);
        Assert.Equal(HttpStatusCode.OK, initRes.StatusCode);
        Assert.True(initRes.Headers.TryGetValues("Mcp-Session-Id", out var sidValues));
        var sessionId = sidValues.First();

        // POST /mcp list_devices
        using var listReq = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent(
                """{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"list_devices","arguments":{}}}""",
                Encoding.UTF8,
                "application/json")
        };
        listReq.Headers.Add("Mcp-Session-Id", sessionId);
        using var listRes = await http.SendAsync(listReq);
        Assert.Equal(HttpStatusCode.OK, listRes.StatusCode);
        var listBody = await listRes.Content.ReadAsStringAsync();
        Assert.Contains("Prod Gateway (COM16)", listBody);
        Assert.Contains("hidden_by_device_filter_count", listBody);
        Assert.DoesNotContain("Nordic PPK2", listBody);

        // POST /mcp set_device_connection (disconnect)
        using var discReq = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent(
                """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"set_device_connection","arguments":{"device":"COM16","connect":false}}}""",
                Encoding.UTF8,
                "application/json")
        };
        discReq.Headers.Add("Mcp-Session-Id", sessionId);
        using var discRes = await http.SendAsync(discReq);
        Assert.Equal(HttpStatusCode.OK, discRes.StatusCode);
        Assert.False(bridge.DeviceConnected);

        // DELETE /mcp closes session
        using var delReq = new HttpRequestMessage(HttpMethod.Delete, "/mcp");
        delReq.Headers.Add("Mcp-Session-Id", sessionId);
        using var delRes = await http.SendAsync(delReq);
        Assert.Equal(HttpStatusCode.OK, delRes.StatusCode);
        Assert.Empty(server.GetSnapshot().ConnectedSessions);
    }
}
