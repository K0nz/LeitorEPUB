using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using LeitorEPUB.Helpers;
using LeitorEPUB.Models;

namespace LeitorEPUB.Services;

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

public sealed class SpeechProgressEventArgs : EventArgs
{
    public SpeechProgressEventArgs(int paragraphIndex, int textPosition, int characterCount, bool isNote)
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

/// <summary>
/// Leitura em voz alta no Linux. Prefere vozes neurais opcionais (Piper ou
/// Kokoro) quando instaladas; usa o speech-dispatcher (protocolo SSIP) e,
/// como alternativa, o espeak-ng pela linha de comando. Mantém a mesma
/// interface pública do serviço da versão Windows.
/// </summary>
public class TtsService : IPlaybackEngine
{
    private enum EngineKind { None, Ssip, Espeak, Kokoro, Piper }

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
        public string Text { get; set; } = string.Empty;
        public int MessageId { get; set; }
        public bool MessageIdKnown { get; set; }
        public string? Error { get; set; }
        public long SpokenMs { get; set; }
        public bool ProgressStarted { get; set; }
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

    private readonly object _lock = new();
    private readonly Queue<PendingSpeech> _pendingSpeech = new();
    private readonly HashSet<int> _ignoredMessageIds = new();
    private EngineKind _engine = EngineKind.None;
    private EngineKind _fallbackEngine = EngineKind.None;
    private List<VoiceInfo> _fallbackVoices = new();
    private SsipClient? _ssip;
    private readonly string _socketOverride;
    private readonly NeuralInstallations? _neuralOverride;
    private string _espeakPath = string.Empty;
    private readonly Dictionary<string, string> _espeakVoiceCodes = new(StringComparer.OrdinalIgnoreCase);
    private Process? _espeakProcess;
    private NeuralTtsClient? _kokoroClient;
    private NeuralTtsClient? _piperClient;
    private readonly Dictionary<string, string> _piperModelPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, KokoroVoiceSpec> _kokoroSpecs = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _cts;
    private Task _readingTask = Task.CompletedTask;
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

    public Func<int, IReadOnlyList<SpeechSegment>>? SegmentProvider { get; set; }

    public int ParagraphPauseMs
    {
        get => _paragraphPauseMs;
        set => _paragraphPauseMs = Math.Clamp(value, 0, 5000);
    }

    public bool StopAtNotes { get; set; }

    public bool IsAwaitingNote
    {
        get { lock (_lock) return _noteWait != null; }
    }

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

    public TtsService() : this(Environment.GetEnvironmentVariable("LEITOREPUB_SPEECHD_SOCKET") ?? string.Empty)
    {
    }

    public TtsService(string socketPathOverride) : this(socketPathOverride, null)
    {
    }

    /// <summary>
    /// Construtor com instalações neurais explícitas (usado pelos testes para
    /// montar um catálogo isolado sem depender das pastas do usuário).
    /// </summary>
    public TtsService(string socketPathOverride, NeuralInstallations? neuralInstallations)
    {
        _socketOverride = socketPathOverride ?? string.Empty;
        _neuralOverride = neuralInstallations;
        try
        {
            InitializeNeuralVoices();
            var hasNeural = AvailableVoices.Count > 0;

            if (!TryInitializeSsip(allowAutoStart: !hasNeural))
                TryInitializeEspeak();

            MergeAvailableVoices();
            if (AvailableVoices.Count == 0)
            {
                InitializationError =
                    "Nenhum sintetizador de voz encontrado (instale as vozes neurais com instalar-voz-neural.sh ou instale speech-dispatcher/espeak-ng).";
                return;
            }

            _progressTimer ??= new Timer(OnProgressTick, null, 100, 100);
            var first = AvailableVoices[0];
            _engine = EngineForVoice(first.Name);
            CurrentVoiceName = first.Name;
            CurrentVoice = VoiceHelper.GetLabel(first);
            if (_engine == EngineKind.Ssip)
                SelectInitialSsipVoice(first);
        }
        catch (Exception ex)
        {
            InitializationError = ex.Message;
        }
    }

