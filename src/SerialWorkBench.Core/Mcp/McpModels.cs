using SerialWorkBench.Core.Terminal;

namespace SerialWorkBench.Core.Mcp;

public enum McpAgentConfigFormat
{
    GenericStdioJson = 0,
    ClaudeCodeStdioCli = 1,
    VsCodeStdioJson = 2,
    DirectHttpJson = 3
}

public sealed record McpDeviceInfo(
    string DeviceId,
    string Name,
    string PortName,
    string ChipFamily,
    int BaudRate,
    string Framing,
    string State,
    string AutoBaudState,
    bool IsPresent,
    bool IsEnabled,
    bool IsConnected,
    bool IsUiMuted,
    bool IsHiddenByDeviceFilter,
    string ColorHex);

public sealed record McpWorkbenchState(
    IReadOnlyList<McpDeviceInfo> VisibleDevices,
    IReadOnlyList<McpDeviceInfo> HiddenByDeviceFilterDevices,
    bool IsAllPaused,
    string ActiveUiFilter,
    bool ShowSystemMessagesInUi,
    int MaxScrollbackLines);

public sealed record McpConnectionResult(
    bool Success,
    string Message,
    McpDeviceInfo? Device);

public sealed record McpSessionSnapshot(
    string SessionId,
    string ClientName,
    string ClientVersion,
    DateTimeOffset ConnectedAt,
    DateTimeOffset LastActivityAt,
    int ToolCallCount,
    int ActiveToolCount,
    string? ActiveWaitPattern,
    bool HasOpenSseStream);

public sealed record McpActivitySnapshot(
    bool IsListening,
    int Port,
    string? BindError,
    bool IsEnabled,
    bool IsBusy,
    IReadOnlyList<McpSessionSnapshot> ConnectedSessions,
    IReadOnlyList<string> ActiveWaitPatterns,
    string? LastDeniedClientName,
    DateTimeOffset? LastDeniedAt);

public sealed record McpLineDto(
    long LineId,
    string Timestamp,
    string DeviceId,
    string DeviceName,
    string Text,
    bool IsComplete,
    bool IsSystem);

public sealed record McpTerminalLinesResult(
    IReadOnlyList<McpLineDto> Lines,
    long LatestLineId,
    int TotalBufferedLines,
    long? DroppedBeforeLineId,
    bool HasMore);

public sealed record McpSearchMatchDto(
    McpLineDto MatchedLine,
    IReadOnlyList<McpLineDto> BeforeLines,
    IReadOnlyList<McpLineDto> AfterLines);

public sealed record McpSearchResult(
    string Query,
    bool IsRegex,
    int TotalMatchCount,
    bool Truncated,
    long LatestLineId,
    IReadOnlyList<McpSearchMatchDto> Matches);

public sealed record McpDeviceActivityDto(
    string DeviceId,
    string DeviceName,
    int NewLines,
    long LastLineId,
    string LastTimestamp);

public sealed record McpActivitySummaryResult(
    bool HasNewData,
    int NewLineCount,
    long SinceLineId,
    long LatestLineId,
    int TotalBufferedLines,
    long? DroppedBeforeLineId,
    IReadOnlyList<McpDeviceActivityDto> PerDevice);

public sealed record McpWaitForTextResult(
    bool Matched,
    bool TimedOut,
    bool Cancelled,
    string Pattern,
    McpLineDto? MatchedLine,
    IReadOnlyList<McpLineDto> AfterLines,
    long LatestLineId,
    long ElapsedMs,
    string? Message,
    string? AfterCaptureStopReason = null);

/// <summary>
/// Clean bridge between the pure Core MCP protocol layer and the desktop application ViewModel.
/// </summary>
public interface IMcpWorkbenchBridge
{
    InterleavedTerminalEngine TerminalEngine { get; }
    string AppVersion { get; }

    Task<McpWorkbenchState> GetWorkbenchStateAsync(CancellationToken ct);

    Task<McpConnectionResult> SetDeviceConnectionAsync(
        string deviceQuery,
        bool connect,
        int? baudRate,
        bool useAutoBaud,
        CancellationToken ct);

    void NotifyAccessDenied(string clientName, string toolName);
}
