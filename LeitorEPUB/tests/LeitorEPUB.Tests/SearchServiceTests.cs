using System.Collections.Generic;
using System.Linq;
using LeitorEPUB.Models;
using LeitorEPUB.Services;

namespace LeitorEPUB.Tests;

public class SearchServiceTests
{
    private static List<Chapter> Chapters() => new()
    {
        new Chapter { Title = "Capítulo Um", GlobalStart = 0, GlobalEnd = 1 },
        new Chapter { Title = "Capítulo Dois", GlobalStart = 2, GlobalEnd = 3 }
    };

    [Fact]
    public void Search_IgnoresCaseAndAccents()
    {
        var paragraphs = new[]
        {
            "O coração do texto está aqui.",
            "Outra linha sem correspondência.",
            "O CORAÇÃO aparece de novo.",
            "Fim."
        };

        var outcome = SearchService.Search(paragraphs, Chapters(), "coracao");

        Assert.Equal(2, outcome.TotalMatches);
        Assert.Equal(2, outcome.Results.Count);
        Assert.Equal(0, outcome.Results[0].GlobalIndex);
        Assert.Equal(2, outcome.Results[1].GlobalIndex);
        Assert.Equal("Capítulo Um", outcome.Results[0].ChapterTitle);
        Assert.Equal("Capítulo Dois", outcome.Results[1].ChapterTitle);
    }

    [Fact]
    public void Search_BuildsSnippetAroundMatch()
    {
        var text = new string('a', 120) + " agulha " + new string('b', 120);
        var outcome = SearchService.Search(new[] { text }, Chapters(), "agulha");

        var result = Assert.Single(outcome.Results);
        Assert.Contains("agulha", result.Snippet);
        Assert.StartsWith("…", result.Snippet);
        Assert.EndsWith("…", result.Snippet);
    }

    [Fact]
    public void Search_RespectsLimitButCountsAllMatches()
    {
        var paragraphs = Enumerable.Repeat("alvo", 10).ToArray();

        var outcome = SearchService.Search(paragraphs, Chapters(), "alvo", limit: 3);

        Assert.Equal(10, outcome.TotalMatches);
        Assert.Equal(3, outcome.Results.Count);
        Assert.True(outcome.Truncated);
    }

    [Fact]
    public void Search_EmptyQueryReturnsNothing()
    {
        var outcome = SearchService.Search(new[] { "texto" }, Chapters(), "   ");

        Assert.Equal(0, outcome.TotalMatches);
        Assert.Empty(outcome.Results);
    }

    [Fact]
    public void Search_HandlesChapterGapsWithoutThrowing()
    {
        var chapters = new List<Chapter>
        {
            new Chapter { Title = "Só o começo", GlobalStart = 0, GlobalEnd = 0 }
        };

        var outcome = SearchService.Search(new[] { "nada", "alvo" }, chapters, "alvo");

        var result = Assert.Single(outcome.Results);
        Assert.Equal(string.Empty, result.ChapterTitle);
    }
}
