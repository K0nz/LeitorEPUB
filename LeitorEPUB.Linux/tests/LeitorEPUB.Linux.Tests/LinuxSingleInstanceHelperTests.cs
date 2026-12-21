using System.Net.Sockets;
using System.Text;
using LeitorEPUB.Helpers;

namespace LeitorEPUB.Tests;

public class LinuxSingleInstanceHelperTests
{
    private static string NewSocketPath()
    {
        var dir = Path.Combine(Path.GetTempPath(), "leitor-epub-single-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "instance.sock");
    }

    [Fact]
    public async Task SecondInstanceIsRejectedAndFirstReceivesThePath()
    {
        var path = NewSocketPath();
        try
        {
            using var first = new SingleInstanceHelper(path);
            Assert.True(first.IsFirstInstance);

            var received = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            first.StartListening(value =>
            {
                if (value != null)
                    received.TrySetResult(value);
            });

            using (var second = new SingleInstanceHelper(path))
            {
                Assert.False(second.IsFirstInstance);
            }

            using (var sender = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified))
            {
                sender.Connect(new UnixDomainSocketEndPoint(path));
                sender.Send(Encoding.UTF8.GetBytes("/home/user/Livros/meu livro.epub\n"));
            }

            var value = await received.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal("/home/user/Livros/meu livro.epub", value);
        }
        finally
        {
            try { Directory.Delete(Path.GetDirectoryName(path)!, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task EmptyPathIsDeliveredAsNull()
    {
        var path = NewSocketPath();
        try
        {
            using var first = new SingleInstanceHelper(path);
            Assert.True(first.IsFirstInstance);
            var received = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            first.StartListening(value => received.TrySetResult(value));

            using (var sender = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified))
            {
                sender.Connect(new UnixDomainSocketEndPoint(path));
                sender.Send(Encoding.UTF8.GetBytes("\n"));
            }

            Assert.Null(await received.Task.WaitAsync(TimeSpan.FromSeconds(3)));
        }
        finally
        {
            try { Directory.Delete(Path.GetDirectoryName(path)!, recursive: true); } catch { }
        }
    }

    [Fact]
    public void AbandonedSocketFileIsReplaced()
    {
        var path = NewSocketPath();
        try
        {
            var stale = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            stale.Bind(new UnixDomainSocketEndPoint(path));
            // Não escuta: simula soquete deixado por uma execução encerrada.
            stale.Dispose();

            using var first = new SingleInstanceHelper(path);
            Assert.True(first.IsFirstInstance);
        }
        finally
        {
            try { Directory.Delete(Path.GetDirectoryName(path)!, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task TrySend_UsesXdgRuntimeDirectorySocket()
    {
        var runtime = Path.Combine(Path.GetTempPath(), "leitor-epub-runtime-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(runtime);
        var oldRuntime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        Environment.SetEnvironmentVariable("XDG_RUNTIME_DIR", runtime);
        try
        {
            using var first = new SingleInstanceHelper();
            Assert.True(first.IsFirstInstance);
            var received = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            first.StartListening(value => received.TrySetResult(value));

            Assert.True(SingleInstanceHelper.TrySend("/tmp/livro.epub", TimeSpan.FromSeconds(2)));
            Assert.Equal("/tmp/livro.epub", await received.Task.WaitAsync(TimeSpan.FromSeconds(3)));
        }
        finally
        {
            Environment.SetEnvironmentVariable("XDG_RUNTIME_DIR", oldRuntime);
            try { Directory.Delete(runtime, recursive: true); } catch { }
        }
    }
}
