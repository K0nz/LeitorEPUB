using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using HtmlAgilityPack;

namespace LeitorEPUB.Services;

/// <summary>
/// Lê livros MOBI (MOBI 6 / PalmDOC) e AZW3 (KF8) sem DRM. O texto é
/// reconstruído (incluindo índices SKEL/FRAG do KF8) e entregue ao mesmo
/// pipeline de capítulos, notas e links usado por EPUB, HTML e Markdown.
/// Parte do parser de contêiner/compactação foi adaptada do projeto Filee
/// (MIT, https://github.com/KnifeLemon/Filee); veja THIRD-PARTY-NOTICES.md.
/// </summary>
public static class MobiBookLoader
{
    private const long MaxTextBytes = 256L * 1024 * 1024;
    private const long MinTextBytes = 16L * 1024 * 1024;
    private const int MaxTextRatio = 64;

    private static readonly HashSet<string> MobiExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mobi", ".azw3", ".azw", ".prc"
    };

    // Elementos de bloco em que um alvo filepos pode começar: o marcador
    // entra logo depois da tag de abertura, dentro do bloco, para que o
    // pipeline saiba que o texto seguinte pertence a esse alvo (notas etc.).
    private static readonly HashSet<string> FilePosBlockTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "p", "div", "h1", "h2", "h3", "h4", "h5", "h6", "li", "td", "th",
        "dt", "dd", "blockquote", "aside", "section", "article", "main",
        "header", "footer", "figure", "figcaption", "pre", "table", "ol",
        "ul", "dl"
    };

    private static readonly Regex FilePosRegex = new(
        @"\bfilepos\s*=\s*['""]?0*(\d{1,12})['""]?",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex RecIndexRegex = new(
        @"\b(?:hi|lo)?recindex\s*=\s*['""]?(\d{1,9})['""]?",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex KindlePosRegex = new(
        @"kindle:pos:fid:([0-9A-Va-v]{4}):off:([0-9A-Va-v]{10})",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex KindleEmbedRegex = new(
        @"kindle:embed:([0-9A-Va-v]{4})(?:\?mime=[^'""\)\s]*)?",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex KindleFlowRegex = new(
        @"kindle:flow:([0-9A-Va-v]{4})(?:\?mime=([^'""\)\s]*))?",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex AidRegex = new(
        @"\said\s*=\s*['""]([^'""]+)['""]",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex IdAttributeRegex = new(
        @"^<[^>]*\s(?:id|name)\s*=\s*['""]([^'""]*)['""]",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex AidAttributeRegex = new(
        @"^<[^>]+\said\s*=\s*['""]([^'""]+)['""]",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex SelectorAidRegex = new(
        @"@aid=['""]([^'""]+)['""]",
        RegexOptions.Compiled);

    private static readonly Regex PartHrefRegex = new(
        @"^part(\d{4})\.xhtml(?:#(.+))?$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    static MobiBookLoader()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static bool IsMobiFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        if (MobiExtensions.Contains(Path.GetExtension(path)))
            return true;

        // KFX e Topaz não têm extensão MOBI, mas merecem a mensagem própria
        // de formato incompatível em vez do erro genérico do leitor de EPUB.
        try
        {
            if (!File.Exists(path))
                return false;

            Span<byte> header = stackalloc byte[8];
            using var stream = File.OpenRead(path);
            var read = stream.Read(header);
            return (read >= 4 && header[..4].SequenceEqual("CONT"u8)) ||
                   (read >= 7 && header[0] == 0xEA &&
                    header[1..7].SequenceEqual("DRMION"u8)) ||
                   (read >= 3 && header[..3].SequenceEqual("TPZ"u8));
        }
        catch
        {
            return false;
        }
    }

    public static HtmlBook Load(string filePath)
    {
        var data = File.ReadAllBytes(filePath);
        if (data.Length == 0)
            throw new InvalidDataException("O arquivo MOBI/AZW3 está vazio.");

        if (IsKfx(data))
        {
            throw new InvalidDataException(
                "Este arquivo está no formato KFX, que não é compatível. " +
                "Baixe o livro como MOBI ou AZW3.");
        }

        if (data.AsSpan().StartsWith("TPZ"u8))
        {
            throw new InvalidDataException(
                "Este arquivo está no formato Topaz, que não é compatível com MOBI ou AZW3.");
        }

        if (data.Length < 78)
            throw new InvalidDataException("Este arquivo não é um livro MOBI ou AZW3 válido.");

        var typeCreator = Encoding.ASCII.GetString(data, 60, 8);
        if (typeCreator is not ("BOOKMOBI" or "TEXtREAd"))
            throw new InvalidDataException("Este arquivo não é um livro MOBI ou AZW3 válido.");

        var database = PalmDatabase.Open(data);
        if (database.TypeCreator == "TEXtREAd")
            return LoadPalmDoc(database, filePath);

        var mainHeader = MobiHeader.Parse(database, 0);
        ThrowIfDrm(mainHeader);

        var activeHeader = mainHeader;
        var kf8Start = 0;
        var useKf8 = mainHeader.Version >= 8;
        if (!useKf8 &&
            mainHeader.Kf8Boundary is { } boundary &&
            boundary > 0 &&
            boundary < database.Count)
        {
            var candidate = MobiHeader.Parse(database, boundary);
            if (candidate.Version >= 8)
            {
                ThrowIfDrm(candidate);
                activeHeader = candidate;
                kf8Start = boundary;
                useKf8 = true;
            }
        }

        var metadata = mainHeader.Metadata(database.Name);
        long firstImage;
        int? coverOffset;
        if (useKf8)
        {
            // Em arquivos combinados MOBI 6 + KF8 as imagens ficam na parte
            // MOBI 6, numeradas pelo cabeçalho principal.
            firstImage = kf8Start > 0 && mainHeader.FirstImage >= 0
                ? mainHeader.FirstImage
                : activeHeader.FirstImage;
            coverOffset = kf8Start > 0
                ? mainHeader.CoverOffset ?? activeHeader.CoverOffset
                : activeHeader.CoverOffset;
        }
        else
        {
            firstImage = mainHeader.FirstImage;
            coverOffset = mainHeader.CoverOffset;
        }

        var html = useKf8
            ? BuildKf8Html(database, activeHeader, kf8Start, firstImage)
            : BuildMobi6Html(database, mainHeader, firstImage);
        var cover = GetCover(database, firstImage, coverOffset);

        var title = EpubService.CleanText(metadata.Title);
        if (string.IsNullOrWhiteSpace(title))
            title = Path.GetFileNameWithoutExtension(filePath);
        var author = EpubService.CleanText(metadata.Author);
        var language = metadata.Language.Trim();

        return HtmlBookLoader.LoadFromHtml(
            html, filePath, "MOBI/AZW3", title, author, language, cover);
    }

    private static bool IsKfx(byte[] data)
    {
        if (data.Length >= 4 && data.AsSpan(0, 4).SequenceEqual("CONT"u8))
            return true;

        return data.Length >= 7 &&
               data[0] == 0xEA &&
               data.AsSpan(1, 6).SequenceEqual("DRMION"u8);
    }

    private static void ThrowIfDrm(MobiHeader header)
    {
        if (header.Encryption != 0)
        {
            throw new BookOpenException(
                "open_drm_error",
                "Este livro MOBI/AZW3 está protegido por DRM e não pode ser aberto.");
        }
    }

    private static HtmlBook LoadPalmDoc(PalmDatabase database, string filePath)
    {
        var text = DecodeText(PalmDocText(database)).TrimStart('\uFEFF');
        if (string.IsNullOrWhiteSpace(text))
            throw new InvalidDataException("O arquivo MOBI/AZW3 está vazio.");

        var title = EpubService.CleanText(database.Name.Replace('_', ' '));
        if (string.IsNullOrWhiteSpace(title))
            title = Path.GetFileNameWithoutExtension(filePath);

        var html = PlainTextToHtml(text, title);
        return HtmlBookLoader.LoadFromHtml(html, filePath, "MOBI/AZW3", title);
    }

    private static string PlainTextToHtml(string text, string title)
    {
        var builder = new StringBuilder();
        builder.Append("<!DOCTYPE html><html><head><meta charset=\"utf-8\" /><title>")
            .Append(WebUtility.HtmlEncode(title))
            .Append("</title></head><body>");

        var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        foreach (var block in Regex.Split(normalized, @"\n\s*\n"))
        {
            var paragraph = block.Trim();
            if (paragraph.Length == 0)
                continue;

            builder.Append("<p>")
                .Append(WebUtility.HtmlEncode(paragraph).Replace("\n", "<br />"))
                .Append("</p>");
        }

        builder.Append("</body></html>");
        return builder.ToString();
    }

    // ============================================================
    // TEXTO E COMPACTAÇÃO
    // ============================================================

    private static long TextLimit(PalmDatabase database) =>
        Math.Min(MaxTextBytes, Math.Max(MinTextBytes, (long)MaxTextRatio * database.Length));

    private static void CheckTextSize(long length, long limit)
    {
        if (length > limit)
        {
            throw new InvalidDataException(
                $"O texto do livro excede o limite de {limit / (1024 * 1024)} MB.");
        }
    }

    private static byte[] Text(PalmDatabase database, MobiHeader header, int start)
    {
        var limit = TextLimit(database);
        Func<ReadOnlySpan<byte>, byte[]> decompress = header.Compression switch
        {
            1 => static data => data.ToArray(),
            2 => PalmDocCompression.Decompress,
            17480 => HuffCdicReader(database, header, start, limit).Decompress,
            var other => throw new InvalidDataException(
                $"O livro usa uma compressão MOBI desconhecida ({other}).")
        };

        using var text = new MemoryStream();
        for (var i = 1; i <= header.TextRecords; i++)
        {
            var record = database.Record(start + i);
            var trailing = TrailingSize(record, header.ExtraFlags);
            var size = Math.Max(0, record.Length - trailing);
            text.Write(decompress(record[..size]));
            CheckTextSize(text.Length, limit);
        }

        var bytes = text.ToArray();
        return header.TextLength > 0 && header.TextLength < bytes.Length
            ? bytes[..(int)header.TextLength]
            : bytes;
    }

    private static HuffCdic HuffCdicReader(
        PalmDatabase database, MobiHeader header, int start, long limit)
    {
        var huffIndex = start + header.HuffRecord;
        if (header.HuffRecord <= 0 || huffIndex >= database.Count)
        {
            throw new InvalidDataException(
                "A tabela de compressão HUFF do livro está danificada.");
        }

        var cdics = new List<byte[]>();
        var count = Math.Max(0, header.HuffCount - 1);
        for (var i = 0; i < count; i++)
            cdics.Add(database.RecordArray(huffIndex + 1 + i));

        return new HuffCdic(database.Record(huffIndex), cdics, limit);
    }

    internal static int TrailingSize(ReadOnlySpan<byte> record, int flags)
    {
        long size = 0;
        for (var bits = flags >> 1; bits != 0; bits >>= 1)
        {
            if ((bits & 1) == 0)
                continue;

            long value = 0;
            var shift = 0;
            for (long p = record.Length - size - 1; p >= 0; p--)
            {
                if (p >= record.Length)
                    continue;
                var b = record[(int)p];
                value |= (long)(b & 0x7F) << shift;
                shift += 7;
                if ((b & 0x80) != 0 || shift >= 28 || p == 0)
                    break;
            }

            size += value;
            if (size >= record.Length)
                return record.Length;
        }

        if ((flags & 1) != 0)
        {
            var position = record.Length - size - 1;
            if (position >= 0 && position < record.Length)
                size += (record[(int)position] & 0x3) + 1;
        }

        return (int)Math.Clamp(size, 0, record.Length);
    }

    private static byte[] PalmDocText(PalmDatabase database)
    {
        var header = database.Record(0);
        var compression = PalmDatabase.U16(header, 0);
        var records = PalmDatabase.U16(header, 8);
        using var text = new MemoryStream();
        var limit = TextLimit(database);
        for (var i = 1; i <= records && i < database.Count; i++)
        {
            var record = database.Record(i);
            text.Write(compression == 2
                ? PalmDocCompression.Decompress(record)
                : record.ToArray());
            CheckTextSize(text.Length, limit);
        }

        return text.ToArray();
    }

    private static string DecodeText(byte[] bytes)
    {
        try
        {
            return new UTF8Encoding(false, true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.GetEncoding(1252).GetString(bytes);
        }
    }

    private static Encoding HeaderEncoding(int codepage)
    {
        if (codepage == 65001)
            return new UTF8Encoding(false);

        try
        {
            return Encoding.GetEncoding(codepage is 0 ? 1252 : codepage);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return Encoding.GetEncoding(1252);
        }
    }

    // ============================================================
    // MOBI 6
    // ============================================================

    private static string BuildMobi6Html(
        PalmDatabase database, MobiHeader header, long firstImage)
    {
        // Latin-1 mantém um caractere por byte, então os filepos (offsets em
        // bytes) continuam indexando a string diretamente.
        var bytes = Text(database, header, 0);
        var raw = Encoding.Latin1.GetString(bytes);
        var matches = FilePosRegex.Matches(raw);
        var seen = new HashSet<long>();
        var positions = new List<long>();
        foreach (Match match in matches)
        {
            if (!long.TryParse(
                    match.Groups[1].Value,
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var position))
            {
                continue;
            }

            if (position <= raw.Length && seen.Add(position))
                positions.Add(position);
        }

        positions.Sort(static (left, right) => right.CompareTo(left));

        var builder = new StringBuilder(raw);
        foreach (var position in positions)
        {
            var at = FilePosInsertionPoint(raw, (int)position);
            builder.Insert(
                at,
                $"<a id=\"filepos{position.ToString(CultureInfo.InvariantCulture)}\"></a>");
        }

        var html = FilePosRegex.Replace(builder.ToString(), match =>
        {
            var value = long.Parse(
                match.Groups[1].Value, CultureInfo.InvariantCulture);
            return $"href=\"#filepos{value.ToString(CultureInfo.InvariantCulture)}\"";
        });

        html = RecIndexRegex.Replace(html, match =>
        {
            if (!int.TryParse(
                    match.Groups[1].Value,
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var index))
            {
                return string.Empty;
            }

            var name = ImageName(database, firstImage, index - 1);
            return name == null ? string.Empty : $"src=\"{name}\"";
        });

        var encoding = HeaderEncoding(header.Codepage);
        var decoded = encoding.GetString(Encoding.Latin1.GetBytes(html));
        if (decoded.IndexOf("<html", StringComparison.OrdinalIgnoreCase) >= 0 ||
            decoded.IndexOf("<body", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            return decoded;
        }

        return "<!DOCTYPE html><html><head><meta charset=\"utf-8\" /></head><body>" +
               decoded +
               "</body></html>";
    }

    // ============================================================
    // KF8 / AZW3
    // ============================================================

    private sealed record AssembledPart(byte[] Text, long Start);

    private static string BuildKf8Html(
        PalmDatabase database, MobiHeader header, int start, long firstImage)
    {
        var text = Text(database, header, start);
        var flows = ReadFlows(database, header, start, text);
        var markup = flows.Count > 0 ? flows[0] : text;

        var strings = new Dictionary<long, string>();
        var skeletons = header.Skeleton >= 0
            ? MobiIndex.Read(database, start + (int)header.Skeleton, strings)
            : new List<MobiIndexEntry>();
        var fragments = header.Fragment >= 0
            ? MobiIndex.Read(database, start + (int)header.Fragment, strings)
            : new List<MobiIndexEntry>();
        var parts = Assemble(markup, skeletons, fragments, strings);

        // Trabalha em Latin-1: posições em kindle:pos são offsets de bytes.
        var texts = parts.Select(part => Encoding.Latin1.GetString(part.Text)).ToList();
        var insertPositions = fragments
            .Select(fragment => long.TryParse(
                fragment.Key,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var position)
                ? position
                : 0)
            .ToList();
        var linkedAids = new HashSet<string>(StringComparer.Ordinal);

        string Resolve(Match match)
        {
            if (!TryBase32(match.Groups[1].Value, out var rawFragment))
                return PartName(0);

            var fragmentIndex = (int)Math.Min(rawFragment, int.MaxValue);
            var basePosition = fragmentIndex < insertPositions.Count
                ? insertPositions[fragmentIndex]
                : 0;
            if (!TryBase32(match.Groups[2].Value, out var offset))
                return PartName(0);

            var position = basePosition + offset;
            var partIndex = parts.FindIndex(part =>
                position >= part.Start &&
                position < part.Start + part.Text.Length);
            if (partIndex < 0)
                return PartName(0);

            var id = IdBefore(
                texts[partIndex],
                (int)Math.Clamp(
                    position - parts[partIndex].Start, 0, texts[partIndex].Length),
                linkedAids);
            return id.Length > 0
                ? $"{PartName(partIndex)}#{id}"
                : PartName(partIndex);
        }

        for (var i = 0; i < texts.Count; i++)
        {
            var xhtml = KindlePosRegex.Replace(texts[i], Resolve);
            xhtml = KindleEmbedRegex.Replace(xhtml, match =>
            {
                if (!TryBase32(match.Groups[1].Value, out var rawIndex))
                    return "missing";
                var index = (int)Math.Min(rawIndex, int.MaxValue) - 1;
                return ImageName(database, firstImage, index) ?? "missing";
            });
            xhtml = KindleFlowRegex.Replace(xhtml, match =>
            {
                if (!TryBase32(match.Groups[1].Value, out var rawIndex))
                    return "missing";
                var flowIndex = (int)Math.Min(rawIndex, int.MaxValue);
                return FlowName(flows, flowIndex, match.Groups[2].Value);
            });
            texts[i] = xhtml;
        }

        if (linkedAids.Count > 0)
        {
            for (var i = 0; i < texts.Count; i++)
            {
                texts[i] = AidRegex.Replace(
                    texts[i],
                    match => linkedAids.Contains(match.Groups[1].Value)
                        ? $"{match.Value} id=\"aid-{match.Groups[1].Value}\""
                        : match.Value);
            }
        }

        var combined = new StringBuilder();
        combined.Append("<!DOCTYPE html><html><head><meta charset=\"utf-8\" /></head><body>");
        for (var i = 0; i < texts.Count; i++)
        {
            var xhtml = Encoding.UTF8.GetString(Encoding.Latin1.GetBytes(texts[i]))
                .TrimStart('\uFEFF');
            combined.Append(BuildPartFragment(xhtml, i, texts.Count));
        }

        combined.Append("</body></html>");
        return combined.ToString();
    }

    private static List<byte[]> ReadFlows(
        PalmDatabase database, MobiHeader header, int start, byte[] text)
    {
        var flows = new List<byte[]>();
        if (header.Fdst >= 0 && start + header.Fdst < database.Count)
        {
            var fdst = database.Record(start + (int)header.Fdst);
            if (fdst.Length >= 12 && fdst[..4].SequenceEqual("FDST"u8))
            {
                var tableOffset = PalmDatabase.U32(fdst, 4);
                var count = PalmDatabase.U32(fdst, 8);
                if (tableOffset >= 0 &&
                    count > 0 &&
                    count < 4096 &&
                    tableOffset + count * 8 <= fdst.Length)
                {
                    for (var i = 0; i < count; i++)
                    {
                        var entry = (int)tableOffset + i * 8;
                        var from = (int)Math.Clamp(
                            PalmDatabase.U32(fdst, entry), 0, (long)text.Length);
                        var to = (int)Math.Clamp(
                            PalmDatabase.U32(fdst, entry + 4), from, (long)text.Length);
                        flows.Add(text[from..to]);
                    }
                }
            }
        }

        if (flows.Count == 0)
            flows.Add(text);
        return flows;
    }

    private static string BuildPartFragment(string xhtml, int partIndex, int partCount)
    {
        var document = new HtmlDocument { OptionFixNestedTags = true };
        document.LoadHtml(xhtml);
        var body = document.DocumentNode.SelectSingleNode("//body");
        var container = body ?? document.DocumentNode;

        foreach (var node in container.DescendantsAndSelf().ToList())
        {
            if (node.NodeType != HtmlNodeType.Element)
                continue;

            var id = node.GetAttributeValue("id", "");
            if (!string.IsNullOrEmpty(id))
                node.SetAttributeValue("id", PartAnchor(partIndex, id));

            if (string.Equals(node.Name, "a", StringComparison.OrdinalIgnoreCase))
            {
                var name = node.GetAttributeValue("name", "");
                if (!string.IsNullOrEmpty(name))
                    node.SetAttributeValue("name", PartAnchor(partIndex, name));
            }
        }

        foreach (var anchor in container.Descendants("a").ToList())
        {
            var href = HtmlEntity.DeEntitize(anchor.GetAttributeValue("href", "")).Trim();
            if (href.Length == 0)
                continue;

            if (href[0] == '#')
            {
                if (href.Length > 1)
                    anchor.SetAttributeValue("href", "#" + PartAnchor(partIndex, href[1..]));
                continue;
            }

            var match = PartHrefRegex.Match(href);
            if (!match.Success ||
                !int.TryParse(
                    match.Groups[1].Value,
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var targetPart) ||
                targetPart < 0 ||
                targetPart >= partCount)
            {
                continue;
            }

            var targetAnchor = match.Groups[2].Success
                ? PartAnchor(targetPart, match.Groups[2].Value)
                : PartMarker(targetPart);
            anchor.SetAttributeValue("href", "#" + targetAnchor);
        }

        var marker = document.CreateElement("a");
        marker.SetAttributeValue("id", PartMarker(partIndex));
        container.PrependChild(marker);

        return container.InnerHtml;
    }

    private static string PartMarker(int index) =>
        "p" + index.ToString(CultureInfo.InvariantCulture);

    private static string PartAnchor(int partIndex, string anchor) =>
        PartMarker(partIndex) + "-" + anchor;

    private static string PartName(int index) => $"part{index:0000}.xhtml";

    private static List<AssembledPart> Assemble(
        byte[] markup,
        List<MobiIndexEntry> skeletons,
        List<MobiIndexEntry> fragments,
        Dictionary<long, string> strings)
    {
        if (skeletons.Count == 0)
            return [new AssembledPart(markup, 0)];

        var parts = new List<AssembledPart>();
        var nextFragment = 0;
        foreach (var skeleton in skeletons)
        {
            var rawStart = skeleton.Tag(6, 0);
            var skeletonStart = (int)Math.Clamp(
                rawStart < 0 ? 0 : rawStart, 0, markup.Length);
            var rawLength = skeleton.Tag(6, 1);
            var skeletonLength = (int)Math.Clamp(
                rawLength < 0 ? 0 : rawLength, 0, markup.Length - skeletonStart);
            var part = new List<byte>(
                markup.AsSpan(skeletonStart, skeletonLength).ToArray());
            var position = skeletonStart + skeletonLength;
            var count = Math.Max(0, skeleton.Tag(1));
            for (var i = 0; i < count && nextFragment < fragments.Count; i++, nextFragment++)
            {
                var fragment = fragments[nextFragment];
                var fragmentLength = (int)Math.Clamp(
                    Math.Max(0, fragment.Tag(6, 1)),
                    0,
                    Math.Max(0, markup.Length - position));
                var slice = markup.AsSpan(position, fragmentLength).ToArray();
                position += fragmentLength;
                var insertKey = long.TryParse(
                    fragment.Key,
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var parsed)
                    ? parsed
                    : 0;
                var insert = (int)Math.Clamp(insertKey - skeletonStart, 0, part.Count);
                if (InsideTag(part, insert))
                {
                    insert = AfterAidTag(
                                 part,
                                 strings.GetValueOrDefault(fragment.Tag(2), ""))
                             ?? NextTagEnd(part, insert);
                }

                part.InsertRange(insert, slice);
            }

            parts.Add(new AssembledPart([.. part], skeletonStart));
        }

        return parts;
    }

    private static bool InsideTag(List<byte> text, int position)
    {
        for (var i = position - 1; i >= 0; i--)
        {
            if (text[i] == '>')
                return false;
            if (text[i] == '<')
                return true;
        }

        return false;
    }

    private static int NextTagEnd(List<byte> text, int position)
    {
        var end = text.IndexOf((byte)'>', position);
        return end < 0 ? text.Count : end + 1;
    }

    private static int? AfterAidTag(List<byte> text, string selector)
    {
        var match = SelectorAidRegex.Match(selector);
        if (!match.Success)
            return null;

        var needle = Encoding.ASCII.GetBytes($"aid=\"{match.Groups[1].Value}\"");
        var at = text.ToArray().AsSpan().IndexOf(needle);
        return at < 0 ? null : NextTagEnd(text, at);
    }

    private static string IdBefore(string text, int position, HashSet<string> linkedAids)
    {
        position = Math.Clamp(position, 0, text.Length);
        var open = text.IndexOf('<', position);
        var close = text.IndexOf('>', position);
        if (close >= 0 && (open == position || open < 0 || close < open))
            position = close + 1;

        var end = position;
        while (end > 0)
        {
            var tagEnd = text.LastIndexOf('>', end - 1);
            if (tagEnd < 0)
                break;
            var tagStart = text.LastIndexOf('<', tagEnd);
            if (tagStart < 0)
                break;

            var tag = text[tagStart..(tagEnd + 1)];
            end = tagStart;
            if (tag.StartsWith("<body", StringComparison.OrdinalIgnoreCase))
                return string.Empty;
            if (tag.StartsWith("<meta", StringComparison.OrdinalIgnoreCase))
                continue;

            var idMatch = IdAttributeRegex.Match(tag);
            if (idMatch.Success)
                return idMatch.Groups[1].Value;

            var aidMatch = AidAttributeRegex.Match(tag);
            if (aidMatch.Success)
            {
                linkedAids.Add(aidMatch.Groups[1].Value);
                return "aid-" + aidMatch.Groups[1].Value;
            }
        }

        return string.Empty;
    }

    private static string FlowName(List<byte[]> flows, int index, string mime)
    {
        if (index <= 0 || index >= flows.Count)
            return "missing";

        var extension = mime.Contains("svg", StringComparison.OrdinalIgnoreCase)
            ? "svg"
            : mime.Contains("css", StringComparison.OrdinalIgnoreCase)
                ? "css"
                : "txt";
        return $"flow{index:0000}.{extension}";
    }

    private static bool TryBase32(string text, out long value)
    {
        value = 0;
        if (text.Length == 0)
            return false;

        foreach (var raw in text)
        {
            var ch = char.ToUpperInvariant(raw);
            var digit = ch is >= '0' and <= '9'
                ? ch - '0'
                : ch is >= 'A' and <= 'V'
                    ? ch - 'A' + 10
                    : -1;
            if (digit < 0)
                return false;
            value = value * 32 + digit;
        }

        return true;
    }

    // ============================================================
    // IMAGENS E CAPA
    // ============================================================

    private static int FilePosInsertionPoint(string raw, int at)
    {
        if (at <= 0)
            return 0;
        if (at >= raw.Length)
            return raw.Length;

        int tagStart;
        if (raw[at] == '<' && at + 1 < raw.Length && char.IsLetter(raw[at + 1]))
        {
            tagStart = at;
        }
        else
        {
            var open = raw.LastIndexOf('<', at - 1);
            var close = raw.LastIndexOf('>', at - 1);
            if (open < 0 || open < close)
                return at;

            tagStart = open;
        }

        if (tagStart + 1 >= raw.Length || raw[tagStart] != '<' ||
            !char.IsLetter(raw[tagStart + 1]))
        {
            return at;
        }

        var nameEnd = tagStart + 1;
        while (nameEnd < raw.Length &&
               (char.IsLetterOrDigit(raw[nameEnd]) || raw[nameEnd] is '-' or ':'))
        {
            nameEnd++;
        }

        var name = raw[(tagStart + 1)..nameEnd];
        if (!FilePosBlockTags.Contains(name))
            return at;

        var tagEnd = raw.IndexOf('>', nameEnd);
        if (tagEnd < 0 || (tagEnd > nameEnd && raw[tagEnd - 1] == '/'))
            return at;

        return tagEnd + 1;
    }

    private static string? ImageName(PalmDatabase database, long firstImage, int index)
    {
        if (firstImage < 0 || index < 0)
            return null;

        var recordIndex = firstImage + index;
        if (recordIndex < 0 || recordIndex >= database.Count)
            return null;

        var record = database.Record((int)recordIndex);
        var extension = ImageExtension(record);
        return extension == null
            ? null
            : $"image{index + 1:00000}.{extension}";
    }

    private static byte[]? GetCover(
        PalmDatabase database, long firstImage, int? coverOffset)
    {
        if (firstImage < 0 || coverOffset is not { } offset || offset < 0)
            return null;

        var recordIndex = firstImage + offset;
        if (recordIndex < 0 || recordIndex >= database.Count)
            return null;

        var record = database.Record((int)recordIndex);
        return ImageExtension(record) == null ? null : record.ToArray();
    }

    private static string? ImageExtension(ReadOnlySpan<byte> record)
    {
        if (record.Length >= 3 &&
            record[0] == 0xFF && record[1] == 0xD8 && record[2] == 0xFF)
        {
            return "jpg";
        }

        if (record.Length >= 4 &&
            record[0] == 0x89 &&
            record[1] == (byte)'P' &&
            record[2] == (byte)'N' &&
            record[3] == (byte)'G')
        {
            return "png";
        }

        if (record.Length >= 4 && record[..4].SequenceEqual("GIF8"u8))
            return "gif";

        if (record.Length >= 2 && record[0] == (byte)'B' && record[1] == (byte)'M')
            return "bmp";

        return null;
    }

    // ============================================================
    // CONTAINER PALM, CABEÇALHO MOBI, HUFF/CDIC E ÍNDICES
    // ============================================================

    private sealed class PalmDatabase
    {
        private readonly byte[] _data;
        private readonly int[] _offsets;

        private PalmDatabase(byte[] data, string name, string typeCreator, int[] offsets)
        {
            _data = data;
            Name = name;
            TypeCreator = typeCreator;
            _offsets = offsets;
        }

        public string Name { get; }
        public string TypeCreator { get; }
        public int Count => _offsets.Length;
        public int Length => _data.Length;

        public static PalmDatabase Open(byte[] data)
        {
            if (data.Length < 78)
                throw new InvalidDataException("O arquivo MOBI/AZW3 está danificado.");

            var count = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(76));
            if (count == 0 || 78 + count * 8 > data.Length)
                throw new InvalidDataException("A tabela de registros do livro MOBI/AZW3 está danificada.");

            var offsets = new int[count];
            for (var i = 0; i < count; i++)
            {
                var offset = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(78 + i * 8));
                if (offset > data.Length || (i > 0 && offset < offsets[i - 1]))
                {
                    throw new InvalidDataException(
                        "A tabela de registros do livro MOBI/AZW3 está danificada.");
                }

                offsets[i] = (int)offset;
            }

            var name = Encoding.Latin1.GetString(data, 0, 32).TrimEnd('\0');
            var typeCreator = Encoding.ASCII.GetString(data, 60, 8);
            return new PalmDatabase(data, name, typeCreator, offsets);
        }

        public ReadOnlySpan<byte> Record(int index)
        {
            if (index < 0 || index >= _offsets.Length)
                return [];

            var start = _offsets[index];
            var end = index + 1 < _offsets.Length ? _offsets[index + 1] : _data.Length;
            if (start < 0 || start >= _data.Length || end <= start)
                return [];

            return _data.AsSpan(start, Math.Min(end, _data.Length) - start);
        }

        public byte[] RecordArray(int index) => Record(index).ToArray();

        public static int U16(ReadOnlySpan<byte> data, int offset) =>
            offset >= 0 && offset + 2 <= data.Length
                ? BinaryPrimitives.ReadUInt16BigEndian(data[offset..])
                : 0;

        public static long U32(ReadOnlySpan<byte> data, int offset)
        {
            if (offset < 0 || offset + 4 > data.Length)
                return -1;

            var value = BinaryPrimitives.ReadUInt32BigEndian(data[offset..]);
            return value == uint.MaxValue ? -1 : value;
        }
    }

    private sealed class MobiHeader
    {
        private string? _fullName;
        private int _locale;
        private readonly Dictionary<int, List<byte[]>> _exth = new();

        public int Compression { get; private init; }
        public long TextLength { get; private init; }
        public int TextRecords { get; private init; }
        public int Encryption { get; private init; }
        public int Codepage { get; private init; } = 1252;
        public long Version { get; private init; }
        public long FirstImage { get; private init; } = -1;
        public int HuffRecord { get; private init; }
        public int HuffCount { get; private init; }
        public int ExtraFlags { get; private init; }
        public long Fdst { get; private init; } = -1;
        public long Fragment { get; private init; } = -1;
        public long Skeleton { get; private init; } = -1;

        public int? Kf8Boundary { get; private set; }
        public int? CoverOffset { get; private set; }

        public static MobiHeader Parse(PalmDatabase database, int record)
        {
            var data = database.Record(record);
            if (data.Length < 16)
            {
                throw new InvalidDataException(
                    "O cabeçalho do livro MOBI/AZW3 está danificado.");
            }

            var hasMobi = data.Length >= 24 && data[16..20].SequenceEqual("MOBI"u8);
            var length = hasMobi ? (int)Math.Min(PalmDatabase.U32(data, 20), int.MaxValue) : 0;
            if (hasMobi && (length < 24 || 16 + length > data.Length))
            {
                throw new InvalidDataException(
                    "O cabeçalho MOBI/AZW3 do livro está danificado.");
            }

            var codepage = hasMobi ? FieldU32(data, length, 28, 1252) : 1252;
            var version = hasMobi ? FieldU32(data, length, 36, 0) : 0;
            var header = new MobiHeader
            {
                Compression = PalmDatabase.U16(data, 0),
                TextLength = Math.Max(0, PalmDatabase.U32(data, 4)),
                TextRecords = Math.Max(0, PalmDatabase.U16(data, 8)),
                Encryption = PalmDatabase.U16(data, 12),
                Codepage = codepage is > 0 and <= 65001 ? (int)codepage : 1252,
                Version = version,
                FirstImage = hasMobi ? FieldU32(data, length, 108, -1) : -1,
                HuffRecord = hasMobi
                    ? (int)Math.Clamp(FieldU32(data, length, 112, 0), 0, int.MaxValue)
                    : 0,
                HuffCount = hasMobi
                    ? (int)Math.Clamp(FieldU32(data, length, 116, 0), 0, int.MaxValue)
                    : 0,
                ExtraFlags = hasMobi ? (int)FieldU16(data, length, 0xF2, 0xE4, 0) : 0,
                Fdst = hasMobi && version >= 8
                    ? FieldU32(data, length, 0xC0, 0xB4, -1)
                    : -1,
                Fragment = hasMobi && version >= 8
                    ? FieldU32(data, length, 0xF8, 0xEC, -1)
                    : -1,
                Skeleton = hasMobi && version >= 8
                    ? FieldU32(data, length, 0xFC, 0xF0, -1)
                    : -1
            };

            if (!hasMobi)
                return header;

            var nameOffset = FieldU32(data, length, 84, -1);
            var nameLength = FieldU32(data, length, 88, 0);
            header._locale = (int)Math.Clamp(
                FieldU32(data, length, 92, 0), 0, int.MaxValue);
            if (nameOffset > 0 &&
                nameLength > 0 &&
                nameOffset + nameLength <= data.Length &&
                nameOffset <= int.MaxValue &&
                nameLength <= int.MaxValue)
            {
                header._fullName = header.Decode(
                    data.Slice((int)nameOffset, (int)nameLength).ToArray());
            }

            if ((FieldU32(data, length, 128, 0x80, 0) & 0x40) != 0 &&
                length + 12 <= data.Length - 16)
            {
                var exth = 16 + length;
                if (data.Slice(exth, 4).SequenceEqual("EXTH"u8))
                {
                    var count = (int)Math.Min(PalmDatabase.U32(data, exth + 8), 100_000);
                    var position = exth + 12;
                    for (var i = 0; i < count && position + 8 <= data.Length; i++)
                    {
                        var type = (int)Math.Min(
                            PalmDatabase.U32(data, position), int.MaxValue);
                        var size = (int)Math.Min(
                            PalmDatabase.U32(data, position + 4), int.MaxValue);
                        if (size < 8 || position + size > data.Length)
                            break;

                        if (!header._exth.TryGetValue(type, out var values))
                            header._exth[type] = values = new List<byte[]>();
                        values.Add(data.Slice(position + 8, size - 8).ToArray());
                        position += size;
                    }

                    header.Kf8Boundary = header.Number(121) is { } boundary and > 0
                        ? boundary
                        : null;
                    header.CoverOffset = header.Number(201);
                }
            }

            return header;
        }

        private static long FieldU32(
            ReadOnlySpan<byte> data, int headerLength, int absoluteOffset, long fallback)
        {
            return FieldU32(data, headerLength, absoluteOffset, absoluteOffset - 16 + 4, fallback);
        }

        private static long FieldU32(
            ReadOnlySpan<byte> data,
            int headerLength,
            int absoluteOffset,
            int minimumHeaderLength,
            long fallback)
        {
            var relative = absoluteOffset - 16;
            if (headerLength < minimumHeaderLength ||
                relative < 0 ||
                relative + 4 > headerLength ||
                absoluteOffset + 4 > data.Length)
            {
                return fallback;
            }

            var value = PalmDatabase.U32(data, absoluteOffset);
            return value < 0 && fallback >= 0 ? fallback : value;
        }

        private static int FieldU16(
            ReadOnlySpan<byte> data,
            int headerLength,
            int absoluteOffset,
            int minimumHeaderLength,
            int fallback)
        {
            var relative = absoluteOffset - 16;
            if (headerLength < minimumHeaderLength ||
                relative < 0 ||
                relative + 2 > headerLength ||
                absoluteOffset + 2 > data.Length)
            {
                return fallback;
            }

            return PalmDatabase.U16(data, absoluteOffset);
        }

        public MobiMetadata Metadata(string databaseName)
        {
            var title = Strings(503).FirstOrDefault() ??
                        _fullName ??
                        databaseName.Replace('_', ' ');
            var authors = new List<string>();
            foreach (var author in Strings(100))
            {
                foreach (var name in author.Split(
                             '&', StringSplitOptions.RemoveEmptyEntries |
                                  StringSplitOptions.TrimEntries))
                {
                    if (!authors.Contains(name, StringComparer.OrdinalIgnoreCase))
                        authors.Add(name);
                }
            }

            return new MobiMetadata
            {
                Title = title,
                Author = string.Join(", ", authors),
                Language = Strings(524).FirstOrDefault() ?? Language(_locale)
            };
        }

        private IEnumerable<string> Strings(int type) =>
            _exth.TryGetValue(type, out var values)
                ? values
                    .Select(Decode)
                    .Select(value => value.Trim('\0', ' '))
                    .Where(value => value.Length > 0)
                : [];

        private int? Number(int type)
        {
            if (!_exth.TryGetValue(type, out var values) ||
                values.Count == 0 ||
                values[0].Length != 4)
            {
                return null;
            }

            var value = BinaryPrimitives.ReadUInt32BigEndian(values[0]);
            return value == uint.MaxValue ? null : (int)Math.Min(value, int.MaxValue);
        }

        private string Decode(byte[] bytes) => HeaderEncoding(Codepage).GetString(bytes);

        private static string Language(int locale) => (locale & 0xFF) switch
        {
            0x01 => "ar",
            0x04 => "zh",
            0x07 => "de",
            0x09 => "en",
            0x0A => "es",
            0x0C => "fr",
            0x10 => "it",
            0x11 => "ja",
            0x12 => "ko",
            0x13 => "nl",
            0x16 => "pt",
            0x19 => "ru",
            0x39 => "hi",
            _ => ""
        };
    }

    private sealed class MobiMetadata
    {
        public string Title { get; init; } = "";
        public string Author { get; init; } = "";
        public string Language { get; init; } = "";
    }

    private sealed class PalmDocCompression
    {
        public static byte[] Decompress(ReadOnlySpan<byte> input)
        {
            var output = new List<byte>(Math.Min(input.Length * 2, 8 * 1024 * 1024));
            for (var i = 0; i < input.Length;)
            {
                var current = input[i++];
                if (current is >= 1 and <= 8)
                {
                    for (var n = 0; n < current && i < input.Length; n++)
                        output.Add(input[i++]);
                }
                else if (current < 0x80)
                {
                    output.Add(current);
                }
                else if (current >= 0xC0)
                {
                    output.Add((byte)' ');
                    output.Add((byte)(current ^ 0x80));
                }
                else if (i < input.Length)
                {
                    var pair = (current << 8) | input[i++];
                    var distance = (pair >> 3) & 0x7FF;
                    var length = (pair & 7) + 3;
                    if (distance == 0 || distance > output.Count)
                        continue;

                    var start = output.Count - distance;
                    for (var n = 0; n < length; n++)
                        output.Add(output[start + n]);
                }
            }

            return [.. output];
        }
    }

    private sealed class HuffCdic
    {
        private readonly (int Length, bool Terminal, ulong MaxCode)[] _table1 =
            new (int, bool, ulong)[256];
        private readonly ulong[] _minCode = new ulong[33];
        private readonly ulong[] _maxCode = new ulong[33];
        private readonly List<Phrase> _phrases = new();
        private readonly long _maxBytes;
        private long _left;

        private sealed class Phrase(byte[] data, bool unpacked)
        {
            public byte[] Data { get; set; } = data;
            public bool Unpacked { get; set; } = unpacked;
            public bool Busy { get; set; }
        }

        public HuffCdic(ReadOnlySpan<byte> huff, IEnumerable<byte[]> cdics, long maxBytes)
        {
            _maxBytes = maxBytes;
            _left = maxBytes;
            if (huff.Length < 24 || !huff[..4].SequenceEqual("HUFF"u8))
            {
                throw new InvalidDataException(
                    "A tabela de compressão HUFF do livro está danificada.");
            }

            var table1 = BinaryPrimitives.ReadUInt32BigEndian(huff[8..]);
            var table2 = BinaryPrimitives.ReadUInt32BigEndian(huff[12..]);
            if ((ulong)table1 + 256UL * 4 > (ulong)huff.Length ||
                (ulong)table2 + 64UL * 4 > (ulong)huff.Length)
            {
                throw new InvalidDataException(
                    "A tabela de compressão HUFF do livro está danificada.");
            }

            for (var i = 0; i < 256; i++)
            {
                var value = BinaryPrimitives.ReadUInt32BigEndian(
                    huff[((int)table1 + i * 4)..]);
                var length = (int)(value & 0x1F);
                if (length == 0 || length > 32)
                {
                    throw new InvalidDataException(
                        "A tabela de compressão HUFF do livro está danificada.");
                }

                var maxCode = (((ulong)(value >> 8) + 1) << (32 - length)) - 1;
                _table1[i] = (length, (value & 0x80) != 0, maxCode);
            }

            for (var length = 1; length <= 32; length++)
            {
                var offset = (int)table2 + (length - 1) * 8;
                var min = BinaryPrimitives.ReadUInt32BigEndian(huff[offset..]);
                var max = BinaryPrimitives.ReadUInt32BigEndian(huff[(offset + 4)..]);
                _minCode[length] = (ulong)min << (32 - length);
                _maxCode[length] = (((ulong)max + 1) << (32 - length)) - 1;
            }

            foreach (var cdic in cdics)
            {
                if (cdic.Length < 16 || !cdic.AsSpan(0, 4).SequenceEqual("CDIC"u8))
                {
                    throw new InvalidDataException(
                        "O dicionário de compressão CDIC do livro está danificado.");
                }

                var total = BinaryPrimitives.ReadUInt32BigEndian(cdic.AsSpan(8));
                var bits = BinaryPrimitives.ReadUInt32BigEndian(cdic.AsSpan(12));
                if (total > int.MaxValue || _phrases.Count > (int)total)
                {
                    throw new InvalidDataException(
                        "O dicionário de compressão CDIC do livro está danificado.");
                }

                var required = Math.Min((long)1 << (int)Math.Clamp(bits, 0u, 20u),
                    (int)total - _phrases.Count);
                if (16L + required * 2 > cdic.Length)
                {
                    throw new InvalidDataException(
                        "O dicionário de compressão CDIC do livro está danificado.");
                }

                for (var i = 0; i < required; i++)
                {
                    var offset = 16 + PalmDatabase.U16(cdic, 16 + (int)i * 2);
                    if (offset + 2 > cdic.Length)
                    {
                        throw new InvalidDataException(
                            "O dicionário de compressão CDIC do livro está danificado.");
                    }

                    var header = PalmDatabase.U16(cdic, offset);
                    var length = Math.Min(header & 0x7FFF, cdic.Length - offset - 2);
                    _phrases.Add(new Phrase(
                        cdic.AsSpan(offset + 2, length).ToArray(),
                        (header & 0x8000) != 0));
                }
            }
        }

        public byte[] Decompress(ReadOnlySpan<byte> data)
        {
            var output = new List<byte>(Math.Min(data.Length * 3, 8 * 1024 * 1024));
            Unpack(data, output, 0);
            return [.. output];
        }

        private void Unpack(ReadOnlySpan<byte> data, List<byte> output, int depth)
        {
            if (depth > 32)
            {
                throw new InvalidDataException(
                    "O dicionário CDIC do livro faz referência a si mesmo.");
            }

            var padded = new byte[data.Length + 8];
            data.CopyTo(padded);
            long bitsLeft = data.Length * 8L;
            var position = 0;
            var window = BinaryPrimitives.ReadUInt64BigEndian(padded);
            var n = 32;
            while (true)
            {
                if (n <= 0)
                {
                    position += 4;
                    window = position + 8 <= padded.Length
                        ? BinaryPrimitives.ReadUInt64BigEndian(padded.AsSpan(position))
                        : 0;
                    n += 32;
                }

                var code = (window >> n) & 0xFFFFFFFF;
                var (length, terminal, maxCode) = _table1[code >> 24];
                if (!terminal)
                {
                    while (length < 32 && code < _minCode[length])
                        length++;
                    maxCode = _maxCode[length];
                }

                n -= length;
                bitsLeft -= length;
                if (bitsLeft < 0)
                    break;

                var index = (int)((maxCode - code) >> (32 - length));
                if (index < 0 || index >= _phrases.Count)
                {
                    throw new InvalidDataException(
                        "O texto comprimido do livro está danificado.");
                }

                var phrase = _phrases[index];
                if (!phrase.Unpacked)
                {
                    if (phrase.Busy)
                    {
                        throw new InvalidDataException(
                            "O dicionário CDIC do livro faz referência a si mesmo.");
                    }

                    phrase.Busy = true;
                    var unpacked = new List<byte>();
                    Unpack(phrase.Data, unpacked, depth + 1);
                    phrase.Data = [.. unpacked];
                    phrase.Unpacked = true;
                    phrase.Busy = false;
                }

                _left -= phrase.Data.Length;
                if (_left < 0)
                {
                    throw new InvalidDataException(
                        $"O texto do livro excede o limite de {_maxBytes / (1024 * 1024)} MB.");
                }

                output.AddRange(phrase.Data);
            }
        }
    }

    private sealed record MobiIndexEntry(
        string Key, IReadOnlyDictionary<int, List<long>> Tags)
    {
        public long Tag(int tag, int position = 0) =>
            Tags.TryGetValue(tag, out var values) && position < values.Count
                ? values[position]
                : -1;
    }

    private static class MobiIndex
    {
        private readonly record struct TagDefinition(
            int Tag, int ValuesPerEntry, int Mask, bool EndFlag);

        public static List<MobiIndexEntry> Read(
            PalmDatabase database, int first, Dictionary<long, string> strings)
        {
            var entries = new List<MobiIndexEntry>();
            if (first < 0 || first >= database.Count)
            {
                throw new InvalidDataException("O índice do livro está danificado.");
            }

            var primary = database.Record(first);
            if (primary.Length < 56 || !primary[..4].SequenceEqual("INDX"u8))
            {
                throw new InvalidDataException("O índice do livro está danificado.");
            }

            var headerLength = (int)Math.Min(PalmDatabase.U32(primary, 4), int.MaxValue);
            var recordCount = (int)Math.Clamp(
                PalmDatabase.U32(primary, 24), 0, 1_000_000);
            var cncxCount = (int)Math.Clamp(
                PalmDatabase.U32(primary, 52), 0, 1_000_000);
            var (controlBytes, tags) = TagTable(primary, headerLength);

            for (var c = 0; c < cncxCount; c++)
            {
                var cncx = database.Record(first + recordCount + 1 + c);
                if (cncx.Length == 0)
                    continue;

                var offset = 0;
                while (offset < cncx.Length && cncx[offset] != 0)
                {
                    var start = offset;
                    var (length, consumed) = ForwardVarint(cncx, offset);
                    offset += consumed;
                    if (length < 0 || length > cncx.Length - offset)
                        break;

                    strings[c * 0x10000L + start] =
                        Encoding.UTF8.GetString(cncx.Slice(offset, (int)length));
                    offset += (int)length;
                }
            }

            for (var r = 1; r <= recordCount; r++)
            {
                var record = database.Record(first + r);
                if (record.Length < 28 || !record[..4].SequenceEqual("INDX"u8))
                    continue;

                var idxt = PalmDatabase.U32(record, 20);
                var rawCount = PalmDatabase.U32(record, 24);
                if (idxt < 0 ||
                    rawCount <= 0 ||
                    rawCount > 1_000_000 ||
                    idxt + 4 + rawCount * 2 > record.Length)
                {
                    continue;
                }

                var count = (int)rawCount;
                var offsets = new int[count + 1];
                for (var i = 0; i < count; i++)
                    offsets[i] = PalmDatabase.U16(record, (int)idxt + 4 + i * 2);
                offsets[count] = (int)idxt;

                for (var i = 0; i < count; i++)
                {
                    var start = offsets[i];
                    if (start < 0 || start >= record.Length)
                        continue;

                    var keyLength = record[start];
                    var keyStart = start + 1;
                    if (keyStart + keyLength > record.Length)
                        continue;

                    var key = Encoding.Latin1.GetString(record.Slice(keyStart, keyLength));
                    var end = Math.Clamp(offsets[i + 1], keyStart + keyLength, record.Length);
                    var values = TagValues(
                        record, keyStart + keyLength, end, controlBytes, tags);
                    entries.Add(new MobiIndexEntry(key, values));
                }
            }

            return entries;
        }

        private static (int ControlBytes, List<TagDefinition> Tags) TagTable(
            ReadOnlySpan<byte> record, int start)
        {
            var tags = new List<TagDefinition>();
            if (start < 0 ||
                start + 12 > record.Length ||
                !record.Slice(start, 4).SequenceEqual("TAGX"u8))
            {
                throw new InvalidDataException("O índice do livro não tem tabela TAGX.");
            }

            var length = (int)Math.Min(PalmDatabase.U32(record, start + 4), int.MaxValue);
            var controlBytes = (int)Math.Min(
                PalmDatabase.U32(record, start + 8), int.MaxValue);
            if (length < 12 || start + length > record.Length || controlBytes < 0)
            {
                throw new InvalidDataException("A tabela TAGX do livro está danificada.");
            }

            for (var i = 12; i + 4 <= length; i += 4)
            {
                var p = start + i;
                tags.Add(new TagDefinition(
                    record[p], record[p + 1], record[p + 2], record[p + 3] == 1));
            }

            return (controlBytes, tags);
        }

        private static Dictionary<int, List<long>> TagValues(
            ReadOnlySpan<byte> record,
            int start,
            int end,
            int controlBytes,
            List<TagDefinition> tags)
        {
            var result = new Dictionary<int, List<long>>();
            var availableControl = Math.Max(0, Math.Min(controlBytes, record.Length - start));
            var controlIndex = 0;
            var position = Math.Min(record.Length, start + controlBytes);
            end = Math.Clamp(end, position, record.Length);
            var headers = new List<(int Tag, int? Count, int? Bytes, int PerEntry)>();
            foreach (var tag in tags)
            {
                if (tag.EndFlag)
                {
                    controlIndex++;
                    continue;
                }

                if (controlIndex >= availableControl)
                    break;

                var value = record[start + controlIndex] & tag.Mask;
                if (value == 0)
                    continue;

                if (value == tag.Mask)
                {
                    if (System.Numerics.BitOperations.PopCount((uint)tag.Mask) > 1)
                    {
                        var (bytes, consumed) = ForwardVarint(record, position);
                        position += consumed;
                        headers.Add((tag.Tag, null, (int)Math.Min(bytes, int.MaxValue), tag.ValuesPerEntry));
                    }
                    else
                    {
                        headers.Add((tag.Tag, 1, null, tag.ValuesPerEntry));
                    }
                }
                else
                {
                    var mask = tag.Mask;
                    while ((mask & 1) == 0)
                    {
                        mask >>= 1;
                        value >>= 1;
                    }

                    headers.Add((tag.Tag, value, null, tag.ValuesPerEntry));
                }
            }

            foreach (var (tag, count, bytes, perEntry) in headers)
            {
                var values = new List<long>();
                if (count is { } groups)
                {
                    for (var i = 0; i < groups * perEntry && position < end; i++)
                    {
                        var (value, consumed) = ForwardVarint(record, position);
                        position += consumed;
                        values.Add(value);
                    }
                }
                else
                {
                    var read = 0;
                    var byteCount = bytes ?? 0;
                    while (read < byteCount && position < end)
                    {
                        var (value, consumed) = ForwardVarint(record, position);
                        position += consumed;
                        read += consumed;
                        values.Add(value);
                    }
                }

                result[tag] = values;
            }

            return result;
        }

        private static (long Value, int Consumed) ForwardVarint(
            ReadOnlySpan<byte> data, int offset)
        {
            long value = 0;
            var consumed = 0;
            while (offset + consumed < data.Length && consumed < 9)
            {
                var b = data[offset + consumed++];
                value = (value << 7) | (uint)(b & 0x7F);
                if ((b & 0x80) != 0)
                    break;
            }

            return (value, Math.Max(1, consumed));
        }
    }
}
