using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NAudio.Wave;

namespace LeitorEPUB.Services;

public enum NeuralBackend
{
    Piper,
    Kokoro
}

public sealed record SynthesizedAudio(string Path, double DurationSeconds)
{
    public double DurationMs => DurationSeconds * 1000.0;
}

/// <summary>
/// Conversa com um worker Python persistente (Piper ou Kokoro) por JSON em
/// stdin/stdout e reproduz os WAVs gerados com pausa e retomada reais. O
/// worker é iniciado sob demanda, permanece carregado entre frases e é
/// encerrado ao parar a leitura ou trocar de motor.
/// </summary>
public sealed class NeuralTtsClient : IDisposable
{
    private sealed class NeuralReply
    {
        public bool Ok { get; init; }
        public string Path { get; init; } = string.Empty;
        public double DurationSeconds { get; init; }
        public string? Error { get; init; }

        public static NeuralReply Success(string path, double duration) =>
            new() { Ok = true, Path = path, DurationSeconds = duration };

        public static NeuralReply Fail(string error) =>
            new() { Ok = false, Error = error };
    }

    private readonly NeuralBackend _backend;
    private readonly string _pythonPath;
    private readonly string _workerScript;
    private readonly string _modelPath;
    private readonly string _voicesPath;
    private readonly string _tempRoot;
    private readonly object _sync = new();
    private readonly SemaphoreSlim _startLock = new(1, 1);
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly Dictionary<int, TaskCompletionSource<NeuralReply>> _pending = new();
    private readonly LinkedList<string> _stderrTail = new();
    // Fila de envio: cada pedido reserva sua vez antes do primeiro await para
    // que a pré-síntese concorrente chegue ao worker na ordem do texto.
    private Task _sendTail = Task.CompletedTask;

    private Process? _worker;
    private StreamWriter? _stdin;
    private TaskCompletionSource<bool>? _readyTcs;
    private WaveOutEvent? _playback;
    private CancellationTokenSource? _playbackCancel;
    private bool _playbackPaused;
    private string _workDir;
    private int _sessionNumber;
    private int _nextId;
    private bool _disposed;

    public NeuralTtsClient(
        NeuralBackend backend,
        string pythonPath,
        string workerScript,
        string? modelPath = null,
        string? voicesPath = null)
    {
        _backend = backend;
        _pythonPath = pythonPath;
        _workerScript = workerScript;
        _modelPath = modelPath ?? string.Empty;
        _voicesPath = voicesPath ?? string.Empty;
        _tempRoot = Path.Combine(Path.GetTempPath(), "leitor-epub-neural-" + Guid.NewGuid().ToString("N"));
        _workDir = _tempRoot;
    }

