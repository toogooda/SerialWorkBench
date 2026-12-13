using System.IO.Pipes;
using System.Text;
using SerialWorkBench.Core.Flashing;

namespace SerialWorkBench.Hardware.Flashing;

/// <summary>
/// Lightweight local Windows Named Pipe server (\\.\pipe\SerialWorkBench) allowing external build
/// hooks (such as PlatformIO pre/post-upload scripts) to synchronously request COM port release
/// and resume with zero race conditions and zero CPU when idle.
/// </summary>
public sealed class NamedPipeLeaseServer : IDisposable
{
    public const string DefaultPipeName = "SerialWorkBench";
    public const string LeaseIdPrefix = "pipe:";

    private readonly string _pipeName;
    private readonly PortLeaseCoordinator _leaseCoordinator;
    private readonly Func<Task>? _syncPortStateCallback;
    private readonly CancellationTokenSource _cts = new();
    private Task? _listenTask;
    private bool _disposed;

    public string PipeName => _pipeName;

    public NamedPipeLeaseServer(
        PortLeaseCoordinator leaseCoordinator,
        Func<Task>? syncPortStateCallback = null,
        string? pipeName = null)
    {
        _leaseCoordinator = leaseCoordinator ?? throw new ArgumentNullException(nameof(leaseCoordinator));
        _syncPortStateCallback = syncPortStateCallback;
        _pipeName = string.IsNullOrWhiteSpace(pipeName) ? DefaultPipeName : pipeName.Trim();
    }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_listenTask is not null)
        {
            return;
        }

        _listenTask = Task.Run(() => ListenLoopAsync(_cts.Token));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try { _cts.Cancel(); } catch { }
        _leaseCoordinator.ReleaseAllByPrefix(LeaseIdPrefix);
        try { _cts.Dispose(); } catch { }
    }

    private async Task ListenLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = new NamedPipeServerStream(
                    _pipeName,
                    PipeDirection.InOut,
                    maxNumberOfServerInstances: 4,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

                await server.WaitForConnectionAsync(token).ConfigureAwait(false);

                var connectedPipe = server;
                server = null;
                _ = Task.Run(() => HandleClientAsync(connectedPipe, token), CancellationToken.None);
            }
            catch (OperationCanceledException)
            {
                server?.Dispose();
                break;
            }
            catch (IOException)
            {
                server?.Dispose();
                // Another SerialWorkBench instance may already own the pipe; back off briefly
                try { await Task.Delay(1000, token).ConfigureAwait(false); } catch { break; }
            }
            catch
            {
                server?.Dispose();
                try { await Task.Delay(500, token).ConfigureAwait(false); } catch { break; }
            }
        }
    }

    private async Task HandleClientAsync(NamedPipeServerStream pipe, CancellationToken token)
    {
        using (pipe)
        {
            try
            {
                using var reader = new StreamReader(pipe, new UTF8Encoding(false), leaveOpen: true);
                using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };

                var line = await reader.ReadLineAsync(token).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(line))
                {
                    return;
                }

                var response = await ProcessCommandAsync(line.Trim()).ConfigureAwait(false);
                await writer.WriteLineAsync(response).ConfigureAwait(false);
            }
            catch
            {
                // Ignore client disconnect/timeout
            }
        }
    }

    private async Task<string> ProcessCommandAsync(string commandLine)
    {
        var parts = commandLine.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
        {
            return "ERR Empty command";
        }

        var verb = parts[0].ToUpperInvariant();

        if (verb == "PING")
        {
            return "PONG";
        }

        if (verb == "RELEASE")
        {
            var rawTarget = parts.Length >= 2 ? parts[1] : "ALL";
            var source = parts.Length >= 3 ? parts[2] : "External Hook";
            var normalizedTarget = PortLeaseCoordinator.NormalizePort(rawTarget);
            var leaseId = $"{LeaseIdPrefix}{(normalizedTarget ?? "ALL")}";

            _leaseCoordinator.AcquireLease(
                leaseId,
                normalizedTarget,
                source,
                ttl: PortLeaseCoordinator.DefaultExternalLeaseTtl);

            // Synchronously wait until the app has actually closed the COM port handle before replying OK!
            if (_syncPortStateCallback is not null)
            {
                await _syncPortStateCallback().ConfigureAwait(false);
            }

            return "OK";
        }

        if (verb == "RESUME")
        {
            var rawTarget = parts.Length >= 2 ? parts[1] : "ALL";
            _leaseCoordinator.ReleaseByPrefixAndTarget(LeaseIdPrefix, rawTarget);

            if (_syncPortStateCallback is not null)
            {
                await _syncPortStateCallback().ConfigureAwait(false);
            }

            return "OK";
        }

        return $"ERR Unknown command '{verb}'";
    }
}
