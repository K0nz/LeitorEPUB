using System;
using System.Speech.Synthesis;

namespace LeitorEPUB.Helpers;

public static class VoiceHelper
{
    /// <summary>
    /// Rótulo estável para uma voz. Algumas vozes SAPI têm Description vazia;
    /// nesses casos o Name é a única identidade disponível.
    /// </summary>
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