    public async Task<SynthesizedAudio> SynthesizeAsync(
        string text,
        string? voice,
        string? lang,
        string? modelPath,
        double speed,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        // Reserva a ordem de envio já na chamada, antes de qualquer await.
        var sendDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task previousSend;
        lock (_sync)
        {
            previousSend = _sendTail;
            _sendTail = sendDone.Task;
        }

        var completion = new TaskCompletionSource<NeuralReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        var id = 0;
        CancellationTokenRegistration registration = default;
        try
        {
            try
            {
                await EnsureStartedAsync(ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                await previousSend.WaitAsync(ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();

                StreamWriter? input;
                lock (_sync)
                {
                    if (_disposed)
                        throw new ObjectDisposedException(nameof(NeuralTtsClient));
                    if (_stdin == null || _worker == null)
                        throw new InvalidOperationException("O sintetizador neural não está em execução.");
                    id = ++_nextId;
                    _pending[id] = completion;
                    input = _stdin;
                }

                var payload = _backend == NeuralBackend.Piper
                    ? JsonSerializer.Serialize(new
                    {
                        id,
                        text,
                        model = modelPath ?? string.Empty,
                        speed = Math.Round(speed, 3)
                    })
                    : JsonSerializer.Serialize(new
                    {
                        id,
                        text,
                        voice = voice ?? string.Empty,
                        lang = lang ?? "en-us",
                        speed = Math.Round(speed, 3)
                    });

                var requestId = id;
                registration = ct.Register(() =>
                {
                    lock (_sync)
                        _pending.Remove(requestId);
                    completion.TrySetCanceled(ct);
                });

                try
                {
                    await _writeLock.WaitAsync(ct).ConfigureAwait(false);
                    try
                    {
                        await input.WriteLineAsync(payload).ConfigureAwait(false);
                        await input.FlushAsync().ConfigureAwait(false);
                    }
                    finally
                    {
                        _writeLock.Release();
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    lock (_sync)
                        _pending.Remove(requestId);
                    throw new InvalidOperationException(
                        "Não foi possível enviar o texto ao sintetizador neural: " + ex.Message, ex);
                }
            }
            finally
            {
                // Libera o próximo envio assim que este pedido saiu (ou falhou),
                // sem esperar a síntese terminar, para manter a fila abastecida.
                sendDone.TrySetResult(true);
            }

            var reply = await completion.Task.ConfigureAwait(false);
            if (!reply.Ok || string.IsNullOrWhiteSpace(reply.Path))
                throw new InvalidOperationException(reply.Error ?? "Falha na síntese de voz neural.");
            return new SynthesizedAudio(reply.Path, reply.DurationSeconds);
        }
        finally
        {
            registration.Dispose();
        }
    }

    public async Task PlayAsync(string wavPath, CancellationToken ct)
    {
        if (!File.Exists(wavPath))
            throw new FileNotFoundException("O áudio gerado pela voz neural não foi encontrado.", wavPath);

        ct.ThrowIfCancellationRequested();

        WaveFileReader? reader = null;
        WaveOutEvent? output = null;
        CancellationTokenSource? playbackCts = null;
        var stopped = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler<StoppedEventArgs>? stoppedHandler = null;

        try
        {
            reader = new WaveFileReader(wavPath);
            output = new WaveOutEvent { DesiredLatency = 100 };
            stoppedHandler = (_, args) => stopped.TrySetResult(args.Exception);
            output.PlaybackStopped += stoppedHandler;
            output.Init(reader);

            playbackCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            bool startPaused;
            lock (_sync)
            {
                if (_disposed)
                    throw new ObjectDisposedException(nameof(NeuralTtsClient));
                _playback = output;
                _playbackCancel = playbackCts;
                startPaused = _playbackPaused;
            }

            using var registration = playbackCts.Token.Register(() =>
            {
                try { output?.Stop(); } catch { }
                stopped.TrySetCanceled(playbackCts.Token);
            });

            playbackCts.Token.ThrowIfCancellationRequested();
            output.Play();
            if (startPaused)
                output.Pause();

            var error = await stopped.Task.WaitAsync(playbackCts.Token).ConfigureAwait(false);
            if (error != null)
                throw new InvalidOperationException("Falha ao reproduzir o áudio: " + error.Message, error);
        }
        finally
        {
            lock (_sync)
            {
                if (ReferenceEquals(_playback, output))
                    _playback = null;
                if (ReferenceEquals(_playbackCancel, playbackCts))
                    _playbackCancel = null;
            }

            if (output != null)
            {
                if (stoppedHandler != null)
                    output.PlaybackStopped -= stoppedHandler;
                try { output.Stop(); } catch { }
                try { output.Dispose(); } catch { }
            }
            try { reader?.Dispose(); } catch { }
            try { playbackCts?.Dispose(); } catch { }
        }
    }

    public void PausePlayback()
    {
        WaveOutEvent? output;
        lock (_sync)
        {
            _playbackPaused = true;
            output = _playback;
        }

        if (output != null)
        {
            try { output.Pause(); } catch { }
        }
    }

    public void ResumePlayback()
    {
        WaveOutEvent? output;
        lock (_sync)
        {
            _playbackPaused = false;
            output = _playback;
        }

        if (output != null)
        {
            try
            {
                if (output.PlaybackState != PlaybackState.Playing)
                    output.Play();
            }
            catch { }
        }
    }

    /// <summary>
    /// Interrompe a síntese atual, o áudio em andamento e descarta o worker.
    /// A próxima fala inicia um worker novo (o modelo é recarregado).
    /// </summary>
    public void CancelAll()
    {
        Process? worker;
        WaveOutEvent? output;
        CancellationTokenSource? playbackCancel;
        TaskCompletionSource<bool>? ready;
        List<TaskCompletionSource<NeuralReply>> pending;
        string workDir;
        lock (_sync)
        {
            worker = _worker;
            output = _playback;
            playbackCancel = _playbackCancel;
            ready = _readyTcs;
            pending = _pending.Values.ToList();

            _worker = null;
            _stdin = null;
            _playback = null;
            _playbackCancel = null;
            _playbackPaused = false;
            _readyTcs = null;
            _pending.Clear();
            workDir = _workDir;
        }

        try { playbackCancel?.Cancel(); } catch { }
        try { if (output != null) output.Stop(); } catch { }
        KillProcess(worker);
        ready?.TrySetCanceled();
        foreach (var completion in pending)
            completion.TrySetCanceled();
        TryDeleteDirectory(workDir);
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
                return;
        }

        CancelAll();
        lock (_sync)
            _disposed = true;
        TryDeleteDirectory(_tempRoot);
        try { _startLock.Dispose(); } catch { }
        try { _writeLock.Dispose(); } catch { }
    }

    // ------------------------------------------------------------------
    // Worker Python
    // ------------------------------------------------------------------

    private async Task EnsureStartedAsync(CancellationToken ct)
    {
        await _startLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            lock (_sync)
            {
                if (_disposed)
                    throw new ObjectDisposedException(nameof(NeuralTtsClient));
                if (_worker is { HasExited: false } && _readyTcs != null && _readyTcs.Task.IsCompletedSuccessfully)
                    return;
            }

            await StartWorkerAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _startLock.Release();
        }
    }

    private async Task StartWorkerAsync(CancellationToken ct)
    {
        var readyTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Process process;

        lock (_sync)
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(NeuralTtsClient));

            KillProcess(_worker);
            if (_playback != null)
            {
                try { _playbackCancel?.Cancel(); } catch { }
                try { _playback.Stop(); } catch { }
            }
            _worker = null;
            _stdin = null;
            _playback = null;
            _playbackCancel = null;
            _playbackPaused = false;
            _pending.Clear();
            _stderrTail.Clear();
            _nextId = 0;
            _readyTcs = readyTcs;

            _sessionNumber++;
            _workDir = Path.Combine(_tempRoot, "s" + _sessionNumber.ToString(CultureInfo.InvariantCulture));
            Directory.CreateDirectory(_workDir);

            var psi = BuildWorkerStartInfo(_workDir);
            process = new Process { StartInfo = psi };
            try
            {
                if (!process.Start())
                    throw new InvalidOperationException("O processo do sintetizador neural não iniciou.");
            }
            catch (Exception ex)
            {
                _readyTcs = null;
                try { process.Dispose(); } catch { }
                throw new InvalidOperationException(
                    "Não foi possível iniciar o sintetizador neural: " + ex.Message, ex);
            }

            _worker = process;
            _stdin = process.StandardInput;
            _ = Task.Run(() => ReadLoopAsync(process, readyTcs));
            _ = Task.Run(() => ReadStderrLoopAsync(process));
        }

