using System;
using System.Collections.Generic;

namespace LeitorEPUB.Helpers;

/// <summary>
/// Escolhe o primeiro livro (EPUB, MOBI, AZW3, HTML ou Markdown) de uma lista
/// de arquivos arrastados ou recebidos pela linha de comando.
/// </summary>
public static class FileDropHelper
{
    public static string? GetFirstBookPath(IEnumerable<string>? paths)
    {
        if (paths == null)
            return null;

        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path))
                continue;

            if (path.EndsWith(".epub", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".mobi", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".azw3", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".azw", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".prc", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".html", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".htm", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".xhtml", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".xht", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".markdown", StringComparison.OrdinalIgnoreCase))
            {
                return path;
            }
        }

        return null;
    }
}
