using SerialWorkBench.Core.Models;
using SerialWorkBench.Core.Terminal;

namespace SerialWorkBench.Tests;

public sealed class TimestampAndExportTests : IDisposable
{
    private readonly string _tempDir;

    public TimestampAndExportTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "SerialWorkBenchExportTests_" + Guid.NewGuid().ToString("N"));
    }

    [Fact]
    public void TimestampFormatter_FormatsWallClockDeltaAndCombinedCorrectly()
    {
        var t0 = new DateTimeOffset(2026, 12, 13, 11, 53, 47, 100, TimeSpan.Zero);
        var t1 = t0.AddMilliseconds(314);
        var t2 = t1.AddMilliseconds(1250);

        Assert.Equal("11:53:47.100", TimestampFormatter.Format(t0, null, TimestampDisplayMode.WallClock));
        Assert.Equal("+0ms", TimestampFormatter.Format(t0, null, TimestampDisplayMode.DeltaMs).Trim());
        Assert.Equal("+314ms", TimestampFormatter.Format(t1, t0, TimestampDisplayMode.DeltaMs).Trim());
        Assert.Equal("+1.250s", TimestampFormatter.Format(t2, t1, TimestampDisplayMode.DeltaMs).Trim());
        Assert.Equal("11:53:47.414 (+314ms)", TimestampFormatter.Format(t1, t0, TimestampDisplayMode.WallClockAndDelta));
    }

    [Fact]
    public void TerminalLogExporter_FormatsPlainLogAndRfc4180CsvWithEscaping()
    {
        var t0 = new DateTimeOffset(2026, 12, 13, 12, 0, 0, 0, TimeSpan.Zero);
        var lines = new[]
        {
            new TerminalLineSnapshot(1, t0, "dev-a", "Gateway", "#60A5FA", "TX ping, seq=1", true),
            new TerminalLineSnapshot(2, t0.AddMilliseconds(42), "dev-b", "Node \"B\"", "#FBBF24", "RX \"ok\", RSSI=-58", true)
        };

        var log = TerminalLogExporter.FormatAsLog(lines, TimestampDisplayMode.WallClock);
        Assert.Contains("12:00:00.000  [Gateway] TX ping, seq=1", log);
        Assert.Contains("12:00:00.042  [Node \"B\"] RX \"ok\", RSSI=-58", log);

        var csv = TerminalLogExporter.FormatAsCsv(lines);
        var csvLines = csv.Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, csvLines.Length);
        Assert.Equal("LineId,Timestamp,DeltaMs,DeviceId,Port,Text", csvLines[0]);
        Assert.Contains(",0,dev-a,Gateway,\"TX ping, seq=1\"", csvLines[1]);
        Assert.Contains(",42,dev-b,\"Node \"\"B\"\"\",\"RX \"\"ok\"\", RSSI=-58\"", csvLines[2]);
    }

    [Fact]
    public void TerminalLogExporter_ExportToFile_SelectsFormatByExtension()
    {
        var t0 = new DateTimeOffset(2026, 12, 13, 12, 0, 0, 0, TimeSpan.Zero);
        var lines = new[]
        {
            new TerminalLineSnapshot(1, t0, "dev-a", "Gateway", "#60A5FA", "Hello", true)
        };

        var logPath = Path.Combine(_tempDir, "session.log");
        var csvPath = Path.Combine(_tempDir, "session.csv");

        TerminalLogExporter.ExportToFile(logPath, lines, TimestampDisplayMode.WallClock);
        TerminalLogExporter.ExportToFile(csvPath, lines, TimestampDisplayMode.WallClock);

        Assert.Contains("[Gateway] Hello", File.ReadAllText(logPath));
        Assert.StartsWith("LineId,Timestamp,DeltaMs,DeviceId,Port,Text", File.ReadAllText(csvPath));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
