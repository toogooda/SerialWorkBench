using System.Text;
using SerialWorkBench.Core.Models;

namespace SerialWorkBench.Core.Terminal;

/// <summary>
/// Thread-safe multi-port interleaved live-line terminal engine.
/// Each port maintains at most one active open line; concurrent ports stream character-by-character
/// in-place on their own timestamped line in exact line-start order. Once a line terminator (or the
/// 512-char Runaway Line Guard) closes a port's active line, its next character starts a fresh
/// timestamped line at the bottom.
/// </summary>
public sealed class InterleavedTerminalEngine
{
    public const int DefaultMaxLineLength = 512;
    public const int DefaultMaxScrollbackLines = 5_000;

    private readonly object _gate = new();
    private readonly LinkedList<MutableLine> _lines = new();
    private readonly Dictionary<string, PortStreamState> _portStates = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Raised whenever a line is finalized (CR/LF, 512-char Runaway Line Guard, port close, or system note).
    /// Invoked outside the engine lock so listeners (such as live file loggers) cannot deadlock.
    /// </summary>
    public event Action<TerminalLineSnapshot>? LineCompleted;

    /// <summary>
    /// Raised whenever any line is created, appended to, completed, or a system note is added.
    /// Invoked outside the engine lock with zero overhead when no subscribers are attached.
    /// Used by event-driven waiters such as MCP wait_for_text.
    /// </summary>
    public event Action<TerminalLineSnapshot>? LineUpdated;

    // Pending UI delta state (coalesced between DrainDelta calls)
    private bool _pendingClear;
    private int _pendingTrimmedCount;
    private readonly List<MutableLine> _pendingAdded = [];
    private readonly HashSet<long> _pendingAddedIds = [];
    private readonly Dictionary<long, MutableLine> _pendingUpdated = new();

    private long _nextLineId = 1;

    public int MaxLineLength { get; set; }
    public int MaxScrollbackLines { get; set; }
    public bool StripAnsiEscapeCodes { get; set; } = true;

    public int LineCount
    {
        get
        {
            lock (_gate)
            {
                return _lines.Count;
            }
        }
    }

    public long LatestLineId
    {
        get
        {
            lock (_gate)
            {
                return _nextLineId - 1;
            }
        }
    }

    public long EarliestBufferedLineId
    {
        get
        {
            lock (_gate)
            {
                return _lines.First?.Value.LineId ?? 0;
            }
        }
    }

    public InterleavedTerminalEngine(
        int maxLineLength = DefaultMaxLineLength,
        int maxScrollbackLines = DefaultMaxScrollbackLines)
    {
        MaxLineLength = maxLineLength;
        MaxScrollbackLines = Math.Max(100, maxScrollbackLines);
    }

    public void IngestBytes(ReadOnlySpan<byte> bytes, DateTimeOffset timestamp, PortStreamMetadata metadata)
    {
        if (bytes.IsEmpty)
        {
            return;
        }

        ArgumentNullException.ThrowIfNull(metadata);

        List<TerminalLineSnapshot>? completed = null;
        TerminalLineSnapshot? activeSnapshot = null;
        lock (_gate)
        {
            var state = GetOrCreatePortState(metadata.DeviceId);
            var charBuffer = new char[Encoding.UTF8.GetMaxCharCount(bytes.Length) + 1];
            var charCount = state.Decoder.GetChars(bytes, charBuffer, flush: false);

            for (var i = 0; i < charCount; i++)
            {
                ProcessCharLocked(state, charBuffer[i], timestamp, metadata, ref completed);
            }

            if (LineUpdated is not null && state.ActiveLine is not null)
            {
                activeSnapshot = state.ActiveLine.ToSnapshot();
            }
        }

        EmitCompletedLines(completed);
        EmitUpdatedLines(completed, activeSnapshot);
    }

    public void IngestText(string text, DateTimeOffset timestamp, PortStreamMetadata metadata)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        ArgumentNullException.ThrowIfNull(metadata);

