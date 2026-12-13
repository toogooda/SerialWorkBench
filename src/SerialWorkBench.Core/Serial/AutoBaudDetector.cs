namespace SerialWorkBench.Core.Serial;

public enum AutoBaudState
{
    Probing = 0,
    Verifying = 1,
    Locked = 2,
    Exhausted = 3
}

public sealed record AutoBaudAction(
    byte[]? ForwardBytes = null,
    int? SwitchToBaudRate = null,
    int? EnteredVerifyingBaudRate = null,
    bool UnlockedFromVerifying = false,
    int? LockedBaudRate = null,
    bool IsExhausted = false)
{
    public static readonly AutoBaudAction None = new();
}

/// <summary>
/// Per-port standard-rate auto-baud state machine:
/// 1. Probing: sweeps priority standard rates (up to 2 passes), holding back garbled bytes.
/// 2. Verifying (3s sanity watch): replays clean ASCII immediately into the terminal while watching
///    incoming chunks for 3 seconds so an ESP ROM->firmware baud switch automatically unlocks and resumes probing.
/// 3. Locked: confirms the baud rate so the UI switches 'Auto' -> detected baud and persists to devices.json.
/// </summary>
public sealed class AutoBaudDetector
{
    public static readonly IReadOnlyList<int> CandidateBaudRates =
    [
        115200,
        9600,
        57600,
        38400,
        19200,
        230400,
        460800,
        921600,
        74880,
        4800
    ];

    public const int DefaultMaxPasses = 2;
    public static readonly TimeSpan DefaultQuietEvaluationDelay = TimeSpan.FromMilliseconds(150);
    public static readonly TimeSpan DefaultSanityCheckDuration = TimeSpan.FromSeconds(3);
    private const int MaxProbeBufferBytes = 4096;

    private readonly object _gate = new();
    private readonly IReadOnlyList<int> _candidates;
    private readonly int _maxPasses;
    private readonly TimeSpan _quietEvaluationDelay;
    private readonly TimeSpan _sanityCheckDuration;
    private readonly List<byte> _probeBuffer = new(256);

    private AutoBaudState _state = AutoBaudState.Probing;
    private int _candidateIndex;
    private int _currentPass = 1;
    private int _framingErrors;
    private DateTimeOffset? _lastProbeByteUtc;
    private DateTimeOffset? _verifyingStartedUtc;

    public int FallbackBaudRate { get; }

    public AutoBaudState State
    {
        get { lock (_gate) return _state; }
    }

    public int CurrentBaudRate
    {
        get { lock (_gate) return _candidates[_candidateIndex]; }
    }

    public AutoBaudDetector(
        int fallbackBaudRate = 115200,
        IReadOnlyList<int>? candidates = null,
        int maxPasses = DefaultMaxPasses,
        TimeSpan? quietEvaluationDelay = null,
        TimeSpan? sanityCheckDuration = null)
    {
        FallbackBaudRate = fallbackBaudRate > 0 ? fallbackBaudRate : 115200;
        _candidates = candidates is { Count: > 0 } ? candidates : CandidateBaudRates;
        _maxPasses = Math.Max(1, maxPasses);
        _quietEvaluationDelay = quietEvaluationDelay ?? DefaultQuietEvaluationDelay;
        _sanityCheckDuration = sanityCheckDuration ?? DefaultSanityCheckDuration;
    }

    public AutoBaudAction OnFramingError(DateTimeOffset nowUtc)
    {
        lock (_gate)
        {
            if (_state is AutoBaudState.Locked or AutoBaudState.Exhausted)
            {
                return AutoBaudAction.None;
            }

            _framingErrors++;

            if (_state == AutoBaudState.Verifying)
            {
                return UnlockAndAdvanceLocked(wasVerifying: true);
            }

            // Fast-fail immediately on framing error during Probing
            return AdvanceCandidateLocked(wasVerifying: false);
        }
    }

