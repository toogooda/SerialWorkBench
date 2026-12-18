using SerialWorkBench.Core.Mcp;
using SerialWorkBench.Core.Models;
using SerialWorkBench.Core.Terminal;
using Xunit;

namespace SerialWorkBench.Tests;

public sealed class McpTerminalQueryAndWaitTests
{
    private static readonly PortStreamMetadata Dev1 = new("dev-com16", "Prod Gateway (COM16)", "#34D399");
    private static readonly PortStreamMetadata Dev2 = new("dev-com17", "Test Gateway (COM17)", "#FB923C");
    private static readonly PortStreamMetadata HiddenDev = new("dev-com5", "Nordic PPK2 (COM5)", "#949BA8");

    private static McpWorkbenchState CreateSampleWorkbench(
        bool dev2UiMuted = false,
        string activeUiFilter = "",
        bool showSystemInUi = true) => new(
            VisibleDevices:
            [
                new McpDeviceInfo("dev-com16", "Prod Gateway (COM16)", "COM16", "WCH CH340", 115200, "8N1", "LIVE", "Locked", true, true, true, false, false, "#34D399"),
                new McpDeviceInfo("dev-com17", "Test Gateway (COM17)", "COM17", "WCH CH340", 115200, "8N1", "LIVE", "Locked", true, true, true, dev2UiMuted, false, "#FB923C")
            ],
            HiddenByDeviceFilterDevices:
            [
                new McpDeviceInfo("dev-com5", "Nordic PPK2 (COM5)", "COM5", "Nordic", 115200, "8N1", "HIDDEN", "N/A", true, false, false, false, true, "#949BA8")
            ],
            IsAllPaused: false,
            ActiveUiFilter: activeUiFilter,
            ShowSystemMessagesInUi: showSystemInUi,
            MaxScrollbackLines: 5000);

    [Fact]
    public void GetTerminalLines_IncrementalSinceLineId_ReturnsOnlyNewLinesAndRespectsDeviceFilter()
    {
        var engine = new InterleavedTerminalEngine();
        var now = DateTimeOffset.UtcNow;
        engine.IngestText("Boot line 1\r\n", now, Dev1);
        engine.IngestText("Hidden PPK2 noise\r\n", now.AddMilliseconds(5), HiddenDev);
        var bookmark = engine.LatestLineId;

        engine.IngestText("RSSI: -103\r\n", now.AddMilliseconds(10), Dev2);
        engine.IngestText("Memory OK\r\n", now.AddMilliseconds(20), Dev1);

        var result = McpTerminalQueryService.GetTerminalLines(
            engine,
            CreateSampleWorkbench(),
            sinceLineId: bookmark,
            tail: null,
            new McpQueryScope());

        Assert.Equal(2, result.Lines.Count);
        Assert.Equal("RSSI: -103", result.Lines[0].Text);
        Assert.Equal("Memory OK", result.Lines[1].Text);
        Assert.Equal(engine.LatestLineId, result.LatestLineId);
        Assert.Null(result.DroppedBeforeLineId);
    }

    [Fact]
    public void GetTerminalLines_RespectUiFilters_HonorsMutedDevicesAndUiFilterText()
    {
        var engine = new InterleavedTerminalEngine();
        var now = DateTimeOffset.UtcNow;
        engine.IngestText("Check Sum Valid\r\n", now, Dev1);
        engine.IngestText("Check Sum Valid\r\n", now.AddMilliseconds(5), Dev2);
        engine.IngestText("Unrelated line\r\n", now.AddMilliseconds(10), Dev1);

        var wb = CreateSampleWorkbench(dev2UiMuted: true, activeUiFilter: "check sum");
        var result = McpTerminalQueryService.GetTerminalLines(
            engine,
            wb,
            sinceLineId: null,
            tail: 50,
            new McpQueryScope(RespectUiFilters: true));

        Assert.Single(result.Lines);
        Assert.Equal("dev-com16", result.Lines[0].DeviceId);
        Assert.Equal("Check Sum Valid", result.Lines[0].Text);
    }

    [Fact]
    public void GetTerminalLines_SessionFilter_ExcludesHiddenDeviceWithoutUiMute()
    {
        var engine = new InterleavedTerminalEngine();
        var now = DateTimeOffset.UtcNow;
        engine.IngestText("From Prod\r\n", now, Dev1);
        engine.IngestText("From Test\r\n", now.AddMilliseconds(5), Dev2);

        var result = McpTerminalQueryService.GetTerminalLines(
            engine,
            CreateSampleWorkbench(),
            sinceLineId: null,
            tail: 50,
            new McpQueryScope(SessionHiddenDevices: ["COM17"]));

        Assert.Single(result.Lines);
        Assert.Equal("From Prod", result.Lines[0].Text);
    }

