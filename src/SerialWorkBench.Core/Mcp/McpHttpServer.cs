using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace SerialWorkBench.Core.Mcp;

/// <summary>
/// Lightweight, zero-dependency loopback-only HTTP/1.1 + SSE server hosting SerialWorkBench's
/// MCP Streamable HTTP endpoint (/mcp), universal skill (/skill.md), and health probe (/health).
/// Binds strictly to 127.0.0.1 so it requires zero Admin/UAC rights and triggers no Windows Firewall prompts.
/// </summary>
public sealed class McpHttpServer : IDisposable
{
    private const int MaxHeaderBytes = 32 * 1024;
    private const int MaxBodyBytes = 1024 * 1024;

    private readonly McpProtocolHandler _handler;
    private readonly string _appVersion;
    private readonly object _lifecycleLock = new();

    private TcpListener? _listener;
    private CancellationTokenSource? _serverCts;
    private Task? _acceptLoopTask;
    private int _port;
    private bool _isListening;
    private string? _bindError;
    private bool _disposed;

    public event EventHandler? StatusChanged;

    public McpProtocolHandler Handler => _handler;
    public int Port => _port;
    public bool IsListening => _isListening;
    public string? BindError => _bindError;

    public McpHttpServer(McpProtocolHandler handler, string appVersion)
    {
        _handler = handler ?? throw new ArgumentNullException(nameof(handler));
        _appVersion = string.IsNullOrWhiteSpace(appVersion) ? "1.0.0" : appVersion;
        _handler.ActivityChanged += OnHandlerActivityChanged;
    }

    public McpActivitySnapshot GetSnapshot() => _handler.GetActivitySnapshot(_isListening, _port, _bindError);

    /// <summary>
    /// Starts or rebinds the loopback listener on the specified port (pass 0 in tests for an ephemeral port).
    /// </summary>
    public bool StartOrRebind(int port)
    {
        StopListenerInternal();

        lock (_lifecycleLock)
        {
            if (_disposed)
            {
                return false;
            }

            _port = port;
            _bindError = null;

            try
            {
                var listener = new TcpListener(IPAddress.Loopback, port);
                listener.Start();

                _port = ((IPEndPoint)listener.LocalEndpoint).Port;
                _listener = listener;
                _serverCts = new CancellationTokenSource();
                _isListening = true;
                _bindError = null;

                var ct = _serverCts.Token;
                _acceptLoopTask = Task.Run(() => AcceptLoopAsync(listener, ct), ct);
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.AddressAlreadyInUse)
            {
                _isListening = false;
                _bindError = DescribePortConflict(port);
            }
            catch (Exception ex)
            {
                _isListening = false;
                _bindError = $"Could not bind 127.0.0.1:{port} ({ex.Message})";
            }
        }

        StatusChanged?.Invoke(this, EventArgs.Empty);
        return _isListening;
    }

