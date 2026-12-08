using System;
using System.Collections.Generic;

namespace LeitorEPUB.Helpers;

/// <summary>
/// Decide a direção de leitura a partir do código de idioma. Aceita códigos
/// de duas ou três letras e variantes regionais como "ar-SA".
/// </summary>
public static class TextDirectionHelper
{
    private static readonly HashSet<string> RightToLeftLanguages =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "ar", "arc", "ckb", "dv", "fa", "he", "ps", "ur", "yi"
        };

    public static bool IsRightToLeft(string? language)
    {
        if (string.IsNullOrWhiteSpace(language))
            return false;

        var code = language.Trim();
        var separator = code.IndexOfAny(new[] { '-', '_' });
        if (separator > 0)
            code = code[..separator];

        return RightToLeftLanguages.Contains(code);
    }

    /// <summary>
    /// A direção da leitura segue o idioma da voz ativa. O idioma do livro
    /// só vale quando não há voz, porque a voz é o que dita o sentido em que
    /// o texto é efetivamente ouvido.
    /// </summary>
    public static bool IsRightToLeftReading(string? voiceLanguage, string? bookLanguage)
    {
        var language = string.IsNullOrWhiteSpace(voiceLanguage)
            ? bookLanguage
            : voiceLanguage;

        return IsRightToLeft(language);
    }
}
