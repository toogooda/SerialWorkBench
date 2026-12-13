namespace SerialWorkBench.Core.Models;

public enum SerialParity
{
    None = 0,
    Odd = 1,
    Even = 2,
    Mark = 3,
    Space = 4
}

public enum SerialStopBits
{
    One = 1,
    OnePointFive = 2,
    Two = 3
}

public enum SerialHandshake
{
    None = 0,
    XOnXOff = 1,
    RequestToSend = 2,
    RequestToSendXOnXOff = 3
}

public enum SerialLineEndingMode
{
    /// <summary>
    /// Treat \r\n, \n, or standalone \r as a line break (coalescing \r\n into a single break).
    /// </summary>
    CrLfOrLf = 0,

    /// <summary>
    /// Only \n ends a line; \r is stripped.
    /// </summary>
    LfOnly = 1,

    /// <summary>
    /// Only \r ends a line; \n is stripped.
    /// </summary>
    CrOnly = 2
}

/// <summary>
/// Configurable UART/serial line settings for a port profile.
/// </summary>
public sealed record SerialPortSettings
{
    public static readonly IReadOnlyList<int> StandardBaudRates =
    [
        1200,
        2400,
        4800,
        9600,
        19200,
        38400,
        57600,
        74880,
        115200,
        230400,
        250000,
        460800,
        500000,
        921600,
        1000000,
        2000000
    ];

    public static readonly IReadOnlyList<int> StandardDataBits = [5, 6, 7, 8];

    public int BaudRate { get; init; } = 115200;
    public bool AutoBaudPending { get; init; } = false;
    public int DataBits { get; init; } = 8;
    public SerialParity Parity { get; init; } = SerialParity.None;
    public SerialStopBits StopBits { get; init; } = SerialStopBits.One;
    public SerialHandshake Handshake { get; init; } = SerialHandshake.None;
    public bool DtrEnable { get; init; } = false;
    public bool RtsEnable { get; init; } = false;
    public SerialLineEndingMode LineEndingMode { get; init; } = SerialLineEndingMode.CrLfOrLf;
    public bool AutoReconnect { get; init; } = true;

    public string FormatCompactSummary()
    {
        var parityChar = Parity switch
        {
            SerialParity.None => "N",
            SerialParity.Odd => "O",
            SerialParity.Even => "E",
            SerialParity.Mark => "M",
            SerialParity.Space => "S",
            _ => "N"
        };

        var stopText = StopBits switch
        {
            SerialStopBits.One => "1",
            SerialStopBits.OnePointFive => "1.5",
            SerialStopBits.Two => "2",
            _ => "1"
        };

        return $"{DataBits}{parityChar}{stopText}";
    }
}
