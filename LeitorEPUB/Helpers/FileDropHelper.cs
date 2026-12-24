using System;
using System.Collections.Generic;

namespace LeitorEPUB.Helpers;

/// <summary>
/// Escolhe o primeiro livro (EPUB, MOBI, AZW3, HTML ou Markdown) de uma lista
/// de arquivos arrastados ou recebidos pela linha de comando.
/// </summary>
public static class FileDropHelper
{
    /// <summary>Extensões de livro aceitas pelo leitor, em minúsculas.</summary>
    public static readonly IReadOnlyList<string> SupportedExtensions = new[]
    {
        ".epub",
        ".mobi",
        ".azw3",
        ".azw",
        ".prc",
        ".html",
        ".htm",
        ".xhtml",
        ".xht",
        ".md",
        ".markdown"
    };

    /// <summary>
    /// Extensões que podem ser associadas ao leitor no sistema. HTML continua
    /// abrindo pelo aplicativo, mas mantém o aplicativo padrão do sistema.
    /// </summary>
    public static readonly IReadOnlyList<string> AssociatedExtensions = new[]
    {
        ".epub",
        ".mobi",
        ".azw3",
        ".azw",
        ".prc",
        ".md",
        ".markdown"
    };

    public static bool IsSupportedBookPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        foreach (var extension in SupportedExtensions)
        {
            if (path.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    public static string? GetFirstBookPath(IEnumerable<string>? paths)
    {
        if (paths == null)
            return null;

        foreach (var path in paths)
        {
            if (IsSupportedBookPath(path))
                return path;
        }

        return null;
    }
}
