using System.Text;
using LeitorEPUB.Models;
using LeitorEPUB.Services;

namespace LeitorEPUB.Tests;

public class LinuxNeuralTtsTests
{
    private const string FakeWorkerScript = """
        #!/bin/sh
        workdir=""
        while [ $# -gt 0 ]; do
          if [ "$1" = "--work-dir" ]; then
            shift
            workdir="$1"
          fi
          shift
        done
        [ -n "$workdir" ] || workdir="/tmp"
        echo '{"ready":true,"engine":"fake"}'
        while IFS= read -r line; do
          id=$(printf '%s' "$line" | sed -n 's/.*"id":\([0-9][0-9]*\).*/\1/p')
          case "$line" in
            *'"text":"ERRO"'*)
              printf '{"id":%s,"ok":false,"error":"falha simulada do worker"}\n' "$id"
              continue
              ;;
          esac
          path="$workdir/fake-$id.wav"
          printf 'RIFFfake' > "$path"
          printf '{"id":%s,"ok":true,"path":"%s","duration":0.12,"sample_rate":22050}\n' "$id" "$path"
        done
        """;

    private static string WriteScript(string dir, string name, string content)
    {
        var path = Path.Combine(dir, name);
        File.WriteAllText(path, content.Replace("\r\n", "\n"), new UTF8Encoding(false));
        return path;
    }

    private static void RestoreEnv(string name, string? value)
    {
        Environment.SetEnvironmentVariable(name, value);
    }