    public void Stop()
    {
        StopListenerInternal();
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    private void StopListenerInternal()
    {
        TcpListener? listener;
        CancellationTokenSource? cts;
        lock (_lifecycleLock)
        {
            listener = _listener;
            cts = _serverCts;
            _listener = null;
            _serverCts = null;
            _acceptLoopTask = null;
            _isListening = false;
        }

        try
        {
            cts?.Cancel();
        }
        catch
        {
            // Ignore
        }

        try
        {
            listener?.Stop();
        }
        catch
        {
            // Ignore
        }

        cts?.Dispose();
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient? client = null;
            try
            {
                client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException)
            {
                if (ct.IsCancellationRequested)
                {
                    break;
                }
                continue;
            }

            if (client is not null)
            {
                _ = Task.Run(() => HandleClientAsync(client, ct), ct);
            }
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken serverCt)
    {
        using (client)
        {
            client.NoDelay = true;
            using var stream = client.GetStream();

            try
            {
                var request = await ReadHttpRequestAsync(stream, serverCt).ConfigureAwait(false);
                if (request is null)
                {
                    return;
                }

                var path = NormalizePath(request.Target);
                var sessionId = request.Headers.TryGetValue("mcp-session-id", out var sid) ? sid.Trim() : null;

                if (request.Method.Equals("OPTIONS", StringComparison.OrdinalIgnoreCase))
                {
                    await WriteResponseAsync(
                        stream,
                        204,
                        "No Content",
                        contentType: null,
                        bodyBytes: null,
                        extraHeaders: BuildCorsHeaders(),
                        serverCt).ConfigureAwait(false);
                    return;
                }

                if (request.Method.Equals("GET", StringComparison.OrdinalIgnoreCase) &&
                    path.Equals("/skill.md", StringComparison.OrdinalIgnoreCase))
                {
                    var md = Encoding.UTF8.GetBytes(McpSkillDocument.BuildSkillMarkdown(_port, _appVersion));
                    await WriteResponseAsync(stream, 200, "OK", "text/markdown; charset=utf-8", md, BuildCorsHeaders(), serverCt).ConfigureAwait(false);
                    return;
                }

                if (request.Method.Equals("GET", StringComparison.OrdinalIgnoreCase) &&
                    path.Equals("/health", StringComparison.OrdinalIgnoreCase))
                {
                    var healthJson = JsonSerializer.Serialize(new
                    {
                        app = "SerialWorkBench",
                        version = _appVersion,
                        port = _port,
                        mcp_endpoint = McpSkillDocument.GetEndpointUrl(_port),
                        skill_url = McpSkillDocument.GetSkillUrl(_port),
                        mcp_enabled = _handler.IsEnabled
                    });
                    await WriteResponseAsync(stream, 200, "OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes(healthJson), BuildCorsHeaders(), serverCt).ConfigureAwait(false);
                    return;
                }

                var isMcpPath = path.Equals("/mcp", StringComparison.OrdinalIgnoreCase) || path == "/";
                if (!isMcpPath)
                {
                    var notFound = Encoding.UTF8.GetBytes("{\"error\":\"Not found. Use POST /mcp, GET /skill.md, or GET /health.\"}");
                    await WriteResponseAsync(stream, 404, "Not Found", "application/json; charset=utf-8", notFound, BuildCorsHeaders(), serverCt).ConfigureAwait(false);
                    return;
                }

                if (request.Method.Equals("DELETE", StringComparison.OrdinalIgnoreCase))
                {
                    _handler.RemoveSession(sessionId);
                    await WriteResponseAsync(stream, 200, "OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes("{\"closed\":true}"), BuildCorsHeaders(), serverCt).ConfigureAwait(false);
                    return;
                }

                if (request.Method.Equals("GET", StringComparison.OrdinalIgnoreCase))
                {
                    var accept = request.Headers.TryGetValue("accept", out var acc) ? acc : string.Empty;
                    if (accept.Contains("text/event-stream", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!string.IsNullOrWhiteSpace(sessionId) && !_handler.HasSession(sessionId))
                        {
                            var expired = Encoding.UTF8.GetBytes("{\"error\":\"MCP session not found or expired. Re-run initialize.\"}");
                            await WriteResponseAsync(stream, 404, "Not Found", "application/json; charset=utf-8", expired, BuildCorsHeaders(), serverCt).ConfigureAwait(false);
                            return;
                        }

                        await HandleSseStreamAsync(stream, sessionId, serverCt).ConfigureAwait(false);
                        return;
                    }

                    var infoJson = JsonSerializer.Serialize(new
                    {
                        server = "SerialWorkBench",
                        version = _appVersion,
                        transport = "streamable-http",
                        endpoint = McpSkillDocument.GetEndpointUrl(_port),
                        skill = McpSkillDocument.GetSkillUrl(_port),
                        enabled = _handler.IsEnabled
                    });
                    await WriteResponseAsync(stream, 200, "OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes(infoJson), BuildCorsHeaders(), serverCt).ConfigureAwait(false);
                    return;
                }

                if (request.Method.Equals("POST", StringComparison.OrdinalIgnoreCase))
                {
                    var bodyText = Encoding.UTF8.GetString(request.Body);

                    // Per MCP Streamable HTTP spec (2025-03-26): return 404 when client sends an unknown/expired session ID
                    // on a non-initialize request so compliant HTTP clients automatically re-initialize.
                    if (!string.IsNullOrWhiteSpace(sessionId) &&
                        !_handler.HasSession(sessionId) &&
                        !IsInitializeRequest(bodyText))
                    {
                        var expired = Encoding.UTF8.GetBytes("{\"error\":\"MCP session not found or expired. Re-run initialize.\"}");
                        await WriteResponseAsync(stream, 404, "Not Found", "application/json; charset=utf-8", expired, BuildCorsHeaders(), serverCt).ConfigureAwait(false);
                        return;
                    }

                    var rpcResponse = await _handler.HandleJsonRpcAsync(bodyText, sessionId, serverCt).ConfigureAwait(false);

                    var headers = BuildCorsHeaders();
                    if (!string.IsNullOrWhiteSpace(rpcResponse.SessionId))
                    {
                        headers["Mcp-Session-Id"] = rpcResponse.SessionId;
                    }

                    if (rpcResponse.IsNotification || rpcResponse.ResponseJson is null)
                    {
                        await WriteResponseAsync(stream, 202, "Accepted", null, null, headers, serverCt).ConfigureAwait(false);
                    }
                    else
                    {
                        var bytes = Encoding.UTF8.GetBytes(rpcResponse.ResponseJson);
                        await WriteResponseAsync(stream, 200, "OK", "application/json; charset=utf-8", bytes, headers, serverCt).ConfigureAwait(false);
                    }

                    return;
                }

                await WriteResponseAsync(stream, 405, "Method Not Allowed", "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Method Not Allowed"), BuildCorsHeaders(), serverCt).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Server shutting down
            }
            catch (IOException)
            {
                // Client disconnected mid-request
            }
            catch (SocketException)
            {
                // Client reset connection
            }
            catch (Exception ex)
            {
                try
                {
                    var errBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { error = ex.Message }));
                    await WriteResponseAsync(stream, 500, "Internal Server Error", "application/json; charset=utf-8", errBytes, BuildCorsHeaders(), CancellationToken.None).ConfigureAwait(false);
                }
                catch
                {
                    // Ignore write errors on broken sockets
                }
            }
        }
    }

