using System;
using System.IO;
using System.Linq;
using LeitorEPUB.Services;

namespace LeitorEPUB.Tests;

public class EpubServiceTests : IDisposable
{
    private readonly string _directory;
    private readonly EpubService _service = new();

    public EpubServiceTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "leitor-epub-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    [Fact]
    public void LoadBook_ParsesMetadataChaptersAndParagraphs()
    {
        var path = TestEpubFactory.CreateEpub(_directory);

        var loaded = _service.LoadBook(path);

        Assert.True(loaded, _service.LastError);
        Assert.Equal("Livro de Teste", _service.Title);
        Assert.Equal("Autor Teste", _service.Author);
        Assert.Equal("en", _service.Language);
        Assert.Equal(2, _service.Chapters.Count);
        Assert.Equal("Abertura", _service.Chapters[0].Title);
        Assert.Equal("Desfecho", _service.Chapters[1].Title);
        Assert.Contains(_service.AllParagraphs, p => p == "Olá & mundo.");
        Assert.Contains(_service.AllParagraphs, p => p == "Segundo parágrafo.");
        Assert.DoesNotContain(_service.AllParagraphs, p => p.Contains("alert", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(_service.AllParagraphs, p => p == "***");
    }

    [Fact]
    public void GetCurrentChapter_UsesGlobalIndexBoundaries()
    {
        var path = TestEpubFactory.CreateEpub(_directory);
        Assert.True(_service.LoadBook(path), _service.LastError);

        _service.GlobalIndex = 0;
        Assert.Equal("Abertura", _service.GetCurrentChapter()?.Title);

        _service.GlobalIndex = _service.GetTotalParagraphs() - 1;
        Assert.Equal("Desfecho", _service.GetCurrentChapter()?.Title);

        Assert.Equal(_service.GetTotalParagraphs(), _service.AllParagraphs.Count);
        Assert.True(_service.GetProgressPercentage() > 99);
    }

    [Fact]
    public void LoadBook_SplitsExtremelyLongParagraphs()
    {
        var longText = string.Join(" ", Enumerable.Repeat("Esta é uma frase longa para testar a divisão.", 300));
        var path = TestEpubFactory.CreateEpub(_directory, longParagraph: longText);

        Assert.True(_service.LoadBook(path), _service.LastError);

        Assert.True(_service.AllParagraphs.Count > 3);
        Assert.All(_service.AllParagraphs, p => Assert.True(p.Length <= 1800, $"Parágrafo com {p.Length} caracteres."));
    }

    [Fact]
    public void LoadBook_InvalidFileReturnsFalseAndKeepsLastError()
    {
        var path = Path.Combine(_directory, "invalido.epub");
        File.WriteAllText(path, "isto não é um epub");

        var loaded = _service.LoadBook(path);

        Assert.False(loaded);
        Assert.False(string.IsNullOrWhiteSpace(_service.LastError));
        Assert.False(_service.HasContent());
    }

    [Fact]
    public void CloseBook_ClearsAllState()
    {
        var path = TestEpubFactory.CreateEpub(_directory);
        Assert.True(_service.LoadBook(path), _service.LastError);

        _service.CloseBook();

        Assert.False(_service.HasContent());
        Assert.Empty(_service.Chapters);
        Assert.Empty(_service.AllParagraphs);
        Assert.Equal(string.Empty, _service.Title);
        Assert.Equal(string.Empty, _service.Author);
        Assert.Equal(0, _service.GlobalIndex);
    }

    public void Dispose()
    {
        try { Directory.Delete(_directory, true); } catch { }
    }
}