    private void InitializeNeuralVoices()
    {
        NeuralInstallations installations;
        try
        {
            installations = _neuralOverride ?? NeuralInstallations.Discover();
        }
        catch
        {
            return;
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

    private void MergeAvailableVoices()
    {
        if (_fallbackVoices.Count == 0)
            return;

        var merged = AvailableVoices.ToList();
        var seen = new HashSet<string>(merged.Select(v => v.Name), StringComparer.OrdinalIgnoreCase);
        foreach (var voice in _fallbackVoices)
        {
            if (seen.Add(voice.Name))
                merged.Add(voice);
        }
        AvailableVoices = merged;
    }

    private EngineKind EngineForVoice(string? voiceName)
    {
        if (string.IsNullOrWhiteSpace(voiceName))
            return EngineKind.None;
        if (_kokoroClient != null && _kokoroSpecs.ContainsKey(voiceName))
            return EngineKind.Kokoro;
        if (_piperClient != null && _piperModelPaths.ContainsKey(voiceName))
            return EngineKind.Piper;
        if (_fallbackEngine != EngineKind.None &&
            _fallbackVoices.Any(v => string.Equals(v.Name, voiceName, StringComparison.OrdinalIgnoreCase)))
            return _fallbackEngine;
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

    /// <summary>
    /// Verdadeiro quando a referência (nome, descrição ou rótulo salvo nas
    /// preferências) aponta para uma voz neural instalada.
    /// </summary>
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

    // ------------------------------------------------------------------
    // Descoberta do motor de voz
    // ------------------------------------------------------------------

    private IEnumerable<string> GetSocketCandidates()
    {
        if (!string.IsNullOrWhiteSpace(_socketOverride))
        {
            yield return _socketOverride;
            yield break;
        }

        var env = Environment.GetEnvironmentVariable("LEITOREPUB_SPEECHD_SOCKET");
        if (!string.IsNullOrWhiteSpace(env))
        {
            yield return env;
            yield break;
        }

        var runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        if (!string.IsNullOrWhiteSpace(runtime))
            yield return Path.Combine(runtime, "speech-dispatcher", "speechd.sock");

        yield return Path.Combine(Path.GetTempPath(), "speech-dispatcher", "speechd.sock");
        yield return $"/run/user/{Environment.GetEnvironmentVariable("UID") ?? "1000"}/speechd.sock";

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(home))
            yield return Path.Combine(home, ".local", "ttsroot", "run", "speechd.sock");
    }

    private bool TryInitializeSsip(bool allowAutoStart = true)
    {
        SsipClient? client = null;
        var candidates = GetSocketCandidates().Distinct().ToList();
        var tried = false;

        foreach (var candidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate))
                continue;

            if (!File.Exists(candidate))
                continue;

            tried = true;
            try
            {
                client = SsipClient.Connect(candidate, 1500);
                break;
            }
            catch
            {
                // Tenta o próximo soquete.
            }
        }

        if (client == null && !tried && allowAutoStart && string.IsNullOrWhiteSpace(_socketOverride))
        {
            // Tenta o modo de inicialização automática do speech-dispatcher.
            if (TryStartDaemon())
            {
                foreach (var candidate in candidates.Where(File.Exists))
                {
                    try
                    {
                        client = SsipClient.Connect(candidate, 1500);
                        break;
                    }
                    catch { }
                }
            }
        }

        if (client == null)
            return false;

        try
        {
            // O speech-dispatcher espera o nome no formato user:cliente:pid
            // (três partes). Se o servidor recusar o nome, a sessão continua
            // utilizável, então a resposta não é tratada como erro fatal.
            try { client.Send("SET self CLIENT_NAME user:leitor:" + Environment.ProcessId, 3000); } catch { }

            client.TryCommand("SET self NOTIFICATION all on", 2000);
            var list = client.Send("LIST SYNTHESIS_VOICES", 15000);
            var voices = ParseSynthesisVoices(list.Lines);
            if (voices.Count == 0)
            {
                client.Dispose();
                return false;
            }

            _ssip = client;
            _fallbackEngine = EngineKind.Ssip;
            _fallbackVoices = voices;
            client.EventReceived += OnSsipEvent;
            client.Faulted += OnSsipFaulted;
            return true;
        }
        catch
        {
            try { client.Dispose(); } catch { }
            return false;
        }
    }

