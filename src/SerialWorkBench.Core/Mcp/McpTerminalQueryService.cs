using System.Diagnostics;
using System.Text.RegularExpressions;
using SerialWorkBench.Core.Models;
using SerialWorkBench.Core.Terminal;

namespace SerialWorkBench.Core.Mcp;

public sealed record McpQueryScope(
    IReadOnlyList<string>? IncludeDevices = null,
    IReadOnlyList<string>? ExcludeDevices = null,
    bool? IncludeSystem = null,
    bool RespectUiFilters = false,
    IReadOnlyList<string>? SessionHiddenDevices = null,
    bool? SessionIncludeSystem = null);

/// <summary>
/// Pure query, search, activity-summary, and event-driven wait_for_text engine over InterleavedTerminalEngine.
/// </summary>
public static class McpTerminalQueryService
{
    public const int DefaultTailLines = 100;
    public const int MaxTailLines = 500;
    public const int DefaultSearchMaxResults = 50;
    public const int MaxSearchMaxResults = 200;
    public const int MaxContextLines = 10;
    public const int DefaultWaitTimeoutSeconds = 30;
    public const int MaxWaitTimeoutSeconds = 300;
    public const int MaxCaptureAfterLines = 20;
    public const int DefaultCaptureAfterIdleSeconds = 5;
    public const int MaxCaptureAfterIdleSeconds = 60;

    public static McpTerminalLinesResult GetTerminalLines(
        InterleavedTerminalEngine engine,
        McpWorkbenchState workbench,
        long? sinceLineId,
        int? tail,
        McpQueryScope scope)
    {
        var allLines = engine.GetAllLinesSnapshot();
        var latestLineId = engine.LatestLineId;
        var earliestLineId = allLines.Count > 0 ? allLines[0].LineId : 0;

        long? droppedBefore = null;
        if (sinceLineId.HasValue && sinceLineId.Value > 0 && earliestLineId > sinceLineId.Value + 1)
        {
            droppedBefore = earliestLineId;
        }

        var matcher = new DeviceScopeMatcher(workbench, scope);
        var filtered = new List<TerminalLineSnapshot>();

        foreach (var line in allLines)
        {
            if (sinceLineId.HasValue && line.LineId <= sinceLineId.Value)
            {
                continue;
            }

            if (!matcher.IsLineIncluded(line))
            {
                continue;
            }

            filtered.Add(line);
        }

        var maxCount = Math.Clamp(tail ?? (sinceLineId.HasValue ? MaxTailLines : DefaultTailLines), 1, MaxTailLines);
        var hasMore = false;
        List<TerminalLineSnapshot> page;

        if (sinceLineId.HasValue)
        {
            // Forward incremental read: return oldest-first up to maxCount, setting hasMore if truncated
            if (filtered.Count > maxCount)
            {
                page = filtered.GetRange(0, maxCount);
                hasMore = true;
            }
            else
            {
                page = filtered;
            }
        }
        else
        {
            // Tail read: return the latest maxCount lines
            if (filtered.Count > maxCount)
            {
                page = filtered.GetRange(filtered.Count - maxCount, maxCount);
                hasMore = true;
            }
            else
            {
                page = filtered;
            }
        }

        var returnedLatestId = hasMore && sinceLineId.HasValue && page.Count > 0
            ? page[^1].LineId
            : latestLineId;

        return new McpTerminalLinesResult(
            page.Select(ToDto).ToList(),
            returnedLatestId,
            allLines.Count,
            droppedBefore,
            hasMore);
    }

