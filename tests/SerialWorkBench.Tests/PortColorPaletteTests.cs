using SerialWorkBench.Core.Models;

namespace SerialWorkBench.Tests;

public sealed class PortColorPaletteTests
{
    [Fact]
    public void Presets_AllHaveHighWcagContrastAgainstDarkTerminalBackground()
    {
        // Terminal background is #0E1014 -> relative luminance ~0.0044
        const double bgLum = 0.0044;

        foreach (var preset in PortColorPalette.Presets)
        {
            var normalized = PortColorPalette.NormalizeHexColor(preset.Hex);
            Assert.NotNull(normalized);

            var r = Convert.ToInt32(normalized[1..3], 16);
            var g = Convert.ToInt32(normalized[3..5], 16);
            var b = Convert.ToInt32(normalized[5..7], 16);

            var lum = RelativeLuminance(r, g, b);
            var contrast = (lum + 0.05) / (bgLum + 0.05);

            Assert.True(contrast >= 7.0, $"Preset {preset.Name} ({preset.Hex}) has contrast {contrast:F2}, expected >= 7.0");
            Assert.NotEqual(PortColorPalette.SystemMessageColorHex, normalized, StringComparer.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void PickNextColor_SkipsAlreadyUsedColors()
    {
        var first = PortColorPalette.PickNextColor([]);
        var second = PortColorPalette.PickNextColor([first]);
        var third = PortColorPalette.PickNextColor([first, second]);

        Assert.NotEqual(first, second);
        Assert.NotEqual(second, third);
        Assert.NotEqual(first, third);
    }

    [Theory]
    [InlineData("#60a5fa", "#60A5FA")]
    [InlineData("34d399", "#34D399")]
    [InlineData("  #FBBF24  ", "#FBBF24")]
    public void NormalizeHexColor_ValidInput_ReturnsUppercaseWithHash(string input, string expected)
    {
        Assert.Equal(expected, PortColorPalette.NormalizeHexColor(input));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("#123")]
    [InlineData("#ZZZZZZ")]
    [InlineData("not-a-color")]
    public void NormalizeHexColor_InvalidInput_ReturnsNull(string input)
    {
        Assert.Null(PortColorPalette.NormalizeHexColor(input));
    }

    private static double RelativeLuminance(int r, int g, int b)
    {
        static double Channel(int c)
        {
            var s = c / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Channel(r) + 0.7152 * Channel(g) + 0.0722 * Channel(b);
    }
}
