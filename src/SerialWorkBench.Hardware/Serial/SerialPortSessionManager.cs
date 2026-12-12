using System.IO.Ports;
using SerialWorkBench.Core.Models;

namespace SerialWorkBench.Hardware.Serial;

/// <summary>
/// Manages multiple concurrent Windows COM port read sessions using a dedicated background thread
/// per open port with <see cref="SerialPort.Read(byte[], int, int)"/> and a short read timeout.
/// This avoids Windows CH340 driver (CH341S64.SYS) ERROR_OPERATION_ABORTED bugs seen with
/// ThreadPool-scheduled overlapped BaseStream.ReadAsync calls, while waking immediately on the
/// first received byte.
/// </summary>
public sealed class SerialPortSessionManager : ISerialSessionManager
{
    private const int ReadBufferSize = 4096;
    private const int ReadTimeoutMs = 100;

    private readonly object _gate = new();
    private readonly Dictionary<string, ActiveSession> _sessions = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

    public event EventHandler<SerialDataReceivedEventArgs>? DataReceived;
    public event EventHandler<SerialPortStateChangedEventArgs>? StateChanged;

    public bool Connect(string deviceId, string portName, SerialPortSettings settings, out string? errorMessage)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(portName);
        ArgumentNullException.ThrowIfNull(settings);

        errorMessage = null;

        ActiveSession? previousToStop = null;

        lock (_gate)
        {
            if (_sessions.TryGetValue(deviceId, out var existing))
            {
                if (existing.PortName.Equals(portName, StringComparison.OrdinalIgnoreCase) &&
                    existing.HasSameHardwareConfig(settings) &&
                    existing.Port.IsOpen)
                {
                    return true;
                }

                _sessions.Remove(deviceId);
                previousToStop = existing;
            }
        }

        previousToStop?.StopSilently();

        SerialPort? serialPort = null;
        try
        {
            serialPort = new SerialPort(portName)
            {
                BaudRate = settings.BaudRate,
                DataBits = settings.DataBits,
                Parity = MapParity(settings.Parity),
                StopBits = MapStopBits(settings.StopBits),
                Handshake = MapHandshake(settings.Handshake),
                DtrEnable = settings.DtrEnable,
                RtsEnable = settings.RtsEnable,
                ReadBufferSize = ReadBufferSize,
                ReadTimeout = ReadTimeoutMs
            };

            serialPort.Open();
        }
        catch (Exception ex)
        {
            serialPort?.Dispose();
            errorMessage = FormatFriendlyOpenError(portName, ex);
            RaiseStateChanged(deviceId, portName, SerialConnectionState.Error, errorMessage);
            return false;
        }

        var session = new ActiveSession(deviceId, portName, settings, serialPort);

        lock (_gate)
        {
            if (_disposed)
            {
                session.StopSilently();
                errorMessage = "Session manager disposed.";
                return false;
            }

            _sessions[deviceId] = session;
        }

        RaiseStateChanged(deviceId, portName, SerialConnectionState.Connected, $"Connected to {portName} @ {settings.BaudRate}");

        var readerThread = new Thread(() => ReadLoop(session))
        {
            IsBackground = true,
            Name = $"SerialReader-{portName}"
        };
        readerThread.Start();

