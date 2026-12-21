using System.Diagnostics;
using System.IO;
using System.Text;
using LeitorEPUB.Services;

namespace LeitorEPUB.Tests;

public class NeuralTtsClientTests
{
    private const string FakeWorkerScript = """
import json
import os
import sys
import wave

args = sys.argv[1:]
workdir = ""
i = 0
while i < len(args):
    if args[i] == "--work-dir" and i + 1 < len(args):
        workdir = args[i + 1]
        i += 2
    else:
        i += 1
if not workdir:
    workdir = os.path.dirname(os.path.abspath(__file__))
os.makedirs(workdir, exist_ok=True)

def emit(payload):
    sys.stdout.write(json.dumps(payload) + "\n")
    sys.stdout.flush()

emit({"ready": True, "engine": "fake"})

for line in sys.stdin:
    line = line.strip()
    if not line:
        continue
    rid = None
    try:
        request = json.loads(line)
        rid = request.get("id")
        text = (request.get("text") or "").strip()
        if not text:
            raise ValueError("texto vazio")
        if text == "ERRO":
            raise RuntimeError("falha simulada do worker")
        path = os.path.join(workdir, "fake-%s.wav" % rid)
        rate = 8000
        frames = int(rate * 0.12)
        with wave.open(path, "wb") as wav:
            wav.setnchannels(1)
            wav.setsampwidth(2)
            wav.setframerate(rate)
            wav.writeframes(b"\x00\x00" * frames)
        emit({"id": rid, "ok": True, "path": path, "duration": 0.12, "sample_rate": rate})
    except Exception as exc:
        emit({"id": rid, "ok": False, "error": "%s: %s" % (type(exc).__name__, exc)})
""";

    private static string? FindPython()
    {
        var fromEnv = Environment.GetEnvironmentVariable("LEITOREPUB_PYTHON");
        if (!string.IsNullOrWhiteSpace(fromEnv) && File.Exists(fromEnv))
            return fromEnv;

        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var name in new[] { "python.exe", "python3.exe" })
            {
                try
                {
                    var candidate = Path.Combine(dir.Trim('"'), name);
                    if (File.Exists(candidate))
                        return candidate;
                }
                catch { }
            }
        }

        return null;
    }

    private static bool IsUsablePython(string python)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = python,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add("import sys; print(sys.version_info[0]*100+sys.version_info[1])");
            using var process = Process.Start(psi);
            if (process == null)
                return false;
            var output = process.StandardOutput.ReadToEnd().Trim();
            if (!process.WaitForExit(10000) || process.ExitCode != 0)
                return false;
            return int.TryParse(output, out var version) && version >= 308;
        }
        catch
        {
            return false;
        }
    }

    private static string? ResolvePython()
    {
        var python = FindPython();
        return python != null && IsUsablePython(python) ? python : null;
    }

    [Fact]
    public async Task NeuralTtsClient_UsesPersistentWorkerRestartsAndReportsErrors()
    {
        var python = ResolvePython();
        if (python == null)
            return;

        var root = Path.Combine(Path.GetTempPath(), "leitor-neural-client-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var worker = Path.Combine(root, "fake_worker.py");
            File.WriteAllText(worker, FakeWorkerScript, new UTF8Encoding(false));
            using var client = new NeuralTtsClient(NeuralBackend.Piper, python, worker);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

            var first = await client.SynthesizeAsync("Olá mundo.", null, null, "/fake/model.onnx", 1.0, cts.Token);
            Assert.True(File.Exists(first.Path));
            Assert.Equal(0.12, first.DurationSeconds, 3);

            var second = await client.SynthesizeAsync("Segunda frase.", null, null, "/fake/model.onnx", 1.25, cts.Token);
            Assert.True(File.Exists(second.Path));
            Assert.NotEqual(first.Path, second.Path);

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                client.SynthesizeAsync("ERRO", null, null, "/fake/model.onnx", 1.0, cts.Token));
            Assert.Contains("falha simulada do worker", error.Message);

            // Depois de um erro de síntese o mesmo worker continua atendendo.
            var third = await client.SynthesizeAsync("Depois do erro.", null, null, "/fake/model.onnx", 1.0, cts.Token);
            Assert.True(File.Exists(third.Path));

            // CancelAll encerra o worker, apaga os temporários e a próxima
            // síntese inicia um worker novo automaticamente.
            client.CancelAll();
            Assert.False(File.Exists(first.Path));
            Assert.False(File.Exists(third.Path));

            var restarted = await client.SynthesizeAsync("Reiniciado.", null, null, "/fake/model.onnx", 1.0, cts.Token);
            Assert.True(File.Exists(restarted.Path));

            // Kokoro envia voz, idioma e caminhos do modelo ao worker.
            var kokoro = Path.Combine(root, "kokoro_worker.py");
            File.WriteAllText(kokoro, FakeWorkerScript, new UTF8Encoding(false));
            using var kokoroClient = new NeuralTtsClient(
                NeuralBackend.Kokoro, python, kokoro, @"C:\fake\model.onnx", @"C:\fake\voices.bin");
            var kokoroAudio = await kokoroClient.SynthesizeAsync(
                "Bom dia.", "pf_dora", "pt-br", null, 1.0, cts.Token);
            Assert.True(File.Exists(kokoroAudio.Path));
            kokoroClient.CancelAll();
            Assert.False(File.Exists(kokoroAudio.Path));
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    [Fact]
    public async Task NeuralTtsClient_MissingPython_FailsWithClearMessage()
    {
        var missing = Path.Combine(Path.GetTempPath(), "python-inexistente-" + Guid.NewGuid().ToString("N") + ".exe");
        using var client = new NeuralTtsClient(NeuralBackend.Piper, missing, "worker-que-nao-existe.py");
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.SynthesizeAsync("Oi.", null, null, "/fake.onnx", 1.0, CancellationToken.None));
        Assert.Contains("sintetizador neural", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task NeuralTtsClient_WorkerExitMidRequest_FailsPendingRequest()
    {
        var python = ResolvePython();
        if (python == null)
            return;

        var root = Path.Combine(Path.GetTempPath(), "leitor-neural-crash-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            // Worker anuncia prontidão e encerra sem responder ao pedido.
            var script = "import json, sys\nprint(json.dumps({'ready': True}), flush=True)\nfor line in sys.stdin:\n    sys.exit(3)\n";
            var worker = Path.Combine(root, "crash_worker.py");
            File.WriteAllText(worker, script, new UTF8Encoding(false));
            using var client = new NeuralTtsClient(NeuralBackend.Piper, python, worker);
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                client.SynthesizeAsync("Oi.", null, null, "/fake.onnx", 1.0, CancellationToken.None));
            Assert.Contains("encerrou", error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("3", error.Message);

            // O worker é reiniciado no pedido seguinte (e falha de novo de forma limpa).
            var second = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                client.SynthesizeAsync("De novo.", null, null, "/fake.onnx", 1.0, CancellationToken.None));
            Assert.Contains("encerrou", second.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }
}