        try
        {
            await readyTcs.Task.WaitAsync(TimeSpan.FromSeconds(90), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            CancelWorkerIfSame(process);
            throw;
        }
        catch (TimeoutException)
        {
            CancelWorkerIfSame(process);
            throw new TimeoutException("Tempo esgotado ao carregar o sintetizador neural.");
        }
        catch
        {
            CancelWorkerIfSame(process);
            throw;
        }
    }

    private ProcessStartInfo BuildWorkerStartInfo(string workDir)
    {
        var psi = new ProcessStartInfo
        {
            FileName = _pythonPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            StandardInputEncoding = new UTF8Encoding(false),
            WorkingDirectory = Path.GetDirectoryName(_workerScript) ?? AppContext.BaseDirectory
        };
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        psi.Environment["PYTHONUNBUFFERED"] = "1";
        psi.ArgumentList.Add(_workerScript);
        if (_backend == NeuralBackend.Kokoro)
        {
            psi.ArgumentList.Add("--model");
            psi.ArgumentList.Add(_modelPath);
            psi.ArgumentList.Add("--voices");
            psi.ArgumentList.Add(_voicesPath);
        }
        psi.ArgumentList.Add("--work-dir");
        psi.ArgumentList.Add(workDir);
        return psi;
    }

    private async Task ReadLoopAsync(Process process, TaskCompletionSource<bool> readyTcs)
    {
        try
        {
            while (true)
            {
                var line = await process.StandardOutput.ReadLineAsync().ConfigureAwait(false);
                if (line == null)
                    break;
                line = line.Trim();
                if (line.Length == 0)
                    continue;

                try
                {
                    using var document = JsonDocument.Parse(line);
                    var root = document.RootElement;
                    if (root.TryGetProperty("ready", out var ready) && ready.ValueKind == JsonValueKind.True)
                    {
                        readyTcs.TrySetResult(true);
                        continue;
                    }

                    var id = root.TryGetProperty("id", out var idElement) && idElement.TryGetInt32(out var parsedId)
                        ? parsedId
                        : 0;
                    TaskCompletionSource<NeuralReply>? completion;
                    lock (_sync)
                    {
                        _pending.TryGetValue(id, out completion);
                        if (completion != null)
                            _pending.Remove(id);
                    }

                    if (completion == null)
                        continue;

                    var ok = root.TryGetProperty("ok", out var okElement) &&
                             okElement.ValueKind == JsonValueKind.True;
                    if (ok)
                    {
                        var path = root.TryGetProperty("path", out var pathElement)
                            ? pathElement.GetString() ?? string.Empty
                            : string.Empty;
                        var duration = root.TryGetProperty("duration", out var durationElement) &&
                                       durationElement.TryGetDouble(out var parsedDuration)
                            ? parsedDuration
                            : 0;
                        if (string.IsNullOrWhiteSpace(path) || duration <= 0)
                            completion.TrySetResult(NeuralReply.Fail("O sintetizador neural devolveu uma resposta inválida."));
                        else
                            completion.TrySetResult(NeuralReply.Success(path, duration));
                    }
                    else
                    {
                        var error = root.TryGetProperty("error", out var errorElement)
                            ? errorElement.GetString()
                            : null;
                        completion.TrySetResult(NeuralReply.Fail(
                            string.IsNullOrWhiteSpace(error) ? "Falha na síntese de voz neural." : error!));
                    }
                }
                catch (JsonException)
                {
                    AddStderr("stdout inesperado do worker: " + Truncate(line, 300));
                }
            }
        }
        catch (Exception ex)
        {
            AddStderr(ex.Message);
        }
        finally
        {
            List<TaskCompletionSource<NeuralReply>> pending;
            lock (_sync)
            {
                if (ReferenceEquals(_worker, process))
                {
                    _worker = null;
                    _stdin = null;
                    _readyTcs = null;
                }
                pending = _pending.Values.ToList();
                _pending.Clear();
            }

            var failure = new InvalidOperationException(BuildWorkerFailure(process));
            if (!readyTcs.Task.IsCompleted)
                readyTcs.TrySetException(failure);
            foreach (var completion in pending)
                completion.TrySetException(failure);

            try { KillProcess(process); } catch { }
        }
    }

