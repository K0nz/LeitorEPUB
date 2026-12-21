using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Speech.Synthesis;
using System.Threading;
using System.Threading.Tasks;
using LeitorEPUB.Helpers;
using LeitorEPUB.Models;

namespace LeitorEPUB.Services;

/// <summary>
/// Pedido de decisão quando a leitura encontra uma nota e a opção
/// "parar nas notas" está ligada.
/// </summary>
public sealed class NotePromptEventArgs : EventArgs
{
    public NotePromptEventArgs(int paragraphIndex, string noteText)
    {
        ParagraphIndex = paragraphIndex;
        NoteText = noteText;
    }

    public int ParagraphIndex { get; }
    public string NoteText { get; }
}

/// <summary>
/// Posição da palavra que o sintetizador está falando agora. A posição já
/// está convertida para o texto do parágrafo exibido na tela.
/// </summary>
public sealed class SpeechProgressEventArgs : EventArgs
{
    public SpeechProgressEventArgs(
        int paragraphIndex, int textPosition, int characterCount, bool isNote)
    {
        ParagraphIndex = paragraphIndex;
        TextPosition = textPosition;
        CharacterCount = characterCount;
        IsNote = isNote;
    }

    public int ParagraphIndex { get; }
    public int TextPosition { get; }
    public int CharacterCount { get; }
    public bool IsNote { get; }
}

public class TtsService : IPlaybackEngine
{
    private enum EngineKind { None, Sapi, Kokoro, Piper }

    private sealed class SpeechContext
    {
        public int ParagraphIndex { get; init; }
        public int SourceStart { get; init; }
        public bool IsNote { get; init; }
        public int Session { get; init; }
    }

    private sealed class NoteWait
    {
        public TaskCompletionSource<bool> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class PendingSpeech
    {
        public TaskCompletionSource<bool> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public SpeechContext? Context { get; set; }
        public string? Error { get; set; }
        public string Text { get; set; } = string.Empty;
        public long SpokenMs { get; set; }
        public bool UseExactProgress { get; set; }
        public int ProgressStart { get; set; }
        public int ProgressLength { get; set; }
        public double ProgressBaseMs { get; set; }
        public double ProgressDurationMs { get; set; }
        public double PlaybackElapsedMs { get; set; }
    }

    private sealed class NeuralPrefetchState
    {
        public List<string> Paragraphs { get; init; } = new();
        public int PlanParagraph { get; set; }
        public IReadOnlyList<SpeechSegment>? PlanSegments { get; set; }
        public int PlanSegment { get; set; }
        public List<SpeechTextSplitter.SpeechChunk>? PlanChunks { get; set; }
        public int PlanChunk { get; set; }
        public bool Finished { get; set; }
        public Dictionary<(int Paragraph, int Segment, int Chunk), NeuralChunkJob> Jobs { get; } = new();
        public Dictionary<(int Paragraph, int Segment), bool> NoteDecisions { get; } = new();
    }

    private readonly record struct NeuralPlanItem(
        int ParagraphIndex,
        int SegmentIndex,
        int ChunkIndex,
        SpeechSegment Segment,
        SpeechTextSplitter.SpeechChunk Chunk);

    private sealed class NeuralChunkJob
    {
        public NeuralChunkJob(
            int paragraphIndex,
            int segmentIndex,
            int chunkIndex,
            SpeechTextSplitter.SpeechChunk chunk,
            Task<SynthesizedAudio> synthesis)
        {
            ParagraphIndex = paragraphIndex;
            SegmentIndex = segmentIndex;
            ChunkIndex = chunkIndex;
            Chunk = chunk;
            Synthesis = synthesis;
        }

        public int ParagraphIndex { get; }
        public int SegmentIndex { get; }
        public int ChunkIndex { get; }
        public SpeechTextSplitter.SpeechChunk Chunk { get; }
        public Task<SynthesizedAudio> Synthesis { get; }
    }

    // Mantém algumas frases já sintetizadas além da que está tocando, inclusive
    // atravessando parágrafos. Isso absorve frases mais lentas de sintetizar sem
    // abrir silêncios longos entre um trecho e outro.
    private const int NeuralPrefetchWindow = 8;

    private SpeechSynthesizer? _synthesizer;
    private EngineKind _engine = EngineKind.None;
    private EngineKind _fallbackEngine = EngineKind.None;
    private NeuralTtsClient? _kokoroClient;
    private NeuralTtsClient? _piperClient;
    private readonly Dictionary<string, string> _piperModelPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, KokoroVoiceSpec> _kokoroSpecs = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _cts;
    private Task _readingTask = Task.CompletedTask;
    private readonly object _lock = new();
    private readonly Queue<PendingSpeech> _pendingSpeech = new();
    private int _sessionId;
    private NoteWait? _noteWait;
    private PendingSpeech? _activeSpeech;
    private int _paragraphPauseMs;
    private Timer? _progressTimer;
    private int _progressBusy;

    public List<VoiceInfo> AvailableVoices { get; private set; } = new();
    public string CurrentVoice { get; private set; } = string.Empty;
    public string CurrentVoiceName { get; private set; } = string.Empty;
    public string LastVoiceError { get; private set; } = string.Empty;
    public double Speed { get; private set; } = 1.0;
    public string CurrentLanguage { get; private set; } = "pt";
    public string InitializationError { get; private set; } = string.Empty;
    public string PlaybackError { get; private set; } = string.Empty;
    public bool IsAvailable => _engine != EngineKind.None && AvailableVoices.Count > 0;
    public bool IsPlaying { get; private set; }
    public bool IsPaused { get; private set; }

    public event Action<int>? ReadingUpdate;
    public event Action? ReadingEnded;
    public event Action<string>? PlaybackFailed;
    public event Action<NotePromptEventArgs>? NotePromptRequested;
    public event Action<SpeechProgressEventArgs>? SpeechProgress;