    private void SelectInitialSsipVoice(VoiceInfo voice)
    {
        try
        {
            _ssip?.TryCommand("SET self SYNTHESIS_VOICE " + voice.Name, 2500);
            if (!string.IsNullOrWhiteSpace(voice.LanguageTag))
                _ssip?.TryCommand("SET self LANGUAGE " + voice.LanguageTag, 2000);
        }
        catch { }
    }

    private static bool TryStartDaemon()
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "speech-dispatcher",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            psi.ArgumentList.Add("--spawn");
            using var process = Process.Start(psi);
            if (process == null)
                return false;

            process.WaitForExit(2500);
            Thread.Sleep(900);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Interpreta a resposta de LIST SYNTHESIS_VOICES (função pura para testes).</summary>
    public static List<VoiceInfo> ParseSynthesisVoices(IEnumerable<string> lines)
    {
        var voices = new List<VoiceInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var variantEntries = new List<VoiceInfo>();

        foreach (var raw in lines)
        {
            if (raw == null || !raw.StartsWith("249-", StringComparison.Ordinal))
                continue;

            var body = raw.Substring(4);
            var parts = body.Split('\t');
            var name = parts.Length > 0 ? parts[0].Trim() : string.Empty;
            var lang = parts.Length > 1 ? parts[1].Trim() : string.Empty;
            var variant = parts.Length > 2 ? parts[2].Trim() : "none";
            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(lang))
                continue;

            // O catálogo do speech-dispatcher repete cada idioma para dezenas
            // de variantes (Adam, Alex, ...). Mostramos as vozes base (variant
            // "none") para manter a lista utilizável.
            if (!string.Equals(variant, "none", StringComparison.OrdinalIgnoreCase))
            {
                if (variantEntries.Count < 64)
                {
                    var vName = name.Contains('+') ? name : name + "+" + variant;
                    variantEntries.Add(new VoiceInfo
                    {
                        Name = vName,
                        Description = vName,
                        Culture = MakeCulture(lang),
                        LanguageTag = lang
                    });
                }
                continue;
            }

            if (!seen.Add(name))
                continue;

            voices.Add(new VoiceInfo
            {
                Name = name,
                Description = name,
                Culture = MakeCulture(lang),
                LanguageTag = lang
            });
        }

        if (voices.Count == 0)
            voices.AddRange(variantEntries);

        return voices;
    }

    private static CultureInfo MakeCulture(string languageTag)
    {
        var tag = (languageTag ?? string.Empty).Trim();
        if (tag.Equals("jp", StringComparison.OrdinalIgnoreCase) ||
            tag.StartsWith("jp-", StringComparison.OrdinalIgnoreCase) ||
            tag.StartsWith("jp_", StringComparison.OrdinalIgnoreCase))
        {
            return new CultureInfo("ja-JP");
        }

        if (tag.Equals("cmn", StringComparison.OrdinalIgnoreCase) ||
            tag.StartsWith("cmn-", StringComparison.OrdinalIgnoreCase) ||
            tag.StartsWith("cmn_", StringComparison.OrdinalIgnoreCase))
        {
            return new CultureInfo("zh-CN");
        }

        try
        {
            if (!string.IsNullOrWhiteSpace(tag))
                return CultureInfo.GetCultureInfo(tag);
        }
        catch { }

        try
        {
            var neutral = tag.Split('-', '_')[0];
            if (!string.IsNullOrEmpty(neutral))
            {
                if (neutral.Equals("pt", StringComparison.OrdinalIgnoreCase)) return new CultureInfo("pt-BR");
                if (neutral.Equals("en", StringComparison.OrdinalIgnoreCase)) return new CultureInfo("en-US");
                if (neutral.Equals("zh", StringComparison.OrdinalIgnoreCase)) return new CultureInfo("zh-CN");
                if (neutral.Equals("ja", StringComparison.OrdinalIgnoreCase)) return new CultureInfo("ja-JP");
                return CultureInfo.GetCultureInfo(neutral);
            }
        }
        catch { }

        return CultureInfo.InvariantCulture;
    }