    [Fact]
    public async Task NeuralTtsClient_UsesPersistentWorkerRestartsAndReportsErrors()
    {
        if (!OperatingSystem.IsLinux())
            return;

        var root = Path.Combine(Path.GetTempPath(), "leitor-neural-client-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var worker = WriteScript(root, "fake_worker.sh", FakeWorkerScript);
            using var client = new NeuralTtsClient(NeuralBackend.Piper, "/bin/sh", worker);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

            var first = await client.SynthesizeAsync("Olá mundo.", null, null, "/fake/model.onnx", 1.0, cts.Token);
            Assert.True(File.Exists(first.Path));
            Assert.Equal(0.12, first.DurationSeconds, 3);

            var second = await client.SynthesizeAsync("Segunda frase.", null, null, "/fake/model.onnx", 1.25, cts.Token);
            Assert.True(File.Exists(second.Path));
            Assert.NotEqual(first.Path, second.Path);

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                client.SynthesizeAsync("ERRO", null, null, "/fake/model.onnx", 1.0, cts.Token));
            Assert.Contains("falha simulada do worker", error.Message);

            // Depois de um erro de síntese o mesmo worker continua atendendo.
            var third = await client.SynthesizeAsync("Depois do erro.", null, null, "/fake/model.onnx", 1.0, cts.Token);
            Assert.True(File.Exists(third.Path));

            // CancelAll encerra o worker, apaga os temporários e a próxima
            // síntese inicia um worker novo automaticamente.
            client.CancelAll();
            Assert.False(File.Exists(first.Path));
            Assert.False(File.Exists(third.Path));

            var restarted = await client.SynthesizeAsync("Reiniciado.", null, null, "/fake/model.onnx", 1.0, cts.Token);
            Assert.True(File.Exists(restarted.Path));
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    [Fact]
    public async Task NeuralTtsClient_MissingPython_FailsWithClearMessage()
    {
        if (!OperatingSystem.IsLinux())
            return;

        using var client = new NeuralTtsClient(
            NeuralBackend.Piper,
            "/caminho/que/nao/existe/python",
            "/tmp/worker-que-nao-existe.py");
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.SynthesizeAsync("Oi.", null, null, "/fake.onnx", 1.0, CancellationToken.None));
        Assert.Contains("sintetizador neural", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task NeuralTtsClient_PlayAsyncInvokesConfiguredPlayer()
    {
        if (!OperatingSystem.IsLinux())
            return;

        var root = Path.Combine(Path.GetTempPath(), "leitor-neural-play-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var oldPlayer = Environment.GetEnvironmentVariable("LEITOREPUB_AUDIO_PLAYER");
        try
        {
            const string playerScript = "#!/bin/sh\nprintf 'played\\n' >> \"$1\"\n";
            var player = WriteScript(root, "fake_player.sh", playerScript);
            var marker = Path.Combine(root, "played.txt");
            var wav = Path.Combine(root, "audio.wav");
            File.WriteAllBytes(wav, new byte[] { 0x52, 0x49, 0x46, 0x46, 0, 0, 0, 0 });

            Environment.SetEnvironmentVariable("LEITOREPUB_AUDIO_PLAYER", "/bin/sh " + player + " " + marker);
            using var client = new NeuralTtsClient(NeuralBackend.Kokoro, "/bin/sh", WriteScript(root, "unused.sh", "#!/bin/sh\n"));
            await client.PlayAsync(wav, CancellationToken.None);

            Assert.True(File.Exists(marker));
            Assert.Single(File.ReadAllLines(marker));
        }
        finally
        {
            RestoreEnv("LEITOREPUB_AUDIO_PLAYER", oldPlayer);
            try { Directory.Delete(root, true); } catch { }
        }
    }

    [Fact]
    public async Task TtsService_ReadsWithNeuralEngineAndPlaysEverySentenceChunk()
    {
        if (!OperatingSystem.IsLinux())
            return;

        var root = Path.Combine(Path.GetTempPath(), "leitor-neural-tts-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var oldPlayer = Environment.GetEnvironmentVariable("LEITOREPUB_AUDIO_PLAYER");
        TtsService? tts = null;
        try
        {
            var worker = WriteScript(root, "fake_worker.sh", FakeWorkerScript);
            const string playerScript = "#!/bin/sh\nprintf 'played\\n' >> \"$1\"\n";
            var player = WriteScript(root, "fake_player.sh", playerScript);
            var marker = Path.Combine(root, "played.txt");
            Environment.SetEnvironmentVariable("LEITOREPUB_AUDIO_PLAYER", "/bin/sh " + player + " " + marker);

            var voice = NeuralVoiceCatalog.ParsePiperVoice(
                "/fake/pt_BR-faber-medium.onnx",
                "{\"language\":{\"code\":\"pt_BR\"},\"num_speakers\":1}")!;
            var installations = new NeuralInstallations
            {
                Root = root,
                Piper = new PiperInstall
                {
                    PythonPath = "/bin/sh",
                    WorkerScript = worker,
                    VoicesDirectory = root,
                    Voices = new List<PiperVoiceModel>
                    {
                        new() { Voice = voice, ModelPath = "/fake/pt_BR-faber-medium.onnx" }
                    }
                }
            };

            tts = new TtsService("/tmp/leitor-epub-socket-inexistente-neural.sock", installations);
            Assert.True(tts.IsAvailable);
            Assert.Equal("piper:pt_BR-faber-medium", tts.CurrentVoiceName);

            Assert.True(tts.StartReading(
                new List<string> { "Olá, tudo bem? Esta é a segunda frase." }, 0));

            var deadline = DateTime.UtcNow.AddSeconds(20);
            while (tts.IsPlaying && DateTime.UtcNow < deadline)
                await Task.Delay(40);

            Assert.False(tts.IsPlaying, "A leitura neural não terminou a tempo.");
            Assert.True(string.IsNullOrEmpty(tts.PlaybackError), tts.PlaybackError);
            Assert.True(File.Exists(marker), "O reprodutor de áudio não foi chamado.");
            Assert.Equal(2, File.ReadAllLines(marker).Length);
        }
        finally
        {
            RestoreEnv("LEITOREPUB_AUDIO_PLAYER", oldPlayer);
            try { tts?.Cleanup(); } catch { }
            try { Directory.Delete(root, true); } catch { }
        }
    }

    private const string PrefetchWorkerScript = """
        #!/bin/sh
        workdir=""
        while [ $# -gt 0 ]; do
          if [ "$1" = "--work-dir" ]; then
            shift
            workdir="$1"
          fi
          shift
        done
        [ -n "$workdir" ] || workdir="/tmp"
        echo '{"ready":true,"engine":"fake"}'
        while IFS= read -r line; do
          id=$(printf '%s' "$line" | sed -n 's/.*"id":\([0-9][0-9]*\).*/\1/p')
          text=$(printf '%s' "$line" | sed -n 's/.*"text":"\([^"]*\)".*/\1/p')
          printf 'REQ:%s\n' "$text" >> "$LEITOREPUB_REQ_LOG"
          path="$workdir/fake-$id.wav"
          printf 'RIFFfake' > "$path"
          printf '{"id":%s,"ok":true,"path":"%s","duration":0.15,"sample_rate":22050}\n' "$id" "$path"
        done
        """;

    private const string PrefetchPlayerScript = """
        #!/bin/sh
        wav="$1"
        base=$(basename "$wav")
        printf 'PLAY_START:%s\n' "$base" >> "$LEITOREPUB_PLAYER_LOG"
        if [ ! -f "$LEITOREPUB_PLAYER_LOG.first" ]; then
          : > "$LEITOREPUB_PLAYER_LOG.first"
          ok=0
          n=0
          while [ "$n" -lt 60 ]; do
            if grep -q 'REQ:Segunda' "$LEITOREPUB_REQ_LOG" 2>/dev/null; then
              ok=1
              break
            fi
            sleep 0.05
            n=$((n+1))
          done
          printf 'PREFETCH:%s\n' "$ok" >> "$LEITOREPUB_PLAYER_LOG"
        fi
        sleep 0.04
        printf 'PLAY_END:%s\n' "$base" >> "$LEITOREPUB_PLAYER_LOG"
        """;

    [Fact]
    public async Task TtsService_PrefetchesNextParagraphWhileCurrentAudioPlays()
    {
        if (!OperatingSystem.IsLinux())
            return;

        var root = Path.Combine(Path.GetTempPath(), "leitor-neural-prefetch-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var oldPlayer = Environment.GetEnvironmentVariable("LEITOREPUB_AUDIO_PLAYER");
        var oldReqLog = Environment.GetEnvironmentVariable("LEITOREPUB_REQ_LOG");
        var oldPlayerLog = Environment.GetEnvironmentVariable("LEITOREPUB_PLAYER_LOG");
        TtsService? tts = null;
        try
        {
            var worker = WriteScript(root, "prefetch_worker.sh", PrefetchWorkerScript);
            var player = WriteScript(root, "prefetch_player.sh", PrefetchPlayerScript);
            var reqLog = Path.Combine(root, "requests.log");
            var playerLog = Path.Combine(root, "player.log");
            Environment.SetEnvironmentVariable("LEITOREPUB_REQ_LOG", reqLog);
            Environment.SetEnvironmentVariable("LEITOREPUB_PLAYER_LOG", playerLog);
            Environment.SetEnvironmentVariable("LEITOREPUB_AUDIO_PLAYER", "/bin/sh " + player);

            var voice = NeuralVoiceCatalog.ParsePiperVoice(
                "/fake/pt_BR-faber-medium.onnx",
                "{\"language\":{\"code\":\"pt_BR\"},\"num_speakers\":1}")!;
            var installations = new NeuralInstallations
            {
                Root = root,
                Piper = new PiperInstall
                {
                    PythonPath = "/bin/sh",
                    WorkerScript = worker,
                    VoicesDirectory = root,
                    Voices = new List<PiperVoiceModel>
                    {
                        new() { Voice = voice, ModelPath = "/fake/pt_BR-faber-medium.onnx" }
                    }
                }
            };

            tts = new TtsService("/tmp/leitor-epub-socket-inexistente-neural.sock", installations);
            Assert.True(tts.StartReading(
                new List<string> { "Primeira frase.", "Segunda frase." }, 0));

            var deadline = DateTime.UtcNow.AddSeconds(20);
            while (tts.IsPlaying && DateTime.UtcNow < deadline)
                await Task.Delay(40);

            Assert.False(tts.IsPlaying, "A leitura neural não terminou a tempo.");
            Assert.True(string.IsNullOrEmpty(tts.PlaybackError), tts.PlaybackError);

            var events = File.ReadAllLines(playerLog);
            Assert.Contains("PREFETCH:1", events);
            var firstEnd = Array.FindIndex(events, e => e.StartsWith("PLAY_END:", StringComparison.Ordinal));
            var secondStart = Array.FindIndex(events, e => e.StartsWith("PLAY_START:", StringComparison.Ordinal) && e != events[0]);
            Assert.True(secondStart > firstEnd, "O segundo parágrafo deveria tocar depois do primeiro: " + string.Join(" | ", events));
            Assert.Equal(2, events.Count(e => e.StartsWith("PLAY_START:", StringComparison.Ordinal)));
            Assert.Equal(2, File.ReadAllLines(reqLog).Length);
        }
        finally
        {
            RestoreEnv("LEITOREPUB_AUDIO_PLAYER", oldPlayer);
            RestoreEnv("LEITOREPUB_REQ_LOG", oldReqLog);
            RestoreEnv("LEITOREPUB_PLAYER_LOG", oldPlayerLog);
            try { tts?.Cleanup(); } catch { }
            try { Directory.Delete(root, true); } catch { }
        }
    }

    [Fact]
    public async Task TtsService_PrefetchesManyParagraphsInReadingOrder()
    {
        if (!OperatingSystem.IsLinux())
            return;

        var root = Path.Combine(Path.GetTempPath(), "leitor-neural-order-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var oldPlayer = Environment.GetEnvironmentVariable("LEITOREPUB_AUDIO_PLAYER");
        var oldReqLog = Environment.GetEnvironmentVariable("LEITOREPUB_REQ_LOG");
        var oldPlayerLog = Environment.GetEnvironmentVariable("LEITOREPUB_PLAYER_LOG");
        TtsService? tts = null;
        try
        {
            var worker = WriteScript(root, "order_worker.sh", PrefetchWorkerScript);
            var player = WriteScript(root, "quick_player.sh", QuickPlayerScript);
            var reqLog = Path.Combine(root, "requests.log");
            var playerLog = Path.Combine(root, "player.log");
            Environment.SetEnvironmentVariable("LEITOREPUB_REQ_LOG", reqLog);
            Environment.SetEnvironmentVariable("LEITOREPUB_PLAYER_LOG", playerLog);
            Environment.SetEnvironmentVariable("LEITOREPUB_AUDIO_PLAYER", "/bin/sh " + player);

            var voice = NeuralVoiceCatalog.ParsePiperVoice(
                "/fake/pt_BR-faber-medium.onnx",
                "{\"language\":{\"code\":\"pt_BR\"},\"num_speakers\":1}")!;
            var installations = new NeuralInstallations
            {
                Root = root,
                Piper = new PiperInstall
                {
                    PythonPath = "/bin/sh",
                    WorkerScript = worker,
                    VoicesDirectory = root,
                    Voices = new List<PiperVoiceModel>
                    {
                        new() { Voice = voice, ModelPath = "/fake/pt_BR-faber-medium.onnx" }
                    }
                }
            };

            var paragraphs = new List<string>
            {
                "Frase um.", "Frase dois.", "Frase tres.",
                "Frase quatro.", "Frase cinco.", "Frase seis."
            };
            tts = new TtsService("/tmp/leitor-epub-socket-inexistente-neural.sock", installations);
            Assert.True(tts.StartReading(paragraphs, 0));

            var deadline = DateTime.UtcNow.AddSeconds(20);
            while (tts.IsPlaying && DateTime.UtcNow < deadline)
                await Task.Delay(30);

            Assert.False(tts.IsPlaying, "A leitura neural não terminou a tempo.");
            Assert.True(string.IsNullOrEmpty(tts.PlaybackError), tts.PlaybackError);
            var requests = File.ReadAllLines(reqLog);
            Assert.Equal(
                new[]
                {
                    "REQ:Frase um.", "REQ:Frase dois.", "REQ:Frase tres.",
                    "REQ:Frase quatro.", "REQ:Frase cinco.", "REQ:Frase seis."
                },
                requests);
            Assert.Equal(6, File.ReadAllLines(playerLog).Length);
        }
        finally
        {
            RestoreEnv("LEITOREPUB_AUDIO_PLAYER", oldPlayer);
            RestoreEnv("LEITOREPUB_REQ_LOG", oldReqLog);
            RestoreEnv("LEITOREPUB_PLAYER_LOG", oldPlayerLog);
            try { tts?.Cleanup(); } catch { }
            try { Directory.Delete(root, true); } catch { }
        }
    }

    private const string NotePrefetchWorkerScript = """
        #!/bin/sh
        workdir=""
        while [ $# -gt 0 ]; do
          if [ "$1" = "--work-dir" ]; then
            shift
            workdir="$1"
          fi
          shift
        done
        [ -n "$workdir" ] || workdir="/tmp"
        echo '{"ready":true,"engine":"fake"}'
        while IFS= read -r line; do
          id=$(printf '%s' "$line" | sed -n 's/.*"id":\([0-9][0-9]*\).*/\1/p')
          text=$(printf '%s' "$line" | sed -n 's/.*"text":"\([^"]*\)".*/\1/p')
          printf '%s\t%s\n' "$id" "$text" >> "$LEITOREPUB_REQ_LOG"
          path="$workdir/fake-$id.wav"
          printf 'RIFFfake' > "$path"
          printf '{"id":%s,"ok":true,"path":"%s","duration":0.12,"sample_rate":22050}\n' "$id" "$path"
        done
        """;

    private const string QuickPlayerScript = """
        #!/bin/sh
        basename "$1" >> "$LEITOREPUB_PLAYER_LOG"
        sleep 0.03
        """;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TtsService_PrefetchRespectsNotePromptDecision(bool readNote)
    {
        if (!OperatingSystem.IsLinux())
            return;

        var root = Path.Combine(Path.GetTempPath(), "leitor-neural-note-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var oldPlayer = Environment.GetEnvironmentVariable("LEITOREPUB_AUDIO_PLAYER");
        var oldReqLog = Environment.GetEnvironmentVariable("LEITOREPUB_REQ_LOG");
        var oldPlayerLog = Environment.GetEnvironmentVariable("LEITOREPUB_PLAYER_LOG");
        TtsService? tts = null;
        try
        {
            var worker = WriteScript(root, "note_worker.sh", NotePrefetchWorkerScript);
            var player = WriteScript(root, "quick_player.sh", QuickPlayerScript);
            var reqLog = Path.Combine(root, "requests.log");
            var playerLog = Path.Combine(root, "player.log");
            Environment.SetEnvironmentVariable("LEITOREPUB_REQ_LOG", reqLog);
            Environment.SetEnvironmentVariable("LEITOREPUB_PLAYER_LOG", playerLog);
            Environment.SetEnvironmentVariable("LEITOREPUB_AUDIO_PLAYER", "/bin/sh " + player);

            var voice = NeuralVoiceCatalog.ParsePiperVoice(
                "/fake/pt_BR-faber-medium.onnx",
                "{\"language\":{\"code\":\"pt_BR\"},\"num_speakers\":1}")!;
            var installations = new NeuralInstallations
            {
                Root = root,
                Piper = new PiperInstall
                {
                    PythonPath = "/bin/sh",
                    WorkerScript = worker,
                    VoicesDirectory = root,
                    Voices = new List<PiperVoiceModel>
                    {
                        new() { Voice = voice, ModelPath = "/fake/pt_BR-faber-medium.onnx" }
                    }
                }
            };

            tts = new TtsService("/tmp/leitor-epub-socket-inexistente-neural.sock", installations);
            tts.StopAtNotes = true;
            tts.SegmentProvider = index => index == 0
                ? new List<SpeechSegment>
                {
                    new() { Text = "Antes da nota.", SourceStart = 0, SourceLength = 15 },
                    new() { Text = "Texto da nota.", IsNote = true, SourceStart = 0, SourceLength = 14 }
                }
                : new List<SpeechSegment>
                {
                    new() { Text = "Depois da nota.", SourceStart = 0, SourceLength = 16 }
                };

            var promptTcs = new TaskCompletionSource<NotePromptEventArgs>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            tts.NotePromptRequested += e => promptTcs.TrySetResult(e);

            Assert.True(tts.StartReading(new List<string> { "p0", "p1" }, 0));
            var prompt = await promptTcs.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(0, prompt.ParagraphIndex);
            Assert.Equal("Texto da nota.", prompt.NoteText);

            // Enquanto a decisão da nota não chega, nada além do trecho
            // anterior deve ter sido sintetizado, nem mesmo o parágrafo seguinte.
            await Task.Delay(150);
            var beforeResolve = File.ReadAllLines(reqLog);
            Assert.Contains(beforeResolve, l => l.EndsWith("\tAntes da nota.", StringComparison.Ordinal));
            Assert.DoesNotContain(beforeResolve, l => l.Contains("Texto da nota.", StringComparison.Ordinal));
            Assert.DoesNotContain(beforeResolve, l => l.Contains("Depois da nota.", StringComparison.Ordinal));

            tts.ResolveNotePrompt(readNote);

            var deadline = DateTime.UtcNow.AddSeconds(20);
            while (tts.IsPlaying && DateTime.UtcNow < deadline)
                await Task.Delay(30);

            Assert.False(tts.IsPlaying, "A leitura neural não terminou a tempo.");
            Assert.True(string.IsNullOrEmpty(tts.PlaybackError), tts.PlaybackError);

            var idToText = new Dictionary<string, string>();
            foreach (var line in File.ReadAllLines(reqLog))
            {
                var tab = line.IndexOf('\t');
                if (tab > 0)
                    idToText[line[..tab]] = line[(tab + 1)..];
            }

            var played = File.ReadAllLines(playerLog)
                .Select(name =>
                {
                    var stem = Path.GetFileNameWithoutExtension(name);
                    var id = stem.StartsWith("fake-", StringComparison.Ordinal) ? stem[5..] : stem;
                    return idToText[id];
                })
                .ToList();

            if (readNote)
                Assert.Equal(new[] { "Antes da nota.", "Texto da nota.", "Depois da nota." }, played);
            else
                Assert.Equal(new[] { "Antes da nota.", "Depois da nota." }, played);

            var afterResolve = File.ReadAllLines(reqLog);
            if (readNote)
                Assert.Contains(afterResolve, l => l.EndsWith("\tTexto da nota.", StringComparison.Ordinal));
            else
                Assert.DoesNotContain(afterResolve, l => l.Contains("Texto da nota.", StringComparison.Ordinal));
            Assert.Contains(afterResolve, l => l.EndsWith("\tDepois da nota.", StringComparison.Ordinal));
        }
        finally
        {
            RestoreEnv("LEITOREPUB_AUDIO_PLAYER", oldPlayer);
            RestoreEnv("LEITOREPUB_REQ_LOG", oldReqLog);
            RestoreEnv("LEITOREPUB_PLAYER_LOG", oldPlayerLog);
            try { tts?.Cleanup(); } catch { }
            try { Directory.Delete(root, true); } catch { }
        }
    }

    private const string CleanupWorkerScript = """
        #!/bin/sh
        workdir=""
        while [ $# -gt 0 ]; do
          if [ "$1" = "--work-dir" ]; then
            shift
            workdir="$1"
          fi
          shift
        done
        [ -n "$workdir" ] || workdir="/tmp"
        echo '{"ready":true,"engine":"fake"}'
        while IFS= read -r line; do
          id=$(printf '%s' "$line" | sed -n 's/.*"id":\([0-9][0-9]*\).*/\1/p')
          path="$workdir/fake-$id.wav"
          printf 'RIFFfake' > "$path"
          printf '%s\n' "$path" >> "$LEITOREPUB_WAV_LOG"
          printf '{"id":%s,"ok":true,"path":"%s","duration":3.0,"sample_rate":22050}\n' "$id" "$path"
        done
        """;

    private const string SlowPlayerScript = """
        #!/bin/sh
        basename "$1" >> "$LEITOREPUB_PLAYER_LOG"
        sleep 5
        """;

    [Fact]
    public async Task TtsService_StopDuringPlaybackRemovesPrefetchedWavsAndStopsPlayer()
    {
        if (!OperatingSystem.IsLinux())
            return;

        var root = Path.Combine(Path.GetTempPath(), "leitor-neural-stop-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var oldPlayer = Environment.GetEnvironmentVariable("LEITOREPUB_AUDIO_PLAYER");
        var oldWavLog = Environment.GetEnvironmentVariable("LEITOREPUB_WAV_LOG");
        var oldPlayerLog = Environment.GetEnvironmentVariable("LEITOREPUB_PLAYER_LOG");
        TtsService? tts = null;
        try
        {
            var worker = WriteScript(root, "cleanup_worker.sh", CleanupWorkerScript);
            var player = WriteScript(root, "slow_player.sh", SlowPlayerScript);
            var wavLog = Path.Combine(root, "wavs.log");
            var playerLog = Path.Combine(root, "player.log");
            Environment.SetEnvironmentVariable("LEITOREPUB_WAV_LOG", wavLog);
            Environment.SetEnvironmentVariable("LEITOREPUB_PLAYER_LOG", playerLog);
            Environment.SetEnvironmentVariable("LEITOREPUB_AUDIO_PLAYER", "/bin/sh " + player);

            var voice = NeuralVoiceCatalog.ParsePiperVoice(
                "/fake/pt_BR-faber-medium.onnx",
                "{\"language\":{\"code\":\"pt_BR\"},\"num_speakers\":1}")!;
            var installations = new NeuralInstallations
            {
                Root = root,
                Piper = new PiperInstall
                {
                    PythonPath = "/bin/sh",
                    WorkerScript = worker,
                    VoicesDirectory = root,
                    Voices = new List<PiperVoiceModel>
                    {
                        new() { Voice = voice, ModelPath = "/fake/pt_BR-faber-medium.onnx" }
                    }
                }
            };

            tts = new TtsService("/tmp/leitor-epub-socket-inexistente-neural.sock", installations);
            Assert.True(tts.StartReading(
                new List<string> { "Primeira frase.", "Segunda frase.", "Terceira frase." }, 0));

            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < deadline)
            {
                if (File.Exists(playerLog) && File.ReadAllLines(playerLog).Length >= 1 &&
                    File.Exists(wavLog) && File.ReadAllLines(wavLog).Length >= 2)
                    break;
                await Task.Delay(30);
            }

            Assert.True(File.Exists(playerLog) && File.ReadAllLines(playerLog).Length >= 1,
                "O reprodutor deveria estar tocando antes de parar.");
            var wavs = File.ReadAllLines(wavLog);
            Assert.True(wavs.Length >= 2, "A pré-síntese deveria ter gerado áudios além do primeiro.");
            Assert.Contains(wavs, w => File.Exists(w));

            tts.Stop();
            Assert.False(tts.IsPlaying);

            await Task.Delay(500);

            foreach (var wav in wavs)
                Assert.False(File.Exists(wav), "WAV temporário não foi removido: " + wav);
            Assert.Single(File.ReadAllLines(playerLog));
            Assert.True(string.IsNullOrEmpty(tts.PlaybackError), tts.PlaybackError);
        }
        finally
        {
            RestoreEnv("LEITOREPUB_AUDIO_PLAYER", oldPlayer);
            RestoreEnv("LEITOREPUB_WAV_LOG", oldWavLog);
            RestoreEnv("LEITOREPUB_PLAYER_LOG", oldPlayerLog);
            try { tts?.Cleanup(); } catch { }
            try { Directory.Delete(root, true); } catch { }
        }
    }
}