    /// <summary>
    /// Monta os trechos de fala de um parágrafo. Quando não há plano (ou o
    /// plano falha), o parágrafo inteiro é lido como antes.
    /// </summary>
    public Func<int, IReadOnlyList<SpeechSegment>>? SegmentProvider { get; set; }

    /// <summary>
    /// Pausa curta entre um parágrafo e o seguinte, em milissegundos. Zero
    /// mantém o encadeamento contínuo das versões anteriores.
    /// </summary>
    public int ParagraphPauseMs
    {
        get => _paragraphPauseMs;
        set => _paragraphPauseMs = Math.Clamp(value, 0, 5000);
    }

    /// <summary>
    /// Quando ligado, a leitura para em cada nota e espera Enter/Esc.
    /// Desligado (padrão), a nota é lida e o texto continua sozinho.
    /// </summary>
    public bool StopAtNotes { get; set; }

    public bool IsAwaitingNote
    {
        get
        {
            lock (_lock)
                return _noteWait != null;
        }
    }

    /// <summary>
    /// Responde ao pedido de nota. true lê a nota; false segue o texto.
    /// </summary>
    public void ResolveNotePrompt(bool readNote)
    {
        NoteWait? wait;
        lock (_lock)
        {
            wait = _noteWait;
            _noteWait = null;
        }

        wait?.Completion.TrySetResult(readNote);
    }

    private static readonly Dictionary<string, string> LanguageCodes = new()
    {
        ["pt"] = "416", ["en"] = "409", ["es"] = "C0A",
        ["zh"] = "804", ["hi"] = "439", ["fr"] = "40C",
        ["ar"] = "401", ["ru"] = "419", ["de"] = "407",
        ["ja"] = "411", ["ko"] = "412", ["it"] = "410"
    };

    public TtsService() : this(null, true)
    {
    }

    internal TtsService(NeuralInstallations? installations, bool initializeSapi)
    {
        try
        {
            InitializeNeuralVoices(installations);
            if (initializeSapi)
                InitializeSapi();

            if (AvailableVoices.Count == 0)
            {
                InitializationError =
                    "Nenhuma voz disponível no Windows. Instale uma voz SAPI ou as vozes neurais Kokoro/Piper.";
                DisposeSynthesizer();
                _engine = EngineKind.None;
                return;
            }

            _progressTimer ??= new Timer(OnProgressTick, null, 100, 100);
            var first = AvailableVoices[0];
            _engine = EngineForVoice(first.Name);
            CurrentVoiceName = first.Name;
            CurrentVoice = VoiceLabel(first);
            if (_engine == EngineKind.Sapi && _synthesizer != null)
            {
                try { _synthesizer.SelectVoice(first.Name); } catch { }
            }
        }
        catch (Exception ex)
        {
            InitializationError = ex.Message;
            DisposeSynthesizer();
            _engine = EngineKind.None;
            AvailableVoices.Clear();
        }
    }

    private void InitializeNeuralVoices(NeuralInstallations? installations = null)
    {
        if (installations == null)
        {
            try
            {
                installations = NeuralInstallations.Discover();
            }
            catch
            {
                return;
            }
        }

        var voices = new List<VoiceInfo>();

        if (installations.Kokoro != null)
        {
            _kokoroClient = new NeuralTtsClient(
                NeuralBackend.Kokoro,
                installations.Kokoro.PythonPath,
                installations.Kokoro.WorkerScript,
                installations.Kokoro.ModelPath,
                installations.Kokoro.VoicesPath);

            foreach (var spec in NeuralVoiceCatalog.Kokoro)
            {
                if (!_kokoroSpecs.ContainsKey(spec.Name))
                    _kokoroSpecs[spec.Name] = spec;
                voices.Add(new VoiceInfo
                {
                    Name = spec.Name,
                    Description = spec.Description,
                    Culture = spec.Culture,
                    Gender = spec.Gender,
                    LanguageTag = spec.LanguageTag,
                    Enabled = true
                });
            }
        }

        if (installations.Piper != null)
        {
            _piperClient = new NeuralTtsClient(
                NeuralBackend.Piper,
                installations.Piper.PythonPath,
                installations.Piper.WorkerScript);

            foreach (var model in installations.Piper.Voices)
            {
                _piperModelPaths[model.Voice.Name] = model.ModelPath;
                voices.Add(model.Voice);
            }
        }

        if (voices.Count > 0)
            AvailableVoices = voices;
    }

    private void InitializeSapi()
    {
        SpeechSynthesizer? synthesizer = null;
        try
        {
            synthesizer = new SpeechSynthesizer();
            try { synthesizer.SetOutputToDefaultAudioDevice(); } catch { }

            var installed = synthesizer.GetInstalledVoices()
                .Where(v => v != null && v.Enabled && v.VoiceInfo != null)
                .Select(v => v.VoiceInfo)
                .ToList();

            if (installed.Count == 0)
            {
                try { synthesizer.Dispose(); } catch { }
                return;
            }

            var wrappers = installed.Select(ConvertSapiVoice).ToList();
            synthesizer.SpeakCompleted += OnSpeakCompleted;
            synthesizer.SpeakProgress += OnSpeakProgress;
            try { synthesizer.SelectVoice(installed[0].Name); } catch { }

            _synthesizer = synthesizer;
            _fallbackEngine = EngineKind.Sapi;

            var merged = AvailableVoices.ToList();
            var seen = new HashSet<string>(merged.Select(v => v.Name), StringComparer.OrdinalIgnoreCase);
            foreach (var voice in wrappers)
            {
                if (seen.Add(voice.Name))
                    merged.Add(voice);
            }
            AvailableVoices = merged;
        }
        catch (Exception ex)
        {
            InitializationError = ex.Message;
            try
            {
                if (synthesizer != null)
                {
                    synthesizer.SpeakCompleted -= OnSpeakCompleted;
                    synthesizer.SpeakProgress -= OnSpeakProgress;
                    synthesizer.Dispose();
                }
            }
            catch { }
            _synthesizer = null;
            _fallbackEngine = EngineKind.None;
        }
    }

