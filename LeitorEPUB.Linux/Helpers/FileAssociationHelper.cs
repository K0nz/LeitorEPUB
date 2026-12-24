using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace LeitorEPUB.Helpers;

/// <summary>
/// Registro dos formatos de livro associáveis no Linux (EPUB, MOBI/AZW3 e
/// Markdown): cria/atualiza a entrada .desktop em ~/.local/share/applications,
/// instala o ícone e pede ao xdg-mime para ser o aplicativo padrão. Tudo no
/// perfil do usuário, sem administrador.
/// </summary>
public static class FileAssociationHelper
{
    public const string DesktopId = "leitor-epub.desktop";

    /// <summary>Tipos MIME dos formatos de livro que podem ser associados.</summary>
    public static readonly IReadOnlyList<string> MimeTypes = new[]
    {
        "application/epub+zip",
        "application/x-mobipocket-ebook",
        "application/vnd.amazon.mobi8-ebook",
        "text/markdown"
    };

    private static readonly string[] LegacyHtmlMimeTypes =
    {
        "text/html",
        "application/xhtml+xml"
    };

    public static string DesktopEntryDirectory =>
        Path.Combine(GetDataHome(), "applications");

    public static string DesktopEntryPath =>
        Path.Combine(DesktopEntryDirectory, DesktopId);

    public static string DesktopFilePath =>
        Environment.GetEnvironmentVariable("XDG_DESKTOP_FILE") is { Length: > 0 } custom &&
        File.Exists(custom)
            ? custom
            : DesktopEntryPath;

    private static string GetDataHome()
    {
        var xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        if (!string.IsNullOrWhiteSpace(xdg))
            return xdg;
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
    }

    private static string GetConfigHome()
    {
        var xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (!string.IsNullOrWhiteSpace(xdg))
            return xdg;
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
    }

    /// <summary>Monta o conteúdo do arquivo .desktop (função pura para testes).</summary>
    public static string BuildDesktopEntry(string execCommand, string iconName = "leitor-epub")
    {
        return string.Join("\n", new[]
        {
            "[Desktop Entry]",
            "Type=Application",
            "Version=1.0",
            "Name=Leitor EPUB",
            "Comment=Leitor de livros em voz alta",
            $"Exec={execCommand} %U",
            $"Icon={iconName}",
            "Terminal=false",
            "Categories=Office;Viewer;",
            $"MimeType={string.Join(";", MimeTypes)};",
            "StartupNotify=true",
            "StartupWMClass=LeitorEPUB",
            "Actions=open;",
            "",
            "[Desktop Action open]",
            "Name=Abrir livro",
            $"Exec={execCommand} %f",
            ""
        });
    }

    /// <summary>Escapa um caminho para o campo Exec conforme a especificação desktop.</summary>
    public static string QuoteExecArgument(string path)
    {
        var escaped = (path ?? string.Empty)
            .Replace("\\", "\\\\")
            .Replace("\"", "\\\"")
            .Replace("`", "\\`")
            .Replace("$", "\\$");
        return "\"" + escaped + "\"";
    }

    /// <summary>Comando Exec para o processo atual, lidando com execução via dotnet.</summary>
    public static string BuildExecCommand(string? processPath = null, string? assemblyPath = null)
    {
        processPath ??= Environment.ProcessPath ?? string.Empty;
        var fileName = Path.GetFileNameWithoutExtension(processPath);
        if (string.Equals(fileName, "dotnet", StringComparison.OrdinalIgnoreCase))
        {
            var dll = string.IsNullOrWhiteSpace(assemblyPath)
                ? Path.Combine(AppContext.BaseDirectory, "LeitorEPUB.dll")
                : Path.ChangeExtension(assemblyPath, ".dll");
            return QuoteExecArgument(processPath) + " " + QuoteExecArgument(dll);
        }

        return QuoteExecArgument(processPath);
    }

