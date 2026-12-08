using LeitorEPUB.Helpers;

namespace LeitorEPUB.Tests;

public class TextDirectionHelperTests
{
    [Theory]
    [InlineData("ar", true)]
    [InlineData("AR", true)]
    [InlineData("ar-SA", true)]
    [InlineData("ar_EG", true)]
    [InlineData("he", true)]
    [InlineData("fa-IR", true)]
    [InlineData("ur", true)]
    [InlineData("ckb", true)]
    [InlineData("ku", false)]
    [InlineData("pt", false)]
    [InlineData("en-US", false)]
    [InlineData("jp", false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData(null, false)]
    public void DetectsRightToLeftLanguages(string? language, bool expected)
    {
        Assert.Equal(expected, TextDirectionHelper.IsRightToLeft(language));
    }

    [Theory]
    [InlineData("ar", "pt", true)]   // voz árabe manda, mesmo com livro em português
    [InlineData("pt", "ar", false)]  // voz portuguesa manda, mesmo com livro em árabe
    [InlineData("ar", "en", true)]
    [InlineData("en", "ar", false)]
    [InlineData(null, "ar", true)]   // sem voz, o livro decide
    [InlineData("", "ar", true)]
    [InlineData(null, null, false)]
    public void ReadingDirectionPrefersVoiceLanguage(
        string? voiceLanguage, string? bookLanguage, bool expected)
    {
        Assert.Equal(expected,
            TextDirectionHelper.IsRightToLeftReading(voiceLanguage, bookLanguage));
    }
}
