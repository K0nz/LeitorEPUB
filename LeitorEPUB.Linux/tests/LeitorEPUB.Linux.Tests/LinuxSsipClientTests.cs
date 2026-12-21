using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Text;
using LeitorEPUB.Services;

namespace LeitorEPUB.Tests;

public class LinuxSsipClientTests
{
    [Fact]
    public void Send_ReadsMultilineReplyAndReturnsFinalStatus()
    {
        using var server = new FakeSsipServer();
        server.Responder = command => command == "HELLO"
            ? new[]
            {
                "249-portuguese\tpt\tnone\t...",
                "249-english\ten\tnone\t...",
                "249 OK VOICES LISTED"
            }
            : null;

        using var client = SsipClient.Connect(server.SocketPath, 1000);
        var reply = client.Send("HELLO", 2000);

        Assert.True(reply.IsSuccess);
        Assert.Equal(249, reply.Code);
        Assert.Equal("249 OK VOICES LISTED", reply.Text);
        Assert.Equal(3, reply.Lines.Count);
        Assert.Equal("249-portuguese\tpt\tnone\t...", reply.Lines[0]);
    }

    [Fact]
    public async Task Events_FollowOfficialMultilineFormatAndKeepMessageId()
    {
        using var server = new FakeSsipServer();
        using var client = SsipClient.Connect(server.SocketPath, 1000);

        var events = new ConcurrentQueue<(int Code, string Text, int MessageId)>();
        var markReceived = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var endReceived = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        client.EventReceived += (code, text, messageId) =>
        {
            events.Enqueue((code, text, messageId));
            if (code == 700) markReceived.TrySetResult(true);
            if (code == 702) endReceived.TrySetResult(true);
        };

        // INDEX_MARK: id da mensagem, id do cliente, marca e linha final.
        server.SendRawLines("700-42", "700-7", "700-cap-1", "700 END");
        // BEGIN / END.
        server.SendRawLines("701-42", "701-7", "701 BEGIN");
        server.SendRawLines("702-42", "702-7", "702 END");
        // CANCELED.
        server.SendRawLines("703-43", "703-7", "703 CANCELED");

        await markReceived.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await endReceived.Task.WaitAsync(TimeSpan.FromSeconds(3));

        // Aguarda o evento de cancelamento chegar na fila.
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(3);
        while (!events.Any(e => e.Code == 703) && DateTime.UtcNow < deadline)
            await Task.Delay(20);

        Assert.Contains(events, e => e.Code == 701 && e.Text == "BEGIN" && e.MessageId == 42);
        Assert.Contains(events, e => e.Code == 702 && e.Text == "END" && e.MessageId == 42);
        var mark = Assert.Single(events, e => e.Code == 700);
        Assert.Equal("cap-1", mark.Text);
        Assert.Equal(42, mark.MessageId);
        Assert.Contains(events, e => e.Code == 703 && e.Text == "CANCELED" && e.MessageId == 43);
    }

    [Fact]
    public void Speak_SendsRateAndBodyAndReturnsMessageId()
    {
        using var server = new FakeSsipServer();
        server.Responder = command =>
            command.StartsWith("SET self RATE ", StringComparison.Ordinal)
                ? new[] { "203 OK RATE SET" }
                : null;

        using var client = SsipClient.Connect(server.SocketPath, 1000);
        var reportedId = -1;
        var id = client.Speak("Olá mundo\n.\nfim", 25, value => reportedId = value, 3000);

        Assert.Equal(9, id);
        Assert.Equal(9, reportedId);
        Assert.Contains("SPEAK", server.Commands);
        Assert.Contains("SET self RATE 25", server.Commands);
        Assert.Equal(new[] { "Olá mundo", " .", "fim" }, server.LastSpeakBody);
    }

    [Fact]
    public async Task Faulted_IsRaisedWhenServerClosesConnection()
    {
        using var server = new FakeSsipServer();
        using var client = SsipClient.Connect(server.SocketPath, 1000);
        var faulted = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.Faulted += message => faulted.TrySetResult(message);

        server.Dispose();

        var message = await faulted.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.False(string.IsNullOrWhiteSpace(message));
        Assert.False(client.IsConnected);
        Assert.Throws<IOException>(() => client.Send("HELLO", 1000));
    }

    [Fact]
    public async Task TtsService_InitializesFromSsipAndReadsThroughSpeechEvents()
    {
        using var server = new FakeSsipServer();
        server.Responder = command =>
        {
            if (command == "LIST SYNTHESIS_VOICES")
                return new[]
                {
                    "249-portuguese\tpt\tnone\t...",
                    "249-english\ten\tnone\t...",
                    "249 OK VOICES LISTED"
                };
            return null;
        };

        var spoken = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        server.OnSpeakBody = (body, srv) =>
        {
            spoken.TrySetResult(string.Join("\n", body));
            srv.SendRawLines("701-9", "701-1", "701 BEGIN");
            srv.SendRawLines("702-9", "702-1", "702 END");
        };

        // Isola o teste das vozes neurais instaladas na pasta do usuário:
        // aqui queremos validar apenas o caminho SSIP/espeak.
        var tts = new TtsService(server.SocketPath, new NeuralInstallations { Root = string.Empty });
        try
        {
            Assert.True(tts.IsAvailable);
            Assert.Equal(2, tts.AvailableVoices.Count);
            Assert.Equal("portuguese", tts.CurrentVoiceName);
            Assert.Equal("portuguese", tts.CurrentVoice);
            Assert.StartsWith("pt", tts.GetCurrentVoiceLanguageCode(), StringComparison.OrdinalIgnoreCase);

            Assert.Equal("english", tts.SelectVoiceForLanguage("en"));
            Assert.Equal("en", tts.GetCurrentVoiceLanguageCode());
            Assert.Equal("en", tts.CurrentLanguage);
            Assert.True(tts.SetVoiceByDescription("portuguese"));
            Assert.Equal("portuguese", tts.CurrentVoiceName);

            Assert.True(tts.StartReading(new List<string> { "Olá mundo." }, 0));
            var body = await spoken.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal("Olá mundo.", body);

            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(3);
            while (tts.IsPlaying && DateTime.UtcNow < deadline)
                await Task.Delay(25);
            Assert.False(tts.IsPlaying);
            Assert.True(string.IsNullOrEmpty(tts.PlaybackError));
        }
        finally
        {
            tts.Cleanup();
        }
    }

