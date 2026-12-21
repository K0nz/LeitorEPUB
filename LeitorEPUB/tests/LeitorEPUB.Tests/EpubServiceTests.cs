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
    public void LoadBook_ReadsNoteWhenTargetIdIsInsideTheParagraph()
    {
        var path = TestEpubFactory.CreateEpubWithDocuments(_directory, new[]
        {
            new TestDocument("ch1", "chap1.xhtml",
                "<h1>Capítulo</h1><p>Veja <a href=\"notas.xhtml#nota01\" epub:type=\"noteref\">1</a>.</p>",
                "Capítulo"),
            new TestDocument("n1", "notas.xhtml",
                "<h1>Notas</h1><p class=\"nota\"><a href=\"chap1.xhtml#nota01\" id=\"nota01\">1</a> - Texto da nota.</p>")
        });

        Assert.True(_service.LoadBook(path), _service.LastError);

        Assert.Single(_service.Chapters);
        var paragraphIndex = _service.AllParagraphs.FindIndex(p => p.Contains("Veja"));
        Assert.True(paragraphIndex >= 0);
        var link = Assert.Single(_service.AllParagraphDetails[paragraphIndex].Links);
        Assert.True(link.IsNote);
        Assert.Equal("Texto da nota.", link.NoteText);
        Assert.DoesNotContain(_service.AllParagraphs, p => p.Contains("Texto da nota"));
    }

    [Fact]
    public void LoadBook_ReadsNoteFromTableRowWhenAnchorIsBesideIt()
    {
        var path = TestEpubFactory.CreateEpubWithDocuments(_directory, new[]
        {
            new TestDocument("ch1", "chap1.xhtml",
                "<h1>Capítulo</h1><p>Um texto com <a href=\"#filepos2\" epub:type=\"noteref\">1</a> chamada.</p>" +
                "<table><tr><td>1</td><td>Nota na tabela.</td></tr><a id=\"filepos2\"></a></table>",
                "Capítulo")
        });

        Assert.True(_service.LoadBook(path), _service.LastError);

        Assert.Single(_service.Chapters);
        var paragraphIndex = _service.AllParagraphs.FindIndex(p => p.Contains("Um texto com"));
        Assert.True(paragraphIndex >= 0);
        var link = Assert.Single(_service.AllParagraphDetails[paragraphIndex].Links);
        Assert.True(link.IsNote);
        Assert.Equal("Nota na tabela.", link.NoteText);
        Assert.DoesNotContain(_service.AllParagraphs, p => p.Contains("Nota na tabela"));
    }

    [Fact]
    public void LoadBook_ReadsLinkedNoteAtReferenceAndKeepsFileOutOfChapters()
    {
        var path = TestEpubFactory.CreateEpubWithDocuments(_directory, new[]
        {
            new TestDocument("ch1", "chap1.xhtml",
                "<h1>Capítulo Um</h1><p>Antes <a href=\"notes.xhtml#n1\" epub:type=\"noteref\">1</a> depois.</p>",
                "Abertura"),
            new TestDocument("notes", "notes.xhtml",
                "<h1>Notas</h1><p class=\"note\" id=\"n1\">Texto da nota.</p>",
                "Notas"),
            new TestDocument("ch2", "chap2.xhtml", "<p>Fim.</p>", "Desfecho")
        });

        Assert.True(_service.LoadBook(path), _service.LastError);

        Assert.Equal(2, _service.Chapters.Count);
        Assert.Equal("Abertura", _service.Chapters[0].Title);
        Assert.Equal("Desfecho", _service.Chapters[1].Title);
        Assert.DoesNotContain(_service.AllParagraphs, p => p.Contains("Texto da nota"));

        var paragraphIndex = _service.AllParagraphs.FindIndex(p => p.StartsWith("Antes"));
        Assert.True(paragraphIndex >= 0);
        var paragraph = _service.AllParagraphDetails[paragraphIndex];
        var link = Assert.Single(paragraph.Links);
        Assert.True(link.IsNote);
        Assert.Equal("Texto da nota.", link.NoteText);

        var segments = _service.GetSpeechSegments(paragraphIndex);
        Assert.Contains(segments, s => s.IsNote && s.Text == "Texto da nota.");
        Assert.Contains(segments, s => !s.IsNote && s.Text.Contains("depois"));
    }

    [Fact]
    public void GetSpeechSegments_ReadsBothNotesInTheOrderTheyAppear()
    {
        var path = TestEpubFactory.CreateEpubWithDocuments(_directory, new[]
        {
            new TestDocument("ch1", "chap1.xhtml",
                "<h1>Capítulo</h1><p>Antes <a href=\"notes.xhtml#n1\" epub:type=\"noteref\">1</a> meio " +
                "<a href=\"notes.xhtml#n2\" epub:type=\"noteref\">2</a> depois.</p>",
                "Abertura"),
            new TestDocument("notes", "notes.xhtml",
                "<h1>Notas</h1><p class=\"note\" id=\"n1\">Primeira nota.</p>" +
                "<p class=\"note\" id=\"n2\">Segunda nota.</p>",
                "Notas")
        });

        Assert.True(_service.LoadBook(path), _service.LastError);

        var paragraphIndex = _service.AllParagraphs.FindIndex(p => p.StartsWith("Antes"));
        Assert.True(paragraphIndex >= 0);
        var links = _service.AllParagraphDetails[paragraphIndex].Links
            .Where(l => l.IsNote)
            .ToList();
        Assert.Equal(2, links.Count);
        Assert.Equal("Primeira nota.", links[0].NoteText);
        Assert.Equal("Segunda nota.", links[1].NoteText);

        var segments = _service.GetSpeechSegments(paragraphIndex);
        var notes = segments.Where(s => s.IsNote).Select(s => s.Text).ToList();
        Assert.Equal(new[] { "Primeira nota.", "Segunda nota." }, notes);
        Assert.Contains(segments, s => !s.IsNote && s.Text.Contains("meio"));
        Assert.Contains(segments, s => !s.IsNote && s.Text.Contains("depois"));
    }

    [Fact]
    public void GetSpeechSegments_MapsEverySpokenTextBackToTheParagraph()
    {
        var path = TestEpubFactory.CreateEpubWithDocuments(_directory, new[]
        {
            new TestDocument("ch1", "chap1.xhtml",
                "<h1>Capítulo</h1><p>Antes <a href=\"notes.xhtml#n1\" epub:type=\"noteref\">1</a> " +
                "meio <a href=\"notes.xhtml#n2\" epub:type=\"noteref\">2</a> depois.</p>",
                "Abertura"),
            new TestDocument("notes", "notes.xhtml",
                "<h1>Notas</h1><p class=\"note\" id=\"n1\">Primeira nota.</p>" +
                "<p class=\"note\" id=\"n2\">Segunda nota.</p>", "Notas")
        });

        Assert.True(_service.LoadBook(path), _service.LastError);

        var paragraphIndex = _service.AllParagraphs.FindIndex(p => p.StartsWith("Antes"));
        Assert.True(paragraphIndex >= 0);

        var details = _service.AllParagraphDetails[paragraphIndex];
        var spoken = _service.GetSpeechSegments(paragraphIndex)
            .Where(s => !s.IsNote)
            .ToList();

        Assert.NotEmpty(spoken);
        Assert.All(spoken, segment =>
        {
            Assert.True(segment.SourceStart >= 0);
            Assert.True(segment.SourceStart + segment.SourceLength <= details.Text.Length);
            Assert.Equal(
                segment.Text,
                details.Text.Substring(segment.SourceStart, segment.SourceLength));
        });
    }

    [Fact]
    public void LoadBook_AttachesOrphanNotesToMatchingChapter()
    {
        var path = TestEpubFactory.CreateEpubWithDocuments(_directory, new[]
        {
            new TestDocument("c1", "canto1.xhtml",
                "<h1>Canto I</h1><p>Texto principal.</p>", "Canto I"),
            new TestDocument("c2", "canto2.xhtml",
                "<h1>Canto II</h1><p>Outro texto.</p>", "Canto II"),
            new TestDocument("n1", "Notas_001.xhtml",
                "<h1>Notas ao Canto 1</h1><p class=\"notes\">Primeira nota.</p>",
                "Notas ao Canto 1"),
            new TestDocument("n2", "Notas_002.xhtml",
                "<h1>Notas ao Canto 2</h1><p class=\"notes\">Segunda nota.</p>",
                "Notas ao Canto 2")
        });

        Assert.True(_service.LoadBook(path), _service.LastError);

        Assert.Equal(2, _service.Chapters.Count);
        Assert.Contains("Primeira nota.", _service.Chapters[0].EndNotes);
        Assert.Contains("Segunda nota.", _service.Chapters[1].EndNotes);
        Assert.DoesNotContain(_service.AllParagraphs, p => p.Contains("Primeira nota"));

        var last = _service.Chapters[0].GlobalEnd;
        var segments = _service.GetSpeechSegments(last);
        Assert.Contains(segments, s => s.Text == "Primeira nota.");
    }

    [Fact]
    public void LoadBook_DoesNotTreatBookTitledNotesAsNoteFile()
    {
        var path = TestEpubFactory.CreateEpubWithDocuments(_directory, new[]
        {
            new TestDocument("ch1", "notes.xhtml",
                "<h1>Notes from Underground</h1><p>I am a sick man.</p>",
                "Notes from Underground")
        });

        Assert.True(_service.LoadBook(path), _service.LastError);

        var chapter = Assert.Single(_service.Chapters);
        Assert.Equal("Notes from Underground", chapter.Title);
        Assert.Empty(chapter.EndNotes);
        Assert.Contains(_service.AllParagraphs, p => p.Contains("I am a sick man"));
    }

    [Fact]
    public void LoadBook_ReadsDefinitionListNoteFromDetailsText()
    {
        var path = TestEpubFactory.CreateEpubWithDocuments(_directory, new[]
        {
            new TestDocument("ch1", "chap1.xhtml",
                "<h1>Capítulo</h1><p>Veja <a href=\"nota1.xhtml#note_1\" class=\"noteref\">1</a>.</p>",
                "Capítulo"),
            new TestDocument("n1", "nota1.xhtml",
                "<dl class=\"notes\"><dt id=\"note_1\">[<a href=\"chap1.xhtml#back_1\">1</a>]</dt><dd>Nota em lista.</dd></dl>")
        });

        Assert.True(_service.LoadBook(path), _service.LastError);

        Assert.Single(_service.Chapters);
        var paragraphIndex = _service.AllParagraphs.FindIndex(p => p.Contains("Veja"));
        Assert.True(paragraphIndex >= 0);
        var link = Assert.Single(_service.AllParagraphDetails[paragraphIndex].Links);
        Assert.True(link.IsNote);
        Assert.Equal("Nota em lista.", link.NoteText);
        Assert.DoesNotContain(_service.AllParagraphs, p => p.Contains("Nota em lista"));
    }

    [Fact]
    public void LoadBook_ResolvesCrossReferenceAndLeavesExternalLinksAlone()
    {
        var path = TestEpubFactory.CreateEpubWithDocuments(_directory, new[]
        {
            new TestDocument("ch1", "chap1.xhtml",
                "<h1>Um</h1><p>Veja <a href=\"chap2.xhtml#sec2\">o trecho</a> e <a href=\"https://example.com\">o site</a>.</p>",
                "Um"),
            new TestDocument("ch2", "chap2.xhtml",
                "<h1>Dois</h1><p>Começo.</p><p id=\"sec2\">Trecho certo.</p>", "Dois")
        });

        Assert.True(_service.LoadBook(path), _service.LastError);

        var paragraphIndex = _service.AllParagraphs.FindIndex(p => p.Contains("Veja"));
        Assert.True(paragraphIndex >= 0);
        var links = _service.AllParagraphDetails[paragraphIndex].Links;
        var cross = Assert.Single(links, l => l.Href.Contains("chap2"));
        Assert.False(cross.IsNote);
        Assert.Equal(
            _service.AllParagraphs.IndexOf("Trecho certo."),
            cross.TargetGlobalIndex);

        var external = Assert.Single(links, l => l.Href.StartsWith("https://"));
        Assert.True(external.IsExternal);
        Assert.False(external.IsNote);
    }

    [Fact]
    public void LoadBook_ReadsFootnoteInsideSameChapterAtReference()
    {
        var path = TestEpubFactory.CreateEpubWithDocuments(_directory, new[]
        {
            new TestDocument("ch1", "chap1.xhtml",
                "<h1>Capítulo</h1><p>Um texto bem mais longo para o capítulo não parecer um arquivo de notas<sup><a href=\"#f1\" epub:type=\"noteref\">1</a></sup> e continua depois da chamada.</p><p class=\"note\" id=\"f1\">Nota local.</p>",
                "Capítulo")
        });

        Assert.True(_service.LoadBook(path), _service.LastError);

        Assert.Single(_service.Chapters);
        Assert.DoesNotContain(_service.AllParagraphs, p => p.Contains("Nota local"));
        var paragraphIndex = _service.AllParagraphs.FindIndex(p => p.Contains("Um texto bem mais longo"));
        Assert.True(paragraphIndex >= 0);
        var link = Assert.Single(_service.AllParagraphDetails[paragraphIndex].Links);
        Assert.True(link.IsNote);
        Assert.Equal("Nota local.", link.NoteText);

        var segments = _service.GetSpeechSegments(paragraphIndex);
        Assert.Contains(segments, s => s.IsNote && s.Text == "Nota local.");
        Assert.Contains(segments, s => !s.IsNote && s.Text.Contains("continua depois"));
    }

    [Fact]
    public void MapLegacyIndexAndPreviewMigrationFindTheRightParagraph()
    {
        var path = TestEpubFactory.CreateEpub(_directory);
        Assert.True(_service.LoadBook(path), _service.LastError);

        var total = _service.GetTotalParagraphs();
        Assert.Equal(0, _service.MapLegacyIndex(0, 10));
        Assert.Equal(total - 1, _service.MapLegacyIndex(9, 10));
        Assert.Equal(total - 1, _service.MapLegacyIndex(999, 10));

        var preview = "Terceiro parágrafo.";
        var found = _service.FindParagraphByPreview(preview, 0);
        Assert.InRange(found, 0, total - 1);
        Assert.StartsWith("Terceiro parágrafo", _service.AllParagraphs[found]);
        Assert.Equal(-1, _service.FindParagraphByPreview("curto", 0));
    }

    [Fact]
    public void LoadBook_BookKeyIsStableWhenFileIsRenamed()
    {
        var original = TestEpubFactory.CreateEpub(_directory);
        var renamed = Path.Combine(_directory, "nome-novo.epub");
        File.Copy(original, renamed);

        Assert.True(_service.LoadBook(original), _service.LastError);
        var originalKey = _service.BookKey;
        Assert.NotEmpty(originalKey);

        var other = new EpubService();
        Assert.True(other.LoadBook(renamed), other.LastError);

        Assert.Equal(originalKey, other.BookKey);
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
