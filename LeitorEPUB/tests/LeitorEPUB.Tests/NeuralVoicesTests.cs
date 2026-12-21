using System.Globalization;
using System.IO;
using LeitorEPUB.Helpers;
using LeitorEPUB.Services;

namespace LeitorEPUB.Tests;

public class NeuralVoicesTests
{
    // ------------------------------------------------------------------
    // SpeechTextSplitter
    // ------------------------------------------------------------------

    [Fact]
    public void Split_EmptyOrWhitespace_ReturnsNoChunks()
    {
        Assert.Empty(SpeechTextSplitter.Split(null));
        Assert.Empty(SpeechTextSplitter.Split(string.Empty));
        Assert.Empty(SpeechTextSplitter.Split("   \r\n\t "));
    }

    [Fact]
    public void Split_Sentences_KeepsOffsetsAndOriginalText()
    {
        var input = "  Era uma manhã tranquila em Lisboa. O sol despontava devagar!   Marina sorriu? Sim.  ";
        var chunks = SpeechTextSplitter.Split(input);

        Assert.Equal(4, chunks.Count);
        Assert.Equal("Era uma manhã tranquila em Lisboa.", chunks[0].Text);
        Assert.Equal("O sol despontava devagar!", chunks[1].Text);
        Assert.Equal("Marina sorriu?", chunks[2].Text);
        Assert.Equal("Sim.", chunks[3].Text);

        foreach (var chunk in chunks)
        {
            Assert.Equal(chunk.Text, input.Substring(chunk.Start, chunk.Length));
            Assert.Equal(chunk.Text.Length, chunk.Length);
        }

        Assert.Equal(input.Count(c => !char.IsWhiteSpace(c)),
            chunks.Sum(c => c.Text.Count(ch => !char.IsWhiteSpace(ch))));
    }

    [Fact]
    public void Split_ProtectsAbbreviationsAndInitials()
    {
        var input = "O Sr. João chegou cedo. A Sra. Maria leu o cap. 3 e sorriu.";
        var chunks = SpeechTextSplitter.Split(input);

        Assert.Equal(2, chunks.Count);
        Assert.Equal("O Sr. João chegou cedo.", chunks[0].Text);
        Assert.Equal("A Sra. Maria leu o cap. 3 e sorriu.", chunks[1].Text);

        var single = SpeechTextSplitter.Split("O Dr. Silva, da p. 12, explicou etc. e saiu. Depois voltou.");
        Assert.Equal(2, single.Count);
        Assert.Equal("O Dr. Silva, da p. 12, explicou etc. e saiu.", single[0].Text);
        Assert.Equal("Depois voltou.", single[1].Text);
    }

    [Fact]
    public void Split_LongSentence_BreaksAtClauseAndRespectsLimit()
    {
        var clause = new string('a', 100);
        var input = "Primeira parte sem ponto " + clause + ", " + clause + "; " + new string('b', 300) + ".";
        var chunks = SpeechTextSplitter.Split(input);

        Assert.True(chunks.Count >= 3);
        Assert.All(chunks, c =>
        {
            Assert.True(c.Length <= 260, $"Trecho com {c.Length} caracteres: {c.Text[..20]}");
            Assert.False(string.IsNullOrWhiteSpace(c.Text));
            Assert.Equal(c.Text, input.Substring(c.Start, c.Length));
        });

        Assert.EndsWith(",", chunks[0].Text);
        Assert.Contains(";", chunks[1].Text);

        var rebuilt = string.Concat(chunks.Select(c => c.Text).Select(t => t + " "));
        Assert.Equal(
            new string(input.Where(c => !char.IsWhiteSpace(c)).ToArray()),
            new string(rebuilt.Where(c => !char.IsWhiteSpace(c)).ToArray()));
    }

    [Fact]
    public void Split_HardLimitWithoutSpaces_StillCutsBounded()
    {
        var input = new string('x', 600);
        var chunks = SpeechTextSplitter.Split(input);

        Assert.Equal(3, chunks.Count);
        Assert.All(chunks, c => Assert.InRange(c.Length, 1, 260));
        Assert.Equal(input, string.Concat(chunks.Select(c => c.Text)));
    }

