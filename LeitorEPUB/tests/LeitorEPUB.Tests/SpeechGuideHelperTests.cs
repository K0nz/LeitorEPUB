using System;
using System.Linq;
using LeitorEPUB.Helpers;

namespace LeitorEPUB.Tests;

public class SpeechGuideHelperTests
{
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void SplitPhrases_ReturnsEmptyForBlankText(string? text)
    {
        Assert.Empty(SpeechGuideHelper.SplitPhrases(text));
    }

    [Fact]
    public void SplitPhrases_BreaksAtSentencePunctuationAndKeepsClosingQuotes()
    {
        const string text = "Ele disse: \"Vamos.\" Depois saiu? Sim!";
        var phrases = SpeechGuideHelper.SplitPhrases(text);

        var parts = phrases
            .Select(p => text.Substring(p.Start, p.Length))
            .ToArray();

        Assert.Equal(
            new[] { "Ele disse:", "\"Vamos.\"", "Depois saiu?", "Sim!" },
            parts);
    }

    [Fact]
    public void SplitPhrases_UsesCommasOnlyWhenThePhraseIsAlreadyLong()
    {
        const string shortText = "Curta, ainda curta.";
        Assert.Single(SpeechGuideHelper.SplitPhrases(shortText));

        var longText = new string('a', 70) + ", continua.";
        var phrases = SpeechGuideHelper.SplitPhrases(longText);
        Assert.Equal(2, phrases.Count);
        Assert.Equal(71, phrases[0].Length);
    }

    [Fact]
    public void SplitPhrases_SplitsVeryLongTextAtWhitespace()
    {
        var text = string.Join(" ", Enumerable.Repeat("palavra", 100));
        var phrases = SpeechGuideHelper.SplitPhrases(text);

        Assert.True(phrases.Count > 1);
        Assert.All(phrases, p =>
        {
            Assert.True(p.Length <= 180, $"Frase com {p.Length} caracteres.");
            Assert.False(char.IsWhiteSpace(text[p.Start]));
            Assert.False(char.IsWhiteSpace(text[p.End - 1]));
        });
    }

    [Fact]
    public void SplitPhrases_HandlesCjkAndArabicPunctuation()
    {
        const string cjk = "Olá。Tudo bem？Sim！";
        Assert.Equal(
            new[] { "Olá。", "Tudo bem？", "Sim！" },
            SpeechGuideHelper.SplitPhrases(cjk)
                .Select(p => cjk.Substring(p.Start, p.Length)));

        const string arabic = "مرحبا، كيف حالك؟ بخير.";
        Assert.Equal(
            new[] { "مرحبا، كيف حالك؟", "بخير." },
            SpeechGuideHelper.SplitPhrases(arabic)
                .Select(p => arabic.Substring(p.Start, p.Length)));
    }

    [Fact]
    public void SplitPhrases_PhrasesAreOrderedAndInsideTheText()
    {
        const string text = "Primeira. Segunda, com vírgula; Terceira! Quarta?";
        var phrases = SpeechGuideHelper.SplitPhrases(text);

        var previousEnd = -1;
        foreach (var phrase in phrases)
        {
            Assert.InRange(phrase.Start, 0, text.Length - 1);
            Assert.InRange(phrase.End, phrase.Start + 1, text.Length);
            Assert.True(phrase.Start >= previousEnd);
            previousEnd = phrase.End;
        }
    }

    [Fact]
    public void FindPhraseIndex_ReturnsContainingPhrase()
    {
        const string text = "Primeira frase. Segunda frase. Terceira.";
        var phrases = SpeechGuideHelper.SplitPhrases(text);

        var secondStart = text.IndexOf("Segunda", StringComparison.Ordinal);
        Assert.Equal(1, SpeechGuideHelper.FindPhraseIndex(phrases, secondStart));
        Assert.Equal(1, SpeechGuideHelper.FindPhraseIndex(phrases, secondStart + 3));
        Assert.Equal(0, SpeechGuideHelper.FindPhraseIndex(phrases, 0));
    }

    [Fact]
    public void FindPhraseIndex_ReturnsPreviousPhraseInTheGapOrPastTheEnd()
    {
        const string text = "Primeira. Segunda.";
        var phrases = SpeechGuideHelper.SplitPhrases(text);

        var gap = text.IndexOf(" Segunda", StringComparison.Ordinal);
        Assert.Equal(0, SpeechGuideHelper.FindPhraseIndex(phrases, gap));
        Assert.Equal(phrases.Count - 1,
            SpeechGuideHelper.FindPhraseIndex(phrases, text.Length + 50));
    }

    [Fact]
    public void FindPhraseIndex_ReturnsMinusOneWithoutPhrases()
    {
        Assert.Equal(-1, SpeechGuideHelper.FindPhraseIndex(
            Array.Empty<SpeechPhrase>(), 10));
    }
}
