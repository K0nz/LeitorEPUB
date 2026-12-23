using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using LeitorEPUB.Services;

namespace LeitorEPUB.Tests;

public class MobiBookLoaderTests : IDisposable
{
    private readonly string _directory;

    public MobiBookLoaderTests()
    {
        _directory = Path.Combine(
            Path.GetTempPath(), "leitor-mobi-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        try { Directory.Delete(_directory, true); } catch { }
    }

    private string Save(string name, byte[] bytes)
    {
        var path = Path.Combine(_directory, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    // ============================================================
    // MOBI 6
    // ============================================================

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(17480)]
    public void Mobi6LoadsChaptersNotesLinksImagesAndCoverWithEveryCompression(int compression)
    {
        var figure = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4 };
        var cover = new byte[] { 0xFF, 0xD8, 0xFF, 0xE1, 9, 8, 7, 6, 5 };
        var template = """
            <html><head><title>Ignored header title</title></head><body>
            <h1 id="cap1">Chapter One</h1>
            <p>First paragraph with a note<sup><a filepos=1111111111>[1]</a></sup> and an <a href="https://example.com">external link</a>.</p>
            <p><img recindex="00001" alt="figure" /></p>
            <h1 id="cap2">Chapter Two</h1>
            <p>Second paragraph with a <a filepos=2222222222>link to chapter two</a>.</p>
            <p id="note-target">Note text for the first reference.</p>
            </body></html>
            """;
        var notePosition = Encoding.UTF8.GetByteCount(template[..template.IndexOf("<p id=\"note-target\">", StringComparison.Ordinal)]);
        var chapterPosition = Encoding.UTF8.GetByteCount(template[..template.IndexOf("<h1 id=\"cap2\">", StringComparison.Ordinal)]);
        var html = template
            .Replace("1111111111", notePosition.ToString("0000000000", CultureInfo.InvariantCulture))
            .Replace("2222222222", chapterPosition.ToString("0000000000", CultureInfo.InvariantCulture));
        Assert.Equal(template.Length, html.Length);

        var path = Save("book.mobi", TestMobiBuilder.BuildMobi6(
            Encoding.UTF8.GetBytes(html),
            new[] { figure, cover },
            new TestMobiBuilder.MobiOptions(
                Compression: compression,
                Cover: 1,
                Title: "Livro Móvel",
                Author: "Ana & Bruno",
                Language: "pt")));

        var book = MobiBookLoader.Load(path);
        Assert.Equal("Livro Móvel", book.Title);
        Assert.Equal("Ana, Bruno", book.Author);
        Assert.Equal("pt", book.Language);
        Assert.Equal(cover, book.CoverImage);
        var raw = string.Join(" ", book.Parts.Select(part => part.Content));
        Assert.Contains("image00001.jpg", raw);
        Assert.DoesNotContain("recindex", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("filepos=", raw, StringComparison.OrdinalIgnoreCase);

        var service = new EpubService();
        Assert.True(service.LoadBook(path), service.LastError);
        Assert.Equal("Livro Móvel", service.Title);
        Assert.Equal("Ana, Bruno", service.Author);
        Assert.Equal("pt", service.Language);
        Assert.Equal(cover, service.CoverImage);
        Assert.True(service.Chapters.Count >= 2, $"Capítulos: {service.Chapters.Count}");
        Assert.Equal("Chapter One", service.Chapters[0].Title);
        Assert.Equal("Chapter Two", service.Chapters[1].Title);
        Assert.Contains(service.AllParagraphs,
            paragraph => paragraph.Contains("First paragraph with a note", StringComparison.Ordinal));
        Assert.Contains(service.AllParagraphs,
            paragraph => paragraph.Contains("Second paragraph with a", StringComparison.Ordinal));
        Assert.DoesNotContain(service.AllParagraphs,
            paragraph => paragraph.Contains("Note text for the first reference", StringComparison.Ordinal));

        var links = service.AllParagraphDetails.SelectMany(paragraph => paragraph.Links).ToList();
        Assert.Contains(links, link => link.IsExternal && link.Href == "https://example.com");
        var note = Assert.Single(links, link => link.IsNote);
        Assert.True(note.IsNoteref);
        Assert.Contains("Note text for the first reference", note.NoteText);
        var chapterLink = Assert.Single(links, link => !link.IsNote && !link.IsExternal &&
                                                      link.Text.Contains("link to chapter two", StringComparison.Ordinal));
        Assert.True(chapterLink.TargetGlobalIndex >= 0, "O link interno deveria apontar para um parágrafo.");
        Assert.Equal(service.Chapters[1].GlobalStart, chapterLink.TargetGlobalIndex);
    }

    [Fact]
    public void Mobi6DrmIsRejectedWithItsOwnMessageKey()
    {
        var path = Save("drm.mobi", TestMobiBuilder.BuildMobi6(
            Encoding.UTF8.GetBytes("<html><body><h1>DRM</h1><p>Texto.</p></body></html>"),
            Array.Empty<byte[]>(),
            new TestMobiBuilder.MobiOptions(Encryption: 2)));

        var exception = Assert.Throws<BookOpenException>(() => MobiBookLoader.Load(path));
        Assert.Equal("open_drm_error", exception.MessageKey);
        Assert.Contains("DRM", exception.Message, StringComparison.OrdinalIgnoreCase);

        var service = new EpubService();
        Assert.False(service.LoadBook(path));
        Assert.Equal("open_drm_error", service.LastErrorKey);
        Assert.Contains("DRM", service.LastError, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(service.AllParagraphs);

        var session = new BookSession();
        Assert.False(session.TryOpen(path, out var error));
        Assert.Equal(service.LastError, error);
        Assert.Equal("open_drm_error", session.LastErrorKey);
        Assert.False(session.Current.HasContent());
    }

    [Fact]
    public async Task AsyncSessionKeepsDrmMessageKeyAfterFailedOpen()
    {
        var path = Save("drm-async.azw3", TestMobiBuilder.BuildKf8(
            TestMobiBuilder.SimpleKf8Skeletons(),
            Array.Empty<byte[]>(),
            new TestMobiBuilder.MobiOptions(Encryption: 2, Title: "KF8 DRM")));

        var session = new BookSession();
        var (success, error) = await session.TryOpenAsync(path);

        Assert.False(success);
        Assert.False(string.IsNullOrWhiteSpace(error));
        Assert.Equal("open_drm_error", session.LastErrorKey);
        Assert.False(session.Current.HasContent());
    }

    [Fact]
    public void UnknownCompressionIsReportedWithoutDrmKey()
    {
        var path = Save("unknown.mobi", TestMobiBuilder.BuildMobi6(
            Encoding.UTF8.GetBytes("<html><body><h1>X</h1><p>Texto.</p></body></html>"),
            Array.Empty<byte[]>(),
            new TestMobiBuilder.MobiOptions(Compression: 99)));

        var service = new EpubService();
        Assert.False(service.LoadBook(path));
        Assert.Equal(string.Empty, service.LastErrorKey);
        Assert.Contains("compressão", service.LastError, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Mobi6PlainTextFallbackBecomesParagraphs()
    {
        var text = Encoding.UTF8.GetBytes("Primeiro parágrafo.\n\nSegundo parágrafo.");
        var record0 = new byte[16];
        BinaryPrimitives.WriteUInt16BigEndian(record0, 2);
        BinaryPrimitives.WriteUInt32BigEndian(record0.AsSpan(4), (uint)text.Length);
        BinaryPrimitives.WriteUInt16BigEndian(record0.AsSpan(8), 1);
        BinaryPrimitives.WriteUInt16BigEndian(record0.AsSpan(10), 4096);
        // Current position no cabeçalho PalmDOC não é DRM.
        BinaryPrimitives.WriteUInt32BigEndian(record0.AsSpan(12), 1);
        var path = Save("legacy.prc", TestMobiBuilder.PalmDb(
            "Old_Book", "TEXtREAd", new List<byte[]> { record0, TestMobiBuilder.PalmDocCompress(text) }));

        var service = new EpubService();
        Assert.True(service.LoadBook(path), service.LastError);
        Assert.Equal("Old Book", service.Title);
        Assert.Equal(new[] { "Primeiro parágrafo.", "Segundo parágrafo." }, service.AllParagraphs);
    }

    // ============================================================
    // AZW3 / KF8
    // ============================================================

    [Fact]
    public void Azw3AssemblesSkeletonsFragmentsLinksNotesImagesAndCover()
    {
        var cover = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 4, 3, 2, 1 };
        var skeletons = TestMobiBuilder.ExampleKf8Skeletons();
        var path = Save("book.azw3", TestMobiBuilder.BuildKf8(
            skeletons,
            new[] { cover },
            new TestMobiBuilder.MobiOptions(
                Compression: 1,
                Cover: 0,
                Title: "Livro KF8",
                Author: "Autora KF8",
                Language: "en")));

        var book = MobiBookLoader.Load(path);
        Assert.Equal("Livro KF8", book.Title);
        Assert.Equal("Autora KF8", book.Author);
        Assert.Equal("en", book.Language);
        Assert.Equal(cover, book.CoverImage);
        var raw = string.Join(" ", book.Parts.Select(part => part.Content));
        Assert.Contains("image00001.jpg", raw);
        Assert.Contains("flow0001.css", raw);
        Assert.DoesNotContain("kindle:pos", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("kindle:embed", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("kindle:flow", raw, StringComparison.OrdinalIgnoreCase);

        var service = new EpubService();
        Assert.True(service.LoadBook(path), service.LastError);
        Assert.Equal("Livro KF8", service.Title);
        Assert.Equal("Autora KF8", service.Author);
        Assert.Equal(cover, service.CoverImage);
        Assert.Contains(service.Chapters,
            chapter => chapter.Title == "Chapter One");
        Assert.Contains(service.AllParagraphs,
            paragraph => paragraph.Contains("Hello", StringComparison.Ordinal) &&
                         paragraph.Contains("world", StringComparison.Ordinal));
        Assert.Contains(service.AllParagraphs,
            paragraph => paragraph.Contains("Target paragraph.", StringComparison.Ordinal));
        Assert.DoesNotContain(service.AllParagraphs,
            paragraph => paragraph.Contains("Note text from KF8.", StringComparison.Ordinal));

        var links = service.AllParagraphDetails.SelectMany(paragraph => paragraph.Links).ToList();
        var note = Assert.Single(links, link => link.IsNote);
        Assert.True(note.IsNoteref);
        Assert.Contains("Note text from KF8.", note.NoteText);
        var targetLink = Assert.Single(links, link => !link.IsNote && !link.IsExternal &&
                                                     link.Text.Contains("jump", StringComparison.Ordinal));
        Assert.True(targetLink.TargetGlobalIndex >= 0, "O link kindle:pos deveria resolver para o alvo.");
        Assert.Contains("target", targetLink.TargetAnchor, StringComparison.OrdinalIgnoreCase);
        var anchors = service.AllParagraphDetails.SelectMany(paragraph => paragraph.Anchors).ToList();
        Assert.Contains(anchors, anchor => anchor.Contains("target", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Azw3WithPalmDocCompressionLoads()
    {
        var path = Save("compressed.azw3", TestMobiBuilder.BuildKf8(
            TestMobiBuilder.SimpleKf8Skeletons(),
            Array.Empty<byte[]>(),
            new TestMobiBuilder.MobiOptions(Compression: 2, Title: "Compressed KF8")));

        var service = new EpubService();
        Assert.True(service.LoadBook(path), service.LastError);
        Assert.Equal("Compressed KF8", service.Title);
        Assert.Contains(service.AllParagraphs, paragraph => paragraph.Contains("Simple KF8 text.", StringComparison.Ordinal));
        Assert.Null(service.CoverImage);
    }

    [Fact]
    public void JointMobiAndKf8PrefersMainMetadataAndImageSection()
    {
        var cover = new byte[] { 0xFF, 0xD8, 0xFF, 0xE2, 7, 7, 7 };
        var skeletons = TestMobiBuilder.SimpleKf8Skeletons(
            """<h1>Joint Chapter</h1><p>Joint KF8 text.<img src="kindle:embed:0001?mime=image/jpeg" /></p>""");
        var path = Save("joint.mobi", TestMobiBuilder.BuildJoint(
            new TestMobiBuilder.MobiOptions(
                Compression: 2,
                Cover: 0,
                Title: "Joint Title",
                Author: "Joint Author",
                Language: "pt"),
            skeletons,
            new[] { cover },
            new TestMobiBuilder.MobiOptions(Title: "KF8 side title", Author: "KF8 side author", Language: "en")));

        var service = new EpubService();
        Assert.True(service.LoadBook(path), service.LastError);
        Assert.Equal("Joint Title", service.Title);
        Assert.Equal("Joint Author", service.Author);
        Assert.Equal("pt", service.Language);
        Assert.Equal(cover, service.CoverImage);
        Assert.Contains(service.AllParagraphs, paragraph => paragraph.Contains("Joint KF8 text.", StringComparison.Ordinal));
        var book = MobiBookLoader.Load(path);
        Assert.Contains("image00001.jpg", string.Join(" ", book.Parts.Select(part => part.Content)));
    }

    // ============================================================
    // KFX / Topaz e arquivos inválidos
    // ============================================================

    [Theory]
    [InlineData("book.kfx", "CONT0123456789", "KFX")]
    [InlineData("book.tpz", "TPZ0123456789", "Topaz")]
    public void UnsupportedKindleFormatsAreRejectedWithSpecificMessages(string name, string content, string expected)
    {
        var path = Save(name, Encoding.ASCII.GetBytes(content));

        var exception = Assert.Throws<InvalidDataException>(() => MobiBookLoader.Load(path));
        Assert.IsNotType<BookOpenException>(exception);
        Assert.Contains(expected, exception.Message, StringComparison.OrdinalIgnoreCase);

        var service = new EpubService();
        Assert.False(service.LoadBook(path));
        Assert.Equal(string.Empty, service.LastErrorKey);
        Assert.Contains(expected, service.LastError, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void InvalidMobiFileIsRejected()
    {
        var path = Save("broken.mobi", Encoding.ASCII.GetBytes("not a Palm database"));

        var exception = Assert.Throws<InvalidDataException>(() => MobiBookLoader.Load(path));
        Assert.IsNotType<BookOpenException>(exception);

        var service = new EpubService();
        Assert.False(service.LoadBook(path));
        Assert.Equal(string.Empty, service.LastErrorKey);
        Assert.NotEmpty(service.LastError);
    }

    [Fact]
    public void EmptyMobiFileIsRejected()
    {
        var path = Save("empty.azw3", Array.Empty<byte>());

        Assert.False(new EpubService().LoadBook(path));
        Assert.Equal(string.Empty, new EpubService().LastErrorKey);
    }
}

/// <summary>
/// Gera arquivos MOBI/AZW3 sintéticos para os testes, seguindo a descrição
/// pública do formato PalmDB/MOBI. Adaptado dos construtores de teste do
/// projeto Filee (MIT, https://github.com/KnifeLemon/Filee).
/// </summary>
internal static class TestMobiBuilder
{
    public sealed record MobiOptions(
        int Compression = 2,
        int Encryption = 0,
        int? Cover = null,
        string Title = "Mobi Title",
        string Author = "Mobi Author",
        string Language = "en");

    public sealed class Kf8Fragment
    {
        public int InsertAt { get; init; }
        public string Html { get; init; } = "";
    }

    public sealed class Kf8Skeleton
    {
        public string Html { get; init; } = "";
        public List<Kf8Fragment> Fragments { get; init; } = new();
    }

    private const int RecordSize = 4096;

    public static byte[] BuildMobi6(
        byte[] text,
        IReadOnlyList<byte[]> pictures,
        MobiOptions options)
    {
        var records = BuildMobi6Records(text, pictures, options, includeEof: true);
        return PalmDb(options.Title, "BOOKMOBI", records);
    }

    private static List<byte[]> BuildMobi6Records(
        byte[] text,
        IReadOnlyList<byte[]> pictures,
        MobiOptions options,
        bool includeEof,
        int? kf8Boundary = null)
    {
        var records = new List<byte[]> { Array.Empty<byte>() };
        for (var offset = 0; offset < text.Length; offset += RecordSize)
        {
            var chunk = text.AsSpan(offset, Math.Min(RecordSize, text.Length - offset)).ToArray();
            var data = options.Compression switch
            {
                2 => PalmDocCompress(chunk),
                1 or 17480 => chunk,
                _ => chunk,
            };
            // Com extra flags 0b11: entrada multibyte + uma entrada de índice.
            records.Add(options.Compression == 17480
                ? data
                : [.. data, 0x00, 0x00, 0x82]);
            if (options.Compression == 17480)
                records[^1] = [.. data, 0x00, 0x00, 0x82];
        }

        var textRecords = records.Count - 1;
        var firstImage = pictures.Count > 0 ? records.Count : -1;
        records.AddRange(pictures);

        var huffRecord = -1;
        if (options.Compression == 17480)
        {
            huffRecord = records.Count;
            records.Add(IdentityHuff());
            records.Add(IdentityCdic());
        }

        if (includeEof)
            records.Add([0xE9, 0x8E, 0x0D, 0x0A]);

        records[0] = BuildRecord0(
            text.Length,
            textRecords,
            firstImage,
            huffRecord,
            options,
            extraFlags: 0b11,
            version: 6,
            kf8Boundary: kf8Boundary);
        return records;
    }

    public static byte[] BuildKf8(
        IReadOnlyList<Kf8Skeleton> skeletons,
        IReadOnlyList<byte[]> pictures,
        MobiOptions options)
    {
        var records = BuildKf8Records(skeletons, pictures, options);
        return PalmDb(options.Title, "BOOKMOBI", records);
    }

    private static List<byte[]> BuildKf8Records(
        IReadOnlyList<Kf8Skeleton> skeletons,
        IReadOnlyList<byte[]> pictures,
        MobiOptions options,
        int? nameOverride = null)
    {
        var (markup, css, svg, skelEntries, fragEntries) = BuildKf8Flows(skeletons);
        var text = new List<byte>();
        text.AddRange(markup);
        text.AddRange(css);
        text.AddRange(svg);
        var textBytes = text.ToArray();

        var records = new List<byte[]> { Array.Empty<byte>() };
        // A compressão PalmDOC/HUFF não é usada no teste KF8 básico; o
        // construtor aplica PalmDOC quando pedido (sem entradas extras).
        for (var offset = 0; offset < textBytes.Length; offset += RecordSize)
        {
            var chunk = textBytes.AsSpan(offset, Math.Min(RecordSize, textBytes.Length - offset)).ToArray();
            records.Add(options.Compression == 2 ? PalmDocCompress(chunk) : chunk);
        }
        var textRecords = records.Count - 1;

        var fdstIndex = records.Count;
        records.Add(BuildFdst(markup.Length, css.Length, svg.Length));

        var fragBlock = BuildIndexBlock(
            new[] { (6, 2, 0x01, false) },
            fragEntries.Select(entry => (
                entry.Key,
                new byte[] { 0x01 },
                Concat(Varint(0), Varint(entry.Length)))));
        var fragIndex = records.Count;
        records.AddRange(fragBlock);

        var skelBlock = BuildIndexBlock(
            new[] { (1, 1, 0x01, false), (6, 2, 0x02, false) },
            skelEntries.Select(entry => (
                entry.Key,
                new byte[] { 0x03 },
                Concat(Varint(entry.FragmentCount), Varint(entry.Start), Varint(entry.Length)))));
        var skelIndex = records.Count;
        records.AddRange(skelBlock);

        var firstImage = pictures.Count > 0 ? records.Count : -1;
        records.AddRange(pictures);
        records.Add([0xE9, 0x8E, 0x0D, 0x0A]);

        records[0] = BuildRecord0(
            textBytes.Length,
            textRecords,
            firstImage,
            huffRecord: -1,
            options,
            extraFlags: 0,
            version: 8,
            kf8Boundary: null,
            fdst: fdstIndex,
            fragment: fragIndex,
            skeleton: skelIndex);
        return records;
    }

    public static byte[] BuildJoint(
        MobiOptions mainOptions,
        IReadOnlyList<Kf8Skeleton> skeletons,
        IReadOnlyList<byte[]> pictures,
        MobiOptions kf8Options)
    {
        // Prefixo MOBI 6 sem EOF: record 0, registros de texto e imagens.
        var mainText = Encoding.UTF8.GetBytes("<html><body><h1>MOBI side</h1><p>Legacy text.</p></body></html>");
        var prefix = BuildMobi6Records(mainText, pictures, mainOptions, includeEof: false);
        // O índice do registro KF8 0 é o próximo registro após o BOUNDARY.
        var kf8Start = prefix.Count + 1;
        prefix[0] = BuildRecord0(
            mainText.Length,
            prefix.Count - 1 - pictures.Count,
            pictures.Count > 0 ? prefix.Count - pictures.Count : -1,
            -1,
            mainOptions,
            extraFlags: 0b11,
            version: 6,
            kf8Boundary: kf8Start);
        prefix.Add(Encoding.ASCII.GetBytes("BOUNDARY"));

        var kf8Records = BuildKf8Records(skeletons, pictures, kf8Options);
        // O header KF8 combinado referencia firstImage a partir do início do
        // arquivo; o loader usa o header principal, então basta manter o
        // FirstImage principal. Ajusta apenas o FirstImage do KF8 para o
        // mesmo valor absoluto, por semântica do formato.
        var firstImageAbsolute = prefix.Count - 1 - pictures.Count;
        PatchFirstImage(kf8Records[0], firstImageAbsolute);

        var all = new List<byte[]>(prefix.Count + kf8Records.Count);
        all.AddRange(prefix);
        all.AddRange(kf8Records);
        return PalmDb(mainOptions.Title, "BOOKMOBI", all);
    }

    private static void PatchFirstImage(byte[] record0, int firstImage)
    {
        BinaryPrimitives.WriteUInt32BigEndian(record0.AsSpan(0x6C), (uint)firstImage);
    }

    public static List<Kf8Skeleton> SimpleKf8Skeletons(string html = null!)
    {
        html ??= "<h1>Simple</h1><p>Simple KF8 text.</p>";
        return new List<Kf8Skeleton>
        {
            new() { Html = html }
        };
    }

    public static List<Kf8Skeleton> ExampleKf8Skeletons()
    {
        // O fragmento 0 fica no primeiro esqueleto e o fragmento 1 no
        // segundo; kindle:pos usa o índice do fragmento e um deslocamento.
        const string first =
            "<h1>Chapter One</h1>" +
            "<p>Hello <sup><a href=\"kindle:pos:fid:0001:off:0000000000\">1</a></sup> world.</p>" +
            "<p><img src=\"kindle:embed:0001?mime=image/jpeg\" alt=\"fig\" /></p>" +
            "<p><a href=\"kindle:flow:0001?mime=text/css\">style</a> and " +
            "<a href=\"kindle:pos:fid:0000:off:0000000000\">jump</a>.</p>";
        const string secondHeading = "<h2>Notas</h2>";
        const string second = secondHeading + "<p>Fim.</p>";
        return new List<Kf8Skeleton>
        {
            new()
            {
                Html = first,
                Fragments = new List<Kf8Fragment>
                {
                    new()
                    {
                        InsertAt = Encoding.UTF8.GetByteCount(first),
                        Html = "<p id=\"target\">Target paragraph.</p>"
                    }
                }
            },
            new()
            {
                Html = second,
                Fragments = new List<Kf8Fragment>
                {
                    new()
                    {
                        InsertAt = Encoding.UTF8.GetByteCount(secondHeading),
                        Html = "<aside class=\"footnote\" id=\"fn1\"><p>Note text from KF8.</p></aside>"
                    }
                }
            }
        };
    }

    private sealed record SkeletonEntry(string Key, int Start, int Length, int FragmentCount);
    private sealed record FragmentEntry(string Key, int Length);

    private static (byte[] Markup, byte[] Css, byte[] Svg,
        List<SkeletonEntry> Skeletons, List<FragmentEntry> Fragments)
        BuildKf8Flows(IReadOnlyList<Kf8Skeleton> skeletons)
    {
        var markup = new List<byte>();
        var skeletonEntries = new List<SkeletonEntry>();
        var fragmentEntries = new List<FragmentEntry>();
        var skeletonNumber = 0;
        foreach (var skeleton in skeletons)
        {
            var start = markup.Count;
            var skeletonBytes = Encoding.UTF8.GetBytes(skeleton.Html);
            markup.AddRange(skeletonBytes);
            skeletonEntries.Add(new SkeletonEntry(
                "SKEL" + skeletonNumber.ToString("0000000000", CultureInfo.InvariantCulture),
                start,
                skeletonBytes.Length,
                skeleton.Fragments.Count));
            foreach (var fragment in skeleton.Fragments)
            {
                var fragmentBytes = Encoding.UTF8.GetBytes(fragment.Html);
                var fragmentKey = start + Math.Clamp(fragment.InsertAt, 0, skeletonBytes.Length);
                fragmentEntries.Add(new FragmentEntry(
                    fragmentKey.ToString(CultureInfo.InvariantCulture), fragmentBytes.Length));
                markup.AddRange(fragmentBytes);
            }
            skeletonNumber++;
        }

        var css = Encoding.UTF8.GetBytes("body { margin: 0; }");
        var svg = Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\"></svg>");
        return ([.. markup], css, svg, skeletonEntries, fragmentEntries);
    }

    private static byte[] BuildFdst(int markupLength, int cssLength, int svgLength)
    {
        var fdst = new byte[12 + 3 * 8];
        Encoding.ASCII.GetBytes("FDST").CopyTo(fdst, 0);
        BinaryPrimitives.WriteUInt32BigEndian(fdst.AsSpan(4), 12);
        BinaryPrimitives.WriteUInt32BigEndian(fdst.AsSpan(8), 3);
        var offset = 0;
        var flows = new[] { markupLength, cssLength, svgLength };
        for (var i = 0; i < flows.Length; i++)
        {
            var end = offset + flows[i];
            BinaryPrimitives.WriteUInt32BigEndian(fdst.AsSpan(12 + i * 8), (uint)offset);
            BinaryPrimitives.WriteUInt32BigEndian(fdst.AsSpan(12 + i * 8 + 4), (uint)end);
            offset = end;
        }
        return fdst;
    }

    private static List<byte[]> BuildIndexBlock(
        IReadOnlyList<(int Tag, int PerEntry, int Mask, bool End)> tags,
        IEnumerable<(string Key, byte[] Control, byte[] Values)> entries)
    {
        const int HeaderLength = 0x80;
        var tagxLength = 12 + tags.Count * 4;
        var primary = new byte[HeaderLength + tagxLength];
        Encoding.ASCII.GetBytes("INDX").CopyTo(primary, 0);
        BinaryPrimitives.WriteUInt32BigEndian(primary.AsSpan(4), HeaderLength);
        BinaryPrimitives.WriteUInt32BigEndian(primary.AsSpan(24), 1); // um subregistro
        BinaryPrimitives.WriteUInt32BigEndian(primary.AsSpan(52), 0); // sem CNCX
        var tagx = HeaderLength;
        Encoding.ASCII.GetBytes("TAGX").CopyTo(primary, tagx);
        BinaryPrimitives.WriteUInt32BigEndian(primary.AsSpan(tagx + 4), (uint)tagxLength);
        BinaryPrimitives.WriteUInt32BigEndian(primary.AsSpan(tagx + 8), 1);
        var tagOffset = tagx + 12;
        var controlBytes = 0;
        foreach (var tag in tags)
        {
            controlBytes = Math.Max(controlBytes, tag.Mask == 0 ? 0 : 1);
            primary[tagOffset] = (byte)tag.Tag;
            primary[tagOffset + 1] = (byte)tag.PerEntry;
            primary[tagOffset + 2] = (byte)tag.Mask;
            primary[tagOffset + 3] = tag.End ? (byte)1 : (byte)0;
            tagOffset += 4;
        }
        // Conta os bytes de controle a partir da máscara (tags deste teste
        // usam apenas o primeiro byte de controle).
        foreach (var tag in tags)
        {
            if (tag.Mask > 0xFF)
                controlBytes = Math.Max(controlBytes, 4);
        }

        var sub = new List<byte>(new byte[0x40]);
        var offsets = new List<int>();
        foreach (var (key, control, values) in entries)
        {
            offsets.Add(sub.Count);
            var keyBytes = Encoding.ASCII.GetBytes(key);
            sub.Add((byte)keyBytes.Length);
            sub.AddRange(keyBytes);
            sub.AddRange(control);
            sub.AddRange(values);
        }
        var idxt = sub.Count;
        var header = sub.ToArray();
        Encoding.ASCII.GetBytes("INDX").CopyTo(header, 0);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(20), (uint)idxt);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(24), (uint)offsets.Count);
        var result = new List<byte>(header);
        var idxtBytes = Encoding.ASCII.GetBytes("IDXT");
        result.AddRange(idxtBytes);
        foreach (var entryOffset in offsets)
        {
            var buffer = new byte[2];
            BinaryPrimitives.WriteUInt16BigEndian(buffer, (ushort)entryOffset);
            result.AddRange(buffer);
        }
        return new List<byte[]> { primary, result.ToArray() };
    }

    private static byte[] BuildRecord0(
        int textLength,
        int textRecords,
        int firstImage,
        int huffRecord,
        MobiOptions options,
        int extraFlags,
        int version,
        int? kf8Boundary,
        int fdst = -1,
        int fragment = -1,
        int skeleton = -1)
    {
        var exth = new List<(int Type, byte[] Data)>
        {
            (100, Encoding.UTF8.GetBytes(options.Author)),
            (503, Encoding.UTF8.GetBytes(options.Title)),
            (524, Encoding.UTF8.GetBytes(options.Language)),
        };
        if (options.Cover is { } cover)
            exth.Add((201, BigEndian(cover)));
        if (kf8Boundary is { } boundary)
            exth.Add((121, BigEndian(boundary)));

        var exthLength = 12 + exth.Sum(entry => 8 + entry.Data.Length);
        var padding = (4 - exthLength % 4) % 4;
        var exthBytes = new List<byte>();
        exthBytes.AddRange(Encoding.ASCII.GetBytes("EXTH"));
        exthBytes.AddRange(BigEndian(exthLength + padding));
        exthBytes.AddRange(BigEndian(exth.Count));
        foreach (var (type, data) in exth)
        {
            exthBytes.AddRange(BigEndian(type));
            exthBytes.AddRange(BigEndian(8 + data.Length));
            exthBytes.AddRange(data);
        }
        exthBytes.AddRange(new byte[padding]);

        var mobiLength = version >= 8 ? 0x108 : 0xE8;
        var header = new byte[16 + mobiLength];
        var span = header.AsSpan();
        BinaryPrimitives.WriteUInt16BigEndian(span[0..], (ushort)options.Compression);
        BinaryPrimitives.WriteUInt32BigEndian(span[4..], (uint)textLength);
        BinaryPrimitives.WriteUInt16BigEndian(span[8..], (ushort)textRecords);
        BinaryPrimitives.WriteUInt16BigEndian(span[10..], (ushort)RecordSize);
        BinaryPrimitives.WriteUInt16BigEndian(span[12..], (ushort)options.Encryption);
        Encoding.ASCII.GetBytes("MOBI").CopyTo(span[16..]);
        BinaryPrimitives.WriteUInt32BigEndian(span[0x14..], (uint)mobiLength);
        BinaryPrimitives.WriteUInt32BigEndian(span[0x18..], 2);
        BinaryPrimitives.WriteUInt32BigEndian(span[0x1C..], 65001);
        BinaryPrimitives.WriteUInt32BigEndian(span[0x20..], 0x1234);
        BinaryPrimitives.WriteUInt32BigEndian(span[0x24..], (uint)version);
        for (var offset = 0x28; offset <= 0x4C; offset += 4)
            BinaryPrimitives.WriteUInt32BigEndian(span[offset..], uint.MaxValue);
        BinaryPrimitives.WriteUInt32BigEndian(span[0x6C..], firstImage < 0 ? uint.MaxValue : (uint)firstImage);
        BinaryPrimitives.WriteUInt32BigEndian(span[0x70..], huffRecord < 0 ? 0u : (uint)huffRecord);
        BinaryPrimitives.WriteUInt32BigEndian(span[0x74..], huffRecord < 0 ? 0u : 2u);
        BinaryPrimitives.WriteUInt32BigEndian(span[0x80..], 0x40);
        BinaryPrimitives.WriteUInt32BigEndian(span[0x84..], uint.MaxValue);
        BinaryPrimitives.WriteUInt32BigEndian(span[0xA4..], uint.MaxValue);
        BinaryPrimitives.WriteUInt32BigEndian(span[0xA8..], uint.MaxValue);
        if (version >= 8)
        {
            BinaryPrimitives.WriteUInt32BigEndian(span[0xC0..], fdst < 0 ? uint.MaxValue : (uint)fdst);
            BinaryPrimitives.WriteUInt32BigEndian(span[0xF8..], fragment < 0 ? uint.MaxValue : (uint)fragment);
            BinaryPrimitives.WriteUInt32BigEndian(span[0xFC..], skeleton < 0 ? uint.MaxValue : (uint)skeleton);
        }
        BinaryPrimitives.WriteUInt16BigEndian(span[0xF2..], (ushort)extraFlags);

        var nameOffset = header.Length + exthBytes.Count;
        var name = Encoding.UTF8.GetBytes(options.Title);
        BinaryPrimitives.WriteUInt32BigEndian(span[0x54..], (uint)nameOffset);
        BinaryPrimitives.WriteUInt32BigEndian(span[0x58..], (uint)name.Length);
        BinaryPrimitives.WriteUInt32BigEndian(span[0x5C..], 0x09);

        return [.. header, .. exthBytes, .. name, 0, 0, 0, 0];
    }

    public static byte[] PalmDb(string name, string typeCreator, List<byte[]> records)
    {
        var header = new byte[78 + records.Count * 8 + 2];
        var nameBytes = Encoding.ASCII.GetBytes(name.Replace(' ', '_'));
        nameBytes.AsSpan(0, Math.Min(31, nameBytes.Length)).CopyTo(header);
        Encoding.ASCII.GetBytes(typeCreator).CopyTo(header, 60);
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(76), (ushort)records.Count);
        var offset = header.Length;
        for (var i = 0; i < records.Count; i++)
        {
            BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(78 + i * 8), (uint)offset);
            BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(78 + i * 8 + 4), (uint)(i * 2) & 0x00FFFFFF);
            offset += records[i].Length;
        }
        using var stream = new MemoryStream();
        stream.Write(header);
        foreach (var record in records)
            stream.Write(record);
        return stream.ToArray();
    }

    public static byte[] PalmDocCompress(byte[] input)
    {
        var output = new List<byte>();
        var i = 0;
        while (i < input.Length)
        {
            var (bestLength, bestDistance) = (0, 0);
            for (var distance = 1; distance <= Math.Min(2047, i); distance++)
            {
                var length = 0;
                while (length < 10 && i + length < input.Length &&
                       input[i + length] == input[i - distance + length])
                {
                    length++;
                }
                if (length > bestLength)
                    (bestLength, bestDistance) = (length, distance);
            }
            if (bestLength >= 3)
            {
                var pair = 0x8000 | (bestDistance << 3) | (bestLength - 3);
                output.Add((byte)(pair >> 8));
                output.Add((byte)pair);
                i += bestLength;
                continue;
            }
            var current = input[i];
            if (current == ' ' && i + 1 < input.Length && input[i + 1] is >= 0x40 and <= 0x7F)
            {
                output.Add((byte)(input[i + 1] ^ 0x80));
                i += 2;
            }
            else if (current is 0 or (>= 0x09 and <= 0x7F))
            {
                output.Add(current);
                i++;
            }
            else
            {
                var run = new List<byte>();
                while (i < input.Length && run.Count < 8 &&
                       input[i] is (>= 1 and <= 8) or >= 0x80)
                {
                    run.Add(input[i++]);
                }
                output.Add((byte)run.Count);
                output.AddRange(run);
            }
        }
        return [.. output];
    }

    private static byte[] IdentityHuff()
    {
        var huff = new byte[24 + 256 * 4 + 64 * 4];
        Encoding.ASCII.GetBytes("HUFF").CopyTo(huff, 0);
        BinaryPrimitives.WriteUInt32BigEndian(huff.AsSpan(4), 24);
        BinaryPrimitives.WriteUInt32BigEndian(huff.AsSpan(8), 24);
        BinaryPrimitives.WriteUInt32BigEndian(huff.AsSpan(12), 24 + 256 * 4);
        for (var b = 0; b < 256; b++)
        {
            var value = ((uint)(2 * b) << 8) | 0x80u | 8u;
            BinaryPrimitives.WriteUInt32BigEndian(huff.AsSpan(24 + b * 4), value);
        }
        return huff;
    }

    private static byte[] IdentityCdic()
    {
        var cdic = new byte[16 + 256 * 2 + 256 * 3];
        Encoding.ASCII.GetBytes("CDIC").CopyTo(cdic, 0);
        BinaryPrimitives.WriteUInt32BigEndian(cdic.AsSpan(4), 16);
        BinaryPrimitives.WriteUInt32BigEndian(cdic.AsSpan(8), 256);
        BinaryPrimitives.WriteUInt32BigEndian(cdic.AsSpan(12), 8);
        for (var b = 0; b < 256; b++)
        {
            var offset = 256 * 2 + b * 3;
            BinaryPrimitives.WriteUInt16BigEndian(cdic.AsSpan(16 + b * 2), (ushort)offset);
            BinaryPrimitives.WriteUInt16BigEndian(cdic.AsSpan(16 + offset), 0x8001);
            cdic[16 + offset + 2] = (byte)b;
        }
        return cdic;
    }

    private static byte[] BigEndian(int value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, (uint)value);
        return bytes;
    }

    private static byte[] Varint(int value)
    {
        var groups = new List<byte>();
        var current = value;
        do
        {
            groups.Add((byte)(current & 0x7F));
            current >>= 7;
        } while (current > 0);
        groups.Reverse();
        var result = groups.ToArray();
        result[^1] |= 0x80;
        return result;
    }

    private static byte[] Concat(params byte[][] parts)
    {
        var result = new List<byte>();
        foreach (var part in parts)
            result.AddRange(part);
        return [.. result];
    }
}
