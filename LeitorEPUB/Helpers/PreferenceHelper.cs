using System;
using System.Collections.Generic;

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
}