    private async Task HandleSseStreamAsync(NetworkStream stream, string? sessionId, CancellationToken serverCt)
    {
        _handler.TryMarkSseConnected(sessionId, true);
        try
        {
            var sb = new StringBuilder();
            sb.Append("HTTP/1.1 200 OK\r\n");
            sb.Append("Content-Type: text/event-stream; charset=utf-8\r\n");
            sb.Append("Cache-Control: no-cache\r\n");
            sb.Append("Connection: keep-alive\r\n");
            sb.Append("Access-Control-Allow-Origin: *\r\n");
            if (!string.IsNullOrWhiteSpace(sessionId))
            {
                sb.Append($"Mcp-Session-Id: {sessionId}\r\n");
            }
            sb.Append("\r\n");
            sb.Append(": SerialWorkBench MCP stream connected\n\n");

            var headerBytes = Encoding.UTF8.GetBytes(sb.ToString());
            await stream.WriteAsync(headerBytes, serverCt).ConfigureAwait(false);
            await stream.FlushAsync(serverCt).ConfigureAwait(false);

            var pingBytes = Encoding.UTF8.GetBytes(": keepalive\n\n");
            while (!serverCt.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(20), serverCt).ConfigureAwait(false);
                await stream.WriteAsync(pingBytes, serverCt).ConfigureAwait(false);
                await stream.FlushAsync(serverCt).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Clean shutdown
        }
        catch (IOException)
        {
            // Client closed SSE stream
        }
        catch (SocketException)
        {
            // Client closed SSE stream
        }
        finally
        {
            _handler.TryMarkSseConnected(sessionId, false);
        }
    }

