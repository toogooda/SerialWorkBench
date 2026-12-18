using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using SerialWorkBench.Core.Mcp;
using SerialWorkBench.Core.Terminal;
using Xunit;

namespace SerialWorkBench.Tests;

public sealed class McpStdioBridgeTests
{
    private sealed class SimpleBridge : IMcpWorkbenchBridge
    {
        public InterleavedTerminalEngine TerminalEngine { get; } = new();
        public string AppVersion => "1.1.0";
        private readonly string _deviceName;

        public SimpleBridge(string deviceName) => _deviceName = deviceName;

        public Task<McpWorkbenchState> GetWorkbenchStateAsync(CancellationToken ct) =>
            Task.FromResult(new McpWorkbenchState(
                VisibleDevices:
                [
                    new McpDeviceInfo("dev-com17", _deviceName, "COM17", "WCH CH340", 115200, "8N1", "LIVE", "Locked", true, true, true, false, false, "#FB923C")
                ],
                HiddenByDeviceFilterDevices: [],
                IsAllPaused: false,
                ActiveUiFilter: string.Empty,
                ShowSystemMessagesInUi: true,
                MaxScrollbackLines: 5000));

        public Task<McpConnectionResult> SetDeviceConnectionAsync(string deviceQuery, bool connect, int? baudRate, bool useAutoBaud, CancellationToken ct)
            => Task.FromResult(new McpConnectionResult(true, "OK", null));

        public void NotifyAccessDenied(string clientName, string toolName) { }
    }

    private sealed class ChannelTextReader : TextReader
    {
        private readonly ChannelReader<string> _reader;
        public ChannelTextReader(ChannelReader<string> reader) => _reader = reader;

        public override async ValueTask<string?> ReadLineAsync(CancellationToken cancellationToken)
        {
            while (await _reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if (_reader.TryRead(out var line))
                {
                    return line;
                }
            }
            return null;
        }
    }

    private sealed class ChannelTextWriter : TextWriter
    {
        private readonly ChannelWriter<string> _writer;
        public ChannelTextWriter(ChannelWriter<string> writer) => _writer = writer;
        public override Encoding Encoding => Encoding.UTF8;

        public override Task WriteLineAsync(string? value)
        {
            if (value is not null)
            {
                _writer.TryWrite(value);
            }
            return Task.CompletedTask;
        }

        public override Task FlushAsync() => Task.CompletedTask;
    }

    private static int GetFreeLoopbackPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    [Fact]
    public async Task DirectHttp_StaleSessionId_Returns404PerMcpSpec()
    {
        var bridge = new SimpleBridge("Test Gateway (COM17)");
        using var handler = new McpProtocolHandler(bridge, initialEnabled: true);
        using var server = new McpHttpServer(handler, "1.1.0");
        Assert.True(server.StartOrRebind(0));

        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{server.Port}") };

        // Non-initialize POST with an unknown session ID (e.g. from before a restart) -> 404 Not Found
        using var req = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent(
                """{"jsonrpc":"2.0","id":9,"method":"tools/call","params":{"name":"list_devices","arguments":{}}}""",
                Encoding.UTF8,
                "application/json")
        };
        req.Headers.Add("Mcp-Session-Id", "stale-session-from-previous-run");
        using var resp = await http.SendAsync(req);
        Assert.Equal(HttpStatusCode.NotFound, resp.StatusCode);