        return true;
    }

    public void Disconnect(string deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
        {
            return;
        }

        ActiveSession? session;
        lock (_gate)
        {
            if (!_sessions.Remove(deviceId, out session))
            {
                return;
            }
        }

        session.StopSilently();
        RaiseStateChanged(session.DeviceId, session.PortName, SerialConnectionState.Disconnected, "Disconnected");
    }

    public void DisconnectAll()
    {
        List<ActiveSession> toStop;
        lock (_gate)
        {
            toStop = _sessions.Values.ToList();
            _sessions.Clear();
        }

        foreach (var session in toStop)
        {
            session.StopSilently();
            RaiseStateChanged(session.DeviceId, session.PortName, SerialConnectionState.Disconnected, "Disconnected");
        }
    }

    public SerialConnectionState GetState(string deviceId)
    {
        lock (_gate)
        {
            return _sessions.TryGetValue(deviceId, out var session) && session.Port.IsOpen
                ? SerialConnectionState.Connected
                : SerialConnectionState.Disconnected;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        List<ActiveSession> toStop;
        lock (_gate)
        {
            toStop = _sessions.Values.ToList();
            _sessions.Clear();
        }

        foreach (var session in toStop)
        {
            session.StopSilently();
        }
    }

    private void ReadLoop(ActiveSession session)
    {
        var buffer = new byte[ReadBufferSize];

        try
        {
            while (!session.IsStopping)
            {
                int bytesRead;
                try
                {
                    bytesRead = session.Port.Read(buffer, 0, buffer.Length);
                }
                catch (TimeoutException)
                {
                    // Normal idle timeout; loop checks IsStopping and resumes waiting
                    continue;
                }

                if (bytesRead <= 0)
                {
                    continue;
                }

                var timestamp = DateTimeOffset.Now;
                var payload = new byte[bytesRead];
                Buffer.BlockCopy(buffer, 0, payload, 0, bytesRead);

                DataReceived?.Invoke(this, new SerialDataReceivedEventArgs(
                    session.DeviceId,
                    session.PortName,
                    payload,
                    bytesRead,
                    timestamp));
            }
        }
        catch (Exception) when (session.IsStopping || _disposed)
        {
            // Closing SerialPort during Disconnect/Dispose unblocks Read cleanly
        }
        catch (Exception ex)
        {
            bool wasCurrent;
            lock (_gate)
            {
                wasCurrent = _sessions.TryGetValue(session.DeviceId, out var current) && ReferenceEquals(current, session);
                if (wasCurrent)
                {
                    _sessions.Remove(session.DeviceId);
                }
            }

            session.StopSilently();

            if (wasCurrent && !_disposed)
            {
                var detail = string.IsNullOrWhiteSpace(ex.Message) ? "USB unplugged or I/O error" : ex.Message;
                var message = $"{session.PortName} disconnected: {detail}";
                RaiseStateChanged(session.DeviceId, session.PortName, SerialConnectionState.Error, message);
            }
        }
    }

    private void RaiseStateChanged(string deviceId, string portName, SerialConnectionState state, string? message)
    {
        StateChanged?.Invoke(this, new SerialPortStateChangedEventArgs(deviceId, portName, state, message));
    }

    private static string FormatFriendlyOpenError(string portName, Exception ex) => ex switch
    {
        UnauthorizedAccessException => $"{portName} is busy (in use by another app)",
        FileNotFoundException or IOException => $"{portName} is unavailable or unplugged ({ex.Message})",
        ArgumentOutOfRangeException => $"Unsupported serial setting on {portName}: {ex.Message}",
        _ => $"Could not open {portName}: {ex.Message}"
    };

    private static Parity MapParity(SerialParity parity) => parity switch
    {
        SerialParity.Odd => Parity.Odd,
        SerialParity.Even => Parity.Even,
        SerialParity.Mark => Parity.Mark,
        SerialParity.Space => Parity.Space,
        _ => Parity.None
    };

    private static StopBits MapStopBits(SerialStopBits stopBits) => stopBits switch
    {
        SerialStopBits.OnePointFive => StopBits.OnePointFive,
        SerialStopBits.Two => StopBits.Two,
        _ => StopBits.One
    };

    private static Handshake MapHandshake(SerialHandshake handshake) => handshake switch
    {
        SerialHandshake.XOnXOff => Handshake.XOnXOff,
        SerialHandshake.RequestToSend => Handshake.RequestToSend,
        SerialHandshake.RequestToSendXOnXOff => Handshake.RequestToSendXOnXOff,
        _ => Handshake.None
    };

    private sealed class ActiveSession(
        string deviceId,
        string portName,
        SerialPortSettings settings,
        SerialPort port)
    {
        private int _stopped;

        public string DeviceId { get; } = deviceId;
        public string PortName { get; } = portName;
        public SerialPortSettings Settings { get; } = settings;
        public SerialPort Port { get; } = port;
        public bool IsStopping => Volatile.Read(ref _stopped) != 0;

        public bool HasSameHardwareConfig(SerialPortSettings other) =>
            Settings.BaudRate == other.BaudRate &&
            Settings.DataBits == other.DataBits &&
            Settings.Parity == other.Parity &&
            Settings.StopBits == other.StopBits &&
            Settings.Handshake == other.Handshake &&
            Settings.DtrEnable == other.DtrEnable &&
            Settings.RtsEnable == other.RtsEnable;

        public void StopSilently()
        {
            if (Interlocked.Exchange(ref _stopped, 1) != 0)
            {
                return;
            }

            try { if (Port.IsOpen) Port.Close(); } catch { }
            try { Port.Dispose(); } catch { }
        }
    }
}