    private static async Task<HttpRequestData?> ReadHttpRequestAsync(NetworkStream stream, CancellationToken ct)
    {
        var headerBuffer = new MemoryStream();
        var singleByte = new byte[1];
        var matchState = 0;

        while (headerBuffer.Length < MaxHeaderBytes)
        {
            var read = await stream.ReadAsync(singleByte, ct).ConfigureAwait(false);
            if (read == 0)
            {
                return null;
            }

            var b = singleByte[0];
            headerBuffer.WriteByte(b);

            matchState = (matchState, b) switch
            {
                (0, (byte)'\r') => 1,
                (1, (byte)'\n') => 2,
                (2, (byte)'\r') => 3,
                (3, (byte)'\n') => 4,
                (_, (byte)'\r') => 1,
                _ => 0
            };

            if (matchState == 4)
            {
                break;
            }
        }

        if (matchState != 4)
        {
            return null;
        }

        var headerText = Encoding.ASCII.GetString(headerBuffer.GetBuffer(), 0, (int)headerBuffer.Length - 4);
        var lines = headerText.Split("\r\n", StringSplitOptions.None);
        if (lines.Length == 0)
        {
            return null;
        }

        var requestLineParts = lines[0].Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        if (requestLineParts.Length < 2)
        {
            return null;
        }

        var method = requestLineParts[0];
        var target = requestLineParts[1];
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 1; i < lines.Length; i++)
        {
            var colon = lines[i].IndexOf(':');
            if (colon <= 0)
            {
                continue;
            }

            var key = lines[i].Substring(0, colon).Trim();
            var value = lines[i].Substring(colon + 1).Trim();
            headers[key] = value;
        }

        byte[] body = [];
        if (headers.TryGetValue("transfer-encoding", out var te) &&
            te.Contains("chunked", StringComparison.OrdinalIgnoreCase))
        {
            body = await ReadChunkedBodyAsync(stream, ct).ConfigureAwait(false);
        }
        else if (headers.TryGetValue("content-length", out var clStr) &&
                 int.TryParse(clStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var contentLength) &&
                 contentLength > 0)
        {
            if (contentLength > MaxBodyBytes)
            {
                throw new InvalidOperationException("Request body exceeds maximum allowed size.");
            }

            body = new byte[contentLength];
            var offset = 0;
            while (offset < contentLength)
            {
                var n = await stream.ReadAsync(body.AsMemory(offset, contentLength - offset), ct).ConfigureAwait(false);
                if (n == 0)
                {
                    break;
                }
                offset += n;
            }
        }

