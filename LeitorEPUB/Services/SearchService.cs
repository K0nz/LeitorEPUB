using System;
using System.Collections.Generic;
using System.Globalization;
using LeitorEPUB.Models;

namespace LeitorEPUB.Services;

public sealed class SearchResult
{
    public int GlobalIndex { get; init; }
    public string ChapterTitle { get; init; } = string.Empty;
    public string Snippet { get; init; } = string.Empty;
}

public sealed class SearchOutcome
{
    public List<SearchResult> Results { get; } = new();
    public int TotalMatches { get; set; }
    public bool Truncated => TotalMatches > Results.Count;
}

public static class SearchService
{
    public const int DefaultLimit = 300;

    /// <summary>
    /// Busca no texto do livro ignorando maiúsculas e acentos. Percorre todos
    /// os parágrafos para contar os resultados, mas guarda no máximo
    /// <paramref name="limit"/> itens para a lista não ficar pesada.
    /// </summary>
    public static SearchOutcome Search(
        IReadOnlyList<string> paragraphs,
        IReadOnlyList<Chapter> chapters,
        string query,
        int limit = DefaultLimit)
    {
        var outcome = new SearchOutcome();
        var term = query?.Trim() ?? string.Empty;
        if (term.Length == 0 || paragraphs == null || paragraphs.Count == 0)
            return outcome;

        if (limit <= 0)
            limit = DefaultLimit;

        var compare = CultureInfo.CurrentCulture.CompareInfo;
        var options = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
        var chapterTitles = BuildChapterTitleMap(chapters, paragraphs.Count);

        for (var i = 0; i < paragraphs.Count; i++)
        {
            var text = paragraphs[i];
            if (string.IsNullOrEmpty(text))
                continue;

            var match = compare.IndexOf(text, term, options);
            if (match < 0)
                continue;

            outcome.TotalMatches++;
            if (outcome.Results.Count >= limit)
                continue;

            outcome.Results.Add(new SearchResult
            {
                GlobalIndex = i,
                ChapterTitle = chapterTitles[i],
                Snippet = BuildSnippet(text, match, term.Length)
            });
        }

        return outcome;
    }

    private static string[] BuildChapterTitleMap(IReadOnlyList<Chapter> chapters, int count)
    {
        var titles = new string[count];
        Array.Fill(titles, string.Empty);
        if (chapters == null)
            return titles;

        var chapterIndex = 0;
        for (var i = 0; i < count; i++)
        {
            while (chapterIndex < chapters.Count && i > chapters[chapterIndex].GlobalEnd)
                chapterIndex++;

            if (chapterIndex < chapters.Count &&
                chapters[chapterIndex].GlobalStart <= i &&
                i <= chapters[chapterIndex].GlobalEnd)
            {
                titles[i] = chapters[chapterIndex].Title;
            }
        }

        return titles;
    }

    private static string BuildSnippet(string text, int match, int length)
    {
        const int before = 70;
        const int after = 100;

        var start = Math.Max(0, match - before);
        var end = Math.Min(text.Length, match + length + after);

        var snippet = text.Substring(start, end - start).Trim();
        if (start > 0)
            snippet = "… " + snippet;
        if (end < text.Length)
            snippet += " …";

        return snippet;
    }
}
