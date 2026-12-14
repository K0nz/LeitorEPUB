using System;
using System.Collections.Generic;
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
    private SpeechSynthesizer? _synthesizer;
    private CancellationTokenSource? _cts;
    private Task _readingTask = Task.CompletedTask;
    private readonly object _lock = new();
    private readonly Queue<PendingSpeech> _pendingSpeech = new();
    private int _sessionId;
    private NoteWait? _noteWait;
    private SpeechContext? _activeSpeech;
    private int _paragraphPauseMs;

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
    }

    public List<VoiceInfo> AvailableVoices { get; private set; } = new();
    public string CurrentVoice { get; private set; } = string.Empty;
    public string CurrentVoiceName { get; private set; } = string.Empty;
    public string LastVoiceError { get; private set; } = string.Empty;
    public double Speed { get; private set; } = 1.0;
    public string CurrentLanguage { get; private set; } = "pt";
    public string InitializationError { get; private set; } = string.Empty;
    public string PlaybackError { get; private set; } = string.Empty;
    public bool IsAvailable => _synthesizer != null && AvailableVoices.Count > 0;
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

    public TtsService()
    {
        try
        {
            _synthesizer = new SpeechSynthesizer();
            _synthesizer.SetOutputToDefaultAudioDevice();

            var allVoices = _synthesizer.GetInstalledVoices();
            AvailableVoices = allVoices
                .Where(v => v != null && v.Enabled && v.VoiceInfo != null)
                .Select(v => v.VoiceInfo)
                .ToList();

            if (AvailableVoices.Count == 0)
            {
                InitializationError = "Nenhuma voz habilitada no Windows.";
                _synthesizer.Dispose();
                _synthesizer = null;
                return;
            }

            _synthesizer.SpeakCompleted += OnSpeakCompleted;
            _synthesizer.SpeakProgress += OnSpeakProgress;
            _synthesizer.SelectVoice(AvailableVoices[0].Name);
            CurrentVoiceName = AvailableVoices[0].Name;
            CurrentVoice = VoiceLabel(AvailableVoices[0]);
        }
        catch (Exception ex)
        {
            InitializationError = ex.Message;
            try { _synthesizer?.Dispose(); } catch { }
            _synthesizer = null;
            AvailableVoices.Clear();
        }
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
            System.Diagnostics.Debug.WriteLine(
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

            if (request?.Context != null && ReferenceEquals(_activeSpeech, request.Context))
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
            context = _activeSpeech;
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
                _activeSpeech = request.Context;
                _pendingSpeech.Enqueue(request);

                try
                {
                    _synthesizer.SpeakAsync(text);
                }
                catch
                {
                    if (ReferenceEquals(_activeSpeech, request.Context))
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
                if (ReferenceEquals(_activeSpeech, request.Context))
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
        lock (_lock)
        {
            try { _synthesizer?.Pause(); } catch { }
        }
    }

    public void Resume()
    {
        if (!IsPlaying || !IsPaused)
            return;

        IsPaused = false;
        lock (_lock)
        {
            try { _synthesizer?.Resume(); } catch { }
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
        if (_synthesizer == null || voiceInfo == null)
            return false;

        var voiceName = ResolveVoiceName(voiceInfo);
        if (string.IsNullOrEmpty(voiceName))
        {
            LastVoiceError = "A voz não possui um nome válido.";
            return false;
        }

        CancelSpeech();

        lock (_lock)
        {
            try
            {
                _synthesizer.SelectVoice(voiceName);
            }
            catch (Exception ex)
            {
                LastVoiceError = ex.Message;
                return false;
            }

            var active = AvailableVoices.FirstOrDefault(v =>
                string.Equals(v.Name, voiceName, StringComparison.OrdinalIgnoreCase));

            CurrentVoiceName = voiceName;
            CurrentVoice = VoiceLabel(active ?? voiceInfo);
            LastVoiceError = string.Empty;
            return true;
        }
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
        var voice = AvailableVoices.FirstOrDefault(v =>
            string.Equals(v.Name, description, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(v.Description, description, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(VoiceLabel(v), description, StringComparison.OrdinalIgnoreCase));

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

        var matchingVoices = AvailableVoices
            .Where(v => string.Equals(v.Culture.TwoLetterISOLanguageName, languageCode,
                StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (matchingVoices.Count == 0 && LanguageCodes.TryGetValue(languageCode, out var lcid))
        {
            matchingVoices = AvailableVoices
                .Where(v => string.Equals(v.Culture.LCID.ToString("X"), lcid,
                    StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        // Sem voz no idioma do livro, devolve vazio para a interface avisar.
        if (matchingVoices.Count == 0)
            return matchingVoices;

        var female = matchingVoices.FirstOrDefault(v =>
            v.Gender == VoiceGender.Female ||
            (v.Description?.Contains("Maria", StringComparison.OrdinalIgnoreCase) ?? false) ||
            (v.Name?.Contains("Zira", StringComparison.OrdinalIgnoreCase) ?? false) ||
            (v.Description?.Contains("Let", StringComparison.OrdinalIgnoreCase) ?? false) ||
            (v.Name?.Contains("Let", StringComparison.OrdinalIgnoreCase) ?? false));

        if (female == null)
            return matchingVoices;

        return new[] { female }
            .Concat(matchingVoices.Where(v => !ReferenceEquals(v, female)))
            .ToList();
    }

    public string GetCurrentVoiceLanguageCode()
    {
        var voice = AvailableVoices.FirstOrDefault(v =>
            string.Equals(v.Name, CurrentVoiceName, StringComparison.OrdinalIgnoreCase))
            ?? AvailableVoices.FirstOrDefault(v => VoiceLabel(v) == CurrentVoice);

        if (voice == null)
            return "en";

        var code = voice.Culture.TwoLetterISOLanguageName.ToLowerInvariant();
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

        try { _cts?.Dispose(); } catch { }
        _cts = null;
    }

    private void CancelSpeech()
    {
        lock (_lock)
        {
            try { _synthesizer?.Resume(); } catch { }
            try { _synthesizer?.SpeakAsyncCancelAll(); } catch { }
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
