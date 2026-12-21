using System;
using LeitorEPUB.Services;

namespace LeitorEPUB.Helpers;

public static class VoiceHelper
{
    public static string GetLabel(VoiceInfo voice) =>
        GetLabel(voice.Description, voice.Name);

    public static string GetLabel(string? description, string? name)
    {
        if (!string.IsNullOrWhiteSpace(description))
            return description.Trim();

        if (!string.IsNullOrWhiteSpace(name))
            return name.Trim();

        return "Desconhecida";
    }
}
