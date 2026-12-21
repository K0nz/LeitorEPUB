using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace LeitorEPUB.Helpers;

/// <summary>
/// Registro do .epub no Linux: cria/atualiza a entrada .desktop em
/// ~/.local/share/applications, instala o ícone e pede ao xdg-mime para ser o
/// aplicativo padrão. Tudo no perfil do usuário, sem administrador.
/// </summary>
public static class FileAssociationHelper
{
    public const string DesktopId = "leitor-epub.desktop";
    public const string MimeType = "application/epub+zip";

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
            "Comment=Leitor de EPUB com leitura em voz alta",
            $"Exec={execCommand} %U",
            $"Icon={iconName}",
            "Terminal=false",
            "Categories=Office;Viewer;",
            $"MimeType={MimeType};",
            "StartupNotify=true",
            "StartupWMClass=LeitorEPUB",
            "Actions=open;",
            "",
            "[Desktop Action open]",
            "Name=Abrir EPUB",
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

            // Registra como candidato e tenta definir como padrão no perfil.
            TrySetDefaultViaMimeApps();
            RunQuiet("xdg-mime", "default", DesktopId, MimeType);

            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public static bool IsDefaultForEpub
    {
        get
        {
            try
            {
                var fromXdg = RunCapture("xdg-mime", "query", "default", MimeType).Trim();
                if (!string.IsNullOrEmpty(fromXdg))
                    return fromXdg.Contains(DesktopId, StringComparison.OrdinalIgnoreCase);

                var mimeapps = Path.Combine(GetConfigHome(), "mimeapps.list");
                if (File.Exists(mimeapps) &&
                    File.ReadAllText(mimeapps).Contains(DesktopId, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            catch { }

            return false;
        }
    }

    /// <summary>Em ambientes sem xdg-mime, garante a associação em mimeapps.list.</summary>
    private static void TrySetDefaultViaMimeApps()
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
                lines.Add($"{MimeType}={DesktopId}");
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
                    if (lines[i].TrimStart().StartsWith(MimeType + "=", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!lines[i].Contains(DesktopId, StringComparison.OrdinalIgnoreCase))
                        {
                            var existing = lines[i].Split('=', 2)[1].Trim();
                            lines[i] = $"{MimeType}={DesktopId};{existing.TrimEnd(';')};".Replace(";;", ";");
                        }
                        replaced = true;
                        break;
                    }
                }

                if (!replaced)
                    lines.Insert(insertAt, $"{MimeType}={DesktopId}");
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
            RunQuiet("gio", "mime", MimeType);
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