    private async Task ReadStderrLoopAsync(Process process)
    {
        try
        {
            while (true)
            {
                var line = await process.StandardError.ReadLineAsync().ConfigureAwait(false);
                if (line == null)
                    break;
                line = line.Trim();
                if (line.Length > 0)
                    AddStderr(line);
            }
        }
        catch { }
    }

    private void AddStderr(string line)
    {
        lock (_sync)
        {
            _stderrTail.AddLast(Truncate(line, 500));
            while (_stderrTail.Count > 20)
                _stderrTail.RemoveFirst();
        }
    }

    private string BuildWorkerFailure(Process process)
    {
        string tail;
        lock (_sync)
            tail = string.Join(" | ", _stderrTail);

        var exit = string.Empty;
        try
        {
            if (process.HasExited)
                exit = " (código " + process.ExitCode.ToString(CultureInfo.InvariantCulture) + ")";
        }
        catch { }

        return string.IsNullOrWhiteSpace(tail)
            ? "O sintetizador neural encerrou inesperadamente" + exit + "."
            : tail + exit + ".";
    }

    private void CancelWorkerIfSame(Process process)
    {
        lock (_sync)
        {
            if (ReferenceEquals(_worker, process))
            {
                _worker = null;
                _stdin = null;
                _readyTcs = null;
            }
        }
        KillProcess(process);
    }

    private static void KillProcess(Process? process)
    {
        if (process == null)
            return;
        try
        {
            if (!process.HasExited)
            {
                process.Kill(true);
                process.WaitForExit(1000);
            }
        }
        catch { }
        try { process.Dispose(); } catch { }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
                Directory.Delete(path, true);
        }
        catch { }
    }

    private static string Truncate(string value, int max)
    {
        if (string.IsNullOrEmpty(value) || value.Length <= max)
            return value ?? string.Empty;
        return value[..max];
    }
}
