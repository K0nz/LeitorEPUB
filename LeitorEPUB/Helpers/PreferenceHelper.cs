using System;
using System.Collections.Generic;
using System.Globalization;

namespace LeitorEPUB.Helpers;

/// <summary>
/// Normaliza preferências de interface. Valores desconhecidos ou corrompidos
/// caem no padrão em vez de deixar a janela sem checkmark e num tema inesperado.
/// </summary>
public static class PreferenceHelper
{
    private static readonly HashSet<string> Languages = new(StringComparer.OrdinalIgnoreCase)
    {
        "pt", "en", "es", "fr", "de", "it",
        "ar", "hi", "zh", "jp", "ko", "ru"
    };

    private static readonly HashSet<string> Themes = new(StringComparer.OrdinalIgnoreCase)
    {
        "light", "dark", "system"
    };

    public static string NormalizeLanguage(string? value)
    {
        var language = value?.Trim();
        return language != null && Languages.Contains(language)
            ? language.ToLowerInvariant()
            : "pt";
    }

    public static string NormalizeTheme(string? value)
    {
        var theme = value?.Trim();
        return theme != null && Themes.Contains(theme)
            ? theme.ToLowerInvariant()
            : "system";
    }

    private static readonly int[] ParagraphPauses = { 0, 400, 800, 1500 };

    /// <summary>
    /// Pausa entre parágrafos em milissegundos. Valores fora da lista são
    /// aproximados para a opção mais próxima, para uma preferência editada à
    /// mão nunca deixar a leitura lenta sem o menu mostrar isso.
    /// </summary>
    public static int NormalizeParagraphPause(object? value)
    {
        if (value == null)
            return 0;

        int milliseconds;
        try
        {
            milliseconds = Convert.ToInt32(value, CultureInfo.InvariantCulture);
        }
        catch
        {
            try
            {
                milliseconds = Convert.ToInt32(value, CultureInfo.CurrentCulture);
            }
            catch
            {
                return 0;
            }
        }

        var nearest = ParagraphPauses[0];
        foreach (var pause in ParagraphPauses)
        {
            if (Math.Abs(pause - milliseconds) < Math.Abs(nearest - milliseconds))
                nearest = pause;
        }

        return nearest;
    }

    public static int NormalizeParagraphPause(int milliseconds) =>
        NormalizeParagraphPause((object)milliseconds);
}
