using SerialWorkBench.Core.Terminal;

namespace SerialWorkBench.Tests;

public sealed class DailyRollingSessionLoggerTests : IDisposable
{
    private readonly string _tempDir;

    public DailyRollingSessionLoggerTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "SerialWorkBenchDailyLogTests_" + Guid.NewGuid().ToString("N"));
    }

    [Fact]
    public void Start_BackfillsExistingLinesAndStreamsNewLinesWithoutDuplicates()
    {
        var day1 = new DateTimeOffset(2026, 12, 13, 10, 15, 0, TimeSpan.Zero).ToLocalTime();
        var existing = new[]
        {
            new TerminalLineSnapshot(1, day1, "dev-a", "Gateway", "#60A5FA", "Boot ok", true),
            new TerminalLineSnapshot(2, day1.AddSeconds(1), "dev-b", "Node", "#FBBF24", "Partial...", false)
        };

        using var logger = new DailyRollingSessionLogger();
        var path = logger.Start(_tempDir, existing, day1);

        Assert.True(logger.IsLogging);
        Assert.Equal(1, logger.LinesWritten);

        // Duplicate of line 1 should be ignored
        logger.WriteLine(existing[0]);
        Assert.Equal(1, logger.LinesWritten);

        // New completed line 2 arrives
        logger.WriteLine(new TerminalLineSnapshot(2, day1.AddSeconds(1), "dev-b", "Node", "#FBBF24", "Partial...done", true));
        Assert.Equal(2, logger.LinesWritten);

        logger.Stop();

        var content = File.ReadAllText(path);
        Assert.Contains("[Gateway] Boot ok", content);
        Assert.Contains("[Node] Partial...done", content);
    }

    [Fact]
    public void WriteLine_CrossingMidnight_AutomaticallyRollsOverToNextDayFile()
    {
        // Construct timestamps directly in local time on two consecutive dates
        var beforeMidnight = new DateTimeOffset(new DateTime(2026, 12, 13, 23, 59, 59, 500, DateTimeKind.Local));
        var afterMidnight = new DateTimeOffset(new DateTime(2026, 12, 14, 0, 0, 1, 250, DateTimeKind.Local));

        using var logger = new DailyRollingSessionLogger();
        logger.Start(_tempDir, [], beforeMidnight);

        logger.WriteLine(new TerminalLineSnapshot(1, beforeMidnight, "dev-a", "Gateway", "#60A5FA", "Late night TX", true));
        logger.WriteLine(new TerminalLineSnapshot(2, afterMidnight, "dev-a", "Gateway", "#60A5FA", "Next day RX", true));
        logger.Stop();

        var fileDay1 = DailyRollingSessionLogger.BuildFilePathForDate(_tempDir, new DateOnly(2026, 12, 13));
        var fileDay2 = DailyRollingSessionLogger.BuildFilePathForDate(_tempDir, new DateOnly(2026, 12, 14));

        Assert.True(File.Exists(fileDay1));
        Assert.True(File.Exists(fileDay2));
        Assert.Contains("Late night TX", File.ReadAllText(fileDay1));
        Assert.DoesNotContain("Next day RX", File.ReadAllText(fileDay1));
        Assert.Contains("Next day RX", File.ReadAllText(fileDay2));
    }

    [Fact]
    public void StopAndRestartSameDay_AppendsWithoutOverwritingEarlierLog()
    {
        var t = new DateTimeOffset(new DateTime(2026, 12, 13, 14, 0, 0, DateTimeKind.Local));

        using var logger = new DailyRollingSessionLogger();
        var path = logger.Start(_tempDir, [new TerminalLineSnapshot(1, t, "dev-a", "Gateway", "#60A5FA", "First session", true)], t);
        logger.Stop();

        logger.Start(_tempDir, [new TerminalLineSnapshot(2, t.AddMinutes(5), "dev-a", "Gateway", "#60A5FA", "Second session", true)], t.AddMinutes(5));
        logger.Stop();

        var content = File.ReadAllText(path);
        Assert.Contains("First session", content);
        Assert.Contains("Second session", content);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
