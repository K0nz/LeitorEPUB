using System;
using System.Collections.Generic;

namespace LeitorEPUB.Helpers;

/// <summary>
/// Escolhe o primeiro EPUB de uma lista de arquivos arrastados ou recebidos
/// pela linha de comando.
/// </summary>
public static class FileDropHelper
{
    public static string? GetFirstEpubPath(IEnumerable<string>? paths)
    {
        if (paths == null)
            return null;

        foreach (var path in paths)
        {
            if (!string.IsNullOrWhiteSpace(path) &&
                path.EndsWith(".epub", StringComparison.OrdinalIgnoreCase))
            {
                return path;
            }
        }

        return null;
    }
}
