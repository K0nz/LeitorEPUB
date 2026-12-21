using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace LeitorEPUB.Helpers;

/// <summary>
/// Registra o Leitor EPUB como aplicativo capaz de abrir .epub no perfil do
/// usuário, sem exigir administrador. O Windows 10/11 pode manter outro
/// aplicativo como padrão; nesse caso o usuário confirma em Configurações.
/// </summary>
public static class FileAssociationHelper
{
    private const string ProgId = "LeitorEPUB.Epub";
    private const string AppName = "LeitorEPUB";
    private const string ClassesRoot = @"Software\Classes";
    private const string RegisteredApplications = @"Software\RegisteredApplications";
    private const string CapabilitiesRoot = @"Software\LeitorEPUB\Capabilities";
    private const string LegacyApplicationKey = @"Applications\" + AppName + ".exe";

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(
        int eventId, uint flags, IntPtr item1, IntPtr item2);

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int AssocQueryString(
        uint flags,
        uint str,
        string association,
        string? extra,
        StringBuilder? output,
        ref uint outputLength);

    private const int SHCNE_ASSOCCHANGED = 0x08000000;
    private const uint SHCNF_IDLIST = 0x0000;
    private const uint ASSOCF_NONE = 0x00000000;
    private const uint ASSOCSTR_EXECUTABLE = 2;
    private const int S_OK = 0;
    private const int S_FALSE = 1;

    public static string ExecutablePath =>
        Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName ?? string.Empty;

    public static bool IsRegistered
    {
        get
        {
            try
            {
                var executable = ExecutablePath;
                using var command = Registry.CurrentUser.OpenSubKey(
                    $@"{ClassesRoot}\{ProgId}\shell\open\command");
                if (!IsCommandFor(command?.GetValue(null)?.ToString(), executable))
                    return false;

                // Se o Windows ainda usa a entrada antiga em "Abrir com",
                // ela também precisa apontar para esta cópia do leitor.
                using var legacy = Registry.CurrentUser.OpenSubKey(
                    $@"{ClassesRoot}\{LegacyApplicationKey}\shell\open\command");
                var legacyValue = legacy?.GetValue(null)?.ToString();
                return string.IsNullOrWhiteSpace(legacyValue) ||
                       IsCommandFor(legacyValue, executable);
            }
            catch
            {
                return false;
            }
        }
    }

    public static bool Register(out string? error)
    {
        var success = RegisterCore(
            ExecutablePath,
            ClassesRoot,
            CapabilitiesRoot,
            RegisteredApplications,
            out error);

        if (success)
            SHChangeNotify(SHCNE_ASSOCCHANGED, SHCNF_IDLIST, IntPtr.Zero, IntPtr.Zero);

        return success;
    }

    internal static bool RegisterCore(
        string executable,
        string classesRoot,
        string capabilitiesRoot,
        string registeredApplicationsPath,
        out string? error)
    {
        error = null;
        try
        {
            if (string.IsNullOrWhiteSpace(executable))
                throw new InvalidOperationException("Caminho do aplicativo não encontrado.");

            using (var progId = Registry.CurrentUser.CreateSubKey($@"{classesRoot}\{ProgId}"))
            {
                progId.SetValue(null, "Livro digital EPUB");
                progId.SetValue("FriendlyTypeName", "Livro digital EPUB");
                using var icon = progId.CreateSubKey("DefaultIcon");
                icon.SetValue(null, $"\"{executable}\",0");
                using var command = progId.CreateSubKey(@"shell\open\command");
                command.SetValue(null, $"\"{executable}\" \"%1\"");
            }

            // Versões antigas se registravam em Applications\LeitorEPUB.exe.
            // O Windows pode guardar essa entrada em "Abrir com" e em
            // UserChoiceLatest mesmo depois de o ProgID novo existir; se ela
            // continuar apontando para a cópia antiga, o duplo clique abre o
            // leitor desatualizado. Atualizamos também esse caminho.
            using (var legacy = Registry.CurrentUser.CreateSubKey($@"{classesRoot}\{LegacyApplicationKey}"))
            {
                legacy.SetValue("FriendlyAppName", AppName);
                using var icon = legacy.CreateSubKey("DefaultIcon");
                icon.SetValue(null, $"\"{executable}\",0");
                using var command = legacy.CreateSubKey(@"shell\open\command");
                command.SetValue(null, $"\"{executable}\" \"%1\"");
            }

            using (var extension = Registry.CurrentUser.CreateSubKey($@"{classesRoot}\.epub"))
            {
                extension.SetValue(null, ProgId);
                using var openWith = extension.CreateSubKey("OpenWithProgids");
                openWith.SetValue(ProgId, Array.Empty<byte>(), RegistryValueKind.Binary);
            }

            // Também aparece em "Abrir com" e nas Configurações de aplicativos
            // padrão do Windows, mesmo quando outro leitor já é o padrão.
            using (var capabilities = Registry.CurrentUser.CreateSubKey(capabilitiesRoot))
            {
                capabilities.SetValue("ApplicationName", AppName);
                capabilities.SetValue("ApplicationDescription", "Leitor de EPUB em voz alta");
                using var associations = capabilities.CreateSubKey("FileAssociations");
                associations.SetValue(".epub", ProgId);
            }

            using (var registered = Registry.CurrentUser.CreateSubKey(registeredApplicationsPath))
            {
                registered.SetValue(AppName, capabilitiesRoot);
            }

            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static bool IsCommandFor(string? command, string executable) =>
        !string.IsNullOrWhiteSpace(command) &&
        !string.IsNullOrWhiteSpace(executable) &&
        command.Contains(executable, StringComparison.OrdinalIgnoreCase);

    public static bool IsDefaultForEpub
    {
        get
        {
            try
            {
                var associated = GetAssociatedExecutable(".epub");
                return !string.IsNullOrWhiteSpace(associated) &&
                       string.Equals(
                           Path.GetFullPath(associated),
                           Path.GetFullPath(ExecutablePath),
                           StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }
    }

    private static string? GetAssociatedExecutable(string extension)
    {
        uint length = 1024;
        var buffer = new StringBuilder((int)length);
        var result = AssocQueryString(
            ASSOCF_NONE, ASSOCSTR_EXECUTABLE, extension, null, buffer, ref length);

        if (result == S_FALSE && length > 0)
        {
            buffer = new StringBuilder((int)length);
            result = AssocQueryString(
                ASSOCF_NONE, ASSOCSTR_EXECUTABLE, extension, null, buffer, ref length);
        }

        return result == S_OK ? buffer.ToString() : null;
    }

    public static void OpenDefaultAppsSettings()
    {
        var uri = "ms-settings:defaultapps?registeredAppUser=" +
                  Uri.EscapeDataString(AppName);

        try
        {
            Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
        }
        catch
        {
            try
            {
                Process.Start(new ProcessStartInfo("ms-settings:defaultapps")
                {
                    UseShellExecute = true
                });
            }
            catch
            {
                // A janela de configurações é opcional; o registro já foi feito.
            }
        }
    }
}
