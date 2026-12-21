using System;
using System.Globalization;

namespace LeitorEPUB.Services;

public enum VoiceGender
{
    NotSet,
    Male,
    Female,
    Neutral
}

/// <summary>
/// Voz disponível no leitor. Representa tanto as vozes SAPI instaladas no
/// Windows quanto as vozes neurais opcionais (Kokoro e Piper).
/// </summary>
public sealed class VoiceInfo
{
    public string Name { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public CultureInfo Culture { get; init; } = CultureInfo.InvariantCulture;
    public VoiceGender Gender { get; init; } = VoiceGender.NotSet;
    public string LanguageTag { get; init; } = string.Empty;
    public bool Enabled { get; init; } = true;

    public string TwoLetterLanguage
    {
        get
        {
            var code = Culture.TwoLetterISOLanguageName;
            if (!string.IsNullOrEmpty(LanguageTag))
            {
                var tag = LanguageTag;
                var sep = tag.IndexOfAny(new[] { '-', '_' });
                if (sep > 0)
                    tag = tag[..sep];
                if (tag.Length is 2 or 3 &&
                    !string.Equals(tag, "und", StringComparison.OrdinalIgnoreCase))
                {
                    code = tag;
                }
            }

            if (string.IsNullOrEmpty(code) ||
                string.Equals(code, "iv", StringComparison.OrdinalIgnoreCase))
            {
                return "en";
            }

            return code == "jp"
                ? "ja"
                : code.ToLowerInvariant();
        }
    }
}
