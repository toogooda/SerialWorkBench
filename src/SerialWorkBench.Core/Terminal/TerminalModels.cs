using SerialWorkBench.Core.Models;

namespace SerialWorkBench.Core.Terminal;

/// <summary>
/// Per-port display and framing metadata passed when ingesting serial bytes.
/// </summary>
public sealed record PortStreamMetadata(
    string DeviceId,
    string PortLabel,
    string ColorHex,
    SerialLineEndingMode LineEndingMode = SerialLineEndingMode.CrLfOrLf);

/// <summary>
/// Immutable snapshot of a terminal line emitted to the UI layer.
/// </summary>
public sealed record TerminalLineSnapshot(
    long LineId,
    DateTimeOffset StartTimestamp,
    string DeviceId,
    string PortLabel,
    string ColorHex,
    string Text,
    bool IsComplete,
    bool WasGuardWrapped = false,
    bool IsSystemNote = false);

/// <summary>
/// Coalesced UI delta drained periodically from <see cref="InterleavedTerminalEngine"/>.
/// </summary>
public sealed record TerminalBatchDelta(
    bool WasCleared,
    int TrimmedFromTopCount,
    IReadOnlyList<TerminalLineSnapshot> AddedLines,
    IReadOnlyList<TerminalLineSnapshot> UpdatedLines)
{
    public bool HasChanges =>
        WasCleared ||
        TrimmedFromTopCount > 0 ||
        AddedLines.Count > 0 ||
        UpdatedLines.Count > 0;
}
