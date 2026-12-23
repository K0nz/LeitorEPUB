using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using HtmlAgilityPack;

namespace LeitorEPUB.Services;

public sealed class HtmlBookPart
{
    public string FilePath { get; init; } = "";
    public string Title { get; init; } = "";
    public string Content { get; init; } = "";
}

public sealed class HtmlBook
{
    public string Title { get; init; } = "";
    public string Author { get; init; } = "";
    public string Language { get; init; } = "";
    public byte[]? CoverImage { get; init; }
    public List<HtmlBookPart> Parts { get; } = new();
}

/// <summary>
/// Lê um arquivo HTML como um livro. O texto é dividido em capítulos pelos
/// títulos do próprio documento, e os links internos são reescritos para que
/// notas e referências continuem funcionando depois da divisão.
/// </summary>
public static class HtmlBookLoader
{
    private const int MaxIntroCharacters = 500;

    private static readonly HashSet<string> HtmlExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".html", ".htm", ".xhtml", ".xht"
    };

    private static readonly HashSet<string> RemovedTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "script", "style", "noscript", "template", "nav", "iframe", "frame",
        "frameset", "object", "embed", "form", "button", "input", "select",
        "option", "textarea", "svg", "canvas", "audio", "video", "source",
        "track", "map", "area"
    };

    // Títulos dentro desses blocos costumam ser citações ou exemplos, não
    // divisões reais do livro.
    private static readonly HashSet<string> OpaqueTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "blockquote", "pre", "table", "thead", "tbody", "tfoot", "tr", "td",
        "th", "figure", "figcaption", "li", "dd", "dt", "aside", "details",
        "summary", "code"
    };

    private static readonly HashSet<string> AuthorMetaNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "author", "dc.creator", "dcterms.creator", "citation_author",
        "citation_authors", "og:article:author", "article:author",
        "book:author", "twitter:creator"
    };

    private static readonly HashSet<string> ContentsTitles = new(StringComparer.Ordinal)
    {
        "contents", "tableofcontents", "toc", "conteudo", "indice", "sumario",
        "inhalt", "sommaire", "содержание", "目次", "目录", "목차",
        "المحتويات", "فهرس", "विषयसूची"
    };

    private static readonly Regex CharsetRegex = new(
        @"charset\s*=\s*[""']?\s*([a-zA-Z0-9._-]+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private const string StandaloneNotesAttribute = "data-leitor-markdown-notes";

    private static bool IsStandaloneNotesContainer(HtmlNode node)
    {
        return node.NodeType == HtmlNodeType.Element &&
               node.Attributes.Contains(StandaloneNotesAttribute);
    }

    static HtmlBookLoader()
    {
        // Necessário para ler HTML antigo em Windows-1252 ou ISO-8859-1.
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static bool IsHtmlFile(string? path)
    {
        return !string.IsNullOrWhiteSpace(path) &&
               HtmlExtensions.Contains(Path.GetExtension(path));
    }

    public static HtmlBook Load(string filePath)
    {
        var text = ReadTextFile(filePath);
        return LoadFromHtml(text, filePath, "HTML");
    }

    internal static HtmlBook LoadFromHtml(
        string html,
        string sourceFile,
        string formatName = "HTML",
        string? titleOverride = null,
        string? authorOverride = null,
        string? languageOverride = null,
        byte[]? coverImage = null)
    {
        if (string.IsNullOrWhiteSpace(html))
            throw new InvalidDataException("O arquivo " + formatName + " está vazio.");

        var document = new HtmlDocument { OptionFixNestedTags = true };
        document.LoadHtml(html);

        var body = document.DocumentNode.SelectSingleNode("//body") ?? document.DocumentNode;
        RemoveUnwantedNodes(body);

        var title = string.IsNullOrWhiteSpace(titleOverride)
            ? ExtractTitle(document, body, sourceFile)
            : EpubService.CleanText(titleOverride);
        var book = new HtmlBook
        {
            Title = title,
            Author = string.IsNullOrWhiteSpace(authorOverride)
                ? ExtractAuthor(document)
                : EpubService.CleanText(authorOverride),
            Language = string.IsNullOrWhiteSpace(languageOverride)
                ? ExtractLanguage(document)
                : languageOverride.Trim(),
            CoverImage = coverImage
        };

        var fragments = Split(body);
        RemoveTableOfContents(fragments);
        MergeShortIntro(fragments);

        var built = BuildParts(fragments, title);
        if (built.Count == 0)
            throw new InvalidDataException("Nenhum texto encontrado no " + formatName + ".");

        RewriteLinks(built, sourceFile);

        foreach (var part in built)
        {
            book.Parts.Add(new HtmlBookPart
            {
                FilePath = part.FilePath,
                Title = part.Title,
                Content = part.Document.DocumentNode.OuterHtml
            });
        }

        return book;
    }

    // ============================================================
    // LEITURA E CODIFICAÇÃO
    // ============================================================

    internal static string ReadTextFile(string filePath)
    {
        var bytes = File.ReadAllBytes(filePath);
        if (bytes.Length == 0)
            return string.Empty;

        var encoding = DetectEncoding(bytes);
        var text = encoding.GetString(bytes).TrimStart('\uFEFF');

        // Arquivos sem declaração e com acentos em Windows-1252 são comuns.
        // Se o UTF-8 produziu caracteres inválidos, tenta a página de código
        // ocidental antes de desistir.
        if (text.Contains('\uFFFD'))
        {
            var fallback = GetEncoding("windows-1252");
            if (fallback != null)
            {
                var retry = fallback.GetString(bytes).TrimStart('\uFEFF');
                if (!retry.Contains('\uFFFD'))
                    text = retry;
            }
        }

        return text;
    }

    private static Encoding DetectEncoding(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return new UTF8Encoding(false);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return Encoding.Unicode;
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return Encoding.BigEndianUnicode;

        var probeLength = Math.Min(bytes.Length, 8192);
        var probe = Encoding.ASCII.GetString(bytes, 0, probeLength);
        var match = CharsetRegex.Match(probe);
        if (match.Success)
        {
            var name = match.Groups[1].Value.Trim();
            var encoding = GetEncoding(name);
            if (encoding != null)
                return encoding;
        }

        return new UTF8Encoding(false);
    }

    private static Encoding? GetEncoding(string name)
    {
        try
        {
            var normalized = name.Trim().ToLowerInvariant();
            if (normalized is "iso-8859-1" or "latin1" or "latin-1" or "cp1252")
                normalized = "windows-1252";
            if (normalized is "utf8" or "utf-8")
                return new UTF8Encoding(false);
            if (normalized is "us-ascii" or "ascii")
                return Encoding.ASCII;

            return Encoding.GetEncoding(normalized);
        }
        catch
        {
            return null;
        }
    }

    // ============================================================
    // METADADOS
    // ============================================================

    private static string ExtractTitle(HtmlDocument document, HtmlNode body, string filePath)
    {
        var title = document.DocumentNode.SelectSingleNode("//title")?.InnerText;
        if (string.IsNullOrWhiteSpace(title))
            title = FindFirstHeading(body)?.InnerText;
        if (string.IsNullOrWhiteSpace(title))
            title = Path.GetFileNameWithoutExtension(filePath);

        return EpubService.CleanText(title);
    }

    private static string ExtractAuthor(HtmlDocument document)
    {
        var authors = new List<string>();

        foreach (var meta in document.DocumentNode.Descendants("meta"))
        {
            var name = meta.GetAttributeValue("name", "");
            if (string.IsNullOrWhiteSpace(name))
                name = meta.GetAttributeValue("property", "");
            if (string.IsNullOrWhiteSpace(name) || !AuthorMetaNames.Contains(name.Trim()))
                continue;

            var content = EpubService.CleanText(meta.GetAttributeValue("content", ""));
            if (content.Length > 0 && !authors.Contains(content, StringComparer.OrdinalIgnoreCase))
                authors.Add(content);
        }

        return string.Join(", ", authors);
    }

    private static string ExtractLanguage(HtmlDocument document)
    {
        var html = document.DocumentNode.SelectSingleNode("//html");
        var language = html?.GetAttributeValue("lang", "");
        if (!string.IsNullOrWhiteSpace(language))
            return language.Trim();

        foreach (var meta in document.DocumentNode.Descendants("meta"))
        {
            var httpEquiv = meta.GetAttributeValue("http-equiv", "");
            var name = meta.GetAttributeValue("name", "");
            if (!string.Equals(httpEquiv, "content-language", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(name, "language", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var content = EpubService.CleanText(meta.GetAttributeValue("content", ""));
            if (content.Length > 0)
                return content;
        }

        return string.Empty;
    }

    // ============================================================
    // DIVISÃO EM CAPÍTULOS
    // ============================================================

    private sealed class Fragment
    {
        public List<HtmlNode> Nodes { get; } = new();
        public bool StartsWithHeading { get; set; }
        public string Title { get; set; } = "";
        public int TextLength { get; set; }
    }

    private sealed class BuiltPart
    {
        public string FilePath { get; init; } = "";
        public string Title { get; init; } = "";
        public HtmlDocument Document { get; init; } = null!;
        public HtmlNode Body { get; init; } = null!;
    }

    private static List<Fragment> Split(HtmlNode body)
    {
        var level = ChooseSplitLevel(body);
        if (level == 0)
        {
            var single = new Fragment { TextLength = CountText(body) };
            foreach (var child in body.ChildNodes)
            {
                if (child.NodeType is HtmlNodeType.Element or HtmlNodeType.Text)
                    single.Nodes.Add(child.CloneNode(true));
            }

            return new List<Fragment> { single };
        }

        return SplitContainer(body, level);
    }

    private static int ChooseSplitLevel(HtmlNode body)
    {
        var counts = new int[7];
        CountHeadings(body, counts);

        var maximum = 0;
        for (var level = 1; level <= 6; level++)
            maximum = Math.Max(maximum, counts[level]);

        if (maximum < 2)
            return 0;

        // Prefere o nível mais alto que ainda represente boa parte dos
        // títulos. Evita dividir um livro em subseções quando os capítulos
        // têm um nível próprio.
        for (var level = 1; level <= 6; level++)
        {
            if (counts[level] >= 2 && counts[level] >= maximum * 0.5)
                return level;
        }

        return 0;
    }

    private static void CountHeadings(HtmlNode node, int[] counts)
    {
        foreach (var child in node.ChildNodes)
        {
            if (child.NodeType != HtmlNodeType.Element)
                continue;

            if (IsStandaloneNotesContainer(child))
                continue;

            var level = HeadingLevel(child);
            if (level > 0)
            {
                counts[level]++;
                continue;
            }

            if (OpaqueTags.Contains(child.Name))
                continue;

            CountHeadings(child, counts);
        }
    }

    private static List<Fragment> SplitContainer(HtmlNode container, int level)
    {
        var fragments = new List<Fragment>();
        var current = new Fragment();

        foreach (var child in container.ChildNodes.ToList())
        {
            if (child.NodeType is not (HtmlNodeType.Element or HtmlNodeType.Text))
                continue;

            if (child.NodeType == HtmlNodeType.Element &&
                IsStandaloneNotesContainer(child))
            {
                if (current.Nodes.Count > 0)
                    fragments.Add(current);

                var notes = new Fragment
                {
                    StartsWithHeading = true,
                    Title = "Notas",
                    TextLength = CountText(child)
                };
                notes.Nodes.Add(child.CloneNode(true));
                fragments.Add(notes);
                current = new Fragment();
                continue;
            }

            if (child.NodeType == HtmlNodeType.Element && HeadingLevel(child) == level)
            {
                if (current.Nodes.Count > 0)
                    fragments.Add(current);

                current = new Fragment
                {
                    StartsWithHeading = true,
                    Title = EpubService.CleanText(child.InnerText)
                };
                current.Nodes.Add(child.CloneNode(true));
                current.TextLength += CountText(child);
                continue;
            }

            if (child.NodeType == HtmlNodeType.Element &&
                !OpaqueTags.Contains(child.Name) &&
                ContainsHeading(child, level))
            {
                var nested = SplitContainer(child, level);
                for (var i = 0; i < nested.Count; i++)
                {
                    var sub = nested[i];
                    var wrapper = child.CloneNode(false);
                    if (i > 0)
                    {
                        wrapper.Attributes.Remove("id");
                        wrapper.Attributes.Remove("name");
                    }

                    foreach (var node in sub.Nodes)
                        wrapper.AppendChild(node);

                    if (sub.TextLength == 0 && !sub.StartsWithHeading)
                        continue;

                    if (i == 0 && !sub.StartsWithHeading)
                    {
                        current.Nodes.Add(wrapper);
                        current.TextLength += sub.TextLength;
                        continue;
                    }

                    if (current.Nodes.Count > 0)
                        fragments.Add(current);

                    current = new Fragment
                    {
                        StartsWithHeading = sub.StartsWithHeading,
                        Title = sub.Title,
                        TextLength = sub.TextLength
                    };
                    current.Nodes.Add(wrapper);
                }

                continue;
            }

            current.Nodes.Add(child.CloneNode(true));
            current.TextLength += CountText(child);
        }

        if (current.Nodes.Count > 0)
            fragments.Add(current);

        return fragments;
    }

    private static bool ContainsHeading(HtmlNode node, int level)
    {
        foreach (var child in node.ChildNodes)
        {
            if (child.NodeType != HtmlNodeType.Element)
                continue;

            if (IsStandaloneNotesContainer(child))
                continue;

            if (HeadingLevel(child) == level)
                return true;

            if (OpaqueTags.Contains(child.Name))
                continue;

            if (ContainsHeading(child, level))
                return true;
        }

        return false;
    }

    private static int HeadingLevel(HtmlNode node)
    {
        if (node.NodeType != HtmlNodeType.Element || node.Name.Length != 2)
            return 0;

        if (node.Name[0] is not ('h' or 'H'))
            return 0;

        return node.Name[1] is >= '1' and <= '6' ? node.Name[1] - '0' : 0;
    }

    private static void MergeShortIntro(List<Fragment> fragments)
    {
        if (fragments.Count < 2)
            return;

        var first = fragments[0];
        if (first.StartsWithHeading || first.TextLength >= MaxIntroCharacters)
            return;

        var second = fragments[1];
        second.Nodes.InsertRange(0, first.Nodes);
        second.TextLength += first.TextLength;
        fragments.RemoveAt(0);
    }

    private static void RemoveTableOfContents(List<Fragment> fragments)
    {
        var contents = fragments.Where(LooksLikeTableOfContents).ToList();
        if (contents.Count == 0 || contents.Count >= fragments.Count)
            return;

        fragments.RemoveAll(fragment => contents.Contains(fragment));
    }

    private static bool LooksLikeTableOfContents(Fragment fragment)
    {
        var title = FindHeadingText(fragment.Nodes);
        if (string.IsNullOrWhiteSpace(title))
            return false;

        var normalized = NormalizeTitle(title);
        if (!ContentsTitles.Contains(normalized))
            return false;

        if (fragment.TextLength < 20)
            return false;

        var linkText = CountLinkText(fragment.Nodes);
        return linkText >= fragment.TextLength * 0.5;
    }

    private static string NormalizeTitle(string value)
    {
        // Remove acentos para reconhecer "Sumário", "Índice" e "Conteúdo"
        // independentemente da grafia.
        var decomposed = value.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var ch in decomposed)
        {
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(ch) ==
                System.Globalization.UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (char.IsLetterOrDigit(ch))
                builder.Append(char.ToLowerInvariant(ch));
        }

        return builder.ToString();
    }

    // ============================================================
    // MONTAGEM DAS PARTES
    // ============================================================

    private static List<BuiltPart> BuildParts(List<Fragment> fragments, string bookTitle)
    {
        var parts = new List<BuiltPart>();
        var index = 0;

        foreach (var fragment in fragments)
        {
            if (fragment.TextLength == 0)
                continue;

            index++;
            var title = fragment.Title;
            if (string.IsNullOrWhiteSpace(title))
                title = FindHeadingText(fragment.Nodes);
            if (string.IsNullOrWhiteSpace(title))
                title = bookTitle;
            if (string.IsNullOrWhiteSpace(title))
                title = "Section " + index;

            var document = new HtmlDocument();
            document.LoadHtml(
                "<!DOCTYPE html><html><head><meta charset=\"utf-8\" /><title>" +
                WebUtility.HtmlEncode(title) +
                "</title></head><body></body></html>");

            var body = document.DocumentNode.SelectSingleNode("//body")
                       ?? document.DocumentNode;
            foreach (var node in fragment.Nodes)
                body.AppendChild(node);

            parts.Add(new BuiltPart
            {
                FilePath = "part-" + index.ToString("0000") + ".xhtml",
                Title = EpubService.CleanText(title),
                Document = document,
                Body = body
            });
        }

        return parts;
    }

    private static void RewriteLinks(List<BuiltPart> parts, string sourceFile)
    {
        var anchors = new Dictionary<string, BuiltPart>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in parts)
        {
            foreach (var node in part.Body.DescendantsAndSelf())
            {
                if (node.NodeType != HtmlNodeType.Element)
                    continue;

                var id = node.GetAttributeValue("id", "");
                if (!string.IsNullOrWhiteSpace(id))
                    anchors.TryAdd(id, part);

                if (!string.Equals(node.Name, "a", StringComparison.OrdinalIgnoreCase))
                    continue;

                var name = node.GetAttributeValue("name", "");
                if (!string.IsNullOrWhiteSpace(name))
                    anchors.TryAdd(name, part);
            }
        }

        var sourceName = Path.GetFileName(sourceFile);

        foreach (var part in parts)
        {
            foreach (var anchorNode in part.Body.Descendants("a").ToList())
            {
                var href = HtmlEntity.DeEntitize(
                    anchorNode.GetAttributeValue("href", "")).Trim();
                if (string.IsNullOrWhiteSpace(href) || EpubService.IsExternalHref(href))
                    continue;

                var hash = href.IndexOf('#');
                var path = (hash >= 0 ? href[..hash] : href)
                    .Split('?')[0]
                    .Replace('\\', '/')
                    .Trim();

                if (path.Length > 0 &&
                    !string.Equals(path.Split('/').Last(), sourceName,
                        StringComparison.OrdinalIgnoreCase))
                {
                    // Links para outras páginas locais não entram nesta
                    // versão. Ficam como estão e não interrompem a leitura.
                    continue;
                }

                var anchor = EpubService.ExtractAnchor(href);
                if (anchor.Length == 0)
                {
                    anchorNode.SetAttributeValue("href", parts[0].FilePath);
                    continue;
                }

                if (!anchors.TryGetValue(anchor, out var target))
                    continue;

                anchorNode.SetAttributeValue(
                    "href",
                    ReferenceEquals(target, part)
                        ? "#" + anchor
                        : target.FilePath + "#" + anchor);
            }
        }
    }

    // ============================================================
    // TEXTO E ÂNCORAS
    // ============================================================

    private static void RemoveUnwantedNodes(HtmlNode body)
    {
        foreach (var node in body.DescendantsAndSelf().ToList())
        {
            if (node.NodeType != HtmlNodeType.Element)
                continue;

            var name = node.Name.ToLowerInvariant();
            var ariaHidden = node.GetAttributeValue("aria-hidden", "");

            if (RemovedTags.Contains(name) ||
                node.Attributes.Contains("hidden") ||
                string.Equals(ariaHidden, "true", StringComparison.OrdinalIgnoreCase))
            {
                node.Remove();
            }
        }
    }

    private static HtmlNode? FindFirstHeading(HtmlNode node)
    {
        foreach (var child in node.ChildNodes)
        {
            if (child.NodeType != HtmlNodeType.Element)
                continue;

            if (HeadingLevel(child) > 0)
                return child;

            var found = FindFirstHeading(child);
            if (found != null)
                return found;
        }

        return null;
    }

    private static string FindHeadingText(IEnumerable<HtmlNode> nodes)
    {
        foreach (var node in nodes)
        {
            var heading = HeadingLevel(node) > 0 ? node : FindFirstHeading(node);
            if (heading == null)
                continue;

            var text = EpubService.CleanText(heading.InnerText);
            if (text.Length > 0)
                return text;
        }

        return string.Empty;
    }

    private static int CountText(HtmlNode node)
    {
        if (node.NodeType == HtmlNodeType.Text)
            return node.InnerText.Count(char.IsLetterOrDigit);

        if (node.NodeType != HtmlNodeType.Element)
            return 0;

        var name = node.Name.ToLowerInvariant();
        if (name is "script" or "style" or "nav" or "head" or "svg" or
            "noscript" or "template")
        {
            return 0;
        }

        var total = 0;
        foreach (var child in node.ChildNodes)
            total += CountText(child);
        return total;
    }

    private static int CountLinkText(IEnumerable<HtmlNode> nodes)
    {
        var total = 0;
        foreach (var node in nodes)
        {
            if (node.NodeType != HtmlNodeType.Element)
                continue;

            if (string.Equals(node.Name, "a", StringComparison.OrdinalIgnoreCase))
            {
                total += CountText(node);
                continue;
            }

            total += CountLinkText(node.ChildNodes);
        }

        return total;
    }
}
