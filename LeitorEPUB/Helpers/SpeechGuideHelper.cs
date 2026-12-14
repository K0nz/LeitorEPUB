using System;
using System.Collections.Generic;

namespace LeitorEPUB.Helpers;

/// <summary>
/// Um trecho curto do parágrafo que a voz está lendo agora. A posição é
/// relativa ao texto do parágrafo, não ao trecho falado.
/// </summary>
public readonly record struct SpeechPhrase(int Start, int Length)
{
    public int End => Start + Length;
}

/// <summary>
/// Divide o texto em frases curtas para o destaque acompanhar a voz sem
/// piscar a cada palavra. A divisão é só visual: nada muda no texto falado.
/// </summary>
public static class SpeechGuideHelper
{
    /// <summary>
    /// A partir deste tamanho, uma vírgula também encerra uma frase visual.
    /// Frases muito longas são cortadas em espaços para o destaque não ficar
    /// parado por vários segundos no mesmo bloco.
    /// </summary>
    private const int SoftBoundaryMinChars = 70;
    private const int MaxPhraseChars = 180;

    public static List<SpeechPhrase> SplitPhrases(string? text)
    {
        var phrases = new List<SpeechPhrase>();
        if (string.IsNullOrWhiteSpace(text))
            return phrases;

        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var span = i + 1 - start;
            var boundary = IsStrongBoundary(text[i]);

            if (!boundary && IsSoftBoundary(text[i]) && span >= SoftBoundaryMinChars)
                boundary = true;

            if (!boundary && span >= MaxPhraseChars)
            {
                var split = LastWhitespace(text, start, i);
                if (split <= start)
                    split = i;

                AddPhrase(phrases, text, start, split + 1);
                start = split + 1;
                i = start - 1;
                continue;
            }

            if (!boundary)
                continue;

            var end = i + 1;
            while (end < text.Length && IsClosingMark(text[end]))
                end++;

            AddPhrase(phrases, text, start, end);
            start = end;
            i = end - 1;
        }

        if (start < text.Length)
            AddPhrase(phrases, text, start, text.Length);

        return phrases;
    }

    /// <summary>
    /// Índice da frase que contém a posição. Quando a posição cai no espaço
    /// entre duas frases, devolve a frase anterior para o destaque não sumir.
    /// </summary>
    public static int FindPhraseIndex(IReadOnlyList<SpeechPhrase> phrases, int offset)
    {
        if (phrases == null || phrases.Count == 0)
            return -1;

        if (offset <= phrases[0].Start)
            return 0;

        var low = 0;
        var high = phrases.Count - 1;
        while (low <= high)
        {
            var middle = low + (high - low) / 2;
            var phrase = phrases[middle];

            if (offset < phrase.Start)
            {
                high = middle - 1;
            }
            else if (offset >= phrase.End)
            {
                low = middle + 1;
            }
            else
            {
                return middle;
            }
        }

        return Math.Clamp(high, 0, phrases.Count - 1);
    }

    private static void AddPhrase(
        List<SpeechPhrase> phrases, string text, int start, int end)
    {
        while (start < end && char.IsWhiteSpace(text[start]))
            start++;

        while (end > start && char.IsWhiteSpace(text[end - 1]))
            end--;

        if (end > start)
            phrases.Add(new SpeechPhrase(start, end - start));
    }

    private static int LastWhitespace(string text, int start, int end)
    {
        for (var i = end; i > start; i--)
        {
            if (char.IsWhiteSpace(text[i]))
                return i;
        }

        return -1;
    }

    private static bool IsStrongBoundary(char c) =>
        c is '.' or '!' or '?' or '…' or '。' or '！' or '？' or '．'
            or ';' or '；' or ':' or '：' or '؟' or '؛';

    private static bool IsSoftBoundary(char c) =>
        c is ',' or '，' or '、' or '،' or '—' or '–';

    private static bool IsClosingMark(char c) =>
        c is '"' or '\'' or '”' or '’' or '»' or ')' or ']' or '}' or '›';
}
