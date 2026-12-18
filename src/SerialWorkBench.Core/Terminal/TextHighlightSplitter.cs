namespace SerialWorkBench.Core.Terminal;

public readonly record struct TextHighlightSegment(string Text, bool IsMatch);

/// <summary>
/// Splits a line segment into matching and non-matching runs for case-insensitive filter highlighting.
/// </summary>
public static class TextHighlightSplitter
{
    public static IReadOnlyList<TextHighlightSegment> Split(string? source, string? query)
    {
        if (string.IsNullOrEmpty(source))
        {
            return [];
        }

        var trimmed = query?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return [new TextHighlightSegment(source, false)];
        }

        var firstMatch = source.IndexOf(trimmed, StringComparison.OrdinalIgnoreCase);
        if (firstMatch < 0)
        {
            return [new TextHighlightSegment(source, false)];
        }

        var segments = new List<TextHighlightSegment>();
        var cursor = 0;

        while (firstMatch >= 0)
        {
            if (firstMatch > cursor)
            {
                segments.Add(new TextHighlightSegment(source.Substring(cursor, firstMatch - cursor), false));
            }

            segments.Add(new TextHighlightSegment(source.Substring(firstMatch, trimmed.Length), true));
            cursor = firstMatch + trimmed.Length;

            if (cursor >= source.Length)
            {
                break;
            }

            firstMatch = source.IndexOf(trimmed, cursor, StringComparison.OrdinalIgnoreCase);
        }

        if (cursor < source.Length)
        {
            segments.Add(new TextHighlightSegment(source.Substring(cursor), false));
        }

        return segments;
    }
}
