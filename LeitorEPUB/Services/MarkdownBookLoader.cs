using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using Markdig;

namespace LeitorEPUB.Services;

/// <summary>
/// Lê um arquivo Markdown como um livro: converte títulos, parágrafos, links e
/// notas para HTML e reutiliza a mesma divisão em capítulos e tratamento de
/// notas e âncoras do leitor de HTML/EPUB.
/// </summary>
public static class MarkdownBookLoader
{
    private static readonly HashSet<string> MarkdownExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".md", ".markdown"
    };

    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UseAdvancedExtensions()
        .UseGenericAttributes()
        .Build();

    private sealed class FrontMatter
    {
        public string Title { get; set; } = "";
        public string Author { get; set; } = "";
        public string Language { get; set; } = "";
    }

    public static bool IsMarkdownFile(string? path)
    {
        return !string.IsNullOrWhiteSpace(path) &&
               MarkdownExtensions.Contains(Path.GetExtension(path));
    }

    public static HtmlBook Load(string filePath)
    {
        var text = HtmlBookLoader.ReadTextFile(filePath);
        if (string.IsNullOrWhiteSpace(text))
            throw new InvalidDataException("O arquivo Markdown está vazio.");

        var (metadata, body) = ExtractFrontMatter(text);
        var htmlBody = Markdown.ToHtml(body, Pipeline);
        // Marca o bloco de notas gerado pelo Markdig para que o leitor o
        // separe do último capítulo e o trate como notas de fim.
        htmlBody = htmlBody.Replace(
            "<div class=\"footnotes\">",
            "<div class=\"footnotes\" data-leitor-markdown-notes=\"true\">",
            StringComparison.Ordinal);
        var html = BuildHtml(htmlBody, metadata);
        return HtmlBookLoader.LoadFromHtml(html, filePath, "Markdown");
    }

    private static string BuildHtml(string bodyHtml, FrontMatter metadata)
    {
        var builder = new StringBuilder();
        builder.Append("<!DOCTYPE html><html");
        if (!string.IsNullOrWhiteSpace(metadata.Language))
        {
            builder.Append(" lang=\"")
                .Append(WebUtility.HtmlEncode(metadata.Language))
                .Append('"');
        }

        builder.Append("><head>");
        if (!string.IsNullOrWhiteSpace(metadata.Title))
        {
            builder.Append("<title>")
                .Append(WebUtility.HtmlEncode(metadata.Title))
                .Append("</title>");
        }

        if (!string.IsNullOrWhiteSpace(metadata.Author))
        {
            builder.Append("<meta name=\"author\" content=\"")
                .Append(WebUtility.HtmlEncode(metadata.Author))
                .Append("\" />");
        }

        builder.Append("</head><body>")
            .Append(bodyHtml)
            .Append("</body></html>");
        return builder.ToString();
    }

    /// <summary>
    /// Aceita um bloco YAML simples no início do arquivo (`title`, `author`,
    /// `lang`/`language`). Sem delimitador de fechamento, o texto é tratado
    /// como Markdown comum para não sumir conteúdo.
    /// </summary>
    private static (FrontMatter Metadata, string Body) ExtractFrontMatter(string text)
    {
        var metadata = new FrontMatter();
        if (!text.StartsWith("---", StringComparison.Ordinal))
            return (metadata, text);

        var lines = new List<string>();
        var position = 0;
        var closingEnd = -1;
        var lineIndex = 0;

        while (position <= text.Length)
        {
            var lineEnd = text.IndexOf('\n', position);
            var hasNewline = lineEnd >= 0;
            if (!hasNewline)
                lineEnd = text.Length;

            var line = text[position..lineEnd].TrimEnd('\r');
            if (lineIndex == 0)
            {
                if (line.Trim() != "---")
                    return (metadata, text);
            }
            else if (line.Trim() is "---" or "...")
            {
                closingEnd = hasNewline ? lineEnd + 1 : lineEnd;
                break;
            }
            else
            {
                lines.Add(line);
            }

            if (!hasNewline)
                break;
            position = lineEnd + 1;
            lineIndex++;
        }

        if (closingEnd < 0)
            return (metadata, text);

        foreach (var line in lines)
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#'))
                continue;

            var colon = trimmed.IndexOf(':');
            if (colon <= 0)
                continue;

            var key = trimmed[..colon].Trim().ToLowerInvariant();
            var value = Unquote(trimmed[(colon + 1)..].Trim());
            if (value.Length == 0)
                continue;

            switch (key)
            {
                case "title":
                    metadata.Title = value;
                    break;
                case "author":
                    metadata.Author = value;
                    break;
                case "lang":
                case "language":
                    metadata.Language = value;
                    break;
            }
        }

        return (metadata, text[closingEnd..]);
    }

    private static string Unquote(string value)
    {
        if (value.Length >= 2 &&
            ((value[0] == '"' && value[^1] == '"') ||
             (value[0] == '\'' && value[^1] == '\'')))
        {
            return value[1..^1];
        }

        return value;
    }
}
