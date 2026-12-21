using System;
using System.Collections.Generic;

namespace LeitorEPUB.Services;

/// <summary>
/// Divide o texto de um trecho falado em frases curtas para as vozes neurais.
/// Cada pedaço guarda a posição no texto original, permitindo que o destaque
/// acompanhe o áudio com precisão. Nenhum caractere visível é alterado.
/// </summary>
public static class SpeechTextSplitter
{
    public readonly record struct SpeechChunk(int Start, int Length, string Text);

    private const int ClauseBreakMinChars = 90;
    private const int HardMaxChars = 260;

    private static readonly HashSet<string> Abbreviations = new(StringComparer.OrdinalIgnoreCase)
    {
        "sr", "sra", "srs", "dr", "dra", "drs", "prof", "profa", "proa", "eng", "enga",
        "ex", "etc", "p", "pag", "pág", "cap", "vol", "art", "fig", "tel", "cel", "obs",
        "av", "r", "rod", "nº", "n", "no", "mr", "mrs", "ms", "mx", "st", "sta", "vs", "cf",
        "approx", "dept", "inc", "ltd", "al", "ed", "eds", "trad", "org", "gov", "min", "max",
        "seg", "aprox", "mme", "mlle", "mm", "hr", "fr", "bzw", "usw", "sig", "dott", "ecc",
        "p.ex", "v.g", "i.e", "e.g", "a.c", "d.c"
    };

    public static List<SpeechChunk> Split(string? input)
    {
        var chunks = new List<SpeechChunk>();
        if (string.IsNullOrEmpty(input))
            return chunks;

        var text = input;
        var length = text.Length;
        var index = 0;

        while (index < length)
        {
            while (index < length && char.IsWhiteSpace(text[index]))
                index++;
            if (index >= length)
                break;

            var chunkStart = index;
            while (index < length)
            {
                var c = text[index];

                if (char.IsWhiteSpace(c))
                {
                    if (index - chunkStart >= HardMaxChars)
                    {
                        AddChunk(chunks, text, chunkStart, index);
                        chunkStart = -1;
                        break;
                    }
                    index++;
                    continue;
                }

                if (IsSentenceTerminator(c) && !(c == '.' && IsAbbreviationPeriod(text, index)))
                {
                    var end = index + 1;
                    while (end < length && (IsSentenceTerminator(text[end]) || text[end] == '\u2026'))
                        end++;
                    while (end < length && IsClosingPunctuation(text[end]))
                        end++;

                    if (end >= length || char.IsWhiteSpace(text[end]))
                    {
                        AddChunk(chunks, text, chunkStart, end);
                        index = end;
                        chunkStart = -1;
                        break;
                    }
                }

                if (IsClauseSeparator(c) && index - chunkStart >= ClauseBreakMinChars)
                {
                    var end = index + 1;
                    while (end < length && IsClosingPunctuation(text[end]))
                        end++;
                    if (end >= length || char.IsWhiteSpace(text[end]))
                    {
                        AddChunk(chunks, text, chunkStart, end);
                        index = end;
                        chunkStart = -1;
                        break;
                    }
                }

                if (index - chunkStart >= HardMaxChars)
                {
                    var cut = FindPreviousWhitespace(text, chunkStart, index);
                    if (cut <= chunkStart)
                        cut = index;
                    AddChunk(chunks, text, chunkStart, cut);
                    index = cut;
                    chunkStart = -1;
                    break;
                }

                index++;
            }

            if (chunkStart >= 0)
            {
                AddChunk(chunks, text, chunkStart, length);
                break;
            }
        }

        return chunks;
    }

    private static void AddChunk(List<SpeechChunk> chunks, string text, int start, int end)
    {
        if (start < 0 || end <= start)
            return;

        while (start < end && char.IsWhiteSpace(text[start]))
            start++;
        while (end > start && char.IsWhiteSpace(text[end - 1]))
            end--;

        if (end <= start)
            return;

        chunks.Add(new SpeechChunk(start, end - start, text.Substring(start, end - start)));
    }

    private static int FindPreviousWhitespace(string text, int start, int before)
    {
        for (var i = before - 1; i > start; i--)
        {
            if (char.IsWhiteSpace(text[i]))
                return i;
        }
        return -1;
    }

    private static bool IsSentenceTerminator(char c)
    {
        return c is '.' or '!' or '?' or '…' or '\u3002' or '\uFF01' or '\uFF1F'
            or '\u061F' or '\u0964' or '\u0965';
    }

    private static bool IsClauseSeparator(char c)
    {
        return c is ',' or ';' or ':' or '—' or '–';
    }

    private static bool IsClosingPunctuation(char c)
    {
        return c is '"' or '\'' or '”' or '’' or ')' or ']' or '}' or '»' or '›';
    }

    private static bool IsAbbreviationPeriod(string text, int dotIndex)
    {
        var start = dotIndex - 1;
        while (start >= 0 && (char.IsLetter(text[start]) || text[start] == '.' || text[start] == '\''))
            start--;
        var token = text[(start + 1)..dotIndex].Trim('.');
        if (token.Length == 0)
            return false;
        if (token.Length == 1 && char.IsLetter(token[0]))
            return true;
        return Abbreviations.Contains(token);
    }
}
