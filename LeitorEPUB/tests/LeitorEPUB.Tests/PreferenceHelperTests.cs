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
}
