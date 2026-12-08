using System;
using System.IO;

namespace LeitorEPUB.Helpers;

/// <summary>
/// Log simples para falhas que não devem interromper o aplicativo, como
/// gravação de preferências ou abertura de um EPUB inválido.
/// </summary>
public static class AppLog
{
    public static void Write(string message)
    {
        try
        {
            var directory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LeitorEPUB");

            Directory.CreateDirectory(directory);
            File.AppendAllText(
                Path.Combine(directory, "error.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}");
        }
        catch
        {
            // O log é opcional; nunca deve esconder o erro original.
        }
    }
}
