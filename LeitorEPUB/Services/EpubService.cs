using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using HtmlAgilityPack;
using VersOne.Epub;
using LeitorEPUB.Models;

namespace LeitorEPUB.Services;

public class EpubService
{
    private static readonly HashSet<string> BlockTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "p", "div", "section", "article", "main", "header", "footer", "aside",
        "li", "blockquote", "h1", "h2", "h3", "h4", "h5", "h6", "pre",
        "td", "th", "dd", "dt", "figcaption", "caption"
    };

    private static readonly Regex WhitespaceRegex = new(@"\s+", RegexOptions.Compiled);

    public string CurrentFile { get; private set; } = string.Empty;
    public string Title { get; private set; } = string.Empty;
    public string Author { get; private set; } = string.Empty;
    public string Language { get; private set; } = string.Empty;
    public string LastError { get; private set; } = string.Empty;
    public List<Chapter> Chapters { get; private set; } = new();
    public List<string> AllParagraphs { get; private set; } = new();
    public int GlobalIndex { get; set; }

    public bool LoadBook(string filePath)
    {
        LastError = string.Empty;
        try
        {
            var book = EpubReader.ReadBook(filePath);

            CurrentFile = filePath;
            Title = CleanText(book.Title);
            Author = CleanText(book.Author);
            if (string.IsNullOrWhiteSpace(Author) && book.AuthorList != null)
            {
                Author = string.Join(", ", book.AuthorList
                    .Where(a => !string.IsNullOrWhiteSpace(a))
                    .Select(CleanText));
            }

            Language = NormalizeLanguage(book.Schema?.Package?.Language);
            if (string.IsNullOrEmpty(Language))
            {
                Language = NormalizeLanguage(book.Schema?.Package?.Metadata?.Languages?
                    .FirstOrDefault()?.Language);
            }

            Chapters.Clear();
            AllParagraphs.Clear();
            GlobalIndex = 0;

            var navigationTitles = BuildNavigationTitleMap(book.Navigation);

            // Páginas de índice não são conteúdo: sem isso o TTS narra
            // centenas de links antes do livro começar. O documento de
            // navegação do EPUB 3 e a referência "toc" do guia cobrem os
            // casos mais comuns.
            var skipPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var navigationPath = NormalizePath(book.Schema?.Epub3NavDocument?.FilePath);
            if (!string.IsNullOrEmpty(navigationPath))
                skipPaths.Add(navigationPath);

            var guideItems = book.Schema?.Package?.Guide?.Items;
            if (guideItems != null)
            {
                foreach (var guideItem in guideItems)
                {
                    if (!string.Equals(guideItem.Type, "toc", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var tocPath = NormalizePath(guideItem.Href);
                    if (!string.IsNullOrEmpty(tocPath))
                        skipPaths.Add(tocPath);
                }
            }

            for (int i = 0; i < book.ReadingOrder.Count; i++)
            {
                var item = book.ReadingOrder[i];
                if (MatchesAnyPath(skipPaths, item.FilePath))
                    continue;

                ProcessItem(item, navigationTitles, i + 1);
            }

            if (AllParagraphs.Count == 0)
            {
                LastError = "Nenhum texto encontrado no EPUB.";
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            CurrentFile = string.Empty;
            Title = string.Empty;
            Author = string.Empty;
            Language = string.Empty;
            Chapters.Clear();
            AllParagraphs.Clear();
            GlobalIndex = 0;
            LastError = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// Fecha o livro atual, limpando todos os dados carregados.
    /// </summary>
    public void CloseBook()
    {
        CurrentFile = string.Empty;
        Title = string.Empty;
        Author = string.Empty;
        Language = string.Empty;
        LastError = string.Empty;
        Chapters.Clear();
        AllParagraphs.Clear();
        GlobalIndex = 0;
    }

    private void ProcessItem(EpubLocalTextContentFile item, Dictionary<string, string> navigationTitles, int section)
    {
        if (item == null || string.IsNullOrWhiteSpace(item.Content))
            return;

        try
        {
            var document = new HtmlDocument();
            document.LoadHtml(item.Content);

            var body = document.DocumentNode.SelectSingleNode("//body") ?? document.DocumentNode;
            var title = GetNavigationTitle(navigationTitles, item)
                        ?? ExtractTitle(document, body)
                        ?? "Section " + section;

            var paragraphs = ExtractParagraphs(body);
            if (paragraphs.Count == 0)
                return;

            var chapter = new Chapter
            {
                Id = item.Key ?? item.FilePath ?? string.Empty,
                Title = title,
                Paragraphs = paragraphs,
                GlobalStart = AllParagraphs.Count,
                GlobalEnd = AllParagraphs.Count + paragraphs.Count - 1
            };

            Chapters.Add(chapter);
            AllParagraphs.AddRange(paragraphs);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("Falha ao processar seção do EPUB: " + ex.Message);
        }
    }

    private static Dictionary<string, string> BuildNavigationTitleMap(List<EpubNavigationItem>? navigation)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        void Walk(List<EpubNavigationItem>? items)
        {
            if (items == null)
                return;

            foreach (var item in items)
            {
                var title = CleanText(item.Title);
                if (!string.IsNullOrWhiteSpace(title))
                {
                    AddPath(map, item.Link?.ContentFilePath, title);
                    AddPath(map, item.HtmlContentFile?.FilePath, title);
                }

                Walk(item.NestedItems);
            }
        }

        Walk(navigation);
        return map;
    }

    private static bool MatchesAnyPath(HashSet<string> paths, string? path)
    {
        var key = NormalizePath(path);
        if (string.IsNullOrEmpty(key) || paths.Count == 0)
            return false;

        if (paths.Contains(key))
            return true;

        // O guia pode usar caminhos relativos à pasta do OPF
        // ("contents.xhtml") enquanto a ordem de leitura usa o caminho
        // completo ("OPS/contents.xhtml").
        var fileName = key.Split('/').Last();
        foreach (var candidate in paths)
        {
            if (string.Equals(candidate.Split('/').Last(), fileName,
                    StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static void AddPath(Dictionary<string, string> map, string? path, string title)
    {
        var key = NormalizePath(path);
        if (!string.IsNullOrEmpty(key) && !map.ContainsKey(key))
            map[key] = title;
    }

    private static string? GetNavigationTitle(Dictionary<string, string> map, EpubLocalTextContentFile item)
    {
        var keys = new[] { item.FilePath, item.Key }
            .Select(NormalizePath)
            .Where(k => !string.IsNullOrEmpty(k))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var key in keys)
        {
            if (map.TryGetValue(key, out var title))
                return title;
        }

        // O caminho do índice e o da ordem de leitura podem usar raízes
        // diferentes ("chapter1.xhtml" x "OEBPS/Text/chapter1.xhtml").
        // Comparar pelo nome do arquivo resolve a maioria desses casos.
        foreach (var key in keys)
        {
            var fileName = key.Split('/').Last();
            if (string.IsNullOrEmpty(fileName))
                continue;

            foreach (var pair in map)
            {
                if (string.Equals(pair.Key.Split('/').Last(), fileName,
                        StringComparison.OrdinalIgnoreCase))
                {
                    return pair.Value;
                }
            }
        }

        return null;
    }

    private static string NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return string.Empty;

        var value = path.Split('#')[0].Trim().Replace('\\', '/');
        try
        {
            value = Uri.UnescapeDataString(value);
        }
        catch
        {
            // Mantém o caminho original se a decodificação falhar.
        }

        return value.TrimStart('/');
    }

    private static string? ExtractTitle(HtmlDocument document, HtmlNode body)
    {
        foreach (var tag in new[] { "h1", "h2", "h3", "h4", "h5", "h6" })
        {
            var node = body.SelectSingleNode(".//" + tag);
            var text = CleanText(node?.InnerText);
            if (!string.IsNullOrWhiteSpace(text))
                return text;
        }

        var titleNode = document.DocumentNode.SelectSingleNode("//title");
        var titleText = CleanText(titleNode?.InnerText);
        return string.IsNullOrWhiteSpace(titleText) ? null : titleText;
    }

    private static List<string> ExtractParagraphs(HtmlNode body)
    {
        var paragraphs = new List<string>();
        var buffer = new StringBuilder();

        void Flush()
        {
            var text = CleanText(buffer.ToString());
            buffer.Clear();

            if (text.Length == 0)
                return;

            // Descarta separadores decorativos (***, ---, etc.), mas preserva
            // qualquer parágrafo que tenha letras ou números, inclusive os curtos.
            if (!text.Any(char.IsLetterOrDigit))
                return;

            foreach (var piece in SplitLongParagraph(text))
                paragraphs.Add(piece);
        }

        void Walk(HtmlNode node)
        {
            if (node.NodeType == HtmlNodeType.Text)
            {
                buffer.Append(node.InnerText);
                return;
            }

            if (node.NodeType != HtmlNodeType.Element)
                return;

            var name = node.Name.ToLowerInvariant();
            if (name is "script" or "style" or "nav" or "svg" or "head" or "noscript" or "template")
                return;

            if (name is "br" or "hr")
            {
                buffer.Append(' ');
                Flush();
                return;
            }

            if (name is "img" or "image" or "audio" or "video" or "iframe" or "object")
                return;

            var isBlock = BlockTags.Contains(name);
            if (isBlock)
                Flush();

            foreach (var child in node.ChildNodes)
                Walk(child);

            if (isBlock)
                Flush();
        }

        Walk(body);
        Flush();

        return paragraphs;
    }

    private const int MaxParagraphLength = 1800;

    /// <summary>
    /// Divide parágrafos gigantes (comum em EPUBs mal formatados, sem tags de
    /// bloco) em trechos de tamanho legível, preferindo o fim de uma frase.
    /// Sem isso, um único parágrafo podia ter dezenas de milhares de
    /// caracteres e travar o destaque durante a leitura em voz alta.
    /// </summary>
    private static IEnumerable<string> SplitLongParagraph(string text)
    {
        if (text.Length <= MaxParagraphLength)
        {
            yield return text;
            yield break;
        }

        var start = 0;
        var minimumCut = MaxParagraphLength / 3;

        while (start < text.Length)
        {
            if (text.Length - start <= MaxParagraphLength)
            {
                var rest = text.Substring(start).Trim();
                if (rest.Length > 0)
                    yield return rest;
                break;
            }

            var limit = start + MaxParagraphLength;
            var cut = -1;
            var whitespaceCut = -1;

            for (var i = limit; i > start + minimumCut; i--)
            {
                if (i >= text.Length || !char.IsWhiteSpace(text[i]))
                    continue;

                if (whitespaceCut < 0)
                    whitespaceCut = i;

                var previous = text[i - 1];
                if (previous is '.' or '!' or '?' or '…' or ';' or ':')
                {
                    cut = i;
                    break;
                }
            }

            // Sem pontuação por perto, corta no espaço para não partir palavras.
            if (cut < 0)
                cut = whitespaceCut >= 0 ? whitespaceCut : limit;

            var piece = text.Substring(start, cut - start).Trim();
            if (piece.Length > 0)
                yield return piece;

            start = cut;
        }
    }

    private static string CleanText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        // O HtmlAgilityPack preserva algumas entidades no texto; sem isso o
        // leitor exibia e narrava "&amp;", "&#160;" e similares.
        var decoded = HtmlEntity.DeEntitize(value);

        var text = decoded
            .Replace('\u00A0', ' ')
            .Replace("\u00AD", string.Empty)
            .Replace("\u200B", string.Empty);

        return WhitespaceRegex.Replace(text, " ").Trim();
    }

    private static readonly Dictionary<string, string> Iso639Map = new(StringComparer.OrdinalIgnoreCase)
    {
        ["eng"] = "en", ["por"] = "pt", ["spa"] = "es", ["fra"] = "fr", ["fre"] = "fr",
        ["deu"] = "de", ["ger"] = "de", ["ita"] = "it", ["ara"] = "ar", ["hin"] = "hi",
        ["zho"] = "zh", ["chi"] = "zh", ["jpn"] = "ja", ["kor"] = "ko", ["rus"] = "ru"
    };

    private static string NormalizeLanguage(string? language)
    {
        if (string.IsNullOrWhiteSpace(language))
            return string.Empty;

        var code = language.Trim().Replace('_', '-').Split('-')[0].ToLowerInvariant();

        // Alguns EPUBs usam o código ISO 639-2 de três letras ("eng", "por").
        if (Iso639Map.TryGetValue(code, out var twoLetter))
            return twoLetter;

        return code == "jp" ? "ja" : code;
    }

    public Chapter? GetCurrentChapter()
    {
        foreach (var chapter in Chapters)
        {
            if (chapter.GlobalStart <= GlobalIndex && GlobalIndex <= chapter.GlobalEnd)
                return chapter;
        }

        return null;
    }

    public string? GetCurrentParagraph()
    {
        if (GlobalIndex >= 0 && GlobalIndex < AllParagraphs.Count)
            return AllParagraphs[GlobalIndex];

        return null;
    }

    public double GetProgressPercentage()
    {
        if (AllParagraphs.Count > 0)
            return (GlobalIndex + 1.0) / AllParagraphs.Count * 100;

        return 0;
    }

    public int GetTotalParagraphs() => AllParagraphs.Count;

    public bool HasContent() => AllParagraphs.Count > 0;
}