    public static McpSearchResult SearchTerminal(
        InterleavedTerminalEngine engine,
        McpWorkbenchState workbench,
        string query,
        bool isRegex,
        bool caseSensitive,
        long? sinceLineId,
        int contextLines,
        int maxResults,
        McpQueryScope scope)
    {
        var allLines = engine.GetAllLinesSnapshot();
        var latestLineId = engine.LatestLineId;
        var matcher = new DeviceScopeMatcher(workbench, scope);

        var scoped = new List<TerminalLineSnapshot>(allLines.Count);
        foreach (var line in allLines)
        {
            if (sinceLineId.HasValue && line.LineId <= sinceLineId.Value)
            {
                continue;
            }

            if (matcher.IsLineIncluded(line))
            {
                scoped.Add(line);
            }
        }

        var clampedContext = Math.Clamp(contextLines, 0, MaxContextLines);
        var clampedMax = Math.Clamp(maxResults <= 0 ? DefaultSearchMaxResults : maxResults, 1, MaxSearchMaxResults);
        var textPredicate = BuildTextPredicate(query, isRegex, caseSensitive);

        var matches = new List<McpSearchMatchDto>();
        var totalMatches = 0;

        for (var i = 0; i < scoped.Count; i++)
        {
            var line = scoped[i];
            if (!textPredicate(line))
            {
                continue;
            }

            totalMatches++;
            if (matches.Count >= clampedMax)
            {
                continue;
            }

            var before = new List<McpLineDto>(clampedContext);
            for (var b = Math.Max(0, i - clampedContext); b < i; b++)
            {
                before.Add(ToDto(scoped[b]));
            }

            var after = new List<McpLineDto>(clampedContext);
            for (var a = i + 1; a <= Math.Min(scoped.Count - 1, i + clampedContext); a++)
            {
                after.Add(ToDto(scoped[a]));
            }

            matches.Add(new McpSearchMatchDto(ToDto(line), before, after));
        }

        return new McpSearchResult(
            query,
            isRegex,
            totalMatches,
            Truncated: totalMatches > matches.Count,
            LatestLineId: latestLineId,
            Matches: matches);
    }

    public static McpActivitySummaryResult GetActivitySummary(
        InterleavedTerminalEngine engine,
        McpWorkbenchState workbench,
        long sinceLineId,
        McpQueryScope scope)
    {
        var allLines = engine.GetAllLinesSnapshot();
        var latestLineId = engine.LatestLineId;
        var earliestLineId = allLines.Count > 0 ? allLines[0].LineId : 0;
        long? droppedBefore = sinceLineId > 0 && earliestLineId > sinceLineId + 1
            ? earliestLineId
            : null;

        var matcher = new DeviceScopeMatcher(workbench, scope);
        var perDevice = new Dictionary<string, (string Label, int Count, long LastId, DateTimeOffset LastTs)>(StringComparer.OrdinalIgnoreCase);
        var totalNew = 0;

        foreach (var line in allLines)
        {
            if (line.LineId <= sinceLineId)
            {
                continue;
            }

            if (!matcher.IsLineIncluded(line))
            {
                continue;
            }

            totalNew++;
            if (perDevice.TryGetValue(line.DeviceId, out var existing))
            {
                perDevice[line.DeviceId] = (
                    line.PortLabel,
                    existing.Count + 1,
                    Math.Max(existing.LastId, line.LineId),
                    line.StartTimestamp >= existing.LastTs ? line.StartTimestamp : existing.LastTs);
            }
            else
            {
                perDevice[line.DeviceId] = (line.PortLabel, 1, line.LineId, line.StartTimestamp);
            }
        }

        var devices = perDevice
            .Select(kvp => new McpDeviceActivityDto(
                kvp.Key,
                kvp.Value.Label,
                kvp.Value.Count,
                kvp.Value.LastId,
                FormatTimestamp(kvp.Value.LastTs)))
            .OrderByDescending(d => d.LastLineId)
            .ToList();

        return new McpActivitySummaryResult(
            HasNewData: totalNew > 0,
            NewLineCount: totalNew,
            SinceLineId: sinceLineId,
            LatestLineId: latestLineId,
            TotalBufferedLines: allLines.Count,
            DroppedBeforeLineId: droppedBefore,
            PerDevice: devices);
    }

