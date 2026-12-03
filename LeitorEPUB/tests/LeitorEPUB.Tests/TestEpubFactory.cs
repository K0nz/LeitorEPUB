using System;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace LeitorEPUB.Tests;

internal static class TestEpubFactory
{
    public static string CreateEpub(
        string directory,
        string title = "Livro de Teste",
        string author = "Autor Teste",
        string language = "eng",
        string chapterOneBody = "<h1>Capítulo Um</h1><p>Olá &amp; mundo.</p><p>Segundo parágrafo.</p>",
        string chapterTwoBody = "<p>Terceiro parágrafo.</p>",
        string? longParagraph = null)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "livro-" + Guid.NewGuid().ToString("N") + ".epub");

        using var stream = File.Create(path);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create);

        WriteEntry(archive, "mimetype", "application/epub+zip", CompressionLevel.NoCompression);
        WriteEntry(archive, "META-INF/container.xml", """
            <?xml version="1.0" encoding="utf-8"?>
            <container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
              <rootfiles>
                <rootfile full-path="OEBPS/content.opf" media-type="application/oebps-package+xml"/>
              </rootfiles>
            </container>
            """);

        WriteEntry(archive, "OEBPS/content.opf", $$"""
            <?xml version="1.0" encoding="utf-8"?>
            <package xmlns="http://www.idpf.org/2007/opf" unique-identifier="bookid" version="3.0">
              <metadata xmlns:dc="http://purl.org/dc/elements/1.1/">
                <dc:identifier id="bookid">test-book</dc:identifier>
                <dc:title>{{title}}</dc:title>
                <dc:creator>{{author}}</dc:creator>
                <dc:language>{{language}}</dc:language>
              </metadata>
              <manifest>
                <item id="nav" href="nav.xhtml" media-type="application/xhtml+xml" properties="nav"/>
                <item id="ch1" href="chap1.xhtml" media-type="application/xhtml+xml"/>
                <item id="ch2" href="chap2.xhtml" media-type="application/xhtml+xml"/>
              </manifest>
              <spine>
                <itemref idref="ch1"/>
                <itemref idref="ch2"/>
              </spine>
            </package>
            """);

        WriteEntry(archive, "OEBPS/nav.xhtml", """
            <?xml version="1.0" encoding="utf-8"?>
            <html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops">
              <head><title>Índice</title></head>
              <body>
                <nav epub:type="toc">
                  <ol>
                    <li><a href="chap1.xhtml">Abertura</a></li>
                    <li><a href="chap2.xhtml">Desfecho</a></li>
                  </ol>
                </nav>
              </body>
            </html>
            """);

        var chapterTwo = longParagraph == null
            ? chapterTwoBody
            : "<p>" + longParagraph + "</p>";

        WriteEntry(archive, "OEBPS/chap1.xhtml", $$"""
            <?xml version="1.0" encoding="utf-8"?>
            <html xmlns="http://www.w3.org/1999/xhtml">
              <head><title>Ignorar</title><style>p { color: red; }</style></head>
              <body>
                {{chapterOneBody}}
                <script>alert('não deve aparecer');</script>
                <p>***</p>
                <p>   </p>
              </body>
            </html>
            """);

        WriteEntry(archive, "OEBPS/chap2.xhtml", $$"""
            <?xml version="1.0" encoding="utf-8"?>
            <html xmlns="http://www.w3.org/1999/xhtml">
              <head><title>Outro título</title></head>
              <body>
                {{chapterTwo}}
              </body>
            </html>
            """);

        return path;
    }

    private static void WriteEntry(
        ZipArchive archive,
        string name,
        string content,
        CompressionLevel compression = CompressionLevel.Optimal)
    {
        var entry = archive.CreateEntry(name, compression);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(content);
    }
}
