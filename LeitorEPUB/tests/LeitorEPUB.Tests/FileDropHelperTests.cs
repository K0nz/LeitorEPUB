using LeitorEPUB.Helpers;

namespace LeitorEPUB.Tests;

public class FileDropHelperTests
{
    [Fact]
    public void ReturnsTheFirstEpubCaseInsensitively()
    {
        var result = FileDropHelper.GetFirstBookPath(
            new[] { @"C:\livros\capa.jpg", @"C:\livros\Ilíada.EPUB", @"C:\livros\outro.epub" });

        Assert.Equal(@"C:\livros\Ilíada.EPUB", result);
    }

    [Theory]
    [InlineData("pagina.html")]
    [InlineData("pagina.HTM")]
    [InlineData("capitulo.xhtml")]
    [InlineData("capitulo.XHT")]
    public void AcceptsHtmlFiles(string fileName)
    {
        var result = FileDropHelper.GetFirstBookPath(
            new[] { @"C:\livros\capa.jpg", @"C:\livros\" + fileName });

        Assert.Equal(@"C:\livros\" + fileName, result);
    }

    [Theory]
    [InlineData("livro.mobi")]
    [InlineData("LIVRO.MOBI")]
    [InlineData("livro.azw3")]
    [InlineData("LIVRO.AZW3")]
    [InlineData("livro.azw")]
    [InlineData("livro.prc")]
    public void AcceptsMobiAndAzw3Files(string fileName)
    {
        var result = FileDropHelper.GetFirstBookPath(
            new[] { @"C:\livros\capa.jpg", @"C:\livros\" + fileName });

        Assert.Equal(@"C:\livros\" + fileName, result);
    }

    [Theory]
    [InlineData("capitulo.md")]
    [InlineData("LIVRO.MD")]
    [InlineData("notas.markdown")]
    [InlineData("NOTAS.MARKDOWN")]
    public void AcceptsMarkdownFiles(string fileName)
    {
        var result = FileDropHelper.GetFirstBookPath(
            new[] { @"C:\livros\capa.jpg", @"C:\livros\" + fileName });

        Assert.Equal(@"C:\livros\" + fileName, result);
    }

    [Fact]
    public void SupportedExtensions_MatchesEverySupportedBookFormat()
    {
        Assert.Equal(
            new[]
            {
                ".epub", ".mobi", ".azw3", ".azw", ".prc",
                ".html", ".htm", ".xhtml", ".xht", ".md", ".markdown"
            },
            FileDropHelper.SupportedExtensions);

        foreach (var extension in FileDropHelper.SupportedExtensions)
        {
            var path = @"C:\livros\LIVRO" + extension.ToUpperInvariant();
            Assert.Equal(path, FileDropHelper.GetFirstBookPath(new[] { path }));
        }
    }

    [Fact]
    public void AssociatedExtensions_OnlyMatchesBookFormats()
    {
        Assert.Equal(
            new[] { ".epub", ".mobi", ".azw3", ".azw", ".prc", ".md", ".markdown" },
            FileDropHelper.AssociatedExtensions);

        foreach (var extension in FileDropHelper.SupportedExtensions)
        {
            var isHtml = extension is ".html" or ".htm" or ".xhtml" or ".xht";
            Assert.Equal(!isHtml, FileDropHelper.AssociatedExtensions.Contains(extension));
        }

        Assert.DoesNotContain(".txt", FileDropHelper.AssociatedExtensions);
    }

    [Fact]
    public void ReturnsTheFirstBookWhenEpubHtmlAndMarkdownAreMixed()
    {
        var result = FileDropHelper.GetFirstBookPath(
            new[]
            {
                @"C:\livros\nota.txt", @"C:\livros\livro.md",
                @"C:\livros\artigo.html", @"C:\livros\livro.epub"
            });

        Assert.Equal(@"C:\livros\livro.md", result);
    }

    [Fact]
    public void IgnoresFilesThatAreNotSupportedBooks()
    {
        var result = FileDropHelper.GetFirstBookPath(
            new[]
            {
                @"C:\livros\nota.txt", @"C:\livros\livro.pdf",
                @"C:\livros\livro.docx", @"C:\livros\x.html.bak"
            });

        Assert.Null(result);
    }

    [Fact]
    public void ReturnsNullForNullList()
    {
        Assert.Null(FileDropHelper.GetFirstBookPath(null));
    }

    [Fact]
    public void ReturnsNullForEmptyList()
    {
        Assert.Null(FileDropHelper.GetFirstBookPath(Array.Empty<string>()));
    }

    [Fact]
    public void ReturnsNullForBlankPaths()
    {
        Assert.Null(FileDropHelper.GetFirstBookPath(new[] { "", "   " }));
    }
}