    private static VoiceInfo ConvertSapiVoice(System.Speech.Synthesis.VoiceInfo voice)
    {
        var gender = voice.Gender switch
        {
            System.Speech.Synthesis.VoiceGender.Female => VoiceGender.Female,
            System.Speech.Synthesis.VoiceGender.Male => VoiceGender.Male,
            System.Speech.Synthesis.VoiceGender.Neutral => VoiceGender.Neutral,
            _ => VoiceGender.NotSet
        };
        var culture = voice.Culture ?? CultureInfo.InvariantCulture;
        return new VoiceInfo
        {
            Name = voice.Name ?? string.Empty,
            Description = voice.Description ?? string.Empty,
            Culture = culture,
            Gender = gender,
            LanguageTag = culture.Name,
            Enabled = true
        };
    }

    private EngineKind EngineForVoice(string? voiceName)
    {
        if (string.IsNullOrWhiteSpace(voiceName))
            return EngineKind.None;
        if (_kokoroClient != null && _kokoroSpecs.ContainsKey(voiceName))
            return EngineKind.Kokoro;
        if (_piperClient != null && _piperModelPaths.ContainsKey(voiceName))
            return EngineKind.Piper;
        if (_fallbackEngine == EngineKind.Sapi && _synthesizer != null &&
            AvailableVoices.Any(v =>
                !NeuralVoiceCatalog.IsNeuralVoice(v.Name) &&
                string.Equals(v.Name, voiceName, StringComparison.OrdinalIgnoreCase)))
        {
            return EngineKind.Sapi;
        }
        return EngineKind.None;
    }

    private NeuralTtsClient? NeuralClientFor(EngineKind kind)
    {
        return kind switch
        {
            EngineKind.Kokoro => _kokoroClient,
            EngineKind.Piper => _piperClient,
            _ => null
        };
    }

    /// <summary>Indica se alguma voz neural (Piper ou Kokoro) está instalada.</summary>
    public bool HasNeuralVoices => _kokoroClient != null || _piperClient != null;

    public bool IsNeuralVoiceReference(string? voiceReference)
    {
        var voice = FindVoiceByReference(voiceReference);
        if (voice == null)
            return false;
        var kind = EngineForVoice(voice.Name);
        return kind is EngineKind.Kokoro or EngineKind.Piper;
    }

