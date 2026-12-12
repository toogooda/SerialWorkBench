using System.Text.RegularExpressions;

namespace SerialWorkBench.Core.Models;

public sealed record NamedPortColor(string Name, string Hex);

/// <summary>
/// Curated palette of high-contrast colors tuned for full-line legibility on dark terminal backgrounds (#121212).
/// Every preset provides >= 7:1 contrast against #121212.
/// </summary>
public static partial class PortColorPalette
{
    /// <summary>
    /// Reserved neutral grey color used exclusively for [System] terminal notices
    /// (connect, disconnect, pause, resume, unplug, reconnect, and errors).
    /// </summary>
    public const string SystemMessageColorHex = "#949BA8";

    public static readonly IReadOnlyList<NamedPortColor> Presets =
    [
        new("Sky Blue", "#60A5FA"),
        new("Amber", "#FBBF24"),
        new("Emerald", "#34D399"),
        new("Coral", "#FB7185"),
        new("Lavender", "#C084FC"),
        new("Cyan", "#22D3EE"),
        new("Lime", "#A3E635"),
        new("Orange", "#FB923C"),
        new("Pink", "#F472B6"),
        new("Teal", "#2DD4BF"),
        new("Lemon", "#FDE047"),
        new("Soft Rose", "#FDA4AF")
    ];

    public static string DefaultColorHex => Presets[0].Hex;

    /// <summary>
    /// Picks the first preset color not already in use, cycling deterministically when all presets are taken.
    /// </summary>
    public static string PickNextColor(IEnumerable<string> usedHexColors)
    {
        var usedSet = new HashSet<string>(
            usedHexColors
                .Select(NormalizeHexColor)
                .Where(c => c is not null)!,
            StringComparer.OrdinalIgnoreCase);

        foreach (var preset in Presets)
        {
            if (!usedSet.Contains(preset.Hex))
            {
                return preset.Hex;
            }
        }

        return Presets[usedSet.Count % Presets.Count].Hex;
    }

    /// <summary>
    /// Validates and normalizes a #RRGGBB hex string (accepting optional leading '#'). Returns null if invalid.
    /// </summary>
    public static string? NormalizeHexColor(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return null;
        }

        var trimmed = input.Trim();
        if (!trimmed.StartsWith('#'))
        {
            trimmed = "#" + trimmed;
        }

        return HexColorRegex().IsMatch(trimmed) ? trimmed.ToUpperInvariant() : null;
    }

    [GeneratedRegex("^#[0-9A-Fa-f]{6}$")]
    private static partial Regex HexColorRegex();
}