        return new HttpRequestData(method, target, headers, body);
    }

    private static async Task<byte[]> ReadChunkedBodyAsync(NetworkStream stream, CancellationToken ct)
    {
        using var output = new MemoryStream();
        while (true)
        {
            var sizeLine = await ReadAsciiLineAsync(stream, ct).ConfigureAwait(false);
            if (sizeLine is null)
            {
                break;
            }

            var semi = sizeLine.IndexOf(';');
            var hexPart = semi >= 0 ? sizeLine.Substring(0, semi) : sizeLine;
            if (!int.TryParse(hexPart.Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var chunkSize) ||
                chunkSize <= 0)
            {
                // Consume trailing CRLF after 0-chunk
                await ReadAsciiLineAsync(stream, ct).ConfigureAwait(false);
                break;
            }

            if (output.Length + chunkSize > MaxBodyBytes)
            {
                throw new InvalidOperationException("Chunked request body exceeds maximum allowed size.");
            }

            var chunk = new byte[chunkSize];
            var offset = 0;
            while (offset < chunkSize)
            {
                var n = await stream.ReadAsync(chunk.AsMemory(offset, chunkSize - offset), ct).ConfigureAwait(false);
                if (n == 0)
                {
                    break;
                }
                offset += n;
            }

            output.Write(chunk, 0, offset);
            // Trailing CRLF after chunk data
            await ReadAsciiLineAsync(stream, ct).ConfigureAwait(false);
        }

        return output.ToArray();
    }

    private static async Task<string?> ReadAsciiLineAsync(NetworkStream stream, CancellationToken ct)
    {
        var bytes = new List<byte>(32);
        var buf = new byte[1];
        while (bytes.Count < 4096)
        {
            var n = await stream.ReadAsync(buf, ct).ConfigureAwait(false);
            if (n == 0)
            {
                return bytes.Count == 0 ? null : Encoding.ASCII.GetString(bytes.ToArray());
            }

            if (buf[0] == (byte)'\n')
            {
                if (bytes.Count > 0 && bytes[^1] == (byte)'\r')
                {
                    bytes.RemoveAt(bytes.Count - 1);
                }
                return Encoding.ASCII.GetString(bytes.ToArray());
            }

            bytes.Add(buf[0]);
        }

        return Encoding.ASCII.GetString(bytes.ToArray());
    }

    private static async Task WriteResponseAsync(
        NetworkStream stream,
        int statusCode,
        string statusText,
        string? contentType,
        byte[]? bodyBytes,
        Dictionary<string, string>? extraHeaders,
        CancellationToken ct)
    {
        var sb = new StringBuilder();
        sb.Append($"HTTP/1.1 {statusCode} {statusText}\r\n");
        if (!string.IsNullOrWhiteSpace(contentType))
        {
            sb.Append($"Content-Type: {contentType}\r\n");
        }

        var len = bodyBytes?.Length ?? 0;
        sb.Append($"Content-Length: {len}\r\n");
        sb.Append("Connection: close\r\n");

        if (extraHeaders is not null)
        {
            foreach (var kvp in extraHeaders)
            {
                sb.Append($"{kvp.Key}: {kvp.Value}\r\n");
            }
        }

        sb.Append("\r\n");
        var headerBytes = Encoding.ASCII.GetBytes(sb.ToString());
        await stream.WriteAsync(headerBytes, ct).ConfigureAwait(false);

        if (bodyBytes is { Length: > 0 })
        {
            await stream.WriteAsync(bodyBytes, ct).ConfigureAwait(false);
        }

        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private static Dictionary<string, string> BuildCorsHeaders() => new(StringComparer.OrdinalIgnoreCase)
    {
        ["Access-Control-Allow-Origin"] = "*",
        ["Access-Control-Allow-Methods"] = "GET, POST, DELETE, OPTIONS",
        ["Access-Control-Allow-Headers"] = "Content-Type, Accept, Mcp-Session-Id",
        ["Access-Control-Expose-Headers"] = "Mcp-Session-Id"
    };

    private static string NormalizePath(string target)
    {
        var q = target.IndexOf('?');
        return q >= 0 ? target.Substring(0, q) : target;
    }

    private static bool IsInitializeRequest(string bodyText)
    {
        try
        {
            using var doc = JsonDocument.Parse(bodyText);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("method", out var methodProp) &&
                methodProp.ValueKind == JsonValueKind.String)
            {
                return string.Equals(methodProp.GetString(), "initialize", StringComparison.Ordinal);
            }
        }
        catch
        {
            // Let JSON-RPC parser emit proper parse error
        }

        return false;
    }

    private static string DescribePortConflict(int port)
    {
        try
        {
            using var probe = new TcpClient();
            if (probe.ConnectAsync(IPAddress.Loopback, port).Wait(250))
            {
                using var stream = probe.GetStream();
                stream.ReadTimeout = 250;
                stream.WriteTimeout = 250;
                var req = Encoding.ASCII.GetBytes($"GET /health HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\nConnection: close\r\n\r\n");
                stream.Write(req, 0, req.Length);
                var buf = new byte[512];
                var read = stream.Read(buf, 0, buf.Length);
                var resp = Encoding.UTF8.GetString(buf, 0, Math.Max(0, read));
                if (resp.Contains("\"SerialWorkBench\"", StringComparison.OrdinalIgnoreCase))
                {
                    return $"Another SerialWorkBench window is already hosting MCP on port {port}. Click the gear icon to choose a different port.";
                }
            }
        }
        catch
        {
            // Ignore probe failures
        }

        return $"Port {port} is already in use by another application. Click the gear icon to choose a different port.";
    }

    private void OnHandlerActivityChanged(object? sender, EventArgs e)
        => StatusChanged?.Invoke(this, EventArgs.Empty);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _handler.ActivityChanged -= OnHandlerActivityChanged;
        StopListenerInternal();
        _handler.Dispose();
    }

    private sealed record HttpRequestData(
        string Method,
        string Target,
        Dictionary<string, string> Headers,
        byte[] Body);
}
