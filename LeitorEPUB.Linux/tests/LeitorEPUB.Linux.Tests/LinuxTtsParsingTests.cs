using System.Globalization;
using LeitorEPUB.Services;

namespace LeitorEPUB.Tests;

public class LinuxTtsParsingTests
{
    [Fact]
    public void ParseSynthesisVoices_KeepsOnlyBaseVoicesWhenTheyExist()
    {
        var lines = new[]
        {
            "249-english\ten\tnone",
            "249-english+Adam\ten\tAdam",
            "249-english+Alex\ten\tAlex",
            "249-portuguese\tpt\tnone",
            "249-portuguese+Fernanda\tpt\tFernanda",
            "249-portuguese\tpt\tnone",
            "249-\tfr\tnone",
            "249-shortonly"
        };

        var voices = TtsService.ParseSynthesisVoices(lines);

        Assert.Collection(voices,
            v =>
            {
                Assert.Equal("english", v.Name);
                Assert.Equal("en", v.LanguageTag);
                Assert.Equal("en", v.Culture.Name);
                Assert.Equal("english", v.Description);
            },
            v =>
            {
                Assert.Equal("portuguese", v.Name);
                Assert.Equal("pt", v.LanguageTag);
                Assert.Equal("pt", v.Culture.Name);
            });
    }

    [Fact]
    public void ParseSynthesisVoices_FallsBackToVariantEntriesWhenNoBaseVoiceExists()
    {
        var lines = new[]
        {
            "249-english\ten\tnone",
            "249-english+Adam\ten\tAdam",
            "249-english+Alex\ten\tAlex"
        };

        var voices = TtsService.ParseSynthesisVoices(lines);

        // Com voz base, as variantes são descartadas.
        Assert.Single(voices);
        Assert.Equal("english", voices[0].Name);

        var onlyVariants = new[]
        {
            "249-english+us\ten\tus",
            "249-english+gb\ten\tgb"
        };
        var fallback = TtsService.ParseSynthesisVoices(onlyVariants);
        Assert.Equal(2, fallback.Count);
        Assert.Equal("english+us", fallback[0].Name);
        Assert.Equal("english+us", fallback[0].Description);
        Assert.Equal("en", fallback[0].LanguageTag);
        Assert.Equal("en", fallback[0].Culture.Name);
    }

    [Fact]
    public void ParseSynthesisVoices_IgnoresMalformedLinesAndHandlesJapaneseCode()
    {
        var lines = new[]
        {
            "248-ok",
            "249-japanese\tja\tnone",
            "249-jpvoice\tjp\tnone",
            "249-shortonly",
            "abc"
        };

        var voices = TtsService.ParseSynthesisVoices(lines);

        Assert.Equal(2, voices.Count);
        Assert.Equal("japanese", voices[0].Name);
        Assert.Equal("ja", voices[0].Culture.TwoLetterISOLanguageName);
        var jp = voices[1];
        Assert.Equal("jpvoice", jp.Name);
        Assert.Equal("jp", jp.LanguageTag);
        // "jp" é normalizado para ja-JP, como nos demais códigos do app.
        Assert.Equal("ja", jp.Culture.TwoLetterISOLanguageName);
    }

    [Fact]
    public void ParseEspeakVoices_ReadsColumnsAndCreatesReadableLabels()
    {
        var codes = new Dictionary<string, string>();
        var output = string.Join("\n", new[]
        {
            "Pty Language Age/Gender VoiceName File [Other Languages]",
            " 5  pt  --/M  portuguese  pt  [pt-BR]",
            " 5  pt-br  --/M  brazilian  pt-BR",
            " 5  en-us  --/M  english-us  en-US",
            " 5  en-gb  --/F  english-gb  en-GB",
            " 5  cmn  --/M  cmn  zh",
            " 5  xx  --/-  (en)  xx",
            "  short line",
            " 5  pt  --/M  portuguese-duplicate  pt"
        });

        var voices = TtsService.ParseEspeakVoices(output, codes);

        Assert.Equal(5, voices.Count);
        Assert.Equal("pt", voices[0].LanguageTag);
        Assert.Equal("espeak-ng:pt", voices[0].Name);
        Assert.Equal("portuguese (pt)", voices[0].Description);
        Assert.Equal(VoiceGender.Male, voices[0].Gender);
        Assert.Equal("pt", voices[0].Culture.TwoLetterISOLanguageName);

        Assert.Contains(voices, v => v.LanguageTag == "pt-br");
        Assert.Contains(voices, v => v.LanguageTag == "en-us" && v.Gender == VoiceGender.Male);
        Assert.Contains(voices, v => v.LanguageTag == "en-gb" && v.Gender == VoiceGender.Female);

        var zh = Assert.Single(voices, v => v.LanguageTag == "zh");
        Assert.Equal("espeak-ng:zh", zh.Name);
        Assert.Equal("cmn (zh)", zh.Description);

        Assert.Equal("pt", codes["espeak-ng:pt"]);
        Assert.Equal("zh", codes["espeak-ng:zh"]);
        Assert.All(voices, v => Assert.True(v.Enabled));
    }

    [Fact]
    public void TtsServiceWithInvalidSocketDoesNotThrowAndKeepsConsistentState()
    {
        var tts = new TtsService("/tmp/leitor-epub-socket-que-nao-existe.sock");
        try
        {
            // O ambiente pode ter espeak-ng instalado; mesmo assim não deve lançar.
            Assert.NotNull(tts.AvailableVoices);
            Assert.NotNull(tts.InitializationError);
            if (tts.IsAvailable)
            {
                Assert.NotEmpty(tts.AvailableVoices);
                Assert.False(string.IsNullOrWhiteSpace(tts.CurrentVoiceName));
            }
            else
            {
                Assert.Empty(tts.AvailableVoices);
                Assert.False(string.IsNullOrWhiteSpace(tts.InitializationError));
                Assert.False(tts.StartReading(new List<string> { "Olá." }, 0));
            }
        }
        finally
        {
            tts.Cleanup();
        }
    }
}
