using LeitorEPUB.Helpers;

namespace LeitorEPUB.Tests;

public class FileDropHelperTests
{
    [Fact]
    public void ReturnsTheFirstEpubCaseInsensitively()
    {
        var result = FileDropHelper.GetFirstEpubPath(
            new[] { @"C:\livros\capa.jpg", @"C:\livros\Ilíada.EPUB", @"C:\livros\outro.epub" });

        Assert.Equal(@"C:\livros\Ilíada.EPUB", result);
    }

    [Fact]
    public void IgnoresFilesThatAreNotEpub()
    {
        var result = FileDropHelper.GetFirstEpubPath(
            new[] { @"C:\livros\nota.txt", @"C:\livros\livro.pdf" });

        Assert.Null(result);
    }

    [Fact]
    public void ReturnsNullForNullList()
    {
        Assert.Null(FileDropHelper.GetFirstEpubPath(null));
    }

    [Fact]
    public void ReturnsNullForEmptyList()
    {
        Assert.Null(FileDropHelper.GetFirstEpubPath(Array.Empty<string>()));
    }

    [Fact]
    public void ReturnsNullForBlankPaths()
    {
        Assert.Null(FileDropHelper.GetFirstEpubPath(new[] { "", "   " }));
    }
}