    public static async Task<McpWaitForTextResult> WaitForTextAsync(
        InterleavedTerminalEngine engine,
        McpWorkbenchState workbench,
        string pattern,
        bool isRegex,
        bool caseSensitive,
        long? sinceLineId,
        int timeoutSeconds,
        bool waitForLineComplete,
        int captureAfterLines,
        McpQueryScope scope,
        CancellationToken cancellationToken,
        int? captureAfterIdleSeconds = null,
        TimeSpan? idleTimeoutOverride = null)
    {
        var sw = Stopwatch.StartNew();
        var clampedTimeout = Math.Clamp(timeoutSeconds <= 0 ? DefaultWaitTimeoutSeconds : timeoutSeconds, 1, MaxWaitTimeoutSeconds);
        var clampedAfter = Math.Clamp(captureAfterLines, 0, MaxCaptureAfterLines);
        var clampedIdleSeconds = Math.Clamp(
            captureAfterIdleSeconds is > 0 ? captureAfterIdleSeconds.Value : DefaultCaptureAfterIdleSeconds,
            1,
            MaxCaptureAfterIdleSeconds);
        var idleWindow = idleTimeoutOverride ?? TimeSpan.FromSeconds(clampedIdleSeconds);

        // Default sinceLineId to current latest so we wait for new arrivals unless caller supplies an earlier bookmark
        var startAfterId = sinceLineId ?? engine.LatestLineId;
        var matcher = new DeviceScopeMatcher(workbench, scope);
        var textPredicate = BuildTextPredicate(pattern, isRegex, caseSensitive);

        // 1. Zero-race check against lines already in buffer > startAfterId
        var existingSnapshot = engine.GetAllLinesSnapshot();
        var existingMatchIndex = -1;
        for (var i = 0; i < existingSnapshot.Count; i++)
        {
            var candidate = existingSnapshot[i];
            if (candidate.LineId <= startAfterId)
            {
                continue;
            }

            if (waitForLineComplete && !candidate.IsComplete)
            {
                continue;
            }

            if (matcher.IsLineIncluded(candidate) && textPredicate(candidate))
            {
                existingMatchIndex = i;
                break;
            }
        }

        if (existingMatchIndex >= 0)
        {
            var matchedLine = existingSnapshot[existingMatchIndex];
            var remaining = TimeSpan.FromSeconds(clampedTimeout) - sw.Elapsed;
            var (afterLines, stopReason) = await CollectAfterLinesAsync(
                engine,
                matcher,
                matchedLine.LineId,
                clampedAfter,
                remainingTimeout: remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero,
                idleWindow,
                cancellationToken).ConfigureAwait(false);

            return new McpWaitForTextResult(
                Matched: true,
                TimedOut: false,
                Cancelled: false,
                Pattern: pattern,
                MatchedLine: ToDto(matchedLine),
                AfterLines: afterLines,
                LatestLineId: engine.LatestLineId,
                ElapsedMs: sw.ElapsedMilliseconds,
                Message: null,
                AfterCaptureStopReason: stopReason);
        }

        // 2. Event-driven 0%-CPU wait on engine.LineUpdated
        var tcs = new TaskCompletionSource<TerminalLineSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);

        void OnLineUpdated(TerminalLineSnapshot line)
        {
            if (line.LineId <= startAfterId)
            {
                return;
            }

            if (waitForLineComplete && !line.IsComplete)
            {
                return;
            }

            if (matcher.IsLineIncluded(line) && textPredicate(line))
            {
                tcs.TrySetResult(line);
            }
        }

