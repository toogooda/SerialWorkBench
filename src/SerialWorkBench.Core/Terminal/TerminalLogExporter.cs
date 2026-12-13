using System.Globalization;
using System.Text;
using SerialWorkBench.Core.Models;

namespace SerialWorkBench.Core.Terminal;

/// <summary>
/// Exports captured multi-port terminal sessions to plain-text (.log) or RFC-4180 CSV (.csv).
/// </summary>
public static class TerminalLogExporter
{
    public static string FormatAsLog(
        IEnumerable<TerminalLineSnapshot> lines,
        TimestampDisplayMode mode = TimestampDisplayMode.WallClock)
    {
        ArgumentNullException.ThrowIfNull(lines);

        var sb = new StringBuilder();
        DateTimeOffset? previous = null;

        foreach (var line in lines)
        {
            var ts = TimestampFormatter.Format(line.StartTimestamp, previous, mode);
            sb.Append(ts)
              .Append("  [")
              .Append(line.PortLabel)
              .Append("] ")
              .AppendLine(line.Text);

            previous = line.StartTimestamp;
        }

        return sb.ToString();
    }

    public static string FormatAsCsv(IEnumerable<TerminalLineSnapshot> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);

        var sb = new StringBuilder();
        sb.AppendLine("LineId,Timestamp,DeltaMs,DeviceId,Port,Text");

        DateTimeOffset? previous = null;
        foreach (var line in lines)
        {
            var deltaMs = TimestampFormatter.ComputeDeltaMs(line.StartTimestamp, previous);
            sb.Append(line.LineId.ToString(CultureInfo.InvariantCulture))
              .Append(',')
              .Append(EscapeCsv(line.StartTimestamp.ToString("O", CultureInfo.InvariantCulture)))
              .Append(',')
              .Append(deltaMs.ToString("0.###", CultureInfo.InvariantCulture))
              .Append(',')
              .Append(EscapeCsv(line.DeviceId))
              .Append(',')
              .Append(EscapeCsv(line.PortLabel))
              .Append(',')
              .AppendLine(EscapeCsv(line.Text));

            previous = line.StartTimestamp;
        }

        return sb.ToString();
    }

    public static void ExportToFile(
        string filePath,
        IEnumerable<TerminalLineSnapshot> lines,
        TimestampDisplayMode mode = TimestampDisplayMode.WallClock)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(lines);

        var isCsv = filePath.EndsWith(".csv", StringComparison.OrdinalIgnoreCase);
        var content = isCsv ? FormatAsCsv(lines) : FormatAsLog(lines, mode);

        var directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(filePath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static string EscapeCsv(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        if (value.Contains(',') || value.Contains('"') || value.Contains('\r') || value.Contains('\n'))
        {
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }

        return value;
    }
}
