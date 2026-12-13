namespace SerialWorkBench.Core.Serial;

public enum BaudSampleVerdict
{
    NeedMoreData = 0,
    CleanAscii = 1,
    Garbled = 2
}

public sealed record BaudScoreResult(
    BaudSampleVerdict Verdict,
    double PrintableRatio,
    int AlphanumericCount,
    int InvalidByteCount,
    int NullByteCount);

/// <summary>
/// Heuristic byte-stream scorer that distinguishes clean ASCII/ANSI microcontroller text logs
/// from baud-rate mismatch garbage and raw binary streams.
/// </summary>
public static class AsciiBaudScorer
{
    public const int MinBytesWithBreak = 10;
    public const int MinBytesContinuous = 20;
    public const int MinAlphanumericChars = 4;
    public const double MinPrintableRatio = 0.92;
    public const double MaxSingleByteShare = 0.80;

    /// <summary>
    /// Evaluates an accumulated probe sample during the <see cref="AutoBaudState.Probing"/> phase.
    /// </summary>
    public static BaudScoreResult EvaluateProbeSample(
        ReadOnlySpan<byte> sample,
        int framingErrorCount,
        bool allowShortSample)
    {
        if (framingErrorCount > 0)
        {
            return new BaudScoreResult(BaudSampleVerdict.Garbled, 0.0, 0, sample.Length, 0);
        }

        if (sample.IsEmpty)
        {
            return new BaudScoreResult(BaudSampleVerdict.NeedMoreData, 0.0, 0, 0, 0);
        }

        AnalyzeBytes(
            sample,
            out var effectiveCount,
            out var printableCount,
            out var alphanumericCount,
            out var invalidCount,
            out var nullCount,
            out var maxSingleByteCount,
            out var hasLineBreak);

        // Fast-fail on clear baud mismatch signatures without waiting for 20 bytes
        if (nullCount >= 2 || invalidCount >= 3)
        {
            var ratio = effectiveCount > 0 ? (double)printableCount / effectiveCount : 0.0;
            return new BaudScoreResult(BaudSampleVerdict.Garbled, ratio, alphanumericCount, invalidCount, nullCount);
        }

        var enoughData = effectiveCount >= MinBytesContinuous ||
                         (effectiveCount >= MinBytesWithBreak && (allowShortSample || hasLineBreak));

        if (!enoughData)
        {
            var ratio = effectiveCount > 0 ? (double)printableCount / effectiveCount : 0.0;
            return new BaudScoreResult(BaudSampleVerdict.NeedMoreData, ratio, alphanumericCount, invalidCount, nullCount);
        }

        var printableRatio = effectiveCount > 0 ? (double)printableCount / effectiveCount : 0.0;
        var dominantShare = effectiveCount > 0 ? (double)maxSingleByteCount / effectiveCount : 1.0;

        var isClean =
            printableRatio >= MinPrintableRatio &&
            alphanumericCount >= MinAlphanumericChars &&
            dominantShare < MaxSingleByteShare;

        return new BaudScoreResult(
            isClean ? BaudSampleVerdict.CleanAscii : BaudSampleVerdict.Garbled,
            printableRatio,
            alphanumericCount,
            invalidCount,
            nullCount);
    }

    /// <summary>
    /// Checks an incoming live chunk during the 3-second <see cref="AutoBaudState.Verifying"/> sanity check.
    /// Detects sudden garbage (e.g. an ESP32/ESP8266 ROM boot banner switching to a different firmware baud rate).
    /// </summary>
    public static bool IsVerifyingChunkGarbled(ReadOnlySpan<byte> chunk, int framingErrorCount)
    {
        if (framingErrorCount > 0)
        {
            return true;
        }

        if (chunk.IsEmpty)
        {
            return false;
        }

        AnalyzeBytes(
            chunk,
            out var effectiveCount,
            out var printableCount,
            out _,
            out var invalidCount,
            out var nullCount,
            out _,
            out _);

        if (nullCount >= 2 || invalidCount >= 3)
        {
            return true;
        }

        if (effectiveCount >= 8)
        {
            var ratio = (double)printableCount / effectiveCount;
            if (ratio < 0.75)
            {
                return true;
            }
        }

        return false;
    }

    private static void AnalyzeBytes(
        ReadOnlySpan<byte> data,
        out int effectiveCount,
        out int printableCount,
        out int alphanumericCount,
        out int invalidCount,
        out int nullCount,
        out int maxSingleByteCount,
        out bool hasLineBreak)
    {
        effectiveCount = 0;
        printableCount = 0;
        alphanumericCount = 0;
        invalidCount = 0;
        nullCount = 0;
        hasLineBreak = false;

        Span<int> freq = stackalloc int[256];
        var inAnsiEsc = false;
        var inAnsiCsi = false;

        for (var i = 0; i < data.Length; i++)
        {
            var b = data[i];

            // Gracefully skip standard ANSI CSI color sequences (e.g. ESP-IDF "\x1B[0;32m")
            if (inAnsiEsc)
            {
                inAnsiEsc = false;
                if (b == (byte)'[')
                {
                    inAnsiCsi = true;
                    continue;
                }
            }
            else if (inAnsiCsi)
            {
                if (b is >= 0x40 and <= 0x7E)
                {
                    inAnsiCsi = false;
                }
                continue;
            }

            if (b == 0x1B)
            {
                inAnsiEsc = true;
                continue;
            }

            effectiveCount++;
            freq[b]++;

            if (b == 0x00)
            {
                nullCount++;
                invalidCount++;
                continue;
            }

            if (b == (byte)'\r' || b == (byte)'\n')
            {
                hasLineBreak = true;
                printableCount++;
                continue;
            }

            if (b == (byte)'\t')
            {
                printableCount++;
                continue;
            }

            if (b is >= 0x20 and <= 0x7E)
            {
                printableCount++;
                if (b is (>= (byte)'0' and <= (byte)'9') or (>= (byte)'A' and <= (byte)'Z') or (>= (byte)'a' and <= (byte)'z'))
                {
                    alphanumericCount++;
                }
                continue;
            }

            // Allow valid 2-byte UTF-8 Latin/symbol sequences (e.g. '°' = 0xC2 0xB0)
            if (b is >= 0xC2 and <= 0xDF && i + 1 < data.Length && data[i + 1] is >= 0x80 and <= 0xBF)
            {
                printableCount++;
                i++;
                continue;
            }

            invalidCount++;
        }

        maxSingleByteCount = 0;
        for (var i = 0; i < 256; i++)
        {
            if (freq[i] > maxSingleByteCount)
            {
                maxSingleByteCount = freq[i];
            }
        }
    }
}
