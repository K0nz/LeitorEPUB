using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using HtmlAgilityPack;
using VersOne.Epub;
using LeitorEPUB.Helpers;
using LeitorEPUB.Models;

namespace LeitorEPUB.Services;

/// <summary>
/// Lê EPUB, HTML e Markdown preservando o texto, os links e as âncoras.
/// Arquivos de notas não entram na sequência normal de capítulos: o conteúdo
/// deles é ligado ao ponto exato da referência e lido ali, com retorno
/// automático ao texto.
/// </summary>
public class EpubService
{
    private static readonly HashSet<string> BlockTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "p", "div", "section", "article", "main", "header", "footer", "aside",
        "li", "blockquote", "h1", "h2", "h3", "h4", "h5", "h6", "pre",
        "td", "th", "dd", "dt", "figcaption", "caption"
    };

    private static readonly HashSet<string> NoteTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "note", "notes", "nota", "notas", "endnote", "endnotes",
        "footnote", "footnotes", "rearnote", "rearnotes",
        "anotacao", "anotacoes", "anotação", "anotações",
        "noten", "notiz", "notizen", "anmerkung", "anmerkungen",
        "примечание", "примечания", "注释", "注解", "脚注", "尾注",
        "注", "訳注", "後注", "原注", "주석", "역주",
        "حواش", "هوامش", "टिप्पणी"
    };

    private static readonly Regex WhitespaceRegex = new(@"\s+", RegexOptions.Compiled);
    private static readonly Regex NoteAnchorRegex = new(
        @"^(?:fn|n|note|nota|endnote|footnote)\d+$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private sealed class DocumentInfo
    {
        public int SpineIndex { get; set; }
        public string FilePath { get; set; } = "";
        public string Key { get; set; } = "";
        public string Title { get; set; } = "";
        public HtmlDocument Dom { get; set; } = null!;
        public HtmlNode Body { get; set; } = null!;
        public List<TextLink> Links { get; } = new();
        public bool NameSuggestsNotes { get; set; }
        public bool TitleSuggestsNotes { get; set; }
        public bool HasNoteContainers { get; set; }
        public double NoteCoverage { get; set; }
        public bool InNavigation { get; set; }
        public bool IsNoteDocument { get; set; }
        public int InboundLinkCount { get; set; }
        public int InboundNoterefCount { get; set; }
        public int FirstGlobalIndex { get; set; } = -1;
        public List<ParagraphInfo> Paragraphs { get; } = new();
        public Dictionary<string, string> NoteTexts { get; } =
            new(StringComparer.OrdinalIgnoreCase);
        public List<string> NoteParagraphs { get; } = new();
        public string FirstNoteText { get; set; } = "";
    }

    /// <summary>
    /// Unidade de leitura vinda do EPUB ou do HTML. O HTML já chega dividido
    /// em partes com caminhos virtuais, então todo o resto do pipeline
    /// (capítulos, notas, links e voice) trabalha igual nos dois formatos.
    /// </summary>
    private sealed class SourceDocument
    {
        public int SpineIndex { get; init; }
        public string FilePath { get; init; } = "";
        public string Key { get; init; } = "";
        public string Content { get; init; } = "";
        public string? Title { get; init; }
        public bool InNavigation { get; init; }
    }

    private sealed class RawLinkMark
    {
        public int Start { get; set; }
        public int End { get; set; } = -1;
        public string Href { get; set; } = "";
        public bool IsNoteref { get; set; }
    }

    private readonly Dictionary<string, DocumentInfo> _documents =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly List<DocumentInfo> _orderedDocuments = new();
    private readonly Dictionary<string, HashSet<string>> _noterefTargets =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _anchorToGlobal =
        new(StringComparer.OrdinalIgnoreCase);

    public string CurrentFile { get; private set; } = string.Empty;
    public string BookKey { get; private set; } = string.Empty;
    public string Title { get; private set; } = string.Empty;
    public string Author { get; private set; } = string.Empty;
    public string Language { get; private set; } = string.Empty;
    public byte[]? CoverImage { get; private set; }
    public string LastError { get; private set; } = string.Empty;
    public string LastErrorKey { get; private set; } = string.Empty;
    public List<Chapter> Chapters { get; private set; } = new();
    public List<string> AllParagraphs { get; private set; } = new();
    public List<ParagraphInfo> AllParagraphDetails { get; private set; } = new();
    public int GlobalIndex { get; set; }

    public bool LoadBook(string filePath)
    {
        LastError = string.Empty;
        LastErrorKey = string.Empty;
        try
        {
            if (HtmlBookLoader.IsHtmlFile(filePath))
                return LoadHtmlBook(filePath);
            if (MarkdownBookLoader.IsMarkdownFile(filePath))
                return LoadMarkdownBook(filePath);
            if (MobiBookLoader.IsMobiFile(filePath))
                return LoadMobiBook(filePath);
            return LoadEpubBook(filePath);
        }
        catch (Exception ex)
        {
            CurrentFile = string.Empty;
            BookKey = string.Empty;
            CoverImage = null;
            Title = string.Empty;
            Author = string.Empty;
            Language = string.Empty;
            ResetState();
            LastError = ex.Message;
            LastErrorKey = (ex as BookOpenException)?.MessageKey ?? string.Empty;
            return false;
        }
    }

    private bool LoadEpubBook(string filePath)
    {
        var book = EpubReader.ReadBook(filePath);

        CurrentFile = filePath;
        BookKey = BuildBookKey(book, filePath);
        CoverImage = book.CoverImage;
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

        ResetState();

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

        var sources = new List<SourceDocument>();
        for (var i = 0; i < book.ReadingOrder.Count; i++)
        {
            var item = book.ReadingOrder[i];
            if (item == null)
                continue;

            sources.Add(new SourceDocument
            {
                SpineIndex = i,
                FilePath = item.FilePath,
                Key = item.Key ?? string.Empty,
                Content = item.Content,
                Title = GetNavigationTitle(navigationTitles, item),
                InNavigation = navigationTitles.ContainsKey(NormalizePath(item.FilePath)) ||
                               navigationTitles.ContainsKey(NormalizePath(item.Key))
            });
        }

        LoadDocuments(sources, skipPaths);
        ClassifyDocuments();
        ExtractContentAndNotes();
        ResolveLinks();
        AttachOrphanEndNotes();

        if (AllParagraphs.Count == 0)
        {
            LastError = "Nenhum texto encontrado no EPUB.";
            return false;
        }

        return true;
    }

    private bool LoadHtmlBook(string filePath)
    {
        return LoadMarkupBook(
            filePath,
            HtmlBookLoader.Load(filePath),
            "Nenhum texto encontrado no HTML.");
    }

    private bool LoadMarkdownBook(string filePath)
    {
        return LoadMarkupBook(
            filePath,
            MarkdownBookLoader.Load(filePath),
            "Nenhum texto encontrado no Markdown.");
    }

    private bool LoadMobiBook(string filePath)
    {
        return LoadMarkupBook(
            filePath,
            MobiBookLoader.Load(filePath),
            "Nenhum texto encontrado no MOBI/AZW3.");
    }

    private bool LoadMarkupBook(string filePath, HtmlBook book, string emptyError)
    {
        CurrentFile = filePath;
        // Sem ISBN ou UUID no HTML, a identidade vem do conteúdo: renomear
        // ou mover o arquivo mantém progresso, marcadores e voz.
        BookKey = BookIdentityHelper.CreateKeyFromFile(filePath);
        CoverImage = book.CoverImage;
        Title = CleanText(book.Title);
        Author = CleanText(book.Author);
        Language = NormalizeLanguage(book.Language);

        ResetState();

        var sources = new List<SourceDocument>();
        for (var i = 0; i < book.Parts.Count; i++)
        {
            var part = book.Parts[i];
            sources.Add(new SourceDocument
            {
                SpineIndex = i,
                FilePath = part.FilePath,
                Key = part.FilePath,
                Content = part.Content,
                Title = part.Title
            });
        }

        LoadDocuments(sources, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        ClassifyDocuments();
        ExtractContentAndNotes();
        ResolveLinks();
        AttachOrphanEndNotes();

        if (AllParagraphs.Count == 0)
        {
            LastError = emptyError;
            return false;
        }

        return true;
    }

    /// <summary>
    /// Prefere o identificador editorial do pacote EPUB. Se ele faltar ou for
    /// fraco (algo como "unknown"), usa uma impressão SHA-256 do arquivo.
    /// </summary>
    private static string BuildBookKey(EpubBook book, string filePath)
    {
        var package = book.Schema?.Package;
        var identifiers = package?.Metadata?.Identifiers;

        if (identifiers != null && identifiers.Count > 0)
        {
            var selected = !string.IsNullOrWhiteSpace(package?.UniqueIdentifier)
                ? identifiers.FirstOrDefault(identifier =>
                    string.Equals(identifier.Id, package!.UniqueIdentifier,
                        StringComparison.OrdinalIgnoreCase))
                : null;

            selected ??= identifiers.FirstOrDefault(identifier =>
                !string.IsNullOrWhiteSpace(identifier.Identifier));

            if (selected != null)
            {
                var key = BookIdentityHelper.CreateKeyFromIdentifier(
                    selected.Scheme, selected.Identifier);
                if (!string.IsNullOrEmpty(key))
                    return key;
            }
        }

        return BookIdentityHelper.CreateKeyFromFile(filePath);
    }

    private void ResetState()
    {
        Chapters.Clear();
        AllParagraphs.Clear();
        AllParagraphDetails.Clear();
        GlobalIndex = 0;
        _documents.Clear();
        _orderedDocuments.Clear();
        _noterefTargets.Clear();
        _anchorToGlobal.Clear();
    }

    /// <summary>
    /// Fecha o livro atual, limpando todos os dados carregados.
    /// </summary>
    public void CloseBook()
    {
        CurrentFile = string.Empty;
        BookKey = string.Empty;
        CoverImage = null;
        Title = string.Empty;
        Author = string.Empty;
        Language = string.Empty;
        LastError = string.Empty;
        LastErrorKey = string.Empty;
        ResetState();
    }

    // ============================================================
    // LEITURA DOS DOCUMENTOS
    // ============================================================

    private void LoadDocuments(
        IEnumerable<SourceDocument> sources,
        HashSet<string> skipPaths)
    {
        foreach (var item in sources)
        {
            if (string.IsNullOrWhiteSpace(item.Content))
                continue;
            if (MatchesAnyPath(skipPaths, item.FilePath))
                continue;

            try
            {
                var document = new HtmlDocument();
                document.LoadHtml(item.Content);

                var body = document.DocumentNode.SelectSingleNode("//body")
                           ?? document.DocumentNode;
                var title = !string.IsNullOrWhiteSpace(item.Title)
                    ? item.Title
                    : ExtractTitle(document, body)
                      ?? "Section " + (item.SpineIndex + 1);
                var filePath = NormalizePath(item.FilePath);
                if (string.IsNullOrEmpty(filePath) || _documents.ContainsKey(filePath))
                    continue;

                var info = new DocumentInfo
                {
                    SpineIndex = item.SpineIndex,
                    FilePath = filePath,
                    Key = item.Key,
                    Title = title,
                    Dom = document,
                    Body = body,
                    InNavigation = item.InNavigation
                };

                info.NameSuggestsNotes = NameSuggestsNotes(filePath);
                info.TitleSuggestsNotes = TitleSuggestsNotes(title);
                info.HasNoteContainers = HasNoteContainers(body);
                info.NoteCoverage = GetNoteCoverage(body);

                CollectLinks(info);
                _documents[filePath] = info;
                _orderedDocuments.Add(info);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    "Falha ao processar seção do livro: " + ex.Message);
            }
        }
    }

    private static void CollectLinks(DocumentInfo info)
    {
        foreach (var anchor in info.Body.Descendants())
        {
            if (!string.Equals(anchor.Name, "a", StringComparison.OrdinalIgnoreCase))
                continue;

            var href = HtmlEntity.DeEntitize(anchor.GetAttributeValue("href", "")).Trim();
            if (string.IsNullOrWhiteSpace(href))
                continue;

            var external = IsExternalHref(href);
            var targetFile = external ? string.Empty : ResolvePath(info.FilePath, href);
            var targetAnchor = external ? string.Empty : ExtractAnchor(href);
            var noteref = !external && IsNoteref(anchor);

            info.Links.Add(new TextLink
            {
                Href = href,
                IsExternal = external,
                IsNoteref = noteref,
                TargetFile = targetFile,
                TargetAnchor = targetAnchor
            });
        }
    }

    private void ClassifyDocuments()
    {
        // O sinal mais confiável é a proporção do texto que está em blocos
        // de nota, combinada com nome ou título. Um capítulo normal com uma
        // nota embutida continua sendo capítulo; um arquivo de notas fica
        // quase todo dentro desses blocos. Nome e título sozinhos não bastam:
        // "Notes from Underground" é um romance, não um arquivo de notas.
        foreach (var doc in _orderedDocuments)
        {
            var named = doc.NameSuggestsNotes || doc.TitleSuggestsNotes;
            doc.IsNoteDocument = named && doc.NoteCoverage >= 0.35;
        }

        // Conta apenas links vindos de capítulos normais.
        foreach (var source in _orderedDocuments.Where(d => !d.IsNoteDocument))
        {
            foreach (var link in source.Links)
            {
                if (link.IsExternal)
                    continue;

                var target = FindDocument(link.TargetFile);
                if (target == null || ReferenceEquals(target, source))
                    continue;

                target.InboundLinkCount++;
                if (link.IsNoteref)
                    target.InboundNoterefCount++;
            }
        }

        // Refina com nome, título e links. Exige alguma estrutura de nota
        // para não engolir um capítulo cujo título contenha "notas".
        foreach (var doc in _orderedDocuments)
        {
            var named = doc.NameSuggestsNotes || doc.TitleSuggestsNotes;
            doc.IsNoteDocument =
                doc.IsNoteDocument
                || (named && doc.NoteCoverage >= 0.2 &&
                    (doc.HasNoteContainers ||
                     doc.InboundLinkCount > 0 ||
                     doc.InboundNoterefCount > 0))
                || (doc.NoteCoverage >= 0.5 &&
                    doc.InboundNoterefCount > 0 &&
                    !doc.InNavigation);
        }

        // Alvos de noteref saem do fluxo principal. Só contam referências
        // vindas do texto normal: os links de volta (nota → texto) têm a
        // mesma aparência e fariam o parágrafo ser cortado no meio.
        foreach (var doc in _orderedDocuments.Where(d => !d.IsNoteDocument))
        {
            foreach (var link in doc.Links)
            {
                if (link.IsExternal || !link.IsNoteref ||
                    string.IsNullOrEmpty(link.TargetAnchor))
                {
                    continue;
                }

                var targetFile = string.IsNullOrEmpty(link.TargetFile)
                    ? doc.FilePath
                    : link.TargetFile;
                if (!_noterefTargets.TryGetValue(targetFile, out var anchors))
                {
                    anchors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    _noterefTargets[targetFile] = anchors;
                }

                anchors.Add(link.TargetAnchor);
            }
        }
    }

    private void ExtractContentAndNotes()
    {
        foreach (var doc in _orderedDocuments.Where(d => !d.IsNoteDocument))
        {
            try
            {
                var targets = _noterefTargets.TryGetValue(doc.FilePath, out var set)
                    ? set
                    : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                // Alguns EPUBs colocam o alvo da nota em uma âncora vazia
                // entre linhas de uma tabela. O texto está na linha vizinha;
                // localizá-lo antes da extração evita ler a tabela inteira de
                // notas como se fosse o capítulo.
                var noteEntries = CollectSameFileNoteEntries(doc.Body, targets);
                var extractor = new ParagraphExtractor(
                    doc.FilePath,
                    targets,
                    noteEntries,
                    (node, anchors) => IndexNoteEntry(doc, node, anchors));
                var paragraphs = extractor.Extract(doc.Body);

                if (paragraphs.Count == 0)
                    continue;

                var chapter = new Chapter
                {
                    Id = doc.Key.Length > 0 ? doc.Key : doc.FilePath,
                    Title = doc.Title,
                    FilePath = doc.FilePath,
                    SpineIndex = doc.SpineIndex,
                    Paragraphs = paragraphs,
                    GlobalStart = AllParagraphs.Count,
                    GlobalEnd = AllParagraphs.Count + paragraphs.Count - 1
                };

                doc.FirstGlobalIndex = chapter.GlobalStart;
                doc.Paragraphs.AddRange(paragraphs);
                Chapters.Add(chapter);

                foreach (var paragraph in paragraphs)
                {
                    var globalIndex = AllParagraphs.Count;
                    AllParagraphs.Add(paragraph.Text);
                    AllParagraphDetails.Add(paragraph);

                    foreach (var anchor in paragraph.Anchors)
                    {
                        if (string.IsNullOrWhiteSpace(anchor))
                            continue;

                        _anchorToGlobal.TryAdd(
                            AnchorKey(doc.FilePath, anchor), globalIndex);
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    "Falha ao extrair texto do EPUB: " + ex.Message);
            }
        }

        foreach (var doc in _orderedDocuments.Where(d => d.IsNoteDocument))
            IndexNoteDocument(doc);
    }

    private void IndexNoteDocument(DocumentInfo doc)
    {
        // As notas de fim (por exemplo, "Notas ao Canto 1") não têm uma
        // referência no meio do texto. Elas são anexadas ao capítulo
        // correspondente para continuarem audíveis, mas fora da lista de
        // capítulos.
        doc.NoteParagraphs.AddRange(ExtractPlainParagraphs(doc.Body));

        var targets = _noterefTargets.TryGetValue(doc.FilePath, out var set)
            ? set
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var entries = CollectNoteEntryNodes(doc.Body, targets);
        foreach (var entry in entries)
            IndexNoteEntry(doc, entry);

        // Reforço para alvos de noteref que não tenham classe ou id de nota
        // no bloco: usa o bloco mais próximo do alvo.
        foreach (var anchor in targets)
        {
            if (doc.NoteTexts.ContainsKey(anchor))
                continue;

            var node = FindElementById(doc.Body, anchor);
            var block = FindNoteBlock(node);
            if (block == null)
                continue;

            IndexNoteEntry(doc, block, anchor);
        }

        if (string.IsNullOrEmpty(doc.FirstNoteText) && doc.NoteParagraphs.Count > 0)
            doc.FirstNoteText = doc.NoteParagraphs[0];
    }

    private void IndexNoteEntry(
        DocumentInfo doc, HtmlNode entry, IReadOnlyList<string>? forcedAnchors)
    {
        // Um contêiner de notas (por exemplo, a div que envolve todas as
        // notas de um capítulo) não pode virar uma nota única: separa os
        // blocos internos para que cada referência receba o texto certo.
        if (forcedAnchors == null)
        {
            var targets = _noterefTargets.TryGetValue(doc.FilePath, out var set)
                ? set
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var nested = CollectNoteEntryNodes(entry, targets);
            if (nested.Count > 1 ||
                (nested.Count == 1 && !ReferenceEquals(nested[0], entry)))
            {
                foreach (var nestedEntry in nested)
                    IndexNoteEntryCore(doc, nestedEntry, null);
                return;
            }
        }

        IndexNoteEntryCore(doc, entry, forcedAnchors);
    }

    private void IndexNoteEntry(DocumentInfo doc, HtmlNode entry, string? forcedAnchor = null)
    {
        IndexNoteEntry(
            doc,
            entry,
            string.IsNullOrEmpty(forcedAnchor) ? null : new[] { forcedAnchor });
    }

    private static void IndexNoteEntryCore(
        DocumentInfo doc, HtmlNode entry, IReadOnlyList<string>? forcedAnchors)
    {
        var text = ExtractNoteText(entry);
        if (string.IsNullOrWhiteSpace(text) || !text.Any(char.IsLetterOrDigit))
            return;

        var ids = new List<string>();
        if (forcedAnchors != null)
            ids.AddRange(forcedAnchors.Where(a => !string.IsNullOrWhiteSpace(a)));

        var ownId = entry.GetAttributeValue("id", "");
        if (!string.IsNullOrWhiteSpace(ownId))
            ids.Add(ownId);

        // O <dd> não tem o id da nota: ele fica no <dt> anterior.
        if (string.Equals(entry.Name, "dd", StringComparison.OrdinalIgnoreCase))
        {
            var label = PreviousElementSibling(entry);
            if (label != null &&
                string.Equals(label.Name, "dt", StringComparison.OrdinalIgnoreCase))
            {
                var labelId = label.GetAttributeValue("id", "");
                if (!string.IsNullOrWhiteSpace(labelId))
                    ids.Add(labelId);

                foreach (var node in label.Descendants())
                {
                    var id = node.GetAttributeValue("id", "");
                    if (!string.IsNullOrWhiteSpace(id))
                        ids.Add(id);
                }
            }
        }

        foreach (var node in entry.Descendants())
        {
            var id = node.GetAttributeValue("id", "");
            if (!string.IsNullOrWhiteSpace(id))
                ids.Add(id);
        }

        foreach (var id in ids.Distinct(StringComparer.OrdinalIgnoreCase))
            doc.NoteTexts.TryAdd(id, text);

        if (string.IsNullOrEmpty(doc.FirstNoteText))
            doc.FirstNoteText = text;
    }

    private void ResolveLinks()
    {
        foreach (var doc in _orderedDocuments.Where(d => !d.IsNoteDocument))
        {
            foreach (var paragraph in doc.Paragraphs)
            {
                foreach (var link in paragraph.Links)
                    ResolveLink(doc, link);
            }
        }
    }

    private void ResolveLink(DocumentInfo source, TextLink link)
    {
        if (link.IsExternal)
        {
            link.IsNote = false;
            return;
        }

        var target = FindDocument(link.TargetFile);
        if (target == null)
        {
            link.IsNote = link.IsNoteref;
            return;
        }

        link.IsNote = target.IsNoteDocument || link.IsNoteref;
        if (link.IsNote)
        {
            var note = FindNoteText(target, link.TargetAnchor);
            if (!string.IsNullOrEmpty(note))
            {
                link.NoteText = note;
            }
            else if (target.IsNoteDocument &&
                     string.IsNullOrEmpty(link.TargetAnchor) &&
                     !string.IsNullOrEmpty(target.FirstNoteText))
            {
                link.NoteText = target.FirstNoteText;
            }

            // Se ainda não achou, tenta o elemento diretamente. Alguns EPUBs
            // colocam o id em um <a> interno, não no parágrafo da nota.
            if (string.IsNullOrEmpty(link.NoteText) &&
                !string.IsNullOrEmpty(link.TargetAnchor))
            {
                var node = FindElementById(target.Body, link.TargetAnchor);
                var block = FindNoteBlock(node);
                if (block != null)
                {
                    var text = ExtractNoteText(block);
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        target.NoteTexts.TryAdd(link.TargetAnchor, text);
                        link.NoteText = text;
                    }
                }
            }

            return;
        }

        if (string.IsNullOrEmpty(link.TargetAnchor))
        {
            link.TargetGlobalIndex = target.FirstGlobalIndex;
            return;
        }

        if (_anchorToGlobal.TryGetValue(
                AnchorKey(target.FilePath, link.TargetAnchor), out var index))
        {
            link.TargetGlobalIndex = index;
        }
        else if (target.FirstGlobalIndex >= 0)
        {
            // Âncora não encontrada: pelo menos leva ao início da seção.
            link.TargetGlobalIndex = target.FirstGlobalIndex;
        }
    }

    private static string? FindNoteText(DocumentInfo target, string anchor)
    {
        if (!string.IsNullOrEmpty(anchor) &&
            target.NoteTexts.TryGetValue(anchor, out var text))
        {
            return text;
        }

        if (string.IsNullOrEmpty(anchor) && !string.IsNullOrEmpty(target.FirstNoteText))
            return target.FirstNoteText;

        return null;
    }

    private void AttachOrphanEndNotes()
    {
        foreach (var doc in _orderedDocuments.Where(d => d.IsNoteDocument))
        {
            // Notas ligadas a referências são lidas no ponto da referência.
            // As soltas (sem nenhum link vindo do texto) são anexadas ao fim
            // do capítulo correspondente para não sumirem.
            if (doc.InboundLinkCount > 0)
                continue;
            if (doc.NoteParagraphs.Count == 0)
                continue;

            var chapter = FindChapterForNote(doc);
            if (chapter == null)
                continue;

            if (chapter.EndNotes.Count > 0)
                chapter.EndNotes.Add(string.Empty);
            chapter.EndNotes.AddRange(doc.NoteParagraphs);
        }
    }

    private Chapter? FindChapterForNote(DocumentInfo note)
    {
        if (Chapters.Count == 0)
            return null;

        var noteNumbers = ExtractNumbers(note.Title);
        var noteTokens = Tokenize(note.Title)
            .Where(t => t.Length >= 3)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var best = -1;
        var bestScore = 0;

        for (var i = 0; i < Chapters.Count; i++)
        {
            var chapter = Chapters[i];
            var chapterNumbers = ExtractNumbers(chapter.Title);
            var chapterTokens = Tokenize(chapter.Title)
                .Where(t => t.Length >= 3)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var score = 0;
            if (noteNumbers.Count > 0 && chapterNumbers.Count > 0 &&
                noteNumbers.Any(chapterNumbers.Contains))
            {
                score += 4;
            }

            score += Math.Min(noteTokens.Intersect(chapterTokens).Count(), 2);
            if (score > bestScore)
            {
                bestScore = score;
                best = i;
            }
        }

        if (best >= 0 && bestScore >= 5)
            return Chapters[best];

        // Sem título correspondente, usa o último capítulo que aparece antes
        // deste arquivo na ordem de leitura.
        for (var i = Chapters.Count - 1; i >= 0; i--)
        {
            if (Chapters[i].SpineIndex < note.SpineIndex)
                return Chapters[i];
        }

        return null;
    }

    // ============================================================
    // TEXTO E LINKS
    // ============================================================

    private static Dictionary<string, string> BuildNavigationTitleMap(
        List<EpubNavigationItem>? navigation)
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

    private static void AddPath(Dictionary<string, string> map, string? path, string title)
    {
        var key = NormalizePath(path);
        if (!string.IsNullOrEmpty(key) && !map.ContainsKey(key))
            map[key] = title;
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

    private static string? GetNavigationTitle(
        Dictionary<string, string> map, EpubLocalTextContentFile item)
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

    private DocumentInfo? FindDocument(string path)
    {
        var key = NormalizePath(path);
        if (string.IsNullOrEmpty(key))
            return null;

        if (_documents.TryGetValue(key, out var exact))
            return exact;

        var fileName = key.Split('/').Last();
        DocumentInfo? match = null;
        foreach (var candidate in _documents.Values)
        {
            if (!string.Equals(candidate.FilePath.Split('/').Last(), fileName,
                    StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (match != null)
                return null; // ambíguo: melhor não ligar a lugar nenhum
            match = candidate;
        }

        return match;
    }

    private static string NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return string.Empty;

        var value = path.Split('#')[0].Split('?')[0].Trim().Replace('\\', '/');
        try
        {
            value = Uri.UnescapeDataString(value);
        }
        catch
        {
            // Mantém o caminho original se a decodificação falhar.
        }

        return CollapsePath(value.TrimStart('/'));
    }

    private static string ResolvePath(string sourceFile, string href)
    {
        var value = href.Trim();
        try
        {
            value = Uri.UnescapeDataString(value);
        }
        catch
        {
            // Mantém o valor original.
        }

        value = value.Split('#')[0].Split('?')[0].Replace('\\', '/');
        if (string.IsNullOrWhiteSpace(value))
            return NormalizePath(sourceFile);

        if (value.StartsWith("/", StringComparison.Ordinal))
            return CollapsePath(value.TrimStart('/'));

        var slash = sourceFile.LastIndexOf('/');
        var baseDirectory = slash >= 0 ? sourceFile[..slash] : string.Empty;
        return CollapsePath(
            baseDirectory.Length > 0 ? baseDirectory + "/" + value : value);
    }

    private static string CollapsePath(string path)
    {
        var parts = new List<string>();
        foreach (var part in path.Split('/'))
        {
            if (part.Length == 0 || string.Equals(part, ".", StringComparison.Ordinal))
                continue;

            if (string.Equals(part, "..", StringComparison.Ordinal))
            {
                if (parts.Count > 0)
                    parts.RemoveAt(parts.Count - 1);
                continue;
            }

            parts.Add(part);
        }

        return string.Join("/", parts);
    }

    internal static string ExtractAnchor(string href)
    {
        var hash = href.IndexOf('#');
        if (hash < 0 || hash == href.Length - 1)
            return string.Empty;

        var anchor = href[(hash + 1)..];
        var query = anchor.IndexOf('?');
        if (query >= 0)
            anchor = anchor[..query];

        try
        {
            return Uri.UnescapeDataString(anchor);
        }
        catch
        {
            return anchor;
        }
    }

    private static string AnchorKey(string filePath, string anchor) =>
        NormalizePath(filePath) + "#" + anchor;

    internal static bool IsExternalHref(string href)
    {
        var value = href.Trim();
        if (value.StartsWith("//", StringComparison.Ordinal) ||
            value.StartsWith("www.", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var colon = value.IndexOf(':');
        if (colon <= 0)
            return false;

        var scheme = value[..colon];
        return scheme.All(c =>
            char.IsLetterOrDigit(c) || c is '+' or '-' or '.');
    }

    private static bool IsNoteref(HtmlNode anchor)
    {
        var type = anchor.GetAttributeValue("epub:type", "") + " " +
                   anchor.GetAttributeValue("role", "");
        if (ContainsToken(type, "noteref") ||
            ContainsToken(type, "doc-noteref"))
        {
            return true;
        }

        var className = anchor.GetAttributeValue("class", "");
        if (ContainsToken(className, "noteref") ||
            ContainsToken(className, "footnote-ref") ||
            ContainsToken(className, "note-ref") ||
            ContainsToken(className, "nota-ref"))
        {
            return true;
        }

        // <sup><a href="#fn1">1</a></sup> é a marcação mais comum de nota.
        var parent = anchor.ParentNode;
        for (var depth = 0; parent != null && depth < 2; depth++, parent = parent.ParentNode)
        {
            if (string.Equals(parent.Name, "sup", StringComparison.OrdinalIgnoreCase))
                return true;
        }

        var anchorName = ExtractAnchor(anchor.GetAttributeValue("href", ""));
        return !string.IsNullOrEmpty(anchorName) && NoteAnchorRegex.IsMatch(anchorName);
    }

    private static bool ContainsToken(string? value, string token)
    {
        if (string.IsNullOrWhiteSpace(value))
            return false;

        foreach (var part in value.Split(
                     new[] { ' ', '\t', '\r', '\n', ';' },
                     StringSplitOptions.RemoveEmptyEntries))
        {
            if (string.Equals(part, token, StringComparison.OrdinalIgnoreCase) ||
                part.Contains(token, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool NameSuggestsNotes(string filePath)
    {
        var name = filePath.Split('/').Last();
        var dot = name.LastIndexOf('.');
        if (dot >= 0)
            name = name[..dot];

        return Tokenize(name).Any(NoteTokens.Contains);
    }

    private static bool TitleSuggestsNotes(string title)
    {
        var tokens = Tokenize(title).ToList();
        if (tokens.Count == 0)
            return false;

        if (tokens.Count <= 3 && tokens.Any(NoteTokens.Contains))
            return true;

        return tokens.Count <= 6 && NoteTokens.Contains(tokens[0]);
    }

    private static bool HasNoteContainers(HtmlNode body)
    {
        foreach (var node in body.Descendants())
        {
            if (IsNoteContainerNode(node) && node.InnerText.Any(char.IsLetterOrDigit))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Mede quanto do texto do documento está dentro de blocos de nota.
    /// É o que separa um arquivo de notas de um capítulo que só tem uma
    /// nota de rodapé no meio.
    /// </summary>
    private static double GetNoteCoverage(HtmlNode body)
    {
        var total = CountTextCharacters(body);
        if (total == 0)
            return 0;

        var noteCharacters = 0;
        foreach (var node in body.Descendants())
        {
            if (node.NodeType != HtmlNodeType.Element ||
                !IsNoteContainerNode(node) ||
                HasNoteContainerAncestor(node))
            {
                continue;
            }

            noteCharacters += CountTextCharacters(node);
        }

        return Math.Min(1.0, noteCharacters / (double)total);
    }

    private static int CountTextCharacters(HtmlNode node)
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

        var count = 0;
        foreach (var child in node.ChildNodes)
            count += CountTextCharacters(child);
        return count;
    }

    private static bool HasNoteContainerAncestor(HtmlNode node)
    {
        for (var current = node.ParentNode; current != null; current = current.ParentNode)
        {
            if (IsNoteContainerNode(current))
                return true;
        }

        return false;
    }

    private static bool IsNoteContainerNode(HtmlNode node)
    {
        var name = node.Name.ToLowerInvariant();
        if (!BlockTags.Contains(name) && name is not ("ol" or "ul" or "dl"))
            return false;

        var type = node.GetAttributeValue("epub:type", "") + " " +
                   node.GetAttributeValue("role", "");
        if (ContainsToken(type, "footnote") ||
            ContainsToken(type, "endnote") ||
            ContainsToken(type, "rearnote") ||
            ContainsToken(type, "doc-footnote") ||
            ContainsToken(type, "doc-endnote"))
        {
            return true;
        }

        var className = node.GetAttributeValue("class", "");
        if (Tokenize(className).Any(NoteTokens.Contains))
            return true;

        // <dl><dt id="note_1">…</dt><dd>texto</dd></dl> é uma forma comum
        // em conversões do Calibre; o id fica no rótulo e o texto no <dd>.
        if (name == "dl")
        {
            foreach (var child in node.ChildNodes)
            {
                if (child.NodeType == HtmlNodeType.Element &&
                    string.Equals(child.Name, "dt", StringComparison.OrdinalIgnoreCase) &&
                    LooksLikeNoteId(child.GetAttributeValue("id", "")))
                {
                    return true;
                }
            }
        }

        var id = node.GetAttributeValue("id", "");
        return LooksLikeNoteId(id);
    }

    private static bool HasExplicitNoteType(HtmlNode node)
    {
        var type = node.GetAttributeValue("epub:type", "") + " " +
                   node.GetAttributeValue("role", "");
        return ContainsToken(type, "footnote") ||
               ContainsToken(type, "endnote") ||
               ContainsToken(type, "rearnote") ||
               ContainsToken(type, "doc-footnote") ||
               ContainsToken(type, "doc-endnote");
    }

    private static bool LooksLikeNoteId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return false;

        if (NoteAnchorRegex.IsMatch(id))
            return true;

        var lower = id.ToLowerInvariant();
        return lower.Contains("footnote") ||
               lower.Contains("endnote") ||
               lower.Contains("rearnote") ||
               lower.Contains("noteref") ||
               lower.Contains("nota") ||
               lower.Contains("note");
    }

    private static bool IsBackLink(HtmlNode node)
    {
        var type = node.GetAttributeValue("epub:type", "").ToLowerInvariant();
        var role = node.GetAttributeValue("role", "").ToLowerInvariant();
        var className = node.GetAttributeValue("class", "").ToLowerInvariant();
        var id = node.GetAttributeValue("id", "").ToLowerInvariant();

        return type.Contains("backlink") ||
               type.Contains("backref") ||
               role.Contains("doc-backlink") ||
               className.Contains("backlink") ||
               className.Contains("backref") ||
               className.Contains("back-ref") ||
               id.Contains("backlink") ||
               id.Contains("backref") ||
               (string.Equals(node.Name, "a", StringComparison.OrdinalIgnoreCase) &&
                className.Contains("return"));
    }

    private static IEnumerable<HtmlNode> SelfAndDescendants(HtmlNode node)
    {
        yield return node;
        foreach (var descendant in node.Descendants())
            yield return descendant;
    }

    private static HtmlNode? FindElementById(HtmlNode root, string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return null;

        foreach (var node in SelfAndDescendants(root))
        {
            if (string.Equals(node.GetAttributeValue("id", ""), id,
                    StringComparison.Ordinal))
            {
                return node;
            }
        }

        foreach (var node in SelfAndDescendants(root))
        {
            if (string.Equals(node.GetAttributeValue("id", ""), id,
                    StringComparison.OrdinalIgnoreCase) ||
                string.Equals(node.GetAttributeValue("name", ""), id,
                    StringComparison.OrdinalIgnoreCase))
            {
                return node;
            }
        }

        return null;
    }

    private static HtmlNode? NearestBlock(HtmlNode node)
    {
        for (var current = node; current != null; current = current.ParentNode)
        {
            var name = current.Name.ToLowerInvariant();
            if (BlockTags.Contains(name) && name != "body")
                return current;
            if (name == "body")
                return null;
        }

        return null;
    }

    /// <summary>
    /// Encontra o bloco que contém o texto da nota. Em listas de definição,
    /// o alvo costuma ser o <dt> e o texto está no <dd> seguinte.
    /// </summary>
    private static HtmlNode? FindNoteBlock(HtmlNode? node)
    {
        if (node == null)
            return null;

        if (string.Equals(node.Name, "dd", StringComparison.OrdinalIgnoreCase))
            return node;

        var block = NearestBlock(node);
        if (block != null &&
            string.Equals(block.Name, "dt", StringComparison.OrdinalIgnoreCase))
        {
            var details = NextElementSibling(block);
            if (details != null &&
                string.Equals(details.Name, "dd", StringComparison.OrdinalIgnoreCase))
            {
                return details;
            }
        }

        return block;
    }

    /// <summary>
    /// Localiza, antes da extração, os blocos que contêm as notas
    /// referenciadas dentro do próprio arquivo.
    /// </summary>
    private static Dictionary<HtmlNode, List<string>> CollectSameFileNoteEntries(
        HtmlNode body, HashSet<string> targetIds)
    {
        var entries = new Dictionary<HtmlNode, List<string>>(
            ReferenceEqualityComparer.Instance);
        foreach (var id in targetIds)
        {
            var target = FindElementById(body, id);
            if (target == null)
                continue;

            var entry = FindNoteEntryForTarget(target);
            if (entry == null)
                continue;

            if (!entries.TryGetValue(entry, out var anchors))
            {
                anchors = new List<string>();
                entries[entry] = anchors;
            }

            if (!anchors.Contains(id, StringComparer.OrdinalIgnoreCase))
                anchors.Add(id);
        }

        return entries;
    }

    private static HtmlNode? FindNoteEntryForTarget(HtmlNode target)
    {
        var name = target.Name.ToLowerInvariant();
        if (name == "dd")
            return target;

        if (name == "dt")
        {
            var details = NextElementSibling(target);
            return details != null &&
                   string.Equals(details.Name, "dd", StringComparison.OrdinalIgnoreCase)
                ? details
                : target;
        }

        // Âncora vazia antes/depois do texto: o conteúdo está no bloco
        // vizinho (comum em tabelas de notas).
        if (string.IsNullOrWhiteSpace(target.InnerText))
        {
            for (var parent = target.ParentNode; parent != null; parent = parent.ParentNode)
            {
                if (IsNoteContainerNode(parent))
                    return parent;
                if (string.Equals(parent.Name, "body", StringComparison.OrdinalIgnoreCase))
                    break;
            }

            var block = NearestBlock(target);
            if (block != null && IsTightTextBlock(block) &&
                CountTextCharacters(block) > CountTextCharacters(target))
            {
                return block;
            }

            for (var sibling = PreviousElementSibling(target);
                 sibling != null;
                 sibling = PreviousElementSibling(sibling))
            {
                if (IsTightTextBlock(sibling) && CountTextCharacters(sibling) > 0)
                    return sibling;
            }

            for (var sibling = NextElementSibling(target);
                 sibling != null;
                 sibling = NextElementSibling(sibling))
            {
                if (IsTightTextBlock(sibling) && CountTextCharacters(sibling) > 0)
                    return sibling;
            }

            return null;
        }

        return FindNoteBlock(target);
    }

    private static bool IsTightTextBlock(HtmlNode node)
    {
        var name = node.Name.ToLowerInvariant();
        return name is "p" or "li" or "td" or "dd" or "dt" or "tr" or
            "blockquote" or "pre" or "figcaption";
    }

    private static List<HtmlNode> CollectNoteEntryNodes(
        HtmlNode root, HashSet<string> targetIds)
    {
        var candidates = new List<HtmlNode>();

        void Walk(HtmlNode node)
        {
            if (node.NodeType != HtmlNodeType.Element)
                return;

            var name = node.Name.ToLowerInvariant();
            if (name is "script" or "style" or "nav" or "head" or "svg" or
                "noscript" or "template")
            {
                return;
            }

            var id = node.GetAttributeValue("id", "");
            var isTarget = !string.IsNullOrEmpty(id) && targetIds.Contains(id);
            var previous = PreviousElementSibling(node);
            var next = NextElementSibling(node);

            // O alvo pode ser um <a> ou <span> dentro do parágrafo da nota
            // (é o caso do Anti-Édipo). O texto está no bloco que o contém;
            // usar o próprio <a> leria só o número da chamada.
            var isBlock = BlockTags.Contains(name) || name is "ol" or "ul" or "dl";
            if (isTarget && !isBlock)
            {
                var owner = FindNoteEntryForTarget(node);
                if (owner != null &&
                    owner.InnerText.Any(char.IsLetterOrDigit) &&
                    !candidates.Contains(owner))
                {
                    candidates.Add(owner);
                }

                return;
            }

            // Em uma lista de definição, o id fica no <dt> e o texto no
            // <dd> seguinte. O <dt> não vira uma nota sozinho (ficaria só
            // com o número), e o <dd> herda os ids do rótulo.
            var isDefinitionDetails = name == "dd" &&
                previous != null &&
                string.Equals(previous.Name, "dt", StringComparison.OrdinalIgnoreCase) &&
                (IsNoteContainerNode(node.ParentNode) ||
                 LooksLikeNoteId(previous.GetAttributeValue("id", "")));
            var isDefinitionTerm = name == "dt" &&
                next != null &&
                string.Equals(next.Name, "dd", StringComparison.OrdinalIgnoreCase) &&
                (IsNoteContainerNode(node.ParentNode) || LooksLikeNoteId(id));
            if (isDefinitionTerm)
                return;

            if ((isTarget || isDefinitionDetails || IsNoteContainerNode(node)) &&
                node.InnerText.Any(char.IsLetterOrDigit))
            {
                candidates.Add(node);
            }

            foreach (var child in node.ChildNodes)
                Walk(child);
        }

        Walk(root);

        // Fica com os blocos menores: um contêiner que só agrupa notas não
        // deve virar uma nota única.
        var filtered = new List<HtmlNode>();
        foreach (var candidate in candidates)
        {
            var containsOther = candidates.Any(other =>
                !ReferenceEquals(other, candidate) &&
                IsAncestorOf(candidate, other));
            if (!containsOther)
                filtered.Add(candidate);
        }

        return filtered;
    }

    private static HtmlNode? PreviousElementSibling(HtmlNode node)
    {
        for (var sibling = node.PreviousSibling; sibling != null; sibling = sibling.PreviousSibling)
        {
            if (sibling.NodeType == HtmlNodeType.Element)
                return sibling;
        }

        return null;
    }

    private static HtmlNode? NextElementSibling(HtmlNode node)
    {
        for (var sibling = node.NextSibling; sibling != null; sibling = sibling.NextSibling)
        {
            if (sibling.NodeType == HtmlNodeType.Element)
                return sibling;
        }

        return null;
    }

    private static bool IsAncestorOf(HtmlNode ancestor, HtmlNode node)
    {
        for (var current = node.ParentNode; current != null; current = current.ParentNode)
        {
            if (ReferenceEquals(current, ancestor))
                return true;
        }

        return false;
    }

    private static string ExtractNoteText(HtmlNode node)
    {
        var clone = node.CloneNode(true);

        // Em tabelas de notas, a primeira célula costuma ser só o número
        // que liga de volta ao texto; ela não faz parte da nota.
        if (string.Equals(clone.Name, "tr", StringComparison.OrdinalIgnoreCase))
            RemoveNoteLabelCell(clone);

        // O mesmo número pode estar em um link no início do parágrafo.
        RemoveLeadingNoteLabel(clone);

        foreach (var child in clone.DescendantsAndSelf().ToList())
        {
            var name = child.Name.ToLowerInvariant();
            if (name is "script" or "style" or "nav" or "svg" or "head" or
                "noscript" or "template")
            {
                child.Remove();
                continue;
            }

            if (IsBackLink(child))
                child.Remove();
        }

        var text = ExtractTextWithBlocks(clone);
        return TrimNoteText(text);
    }

    private static string TrimNoteText(string text)
    {
        var value = text.Trim();
        while (value.Length > 0 &&
               (char.IsWhiteSpace(value[0]) ||
                value[0] is '-' or '–' or '—' or ':' or ';' or '·' or '•'))
        {
            value = value[1..];
        }

        return value.Trim();
    }

    private static void RemoveNoteLabelCell(HtmlNode row)
    {
        var cells = row.ChildNodes
            .Where(n => n.NodeType == HtmlNodeType.Element &&
                        n.Name is "td" or "th")
            .ToList();

        if (cells.Count < 2)
            return;

        if (IsNoteLabelText(CleanText(cells[0].InnerText)))
            cells[0].Remove();
    }

    private static void RemoveLeadingNoteLabel(HtmlNode root)
    {
        foreach (var node in root.Descendants().ToList())
        {
            if (node.NodeType == HtmlNodeType.Text)
            {
                if (node.InnerText.Any(char.IsLetterOrDigit))
                    break;
                continue;
            }

            if (node.NodeType != HtmlNodeType.Element ||
                !string.Equals(node.Name, "a", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (IsNoteLabelText(CleanText(node.InnerText)))
                node.Remove();
        }
    }

    private static bool IsNoteLabelText(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 12)
            return false;

        if (!value.Any(char.IsDigit) || value.Any(char.IsLetter))
            return false;

        foreach (var ch in value)
        {
            if (char.IsDigit(ch) || char.IsWhiteSpace(ch))
                continue;

            if (ch is '[' or ']' or '(' or ')' or '.' or ',' or '-' or '–' or
                '—' or ':' or ']' or '[' or '*')
            {
                continue;
            }

            // Setas e símbolos de conversão também são rótulos.
            if (char.GetUnicodeCategory(ch) is
                System.Globalization.UnicodeCategory.OtherSymbol or
                System.Globalization.UnicodeCategory.MathSymbol or
                System.Globalization.UnicodeCategory.ModifierSymbol)
            {
                continue;
            }

            return false;
        }

        return true;
    }

    private static string ExtractTextWithBlocks(HtmlNode root)
    {
        var builder = new StringBuilder();

        void Walk(HtmlNode node)
        {
            if (node.NodeType == HtmlNodeType.Text)
            {
                builder.Append(node.InnerText);
                return;
            }

            if (node.NodeType != HtmlNodeType.Element)
                return;

            var name = node.Name.ToLowerInvariant();
            if (name is "script" or "style" or "nav" or "svg" or "head" or
                "noscript" or "template" or "img" or "image" or "audio" or
                "video" or "iframe" or "object")
            {
                return;
            }

            if (IsBackLink(node))
                return;

            var isBlock = BlockTags.Contains(name);
            if (isBlock && builder.Length > 0 && !char.IsWhiteSpace(builder[^1]))
                builder.Append(' ');

            foreach (var child in node.ChildNodes)
                Walk(child);

            if (isBlock && builder.Length > 0 && !char.IsWhiteSpace(builder[^1]))
                builder.Append(' ');
        }

        Walk(root);
        return CleanText(builder.ToString());
    }

    // ============================================================
    // EXTRAÇÃO DE PARÁGRAFOS COM LINKS
    // ============================================================

    private sealed class ParagraphExtractor
    {
        private readonly string _sourceFile;
        private readonly HashSet<string> _noteTargets;
        private readonly IReadOnlyDictionary<HtmlNode, List<string>> _noteEntries;
        private readonly Action<HtmlNode, IReadOnlyList<string>?> _onNoteNode;
        private readonly List<ParagraphInfo> _paragraphs = new();
        private readonly StringBuilder _raw = new();
        private readonly List<RawLinkMark> _rawLinks = new();
        private readonly List<RawLinkMark> _openLinks = new();
        private readonly List<string> _pendingAnchors = new();

        public ParagraphExtractor(
            string sourceFile,
            HashSet<string> noteTargets,
            IReadOnlyDictionary<HtmlNode, List<string>> noteEntries,
            Action<HtmlNode, IReadOnlyList<string>?> onNoteNode)
        {
            _sourceFile = sourceFile;
            _noteTargets = noteTargets;
            _noteEntries = noteEntries;
            _onNoteNode = onNoteNode;
        }

        public List<ParagraphInfo> Extract(HtmlNode body)
        {
            Walk(body);
            Flush();
            return _paragraphs;
        }

        private void Walk(HtmlNode node)
        {
            if (node.NodeType == HtmlNodeType.Text)
            {
                _raw.Append(HtmlEntity.DeEntitize(node.InnerText));
                return;
            }

            if (node.NodeType != HtmlNodeType.Element)
                return;

            var name = node.Name.ToLowerInvariant();
            if (name is "script" or "style" or "nav" or "svg" or "head" or
                "noscript" or "template")
            {
                return;
            }

            if (name is "img" or "image" or "audio" or "video" or "iframe" or
                "object")
            {
                return;
            }

            var isBlock = BlockTags.Contains(name);
            if (isBlock)
                Flush();

            // Bloco de nota localizado antes da extração (inclusive linhas
            // de tabela cujo alvo é uma âncora vazia entre as linhas).
            if (_noteEntries.TryGetValue(node, out var noteAnchors))
            {
                Flush();
                _onNoteNode(node, noteAnchors);
                return;
            }

            if (name is "br" or "hr")
            {
                _raw.Append(' ');
                Flush();
                return;
            }

            if (ShouldSkipAsNote(node))
            {
                Flush();
                _onNoteNode(node, null);
                return;
            }

            var id = node.GetAttributeValue("id", "");
            if (!string.IsNullOrWhiteSpace(id))
                _pendingAnchors.Add(id);

            if (name == "a")
            {
                var anchorName = node.GetAttributeValue("name", "");
                if (!string.IsNullOrWhiteSpace(anchorName))
                    _pendingAnchors.Add(anchorName);

                var href = HtmlEntity.DeEntitize(
                    node.GetAttributeValue("href", "")).Trim();
                if (!string.IsNullOrWhiteSpace(href))
                {
                    var mark = new RawLinkMark
                    {
                        Start = _raw.Length,
                        Href = href,
                        IsNoteref = IsNoteref(node)
                    };
                    _rawLinks.Add(mark);
                    _openLinks.Add(mark);
                }
            }

            foreach (var child in node.ChildNodes)
                Walk(child);

            if (name == "a" && _openLinks.Count > 0)
            {
                var mark = _openLinks[^1];
                mark.End = _raw.Length;
                _openLinks.RemoveAt(_openLinks.Count - 1);
            }

            if (isBlock)
                Flush();
        }

        private bool ShouldSkipAsNote(HtmlNode node)
        {
            var id = node.GetAttributeValue("id", "");
            if (!string.IsNullOrEmpty(id) && _noteTargets.Contains(id))
                return true;

            if (!IsNoteContainerNode(node))
                return false;

            if (HasExplicitNoteType(node))
                return true;

            foreach (var descendant in SelfAndDescendants(node))
            {
                var descendantId = descendant.GetAttributeValue("id", "");
                if (!string.IsNullOrEmpty(descendantId) &&
                    _noteTargets.Contains(descendantId))
                {
                    return true;
                }
            }

            return false;
        }

        private void Flush()
        {
            var raw = _raw.ToString();
            _raw.Clear();

            var rawLinks = _rawLinks.ToList();
            _rawLinks.Clear();
            _openLinks.Clear();

            if (string.IsNullOrWhiteSpace(raw))
                return;

            var (clean, map) = NormalizeWithMap(raw);
            if (clean.Length == 0)
                return;

            var links = new List<TextLink>();
            foreach (var mark in rawLinks)
            {
                var start = mark.Start < map.Length
                    ? map[mark.Start]
                    : clean.Length;
                var end = mark.End >= 0 && mark.End < map.Length
                    ? map[mark.End]
                    : clean.Length;

                if (start < 0 || start >= clean.Length || end <= start)
                    continue;

                while (start < end && char.IsWhiteSpace(clean[start]))
                    start++;
                while (end > start && char.IsWhiteSpace(clean[end - 1]))
                    end--;

                if (end <= start)
                    continue;

                var external = IsExternalHref(mark.Href);
                var targetFile = external
                    ? string.Empty
                    : ResolvePath(_sourceFile, mark.Href);
                links.Add(new TextLink
                {
                    Start = start,
                    Length = end - start,
                    Text = clean.Substring(start, end - start),
                    Href = mark.Href,
                    IsExternal = external,
                    IsNoteref = mark.IsNoteref,
                    TargetFile = targetFile,
                    TargetAnchor = external ? string.Empty : ExtractAnchor(mark.Href)
                });
            }

            links.Sort((a, b) => a.Start.CompareTo(b.Start));

            if (!clean.Any(char.IsLetterOrDigit) && links.Count == 0)
                return;

            var anchors = _pendingAnchors
                .Where(a => !string.IsNullOrWhiteSpace(a))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            _pendingAnchors.Clear();

            AddParagraphPieces(clean, links, anchors);
        }

        private void AddParagraphPieces(
            string text, List<TextLink> links, List<string> anchors)
        {
            var pieces = SplitLongParagraph(text).ToList();
            var searchStart = 0;

            for (var pieceIndex = 0; pieceIndex < pieces.Count; pieceIndex++)
            {
                var piece = pieces[pieceIndex];
                var start = text.IndexOf(piece, searchStart, StringComparison.Ordinal);
                if (start < 0)
                    start = searchStart;
                var end = start + piece.Length;
                searchStart = end;

                var pieceLinks = new List<TextLink>();
                foreach (var link in links)
                {
                    var linkStart = Math.Max(link.Start, start);
                    var linkEnd = Math.Min(link.End, end);
                    if (linkEnd <= linkStart)
                        continue;

                    pieceLinks.Add(new TextLink
                    {
                        Start = linkStart - start,
                        Length = linkEnd - linkStart,
                        Text = text.Substring(linkStart, linkEnd - linkStart),
                        Href = link.Href,
                        TargetFile = link.TargetFile,
                        TargetAnchor = link.TargetAnchor,
                        IsExternal = link.IsExternal,
                        IsNoteref = link.IsNoteref
                    });
                }

                _paragraphs.Add(new ParagraphInfo
                {
                    Text = piece,
                    Links = pieceLinks,
                    Anchors = pieceIndex == 0
                        ? new List<string>(anchors)
                        : new List<string>()
                });
            }
        }

        private static (string Text, int[] Map) NormalizeWithMap(string raw)
        {
            var builder = new StringBuilder(raw.Length);
            var map = new int[raw.Length + 1];
            var pendingSpace = false;

            for (var i = 0; i < raw.Length; i++)
            {
                var ch = raw[i];
                map[i] = builder.Length;

                if (ch == '\u00A0')
                    ch = ' ';
                if (ch is '\u00AD' or '\u200B' or '\u200C' or '\u200D' or '\uFEFF')
                    continue;

                if (char.IsWhiteSpace(ch))
                {
                    if (builder.Length > 0)
                        pendingSpace = true;
                    continue;
                }

                if (pendingSpace)
                {
                    builder.Append(' ');
                    pendingSpace = false;
                    map[i] = builder.Length;
                }

                builder.Append(ch);
            }

            map[raw.Length] = builder.Length;
            var text = builder.ToString().TrimEnd();
            for (var i = 0; i < map.Length; i++)
                map[i] = Math.Min(map[i], text.Length);

            return (text, map);
        }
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

    private static List<string> ExtractPlainParagraphs(HtmlNode body)
    {
        var paragraphs = new List<string>();
        var buffer = new StringBuilder();

        void Flush()
        {
            var text = CleanText(buffer.ToString());
            buffer.Clear();

            if (text.Length == 0)
                return;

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
            if (name is "script" or "style" or "nav" or "svg" or "head" or
                "noscript" or "template")
            {
                return;
            }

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

    internal static string CleanText(string? value)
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

    // ============================================================
    // IDIOMA
    // ============================================================

    private static readonly Dictionary<string, string> Iso639Map =
        new(StringComparer.OrdinalIgnoreCase)
    {
        ["eng"] = "en", ["por"] = "pt", ["spa"] = "es", ["fra"] = "fr", ["fre"] = "fr",
        ["deu"] = "de", ["ger"] = "de", ["ita"] = "it", ["ara"] = "ar", ["hin"] = "hi",
        ["zho"] = "zh", ["chi"] = "zh", ["jpn"] = "ja", ["kor"] = "ko", ["rus"] = "ru"
    };

    internal static string NormalizeLanguage(string? language)
    {
        if (string.IsNullOrWhiteSpace(language))
            return string.Empty;

        var code = language.Trim().Replace('_', '-').Split('-')[0].ToLowerInvariant();

        // Alguns EPUBs usam o código ISO 639-2 de três letras ("eng", "por").
        if (Iso639Map.TryGetValue(code, out var twoLetter))
            return twoLetter;

        return code == "jp" ? "ja" : code;
    }

    private static IEnumerable<string> Tokenize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            yield break;

        var token = new StringBuilder();
        foreach (var ch in value)
        {
            if (char.IsLetterOrDigit(ch))
            {
                token.Append(char.ToLowerInvariant(ch));
                continue;
            }

            if (token.Length > 0)
            {
                yield return token.ToString();
                token.Clear();
            }
        }

        if (token.Length > 0)
            yield return token.ToString();
    }

    private static List<int> ExtractNumbers(string? value)
    {
        var numbers = new List<int>();
        if (string.IsNullOrWhiteSpace(value))
            return numbers;

        var digits = new StringBuilder();
        foreach (var ch in value)
        {
            if (char.IsDigit(ch))
            {
                digits.Append(ch);
                continue;
            }

            if (digits.Length > 0)
            {
                if (int.TryParse(digits.ToString(), out var number))
                    numbers.Add(number);
                digits.Clear();
            }
        }

        if (digits.Length > 0 && int.TryParse(digits.ToString(), out var last))
            numbers.Add(last);

        if (numbers.Count > 0)
            return numbers;

        // Títulos com numeral romano ("Canto XI").
        foreach (var token in Tokenize(value))
        {
            if (token.Length == 0 || token.Any(c => "ivxlcdm".IndexOf(c) < 0))
                continue;

            var roman = RomanToNumber(token);
            if (roman > 0)
                numbers.Add(roman);
        }

        return numbers;
    }

    private static int RomanToNumber(string value)
    {
        var total = 0;
        var previous = 0;
        for (var i = value.Length - 1; i >= 0; i--)
        {
            var current = value[i] switch
            {
                'i' => 1,
                'v' => 5,
                'x' => 10,
                'l' => 50,
                'c' => 100,
                'd' => 500,
                'm' => 1000,
                _ => 0
            };

            if (current == 0)
                return 0;

            if (current < previous)
                total -= current;
            else
            {
                total += current;
                previous = current;
            }
        }

        return total is > 0 and < 4000 ? total : 0;
    }

    // ============================================================
    // CONSULTAS DE LEITURA
    // ============================================================

    public Chapter? GetCurrentChapter() => GetChapterAt(GlobalIndex);

    public Chapter? GetChapterAt(int index)
    {
        foreach (var chapter in Chapters)
        {
            if (chapter.GlobalStart <= index && index <= chapter.GlobalEnd)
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

    /// <summary>
    /// Monta a fala de um parágrafo. Quando há uma nota, o texto é cortado
    /// no ponto do link: fala-se o trecho anterior, a nota e o restante da
    /// frase, sem perder a posição. No fim do capítulo, eventuais notas de
    /// fim são lidas em seguida.
    /// </summary>
    public List<SpeechSegment> GetSpeechSegments(int index)
    {
        var segments = new List<SpeechSegment>();
        if (index < 0 || index >= AllParagraphDetails.Count)
            return segments;

        var paragraph = AllParagraphDetails[index];
        var text = paragraph.Text;
        var cursor = 0;
        var noteLinks = paragraph.Links
            .Where(l => l.IsNote && !string.IsNullOrWhiteSpace(l.NoteText))
            .OrderBy(l => l.Start)
            .ToList();

        foreach (var link in noteLinks)
        {
            var start = Math.Clamp(link.Start, 0, text.Length);
            var end = Math.Clamp(link.End, start, text.Length);
            if (start < cursor)
                continue;

            if (start > cursor)
                AddText(segments, text[cursor..start], cursor);

            if (end > start)
                AddText(segments, text[start..end], start);

            segments.Add(new SpeechSegment
            {
                Text = link.NoteText!.Trim(),
                IsNote = true
            });

            cursor = end;
        }

        if (cursor < text.Length)
            AddText(segments, text[cursor..], cursor);

        if (segments.Count == 0 && !string.IsNullOrWhiteSpace(text))
            AddText(segments, text, 0);

        var chapter = GetChapterAt(index);
        if (chapter != null && index == chapter.GlobalEnd && chapter.EndNotes.Count > 0)
        {
            foreach (var note in chapter.EndNotes)
            {
                if (string.IsNullOrWhiteSpace(note))
                    continue;

                segments.Add(new SpeechSegment
                {
                    Text = note,
                    IsNote = false
                });
            }
        }

        return segments;
    }

    private static void AddText(List<SpeechSegment> segments, string text, int sourceStart)
    {
        if (string.IsNullOrWhiteSpace(text))
            return;

        var start = 0;
        while (start < text.Length && char.IsWhiteSpace(text[start]))
            start++;

        var end = text.Length;
        while (end > start && char.IsWhiteSpace(text[end - 1]))
            end--;

        if (end <= start)
            return;

        segments.Add(new SpeechSegment
        {
            Text = text[start..end],
            SourceStart = sourceStart + start,
            SourceLength = end - start
        });
    }

    /// <summary>
    /// Converte uma posição salva antes de as notas saírem do fluxo normal.
    /// A proporção mantém o ouvinte perto do mesmo ponto mesmo quando o
    /// número de parágrafos muda entre versões.
    /// </summary>
    public int MapLegacyIndex(int legacyIndex, int legacyTotal)
    {
        var total = AllParagraphs.Count;
        if (total == 0)
            return 0;

        if (legacyTotal <= 0 || legacyTotal == total)
            return Math.Clamp(legacyIndex, 0, total - 1);

        var ratio = Math.Clamp(legacyIndex, 0, legacyTotal - 1) / (double)legacyTotal;
        return Math.Clamp((int)Math.Floor(ratio * total), 0, total - 1);
    }

    /// <summary>
    /// Localiza o parágrafo de um marcador antigo pela prévia do texto.
    /// É mais preciso que a proporção quando o texto não mudou.
    /// Devolve -1 quando a prévia é curta demais ou não foi encontrada.
    /// </summary>
    public int FindParagraphByPreview(string? preview, int hintIndex)
    {
        var total = AllParagraphs.Count;
        if (total == 0)
            return -1;

        var sample = NormalizePreview(preview);
        if (sample.Length < 8)
            return -1;

        var hint = Math.Clamp(hintIndex, 0, total - 1);
        for (var radius = 0; radius < total; radius++)
        {
            var before = hint - radius;
            if (before >= 0 && MatchesPreview(AllParagraphs[before], sample))
                return before;

            if (radius == 0)
                continue;

            var after = hint + radius;
            if (after < total && MatchesPreview(AllParagraphs[after], sample))
                return after;

            if (before < 0 && after >= total)
                break;
        }

        return -1;
    }

    private static bool MatchesPreview(string paragraph, string sample)
    {
        if (string.IsNullOrEmpty(paragraph))
            return false;

        var start = 0;
        while (start < paragraph.Length && char.IsWhiteSpace(paragraph[start]))
            start++;

        return paragraph.AsSpan(start).StartsWith(sample.AsSpan(), StringComparison.Ordinal);
    }

    private static string NormalizePreview(string? preview)
    {
        if (string.IsNullOrWhiteSpace(preview))
            return string.Empty;

        var value = HtmlEntity.DeEntitize(preview)
            .Replace('\u00A0', ' ')
            .Replace("\u00AD", string.Empty)
            .Replace("\u200B", string.Empty);

        value = WhitespaceRegex.Replace(value, " ").Trim();
        return value.TrimEnd('…').TrimEnd('.', '…').TrimEnd();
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