        engine.LineUpdated += OnLineUpdated;
        try
        {
            // Double-check after subscribing so nothing arriving between step 1 and subscribe is missed
            foreach (var candidate in engine.GetAllLinesSnapshot())
            {
                if (candidate.LineId > startAfterId &&
                    (!waitForLineComplete || candidate.IsComplete) &&
                    matcher.IsLineIncluded(candidate) &&
                    textPredicate(candidate))
                {
                    tcs.TrySetResult(candidate);
                    break;
                }
            }

            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(clampedTimeout));
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);
            using var reg = linkedCts.Token.Register(() => tcs.TrySetCanceled(linkedCts.Token));

            try
            {
                var matched = await tcs.Task.ConfigureAwait(false);
                var remaining = TimeSpan.FromSeconds(clampedTimeout) - sw.Elapsed;
                var (afterLines, stopReason) = await CollectAfterLinesAsync(
                    engine,
                    matcher,
                    matched.LineId,
                    clampedAfter,
                    remainingTimeout: remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero,
                    idleWindow,
                    cancellationToken).ConfigureAwait(false);

                return new McpWaitForTextResult(
                    Matched: true,
                    TimedOut: false,
                    Cancelled: false,
                    Pattern: pattern,
                    MatchedLine: ToDto(matched),
                    AfterLines: afterLines,
                    LatestLineId: engine.LatestLineId,
                    ElapsedMs: sw.ElapsedMilliseconds,
                    Message: null,
                    AfterCaptureStopReason: stopReason);
            }
            catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                return new McpWaitForTextResult(
                    Matched: false,
                    TimedOut: true,
                    Cancelled: false,
                    Pattern: pattern,
                    MatchedLine: null,
                    AfterLines: [],
                    LatestLineId: engine.LatestLineId,
                    ElapsedMs: sw.ElapsedMilliseconds,
                    Message: $"Timed out after {clampedTimeout}s waiting for '{pattern}'.");
            }
            catch (OperationCanceledException)
            {
                return new McpWaitForTextResult(
                    Matched: false,
                    TimedOut: false,
                    Cancelled: true,
                    Pattern: pattern,
                    MatchedLine: null,
                    AfterLines: [],
                    LatestLineId: engine.LatestLineId,
                    ElapsedMs: sw.ElapsedMilliseconds,
                    Message: "Wait cancelled (client disconnected or MCP Server toggled OFF).");
            }
        }
        finally
        {
            engine.LineUpdated -= OnLineUpdated;
        }
    }

    private static async Task<(IReadOnlyList<McpLineDto> Lines, string? StopReason)> CollectAfterLinesAsync(
        InterleavedTerminalEngine engine,
        DeviceScopeMatcher matcher,
        long matchedLineId,
        int desiredCount,
        TimeSpan remainingTimeout,
        TimeSpan idleWindow,
        CancellationToken cancellationToken)
    {
        if (desiredCount <= 0)
        {
            return ([], null);
        }

        List<McpLineDto> ReadCurrentAfter()
        {
            var result = new List<McpLineDto>(desiredCount);
            foreach (var line in engine.GetAllLinesSnapshot())
            {
                if (line.LineId <= matchedLineId)
                {
                    continue;
                }

                if (!matcher.IsLineIncluded(line))
                {
                    continue;
                }

                result.Add(ToDto(line));
                if (result.Count >= desiredCount)
                {
                    break;
                }
            }

            return result;
        }

        var initial = ReadCurrentAfter();
        if (initial.Count >= desiredCount)
        {
            return (initial, "complete");
        }

        if (remainingTimeout <= TimeSpan.Zero)
        {
            return (initial, "overall_timeout");
        }

        var doneTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var seenAfterIds = new HashSet<long>(initial.Select(l => l.LineId));
        var idleGate = new object();
        var disposed = false;

        using var overallCts = new CancellationTokenSource(remainingTimeout);
        using var idleTimer = new Timer(_ => doneTcs.TrySetResult("idle_timeout"), null, idleWindow, Timeout.InfiniteTimeSpan);

        void ResetIdleTimerLocked()
        {
            if (!disposed)
            {
                idleTimer.Change(idleWindow, Timeout.InfiniteTimeSpan);
            }
        }

        void OnAfterLineUpdated(TerminalLineSnapshot line)
        {
            if (line.LineId <= matchedLineId || !matcher.IsLineIncluded(line))
            {
                return;
            }

            lock (idleGate)
            {
                // Any scoped line activity resets the quiet timer so slow serial/LoRa bursts aren't cut off mid-stream
                ResetIdleTimerLocked();

                if (line.IsComplete)
                {
                    seenAfterIds.Add(line.LineId);
                    if (seenAfterIds.Count >= desiredCount)
                    {
                        doneTcs.TrySetResult("complete");
                    }
                }
            }
        }

        engine.LineUpdated += OnAfterLineUpdated;
        try
        {
            // Close any micro-race between initial read and subscribing to LineUpdated
            lock (idleGate)
            {
                foreach (var line in engine.GetAllLinesSnapshot())
                {
                    if (line.LineId > matchedLineId && matcher.IsLineIncluded(line) && line.IsComplete)
                    {
                        seenAfterIds.Add(line.LineId);
                    }
                }

                if (seenAfterIds.Count >= desiredCount)
                {
                    doneTcs.TrySetResult("complete");
                }
            }

            using var overallReg = overallCts.Token.Register(() => doneTcs.TrySetResult("overall_timeout"));
            using var cancelReg = cancellationToken.Register(() => doneTcs.TrySetResult("cancelled"));

            var stopReason = await doneTcs.Task.ConfigureAwait(false);
            var finalLines = ReadCurrentAfter();
            if (finalLines.Count >= desiredCount)
            {
                stopReason = "complete";
            }

            return (finalLines, stopReason);
        }
        finally
        {
            engine.LineUpdated -= OnAfterLineUpdated;
            lock (idleGate)
            {
                disposed = true;
                idleTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            }
        }
    }

    public static Func<TerminalLineSnapshot, bool> BuildTextPredicate(string pattern, bool isRegex, bool caseSensitive)
    {
        if (string.IsNullOrEmpty(pattern))
        {
            throw new ArgumentException("Search/wait pattern cannot be empty.", nameof(pattern));
        }

        if (isRegex)
        {
            var options = RegexOptions.CultureInvariant | (caseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase);
            var regex = new Regex(pattern, options, TimeSpan.FromSeconds(2));
            return line =>
                regex.IsMatch(line.Text) ||
                regex.IsMatch(line.PortLabel);
        }

        var comparison = caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        return line =>
            line.Text.Contains(pattern, comparison) ||
            line.PortLabel.Contains(pattern, comparison);
    }

    public static McpLineDto ToDto(TerminalLineSnapshot snapshot) => new(
        snapshot.LineId,
        FormatTimestamp(snapshot.StartTimestamp),
        snapshot.DeviceId,
        snapshot.PortLabel,
        snapshot.Text,
        snapshot.IsComplete,
        snapshot.IsSystemNote);

    private static string FormatTimestamp(DateTimeOffset ts) => ts.ToLocalTime().ToString("HH:mm:ss.fff");

    public static bool MatchesDeviceSelector(McpDeviceInfo device, string selector)
    {
        var trimmed = selector.Trim();
        if (trimmed.Length == 0)
        {
            return false;
        }

        return device.DeviceId.Equals(trimmed, StringComparison.OrdinalIgnoreCase) ||
               device.PortName.Equals(trimmed, StringComparison.OrdinalIgnoreCase) ||
               device.Name.Equals(trimmed, StringComparison.OrdinalIgnoreCase) ||
               device.Name.Contains(trimmed, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class DeviceScopeMatcher
    {
        private readonly HashSet<string> _hiddenByDeviceFilterIds;
        private readonly HashSet<string> _uiMutedIds;
        private readonly HashSet<string>? _includeIds;
        private readonly HashSet<string> _excludeIds;
        private readonly List<string> _includeRaw;
        private readonly List<string> _excludeRaw;
        private readonly bool _includeSystem;
        private readonly bool _respectUiFilters;
        private readonly string _uiFilterQuery;

        public DeviceScopeMatcher(McpWorkbenchState workbench, McpQueryScope scope)
        {
            _hiddenByDeviceFilterIds = new HashSet<string>(
                workbench.HiddenByDeviceFilterDevices.Select(d => d.DeviceId),
                StringComparer.OrdinalIgnoreCase);

            _uiMutedIds = new HashSet<string>(
                workbench.VisibleDevices.Where(d => d.IsUiMuted).Select(d => d.DeviceId),
                StringComparer.OrdinalIgnoreCase);

            _respectUiFilters = scope.RespectUiFilters;
            _uiFilterQuery = workbench.ActiveUiFilter?.Trim() ?? string.Empty;

            if (scope.IncludeSystem.HasValue)
            {
                _includeSystem = scope.IncludeSystem.Value;
            }
            else if (scope.RespectUiFilters)
            {
                _includeSystem = workbench.ShowSystemMessagesInUi;
            }
            else if (scope.SessionIncludeSystem.HasValue)
            {
                _includeSystem = scope.SessionIncludeSystem.Value;
            }
            else
            {
                _includeSystem = true;
            }

            _includeRaw = NormalizeSelectors(scope.IncludeDevices);
            if (_includeRaw.Count > 0)
            {
                _includeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var selector in _includeRaw)
                {
                    foreach (var dev in workbench.VisibleDevices)
                    {
                        if (MatchesDeviceSelector(dev, selector))
                        {
                            _includeIds.Add(dev.DeviceId);
                        }
                    }
                }
            }

            _excludeRaw = NormalizeSelectors(scope.ExcludeDevices);
            if (scope.SessionHiddenDevices is { Count: > 0 })
            {
                _excludeRaw.AddRange(NormalizeSelectors(scope.SessionHiddenDevices));
            }

            _excludeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var selector in _excludeRaw)
            {
                foreach (var dev in workbench.VisibleDevices)
                {
                    if (MatchesDeviceSelector(dev, selector))
                    {
                        _excludeIds.Add(dev.DeviceId);
                    }
                }
            }
        }

        public bool IsLineIncluded(TerminalLineSnapshot line)
        {
            if (line.IsSystemNote)
            {
                if (!_includeSystem)
                {
                    return false;
                }

                if (_includeRaw.Count > 0)
                {
                    // If caller explicitly filtered to specific devices, exclude unrelated system notes unless "system" was requested
                    if (!_includeRaw.Any(s => s.Equals("system", StringComparison.OrdinalIgnoreCase)))
                    {
                        return false;
                    }
                }

                return MatchesUiFilterIfRequired(line);
            }

            // Strictly honor the user's Device Filter
            if (_hiddenByDeviceFilterIds.Contains(line.DeviceId))
            {
                return false;
            }

            if (_respectUiFilters && _uiMutedIds.Contains(line.DeviceId))
            {
                return false;
            }

            if (_excludeIds.Contains(line.DeviceId) || MatchesAnyRaw(line, _excludeRaw))
            {
                return false;
            }

            if (_includeRaw.Count > 0)
            {
                var matchedInclude = (_includeIds is not null && _includeIds.Contains(line.DeviceId)) ||
                                     MatchesAnyRaw(line, _includeRaw);
                if (!matchedInclude)
                {
                    return false;
                }
            }

            return MatchesUiFilterIfRequired(line);
        }

        private bool MatchesUiFilterIfRequired(TerminalLineSnapshot line)
        {
            if (!_respectUiFilters || _uiFilterQuery.Length == 0)
            {
                return true;
            }

            return line.Text.Contains(_uiFilterQuery, StringComparison.OrdinalIgnoreCase) ||
                   line.PortLabel.Contains(_uiFilterQuery, StringComparison.OrdinalIgnoreCase) ||
                   FormatTimestamp(line.StartTimestamp).Contains(_uiFilterQuery, StringComparison.OrdinalIgnoreCase);
        }

        private static bool MatchesAnyRaw(TerminalLineSnapshot line, List<string> selectors)
        {
            foreach (var selector in selectors)
            {
                if (line.DeviceId.Equals(selector, StringComparison.OrdinalIgnoreCase) ||
                    line.PortLabel.Equals(selector, StringComparison.OrdinalIgnoreCase) ||
                    line.PortLabel.Contains(selector, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private static List<string> NormalizeSelectors(IReadOnlyList<string>? input)
        {
            var list = new List<string>();
            if (input is null)
            {
                return list;
            }

            foreach (var item in input)
            {
                if (!string.IsNullOrWhiteSpace(item))
                {
                    list.Add(item.Trim());
                }
            }

            return list;
        }
    }
}