    private bool TryInitializeEspeak()
    {
        var path = FindExecutable("espeak-ng",
            Environment.GetEnvironmentVariable("LEITOREPUB_ESPEAK_NG"));
        if (path == null)
            return false;

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            psi.ArgumentList.Add("--voices");
            using var process = Process.Start(psi);
            if (process == null)
                return false;

            var output = process.StandardOutput.ReadToEnd();
            if (!process.WaitForExit(3000))
            {
                try { process.Kill(true); } catch { }
                return false;
            }

            var voices = ParseEspeakVoices(output, _espeakVoiceCodes);
            if (voices.Count == 0)
                return false;

            _espeakPath = path;
            _fallbackEngine = EngineKind.Espeak;
            _fallbackVoices = voices;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string? FindExecutable(string name, string? explicitPath)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath) && File.Exists(explicitPath))
            return explicitPath;

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var pathVar = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(dir, name);
                if (File.Exists(candidate))
                    return candidate;
            }
            catch { }
        }

        if (!string.IsNullOrWhiteSpace(home))
        {
            // Instalações locais do usuário (sem root) usam usr/bin ou bin.
            var root = Path.Combine(home, ".local", "ttsroot");
            foreach (var candidate in new[]
                     {
                         Path.Combine(root, "usr", "bin", name),
                         Path.Combine(root, "bin", name),
                         Path.Combine(home, ".local", "bin", name)
                     })
            {
                if (File.Exists(candidate))
                    return candidate;
            }
        }

        return null;
    }

    /// <summary>Interpreta a saída de "espeak-ng --voices" (função pura para testes).</summary>
    public static List<VoiceInfo> ParseEspeakVoices(string output, Dictionary<string, string> nameToCode)
    {
        var result = new List<VoiceInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var raw in (output ?? string.Empty).Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("Pty", StringComparison.OrdinalIgnoreCase))
                continue;

            var cols = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (cols.Length < 4)
                continue;

            // Pty Language Age/Gender VoiceName File [Other Languages]
            var lang = cols[1];
            if (lang.StartsWith("cmn", StringComparison.OrdinalIgnoreCase)) lang = "zh";
            var gender = cols[2];
            var voiceName = cols[3];
            if (voiceName.Equals("(en)", StringComparison.OrdinalIgnoreCase))
                continue;

            var culture = MakeCulture(lang);
            var code = culture.TwoLetterISOLanguageName;
            if (string.IsNullOrEmpty(code) || code == "iv")
                continue;

            // Uma voz por idioma para não repetir variantes do mesmo código.
            if (!seen.Add(code + "|" + lang))
                continue;

            var name = "espeak-ng:" + lang;
            nameToCode[name] = lang;
            // Uma linha por variante de idioma, ex.: "--/M" ou "--/F".
            var genderToken = gender.Contains('/')
                ? gender[(gender.LastIndexOf('/') + 1)..]
                : gender;
            result.Add(new VoiceInfo
            {
                Name = name,
                Description = voiceName + " (" + lang + ")",
                Culture = culture,
                LanguageTag = lang,
                Gender = genderToken.StartsWith("f", StringComparison.OrdinalIgnoreCase)
                    ? VoiceGender.Female
                    : genderToken.StartsWith("m", StringComparison.OrdinalIgnoreCase)
                        ? VoiceGender.Male
                        : VoiceGender.NotSet
            });
        }

        return result;
    }

    private void OnSsipFaulted(string message)
    {
        PendingSpeech? active;
        lock (_lock)
        {
            active = _activeSpeech;
            _activeSpeech = null;
        }

        if (active != null)
        {
            active.Error = message;
            active.Completion.TrySetResult(true);
        }
    }

    private void OnSsipEvent(int code, string text, int messageId)
    {
        PendingSpeech? request;
        lock (_lock)
        {
            if (messageId != 0 && _ignoredMessageIds.Contains(messageId))
                return;

            request = _activeSpeech;
            if (request == null)
                return;

            if (request.MessageIdKnown && messageId != 0 && request.MessageId != messageId)
                return;

            if (code == 701)
            {
                request.ProgressStarted = true;
                return;
            }

            if (code is 702 or 703 or 704 or 705 or 706)
            {
                _activeSpeech = null;
            }
            else
            {
                return;
            }
        }

        request.Completion.TrySetResult(true);
    }

    // ------------------------------------------------------------------
    // Leitura
    // ------------------------------------------------------------------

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

                    if (segment.IsNote && StopAtNotes && !string.IsNullOrWhiteSpace(segment.Text))
                    {
                        var readNote = await WaitForNoteChoiceAsync(index, segment.Text, session, ct).ConfigureAwait(false);
                        if (!readNote)
                            continue;
                    }

                    if (!string.IsNullOrWhiteSpace(segment.Text))
                    {
                        await SpeakAsync(segment.Text, index, segment.SourceStart, segment.IsNote, session, ct)
                            .ConfigureAwait(false);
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

    private IReadOnlyList<SpeechSegment> BuildSpeechSegments(List<string> paragraphs, int index)
    {
        try
        {
            var plan = SegmentProvider?.Invoke(index);
            if (plan != null && plan.Count > 0)
                return plan;
        }
        catch (Exception ex)
        {
            Debug.WriteLine("Falha ao montar os trechos de fala: " + ex.Message);
        }

        var text = index >= 0 && index < paragraphs.Count
            ? paragraphs[index]
            : string.Empty;
        return new[]
        {
            new SpeechSegment { Text = text, SourceStart = 0, SourceLength = text.Length }
        };
    }

    private async Task<bool> WaitForNoteChoiceAsync(int paragraphIndex, string noteText, int session, CancellationToken ct)
    {
        var wait = new NoteWait();
        lock (_lock)
            _noteWait = wait;

        if (!RaiseNotePrompt(paragraphIndex, noteText, session))
        {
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

    private async Task SpeakAsync(string text, int paragraphIndex, int sourceStart, bool isNote, int session, CancellationToken ct)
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
            CancelEngineSpeech(request);
            request.Completion.TrySetCanceled(ct);
        });

        lock (_lock)
        {
            if (ct.IsCancellationRequested || _engine == EngineKind.None)
            {
                request.Completion.TrySetCanceled(ct);
            }
            else
            {
                if (_activeSpeech != null)
                    MarkIgnored(_activeSpeech);
                _activeSpeech = request;
                _pendingSpeech.Enqueue(request);
            }
        }

        if (_engine == EngineKind.Ssip)
        {
            try
            {
                _ssip!.Speak(text, RateFromSpeed(Speed), id =>
                {
                    lock (_lock)
                    {
                        request.MessageId = id;
                        request.MessageIdKnown = id != 0;
                    }
                });
            }
            catch (Exception ex)
            {
                lock (_lock)
                {
                    if (ReferenceEquals(_activeSpeech, request))
                        _activeSpeech = null;
                    _pendingSpeech.Clear();
                }
                if (ex is IOException or TimeoutException or InvalidOperationException)
                {
                    request.Error = ex.Message;
                    request.Completion.TrySetResult(true);
                }
                else
                {
                    request.Completion.TrySetException(ex);
                }
            }
        }
        else if (_engine == EngineKind.Espeak)
        {
            _ = RunEspeakAsync(request, ct);
        }
        else if (_engine is EngineKind.Kokoro or EngineKind.Piper)
        {
            _ = RunNeuralSpeechAsync(request, ct);
        }

        if (IsPaused && _engine == EngineKind.Ssip)
            _ssip?.TryPause();

        try
        {
            await request.Completion.Task.WaitAsync(TimeSpan.FromMinutes(10), ct).ConfigureAwait(false);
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

    private void MarkIgnored(PendingSpeech request)
    {
        if (request.MessageIdKnown && request.MessageId != 0)
        {
            _ignoredMessageIds.Add(request.MessageId);
            if (_ignoredMessageIds.Count > 64)
                _ignoredMessageIds.Clear();
        }
    }

    private void CancelEngineSpeech(PendingSpeech? request = null)
    {
        if (_engine == EngineKind.Ssip)
        {
            SsipClient? ssip;
            lock (_lock)
            {
                ssip = _ssip;
                if (_activeSpeech != null)
                    MarkIgnored(_activeSpeech);
            }
            ssip?.TryStop();
        }
        else if (_engine == EngineKind.Espeak)
        {
            KillEspeak();
        }
        else if (_engine is EngineKind.Kokoro or EngineKind.Piper)
        {
            NeuralClientFor(_engine)?.CancelAll();
        }
    }

    private async Task RunEspeakAsync(PendingSpeech request, CancellationToken ct)
    {
        try
        {
            var code = LookupEspeakCode(request);
            var wpm = (int)Math.Clamp(170 * Speed, 80, 450);
            var psi = new ProcessStartInfo
            {
                FileName = _espeakPath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            psi.ArgumentList.Add("-v");
            psi.ArgumentList.Add(code);
            psi.ArgumentList.Add("-s");
            psi.ArgumentList.Add(wpm.ToString(CultureInfo.InvariantCulture));
            psi.ArgumentList.Add("--stdin");

            var process = new Process { StartInfo = psi };
            if (!process.Start())
                throw new InvalidOperationException("Não foi possível iniciar o espeak-ng.");

            _espeakProcess = process;
            await process.StandardInput.WriteAsync(request.Text).ConfigureAwait(false);
            process.StandardInput.Close();
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            if (process.ExitCode != 0)
            {
                var err = await process.StandardError.ReadToEndAsync().ConfigureAwait(false);
                request.Error = string.IsNullOrWhiteSpace(err)
                    ? "O espeak-ng terminou com código " + process.ExitCode + "."
                    : err.Trim();
            }
        }
        catch (OperationCanceledException)
        {
            // Interrompido pelo usuário.
        }
        catch (Exception ex)
        {
            request.Error = ex.Message;
        }
        finally
        {
            request.Completion.TrySetResult(true);
        }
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
            if (_activeSpeech != null)
                MarkIgnored(_activeSpeech);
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
            request.Completion.TrySetResult(true);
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

    private async Task RunNeuralSpeechAsync(PendingSpeech request, CancellationToken ct)
    {
        var scheduled = new List<(SpeechTextSplitter.SpeechChunk Chunk, Task<SynthesizedAudio> Task)>();
        try
        {
            var client = NeuralClientFor(_engine)
                ?? throw new InvalidOperationException("Motor de voz neural indisponível.");

            var voiceName = CurrentVoiceName;
            KokoroVoiceSpec? kokoroSpec = null;
            string? modelPath = null;
            if (_engine == EngineKind.Kokoro)
            {
                _kokoroSpecs.TryGetValue(voiceName, out kokoroSpec);
                if (kokoroSpec == null)
                    throw new InvalidOperationException("A voz Kokoro selecionada não está no catálogo.");
            }
            else if (!_piperModelPaths.TryGetValue(voiceName, out modelPath))
            {
                throw new InvalidOperationException("O modelo da voz Piper selecionada não foi encontrado.");
            }

            var chunks = SpeechTextSplitter.Split(request.Text);
            if (chunks.Count == 0)
                return;

            var speed = Speed;
            // Enfileira as frases do trecho. O worker sintetiza uma por vez e
            // deixa as próximas prontas enquanto a frase atual é reproduzida.
            foreach (var chunk in chunks)
            {
                ct.ThrowIfCancellationRequested();
                var synthesis = client.SynthesizeAsync(
                    chunk.Text,
                    kokoroSpec?.EngineVoice,
                    kokoroSpec?.WorkerLang,
                    modelPath,
                    speed,
                    ct);
                scheduled.Add((chunk, synthesis));
            }

            lock (_lock)
                request.UseExactProgress = true;

            foreach (var (chunk, synthesis) in scheduled)
            {
                ct.ThrowIfCancellationRequested();
                await WaitWhilePausedAsync(ct).ConfigureAwait(false);
                var audio = await synthesis.ConfigureAwait(false);
                try
                {
                    ct.ThrowIfCancellationRequested();
                    long baseMs;
                    lock (_lock)
                    {
                        baseMs = request.SpokenMs;
                        request.ProgressStart = chunk.Start;
                        request.ProgressLength = chunk.Length;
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
                    }
                }
                finally
                {
                    TryDeleteFile(audio.Path);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Parada solicitada pelo usuário ou troca de voz.
        }
        catch (Exception ex)
        {
            request.Error = ex.Message;
        }
        finally
        {
            foreach (var (_, task) in scheduled)
            {
                if (task.IsCompleted)
                {
                    _ = task.Exception;
                    if (task.Status == TaskStatus.RanToCompletion)
                        TryDeleteFile(task.Result.Path);
                }
                else
                {
                    _ = task.ContinueWith(t => _ = t.Exception, CancellationToken.None,
                        TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                        TaskScheduler.Default);
                }
            }
            request.Completion.TrySetResult(true);
        }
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

    private string LookupEspeakCode(PendingSpeech request)
    {
        foreach (var kv in _espeakVoiceCodes)
        {
            if (string.Equals(kv.Key, CurrentVoiceName, StringComparison.OrdinalIgnoreCase))
                return kv.Value;
        }

        var voice = AvailableVoices.FirstOrDefault(v =>
            string.Equals(v.Name, CurrentVoiceName, StringComparison.OrdinalIgnoreCase));
        if (voice != null && !string.IsNullOrWhiteSpace(voice.LanguageTag))
            return voice.LanguageTag;

        return "en";
    }

    // ------------------------------------------------------------------
    // Controles
    // ------------------------------------------------------------------

    public void Pause()
    {
        if (!IsPlaying || IsPaused)
            return;

        IsPaused = true;
        if (_engine == EngineKind.Ssip)
            _ssip?.TryPause();
        else if (_engine == EngineKind.Espeak)
            SignalEspeak("STOP");
        else if (_engine is EngineKind.Kokoro or EngineKind.Piper)
            NeuralClientFor(_engine)?.PausePlayback();
    }

    public void Resume()
    {
        if (!IsPlaying || !IsPaused)
            return;

        IsPaused = false;
        if (_engine == EngineKind.Ssip)
            _ssip?.TryResume();
        else if (_engine == EngineKind.Espeak)
            SignalEspeak("CONT");
        else if (_engine is EngineKind.Kokoro or EngineKind.Piper)
            NeuralClientFor(_engine)?.ResumePlayback();
    }

    public void Stop()
    {
        IsPaused = false;
        _cts?.Cancel();
        CancelSpeech();
        ClearNoteWait();
        IsPlaying = false;
    }

    private void CancelSpeech()
    {
        PendingSpeech? active;
        lock (_lock)
        {
            active = _activeSpeech;
            _pendingSpeech.Clear();
        }

        CancelEngineSpeech(active);
        active?.Completion.TrySetCanceled();
    }

    public bool SetVoice(VoiceInfo voiceInfo)
    {
        if (_engine == EngineKind.None || voiceInfo == null)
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

        if (targetEngine == EngineKind.Ssip)
        {
            if (_ssip == null)
            {
                LastVoiceError = "O speech-dispatcher não está conectado.";
                return false;
            }

            SsipReply reply;
            try
            {
                reply = _ssip.Send("SET self SYNTHESIS_VOICE " + voiceName, 3000);
            }
            catch (Exception ex)
            {
                LastVoiceError = ex.Message;
                return false;
            }

            if (!reply.IsSuccess)
            {
                LastVoiceError = reply.Text;
                return false;
            }

            var tag = (active ?? voiceInfo).LanguageTag;
            if (!string.IsNullOrWhiteSpace(tag))
                _ssip.TryCommand("SET self LANGUAGE " + tag, 2000);
        }

        _engine = targetEngine;
        CurrentVoiceName = voiceName;
        CurrentVoice = VoiceHelper.GetLabel(active ?? voiceInfo);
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

        return AvailableVoices
            .Where(v =>
                string.Equals(v.Culture.TwoLetterISOLanguageName, code, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(v.TwoLetterLanguage, code, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    public string GetCurrentVoiceLanguageCode()
    {
        var voice = AvailableVoices.FirstOrDefault(v =>
            string.Equals(v.Name, CurrentVoiceName, StringComparison.OrdinalIgnoreCase))
            ?? AvailableVoices.FirstOrDefault(v => VoiceHelper.GetLabel(v) == CurrentVoice);

        if (voice == null)
            return "en";

        var code = voice.Culture.TwoLetterISOLanguageName.ToLowerInvariant();
        if (code is "iv" or "") code = voice.TwoLetterLanguage;
        return code == "jp" ? "ja" : code;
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
        if (_engine == EngineKind.Ssip && _ssip != null && _activeSpeech == null)
        {
            try { _ssip.TryCommand("SET self RATE " + RateFromSpeed(Speed), 1200); } catch { }
        }
    }

    public void Cleanup()
    {
        Stop();

        lock (_lock)
        {
            _progressTimer?.Dispose();
            _progressTimer = null;
            try { _ssip?.Dispose(); } catch { }
            _ssip = null;
        }

        try { _kokoroClient?.Dispose(); } catch { }
        _kokoroClient = null;
        try { _piperClient?.Dispose(); } catch { }
        _piperClient = null;

        try { _cts?.Dispose(); } catch { }
        _cts = null;
    }

    private void KillEspeak()
    {
        try
        {
            var process = _espeakProcess;
            if (process != null && !process.HasExited)
                process.Kill(true);
        }
        catch { }
    }

    private void SignalEspeak(string signal)
    {
        try
        {
            var process = _espeakProcess;
            if (process == null || process.HasExited)
                return;
            var psi = new ProcessStartInfo
            {
                FileName = "kill",
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("-" + signal);
            psi.ArgumentList.Add(process.Id.ToString(CultureInfo.InvariantCulture));
            using var killer = Process.Start(psi);
            killer?.WaitForExit(500);
        }
        catch { }
    }

    private static int RateFromSpeed(double speed)
    {
        // O SSIP aceita -100..100 (fala mais lenta na metade e mais rápida no dobro).
        var percent = (speed - 1.0) * 100.0;
        return Math.Clamp((int)Math.Round(percent), -100, 100);
    }

    // ------------------------------------------------------------------
    // Progresso aproximado e eventos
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

            if (request == null || IsPaused || !IsPlaying || request.Context == null)
                return;

            request.SpokenMs += 100;
            var ctx = request.Context;
            if (ctx.IsNote || ctx.SourceStart < 0 || ctx.Session != _sessionId)
                return;

            var text = request.Text ?? string.Empty;
            if (text.Length == 0)
                return;

            int position;
            if (request.UseExactProgress)
            {
                // Vozes neurais: a posição acompanha a duração real do áudio
                // da frase (WAV) em vez da estimativa por caracteres.
                var duration = request.ProgressDurationMs;
                if (duration <= 0 || request.ProgressLength <= 0)
                    return;

                request.PlaybackElapsedMs = Math.Min(duration, request.PlaybackElapsedMs + 100);
                var ratio = request.PlaybackElapsedMs / duration;
                position = request.ProgressStart + (int)(ratio * request.ProgressLength);
                var chunkEnd = request.ProgressStart + request.ProgressLength - 1;
                if (position > chunkEnd)
                    position = chunkEnd;
                if (position >= text.Length)
                    position = text.Length - 1;
                if (position < 0)
                    return;
            }
            else
            {
                // Estimativa: ~14 caracteres por segundo na velocidade 1.0.
                var cps = 14.0 * Math.Max(0.25, Speed);
                position = (int)(request.SpokenMs / 1000.0 * cps);
                if (position >= text.Length)
                    position = text.Length - 1;
                if (position < 0)
                    return;
            }

            // Destaca a palavra ao redor da posição estimada.
            var start = position;
            while (start > 0 && !char.IsWhiteSpace(text[start - 1]) && !char.IsPunctuation(text[start - 1]))
                start--;
            var end = position + 1;
            while (end < text.Length && !char.IsWhiteSpace(text[end]) && !char.IsPunctuation(text[end]))
                end++;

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

    private static void Post(Action action)
    {
        try
        {
            if (Dispatcher.UIThread.CheckAccess())
                action();
            else
                Dispatcher.UIThread.Post(action);
        }
        catch
        {
            try { action(); } catch { }
        }
    }

    private void RaiseUpdate(int index, int session)
    {
        Post(() =>
        {
            if (session == _sessionId && IsPlaying)
                ReadingUpdate?.Invoke(index);
        });
    }

    private bool RaiseNotePrompt(int index, string noteText, int session)
    {
        Post(() =>
        {
            if (session == _sessionId && IsPlaying)
                NotePromptRequested?.Invoke(new NotePromptEventArgs(index, noteText));
        });
        return true;
    }

    private void RaiseSpeechProgress(SpeechProgressEventArgs e, int session)
    {
        Post(() =>
        {
            if (session == _sessionId && IsPlaying)
                SpeechProgress?.Invoke(e);
        });
    }

    private void RaiseEnded(int session)
    {
        Post(() =>
        {
            if (session == _sessionId)
                ReadingEnded?.Invoke();
        });
    }

    private void RaisePlaybackFailed(string message)
    {
        Post(() => PlaybackFailed?.Invoke(message));
    }
}
