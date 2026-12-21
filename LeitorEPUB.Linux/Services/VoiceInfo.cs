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
/// Voz disponível no sintetizador do sistema. No Linux as vozes vêm do
/// speech-dispatcher (por exemplo, o módulo espeak-ng).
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
                if (tag.Length is 2 or 3 && !string.Equals(tag, "und", System.StringComparison.OrdinalIgnoreCase))
                    code = tag;
            }

            return string.IsNullOrEmpty(code) || string.Equals(code, "iv", System.StringComparison.OrdinalIgnoreCase)
                ? "en"
                : code.ToLowerInvariant();
        }
    }
}
