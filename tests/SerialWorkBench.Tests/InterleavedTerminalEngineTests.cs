using System.Text;
using SerialWorkBench.Core.Models;
using SerialWorkBench.Core.Terminal;

namespace SerialWorkBench.Tests;

public sealed class InterleavedTerminalEngineTests
{
    private static readonly PortStreamMetadata PortA = new("dev-a", "Gateway", "#60A5FA");
    private static readonly PortStreamMetadata PortB = new("dev-b", "Node", "#FBBF24");

    [Fact]
    public void ConcurrentInterleavedPorts_KeepLineStartOrderAndStartNewLineAtBottomAfterNewline()
    {
        var engine = new InterleavedTerminalEngine();
        var t0 = new DateTimeOffset(2026, 12, 13, 10, 0, 1, 10, TimeSpan.Zero);

        // 1. Port A starts a line
        engine.IngestText("TX ", t0, PortA);
        var d1 = engine.DrainDelta();
        Assert.Single(d1.AddedLines);
        Assert.Equal("TX ", d1.AddedLines[0].Text);
        Assert.False(d1.AddedLines[0].IsComplete);

        // 2. Port B starts a line while Port A is still open
        engine.IngestText("RX ", t0.AddMilliseconds(5), PortB);
        var d2 = engine.DrainDelta();
        Assert.Single(d2.AddedLines);
        Assert.Equal("dev-b", d2.AddedLines[0].DeviceId);

        // 3. Port A finishes its line in-place with \r\n
        engine.IngestText("ping\r\n", t0.AddMilliseconds(10), PortA);
        var d3 = engine.DrainDelta();
        Assert.Empty(d3.AddedLines);
        Assert.Single(d3.UpdatedLines);
        Assert.Equal("TX ping", d3.UpdatedLines[0].Text);
        Assert.True(d3.UpdatedLines[0].IsComplete);

        // 4. Port B continues appending to its own line in-place
        engine.IngestText("ok", t0.AddMilliseconds(15), PortB);
        var d4 = engine.DrainDelta();
        Assert.Empty(d4.AddedLines);
        Assert.Single(d4.UpdatedLines);
        Assert.Equal("RX ok", d4.UpdatedLines[0].Text);
        Assert.False(d4.UpdatedLines[0].IsComplete);

        // 5. Port A sends new chars -> opens a NEW timestamped line at the bottom!
        engine.IngestText("ACK", t0.AddMilliseconds(20), PortA);
        var d5 = engine.DrainDelta();
        Assert.Single(d5.AddedLines);
        Assert.Equal("ACK", d5.AddedLines[0].Text);
        Assert.Equal(t0.AddMilliseconds(20), d5.AddedLines[0].StartTimestamp);

        // Verify final ordering and timestamps
        var all = engine.GetAllLinesSnapshot();
        Assert.Equal(3, all.Count);
        Assert.Equal(("Gateway", "TX ping", true, t0), (all[0].PortLabel, all[0].Text, all[0].IsComplete, all[0].StartTimestamp));
        Assert.Equal(("Node", "RX ok", false, t0.AddMilliseconds(5)), (all[1].PortLabel, all[1].Text, all[1].IsComplete, all[1].StartTimestamp));
        Assert.Equal(("Gateway", "ACK", false, t0.AddMilliseconds(20)), (all[2].PortLabel, all[2].Text, all[2].IsComplete, all[2].StartTimestamp));
    }

    [Fact]
    public void CrLfSplitAcrossChunks_DoesNotProducePhantomEmptyLines()
    {
        var engine = new InterleavedTerminalEngine();
        var t = DateTimeOffset.UtcNow;

        engine.IngestText("First\r", t, PortA);
        engine.IngestText("\nSecond\r\nThird\n", t.AddMilliseconds(5), PortA);

        var lines = engine.GetAllLinesSnapshot();
        Assert.Equal(3, lines.Count);
        Assert.Equal("First", lines[0].Text);
        Assert.Equal("Second", lines[1].Text);
        Assert.Equal("Third", lines[2].Text);
        Assert.All(lines, l => Assert.True(l.IsComplete));
    }