    [Fact]
    public void Split_CjkAndQuotes_KeepClosingPunctuationWithSentence()
    {
        var input = "Disse \"olá.\" Depois saiu. 你好？ outra frase! Última?";
        var chunks = SpeechTextSplitter.Split(input);

        Assert.Equal("Disse \"olá.\"", chunks[0].Text);
        Assert.Equal("Depois saiu.", chunks[1].Text);
        Assert.Equal("你好？", chunks[2].Text);
        Assert.Equal("outra frase!", chunks[3].Text);
        Assert.Equal("Última?", chunks[4].Text);
        foreach (var chunk in chunks)
            Assert.Equal(chunk.Text, input.Substring(chunk.Start, chunk.Length));
    }

    // ------------------------------------------------------------------
    // Catálogo de vozes
    // ------------------------------------------------------------------

    [Fact]
    public void KokoroCatalog_HasUniqueVoicesFromSupportedLanguages()
    {
        var voices = NeuralVoiceCatalog.CreateKokoroVoices();

        Assert.Equal(46, voices.Count);
        Assert.Equal(voices.Count, voices.Select(v => v.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(voices, v =>
        {
            Assert.StartsWith(NeuralVoiceCatalog.KokoroPrefix, v.Name);
            Assert.True(v.Enabled);
            Assert.False(string.IsNullOrWhiteSpace(v.Description));
            Assert.Contains("Kokoro", v.Description);
            Assert.NotEqual("iv", v.Culture.TwoLetterISOLanguageName);
        });

        var ptbr = voices.Where(v => v.Culture.Name == "pt-BR").ToList();
        Assert.Equal(3, ptbr.Count);
        Assert.Equal("kokoro:pf_dora", ptbr[0].Name);
        Assert.Equal(VoiceGender.Female, ptbr[0].Gender);
        Assert.Contains("Dora", ptbr[0].Description);
        Assert.Contains(ptbr, v => v.Name == "kokoro:pm_alex" && v.Gender == VoiceGender.Male);
        Assert.Contains(ptbr, v => v.Name == "kokoro:pm_santa" && v.Gender == VoiceGender.Male);

        // Kokoro 0.6.1 não sintetiza chinês pelo backend espeak; essas vozes
        // ficam de fora para o app cair nas vozes Piper.
        Assert.DoesNotContain(voices, v => v.Name.Contains("xiaoxiao", StringComparison.OrdinalIgnoreCase));
        var languageCodes = voices.Select(v => v.Culture.TwoLetterISOLanguageName).Distinct().OrderBy(x => x).ToList();
        Assert.Equal(new[] { "en", "es", "fr", "hi", "it", "ja", "pt" }, languageCodes);
    }

    [Fact]
    public void VoiceInfo_TwoLetterLanguage_NormalizesCultureAndLanguageTag()
    {
        Assert.Equal("pt", new VoiceInfo { Culture = CultureInfo.GetCultureInfo("pt-BR") }.TwoLetterLanguage);
        Assert.Equal("ja", new VoiceInfo { Culture = CultureInfo.GetCultureInfo("ja-JP") }.TwoLetterLanguage);
        Assert.Equal("ja", new VoiceInfo { LanguageTag = "jp" }.TwoLetterLanguage);
        Assert.Equal("hi", new VoiceInfo { LanguageTag = "hi-IN" }.TwoLetterLanguage);
        Assert.Equal("en", new VoiceInfo().TwoLetterLanguage);
    }

    [Fact]
    public void VoiceHelper_UsesDescriptionThenNameForAppVoiceInfo()
    {
        Assert.Equal("Kokoro Dora (pt-BR, feminina)",
            VoiceHelper.GetLabel(new VoiceInfo
            {
                Name = "kokoro:pf_dora",
                Description = "Kokoro Dora (pt-BR, feminina)"
            }));
        Assert.Equal("kokoro:pf_dora",
            VoiceHelper.GetLabel(new VoiceInfo { Name = "kokoro:pf_dora", Description = " " }));
    }

    [Fact]
    public void ParsePiperVoice_ReadsConfigAndBuildsFriendlyDescription()
    {
        var voice = NeuralVoiceCatalog.ParsePiperVoice(
            @"C:\tmp\vozes\pt_BR-faber-medium.onnx",
            "{\"language\":{\"code\":\"pt_BR\"},\"num_speakers\":1,\"audio\":{\"sample_rate\":22050}}");

        Assert.NotNull(voice);
        Assert.Equal("piper:pt_BR-faber-medium", voice!.Name);
        Assert.Equal("pt-BR", voice.Culture.Name);
        Assert.Equal("pt-BR", voice.LanguageTag);
        Assert.Equal("Piper Faber (pt-BR, qualidade média)", voice.Description);
        Assert.True(voice.Enabled);

        var multi = NeuralVoiceCatalog.ParsePiperVoice(
            @"C:\tmp\vozes\de_DE-mls-medium.onnx",
            "{\"language\":{\"code\":\"de_DE\"},\"num_speakers\":236}");
        Assert.NotNull(multi);
        Assert.Equal("de-DE", multi!.Culture.Name);
        Assert.Contains("Piper Mls", multi.Description);
        Assert.Contains("multi", multi.Description);
    }

    [Fact]
    public void ParsePiperVoice_FallsBackToFileNameWhenConfigIsInvalid()
    {
        var voice = NeuralVoiceCatalog.ParsePiperVoice(
            @"C:\tmp\vozes\en_US-lessac-high.onnx",
            "{ isto não é json");

        Assert.NotNull(voice);
        Assert.Equal("piper:en_US-lessac-high", voice!.Name);
        Assert.Equal("en", voice.Culture.TwoLetterISOLanguageName);
        Assert.Equal("Piper Lessac (en-US, qualidade alta)", voice.Description);

        Assert.Null(NeuralVoiceCatalog.ParsePiperVoice("", null));
        Assert.Null(NeuralVoiceCatalog.ParsePiperVoice("   ", null));
    }

    [Fact]
    public void Discover_ReadsInstalledWindowsPiperAndKokoroLayouts()
    {
        var root = Path.Combine(Path.GetTempPath(), "leitor-neural-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var scripts = Path.Combine(root, "scripts");
            Directory.CreateDirectory(scripts);
            File.WriteAllText(Path.Combine(scripts, "piper_worker.py"), "# fake");
            File.WriteAllText(Path.Combine(scripts, "kokoro_worker.py"), "# fake");

            var piperRoot = Path.Combine(root, "piper");
            Directory.CreateDirectory(Path.Combine(piperRoot, "venv", "Scripts"));
            Directory.CreateDirectory(Path.Combine(piperRoot, "vozes"));
            File.WriteAllText(Path.Combine(piperRoot, "venv", "Scripts", "python.exe"), "fake");
            File.WriteAllText(Path.Combine(piperRoot, "vozes", "pt_BR-faber-medium.onnx"), "fake");
            File.WriteAllText(Path.Combine(piperRoot, "vozes", "pt_BR-faber-medium.onnx.json"),
                "{\"language\":{\"code\":\"pt_BR\"},\"num_speakers\":1}");
            File.WriteAllText(Path.Combine(piperRoot, "vozes", "en_US-lessac-medium.onnx"), "fake");
            File.WriteAllText(Path.Combine(piperRoot, "vozes", "en_US-lessac-medium.onnx.json"),
                "{\"language\":{\"code\":\"en_US\"}}");
            // Sem o .onnx.json correspondente, a voz é ignorada.
            File.WriteAllText(Path.Combine(piperRoot, "vozes", "fr_FR-siwis-medium.onnx"), "fake");

            var kokoroRoot = Path.Combine(root, "kokoro");
            Directory.CreateDirectory(Path.Combine(kokoroRoot, "venv", "Scripts"));
            Directory.CreateDirectory(Path.Combine(kokoroRoot, "modelos"));
            File.WriteAllText(Path.Combine(kokoroRoot, "venv", "Scripts", "python.exe"), "fake");
            File.WriteAllText(Path.Combine(kokoroRoot, "modelos", "kokoro-v1.0.onnx"), "fake");
            File.WriteAllText(Path.Combine(kokoroRoot, "modelos", "voices-v1.0.bin"), "fake");

            var found = NeuralInstallations.Discover(root, scripts);

            Assert.Equal(root, found.Root);
            Assert.NotNull(found.Piper);
            Assert.Equal(Path.Combine(piperRoot, "venv", "Scripts", "python.exe"), found.Piper!.PythonPath);
            Assert.Equal(Path.Combine(scripts, "piper_worker.py"), found.Piper.WorkerScript);
            Assert.Equal(2, found.Piper.Voices.Count);
            Assert.Equal("piper:en_US-lessac-medium", found.Piper.Voices[0].Voice.Name);
            Assert.Equal("piper:pt_BR-faber-medium", found.Piper.Voices[1].Voice.Name);
            Assert.EndsWith("en_US-lessac-medium.onnx", found.Piper.Voices[0].ModelPath);

            Assert.NotNull(found.Kokoro);
            Assert.Equal(Path.Combine(kokoroRoot, "venv", "Scripts", "python.exe"), found.Kokoro!.PythonPath);
            Assert.Equal(Path.Combine(kokoroRoot, "modelos", "kokoro-v1.0.onnx"), found.Kokoro.ModelPath);
            Assert.Equal(Path.Combine(kokoroRoot, "modelos", "voices-v1.0.bin"), found.Kokoro.VoicesPath);
            Assert.Equal(Path.Combine(scripts, "kokoro_worker.py"), found.Kokoro.WorkerScript);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    [Fact]
    public void Discover_SupportsLinuxVenvLayoutWhenRequested()
    {
        var root = Path.Combine(Path.GetTempPath(), "leitor-neural-linux-layout-" + Guid.NewGuid().ToString("N"));
        try
        {
            var scripts = Path.Combine(root, "scripts");
            Directory.CreateDirectory(scripts);
            File.WriteAllText(Path.Combine(scripts, "piper_worker.py"), "# fake");
            File.WriteAllText(Path.Combine(scripts, "kokoro_worker.py"), "# fake");

            var piperRoot = Path.Combine(root, "piper");
            Directory.CreateDirectory(Path.Combine(piperRoot, "venv", "bin"));
            Directory.CreateDirectory(Path.Combine(piperRoot, "vozes"));
            File.WriteAllText(Path.Combine(piperRoot, "venv", "bin", "python"), "#!/bin/sh\n");
            File.WriteAllText(Path.Combine(piperRoot, "vozes", "pt_BR-faber-medium.onnx"), "fake");
            File.WriteAllText(Path.Combine(piperRoot, "vozes", "pt_BR-faber-medium.onnx.json"),
                "{\"language\":{\"code\":\"pt_BR\"},\"num_speakers\":1}");

            var kokoroRoot = Path.Combine(root, "kokoro");
            Directory.CreateDirectory(Path.Combine(kokoroRoot, "venv", "bin"));
            Directory.CreateDirectory(Path.Combine(kokoroRoot, "modelos"));
            File.WriteAllText(Path.Combine(kokoroRoot, "venv", "bin", "python"), "#!/bin/sh\n");
            File.WriteAllText(Path.Combine(kokoroRoot, "modelos", "kokoro-v1.0.onnx"), "fake");
            File.WriteAllText(Path.Combine(kokoroRoot, "modelos", "voices-v1.0.bin"), "fake");

            var found = NeuralInstallations.Discover(root, scripts, useWindowsVenv: false);

            Assert.NotNull(found.Piper);
            Assert.Equal(Path.Combine(piperRoot, "venv", "bin", "python"), found.Piper!.PythonPath);
            Assert.NotNull(found.Kokoro);
            Assert.Equal(Path.Combine(kokoroRoot, "venv", "bin", "python"), found.Kokoro!.PythonPath);

            // O layout padrão do Windows não encontra os ambientes Linux.
            var windowsLayout = NeuralInstallations.Discover(root, scripts);
            Assert.Null(windowsLayout.Piper);
            Assert.Null(windowsLayout.Kokoro);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    [Fact]
    public void Discover_MissingFiles_ReturnsEmptyInstallations()
    {
        var root = Path.Combine(Path.GetTempPath(), "leitor-neural-vazio-" + Guid.NewGuid().ToString("N"));
        var scripts = Path.Combine(root, "scripts");
        var found = NeuralInstallations.Discover(root, scripts);
        Assert.Null(found.Piper);
        Assert.Null(found.Kokoro);
    }

    // ------------------------------------------------------------------
    // TtsService: ordem das vozes, seleção por idioma e troca de motor
    // ------------------------------------------------------------------

    private static NeuralInstallations FakeNeuralInstallations()
    {
        var voicePt = NeuralVoiceCatalog.ParsePiperVoice(
            @"C:\fake\pt_BR-faber-medium.onnx", "{\"language\":{\"code\":\"pt_BR\"},\"num_speakers\":1}")!;
        var voiceDe = NeuralVoiceCatalog.ParsePiperVoice(
            @"C:\fake\de_DE-thorsten-medium.onnx", "{\"language\":{\"code\":\"de_DE\"},\"num_speakers\":1}")!;
        var piper = new PiperInstall
        {
            PythonPath = @"C:\nonexistent\python-piper.exe",
            WorkerScript = @"C:\nonexistent\piper_worker.py",
            VoicesDirectory = @"C:\fake\vozes",
            Voices = new List<PiperVoiceModel>
            {
                new() { Voice = voiceDe, ModelPath = @"C:\fake\de_DE-thorsten-medium.onnx" },
                new() { Voice = voicePt, ModelPath = @"C:\fake\pt_BR-faber-medium.onnx" }
            }
        };
        var kokoro = new KokoroInstall
        {
            PythonPath = @"C:\nonexistent\python-kokoro.exe",
            WorkerScript = @"C:\nonexistent\kokoro_worker.py",
            ModelPath = @"C:\fake\kokoro-v1.0.onnx",
            VoicesPath = @"C:\fake\voices-v1.0.bin"
        };
        return new NeuralInstallations { Root = @"C:\fake", Piper = piper, Kokoro = kokoro };
    }

    [Fact]
    public void TtsService_NoSapi_ListsNeuralVoicesFirstAndDispatchesPerVoice()
    {
        var installs = FakeNeuralInstallations();
        var tts = new TtsService(installs, initializeSapi: false);
        try
        {
            Assert.True(tts.IsAvailable);
            Assert.True(tts.HasNeuralVoices);
            Assert.Empty(tts.InitializationError);

            var names = tts.AvailableVoices.Select(v => v.Name).ToList();
            Assert.Equal("kokoro:pf_dora", names[0]);
            Assert.Equal("kokoro:pf_dora", tts.CurrentVoiceName);
            Assert.Contains("Dora", tts.CurrentVoice);

            var lastKokoro = names.FindLastIndex(n => n.StartsWith("kokoro:", StringComparison.Ordinal));
            var firstPiper = names.FindIndex(n => n.StartsWith("piper:", StringComparison.Ordinal));
            Assert.True(firstPiper > lastKokoro, "Vozes Kokoro devem vir antes das Piper.");
            Assert.Equal(names.Count, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());

            Assert.True(tts.IsNeuralVoiceReference("kokoro:pf_dora"));
            Assert.True(tts.IsNeuralVoiceReference("Kokoro Dora (pt-BR, feminina)"));
            Assert.True(tts.IsNeuralVoiceReference("piper:pt_BR-faber-medium"));
            Assert.True(tts.IsNeuralVoiceReference("Piper Faber (pt-BR, qualidade média)"));
            Assert.False(tts.IsNeuralVoiceReference("English (America)"));
            Assert.False(tts.IsNeuralVoiceReference(null));

            // Idioma atendido pelo Kokoro: escolhe a primeira voz Kokoro.
            Assert.Equal("Kokoro Dora (pt-BR, feminina)", tts.SelectVoiceForLanguage("pt"));
            Assert.Equal("kokoro:pf_dora", tts.CurrentVoiceName);

            // Idioma sem Kokoro, mas com Piper: cai na voz Piper correspondente.
            Assert.Equal("Piper Thorsten (de-DE, qualidade média)", tts.SelectVoiceForLanguage("de"));
            Assert.Equal("piper:de_DE-thorsten-medium", tts.CurrentVoiceName);

            // Idioma sem voz instalada mantém a voz atual e devolve null.
            Assert.Null(tts.SelectVoiceForLanguage("zh"));
            Assert.Equal("piper:de_DE-thorsten-medium", tts.CurrentVoiceName);

            // Troca explícita entre motores e vozes.
            var kokoroEn = tts.AvailableVoices.First(v => v.Name == "kokoro:af_heart");
            Assert.True(tts.SetVoice(kokoroEn));
            Assert.Equal("kokoro:af_heart", tts.CurrentVoiceName);
            Assert.StartsWith("Kokoro Heart", tts.CurrentVoice);

            var piperPt = tts.AvailableVoices.First(v => v.Name == "piper:pt_BR-faber-medium");
            Assert.True(tts.SetVoice(piperPt));
            Assert.Equal("piper:pt_BR-faber-medium", tts.CurrentVoiceName);
            Assert.Equal("Piper Faber (pt-BR, qualidade média)", tts.CurrentVoice);

            Assert.True(tts.SetVoiceByDescription("kokoro:pm_alex"));
            Assert.Equal("kokoro:pm_alex", tts.CurrentVoiceName);

            // Voz inexistente não muda a voz atual.
            Assert.False(tts.SetVoice(new VoiceInfo { Name = "kokoro:nao_existe", Description = "x" }));
            Assert.Equal("kokoro:pm_alex", tts.CurrentVoiceName);
            Assert.False(string.IsNullOrWhiteSpace(tts.LastVoiceError));

            Assert.Equal("pt", tts.GetCurrentVoiceLanguageCode());
            Assert.Equal("Português", tts.GetCurrentVoiceLanguageName());

            // Sem SAPI disponível, uma voz não neural é recusada.
            Assert.False(tts.SetVoice(new VoiceInfo { Name = "Microsoft Zira Desktop", Description = "Zira" }));
            Assert.Equal("kokoro:pm_alex", tts.CurrentVoiceName);
        }
        finally
        {
            tts.Cleanup();
        }
    }

    [Fact]
    public void TtsService_PiperOnly_SelectsPiperAndUsesLanguageFallback()
    {
        var installs = FakeNeuralInstallations();
        var piperOnly = new NeuralInstallations
        {
            Root = installs.Root,
            Piper = installs.Piper,
            Kokoro = null
        };
        var tts = new TtsService(piperOnly, initializeSapi: false);
        try
        {
            Assert.True(tts.IsAvailable);
            Assert.True(tts.HasNeuralVoices);
            Assert.Equal(2, tts.AvailableVoices.Count);
            Assert.All(tts.AvailableVoices, v => Assert.StartsWith("piper:", v.Name));

            Assert.Equal("Piper Thorsten (de-DE, qualidade média)", tts.SelectVoiceForLanguage("de"));
            Assert.Equal("piper:de_DE-thorsten-medium", tts.CurrentVoiceName);
            Assert.Equal("de", tts.GetCurrentVoiceLanguageCode());
            Assert.Equal("Deutsch", tts.GetCurrentVoiceLanguageName());
        }
        finally
        {
            tts.Cleanup();
        }
    }
}