    public AutoBaudAction OnBytesReceived(ReadOnlySpan<byte> bytes, DateTimeOffset nowUtc)
    {
        if (bytes.IsEmpty)
        {
            return AutoBaudAction.None;
        }

        lock (_gate)
        {
            if (_state == AutoBaudState.Locked || _state == AutoBaudState.Exhausted)
            {
                return new AutoBaudAction(ForwardBytes: bytes.ToArray());
            }

            if (_state == AutoBaudState.Verifying)
            {
                if (AsciiBaudScorer.IsVerifyingChunkGarbled(bytes, _framingErrors))
                {
                    return UnlockAndAdvanceLocked(wasVerifying: true);
                }

                // Still clean! Forward straight to terminal; check if 3s sanity window already elapsed
                var forwarded = bytes.ToArray();
                if (_verifyingStartedUtc.HasValue && nowUtc - _verifyingStartedUtc.Value >= _sanityCheckDuration)
                {
                    _state = AutoBaudState.Locked;
                    return new AutoBaudAction(ForwardBytes: forwarded, LockedBaudRate: _candidates[_candidateIndex]);
                }

                return new AutoBaudAction(ForwardBytes: forwarded);
            }

            // State == Probing: accumulate into probe buffer (held back from terminal)
            var remainingCapacity = MaxProbeBufferBytes - _probeBuffer.Count;
            if (remainingCapacity > 0)
            {
                var toCopy = Math.Min(remainingCapacity, bytes.Length);
                for (var i = 0; i < toCopy; i++)
                {
                    _probeBuffer.Add(bytes[i]);
                }
            }

            _lastProbeByteUtc = nowUtc;
            return EvaluateProbeBufferLocked(nowUtc, allowShortSample: false);
        }
    }

    /// <summary>
    /// Periodic tick called on the UI timer (~100ms) to:
    /// - evaluate short buffered probe chunks (10-19 bytes) after a 150ms quiet gap, and
    /// - complete the 3-second sanity check and lock the verified baud rate.
    /// </summary>
    public AutoBaudAction OnTick(DateTimeOffset nowUtc)
    {
        lock (_gate)
        {
            if (_state == AutoBaudState.Verifying &&
                _verifyingStartedUtc.HasValue &&
                nowUtc - _verifyingStartedUtc.Value >= _sanityCheckDuration)
            {
                _state = AutoBaudState.Locked;
                return new AutoBaudAction(LockedBaudRate: _candidates[_candidateIndex]);
            }

            if (_state == AutoBaudState.Probing &&
                _probeBuffer.Count >= AsciiBaudScorer.MinBytesWithBreak &&
                _lastProbeByteUtc.HasValue &&
                nowUtc - _lastProbeByteUtc.Value >= _quietEvaluationDelay)
            {
                return EvaluateProbeBufferLocked(nowUtc, allowShortSample: true);
            }

            return AutoBaudAction.None;
        }
    }

    private AutoBaudAction EvaluateProbeBufferLocked(DateTimeOffset nowUtc, bool allowShortSample)
    {
        var bufferArray = _probeBuffer.ToArray();
        var score = AsciiBaudScorer.EvaluateProbeSample(bufferArray, _framingErrors, allowShortSample);

        if (score.Verdict == BaudSampleVerdict.NeedMoreData)
        {
            return AutoBaudAction.None;
        }

        if (score.Verdict == BaudSampleVerdict.CleanAscii)
        {
            _state = AutoBaudState.Verifying;
            _verifyingStartedUtc = nowUtc;
            _framingErrors = 0;
            _probeBuffer.Clear();
            _lastProbeByteUtc = null;

            return new AutoBaudAction(
                ForwardBytes: bufferArray,
                EnteredVerifyingBaudRate: _candidates[_candidateIndex]);
        }

        return AdvanceCandidateLocked(wasVerifying: false);
    }

    private AutoBaudAction UnlockAndAdvanceLocked(bool wasVerifying)
    {
        _state = AutoBaudState.Probing;
        _verifyingStartedUtc = null;
        return AdvanceCandidateLocked(wasVerifying);
    }

    private AutoBaudAction AdvanceCandidateLocked(bool wasVerifying)
    {
        _probeBuffer.Clear();
        _framingErrors = 0;
        _lastProbeByteUtc = null;

        _candidateIndex++;
        if (_candidateIndex >= _candidates.Count)
        {
            _currentPass++;
            if (_currentPass > _maxPasses)
            {
                _state = AutoBaudState.Exhausted;
                _candidateIndex = 0;
                return new AutoBaudAction(
                    SwitchToBaudRate: FallbackBaudRate,
                    UnlockedFromVerifying: wasVerifying,
                    IsExhausted: true);
            }

            _candidateIndex = 0;
        }

        return new AutoBaudAction(
            SwitchToBaudRate: _candidates[_candidateIndex],
            UnlockedFromVerifying: wasVerifying);
    }
}