    [Fact]
    public void LineEndingModes_RespectLfOnlyAndCrOnly()
    {
        var engine = new InterleavedTerminalEngine();
        var t = DateTimeOffset.UtcNow;

        var lfMeta = PortA with { LineEndingMode = SerialLineEndingMode.LfOnly };
        engine.IngestText("A\rB\nC", t, lfMeta);

        var crMeta = PortB with { LineEndingMode = SerialLineEndingMode.CrOnly };
        engine.IngestText("X\nY\rZ", t.AddMilliseconds(1), crMeta);

        var lines = engine.GetAllLinesSnapshot();
        Assert.Equal(4, lines.Count);
        Assert.Equal("AB", lines[0].Text);
        Assert.True(lines[0].IsComplete);
        Assert.Equal("C", lines[1].Text);
        Assert.False(lines[1].IsComplete);
        Assert.Equal("XY", lines[2].Text);
        Assert.True(lines[2].IsComplete);
        Assert.Equal("Z", lines[3].Text);
        Assert.False(lines[3].IsComplete);
    }

    [Fact]
    public void RunawayLineGuard_Default512Chars_AutoClosesAndStartsNewLineAtBottom()
    {
        var engine = new InterleavedTerminalEngine();
        Assert.Equal(512, engine.MaxLineLength);

        var t0 = DateTimeOffset.UtcNow;
        var payload = new string('X', 520);
        engine.IngestText(payload, t0, PortA);

        var lines = engine.GetAllLinesSnapshot();
        Assert.Equal(2, lines.Count);
        Assert.Equal(512, lines[0].Text.Length);
        Assert.True(lines[0].IsComplete);
        Assert.True(lines[0].WasGuardWrapped);

        Assert.Equal(8, lines[1].Text.Length);
        Assert.False(lines[1].IsComplete);
        Assert.False(lines[1].WasGuardWrapped);
    }

    [Fact]
    public void SplitMultiByteUtf8AcrossChunks_DecodesCleanlyWithoutCorruption()
    {
        var engine = new InterleavedTerminalEngine();
        var t = DateTimeOffset.UtcNow;

        // "23.5°C" -> degree sign '°' is 2 UTF-8 bytes: 0xC2 0xB0
        var fullBytes = Encoding.UTF8.GetBytes("23.5°C\n");
        var degreeStart = Array.IndexOf(fullBytes, (byte)0xC2);
        Assert.True(degreeStart > 0);

        engine.IngestBytes(fullBytes.AsSpan(0, degreeStart + 1), t, PortA);
        engine.IngestBytes(fullBytes.AsSpan(degreeStart + 1), t.AddMilliseconds(1), PortA);

        var lines = engine.GetAllLinesSnapshot();
        Assert.Single(lines);
        Assert.Equal("23.5°C", lines[0].Text);
    }

    [Fact]
    public void AnsiEscapeSequencesAndNullBytes_AreStrippedCleanly()
    {
        var engine = new InterleavedTerminalEngine();
        var t = DateTimeOffset.UtcNow;

        engine.IngestText("\0\x1B[0;32mI (120) wifi:\x1B[0m connected\r\n", t, PortA);

        var lines = engine.GetAllLinesSnapshot();
        Assert.Single(lines);
        Assert.Equal("I (120) wifi: connected", lines[0].Text);
    }

    [Fact]
    public void ScrollbackLimit_TrimsOldestLinesAndReportsTrimmedCountInDelta()
    {
        var engine = new InterleavedTerminalEngine(maxLineLength: 512, maxScrollbackLines: 100);
        var t = DateTimeOffset.UtcNow;

        for (var i = 0; i < 100; i++)
        {
            engine.IngestText($"line-{i}\n", t.AddMilliseconds(i), PortA);
        }

        var firstDelta = engine.DrainDelta();
        Assert.Equal(100, firstDelta.AddedLines.Count);
        Assert.Equal(0, firstDelta.TrimmedFromTopCount);

        for (var i = 100; i < 115; i++)
        {
            engine.IngestText($"line-{i}\n", t.AddMilliseconds(i), PortA);
        }

        var secondDelta = engine.DrainDelta();
        Assert.Equal(15, secondDelta.TrimmedFromTopCount);
        Assert.Equal(15, secondDelta.AddedLines.Count);
        Assert.Equal(100, engine.LineCount);
        Assert.Equal("line-15", engine.GetAllLinesSnapshot()[0].Text);
    }
}