    public static bool Register(out string error)
    {
        error = string.Empty;
        try
        {
            Directory.CreateDirectory(DesktopEntryDirectory);

            var exec = BuildExecCommand();
            var desktopEntry = BuildDesktopEntry(exec);
            File.WriteAllText(DesktopEntryPath, desktopEntry, new UTF8Encoding(false));

            TryInstallIcon();
            RunQuiet("update-desktop-database", DesktopEntryDirectory);

            // Registra como candidato e tenta definir como padrão no perfil
            // apenas para os tipos MIME dos formatos de livro associáveis.
            TryRemoveLegacyHtmlDefaults();
            TrySetDefaultsViaMimeApps();
            foreach (var mimeType in MimeTypes)
                RunQuiet("xdg-mime", "default", DesktopId, mimeType);

            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public static bool IsDefaultForAllFormats
    {
        get
        {
            try
            {
                foreach (var mimeType in MimeTypes)
                {
                    if (!IsDefaultForMimeType(mimeType))
                        return false;
                }

                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    private static bool IsDefaultForMimeType(string mimeType)
    {
        try
        {
            var fromXdg = RunCapture("xdg-mime", "query", "default", mimeType).Trim();
            if (!string.IsNullOrEmpty(fromXdg))
                return fromXdg.Contains(DesktopId, StringComparison.OrdinalIgnoreCase);

            return IsDefaultInMimeApps(mimeType);
        }
        catch
        {
            return false;
        }
    }

    private static bool IsDefaultInMimeApps(string mimeType)
    {
        var path = Path.Combine(GetConfigHome(), "mimeapps.list");
        if (!File.Exists(path))
            return false;

        var inDefaults = false;
        foreach (var rawLine in File.ReadLines(path))
        {
            var line = rawLine.Trim();
            if (line.StartsWith("["))
            {
                inDefaults = line.Equals("[Default Applications]", StringComparison.OrdinalIgnoreCase);
                continue;
            }

            if (!inDefaults)
                continue;

            var separator = line.IndexOf('=');
            if (separator <= 0)
                continue;

            if (!line[..separator].Trim().Equals(mimeType, StringComparison.OrdinalIgnoreCase))
                continue;

            var firstEntry = line[(separator + 1)..].Split(
                ';',
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .FirstOrDefault();
            return string.Equals(firstEntry, DesktopId, StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    /// <summary>Em ambientes sem xdg-mime, garante as associações em mimeapps.list.</summary>
    private static void TrySetDefaultsViaMimeApps()
    {
        foreach (var mimeType in MimeTypes)
            TrySetDefaultViaMimeApps(mimeType);
    }

    /// <summary>
    /// Remove apenas as entradas de HTML criadas pela versão 1.8.0, mantendo
    /// os demais aplicativos e os padrões de tipos não associáveis.
    /// </summary>
    private static void TryRemoveLegacyHtmlDefaults()
    {
        foreach (var mimeType in LegacyHtmlMimeTypes)
            TryRemoveDefaultViaMimeApps(mimeType);
    }

    private static void TryRemoveDefaultViaMimeApps(string mimeType)
    {
        try
        {
            var path = Path.Combine(GetConfigHome(), "mimeapps.list");
            if (!File.Exists(path))
                return;

            var lines = new List<string>(File.ReadAllLines(path));
            var section = "[Default Applications]";
            var sectionIndex = lines.FindIndex(l => l.Trim().Equals(section, StringComparison.OrdinalIgnoreCase));
            if (sectionIndex < 0)
                return;

            var end = sectionIndex + 1;
            while (end < lines.Count && !lines[end].TrimStart().StartsWith("["))
                end++;

            var changed = false;
            for (var i = sectionIndex + 1; i < end; i++)
            {
                if (!lines[i].TrimStart().StartsWith(mimeType + "=", StringComparison.OrdinalIgnoreCase))
                    continue;

                var existing = lines[i].Split('=', 2)[1];
                var entries = existing
                    .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Where(entry => !entry.Equals(DesktopId, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                var originalCount = existing
                    .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Length;
                if (entries.Count == originalCount)
                    continue;

                changed = true;
                if (entries.Count == 0)
                {
                    lines.RemoveAt(i);
                    end--;
                    i--;
                }
                else
                {
                    lines[i] = $"{mimeType}={string.Join(";", entries)};";
                }
            }

            if (changed)
                File.WriteAllLines(path, lines, new UTF8Encoding(false));
        }
        catch
        {
            // A limpeza é melhor esforço; a próxima execução tenta novamente.
        }
    }

    private static void TrySetDefaultViaMimeApps(string mimeType)
    {
        try
        {
            var configDir = GetConfigHome();
            Directory.CreateDirectory(configDir);
            var path = Path.Combine(configDir, "mimeapps.list");
            var lines = File.Exists(path) ? new List<string>(File.ReadAllLines(path)) : new List<string>();
            var section = "[Default Applications]";
            var sectionIndex = lines.FindIndex(l => l.Trim().Equals(section, StringComparison.OrdinalIgnoreCase));

            if (sectionIndex < 0)
            {
                if (lines.Count > 0 && lines[^1].Trim().Length > 0)
                    lines.Add(string.Empty);
                lines.Add(section);
                lines.Add($"{mimeType}={DesktopId};");
            }
            else
            {
                var insertAt = sectionIndex + 1;
                var end = insertAt;
                while (end < lines.Count && !lines[end].TrimStart().StartsWith("["))
                    end++;

                var replaced = false;
                for (var i = insertAt; i < end; i++)
                {
                    if (!lines[i].TrimStart().StartsWith(mimeType + "=", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var existing = lines[i].Split('=', 2)[1];
                    var entries = existing
                        .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Where(entry => !entry.Equals(DesktopId, StringComparison.OrdinalIgnoreCase))
                        .Prepend(DesktopId);
                    lines[i] = $"{mimeType}={string.Join(";", entries)};";
                    replaced = true;
                    break;
                }

                if (!replaced)
                    lines.Insert(insertAt, $"{mimeType}={DesktopId};");
            }

            File.WriteAllLines(path, lines, new UTF8Encoding(false));
        }
        catch
        {
            // O xdg-mime continua sendo tentado em seguida.
        }
    }

    private static void TryInstallIcon()
    {
        try
        {
            var iconDir = Path.Combine(GetDataHome(), "icons", "hicolor", "256x256", "apps");
            var iconPath = Path.Combine(iconDir, "leitor-epub.png");
            var source = Environment.GetEnvironmentVariable("LEITOREPUB_ICON_SOURCE");
            byte[]? bytes = null;

#if !TEST_DISABLE_AVALONIA
            try
            {
                using var stream = Avalonia.Platform.AssetLoader.Open(new Uri("avares://LeitorEPUB/Assets/leitor-mark-256.png"));
                using var memory = new MemoryStream();
                stream.CopyTo(memory);
                bytes = memory.ToArray();
            }
            catch { }
#endif

            if (bytes == null && !string.IsNullOrWhiteSpace(source) && File.Exists(source))
                bytes = File.ReadAllBytes(source);
            if (bytes == null)
            {
                var candidate = Path.Combine(AppContext.BaseDirectory, "Assets", "leitor-mark-256.png");
                if (File.Exists(candidate))
                    bytes = File.ReadAllBytes(candidate);
            }

            if (bytes != null)
            {
                Directory.CreateDirectory(iconDir);
                File.WriteAllBytes(iconPath, bytes);
                RunQuiet("gtk-update-icon-cache", "-q", "-t", "-f", Path.Combine(GetDataHome(), "icons", "hicolor"));
            }
        }
        catch
        {
            // Ícone é cosmético para a associação.
        }
    }

    public static void OpenDefaultAppsSettings()
    {
        // No GNOME, "gio mime" abre o seletor de aplicativos padrão para o tipo.
        try
        {
            var mimeType = MimeTypes.FirstOrDefault(m => !IsDefaultForMimeType(m))
                           ?? MimeTypes[0];
            RunQuiet("gio", "mime", mimeType);
        }
        catch { }
    }

    private static void RunQuiet(string fileName, params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            foreach (var arg in args)
                psi.ArgumentList.Add(arg);
            using var process = Process.Start(psi);
            process?.WaitForExit(3000);
        }
        catch { }
    }

    private static string RunCapture(string fileName, params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            foreach (var arg in args)
                psi.ArgumentList.Add(arg);
            using var process = Process.Start(psi);
            if (process == null)
                return string.Empty;
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit(3000);
            return output;
        }
        catch
        {
            return string.Empty;
        }
    }
}