    [Fact]
    public void TtsService_UsesThreePartClientNameAndSurvivesRejectedHello()
    {
        using var server = new FakeSsipServer();
        server.Responder = command =>
        {
            if (command.StartsWith("SET self CLIENT_NAME ", StringComparison.Ordinal))
                return new[] { "311 ERR COULDNT SET CLIENT_NAME" };
            if (command == "LIST SYNTHESIS_VOICES")
                return new[]
                {
                    "249-portuguese (brazil)\tpt\tBrazil",
                    "249 OK VOICES LISTED"
                };
            return null;
        };

        var tts = new TtsService(server.SocketPath, new NeuralInstallations { Root = string.Empty });
        try
        {
            Assert.True(tts.IsAvailable);
            Assert.Single(tts.AvailableVoices);
            var hello = Assert.Single(server.Commands, c => c.StartsWith("SET self CLIENT_NAME ", StringComparison.Ordinal));
            Assert.Equal("user:leitor:" + Environment.ProcessId, hello.Substring("SET self CLIENT_NAME ".Length));
            Assert.Equal(3, hello.Substring("SET self CLIENT_NAME ".Length).Split(':').Length);
        }
        finally
        {
            tts.Cleanup();
        }
    }

    private sealed class FakeSsipServer : IDisposable
    {
        private readonly Socket _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly object _writeGate = new();
        private readonly string _dir;
        private StreamWriter? _writer;
        private NetworkStream? _stream;
        private int _disposed;

        public string SocketPath { get; }
        public ConcurrentQueue<string> Commands { get; } = new();
        public Func<string, string[]?>? Responder { get; set; }
        public Action<List<string>, FakeSsipServer>? OnSpeakBody { get; set; }
        public List<string> LastSpeakBody { get; private set; } = new();

        public FakeSsipServer()
        {
            _dir = Path.Combine(Path.GetTempPath(), "leitor-epub-ssip-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            SocketPath = Path.Combine(_dir, "test.sock");
            _listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            _listener.Bind(new UnixDomainSocketEndPoint(SocketPath));
            _listener.Listen(2);
            _ = Task.Run(AcceptLoopAsync);
        }

        private async Task AcceptLoopAsync()
        {
            try
            {
                using var socket = await _listener.AcceptAsync(_cts.Token).ConfigureAwait(false);
                _stream = new NetworkStream(socket, ownsSocket: false);
                using var reader = new StreamReader(_stream, new UTF8Encoding(false), false, 4096, leaveOpen: true);
                var writer = new StreamWriter(_stream, new UTF8Encoding(false), 4096, leaveOpen: true)
                {
                    NewLine = "\r\n",
                    AutoFlush = false
                };
                lock (_writeGate)
                    _writer = writer;

                while (!_cts.IsCancellationRequested)
                {
                    var line = await reader.ReadLineAsync(_cts.Token).ConfigureAwait(false);
                    if (line == null)
                        break;

                    Commands.Enqueue(line);
                    if (line == "SPEAK")
                    {
                        await WriteLinesCoreAsync(new[] { "230 OK RECEIVING DATA" }).ConfigureAwait(false);
                        var body = new List<string>();
                        while (true)
                        {
                            var bodyLine = await reader.ReadLineAsync(_cts.Token).ConfigureAwait(false);
                            if (bodyLine == null || bodyLine == ".")
                                break;
                            body.Add(bodyLine);
                        }

                        LastSpeakBody = body;
                        await WriteLinesCoreAsync(new[] { "225-9", "225 OK MESSAGE QUEUED" }).ConfigureAwait(false);
                        try { OnSpeakBody?.Invoke(body, this); } catch { }
                        continue;
                    }

                    var response = Responder?.Invoke(line);
                    if (response != null)
                        await WriteLinesCoreAsync(response).ConfigureAwait(false);
                    else
                        await WriteLinesCoreAsync(new[] { "200 OK" }).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (SocketException) { }
            catch (IOException) { }
        }

        public void SendRawLines(params string[] lines)
        {
            try { WriteLinesCoreAsync(lines).GetAwaiter().GetResult(); } catch { }
        }

        private async Task WriteLinesCoreAsync(IEnumerable<string> lines)
        {
            StreamWriter? writer;
            lock (_writeGate)
                writer = _writer;
            if (writer == null)
                return;

            lock (_writeGate)
            {
                foreach (var line in lines)
                    writer.WriteLine(line);
                writer.Flush();
            }

            await Task.CompletedTask;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            try { _cts.Cancel(); } catch { }
            try { _listener.Dispose(); } catch { }
            try { _writer?.Dispose(); } catch { }
            try { _stream?.Dispose(); } catch { }
            try { _cts.Dispose(); } catch { }
            try { File.Delete(SocketPath); } catch { }
            try { Directory.Delete(_dir, recursive: true); } catch { }
        }
    }
}
