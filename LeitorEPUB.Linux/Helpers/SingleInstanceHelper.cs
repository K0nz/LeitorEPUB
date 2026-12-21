using System;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace LeitorEPUB.Helpers;

/// <summary>
/// Instância única no Linux: um soquete de domínio Unix em XDG_RUNTIME_DIR.
/// A segunda instância entrega o caminho do .epub e encerra.
/// </summary>
public sealed class SingleInstanceHelper : IDisposable
{
    private Socket? _listener;
    private CancellationTokenSource? _cts;
    private readonly string _socketPath;

    public bool IsFirstInstance { get; }

    public SingleInstanceHelper() : this(GetDefaultSocketPath())
    {
    }

    public SingleInstanceHelper(string socketPath)
    {
        _socketPath = socketPath;

        try
        {
            var directory = Path.GetDirectoryName(_socketPath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);
        }
        catch { }

        IsFirstInstance = TryBind();
    }

    private static string GetDefaultSocketPath()
    {
        try
        {
            var runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
            if (!string.IsNullOrWhiteSpace(runtime) && Directory.Exists(runtime))
                return Path.Combine(runtime, "LeitorEPUB", "instance.sock");
        }
        catch { }

        var user = Environment.UserName;
        foreach (var ch in Path.GetInvalidFileNameChars())
            user = user.Replace(ch, '_');
        return Path.Combine(Path.GetTempPath(), $"LeitorEPUB-{user}.sock");
    }

    public static string GetSocketPath() => GetDefaultSocketPath();

    private bool TryBind()
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            Socket? socket = null;
            try
            {
                if (File.Exists(_socketPath) && attempt == 0)
                {
                    // Soquete abandonado de uma execução anterior: se ninguém
                    // atende, remove antes de tentar assumir.
                    if (CanConnect(_socketPath))
                        return false;
                    try { File.Delete(_socketPath); } catch { }
                }

                socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                socket.Bind(new UnixDomainSocketEndPoint(_socketPath));
                socket.Listen(4);
                _listener = socket;
                return true;
            }
            catch (SocketException)
            {
                socket?.Dispose();
                if (attempt == 0 && CanConnect(_socketPath))
                    return false;
            }
            catch
            {
                socket?.Dispose();
                return false;
            }
        }

        return false;
    }

    private static bool CanConnect(string socketPath)
    {
        try
        {
            using var probe = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            var task = probe.ConnectAsync(new UnixDomainSocketEndPoint(socketPath));
            if (!task.Wait(300))
                return false;
            return probe.Connected;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Envia o arquivo (ou string vazia) para a instância em execução.</summary>
    public static bool TrySend(string? path, TimeSpan timeout)
    {
        try
        {
            using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            var connect = socket.ConnectAsync(new UnixDomainSocketEndPoint(GetDefaultSocketPath()));
            if (!connect.Wait(timeout))
                return false;

            var payload = Encoding.UTF8.GetBytes((path ?? string.Empty).Replace('\n', ' ').Replace('\r', ' ') + "\n");
            socket.SendTimeout = (int)Math.Max(200, timeout.TotalMilliseconds);
            socket.Send(payload);
            try { socket.Shutdown(SocketShutdown.Send); } catch { }
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void StartListening(Action<string?> onPathReceived)
    {
        if (_listener == null)
            return;

        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        var listener = _listener;

        Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    using var client = await listener.AcceptAsync(token).ConfigureAwait(false);
                    using var stream = new NetworkStream(client, ownsSocket: false);
                    using var reader = new StreamReader(stream, Encoding.UTF8, false, 1024, leaveOpen: true);
                    var line = await reader.ReadLineAsync(token).ConfigureAwait(false);
                    var path = string.IsNullOrWhiteSpace(line) ? null : line.Trim();
                    onPathReceived(path);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch
                {
                    // Um cliente que fechou antes de enviar não derruba o ouvinte.
                }
            }
        }, token);
    }

    public void Dispose()
    {
        var ownsListener = _listener != null;
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Dispose(); } catch { }
        _listener = null;
        if (!ownsListener)
            return;

        try
        {
            if (File.Exists(_socketPath))
                File.Delete(_socketPath);
        }
        catch { }
    }
}
