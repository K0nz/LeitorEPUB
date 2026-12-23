using System;
using System.IO;
using System.Linq;
using System.Text;
using LeitorEPUB.Services;

namespace LeitorEPUB.Tests;

public class MarkdownBookLoaderTests : IDisposable
{
    private readonly string _directory;
    private readonly EpubService _service = new();

    public MarkdownBookLoaderTests()
    {
        _directory = Path.Combine(
            Path.GetTempPath(), "leitor-markdown-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch
        {
            // Limpeza best-effort dos arquivos temporários do teste.
        }
    }

    private string WriteMarkdown(
        string markdown,
        string extension = ".md",
        string? name = null,
        Encoding? encoding = null)
    {
        var path = Path.Combine(
            _directory,
            name ?? "livro-" + Guid.NewGuid().ToString("N") + extension);
        File.WriteAllText(path, markdown, encoding ?? new UTF8Encoding(false));
        return path;
    }

    [Theory]
    [InlineData("livro.md")]
    [InlineData("LIVRO.MD")]
    [InlineData("notas.markdown")]
    [InlineData("NOTAS.MARKDOWN")]
    public void IsMarkdownFile_RecognizesMarkdownExtensions(string fileName)
    {
        Assert.True(MarkdownBookLoader.IsMarkdownFile(fileName));
        Assert.False(MarkdownBookLoader.IsMarkdownFile("pagina.html"));
        Assert.False(MarkdownBookLoader.IsMarkdownFile("livro.epub"));
        Assert.False(MarkdownBookLoader.IsMarkdownFile("livro.pdf"));
        Assert.False(MarkdownBookLoader.IsMarkdownFile("livro.md.bak"));
    }

    [Fact]
    public void LoadBook_ReadsMarkdownMetadataChaptersAndFormatting()
    {
        var path = WriteMarkdown("""
            ---
            title: "Livro em Markdown"
            author: 'Autora Teste'
            lang: pt-BR
            ---
            # Livro em Markdown

            Apresentação com *ênfase*, **negrito** e `código`.

            ## Capítulo Um

            Primeiro parágrafo.

            > Citação com título
            >
            > # Título citado dentro da citação

            ## Capítulo Dois

            Terceiro parágrafo.
            """);

        Assert.True(_service.LoadBook(path), _service.LastError);

        Assert.Equal(path, _service.CurrentFile);
        Assert.Equal("Livro em Markdown", _service.Title);
        Assert.Equal("Autora Teste", _service.Author);
        Assert.Equal("pt", _service.Language);
        Assert.Null(_service.CoverImage);
        Assert.StartsWith("sha-", _service.BookKey);
        Assert.Equal(2, _service.Chapters.Count);
        Assert.Equal("Capítulo Um", _service.Chapters[0].Title);
        Assert.Equal("Capítulo Dois", _service.Chapters[1].Title);
        Assert.Contains("Apresentação com ênfase, negrito e código.", _service.AllParagraphs);
        Assert.Contains("Primeiro parágrafo.", _service.AllParagraphs);
        Assert.Contains("Citação com título", _service.AllParagraphs);
        Assert.Contains("Título citado dentro da citação", _service.AllParagraphs);
        Assert.Contains("Terceiro parágrafo.", _service.AllParagraphs);
        Assert.DoesNotContain(_service.AllParagraphs, p => p.Contains("title:"));
        Assert.DoesNotContain(_service.AllParagraphs, p => p.Contains("author:"));
        Assert.DoesNotContain(_service.AllParagraphs, p => p.Contains("lang:"));
        Assert.DoesNotContain(_service.AllParagraphs, p => p.Contains("---"));
    }

    [Fact]
    public void LoadBook_ReadsMultipleMarkdownFootnotesInOrder()
    {
        var path = WriteMarkdown("""
            # Capítulo

            Antes[^1] meio[^2] depois.

            Outro parágrafo.

            [^1]: Primeira nota.
            [^2]: Segunda nota com [site](https://example.org).
            """);

        Assert.True(_service.LoadBook(path), _service.LastError);

        var chapter = Assert.Single(_service.Chapters);
        Assert.Equal("Capítulo", chapter.Title);
        Assert.Contains("Outro parágrafo.", _service.AllParagraphs);

        var paragraphIndex = _service.AllParagraphs.FindIndex(p => p.Contains("Antes"));
        Assert.True(paragraphIndex >= 0);
        var links = _service.AllParagraphDetails[paragraphIndex].Links
            .Where(link => link.IsNote)
            .ToList();
        Assert.Equal(2, links.Count);
        Assert.Equal("Primeira nota.", links[0].NoteText);
        Assert.Equal("Segunda nota com site.", links[1].NoteText);

        var notes = _service.GetSpeechSegments(paragraphIndex)
            .Where(segment => segment.IsNote)
            .Select(segment => segment.Text)
            .ToList();
        Assert.Equal(new[] { "Primeira nota.", "Segunda nota com site." }, notes);
        Assert.DoesNotContain(_service.AllParagraphs, p => p.Contains("Primeira nota"));
        Assert.DoesNotContain(_service.AllParagraphs, p => p.Contains("Segunda nota"));
        Assert.DoesNotContain(_service.AllParagraphs, p => p.Contains('\u21A9'));
    }

    [Fact]
    public void LoadBook_ReadsMarkdownFootnoteFromAnotherChapterSection()
    {
        var path = WriteMarkdown("""
            # Capítulo Um

            Texto com chamada[^nota] no meio.

            # Capítulo Dois

            Texto final.

            [^nota]: Nota de fim do primeiro capítulo.
            """);

        Assert.True(_service.LoadBook(path), _service.LastError);

        Assert.Equal(new[] { "Capítulo Um", "Capítulo Dois" },
            _service.Chapters.Select(chapter => chapter.Title).ToArray());
        Assert.Contains("Texto final.", _service.AllParagraphs);
        Assert.DoesNotContain(_service.AllParagraphs, p => p.Contains("Nota de fim"));

        var paragraphIndex = _service.AllParagraphs.FindIndex(p => p.Contains("Texto com chamada"));
        Assert.True(paragraphIndex >= 0);
        var link = Assert.Single(_service.AllParagraphDetails[paragraphIndex].Links);
        Assert.True(link.IsNote);
        Assert.Equal("Nota de fim do primeiro capítulo.", link.NoteText);
    }

    [Fact]
    public void LoadBook_ResolvesInternalLinkBetweenMarkdownChapters()
    {
        var path = WriteMarkdown("""
            # Capítulo Um

            Veja [o segundo capítulo](#capitulo-dois).

            # Capítulo Dois

            Conteúdo do segundo capítulo.
            """);

        Assert.True(_service.LoadBook(path), _service.LastError);

        Assert.Equal(2, _service.Chapters.Count);
        var paragraphIndex = _service.AllParagraphs.FindIndex(p => p.Contains("Veja"));
        Assert.True(paragraphIndex >= 0);
        var link = Assert.Single(_service.AllParagraphDetails[paragraphIndex].Links);
        Assert.False(link.IsExternal);
        Assert.False(link.IsNote);
        Assert.Equal(_service.Chapters[1].GlobalStart, link.TargetGlobalIndex);
        Assert.Equal("Capítulo Dois", _service.AllParagraphs[link.TargetGlobalIndex]);
    }

    [Fact]
    public void LoadBook_ResolvesExplicitMarkdownHeadingAnchor()
    {
        var path = WriteMarkdown("""
            # Capítulo Um

            Veja [o trecho marcado](#marca).

            # Capítulo Dois {#marca}

            Conteúdo do segundo capítulo.
            """);

        Assert.True(_service.LoadBook(path), _service.LastError);

        var paragraphIndex = _service.AllParagraphs.FindIndex(p => p.Contains("Veja"));
        Assert.True(paragraphIndex >= 0);
        var link = Assert.Single(_service.AllParagraphDetails[paragraphIndex].Links);
        Assert.False(link.IsExternal);
        Assert.False(link.IsNote);
        Assert.Equal(_service.Chapters[1].GlobalStart, link.TargetGlobalIndex);
    }

    [Fact]
    public void LoadBook_ResolvesAnchorAttachedToMarkdownParagraph()
    {
        var path = WriteMarkdown("""
            # Capítulo

            Veja [o trecho marcado](#marca).

            <a id="marca"></a>Trecho marcado no parágrafo.
            """);

        Assert.True(_service.LoadBook(path), _service.LastError);

        var paragraphIndex = _service.AllParagraphs.FindIndex(p => p.Contains("Veja"));
        var targetIndex = _service.AllParagraphs.FindIndex(p => p.Contains("Trecho marcado no parágrafo"));
        Assert.True(paragraphIndex >= 0);
        Assert.True(targetIndex >= 0);
        var link = Assert.Single(_service.AllParagraphDetails[paragraphIndex].Links);
        Assert.False(link.IsNote);
        Assert.Equal(targetIndex, link.TargetGlobalIndex);
    }

    [Fact]
    public void LoadBook_KeepsExternalMarkdownLinksReadOnly()
    {
        var path = WriteMarkdown("""
            # Capítulo

            Veja [o site][site] e um link direto <https://example.org>.

            [site]: https://example.com/pagina
            """);

        Assert.True(_service.LoadBook(path), _service.LastError);

        var paragraphIndex = _service.AllParagraphs.FindIndex(p => p.Contains("Veja"));
        Assert.True(paragraphIndex >= 0);
        var links = _service.AllParagraphDetails[paragraphIndex].Links;
        Assert.Equal(2, links.Count);
        Assert.All(links, link =>
        {
            Assert.True(link.IsExternal);
            Assert.False(link.IsNote);
            Assert.Equal(-1, link.TargetGlobalIndex);
        });
        Assert.Equal("https://example.com/pagina", links[0].Href);
    }

    [Fact]
    public void LoadBook_SkipsMarkdownTableOfContentsPage()
    {
        var path = WriteMarkdown("""
            # Livro Exemplo

            ## Sumário

            - [Capítulo Um](#capitulo-um)
            - [Capítulo Dois](#capitulo-dois)

            ## Capítulo Um

            Texto um.

            ## Capítulo Dois

            Texto dois.
            """);

        Assert.True(_service.LoadBook(path), _service.LastError);

        Assert.Equal(new[] { "Capítulo Um", "Capítulo Dois" },
            _service.Chapters.Select(chapter => chapter.Title).ToArray());
        Assert.DoesNotContain(_service.AllParagraphs, p => p.Contains("Sumário"));
        Assert.Contains("Texto um.", _service.AllParagraphs);
        Assert.Contains("Texto dois.", _service.AllParagraphs);
    }

    [Fact]
    public void LoadBook_ReadsMarkdownListsAndTables()
    {
        var path = WriteMarkdown("""
            # Capítulo

            - Primeiro item
            - Segundo item

            | Nome | Valor |
            |------|-------|
            | Alfa | 1     |
            """);

        Assert.True(_service.LoadBook(path), _service.LastError);

        Assert.Contains("Primeiro item", _service.AllParagraphs);
        Assert.Contains("Segundo item", _service.AllParagraphs);
        Assert.Contains("Nome", _service.AllParagraphs);
        Assert.Contains("Valor", _service.AllParagraphs);
        Assert.Contains("Alfa", _service.AllParagraphs);
        Assert.Contains("1", _service.AllParagraphs);
    }

    [Fact]
    public void LoadBook_WithoutHeadingsUsesFileNameAsSingleChapter()
    {
        var path = WriteMarkdown("""
            Primeiro parágrafo.

            Segundo parágrafo.
            """, name: "notas-simples.md");

        Assert.True(_service.LoadBook(path), _service.LastError);

        var chapter = Assert.Single(_service.Chapters);
        Assert.Equal("notas-simples", chapter.Title);
        Assert.Equal("notas-simples", _service.Title);
        Assert.Contains("Primeiro parágrafo.", _service.AllParagraphs);
        Assert.Contains("Segundo parágrafo.", _service.AllParagraphs);
    }

    [Fact]
    public void LoadBook_ReadsUtf8BomMarkdownWithFrontMatter()
    {
        var path = WriteMarkdown("""
            ---
            title: Canção
            ---

            # Capítulo

            Ação e coração.
            """, encoding: new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        Assert.True(_service.LoadBook(path), _service.LastError);

        Assert.Equal("Canção", _service.Title);
        Assert.Equal("Capítulo", Assert.Single(_service.Chapters).Title);
        Assert.Contains("Ação e coração.", _service.AllParagraphs);
    }

    [Fact]
    public void LoadBook_ReadsUndeclaredWindows1252Markdown()
    {
        var path = Path.Combine(_directory, "latin1.md");
        var markdown = "# Coração\n\nJoão e ação em Latin-1.\n";
        File.WriteAllBytes(path, Encoding.Latin1.GetBytes(markdown));

        Assert.True(_service.LoadBook(path), _service.LastError);

        Assert.Equal("Coração", Assert.Single(_service.Chapters).Title);
        Assert.Contains("João e ação em Latin-1.", _service.AllParagraphs);
    }

    [Fact]
    public void LoadBook_KeepsUnclosedFrontMatterAsContent()
    {
        var path = WriteMarkdown("""
            ---
            title: Livro sem fechamento

            # Capítulo

            Texto preservado.
            """);

        Assert.True(_service.LoadBook(path), _service.LastError);

        Assert.Contains("title: Livro sem fechamento", _service.AllParagraphs);
        Assert.Contains("Texto preservado.", _service.AllParagraphs);
    }

    [Fact]
    public void LoadBook_UsesContentIdentitySoRenameKeepsBookKey()
    {
        var markdown = "# Capítulo\n\nTexto identificado pelo conteúdo.\n";
        var first = WriteMarkdown(markdown, name: "original.md");
        var second = WriteMarkdown(markdown, extension: ".markdown", name: "renomeado.markdown");

        Assert.True(_service.LoadBook(first), _service.LastError);
        var firstKey = _service.BookKey;

        Assert.True(_service.LoadBook(second), _service.LastError);
        Assert.Equal(firstKey, _service.BookKey);
    }

    [Fact]
    public void LoadBook_RejectsEmptyMarkdown()
    {
        var path = WriteMarkdown("");

        Assert.False(_service.LoadBook(path));
        Assert.Contains("Markdown", _service.LastError);
        Assert.Empty(_service.Chapters);
    }

    [Fact]
    public void LoadBook_RejectsMarkdownWithoutReadableText()
    {
        var path = WriteMarkdown("""
            ---
            title: Vazio
            ---

            <!-- comentário sem texto -->
            """);

        Assert.False(_service.LoadBook(path));
        Assert.Contains("Markdown", _service.LastError);
        Assert.False(_service.HasContent());
    }

    [Fact]
    public void LoadBook_RejectsMissingMarkdownFile()
    {
        var path = Path.Combine(_directory, "nao-existe.md");

        Assert.False(_service.LoadBook(path));
        Assert.NotEmpty(_service.LastError);
    }
}