    [Fact]
    public void SearchTerminal_RegexWithContextLines_ReturnsBeforeAndAfterLines()
    {
        var engine = new InterleavedTerminalEngine();
        var now = DateTimeOffset.UtcNow;
        engine.IngestText("Line A\r\nLine B\r\nCRC ERROR #42\r\nLine D\r\nLine E\r\n", now, Dev1);

        var result = McpTerminalQueryService.SearchTerminal(
            engine,
            CreateSampleWorkbench(),
            query: @"ERROR\s+#\d+",
            isRegex: true,
            caseSensitive: false,
            sinceLineId: null,
            contextLines: 1,
            maxResults: 10,
            new McpQueryScope());

        Assert.Equal(1, result.TotalMatchCount);
        Assert.False(result.Truncated);
        Assert.Single(result.Matches);
        Assert.Equal("CRC ERROR #42", result.Matches[0].MatchedLine.Text);
        Assert.Single(result.Matches[0].BeforeLines);
        Assert.Equal("Line B", result.Matches[0].BeforeLines[0].Text);
        Assert.Single(result.Matches[0].AfterLines);
        Assert.Equal("Line D", result.Matches[0].AfterLines[0].Text);
    }

    [Fact]
    public void GetActivitySummary_CountsNewLinesPerDevice()
    {
        var engine = new InterleavedTerminalEngine();
        var now = DateTimeOffset.UtcNow;
        engine.IngestText("Old\r\n", now, Dev1);
        var since = engine.LatestLineId;

        engine.IngestText("New 1\r\nNew 2\r\n", now.AddMilliseconds(10), Dev1);
        engine.IngestText("New 3\r\n", now.AddMilliseconds(15), Dev2);

        var summary = McpTerminalQueryService.GetActivitySummary(engine, CreateSampleWorkbench(), since, new McpQueryScope());

        Assert.True(summary.HasNewData);
        Assert.Equal(3, summary.NewLineCount);
        Assert.Equal(2, summary.PerDevice.Count);
    }

    [Fact]
    public async Task WaitForTextAsync_WakesImmediatelyMidLineWithoutNewline()
    {
        var engine = new InterleavedTerminalEngine();
        var wb = CreateSampleWorkbench();
        var waitTask = McpTerminalQueryService.WaitForTextAsync(
            engine,
            wb,
            pattern: "Reboot",
            isRegex: false,
            caseSensitive: false,
            sinceLineId: null,
            timeoutSeconds: 5,
            waitForLineComplete: false,
            captureAfterLines: 0,
            new McpQueryScope(IncludeSystem: false),
            CancellationToken.None);

        await Task.Delay(40);
        // Send without CR/LF to verify immediate mid-line wake-up
        engine.IngestText("Board starting Reboot...", DateTimeOffset.UtcNow, Dev2);

        var result = await waitTask;
        Assert.True(result.Matched);
        Assert.False(result.TimedOut);
        Assert.False(result.Cancelled);
        Assert.NotNull(result.MatchedLine);
        Assert.Contains("Reboot", result.MatchedLine!.Text);
        Assert.False(result.MatchedLine.IsComplete);
    }

    [Fact]
    public async Task WaitForTextAsync_WaitForLineComplete_WaitsUntilNewline()
    {
        var engine = new InterleavedTerminalEngine();
        var wb = CreateSampleWorkbench();
        var waitTask = McpTerminalQueryService.WaitForTextAsync(
            engine,
            wb,
            pattern: "Reboot",
            isRegex: false,
            caseSensitive: false,
            sinceLineId: null,
            timeoutSeconds: 5,
            waitForLineComplete: true,
            captureAfterLines: 0,
            new McpQueryScope(IncludeSystem: false),
            CancellationToken.None);

        await Task.Delay(40);
        engine.IngestText("Reboot in progress", DateTimeOffset.UtcNow, Dev2);
        await Task.Delay(50);
        Assert.False(waitTask.IsCompleted);

        engine.IngestText(" OK\r\n", DateTimeOffset.UtcNow, Dev2);
        var result = await waitTask;
        Assert.True(result.Matched);
        Assert.True(result.MatchedLine!.IsComplete);
        Assert.Equal("Reboot in progress OK", result.MatchedLine.Text);
    }

