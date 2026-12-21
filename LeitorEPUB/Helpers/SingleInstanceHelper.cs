using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace LeitorEPUB.Helpers;

/// <summary>
/// Mantém uma única instância do leitor. A segunda instância entrega o arquivo
/// recebido do Windows à primeira e encerra, em vez de abrir outra janela e
/// disputar o mesmo progresso.
/// </summary>
public sealed class SingleInstanceHelper : IDisposable
{
    private const string MutexName = @"Local\LeitorEPUB.SingleInstance";
    private const string PipeName = "LeitorEPUB.SingleInstance.v1";

    private readonly Mutex? _mutex;
    private readonly CancellationTokenSource _stop = new();
    private Task? _listener;
    private bool _ownsMutex;

    public bool IsFirstInstance { get; }

    public SingleInstanceHelper()
    {
        try
        {
            _mutex = new Mutex(false, MutexName);
            _ownsMutex = _mutex.WaitOne(0);
            IsFirstInstance = _ownsMutex;
        }
        catch
        {
            // Sem nome global disponível, ainda é melhor abrir o leitor do que
            // impedir o aplicativo de iniciar.
            IsFirstInstance = true;
        }
    }

    /// <summary>
    /// Entrega o caminho do arquivo (ou apenas ativa a janela, quando vazio)
    /// para a instância que já está aberta.
    /// </summary>
    public static bool TrySend(string? path, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;

        while (DateTime.UtcNow < deadline)
        {
            try
            {
                using var client = new NamedPipeClientStream(
                    ".", PipeName, PipeDirection.Out, PipeOptions.None);
                client.Connect(250);
                using var writer = new StreamWriter(
                    client, new UTF8Encoding(false), 1024, leaveOpen: false)
                {
                    AutoFlush = true
                };
                writer.WriteLine(path ?? string.Empty);
                return true;
            }
            catch (TimeoutException)
            {
                // A primeira instância pode ainda estar criando o pipe.
            }
            catch (IOException)
            {
                // Mesma situação: tenta de novo até o prazo.
            }
            catch
            {
                return false;
            }

            Thread.Sleep(120);
        }

        return false;
    }

    public void StartListening(Action<string?> onRequest)
    {
        if (!IsFirstInstance || _listener != null)
            return;

        _listener = Task.Run(() => ListenAsync(onRequest, _stop.Token));
    }

    private static async Task ListenAsync(
        Action<string?> onRequest,
        CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                using var server = new NamedPipeServerStream(
                    PipeName,
                    PipeDirection.In,
                    1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);

                await server.WaitForConnectionAsync(cancellationToken)
                    .ConfigureAwait(false);

                using var reader = new StreamReader(
                    server, Encoding.UTF8, detectEncodingFromByteOrderMarks: false,
                    bufferSize: 1024, leaveOpen: false);
                var line = await reader.ReadLineAsync(cancellationToken)
                    .ConfigureAwait(false);

                onRequest(string.IsNullOrWhiteSpace(line) ? null : line);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                // Um cliente que fecha no meio não deve encerrar o listener.
                try
                {
                    await Task.Delay(150, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    public void Dispose()
    {
        _stop.Cancel();

        if (_ownsMutex && _mutex != null)
        {
            try { _mutex.ReleaseMutex(); } catch { }
        }

        _mutex?.Dispose();
        _stop.Dispose();
    }
}
