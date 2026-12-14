using System;
using System.IO;
using System.Linq;
using LeitorEPUB.Models;
using LeitorEPUB.Services;

namespace LeitorEPUB.Tests;

public class SettingsServiceTests : IDisposable
{
    private readonly string _directory;
    private readonly string _bookPath;

    public SettingsServiceTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "leitor-settings-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
        _bookPath = Path.Combine(_directory, "livro.epub");
        File.WriteAllText(_bookPath, "conteúdo");
    }

    [Fact]
    public void Preferences_RoundTrip()
    {
        var service = new SettingsService(_directory);
        service.Preferences["theme"] = "dark";
        service.Preferences["language"] = "en";
        Assert.True(service.SavePreferences());

        var reloaded = new SettingsService(_directory);

        Assert.Equal("dark", reloaded.Preferences["theme"]?.ToString());
        Assert.Equal("en", reloaded.Preferences["language"]?.ToString());
    }

    [Fact]
    public void Progress_RoundTrip()
    {
        var service = new SettingsService(_directory);
        Assert.True(service.SaveProgress(_bookPath, 42, 1000, 1.5));

        var progress = service.LoadProgress(_bookPath);

        Assert.NotNull(progress);
        Assert.Equal(42, progress!.GlobalIndex);
        Assert.Equal(1000, progress.TotalParagraphs);
        Assert.Equal(1.5, progress.Speed);
        Assert.Equal(_bookPath, progress.File);
    }

    [Fact]
    public void Progress_IsIsolatedPerBook()
    {
        var otherBook = Path.Combine(_directory, "outro.epub");
        File.WriteAllText(otherBook, "outro");

        var service = new SettingsService(_directory);
        Assert.True(service.SaveProgress(_bookPath, 10, 100, 1.0));

        Assert.Null(service.LoadProgress(otherBook));
    }

    [Fact]
    public void BookVoice_RoundTripAndIsolatedPerBook()
    {
        var otherBook = Path.Combine(_directory, "outro.epub");
        File.WriteAllText(otherBook, "outro");

        var service = new SettingsService(_directory);
        Assert.True(service.SaveBookVoice(_bookPath, "Microsoft Maria"));
        Assert.True(service.SaveBookVoice(otherBook, "Microsoft Zira"));

        var reloaded = new SettingsService(_directory);

        Assert.Equal("Microsoft Maria", reloaded.LoadBookVoice(_bookPath));
        Assert.Equal("Microsoft Zira", reloaded.LoadBookVoice(otherBook));
    }

    [Fact]
    public void BookVoice_ClearRemovesOnlyThatBook()
    {
        var otherBook = Path.Combine(_directory, "outro.epub");
        File.WriteAllText(otherBook, "outro");

        var service = new SettingsService(_directory);
        service.SaveBookVoice(_bookPath, "Microsoft Maria");
        service.SaveBookVoice(otherBook, "Microsoft Zira");

        Assert.True(service.SaveBookVoice(_bookPath, null));

        Assert.Null(service.LoadBookVoice(_bookPath));
        Assert.Equal("Microsoft Zira", service.LoadBookVoice(otherBook));
    }

    [Fact]
    public void CorruptBookVoicesFallBackToNoChoice()
    {
        File.WriteAllText(Path.Combine(_directory, "book_voices.json"), "não é json");

        var service = new SettingsService(_directory);

        Assert.Null(service.LoadBookVoice(_bookPath));
    }

    [Fact]
    public void Bookmarks_RoundTripSortedByIndex()
    {
        var service = new SettingsService(_directory);
        var bookmarks = new[]
        {
            new Bookmark { GlobalIndex = 50, ChapterTitle = "Fim", Preview = "Depois" },
            new Bookmark { GlobalIndex = 10, ChapterTitle = "Início", Preview = "Antes" }
        };

        Assert.True(service.SaveBookmarks(_bookPath, bookmarks));

        var loaded = service.LoadBookmarks(_bookPath);
        Assert.Equal(2, loaded.Count);
        Assert.Equal(10, loaded[0].GlobalIndex);
        Assert.Equal("Início", loaded[0].ChapterTitle);
        Assert.Equal(50, loaded[1].GlobalIndex);
    }

    [Fact]
    public void CorruptPreferencesFallBackToDefaults()
    {
        File.WriteAllText(Path.Combine(_directory, "preferences.json"), "{ isso não é json");

        var service = new SettingsService(_directory);

        Assert.Equal("system", service.Preferences["theme"]?.ToString());
        Assert.Equal("pt", service.Preferences["language"]?.ToString());
    }

    [Fact]
    public void CorruptBookmarksAndProgressReturnEmpty()
    {
        File.WriteAllText(Path.Combine(_directory, "bookmarks.json"), "não é json");
        File.WriteAllText(Path.Combine(_directory, "progress.json"), "não é json");

        var service = new SettingsService(_directory);

        Assert.Empty(service.LoadBookmarks(_bookPath));
        Assert.Null(service.LoadProgress(_bookPath));
    }

    [Fact]
    public void DeleteAllData_RemovesFilesAndResetsPreferences()
    {
        var service = new SettingsService(_directory);
        service.Preferences["theme"] = "dark";
        Assert.True(service.SavePreferences());
        Assert.True(service.SaveProgress(_bookPath, 1, 2, 1.0));
        Assert.True(service.SaveBookmarks(_bookPath, new[] { new Bookmark { GlobalIndex = 1 } }));
        Assert.True(service.SaveBookVoice(_bookPath, "Microsoft Maria"));

        Assert.True(service.DeleteAllData());

        var reloaded = new SettingsService(_directory);
        Assert.Equal("system", reloaded.Preferences["theme"]?.ToString());
        Assert.Null(reloaded.LoadProgress(_bookPath));
        Assert.Empty(reloaded.LoadBookmarks(_bookPath));
        Assert.Null(reloaded.LoadBookVoice(_bookPath));
    }

    public void Dispose()
    {
        try { Directory.Delete(_directory, true); } catch { }
    }
}
