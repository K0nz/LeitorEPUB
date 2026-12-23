using System;
using System.IO;
using System.Linq;
using System.Text;
using LeitorEPUB.Services;

namespace LeitorEPUB.Tests;

public class HtmlBookLoaderTests : IDisposable
{
    private readonly string _directory;
    private readonly EpubService _service = new();

    public HtmlBookLoaderTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "leitor-html-tests-" + Guid.NewGuid().ToString("N"));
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

    private string WriteHtml(string html, string extension = ".html", string? name = null)
    {
        var path = Path.Combine(_directory, name ?? "livro-" + Guid.NewGuid().ToString("N") + extension);
        File.WriteAllText(path, html, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }

    [Theory]
    [InlineData("pagina.html")]
    [InlineData("pagina.htm")]
    [InlineData("pagina.xhtml")]
    [InlineData("pagina.xht")]
    public void IsHtmlFile_RecognizesHtmlExtensions(string fileName)
    {
        Assert.True(HtmlBookLoader.IsHtmlFile(fileName));
        Assert.False(HtmlBookLoader.IsHtmlFile("livro.epub"));
        Assert.False(HtmlBookLoader.IsHtmlFile("livro.pdf"));
        Assert.False(HtmlBookLoader.IsHtmlFile("livro.md"));
    }

    [Fact]
    public void LoadBook_ReadsHtmlMetadataChaptersAndParagraphs()
    {
        var path = WriteHtml("""
            <!DOCTYPE html>
            <html lang="pt-BR">
            <head>
              <title>Livro em HTML</title>
              <meta name="author" content="Autora Teste" />
              <script>var oculto = "não deve ser lido";</script>
              <style>p { color: red; }</style>
            </head>
            <body>
              <nav><a href="#c1">Sumário de navegação</a></nav>
              <h1>Capítulo Um</h1>
              <p>Primeiro parágrafo.</p>
              <p>Segundo parágrafo.</p>
              <h1>Capítulo Dois</h1>
              <p>Terceiro parágrafo.</p>
            </body>
            </html>
            """);

        Assert.True(_service.LoadBook(path), _service.LastError);

        Assert.Equal(path, _service.CurrentFile);
        Assert.Equal("Livro em HTML", _service.Title);
        Assert.Equal("Autora Teste", _service.Author);
        Assert.Equal("pt", _service.Language);
        Assert.Null(_service.CoverImage);
        Assert.StartsWith("sha-", _service.BookKey);
        Assert.Equal(2, _service.Chapters.Count);
        Assert.Equal("Capítulo Um", _service.Chapters[0].Title);
        Assert.Equal("Capítulo Dois", _service.Chapters[1].Title);
        Assert.Contains("Primeiro parágrafo.", _service.AllParagraphs);
        Assert.Contains("Segundo parágrafo.", _service.AllParagraphs);
        Assert.Contains("Terceiro parágrafo.", _service.AllParagraphs);
        Assert.DoesNotContain(_service.AllParagraphs, p => p.Contains("oculto"));
        Assert.DoesNotContain(_service.AllParagraphs, p => p.Contains("Sumário de navegação"));
        Assert.DoesNotContain(_service.AllParagraphs, p => p.Contains("color: red"));
    }

    [Fact]
    public void LoadBook_RemovesHiddenElements()
    {
        var path = WriteHtml("""
            <html><head><title>Conteúdo oculto</title></head><body>
            <h1>Capítulo</h1>
            <p>Texto visível.</p>
            <div hidden>Segredo pelo atributo hidden.</div>
            <p aria-hidden="true">Segredo por aria-hidden.</p>
            </body></html>
            """);

        Assert.True(_service.LoadBook(path), _service.LastError);

        Assert.Contains("Texto visível.", _service.AllParagraphs);
        Assert.DoesNotContain(_service.AllParagraphs, p => p.Contains("Segredo"));
    }

    [Fact]
    public void LoadBook_ReadsFootnoteInsideTheSameHtmlFile()
    {
        var path = WriteHtml("""
            <html><head><title>Notas no rodapé</title></head><body>
            <h1>Capítulo</h1>
            <p>Antes <sup><a href="#fn1">1</a></sup> depois da chamada.</p>
            <p>Outro parágrafo.</p>
            <ol class="footnotes"><li id="fn1">Texto da nota de rodapé.</li></ol>
            </body></html>
            """);

        Assert.True(_service.LoadBook(path), _service.LastError);

        Assert.Single(_service.Chapters);
        Assert.DoesNotContain(_service.AllParagraphs, p => p.Contains("Texto da nota de rodapé"));

        var paragraphIndex = _service.AllParagraphs.FindIndex(p => p.Contains("Antes"));
        Assert.True(paragraphIndex >= 0);
        var link = Assert.Single(_service.AllParagraphDetails[paragraphIndex].Links);
        Assert.True(link.IsNote);
        Assert.Equal("Texto da nota de rodapé.", link.NoteText);

        var noteSegment = Assert.Single(
            _service.GetSpeechSegments(paragraphIndex),
            segment => segment.IsNote);
        Assert.Equal("Texto da nota de rodapé.", noteSegment.Text);
    }

    [Fact]
    public void LoadBook_ReadsNoteFromAnotherChapterSection()
    {
        var path = WriteHtml("""
            <html><head><title>Notas ao fim</title></head><body>
            <h1>Capítulo Um</h1>
            <p>Texto com chamada <sup><a href="#fn1">1</a></sup> no meio.</p>
            <h1>Capítulo Dois</h1>
            <p>Texto final.</p>
            <h1>Notas</h1>
            <ol class="notas"><li id="fn1">Nota de fim do primeiro capítulo.</li></ol>
            </body></html>
            """);

        Assert.True(_service.LoadBook(path), _service.LastError);

        Assert.Equal(new[] { "Capítulo Um", "Capítulo Dois" },
            _service.Chapters.Select(chapter => chapter.Title).ToArray());
        Assert.DoesNotContain(_service.AllParagraphs, p => p.Contains("Nota de fim"));

        var paragraphIndex = _service.AllParagraphs.FindIndex(p => p.Contains("Texto com chamada"));
        Assert.True(paragraphIndex >= 0);
        var link = Assert.Single(_service.AllParagraphDetails[paragraphIndex].Links);
        Assert.True(link.IsNote);
        Assert.Equal("Nota de fim do primeiro capítulo.", link.NoteText);
    }

    [Fact]
    public void LoadBook_ResolvesInternalLinkBetweenHtmlChapters()
    {
        var path = WriteHtml("""
            <html><head><title>Links internos</title></head><body>
            <h1>Capítulo Um</h1>
            <p>Veja <a href="#cap2">o segundo capítulo</a>.</p>
            <h1 id="cap2">Capítulo Dois</h1>
            <p>Conteúdo do segundo capítulo.</p>
            </body></html>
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
    public void LoadBook_ResolvesNamedAnchorBetweenHtmlChapters()
    {
        var path = WriteHtml("""
            <html><head><title>Âncoras</title></head><body>
            <h1>Capítulo Um</h1>
            <p>Veja <a href="#alvo">o trecho seguinte</a>.</p>
            <h1>Capítulo Dois</h1>
            <p><a name="alvo"></a>Trecho marcado pelo nome.</p>
            </body></html>
            """);

        Assert.True(_service.LoadBook(path), _service.LastError);

        var paragraphIndex = _service.AllParagraphs.FindIndex(p => p.Contains("Veja"));
        var link = Assert.Single(_service.AllParagraphDetails[paragraphIndex].Links);
        Assert.False(link.IsExternal);
        Assert.False(link.IsNote);
        Assert.Equal(
            _service.AllParagraphs.FindIndex(p => p.Contains("Trecho marcado pelo nome")),
            link.TargetGlobalIndex);
    }

    [Fact]
    public void LoadBook_KeepsExternalLinkReadOnly()
    {
        var path = WriteHtml("""
            <html><head><title>Links externos</title></head><body>
            <h1>Capítulo</h1>
            <p>Veja <a href="https://example.com/pagina">o site externo</a>.</p>
            </body></html>
            """);

        Assert.True(_service.LoadBook(path), _service.LastError);

        var paragraphIndex = _service.AllParagraphs.FindIndex(p => p.Contains("Veja"));
        var link = Assert.Single(_service.AllParagraphDetails[paragraphIndex].Links);
        Assert.True(link.IsExternal);
        Assert.False(link.IsNote);
        Assert.Equal(-1, link.TargetGlobalIndex);
    }

    [Fact]
    public void LoadBook_SplitsChaptersInsideNestedContainers()
    {
        var path = WriteHtml("""
            <html><head><title>Contêineres</title></head><body>
            <div class="book">
              <div class="chapter"><h2>Um</h2><p>Texto um.</p></div>
              <div class="chapter"><h2>Dois</h2><p>Texto dois.</p></div>
            </div>
            </body></html>
            """);

        Assert.True(_service.LoadBook(path), _service.LastError);

        Assert.Equal(new[] { "Um", "Dois" },
            _service.Chapters.Select(chapter => chapter.Title).ToArray());
        Assert.Contains("Texto um.", _service.AllParagraphs);
        Assert.Contains("Texto dois.", _service.AllParagraphs);
    }

    [Fact]
    public void LoadBook_MergesShortTitlePageIntoFirstChapter()
    {
        var path = WriteHtml("""
            <html><head><title>Livro com folha de rosto</title></head><body>
            <h1>Livro Exemplo</h1>
            <p>Por Fulano de Tal</p>
            <h2>Capítulo Um</h2><p>Texto um.</p>
            <h2>Capítulo Dois</h2><p>Texto dois.</p>
            </body></html>
            """);

        Assert.True(_service.LoadBook(path), _service.LastError);

        Assert.Equal(new[] { "Capítulo Um", "Capítulo Dois" },
            _service.Chapters.Select(chapter => chapter.Title).ToArray());
        Assert.Contains("Livro Exemplo", _service.AllParagraphs);
        Assert.Contains("Por Fulano de Tal", _service.AllParagraphs);
        Assert.Contains("Texto um.", _service.AllParagraphs);
        Assert.Contains("Texto dois.", _service.AllParagraphs);
    }

    [Fact]
    public void LoadBook_SkipsTableOfContentsPage()
    {
        var path = WriteHtml("""
            <html><head><title>Livro com sumário</title></head><body>
            <h1>Livro Exemplo</h1>
            <p>Por Fulano de Tal</p>
            <h2>Sumário</h2>
            <ul>
              <li><a href="#c1">Capítulo Um</a></li>
              <li><a href="#c2">Capítulo Dois</a></li>
              <li><a href="#c3">Capítulo Três</a></li>
            </ul>
            <h2 id="c1">Capítulo Um</h2><p>Texto um.</p>
            <h2 id="c2">Capítulo Dois</h2><p>Texto dois.</p>
            <h2 id="c3">Capítulo Três</h2><p>Texto três.</p>
            </body></html>
            """);

        Assert.True(_service.LoadBook(path), _service.LastError);

        Assert.Equal(new[] { "Capítulo Um", "Capítulo Dois", "Capítulo Três" },
            _service.Chapters.Select(chapter => chapter.Title).ToArray());
        Assert.DoesNotContain(_service.AllParagraphs, p => p.Contains("Sumário"));
        Assert.Contains("Texto três.", _service.AllParagraphs);
    }

    [Fact]
    public void LoadBook_DoesNotSplitOnHeadingInsideBlockquote()
    {
        var path = WriteHtml("""
            <html><head><title>Citação</title></head><body>
            <h1>Capítulo Um</h1>
            <blockquote><h1>Título citado</h1><p>Citação.</p></blockquote>
            <p>Texto do capítulo.</p>
            <h1>Capítulo Dois</h1>
            <p>Mais texto.</p>
            </body></html>
            """);

        Assert.True(_service.LoadBook(path), _service.LastError);

        Assert.Equal(new[] { "Capítulo Um", "Capítulo Dois" },
            _service.Chapters.Select(chapter => chapter.Title).ToArray());
        Assert.Contains("Título citado", _service.AllParagraphs);
    }

    [Fact]
    public void LoadBook_WithoutHeadingsUsesTitleAsSingleChapter()
    {
        var path = WriteHtml("""
            <html><head><title>Página simples</title></head><body>
            <p>Só um parágrafo.</p>
            <p>E outro.</p>
            </body></html>
            """);

        Assert.True(_service.LoadBook(path), _service.LastError);

        var chapter = Assert.Single(_service.Chapters);
        Assert.Equal("Página simples", chapter.Title);
        Assert.Equal("Página simples", _service.Title);
        Assert.Contains("Só um parágrafo.", _service.AllParagraphs);
        Assert.Contains("E outro.", _service.AllParagraphs);
    }

    [Fact]
    public void LoadBook_SkipsTableOfContentsWhenOnlyOneChapterFollows()
    {
        var path = WriteHtml("""
            <html><head><title>Livro curto</title></head><body>
            <h1>Sumário</h1>
            <ul>
              <li><a href="#c1">Capítulo Único</a></li>
              <li><a href="#c1">Segunda entrada</a></li>
            </ul>
            <h1 id="c1">Capítulo Único</h1><p>Texto do capítulo.</p>
            </body></html>
            """);

        Assert.True(_service.LoadBook(path), _service.LastError);

        var chapter = Assert.Single(_service.Chapters);
        Assert.Equal("Capítulo Único", chapter.Title);
        Assert.Contains("Texto do capítulo.", _service.AllParagraphs);
        Assert.DoesNotContain(_service.AllParagraphs, p => p.Contains("Segunda entrada"));
    }

    [Fact]
    public void LoadBook_ReadsMultipleFootnotesInSameFileInOrder()
    {
        var path = WriteHtml("""
            <html><head><title>Duas notas</title></head><body>
            <h1>Capítulo</h1>
            <p>Antes <sup><a href="#fn1">1</a></sup> meio <sup><a href="#fn2">2</a></sup> depois.</p>
            <p>Outro parágrafo.</p>
            <ol class="footnotes">
              <li id="fn1">Primeira nota.</li>
              <li id="fn2">Segunda nota.</li>
            </ol>
            </body></html>
            """);

        Assert.True(_service.LoadBook(path), _service.LastError);

        var paragraphIndex = _service.AllParagraphs.FindIndex(p => p.Contains("Antes"));
        Assert.True(paragraphIndex >= 0);
        var links = _service.AllParagraphDetails[paragraphIndex].Links
            .Where(link => link.IsNote)
            .ToList();
        Assert.Equal(2, links.Count);
        Assert.Equal("Primeira nota.", links[0].NoteText);
        Assert.Equal("Segunda nota.", links[1].NoteText);

        var notes = _service.GetSpeechSegments(paragraphIndex)
            .Where(segment => segment.IsNote)
            .Select(segment => segment.Text)
            .ToList();
        Assert.Equal(new[] { "Primeira nota.", "Segunda nota." }, notes);
        Assert.DoesNotContain(_service.AllParagraphs, p => p.Contains("Primeira nota"));
        Assert.DoesNotContain(_service.AllParagraphs, p => p.Contains("Segunda nota"));
    }

    [Fact]
    public void LoadBook_ReadsMalformedUnclosedHtml()
    {
        var path = WriteHtml("""
            <html><head><title>HTML quebrado</title></head>
            <body>
            <span></div>
            <h1>Capítulo Um</h1>
            <p>Texto com <b>negrito
            <p>Outro parágrafo do primeiro capítulo.
            <div class=chapter><h1>Capítulo Dois</h1>
            <p>Fim do arquivo sem fechar as tags
            """);

        Assert.True(_service.LoadBook(path), _service.LastError);

        Assert.Equal("HTML quebrado", _service.Title);
        Assert.Equal(new[] { "Capítulo Um", "Capítulo Dois" },
            _service.Chapters.Select(chapter => chapter.Title).ToArray());
        Assert.Contains(_service.AllParagraphs, p => p.Contains("negrito"));
        Assert.Contains(_service.AllParagraphs, p => p.Contains("Outro parágrafo do primeiro capítulo."));
        Assert.Contains(_service.AllParagraphs, p => p.Contains("Fim do arquivo sem fechar as tags"));
    }

    [Fact]
    public void LoadBook_ReadsUndeclaredWindows1252Html()
    {
        var html = "<html><head><title>João e coração</title></head><body>" +
                   "<h1>Coração</h1><p>João e coração em Latin-1.</p></body></html>";
        var path = Path.Combine(_directory, "latin1.html");
        File.WriteAllBytes(path, Encoding.Latin1.GetBytes(html));

        Assert.True(_service.LoadBook(path), _service.LastError);

        Assert.Contains("João e coração em Latin-1.", _service.AllParagraphs);
    }

    [Fact]
    public void LoadBook_UsesDeclaredCharset()
    {
        var html = "<html><head><meta charset=\"iso-8859-1\"><title>Canção</title></head><body>" +
                   "<h1>Canção</h1><p>Ação e canção.</p></body></html>";
        var path = Path.Combine(_directory, "charset.html");
        File.WriteAllBytes(path, Encoding.Latin1.GetBytes(html));

        Assert.True(_service.LoadBook(path), _service.LastError);

        Assert.Equal("Canção", _service.Title);
        Assert.Contains("Ação e canção.", _service.AllParagraphs);
    }

    [Fact]
    public void LoadBook_UsesContentIdentitySoRenameKeepsBookKey()
    {
        var html = "<html><head><title>Renomeável</title></head><body><h1>Capítulo</h1><p>Texto.</p></body></html>";
        var first = WriteHtml(html, name: "original.html");
        var second = WriteHtml(html, name: "renomeado.html");

        Assert.True(_service.LoadBook(first), _service.LastError);
        var firstKey = _service.BookKey;

        Assert.True(_service.LoadBook(second), _service.LastError);
        Assert.Equal(firstKey, _service.BookKey);
    }

    [Fact]
    public void LoadBook_RejectsHtmlWithoutReadableText()
    {
        var path = WriteHtml("""
            <html><head><title>Vazio</title><script>var x = 1;</script></head>
            <body><nav><a href="#">Menu</a></nav></body></html>
            """);

        Assert.False(_service.LoadBook(path));
        Assert.NotEmpty(_service.LastError);
        Assert.False(_service.HasContent());
        Assert.Empty(_service.Chapters);
    }

    [Fact]
    public void LoadBook_RejectsMissingHtmlFile()
    {
        var path = Path.Combine(_directory, "nao-existe.html");

        Assert.False(_service.LoadBook(path));
        Assert.NotEmpty(_service.LastError);
    }
}