    [Fact]
    public async Task WaitForTextAsync_ZeroRaceWithSinceLineId_AndCapturesAfterLines()
    {
        var engine = new InterleavedTerminalEngine();
        var wb = CreateSampleWorkbench();
        engine.IngestText("Before flash\r\n", DateTimeOffset.UtcNow, Dev1);
        var beforeFlashId = engine.LatestLineId;

        // Arrives BEFORE wait_for_text is even called
        engine.IngestText("System Reboot\r\nSX126x installed\r\nGoing to loop\r\n", DateTimeOffset.UtcNow, Dev1);

        var result = await McpTerminalQueryService.WaitForTextAsync(
            engine,
            wb,
            pattern: "Reboot",
            isRegex: false,
            caseSensitive: false,
            sinceLineId: beforeFlashId,
            timeoutSeconds: 5,
            waitForLineComplete: false,
            captureAfterLines: 2,
            new McpQueryScope(IncludeSystem: false),
            CancellationToken.None);

        Assert.True(result.Matched);
        Assert.Equal("System Reboot", result.MatchedLine!.Text);
        Assert.Equal(2, result.AfterLines.Count);
        Assert.Equal("SX126x installed", result.AfterLines[0].Text);
        Assert.Equal("Going to loop", result.AfterLines[1].Text);
        Assert.Equal("complete", result.AfterCaptureStopReason);
    }

    [Fact]
    public async Task WaitForTextAsync_CaptureAfterLines_SlidingIdleWindowIgnoresOtherDevicesAndReportsComplete()
    {
        var engine = new InterleavedTerminalEngine();
        var wb = CreateSampleWorkbench();

        var waitTask = McpTerminalQueryService.WaitForTextAsync(
            engine,
            wb,
            pattern: "Sync Start",
            isRegex: false,
            caseSensitive: false,
            sinceLineId: null,
            timeoutSeconds: 10,
            waitForLineComplete: true,
            captureAfterLines: 4,
            new McpQueryScope(IncludeDevices: ["COM17"], IncludeSystem: false),
            CancellationToken.None,
            idleTimeoutOverride: TimeSpan.FromMilliseconds(220));

        await Task.Delay(30);
        engine.IngestText("Sync Start\r\n", DateTimeOffset.UtcNow, Dev2);

        // Trickle 4 COM17 lines spaced 110ms apart (440ms total > 220ms idle window), interleaved with noisy COM16 lines
        for (var i = 1; i <= 4; i++)
        {
            await Task.Delay(110);
            engine.IngestText($"Noise from COM16 #{i}\r\nNoise B #{i}\r\n", DateTimeOffset.UtcNow, Dev1);
            engine.IngestText($"COM17 sync line {i}\r\n", DateTimeOffset.UtcNow, Dev2);
        }

        var result = await waitTask;
        Assert.True(result.Matched);
        Assert.Equal("complete", result.AfterCaptureStopReason);
        Assert.Equal(4, result.AfterLines.Count);
        Assert.All(result.AfterLines, l => Assert.Equal("dev-com17", l.DeviceId));
        Assert.Equal("COM17 sync line 4", result.AfterLines[3].Text);
    }

    [Fact]
    public async Task WaitForTextAsync_CaptureAfterLines_StopsWithIdleTimeoutWhenDeviceGoesQuiet()
    {
        var engine = new InterleavedTerminalEngine();
        var wb = CreateSampleWorkbench();

        var waitTask = McpTerminalQueryService.WaitForTextAsync(
            engine,
            wb,
            pattern: "Boot",
            isRegex: false,
            caseSensitive: false,
            sinceLineId: null,
            timeoutSeconds: 10,
            waitForLineComplete: true,
            captureAfterLines: 10,
            new McpQueryScope(IncludeDevices: ["COM17"], IncludeSystem: false),
            CancellationToken.None,
            idleTimeoutOverride: TimeSpan.FromMilliseconds(150));

        await Task.Delay(30);
        engine.IngestText("Boot\r\nReady 1\r\nReady 2\r\n", DateTimeOffset.UtcNow, Dev2);
        // Other device keeps talking, which must NOT keep COM17's idle timer alive
        await Task.Delay(90);
        engine.IngestText("COM16 noise\r\n", DateTimeOffset.UtcNow, Dev1);

        var result = await waitTask;
        Assert.True(result.Matched);
        Assert.Equal("idle_timeout", result.AfterCaptureStopReason);
        Assert.Equal(2, result.AfterLines.Count);
        Assert.Equal("Ready 2", result.AfterLines[1].Text);
    }

    [Fact]
    public async Task WaitForTextAsync_CancelledToken_ReturnsCancelledCleanly()
    {
        var engine = new InterleavedTerminalEngine();
        using var cts = new CancellationTokenSource(80);

        var result = await McpTerminalQueryService.WaitForTextAsync(
            engine,
            CreateSampleWorkbench(),
            pattern: "NeverArrives",
            isRegex: false,
            caseSensitive: false,
            sinceLineId: null,
            timeoutSeconds: 10,
            waitForLineComplete: false,
            captureAfterLines: 0,
            new McpQueryScope(IncludeSystem: false),
            cts.Token);

        Assert.False(result.Matched);
        Assert.False(result.TimedOut);
        Assert.True(result.Cancelled);
    }
}