        // GET SSE with stale session ID -> 404 Not Found
        using var sseReq = new HttpRequestMessage(HttpMethod.Get, "/mcp");
        sseReq.Headers.Add("Accept", "text/event-stream");
        sseReq.Headers.Add("Mcp-Session-Id", "stale-session-from-previous-run");
        using var sseResp = await http.SendAsync(sseReq);
        Assert.Equal(HttpStatusCode.NotFound, sseResp.StatusCode);
    }

    [Fact]
    public async Task StdioBridge_SurvivesClosedStartupAndFullServerRestartWithoutReinitializingIde()
    {
        var port = GetFreeLoopbackPort();
        var inChannel = Channel.CreateUnbounded<string>();
        var outChannel = Channel.CreateUnbounded<string>();

        using var bridge = new McpStdioBridge(() => port, "1.1.0");
        var bridgeTask = bridge.RunAsync(new ChannelTextReader(inChannel.Reader), new ChannelTextWriter(outChannel.Writer));

        async Task<JsonObject> SendAndReadAsync(string json)
        {
            await inChannel.Writer.WriteAsync(json);
            var line = await outChannel.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            return JsonNode.Parse(line)!.AsObject();
        }

        // 1. SerialWorkBench is CLOSED: initialize + tools/list STILL succeed immediately!
        var initResp = await SendAndReadAsync(
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-03-26","clientInfo":{"name":"Antigravity","version":"1.5.0"}}}""");
        Assert.Equal("SerialWorkBench", initResp["result"]!["serverInfo"]!["name"]!.GetValue<string>());

        var toolsResp = await SendAndReadAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");
        Assert.Equal(8, toolsResp["result"]!["tools"]!.AsArray().Count);

        // 2. Calling a tool while SerialWorkBench is CLOSED returns clear guidance (bridge stays alive!)
        var closedResp = await SendAndReadAsync(
            """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"list_devices","arguments":{}}}""");
        Assert.True(closedResp["result"]!["isError"]!.GetValue<bool>());
        Assert.Contains("not currently running", closedResp["result"]!["content"]![0]!["text"]!.GetValue<string>());

        // 3. User opens SerialWorkBench instance #1 -> next tool call succeeds transparently & reports "Antigravity"
        using (var handler1 = new McpProtocolHandler(new SimpleBridge("Instance One Gateway (COM17)"), initialEnabled: true))
        using (var server1 = new McpHttpServer(handler1, "1.1.0"))
        {
            Assert.True(server1.StartOrRebind(port));

            var call1 = await SendAndReadAsync(
                """{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"list_devices","arguments":{}}}""");
            Assert.False(call1["result"]!["isError"]!.GetValue<bool>());
            Assert.Contains("Instance One Gateway (COM17)", call1["result"]!["content"]![0]!["text"]!.GetValue<string>());

            var snap1 = server1.GetSnapshot();
            Assert.Contains(snap1.ConnectedSessions, s => s.ClientName == "Antigravity");
        }

        // 4. User closed Instance #1 and opened brand-new Instance #2 on the same port -> NO bridge restart needed!
        using (var handler2 = new McpProtocolHandler(new SimpleBridge("Instance Two Gateway (COM17)"), initialEnabled: true))
        using (var server2 = new McpHttpServer(handler2, "1.1.0"))
        {
            Assert.True(server2.StartOrRebind(port));

            var call2 = await SendAndReadAsync(
                """{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"list_devices","arguments":{}}}""");
            Assert.False(call2["result"]!["isError"]!.GetValue<bool>());
            Assert.Contains("Instance Two Gateway (COM17)", call2["result"]!["content"]![0]!["text"]!.GetValue<string>());

            var snap2 = server2.GetSnapshot();
            Assert.Contains(snap2.ConnectedSessions, s => s.ClientName == "Antigravity");

            // 5. IDE exits (closes stdin) -> bridge cleans up cleanly and removes session from server2
            inChannel.Writer.Complete();
            await bridgeTask.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Empty(server2.GetSnapshot().ConnectedSessions);
        }
    }

    [Fact]
    public async Task StdioBridge_LaunchSerialWorkBench_LaunchesOnceWaitsForHealthAndRespectsToggleSafeguard()
    {
        var port = GetFreeLoopbackPort();
        var inChannel = Channel.CreateUnbounded<string>();
        var outChannel = Channel.CreateUnbounded<string>();

        var launchCount = 0;
        McpProtocolHandler? launchedHandler = null;
        McpHttpServer? launchedServer = null;

        bool FakeLauncher()
        {
            launchCount++;
            // Simulate app starting asynchronously with MCP toggle OFF (Grey safeguard)
            _ = Task.Run(async () =>
            {
                await Task.Delay(120);
                launchedHandler = new McpProtocolHandler(new SimpleBridge("Launched Gateway (COM17)"), initialEnabled: false);
                launchedServer = new McpHttpServer(launchedHandler, "1.1.0");
                launchedServer.StartOrRebind(port);
            });
            return true;
        }

        using var bridge = new McpStdioBridge(() => port, "1.1.0", FakeLauncher);
        var bridgeTask = bridge.RunAsync(new ChannelTextReader(inChannel.Reader), new ChannelTextWriter(outChannel.Writer));

        async Task<JsonObject> SendAndReadAsync(string json)
        {
            await inChannel.Writer.WriteAsync(json);
            var line = await outChannel.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            return JsonNode.Parse(line)!.AsObject();
        }

        try
        {
            await SendAndReadAsync(
                """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-03-26","clientInfo":{"name":"Antigravity","version":"1.5.0"}}}""");

            // 1. Launch while closed -> invokes launcher once, waits for /health, preserves OFF toggle safeguard
            var launchResp = await SendAndReadAsync(
                """{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"launch_serialworkbench","arguments":{}}}""");
            Assert.False(launchResp["result"]!["isError"]!.GetValue<bool>());
            var payload1 = JsonNode.Parse(launchResp["result"]!["content"]![0]!["text"]!.GetValue<string>())!.AsObject();
            Assert.True(payload1["launched"]!.GetValue<bool>());
            Assert.False(payload1["already_running"]!.GetValue<bool>());
            Assert.False(payload1["mcp_enabled"]!.GetValue<bool>());
            Assert.Equal(1, launchCount);
            Assert.NotNull(launchedServer);
            Assert.Contains(launchedServer!.GetSnapshot().ConnectedSessions, s => s.ClientName == "Antigravity");

            // 2. Calling launch_serialworkbench again while already open -> never spawns a duplicate window
            var secondResp = await SendAndReadAsync(
                """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"launch_serialworkbench","arguments":{}}}""");
            var payload2 = JsonNode.Parse(secondResp["result"]!["content"]![0]!["text"]!.GetValue<string>())!.AsObject();
            Assert.False(payload2["launched"]!.GetValue<bool>());
            Assert.True(payload2["already_running"]!.GetValue<bool>());
            Assert.Equal(1, launchCount);
        }
        finally
        {
            inChannel.Writer.Complete();
            await bridgeTask.WaitAsync(TimeSpan.FromSeconds(5));
            launchedServer?.Dispose();
            launchedHandler?.Dispose();
        }
    }
}
