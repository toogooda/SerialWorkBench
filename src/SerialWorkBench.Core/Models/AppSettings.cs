namespace SerialWorkBench.Core.Models;

public enum TimestampDisplayMode
{
    WallClock = 0,
    DeltaMs = 1,
    WallClockAndDelta = 2
}

/// <summary>
/// Persisted application-wide UI and terminal preferences stored in %AppData%\SerialWorkBench\settings.json.
/// </summary>
public sealed record AppSettings
{
    public const double MinFontSize = 9.0;
    public const double MaxFontSize = 24.0;
    public const double DefaultFontSize = 13.0;
    public const int DefaultMaxScrollbackLines = 5_000;
    public const int DefaultMcpPort = 47291;
    public const int MinMcpPort = 1024;
    public const int MaxMcpPort = 65535;

    public double TerminalFontSize { get; init; } = DefaultFontSize;
    public TimestampDisplayMode TimestampMode { get; init; } = TimestampDisplayMode.WallClock;
    public int MaxLineLength { get; init; } = 512;
    public int MaxScrollbackLines { get; init; } = DefaultMaxScrollbackLines;
    public bool ShowSystemMessages { get; init; } = true;
    public bool AutoReleaseOnFlash { get; init; } = true;
    public bool McpEnabled { get; init; } = false;
    public int McpPort { get; init; } = DefaultMcpPort;
    public string? LogDirectory { get; init; }
    public double SidebarWidth { get; init; } = 400.0;
    public double WindowWidth { get; init; } = 1280.0;
    public double WindowHeight { get; init; } = 780.0;

    public AppSettings Sanitize() => this with
    {
        TerminalFontSize = Math.Clamp(TerminalFontSize, MinFontSize, MaxFontSize),
        MaxLineLength = MaxLineLength <= 0 ? 512 : Math.Clamp(MaxLineLength, 64, 16_384),
        MaxScrollbackLines = Math.Clamp(MaxScrollbackLines, 500, 100_000),
        SidebarWidth = Math.Clamp(SidebarWidth, 320.0, 600.0),
        WindowWidth = Math.Clamp(WindowWidth, 860.0, 3840.0),
        WindowHeight = Math.Clamp(WindowHeight, 520.0, 2160.0),
        McpPort = McpPort is >= MinMcpPort and <= MaxMcpPort ? McpPort : DefaultMcpPort
    };
}
