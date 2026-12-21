using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace LeitorEPUB.Helpers;

/// <summary>
/// Cria uma identidade estável para o livro. O caminho do arquivo não entra
/// na conta: mover ou renomear o EPUB mantém progresso, marcadores e voz.
/// O identificador declarado pelo EPUB (ISBN, UUID etc.) é preferido; quando
/// ele não existe ou não é confiável, usa-se uma impressão do conteúdo.
/// </summary>
public static class BookIdentityHelper
{
    private static readonly Regex WhitespaceRegex = new(@"\s+", RegexOptions.Compiled);
    private static readonly Regex UuidRegex = new(
        @"^[0-9a-f]{8}-?[0-9a-f]{4}-?[0-9a-f]{4}-?[0-9a-f]{4}-?[0-9a-f]{12}$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex IsbnRegex = new(
        @"^(?:97[89][-\s]?)?\d(?:[-\s]?\d){8,11}[\dxX]$",
        RegexOptions.Compiled);

    private static readonly HashSet<string> WeakIdentifiers =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "unknown", "unknown-id", "none", "null", "id", "identifier", "0", "1"
        };

    /// <summary>
    /// Normaliza o par scheme/identifier para que "urn:isbn:123", "ISBN: 123"
    /// e um esquema separado "ISBN" + "123" gerem a mesma chave.
    /// </summary>
    public static string NormalizeIdentifier(string? scheme, string? identifier)
    {
        var value = (identifier ?? string.Empty).Trim();
        if (value.Length == 0)
            return string.Empty;

        var lower = value.ToLowerInvariant();
        string family;

        if (lower.StartsWith("urn:isbn:", StringComparison.Ordinal))
        {
            family = "isbn";
            value = value[9..];
        }
        else if (lower.StartsWith("isbn:", StringComparison.Ordinal))
        {
            family = "isbn";
            value = value[5..];
        }
        else if (lower.StartsWith("urn:uuid:", StringComparison.Ordinal))
        {
            family = "uuid";
            value = value[9..];
        }
        else if (lower.StartsWith("uuid:", StringComparison.Ordinal))
        {
            family = "uuid";
            value = value[5..];
        }
        else
        {
            family = NormalizeScheme(scheme);
        }

        var compact = WhitespaceRegex.Replace(value, string.Empty).Trim().ToLowerInvariant();

        // Alguns EPUBs omitem o esquema, mas usam um UUID ou ISBN puro.
        if (family.Length == 0)
        {
            if (UuidRegex.IsMatch(compact))
                family = "uuid";
            else if (IsbnRegex.IsMatch(compact))
                family = "isbn";
        }

        if (family == "isbn")
        {
            var digits = new StringBuilder(compact.Length);
            foreach (var ch in compact)
            {
                if (char.IsDigit(ch) || ch == 'x')
                    digits.Append(ch);
            }
            compact = digits.ToString();
        }

        if (compact.Length == 0)
            return string.Empty;

        return family + ":" + compact;
    }

    /// <summary>
    /// Gera a chave persistida a partir do identificador editorial. Retorna
    /// vazio quando não há um identificador aproveitável.
    /// </summary>
    public static string CreateKeyFromIdentifier(string? scheme, string? identifier)
    {
        var normalized = NormalizeIdentifier(scheme, identifier);
        if (normalized.Length == 0)
            return string.Empty;

        var separator = normalized.IndexOf(':');
        var value = separator >= 0 ? normalized[(separator + 1)..] : normalized;
        if (value.Length < 3 || WeakIdentifiers.Contains(value))
            return string.Empty;

        return "uid-" + ComputeHash(Encoding.UTF8.GetBytes(normalized));
    }

    /// <summary>
    /// Reserva para EPUBs sem identificador: usa o conteúdo inteiro. É lida
    /// uma única vez, na abertura do livro, nunca a cada salvamento.
    /// </summary>
    public static string CreateKeyFromFile(string filePath)
    {
        try
        {
            using var stream = File.OpenRead(filePath);
            using var sha = SHA256.Create();
            var hash = sha.ComputeHash(stream);
            return "sha-" + Convert.ToHexString(hash).ToLowerInvariant();
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string NormalizeScheme(string? scheme)
    {
        return (scheme ?? string.Empty).Trim().ToLowerInvariant();
    }

    private static string ComputeHash(byte[] bytes)
    {
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }
}
