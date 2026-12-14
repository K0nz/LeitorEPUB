using LeitorEPUB.Helpers;

namespace LeitorEPUB.Tests;

public class PreferenceHelperTests
{
    [Theory]
    [InlineData("pt", "pt")]
    [InlineData("EN", "en")]
    [InlineData(" jp ", "jp")]
    [InlineData("xx", "pt")]
    [InlineData("", "pt")]
    [InlineData(null, "pt")]
    public void NormalizeLanguageFallsBackToPortuguese(string? value, string expected)
    {
        Assert.Equal(expected, PreferenceHelper.NormalizeLanguage(value));
    }

    [Theory]
    [InlineData("light", "light")]
    [InlineData("DARK", "dark")]
    [InlineData(" system ", "system")]
    [InlineData("neon", "system")]
    [InlineData("", "system")]
    [InlineData(null, "system")]
    public void NormalizeThemeFallsBackToSystem(string? value, string expected)
    {
        Assert.Equal(expected, PreferenceHelper.NormalizeTheme(value));
    }

    [Theory]
    [InlineData(null, 0)]
    [InlineData("", 0)]
    [InlineData("abc", 0)]
    [InlineData(-400, 0)]
    [InlineData(1, 0)]
    [InlineData(399, 400)]
    [InlineData(400, 400)]
    [InlineData("800", 800)]
    [InlineData(1050, 800)]
    [InlineData(1400, 1500)]
    [InlineData(1500.0, 1500)]
    public void NormalizeParagraphPauseUsesTheNearestAllowedValue(
        object? value, int expected)
    {
        Assert.Equal(expected, PreferenceHelper.NormalizeParagraphPause(value));
    }
}
