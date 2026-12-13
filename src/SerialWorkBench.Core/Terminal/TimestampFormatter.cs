using System.Globalization;
using SerialWorkBench.Core.Models;

namespace SerialWorkBench.Core.Terminal;

/// <summary>
/// Formats line timestamps in absolute wall-clock time, relative +Δms delta from the previous line,
/// or combined mode for analyzing multi-microcontroller timing and latency.
/// </summary>
public static class TimestampFormatter
{
    public static string Format(
        DateTimeOffset current,
        DateTimeOffset? previous,
        TimestampDisplayMode mode) => mode switch
    {
        TimestampDisplayMode.DeltaMs => FormatDeltaCompact(current, previous).PadLeft(9),
        TimestampDisplayMode.WallClockAndDelta =>
            $"{current.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)} ({FormatDeltaCompact(current, previous)})",
        _ => current.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)
    };

    public static double ComputeDeltaMs(DateTimeOffset current, DateTimeOffset? previous)
    {
        if (previous is null)
        {
            return 0.0;
        }

        return Math.Max(0.0, (current - previous.Value).TotalMilliseconds);
    }

    public static string FormatDeltaCompact(DateTimeOffset current, DateTimeOffset? previous)
    {
        var deltaMs = ComputeDeltaMs(current, previous);

        if (deltaMs < 1000.0)
        {
            return string.Create(CultureInfo.InvariantCulture, $"+{Math.Round(deltaMs):0}ms");
        }

        if (deltaMs < 60_000.0)
        {
            return string.Create(CultureInfo.InvariantCulture, $"+{deltaMs / 1000.0:0.000}s");
        }

        return string.Create(CultureInfo.InvariantCulture, $"+{deltaMs / 1000.0:0.0}s");
    }
}
