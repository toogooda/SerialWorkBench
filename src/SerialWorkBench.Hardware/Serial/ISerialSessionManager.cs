using SerialWorkBench.Core.Models;

namespace SerialWorkBench.Hardware.Serial;

public enum SerialConnectionState
{
    Disconnected = 0,
    Connected = 1,
    Error = 2
}

public sealed class SerialDataReceivedEventArgs(
    string deviceId,
    string portName,
    byte[] data,
    int length,
    DateTimeOffset timestamp) : EventArgs
{
    public string DeviceId { get; } = deviceId;
    public string PortName { get; } = portName;
    public byte[] Data { get; } = data;
    public int Length { get; } = length;
    public DateTimeOffset Timestamp { get; } = timestamp;
}

public sealed class SerialPortStateChangedEventArgs(
    string deviceId,
    string portName,
    SerialConnectionState state,
    string? message = null) : EventArgs
{
    public string DeviceId { get; } = deviceId;
    public string PortName { get; } = portName;
    public SerialConnectionState State { get; } = state;
    public string? Message { get; } = message;
}

public sealed class SerialFramingErrorEventArgs(
    string deviceId,
    string portName,
    DateTimeOffset timestamp) : EventArgs
{
    public string DeviceId { get; } = deviceId;
    public string PortName { get; } = portName;
    public DateTimeOffset Timestamp { get; } = timestamp;
}

/// <summary>
/// Manages concurrent receive-only serial port sessions keyed by hardware StableId.
/// </summary>
public interface ISerialSessionManager : IDisposable
{
    event EventHandler<SerialDataReceivedEventArgs>? DataReceived;
    event EventHandler<SerialPortStateChangedEventArgs>? StateChanged;
    event EventHandler<SerialFramingErrorEventArgs>? FramingErrorReceived;

    bool Connect(string deviceId, string portName, SerialPortSettings settings, out string? errorMessage);
    bool TrySwitchBaudRate(string deviceId, int newBaudRate);
    void Disconnect(string deviceId);
    void DisconnectAll();
    SerialConnectionState GetState(string deviceId);
}