        List<TerminalLineSnapshot>? completed = null;
        TerminalLineSnapshot? activeSnapshot = null;
        lock (_gate)
        {
            var state = GetOrCreatePortState(metadata.DeviceId);
            for (var i = 0; i < text.Length; i++)
            {
                ProcessCharLocked(state, text[i], timestamp, metadata, ref completed);
            }

            if (LineUpdated is not null && state.ActiveLine is not null)
            {
                activeSnapshot = state.ActiveLine.ToSnapshot();
            }
        }

        EmitCompletedLines(completed);
        EmitUpdatedLines(completed, activeSnapshot);
    }

    /// <summary>
    /// Finalizes any currently open line for a port (e.g. when the user disconnects it).
    /// </summary>
    public void CloseActiveLine(string deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
        {
            return;
        }

        List<TerminalLineSnapshot>? completed = null;
        lock (_gate)
        {
            if (!_portStates.TryGetValue(deviceId, out var state))
            {
                return;
            }

            FinalizeActiveLineLocked(state, wasGuardWrapped: false, ref completed);
            state.PendingLfAfterCr = false;
            state.AnsiState = AnsiParseState.Normal;
        }

        EmitCompletedLines(completed);
        EmitUpdatedLines(completed, null);
    }

    /// <summary>
    /// Appends a completed system status line (e.g. connect/disconnect/error notice) at the bottom.
    /// </summary>
    public void AppendSystemNote(string deviceId, string portLabel, string colorHex, string message, DateTimeOffset timestamp)
    {
        TerminalLineSnapshot snapshot;
        lock (_gate)
        {
            var line = new MutableLine(_nextLineId++, timestamp, deviceId, portLabel, colorHex, isSystemNote: true)
            {
                IsComplete = true
            };
            line.Text.Append(message);

            AppendNewLineLocked(line);
            snapshot = line.ToSnapshot();
        }

        LineCompleted?.Invoke(snapshot);
        LineUpdated?.Invoke(snapshot);
    }

    /// <summary>
    /// Clears all buffered lines and resets all open port states.
    /// </summary>
    public void Clear()
    {
        lock (_gate)
        {
            _lines.Clear();
            foreach (var state in _portStates.Values)
            {
                state.ActiveLine = null;
                state.PendingLfAfterCr = false;
                state.AnsiState = AnsiParseState.Normal;
            }

            _pendingClear = true;
            _pendingTrimmedCount = 0;
            _pendingAdded.Clear();
            _pendingAddedIds.Clear();
            _pendingUpdated.Clear();
        }
    }

    /// <summary>
    /// Returns a full snapshot of all current lines (useful for tests or exports).
    /// </summary>
    public IReadOnlyList<TerminalLineSnapshot> GetAllLinesSnapshot()
    {
        lock (_gate)
        {
            var result = new List<TerminalLineSnapshot>(_lines.Count);
            foreach (var line in _lines)
            {
                result.Add(line.ToSnapshot());
            }

            return result;
        }
    }

    /// <summary>
    /// Drains all coalesced line additions, in-place updates, clears, and trims since the previous drain.
    /// </summary>
    public TerminalBatchDelta DrainDelta()
    {
        lock (_gate)
        {
            if (!_pendingClear &&
                _pendingTrimmedCount == 0 &&
                _pendingAdded.Count == 0 &&
                _pendingUpdated.Count == 0)
            {
                return new TerminalBatchDelta(false, 0, [], []);
            }

            var added = new List<TerminalLineSnapshot>(_pendingAdded.Count);
            foreach (var line in _pendingAdded)
            {
                added.Add(line.ToSnapshot());
            }

            var updated = new List<TerminalLineSnapshot>(_pendingUpdated.Count);
            foreach (var line in _pendingUpdated.Values)
            {
                updated.Add(line.ToSnapshot());
            }

            var delta = new TerminalBatchDelta(_pendingClear, _pendingTrimmedCount, added, updated);

            _pendingClear = false;
            _pendingTrimmedCount = 0;
            _pendingAdded.Clear();
            _pendingAddedIds.Clear();
            _pendingUpdated.Clear();

            return delta;
        }
    }

    private void ProcessCharLocked(
        PortStreamState state,
        char ch,
        DateTimeOffset timestamp,
        PortStreamMetadata metadata,
        ref List<TerminalLineSnapshot>? completed)
    {
        if (StripAnsiEscapeCodes && TryConsumeAnsiChar(state, ch))
        {
            return;
        }

        // Line ending handling
        if (ch == '\r')
        {
            if (metadata.LineEndingMode == SerialLineEndingMode.LfOnly)
            {
                return;
            }

            FinalizeActiveLineLocked(state, wasGuardWrapped: false, ref completed);
            state.PendingLfAfterCr = metadata.LineEndingMode == SerialLineEndingMode.CrLfOrLf;
            return;
        }

        if (ch == '\n')
        {
            if (metadata.LineEndingMode == SerialLineEndingMode.CrOnly)
            {
                return;
            }

            if (state.PendingLfAfterCr)
            {
                state.PendingLfAfterCr = false;
                return;
            }

            FinalizeActiveLineLocked(state, wasGuardWrapped: false, ref completed);
            return;
        }

        // Any non-LF character clears the CR->LF coalescing latch
        state.PendingLfAfterCr = false;

        // Sanitize C0/DEL control chars (keep tab expanded to 4 spaces)
        if (ch == '\t')
        {
            AppendTextToActiveLineLocked(state, "    ", timestamp, metadata, ref completed);
            return;
        }

        if (ch < 0x20 || ch == 0x7F)
        {
            return;
        }

        AppendCharToActiveLineLocked(state, ch, timestamp, metadata, ref completed);
    }

    private void AppendTextToActiveLineLocked(
        PortStreamState state,
        string text,
        DateTimeOffset timestamp,
        PortStreamMetadata metadata,
        ref List<TerminalLineSnapshot>? completed)
    {
        foreach (var c in text)
        {
            AppendCharToActiveLineLocked(state, c, timestamp, metadata, ref completed);
        }
    }

    private void AppendCharToActiveLineLocked(
        PortStreamState state,
        char ch,
        DateTimeOffset timestamp,
        PortStreamMetadata metadata,
        ref List<TerminalLineSnapshot>? completed)
    {
        var line = state.ActiveLine;
        if (line is null)
        {
            line = new MutableLine(
                _nextLineId++,
                timestamp,
                metadata.DeviceId,
                metadata.PortLabel,
                metadata.ColorHex,
                isSystemNote: false);

            state.ActiveLine = line;
            AppendNewLineLocked(line);
        }
        else
        {
            line.PortLabel = metadata.PortLabel;
            line.ColorHex = metadata.ColorHex;
            MarkLineUpdatedLocked(line);
        }

        line.Text.Append(ch);

        // Runaway Line Guard (default 512 chars)
        if (MaxLineLength > 0 && line.Text.Length >= MaxLineLength)
        {
            FinalizeActiveLineLocked(state, wasGuardWrapped: true, ref completed);
        }
    }

    private void AppendNewLineLocked(MutableLine line)
    {
        var node = _lines.AddLast(line);
        line.Node = node;

        _pendingAdded.Add(line);
        _pendingAddedIds.Add(line.LineId);

        // Enforce bounded scrollback
        while (_lines.Count > MaxScrollbackLines && _lines.First is { } oldestNode)
        {
            var oldest = oldestNode.Value;
            _lines.RemoveFirst();
            oldest.Node = null;

            // Detach if it was somehow still an active open line
            if (_portStates.TryGetValue(oldest.DeviceId, out var ownerState) &&
                ReferenceEquals(ownerState.ActiveLine, oldest))
            {
                ownerState.ActiveLine = null;
            }

            if (_pendingAddedIds.Remove(oldest.LineId))
            {
                _pendingAdded.Remove(oldest);
            }
            else
            {
                _pendingUpdated.Remove(oldest.LineId);
                _pendingTrimmedCount++;
            }
        }
    }

    private void FinalizeActiveLineLocked(
        PortStreamState state,
        bool wasGuardWrapped,
        ref List<TerminalLineSnapshot>? completed)
    {
        var line = state.ActiveLine;
        if (line is null)
        {
            return;
        }

        line.IsComplete = true;
        if (wasGuardWrapped)
        {
            line.WasGuardWrapped = true;
        }

        MarkLineUpdatedLocked(line);
        state.ActiveLine = null;

        if (LineCompleted is not null || LineUpdated is not null)
        {
            completed ??= [];
            completed.Add(line.ToSnapshot());
        }
    }

    private void EmitCompletedLines(List<TerminalLineSnapshot>? completed)
    {
        if (completed is null || LineCompleted is null)
        {
            return;
        }

        foreach (var snapshot in completed)
        {
            LineCompleted.Invoke(snapshot);
        }
    }

    private void EmitUpdatedLines(List<TerminalLineSnapshot>? completed, TerminalLineSnapshot? activeSnapshot)
    {
        var handler = LineUpdated;
        if (handler is null)
        {
            return;
        }

        if (completed is not null)
        {
            foreach (var snapshot in completed)
            {
                handler.Invoke(snapshot);
            }
        }

        if (activeSnapshot is not null)
        {
            handler.Invoke(activeSnapshot);
        }
    }

    private void MarkLineUpdatedLocked(MutableLine line)
    {
        // If the line is still sitting in _pendingAdded, it will be emitted with its latest text anyway
        if (_pendingAddedIds.Contains(line.LineId))
        {
            return;
        }

        _pendingUpdated[line.LineId] = line;
    }

    private PortStreamState GetOrCreatePortState(string deviceId)
    {
        if (!_portStates.TryGetValue(deviceId, out var state))
        {
            state = new PortStreamState();
            _portStates[deviceId] = state;
        }

        return state;
    }

    private static bool TryConsumeAnsiChar(PortStreamState state, char ch)
    {
        switch (state.AnsiState)
        {
            case AnsiParseState.Normal:
                if (ch == '\x1B')
                {
                    state.AnsiState = AnsiParseState.EscapeSeen;
                    return true;
                }
                return false;

            case AnsiParseState.EscapeSeen:
                if (ch == '[')
                {
                    state.AnsiState = AnsiParseState.InCsi;
                    return true;
                }
                if (ch == ']')
                {
                    state.AnsiState = AnsiParseState.InOsc;
                    return true;
                }
                // Two-character ESC sequence
                state.AnsiState = AnsiParseState.Normal;
                return true;

            case AnsiParseState.InCsi:
                // CSI final byte is in 0x40..0x7E (e.g. 'm', 'K', 'J', 'H')
                if (ch is >= '@' and <= '~')
                {
                    state.AnsiState = AnsiParseState.Normal;
                }
                return true;

            case AnsiParseState.InOsc:
                // OSC ends with BEL (\x07) or ST (ESC \)
                if (ch == '\x07' || ch == '\\')
                {
                    state.AnsiState = AnsiParseState.Normal;
                }
                return true;

            default:
                state.AnsiState = AnsiParseState.Normal;
                return false;
        }
    }

    private enum AnsiParseState
    {
        Normal,
        EscapeSeen,
        InCsi,
        InOsc
    }

    private sealed class PortStreamState
    {
        public Decoder Decoder { get; } = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false).GetDecoder();
        public MutableLine? ActiveLine { get; set; }
        public bool PendingLfAfterCr { get; set; }
        public AnsiParseState AnsiState { get; set; } = AnsiParseState.Normal;
    }

    private sealed class MutableLine(
        long lineId,
        DateTimeOffset startTimestamp,
        string deviceId,
        string portLabel,
        string colorHex,
        bool isSystemNote)
    {
        public long LineId { get; } = lineId;
        public DateTimeOffset StartTimestamp { get; } = startTimestamp;
        public string DeviceId { get; } = deviceId;
        public string PortLabel { get; set; } = portLabel;
        public string ColorHex { get; set; } = colorHex;
        public bool IsSystemNote { get; } = isSystemNote;
        public StringBuilder Text { get; } = new(64);
        public bool IsComplete { get; set; }
        public bool WasGuardWrapped { get; set; }
        public LinkedListNode<MutableLine>? Node { get; set; }

        public TerminalLineSnapshot ToSnapshot() => new(
            LineId,
            StartTimestamp,
            DeviceId,
            PortLabel,
            ColorHex,
            Text.ToString(),
            IsComplete,
            WasGuardWrapped,
            IsSystemNote);
    }
}
