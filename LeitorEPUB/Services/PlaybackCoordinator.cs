using System;
using System.Collections.Generic;

namespace LeitorEPUB.Services;

/// <summary>
/// Operações de reprodução que o coordenador usa. O <see cref="TtsService"/>
/// é a implementação real; os testes usam uma implementação falsa.
/// </summary>
public interface IPlaybackEngine
{
    bool IsPlaying { get; }
    bool IsPaused { get; }
    bool StartReading(List<string> paragraphs, int startIndex, bool startPaused);
    void Pause();
    void Resume();
    void Stop();
}

/// <summary>
/// Fonte única do estado de leitura em voz alta. A janela não decide mais
/// sozinha quando pausar, retomar ou reiniciar: ela apenas chama o coordenador
/// e atualiza o botão quando <see cref="StateChanged"/> é disparado.
/// </summary>
public sealed class PlaybackCoordinator
{
    private readonly IPlaybackEngine _engine;
    private readonly Func<List<string>?> _paragraphs;
    private readonly Func<int> _index;
    private readonly Action<int> _positionChanged;
    private DialogPause? _dialogPause;
    private bool _pausedForDialog;

    public PlaybackCoordinator(
        IPlaybackEngine engine,
        Func<List<string>?> paragraphs,
        Func<int> index,
        Action<int> positionChanged)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _paragraphs = paragraphs ?? throw new ArgumentNullException(nameof(paragraphs));
        _index = index ?? throw new ArgumentNullException(nameof(index));
        _positionChanged = positionChanged ?? throw new ArgumentNullException(nameof(positionChanged));
    }

    public event Action? StateChanged;

    public bool IsPlaying => _engine.IsPlaying;
    public bool IsPaused => _engine.IsPaused;
    public bool IsSpeaking => _engine.IsPlaying && !_engine.IsPaused;

    /// <summary>
    /// Inicia a leitura ou alterna entre pausa e retomada. Devolve true quando
    /// o motor aceitou a operação.
    /// </summary>
    public bool Toggle()
    {
        if (_engine.IsPlaying)
        {
            if (_engine.IsPaused)
                _engine.Resume();
            else
                _engine.Pause();

            RaiseStateChanged();
            return true;
        }

        return Start();
    }

    /// <summary>
    /// Começa a ler a partir da posição atual. <paramref name="paused"/> é usado
    /// quando a leitura anterior estava pausada e deve continuar assim.
    /// </summary>
    public bool Start(bool paused = false)
    {
        var paragraphs = _paragraphs();
        if (paragraphs == null || paragraphs.Count == 0)
            return false;

        _dialogPause = null;
        _pausedForDialog = false;

        var index = Math.Clamp(_index(), 0, paragraphs.Count - 1);
        var started = _engine.StartReading(paragraphs, index, paused);
        RaiseStateChanged();
        return started;
    }

    public void Stop()
    {
        _dialogPause = null;
        _pausedForDialog = false;
        _engine.Stop();
        RaiseStateChanged();
    }

    /// <summary>
    /// Move a posição e reinicia a fala ali se a leitura estava ativa. Se um
    /// diálogo tinha pausado a fala, o estado anterior ao diálogo é usado para
    /// decidir se a nova posição deve tocar ou continuar pausada.
    /// </summary>
    public bool MoveTo(int index)
    {
        var paragraphs = _paragraphs();
        if (paragraphs == null || paragraphs.Count == 0)
            return false;

        var snapshot = _dialogPause;
        _dialogPause = null;
        _pausedForDialog = false;

        var wasPlaying = snapshot?.WasPlaying ?? _engine.IsPlaying;
        var wasPaused = snapshot?.WasPaused ?? _engine.IsPaused;
        var target = Math.Clamp(index, 0, paragraphs.Count - 1);

        _engine.Stop();
        _positionChanged(target);

        if (wasPlaying)
            _engine.StartReading(paragraphs, target, wasPaused);

        RaiseStateChanged();
        return true;
    }

    /// <summary>
    /// Pausa a fala enquanto um diálogo modal está aberto. O escopo devolvido
    /// retoma a fala no <c>Dispose</c>, inclusive quando o diálogo lança uma
    /// exceção; <see cref="DialogPause.Dismiss"/> cancela essa retomada quando
    /// o próprio diálogo vai reiniciar a leitura em outro ponto.
    /// </summary>
    public DialogPause PauseForDialog()
    {
        var wasPlaying = _engine.IsPlaying;
        var wasPaused = _engine.IsPaused;

        if (wasPlaying && !wasPaused)
        {
            _engine.Pause();
            _pausedForDialog = true;
            RaiseStateChanged();
        }

        // Uma pausa aninhada herda a posse da pausa: só a última pausa
        // liberada pode retomar a fala, e apenas uma vez.
        var scope = new DialogPause(this, wasPlaying, wasPaused);
        _dialogPause = scope;
        return scope;
    }

    private void ReleaseDialog(DialogPause scope, bool resume)
    {
        if (!ReferenceEquals(_dialogPause, scope))
            return;

        _dialogPause = null;
        var pausedForDialog = _pausedForDialog;
        _pausedForDialog = false;

        if (resume && pausedForDialog && _engine.IsPlaying && _engine.IsPaused)
        {
            _engine.Resume();
            RaiseStateChanged();
        }
    }

    private void RaiseStateChanged() => StateChanged?.Invoke();

    /// <summary>
    /// Escopo de pausa de um diálogo. Guarda o estado de antes do diálogo para
    /// que um salto de posição saiba se deve voltar tocando ou pausado.
    /// </summary>
    public sealed class DialogPause : IDisposable
    {
        private readonly PlaybackCoordinator _owner;
        private bool _dismissed;
        private bool _disposed;

        internal DialogPause(
            PlaybackCoordinator owner, bool wasPlaying, bool wasPaused)
        {
            _owner = owner;
            WasPlaying = wasPlaying;
            WasPaused = wasPaused;
        }

        public bool WasPlaying { get; }
        public bool WasPaused { get; }

        /// <summary>
        /// Impede a retomada automática. Use quando o diálogo vai parar e
        /// reiniciar a leitura por conta própria, como na troca de voz.
        /// </summary>
        public void Dismiss() => _dismissed = true;

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            _owner.ReleaseDialog(this, resume: !_dismissed);
        }
    }
}