    private VoiceInfo? FindVoiceByReference(string? voiceReference)
    {
        if (string.IsNullOrWhiteSpace(voiceReference))
            return null;

        return AvailableVoices.FirstOrDefault(v =>
            string.Equals(v.Name, voiceReference, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(v.Description, voiceReference, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(VoiceHelper.GetLabel(v), voiceReference, StringComparison.OrdinalIgnoreCase));
    }

    public bool StartReading(List<string> paragraphs, int startIndex, bool startPaused = false)
    {
        if (!IsAvailable || paragraphs == null || paragraphs.Count == 0)
            return false;

        startIndex = Math.Clamp(startIndex, 0, paragraphs.Count - 1);

        var oldTask = _readingTask;
        _cts?.Cancel();
        CancelSpeech();
        ClearNoteWait();

        var cts = new CancellationTokenSource();
        _cts = cts;
        var session = Interlocked.Increment(ref _sessionId);

        IsPlaying = true;
        IsPaused = startPaused;
        PlaybackError = string.Empty;

        _readingTask = Task.Run(async () =>
        {
            // A tarefa antiga pode estar terminando de cancelar a fala; esperar
            // por ela aqui, fora da thread da interface, evita sobreposição.
            try { await oldTask.ConfigureAwait(false); } catch { }

            if (cts.IsCancellationRequested || session != _sessionId)
                return;

            if (_engine is EngineKind.Kokoro or EngineKind.Piper)
                await ReadNeuralAsync(paragraphs, startIndex, cts.Token, session).ConfigureAwait(false);
            else
                await ReadAsync(paragraphs, startIndex, cts.Token, session).ConfigureAwait(false);
        });

        return true;
    }

    private async Task ReadAsync(List<string> paragraphs, int startIndex, CancellationToken ct, int session)
    {
        var index = startIndex;
        var completed = false;

        try
        {
            while (index < paragraphs.Count)
            {
                ct.ThrowIfCancellationRequested();

                while (IsPaused && !ct.IsCancellationRequested)
                    await Task.Delay(50, ct).ConfigureAwait(false);

                ct.ThrowIfCancellationRequested();

                RaiseUpdate(index, session);

                var segments = BuildSpeechSegments(paragraphs, index);
                foreach (var segment in segments)
                {
                    ct.ThrowIfCancellationRequested();

                    while (IsPaused && !ct.IsCancellationRequested)
                        await Task.Delay(50, ct).ConfigureAwait(false);

                    ct.ThrowIfCancellationRequested();

                    if (segment.IsNote &&
                        StopAtNotes &&
                        !string.IsNullOrWhiteSpace(segment.Text))
                    {
                        var readNote = await WaitForNoteChoiceAsync(
                            index, segment.Text, session, ct).ConfigureAwait(false);
                        if (!readNote)
                            continue;
                    }

                    if (!string.IsNullOrWhiteSpace(segment.Text))
                    {
                        await SpeakAsync(
                            segment.Text,
                            index,
                            segment.SourceStart,
                            segment.IsNote,
                            session,
                            ct).ConfigureAwait(false);
                    }
                }

                if (index < paragraphs.Count - 1 && ParagraphPauseMs > 0)
                    await Task.Delay(ParagraphPauseMs, ct).ConfigureAwait(false);

                index++;
            }

            completed = index >= paragraphs.Count;
        }
        catch (OperationCanceledException)
        {
            // Parada normal solicitada pelo usuário.
        }
        catch (Exception ex)
        {
            PlaybackError = ex.Message;
            RaisePlaybackFailed(ex.Message);
        }
        finally
        {
            if (session == _sessionId)
            {
                IsPlaying = false;
                IsPaused = false;
            }
        }

        if (completed && session == _sessionId && !ct.IsCancellationRequested)
            RaiseEnded(session);
    }

    private IReadOnlyList<SpeechSegment> BuildSpeechSegments(
        List<string> paragraphs, int index)
    {
        try
        {
            var plan = SegmentProvider?.Invoke(index);
            if (plan != null && plan.Count > 0)
                return plan;
        }
        catch (Exception ex)
        {
            Debug.WriteLine(
                "Falha ao montar os trechos de fala: " + ex.Message);
        }

        var text = index >= 0 && index < paragraphs.Count
            ? paragraphs[index]
            : string.Empty;
        return new[]
        {
            new SpeechSegment
            {
                Text = text,
                SourceStart = 0,
                SourceLength = text.Length
            }
        };
    }

    private async Task<bool> WaitForNoteChoiceAsync(
        int paragraphIndex, string noteText, int session, CancellationToken ct)
    {
        var wait = new NoteWait();
        lock (_lock)
            _noteWait = wait;

        if (!RaiseNotePrompt(paragraphIndex, noteText, session))
        {
            // Sem interface para perguntar: segue o comportamento
            // automático e lê a nota.
            lock (_lock)
            {
                if (ReferenceEquals(_noteWait, wait))
                    _noteWait = null;
            }
            return true;
        }

        using var registration = ct.Register(() => wait.Completion.TrySetCanceled(ct));
        try
        {
            return await wait.Completion.Task.ConfigureAwait(false);
        }
        finally
        {
            lock (_lock)
            {
                if (ReferenceEquals(_noteWait, wait))
                    _noteWait = null;
            }
        }
    }

    private void ClearNoteWait()
    {
        NoteWait? wait;
        lock (_lock)
        {
            wait = _noteWait;
            _noteWait = null;
        }

        wait?.Completion.TrySetCanceled();
    }

    // ------------------------------------------------------------------
    // Vozes neurais: síntese antecipada entre frases e parágrafos
    // ------------------------------------------------------------------

    private async Task ReadNeuralAsync(
        List<string> paragraphs,
        int startIndex,
        CancellationToken ct,
        int session)
    {
        var index = startIndex;
        var completed = false;
        var client = NeuralClientFor(_engine);
        NeuralPrefetchState? prefetch = null;

        try
        {
            if (client == null)
                throw new InvalidOperationException("Motor de voz neural indisponível.");

            var voiceName = CurrentVoiceName;
            KokoroVoiceSpec? kokoroSpec = null;
            string? modelPath = null;
            if (_engine == EngineKind.Kokoro)
            {
                if (!_kokoroSpecs.TryGetValue(voiceName, out kokoroSpec))
                    throw new InvalidOperationException("A voz Kokoro selecionada não está no catálogo.");
            }
            else if (!_piperModelPaths.TryGetValue(voiceName, out modelPath))
            {
                throw new InvalidOperationException("O modelo da voz Piper selecionada não foi encontrado.");
            }

            prefetch = new NeuralPrefetchState
            {
                Paragraphs = paragraphs,
                PlanParagraph = startIndex
            };

            while (index < paragraphs.Count)
            {
                ct.ThrowIfCancellationRequested();
                await WaitWhilePausedAsync(ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                RaiseUpdate(index, session);

                var segments = BuildSpeechSegments(paragraphs, index);
                for (var segmentIndex = 0; segmentIndex < segments.Count; segmentIndex++)
                {
                    ct.ThrowIfCancellationRequested();
                    await WaitWhilePausedAsync(ct).ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();

                    var segment = segments[segmentIndex];
                    if (segment.IsNote && StopAtNotes && !string.IsNullOrWhiteSpace(segment.Text))
                    {
                        var readNote = await WaitForNoteChoiceAsync(
                            index, segment.Text, session, ct).ConfigureAwait(false);
                        // A decisão também libera (ou pula) a pré-síntese do trecho.
                        prefetch.NoteDecisions[(index, segmentIndex)] = readNote;
                        if (!readNote)
                            continue;
                    }

                    if (string.IsNullOrWhiteSpace(segment.Text))
                        continue;

                    var chunks = SpeechTextSplitter.Split(segment.Text);
                    if (chunks.Count == 0)
                        continue;

                    await SpeakNeuralSegmentAsync(
                        prefetch, client, kokoroSpec, modelPath,
                        index, segmentIndex, segment, chunks, session, ct).ConfigureAwait(false);
                }

                // A pausa opcional entre parágrafos acontece com a pré-síntese
                // do próximo trecho já em andamento, para não somar latência.
                if (index < paragraphs.Count - 1 && ParagraphPauseMs > 0)
                    await Task.Delay(ParagraphPauseMs, ct).ConfigureAwait(false);

                index++;
            }

            completed = index >= paragraphs.Count;
        }
        catch (OperationCanceledException)
        {
            // Parada normal solicitada pelo usuário.
        }
        catch (Exception ex)
        {
            PlaybackError = ex.Message;
            if (session == _sessionId && client != null)
            {
                try { client.CancelAll(); } catch { }
            }
            RaisePlaybackFailed(ex.Message);
        }
        finally
        {
            if (prefetch != null)
                DiscardNeuralJobs(prefetch);
            if (session == _sessionId)
            {
                IsPlaying = false;
                IsPaused = false;
            }
        }

        if (completed && session == _sessionId && !ct.IsCancellationRequested)
            RaiseEnded(session);
    }

    private async Task SpeakNeuralSegmentAsync(
        NeuralPrefetchState prefetch,
        NeuralTtsClient client,
        KokoroVoiceSpec? kokoroSpec,
        string? modelPath,
        int paragraphIndex,
        int segmentIndex,
        SpeechSegment segment,
        List<SpeechTextSplitter.SpeechChunk> chunks,
        int session,
        CancellationToken ct)
    {
        var request = new PendingSpeech
        {
            Text = segment.Text,
            Context = new SpeechContext
            {
                ParagraphIndex = paragraphIndex,
                SourceStart = segment.SourceStart,
                IsNote = segment.IsNote,
                Session = session
            },
            UseExactProgress = true
        };

        ct.ThrowIfCancellationRequested();
        lock (_lock)
        {
            _activeSpeech = request;
        }

        try
        {
            for (var chunkIndex = 0; chunkIndex < chunks.Count; chunkIndex++)
            {
                ct.ThrowIfCancellationRequested();
                await WaitWhilePausedAsync(ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();

                ScheduleNeuralAhead(prefetch, client, kokoroSpec, modelPath, ct);
                var key = (paragraphIndex, segmentIndex, chunkIndex);
                if (!prefetch.Jobs.TryGetValue(key, out var job))
                {
                    // Defensivo: se o planejador parou antes deste trecho, agenda
                    // o pedido atual diretamente para não interromper a fala.
                    job = CreateNeuralJob(prefetch, client, kokoroSpec, modelPath,
                        paragraphIndex, segmentIndex, chunkIndex, chunks[chunkIndex], ct);
                }

                SynthesizedAudio audio;
                try
                {
                    audio = await job.Synthesis.WaitAsync(ct).ConfigureAwait(false);
                }
                finally
                {
                    prefetch.Jobs.Remove(key);
                }

                // Mantém o worker abastecido enquanto o áudio atual toca.
                ScheduleNeuralAhead(prefetch, client, kokoroSpec, modelPath, ct);

                try
                {
                    long baseMs;
                    lock (_lock)
                    {
                        baseMs = request.SpokenMs;
                        request.ProgressStart = job.Chunk.Start;
                        request.ProgressLength = job.Chunk.Length;
                        request.ProgressBaseMs = baseMs;
                        request.ProgressDurationMs = audio.DurationMs;
                        request.PlaybackElapsedMs = 0;
                    }

                    await WaitWhilePausedAsync(ct).ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();
                    await client.PlayAsync(audio.Path, ct).ConfigureAwait(false);

                    lock (_lock)
                    {
                        request.SpokenMs = Math.Max(
                            request.SpokenMs,
                            (long)Math.Round(baseMs + audio.DurationMs));
                        request.ProgressDurationMs = 0;
                        request.PlaybackElapsedMs = 0;
                    }
                }
                finally
                {
                    TryDeleteFile(audio.Path);
                }
            }
        }
        finally
        {
            lock (_lock)
            {
                if (ReferenceEquals(_activeSpeech, request))
                    _activeSpeech = null;
            }
        }
    }

    private void ScheduleNeuralAhead(
        NeuralPrefetchState prefetch,
        NeuralTtsClient client,
        KokoroVoiceSpec? kokoroSpec,
        string? modelPath,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        while (!prefetch.Finished && prefetch.Jobs.Count < NeuralPrefetchWindow)
        {
            if (!TryGetNextNeuralPlanItem(prefetch, out var item))
                break;

            var key = (item.ParagraphIndex, item.SegmentIndex, item.ChunkIndex);
            if (prefetch.Jobs.ContainsKey(key))
                continue;

            CreateNeuralJob(prefetch, client, kokoroSpec, modelPath,
                item.ParagraphIndex, item.SegmentIndex, item.ChunkIndex, item.Chunk, ct);
        }
    }

    private NeuralChunkJob CreateNeuralJob(
        NeuralPrefetchState prefetch,
        NeuralTtsClient client,
        KokoroVoiceSpec? kokoroSpec,
        string? modelPath,
        int paragraphIndex,
        int segmentIndex,
        int chunkIndex,
        SpeechTextSplitter.SpeechChunk chunk,
        CancellationToken ct)
    {
        var synthesis = client.SynthesizeAsync(
            chunk.Text,
            kokoroSpec?.EngineVoice,
            kokoroSpec?.WorkerLang,
            modelPath,
            Speed,
            ct);
        ObserveTaskFault(synthesis);
        var job = new NeuralChunkJob(paragraphIndex, segmentIndex, chunkIndex, chunk, synthesis);
        prefetch.Jobs[(paragraphIndex, segmentIndex, chunkIndex)] = job;
        return job;
    }

    private bool TryGetNextNeuralPlanItem(
        NeuralPrefetchState prefetch,
        out NeuralPlanItem item)
    {
        item = default;
        while (!prefetch.Finished)
        {
            if (prefetch.PlanSegments == null)
            {
                if (prefetch.PlanParagraph >= prefetch.Paragraphs.Count)
                {
                    prefetch.Finished = true;
                    return false;
                }
                prefetch.PlanSegments = BuildSpeechSegments(prefetch.Paragraphs, prefetch.PlanParagraph);
                prefetch.PlanSegment = 0;
                prefetch.PlanChunks = null;
                prefetch.PlanChunk = 0;
            }

            if (prefetch.PlanSegment >= prefetch.PlanSegments.Count)
            {
                prefetch.PlanParagraph++;
                prefetch.PlanSegments = null;
                continue;
            }

            var segment = prefetch.PlanSegments[prefetch.PlanSegment];
            var segmentKey = (prefetch.PlanParagraph, prefetch.PlanSegment);
            if (segment.IsNote && StopAtNotes)
            {
                if (!prefetch.NoteDecisions.TryGetValue(segmentKey, out var readNote))
                    return false; // aguarda a escolha do usuário antes de sintetizar a nota
                if (!readNote)
                {
                    prefetch.PlanSegment++;
                    prefetch.PlanChunks = null;
                    prefetch.PlanChunk = 0;
                    continue;
                }
            }

            if (string.IsNullOrWhiteSpace(segment.Text))
            {
                prefetch.PlanSegment++;
                prefetch.PlanChunks = null;
                prefetch.PlanChunk = 0;
                continue;
            }

            if (prefetch.PlanChunks == null)
            {
                prefetch.PlanChunks = SpeechTextSplitter.Split(segment.Text);
                prefetch.PlanChunk = 0;
            }

            if (prefetch.PlanChunk >= prefetch.PlanChunks.Count)
            {
                prefetch.PlanSegment++;
                prefetch.PlanChunks = null;
                prefetch.PlanChunk = 0;
                continue;
            }

            var chunkIndex = prefetch.PlanChunk++;
            item = new NeuralPlanItem(
                prefetch.PlanParagraph,
                prefetch.PlanSegment,
                chunkIndex,
                segment,
                prefetch.PlanChunks[chunkIndex]);
            return true;
        }

        return false;
    }

    private static void ObserveTaskFault(Task task)
    {
        _ = task.ContinueWith(
            t => _ = t.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private static void DiscardNeuralJobs(NeuralPrefetchState prefetch)
    {
        foreach (var job in prefetch.Jobs.Values)
        {
            var task = job.Synthesis;
            if (task.IsCompleted)
            {
                _ = task.Exception;
                if (task.Status == TaskStatus.RanToCompletion)
                    TryDeleteFile(task.Result.Path);
            }
            else
            {
                _ = task.ContinueWith(
                    t =>
                    {
                        _ = t.Exception;
                        if (t.Status == TaskStatus.RanToCompletion)
                            TryDeleteFile(t.Result.Path);
                    },
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
        }
        prefetch.Jobs.Clear();
    }

    private async Task WaitWhilePausedAsync(CancellationToken ct)
    {
        while (IsPaused && !ct.IsCancellationRequested)
            await Task.Delay(40, ct).ConfigureAwait(false);
    }

    private static void TryDeleteFile(string? path)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                File.Delete(path);
        }
        catch { }
    }

    // ------------------------------------------------------------------
    // Fala SAPI (vozes do Windows)
    // ------------------------------------------------------------------

    /// <summary>
    /// Um único handler para todas as falas. O SpeechSynthesizer conclui os
    /// pedidos na ordem em que foram enfileirados, então a fila mantém cada
    /// espera ligada à fala correta mesmo quando um clique em Anterior/Próximo
    /// cancela a fala anterior no meio.
    /// </summary>
    private void OnSpeakCompleted(object? sender, SpeakCompletedEventArgs e)
    {
        PendingSpeech? request = null;

        lock (_lock)
        {
            if (_pendingSpeech.Count > 0)
                request = _pendingSpeech.Dequeue();

            if (request != null && ReferenceEquals(_activeSpeech, request))
                _activeSpeech = null;
        }

        if (request == null)
            return;

        if (e.Error != null)
            request.Error = e.Error.Message;

        request.Completion.TrySetResult(true);
    }

    /// <summary>
    /// O Windows informa a posição de cada palavra durante a fala. O evento
    /// é filtrado pela sessão para que uma fala cancelada não mova o
    /// destaque da leitura nova.
    /// </summary>
    private void OnSpeakProgress(object? sender, SpeakProgressEventArgs e)
    {
        SpeechContext? context;
        lock (_lock)
        {
            context = _activeSpeech?.Context;
        }

        if (context == null || context.IsNote || context.SourceStart < 0)
            return;

        if (context.Session != _sessionId || !IsPlaying)
            return;

        var position = context.SourceStart + Math.Max(0, e.CharacterPosition);
        var count = Math.Max(1, e.CharacterCount);

        RaiseSpeechProgress(
            new SpeechProgressEventArgs(
                context.ParagraphIndex, position, count, context.IsNote),
            context.Session);
    }

    private async Task SpeakAsync(
        string text,
        int paragraphIndex,
        int sourceStart,
        bool isNote,
        int session,
        CancellationToken ct)
    {
        var request = new PendingSpeech
        {
            Text = text,
            Context = new SpeechContext
            {
                ParagraphIndex = paragraphIndex,
                SourceStart = sourceStart,
                IsNote = isNote,
                Session = session
            }
        };

        using var registration = ct.Register(() =>
        {
            lock (_lock)
            {
                try { _synthesizer?.Resume(); } catch { }
                try { _synthesizer?.SpeakAsyncCancelAll(); } catch { }
            }

            // Libera a tarefa na hora; o evento de conclusão da fala antiga
            // ainda chega e apenas remove o pedido já cancelado da fila.
            request.Completion.TrySetCanceled(ct);
        });

        lock (_lock)
        {
            if (ct.IsCancellationRequested || _synthesizer == null)
            {
                request.Completion.TrySetCanceled(ct);
            }
            else
            {
                _synthesizer.Rate = RateFromSpeed(Speed);
                _activeSpeech = request;
                _pendingSpeech.Enqueue(request);

                try
                {
                    _synthesizer.SpeakAsync(text);
                }
                catch
                {
                    if (ReferenceEquals(_activeSpeech, request))
                        _activeSpeech = null;
                    RemovePending(request);
                    throw;
                }
            }
        }

        if (IsPaused)
        {
            lock (_lock)
            {
                try { _synthesizer?.Pause(); } catch { }
            }
        }

        try
        {
            // O limite é apenas uma rede de segurança contra um sintetizador
            // que nunca dispare SpeakCompleted; o cancelamento continua imediato.
            await request.Completion.Task
                .WaitAsync(TimeSpan.FromMinutes(10), ct)
                .ConfigureAwait(false);
        }
        finally
        {
            lock (_lock)
            {
                if (ReferenceEquals(_activeSpeech, request))
                    _activeSpeech = null;
            }
        }

        if (request.Error != null)
            throw new InvalidOperationException(request.Error);
    }

    private void RemovePending(PendingSpeech request)
    {
        lock (_lock)
        {
            if (_pendingSpeech.Count == 0)
                return;

            var items = _pendingSpeech.ToArray();
            _pendingSpeech.Clear();

            foreach (var item in items)
            {
                if (!ReferenceEquals(item, request))
                    _pendingSpeech.Enqueue(item);
            }
        }
    }

    public void Pause()
    {
        if (!IsPlaying || IsPaused)
            return;

        IsPaused = true;
        if (_engine == EngineKind.Sapi)
        {
            lock (_lock)
            {
                try { _synthesizer?.Pause(); } catch { }
            }
        }
        else if (_engine is EngineKind.Kokoro or EngineKind.Piper)
        {
            NeuralClientFor(_engine)?.PausePlayback();
        }
    }

    public void Resume()
    {
        if (!IsPlaying || !IsPaused)
            return;

        IsPaused = false;
        if (_engine == EngineKind.Sapi)
        {
            lock (_lock)
            {
                try { _synthesizer?.Resume(); } catch { }
            }
        }
        else if (_engine is EngineKind.Kokoro or EngineKind.Piper)
        {
            NeuralClientFor(_engine)?.ResumePlayback();
        }
    }

    public void Stop()
    {
        // Retomar antes de cancelar garante que o SpeakCompleted da fala
        // pausada seja disparado; sem isso a tarefa antiga podia ficar
        // esperando para sempre e a próxima leitura nunca começava.
        IsPaused = false;
        _cts?.Cancel();
        CancelSpeech();
        ClearNoteWait();
        IsPlaying = false;
    }

    /// <summary>
    /// Ativa exatamente a voz pedida. Se o Windows recusar, devolve false e
    /// mantém a voz anterior; nunca troca silenciosamente por outra.
    /// </summary>
    public bool SetVoice(VoiceInfo voiceInfo)
    {
        if (voiceInfo == null)
            return false;

        var voiceName = ResolveVoiceName(voiceInfo);
        if (string.IsNullOrEmpty(voiceName))
        {
            LastVoiceError = "A voz não possui um nome válido.";
            return false;
        }

        var targetEngine = EngineForVoice(voiceName);
        if (targetEngine == EngineKind.None)
        {
            LastVoiceError = "A voz selecionada não está disponível: " + voiceName;
            return false;
        }

        CancelSpeech();

        // Ao trocar de motor, libera o worker neural que não será mais usado
        // (ele volta a carregar sob demanda se a voz for escolhida de novo).
        if (targetEngine != EngineKind.Kokoro)
            _kokoroClient?.CancelAll();
        if (targetEngine != EngineKind.Piper)
            _piperClient?.CancelAll();

        var active = AvailableVoices.FirstOrDefault(v =>
            string.Equals(v.Name, voiceName, StringComparison.OrdinalIgnoreCase));

        if (targetEngine == EngineKind.Sapi)
        {
            if (_synthesizer == null)
            {
                LastVoiceError = "O sintetizador SAPI do Windows não está disponível.";
                return false;
            }

            try
            {
                _synthesizer.SelectVoice(voiceName);
            }
            catch (Exception ex)
            {
                LastVoiceError = ex.Message;
                return false;
            }
        }

        _engine = targetEngine;
        CurrentVoiceName = voiceName;
        CurrentVoice = VoiceLabel(active ?? voiceInfo);
        LastVoiceError = string.Empty;
        return true;
    }

    private string? ResolveVoiceName(VoiceInfo voiceInfo)
    {
        if (!string.IsNullOrWhiteSpace(voiceInfo.Name))
            return voiceInfo.Name;

        var match = AvailableVoices.FirstOrDefault(v =>
            !string.IsNullOrWhiteSpace(v.Name) &&
            string.Equals(v.Description, voiceInfo.Description, StringComparison.Ordinal));
        return match?.Name;
    }

    public bool SetVoiceByDescription(string description)
    {
        var voice = FindVoiceByReference(description);
        return voice != null && SetVoice(voice);
    }

    public string? SelectVoiceForLanguage(string languageCode)
    {
        if (AvailableVoices.Count == 0)
            return null;

        // Tenta todas as vozes do idioma. Assim uma voz quebrada do Windows
        // não impede o aplicativo de usar outra voz compatível.
        foreach (var voice in FindVoicesForLanguage(languageCode))
        {
            if (!SetVoice(voice))
                continue;

            CurrentLanguage = languageCode;
            return CurrentVoice;
        }

        return null;
    }

    private List<VoiceInfo> FindVoicesForLanguage(string languageCode)
    {
        if (string.IsNullOrWhiteSpace(languageCode))
            return new List<VoiceInfo>();

        var code = languageCode.Equals("jp", StringComparison.OrdinalIgnoreCase)
            ? "ja"
            : languageCode;

        var matching = AvailableVoices
            .Where(v =>
                string.Equals(v.TwoLetterLanguage, code, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(v.Culture.TwoLetterISOLanguageName, code,
                    StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (matching.Count == 0 && LanguageCodes.TryGetValue(code, out var lcid))
        {
            matching = AvailableVoices
                .Where(v => string.Equals(v.Culture.LCID.ToString("X"), lcid,
                    StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        if (matching.Count == 0)
            return matching;

        var neural = matching
            .Where(v => NeuralVoiceCatalog.IsNeuralVoice(v.Name))
            .ToList();
        var sapi = matching
            .Where(v => !NeuralVoiceCatalog.IsNeuralVoice(v.Name))
            .ToList();

        var female = sapi.FirstOrDefault(v =>
            v.Gender == VoiceGender.Female ||
            (v.Description?.Contains("Maria", StringComparison.OrdinalIgnoreCase) ?? false) ||
            (v.Name?.Contains("Zira", StringComparison.OrdinalIgnoreCase) ?? false) ||
            (v.Description?.Contains("Let", StringComparison.OrdinalIgnoreCase) ?? false) ||
            (v.Name?.Contains("Let", StringComparison.OrdinalIgnoreCase) ?? false));

        if (female != null)
        {
            sapi = new[] { female }
                .Concat(sapi.Where(v => !ReferenceEquals(v, female)))
                .ToList();
        }

        return neural.Concat(sapi).ToList();
    }

    public string GetCurrentVoiceLanguageCode()
    {
        var voice = AvailableVoices.FirstOrDefault(v =>
            string.Equals(v.Name, CurrentVoiceName, StringComparison.OrdinalIgnoreCase))
            ?? AvailableVoices.FirstOrDefault(v => VoiceLabel(v) == CurrentVoice);

        if (voice == null)
            return "en";

        return voice.TwoLetterLanguage;
    }

    public string GetCurrentVoiceLanguageName()
    {
        var code = GetCurrentVoiceLanguageCode();
        return code switch
        {
            "pt" => "Português", "en" => "English", "es" => "Español",
            "fr" => "Français", "de" => "Deutsch", "it" => "Italiano",
            "zh" => "中文", "ja" => "日本語", "ko" => "한국어",
            "ar" => "العربية", "hi" => "हिन्दी", "ru" => "Русский",
            _ => code
        };
    }

    public void SetSpeed(double speed)
    {
        Speed = Math.Max(0.25, Math.Min(3.0, speed));
        lock (_lock)
        {
            try
            {
                if (_synthesizer != null)
                    _synthesizer.Rate = RateFromSpeed(Speed);
            }
            catch { }
        }
    }

    public void Cleanup()
    {
        Stop();

        try { _kokoroClient?.Dispose(); } catch { }
        try { _piperClient?.Dispose(); } catch { }
        _kokoroClient = null;
        _piperClient = null;
        try { _progressTimer?.Dispose(); } catch { }
        _progressTimer = null;

        var task = _readingTask;
        if (task == null || task.IsCompleted)
        {
            DisposeSynthesizer();
            return;
        }

        _ = task.ContinueWith(_ => DisposeSynthesizer(), TaskScheduler.Default);
    }

    private void DisposeSynthesizer()
    {
        lock (_lock)
        {
            try
            {
                if (_synthesizer != null)
                {
                    _synthesizer.SpeakCompleted -= OnSpeakCompleted;
                    _synthesizer.SpeakProgress -= OnSpeakProgress;
                }
            }
            catch { }

            try { _synthesizer?.Dispose(); } catch { }
            _synthesizer = null;
        }
        _fallbackEngine = EngineKind.None;

        try { _cts?.Dispose(); } catch { }
        _cts = null;
    }

    private void CancelSpeech()
    {
        if (_engine == EngineKind.Sapi)
        {
            lock (_lock)
            {
                try { _synthesizer?.Resume(); } catch { }
                try { _synthesizer?.SpeakAsyncCancelAll(); } catch { }
            }
        }
        else if (_engine is EngineKind.Kokoro or EngineKind.Piper)
        {
            NeuralClientFor(_engine)?.CancelAll();
        }
    }

    // ------------------------------------------------------------------
    // Progresso das vozes neurais (estimado pela duração real do áudio)
    // ------------------------------------------------------------------

    private void OnProgressTick(object? state)
    {
        if (Interlocked.Exchange(ref _progressBusy, 1) == 1)
            return;

        try
        {
            PendingSpeech? request;
            lock (_lock)
                request = _activeSpeech;

            if (request == null || !request.UseExactProgress ||
                IsPaused || !IsPlaying || request.Context == null)
            {
                return;
            }

            var ctx = request.Context;
            if (ctx.IsNote || ctx.SourceStart < 0 || ctx.Session != _sessionId)
                return;

            var text = request.Text ?? string.Empty;
            if (text.Length == 0)
                return;

            var duration = request.ProgressDurationMs;
            if (duration <= 0 || request.ProgressLength <= 0)
                return;

            request.SpokenMs += 100;
            request.PlaybackElapsedMs = Math.Min(duration, request.PlaybackElapsedMs + 100);
            var ratio = request.PlaybackElapsedMs / duration;
            var position = request.ProgressStart + (int)(ratio * request.ProgressLength);
            var chunkEnd = request.ProgressStart + request.ProgressLength - 1;
            if (position > chunkEnd)
                position = chunkEnd;
            if (position >= text.Length)
                position = text.Length - 1;
            if (position < 0)
                return;

            // Destaca a palavra ao redor da posição estimada.
            var start = position;
            while (start > 0 && !char.IsWhiteSpace(text[start - 1]) &&
                   !char.IsPunctuation(text[start - 1]))
            {
                start--;
            }
            var end = position + 1;
            while (end < text.Length && !char.IsWhiteSpace(text[end]) &&
                   !char.IsPunctuation(text[end]))
            {
                end++;
            }

            var count = Math.Max(1, end - start);
            RaiseSpeechProgress(new SpeechProgressEventArgs(
                ctx.ParagraphIndex, ctx.SourceStart + start, count, ctx.IsNote), ctx.Session);
        }
        catch { }
        finally
        {
            Interlocked.Exchange(ref _progressBusy, 0);
        }
    }

    private void RaiseUpdate(int index, int session)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.HasShutdownStarted)
            return;

        dispatcher.BeginInvoke(new Action(() =>
        {
            // Ignora atualizações de uma leitura antiga: isso evita que um
            // clique em Anterior/Próximo seja desfeito por um evento atrasado.
            if (session == _sessionId && IsPlaying)
                ReadingUpdate?.Invoke(index);
        }));
    }

    private bool RaiseNotePrompt(int index, string noteText, int session)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.HasShutdownStarted)
            return false;

        dispatcher.BeginInvoke(new Action(() =>
        {
            if (session == _sessionId && IsPlaying)
                NotePromptRequested?.Invoke(
                    new NotePromptEventArgs(index, noteText));
        }));

        return true;
    }

    private void RaiseSpeechProgress(SpeechProgressEventArgs e, int session)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.HasShutdownStarted)
            return;

        dispatcher.BeginInvoke(new Action(() =>
        {
            if (session == _sessionId && IsPlaying)
                SpeechProgress?.Invoke(e);
        }));
    }

    private void RaiseEnded(int session)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.HasShutdownStarted)
            return;

        dispatcher.BeginInvoke(new Action(() =>
        {
            if (session == _sessionId)
                ReadingEnded?.Invoke();
        }));
    }

    private void RaisePlaybackFailed(string message)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.HasShutdownStarted)
            return;

        dispatcher.BeginInvoke(new Action(() =>
        {
            PlaybackFailed?.Invoke(message);
        }));
    }

    private static string VoiceLabel(VoiceInfo voice) =>
        VoiceHelper.GetLabel(voice);

    private static int RateFromSpeed(double speed) =>
        Math.Clamp((int)Math.Round((speed - 1) * 10), -10, 10);
}
