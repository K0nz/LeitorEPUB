using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace LeitorEPUB.Services;

public sealed class SsipReply
{
    public SsipReply(int code, IReadOnlyList<string> lines, string text)
    {
        Code = code;
        Lines = lines;
        Text = text;
    }

    public int Code { get; }
    public IReadOnlyList<string> Lines { get; }
    public string Text { get; }
    public bool IsSuccess => Code >= 200 && Code < 300;
}

/// <summary>
/// Cliente mínimo do protocolo SSIP do speech-dispatcher sobre soquete Unix.
/// As respostas de comando são entregues por fila; eventos 70x (BEGIN, END,
/// CANCEL...) são despachados com o id da mensagem de fala correspondente.
/// </summary>
public sealed class SsipClient : IDisposable
{
    private readonly Socket _socket;
    private readonly NetworkStream _stream;
    private readonly StreamReader _reader;
    private readonly StreamWriter _writer;
    private readonly BlockingCollection<string> _replies = new();
    private readonly SemaphoreSlim _ioLock = new(1, 1);
    private volatile bool _faulted;
    private volatile bool _disposed;
    private string _faultMessage = string.Empty;
    private int _eventMessageId;
    private readonly List<string> _eventPayloads = new();

    public event Action<int, string, int>? EventReceived;
    public event Action<string>? Faulted;

    public bool IsConnected => !_faulted && !_disposed;

    private SsipClient(Socket socket)
    {
        _socket = socket;
        _stream = new NetworkStream(socket, ownsSocket: true);
        _reader = new StreamReader(_stream, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: false, 4096, leaveOpen: true);
        _writer = new StreamWriter(_stream, new UTF8Encoding(false), 4096, leaveOpen: true);
        var thread = new Thread(ReadLoop)
        {
            IsBackground = true,
            Name = "LeitorEPUB-SSIP"
        };
        thread.Start();
    }

