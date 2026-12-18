using SerialWorkBench.Core.Terminal;
using Xunit;

namespace SerialWorkBench.Tests;

public sealed class TextHighlightSplitterTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Split_EmptyOrNullSource_ReturnsEmpty(string? source)
    {
        var segments = TextHighlightSplitter.Split(source, "abc");
        Assert.Empty(segments);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Split_EmptyOrWhitespaceQuery_ReturnsSingleUnmatchedSegment(string? query)
    {
        var segments = TextHighlightSplitter.Split("RSSI: -103 SNR:-7", query);
        Assert.Single(segments);
        Assert.Equal("RSSI: -103 SNR:-7", segments[0].Text);
        Assert.False(segments[0].IsMatch);
    }

    [Fact]
    public void Split_NoMatch_ReturnsSingleUnmatchedSegment()
    {
        var segments = TextHighlightSplitter.Split("Memory check OK", "CRC");
        Assert.Single(segments);
        Assert.Equal("Memory check OK", segments[0].Text);
        Assert.False(segments[0].IsMatch);
    }

    [Fact]
    public void Split_CaseInsensitiveMatch_PreservesOriginalCasing()
    {
        var segments = TextHighlightSplitter.Split("RSSI: -103 SNR:-7 - Check Sum Valid", "check sum");

        Assert.Equal(3, segments.Count);
        Assert.Equal(new TextHighlightSegment("RSSI: -103 SNR:-7 - ", false), segments[0]);
        Assert.Equal(new TextHighlightSegment("Check Sum", true), segments[1]);
        Assert.Equal(new TextHighlightSegment(" Valid", false), segments[2]);
    }

    [Fact]
    public void Split_MultipleMatchesIncludingBoundaries_SplitsAllCleanly()
    {
        var segments = TextHighlightSplitter.Split("COM16 -> COM17 -> COM16", "com");

        Assert.Equal(6, segments.Count);
        Assert.Equal(new TextHighlightSegment("COM", true), segments[0]);
        Assert.Equal(new TextHighlightSegment("16 -> ", false), segments[1]);
        Assert.Equal(new TextHighlightSegment("COM", true), segments[2]);
        Assert.Equal(new TextHighlightSegment("17 -> ", false), segments[3]);
        Assert.Equal(new TextHighlightSegment("COM", true), segments[4]);
        Assert.Equal(new TextHighlightSegment("16", false), segments[5]);
    }

    [Fact]
    public void Split_AdjacentMatches_DoesNotOverlap()
    {
        var segments = TextHighlightSplitter.Split("aaaa", "aa");

        Assert.Equal(2, segments.Count);
        Assert.Equal(new TextHighlightSegment("aa", true), segments[0]);
        Assert.Equal(new TextHighlightSegment("aa", true), segments[1]);
    }

    [Fact]
    public void Split_QueryWithSurroundingSpaces_TrimsQuery()
    {
        var segments = TextHighlightSplitter.Split("[Prod Gateway (COM16)]", "  gateway  ");

        Assert.Equal(3, segments.Count);
        Assert.Equal(new TextHighlightSegment("[Prod ", false), segments[0]);
        Assert.Equal(new TextHighlightSegment("Gateway", true), segments[1]);
        Assert.Equal(new TextHighlightSegment(" (COM16)]", false), segments[2]);
    }

    [Fact]
    public void Split_WholeStringMatch_ReturnsSingleMatchedSegment()
    {
        var segments = TextHighlightSplitter.Split("Start", "START");

        Assert.Single(segments);
        Assert.Equal(new TextHighlightSegment("Start", true), segments[0]);
    }
}
