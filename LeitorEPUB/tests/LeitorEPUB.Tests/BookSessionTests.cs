using System;
using System.IO;
using LeitorEPUB.Services;

namespace LeitorEPUB.Tests;

public class BookSessionTests : IDisposable
{
    private readonly string _directory;

    public BookSessionTests()
    {
        _directory = Path.Combine(
            Path.GetTempPath(), "leitor-book-session-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    [Fact]
    public void FailedOpenKeepsTheCurrentBook()
    {
        var session = new BookSession();
        var valid = TestEpubFactory.CreateEpub(_directory, title: "Livro Original");
        Assert.True(session.TryOpen(valid, out var openError), openError);

        var original = session.Current;
        Assert.Equal("Livro Original", original.Title);
        original.GlobalIndex = 1;

        var invalid = Path.Combine(_directory, "quebrado.epub");
        File.WriteAllText(invalid, "isto não é um EPUB");

        var opened = session.TryOpen(invalid, out var error);

        Assert.False(opened);
        Assert.False(string.IsNullOrWhiteSpace(error));
        Assert.Same(original, session.Current);
        Assert.Equal("Livro Original", session.Current.Title);
        Assert.Equal(1, session.Current.GlobalIndex);
        Assert.True(session.Current.HasContent());
    }

    [Fact]
    public void SuccessfulOpenReplacesTheCurrentBook()
    {
        var session = new BookSession();
        var first = TestEpubFactory.CreateEpub(_directory, title: "Primeiro");
        var second = TestEpubFactory.CreateEpub(
            _directory, title: "Segundo", chapterOneBody: "<p>Outro texto.</p>");

        Assert.True(session.TryOpen(first, out var firstError), firstError);
        var original = session.Current;

        Assert.True(session.TryOpen(second, out var secondError), secondError);

        Assert.NotSame(original, session.Current);
        Assert.Equal("Segundo", session.Current.Title);
        Assert.True(session.Current.HasContent());
    }

    [Fact]
    public void FailedFirstOpenLeavesAnEmptySession()
    {
        var session = new BookSession();
        var invalid = Path.Combine(_directory, "inexistente.epub");

        var opened = session.TryOpen(invalid, out var error);

        Assert.False(opened);
        Assert.False(string.IsNullOrWhiteSpace(error));
        Assert.False(session.Current.HasContent());
        Assert.Empty(session.Current.AllParagraphs);
    }

    [Fact]
    public async Task SuccessfulAsyncOpenReplacesTheCurrentBook()
    {
        var session = new BookSession();
        var valid = TestEpubFactory.CreateEpub(_directory, title: "Assíncrono");

        var (success, error) = await session.TryOpenAsync(valid);

        Assert.True(success, error);
        Assert.Equal("Assíncrono", session.Current.Title);
        Assert.True(session.Current.HasContent());
    }

    [Fact]
    public async Task FailedAsyncOpenKeepsTheCurrentBook()
    {
        var session = new BookSession();
        var valid = TestEpubFactory.CreateEpub(_directory, title: "Mantido");
        Assert.True(session.TryOpen(valid, out var openError), openError);
        session.Current.GlobalIndex = 1;

        var invalid = Path.Combine(_directory, "quebrado-async.epub");
        File.WriteAllText(invalid, "isto não é um EPUB");

        var (success, error) = await session.TryOpenAsync(invalid);

        Assert.False(success);
        Assert.False(string.IsNullOrWhiteSpace(error));
        Assert.Equal("Mantido", session.Current.Title);
        Assert.Equal(1, session.Current.GlobalIndex);
        Assert.True(session.Current.HasContent());
    }

    public void Dispose()
    {
        try { Directory.Delete(_directory, true); } catch { }
    }
}