    public static SsipClient Connect(string socketPath, int timeoutMs = 1500)
    {
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            var task = socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath));
            if (!task.Wait(timeoutMs))
                throw new TimeoutException("Tempo esgotado ao conectar ao speech-dispatcher.");
            return new SsipClient(socket);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private void ReadLoop()
    {
        try
        {
            string? line;
            while ((line = _reader.ReadLine()) != null)
            {
                if (TryGetEventCode(line, out var code, out var isFinal))
                {
                    var payload = line.Length > 4 ? line.Substring(4) : string.Empty;
                    if (!isFinal)
                    {
                        // A primeira linha intermediária traz o id da mensagem
                        // de fala; a segunda traz o id do cliente. Nas demais
                        // (INDEX MARK) guardamos o conteúdo para entregar no fim.
                        if (_eventMessageId == 0 &&
                            int.TryParse(payload, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
                        {
                            _eventMessageId = id;
                        }
                        else if (_eventPayloads.Count < 2)
                        {
                            _eventPayloads.Add(payload);
                        }
                        continue;
                    }

                    var messageId = _eventMessageId;
                    _eventMessageId = 0;
                    // Para INDEX MARK o nome da marca é o último dado recebido
                    // antes da linha final; para os demais eventos vale a linha final.
                    string text;
                    if (code == 700 && _eventPayloads.Count > 0)
                        text = _eventPayloads[^1];
                    else if (code == 700)
                        text = payload;
                    else
                        text = payload;
                    _eventPayloads.Clear();
                    try { EventReceived?.Invoke(code, text, messageId); } catch { }
                    continue;
                }

                try { _replies.Add(line); } catch (InvalidOperationException) { break; }
            }

            MarkFaulted("A conexão com o speech-dispatcher foi encerrada.");
        }
        catch (Exception ex) when (!_disposed)
        {
            MarkFaulted(ex.Message);
        }
        catch
        {
            // Descarte durante o Dispose.
        }
    }

    private static bool TryGetEventCode(string line, out int code, out bool isFinal)
    {
        code = 0;
        isFinal = false;
        if (line.Length < 4 || line[0] != '7' ||
            !char.IsDigit(line[1]) || !char.IsDigit(line[2]) ||
            (line[3] != ' ' && line[3] != '-'))
        {
            return false;
        }

        code = (line[0] - '0') * 100 + (line[1] - '0') * 10 + (line[2] - '0');
        isFinal = line[3] == ' ';
        return true;
    }

    private void MarkFaulted(string message)
    {
        if (_faulted || _disposed)
            return;

        _faulted = true;
        _faultMessage = message;
        try { _replies.CompleteAdding(); } catch { }
        try { Faulted?.Invoke(message); } catch { }
    }

    private SsipReply SendCore(string command, int timeoutMs)
    {
        if (_faulted || _disposed)
            throw new IOException(_faultMessage.Length > 0 ? _faultMessage : "speech-dispatcher desconectado.");

        _writer.Write(command);
        _writer.Write("\r\n");
        _writer.Flush();
        return ReadReply(timeoutMs);
    }

    private SsipReply ReadReply(int timeoutMs)
    {
        var lines = new List<string>();
        var deadline = Environment.TickCount64 + timeoutMs;
        while (true)
        {
            var remaining = (int)(deadline - Environment.TickCount64);
            if (remaining < 0)
                remaining = 0;

            string? line;
            try
            {
                if (!_replies.TryTake(out line, remaining))
                {
                    if (_faulted)
                        throw new IOException(_faultMessage.Length > 0 ? _faultMessage : "speech-dispatcher desconectado.");
                    throw new TimeoutException("Tempo esgotado aguardando resposta do speech-dispatcher.");
                }
            }
            catch (ObjectDisposedException)
            {
                throw new IOException("speech-dispatcher desconectado.");
            }
            catch (InvalidOperationException)
            {
                throw new IOException(_faultMessage.Length > 0 ? _faultMessage : "speech-dispatcher desconectado.");
            }

            if (line == null)
                continue;

            lines.Add(line);
            if (IsFinalReply(line))
            {
                var code = (line[0] - '0') * 100 + (line[1] - '0') * 10 + (line[2] - '0');
                return new SsipReply(code, lines, line);
            }
        }
    }

    private static bool IsFinalReply(string line)
    {
        return line.Length >= 4 &&
               char.IsDigit(line[0]) && char.IsDigit(line[1]) && char.IsDigit(line[2]) &&
               line[3] == ' ';
    }

    public SsipReply Send(string command, int timeoutMs = 10000)
    {
        _ioLock.Wait();
        try
        {
            return SendCore(command, timeoutMs);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public bool TryCommand(string command, int timeoutMs = 1500)
    {
        try
        {
            return Send(command, timeoutMs).IsSuccess;
        }
        catch
        {
            return false;
        }
    }

    public byte[] GetIcon()
    {
        var reply = Send("GET self ICON", 2000);
        if (!reply.IsSuccess)
            return Array.Empty<byte>();

        var builder = new StringBuilder();
        foreach (var line in reply.Lines)
        {
            if (line.Length > 4 && line[3] == '-')
            {
                builder.Append(line.Substring(4));
                builder.Append('\n');
            }
        }

        return Encoding.UTF8.GetBytes(builder.ToString());
    }

    public bool TryPause() => TryCommand("PAUSE self");

    public bool TryResume() => TryCommand("RESUME self");

    /// <summary>
    /// Interrompe a fala atual e o restante da fila. Retomar antes garante que
    /// uma fala pausada também seja finalizada pelo servidor.
    /// </summary>
    public void TryStop()
    {
        try
        {
            _ioLock.Wait();
        }
        catch
        {
            return;
        }

        try
        {
            if (_faulted || _disposed)
                return;

            // RESUME antes de CANCEL garante que uma fala pausada também seja
            // finalizada e gere o evento de cancelamento correspondente.
            TrySendCore("RESUME self");
            TrySendCore("CANCEL self");
        }
        finally
        {
            try { _ioLock.Release(); } catch { }
        }
    }

    private bool TrySendCore(string command)
    {
        try
        {
            return SendCore(command, 1500).IsSuccess;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Envia um texto para fala. O id da mensagem devolvido pelo servidor é
    /// informado antes do corpo ser transmitido, para que os eventos de fim
    /// nunca cheguem antes do registro no chamador.
    /// </summary>
    public int Speak(string text, int rate, Action<int>? onMessageId = null, int timeoutMs = 10000)
    {
        _ioLock.Wait();
        try
        {
            if (_faulted || _disposed)
                throw new IOException(_faultMessage.Length > 0 ? _faultMessage : "speech-dispatcher desconectado.");

            // A velocidade vale para o próximo trecho; se o comando falhar,
            // a fala continua com a velocidade anterior.
            try { SendCore("SET self RATE " + rate.ToString(CultureInfo.InvariantCulture), 1500); } catch (TimeoutException) { throw; }
            catch (IOException) { throw; }
            catch { }

            var reply = SendCore("SPEAK", timeoutMs);
            if (reply.Code != 230)
                throw new InvalidOperationException("O speech-dispatcher recusou a fala: " + reply.Text);

            // 230 apenas autoriza o envio dos dados; a mensagem só é aceita
            // (225, com o id) depois do bloco terminado por um ponto isolado.
            WriteSpeakBody(text);
            var queued = ReadReply(timeoutMs);
            if (queued.Code != 225)
                throw new InvalidOperationException("O speech-dispatcher recusou a fala: " + queued.Text);

            var messageId = 0;
            foreach (var line in queued.Lines)
            {
                if (line.StartsWith("225-", StringComparison.Ordinal) &&
                    int.TryParse(line.AsSpan(4), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
                {
                    messageId = parsed;
                    break;
                }
            }

            onMessageId?.Invoke(messageId);
            return messageId;
        }
        finally
        {
            _ioLock.Release();
        }
    }

    private void WriteSpeakBody(string text)
    {
        var normalized = (text ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n');
        foreach (var line in normalized.Split('\n'))
        {
            // Uma linha composta só por ponto encerraria o bloco de dados.
            var safe = line == "." ? " ." : line;
            _writer.Write(safe);
            _writer.Write("\r\n");
        }

        _writer.Write(".\r\n");
        _writer.Flush();
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        try { _socket.Shutdown(SocketShutdown.Both); } catch { }
        try { _socket.Dispose(); } catch { }
        try { _stream.Dispose(); } catch { }
        try { _replies.Dispose(); } catch { }
        _ioLock.Dispose();
    }
}
