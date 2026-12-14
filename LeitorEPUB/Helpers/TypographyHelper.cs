using System;
using System.Collections.Generic;
using System.Globalization;
using LeitorEPUB.Models;

namespace LeitorEPUB.Helpers;

/// <summary>
/// Normaliza, lê e grava as preferências de tipografia. Os limites ficam aqui
/// para a janela e o leitor usarem exatamente as mesmas regras.
/// </summary>
public static class TypographyHelper
{
    public const double MinFontSize = 12;
    public const double MaxFontSize = 32;
    public const double MinLineSpacing = 1.2;
    public const double MaxLineSpacing = 2.2;
    public const double MinWidth = 380;
    public const double MaxWidth = 700;
    public const double MinParagraphSpacing = 0;
    public const double MaxParagraphSpacing = 24;

    public static TypographySettings Normalize(TypographySettings? settings)
    {
        settings ??= new TypographySettings();

        return new TypographySettings
        {
            FontFamily = NormalizeFontFamily(settings.FontFamily),
            FontSize = ClampRound(settings.FontSize, MinFontSize, MaxFontSize, 0),
            LineSpacing = ClampRound(settings.LineSpacing, MinLineSpacing, MaxLineSpacing, 1),
            MaxWidth = ClampRound(settings.MaxWidth, MinWidth, MaxWidth, 0),
            ParagraphSpacing = ClampRound(
                settings.ParagraphSpacing, MinParagraphSpacing, MaxParagraphSpacing, 0),
            Alignment = NormalizeAlignment(settings.Alignment)
        };
    }

    public static string NormalizeFontFamily(string? fontFamily)
    {
        if (string.IsNullOrWhiteSpace(fontFamily))
            return TypographySettings.DefaultFontFamily;

        var value = fontFamily.Trim();
        return value.Length > 120 ? value[..120] : value;
    }

    public static string NormalizeAlignment(string? alignment)
    {
        return string.Equals(alignment?.Trim(), "justify", StringComparison.OrdinalIgnoreCase)
            ? "justify"
            : TypographySettings.DefaultAlignment;
    }

    public static bool IsJustified(TypographySettings settings) =>
        string.Equals(NormalizeAlignment(settings.Alignment), "justify", StringComparison.Ordinal);

    public static double GetLineHeight(TypographySettings settings)
    {
        var size = ClampRound(settings.FontSize, MinFontSize, MaxFontSize, 0);
        var spacing = ClampRound(settings.LineSpacing, MinLineSpacing, MaxLineSpacing, 1);
        return Math.Round(size * spacing, 1);
    }

    public static TypographySettings Read(IReadOnlyDictionary<string, object?> preferences)
    {
        return Normalize(new TypographySettings
        {
            FontFamily = ReadString(preferences, "typography_font", TypographySettings.DefaultFontFamily),
            FontSize = ReadDouble(preferences, "typography_size", TypographySettings.DefaultFontSize),
            LineSpacing = ReadDouble(
                preferences, "typography_line_spacing", TypographySettings.DefaultLineSpacing),
            MaxWidth = ReadDouble(preferences, "typography_width", TypographySettings.DefaultMaxWidth),
            ParagraphSpacing = ReadDouble(
                preferences, "typography_paragraph_spacing", TypographySettings.DefaultParagraphSpacing),
            Alignment = ReadString(
                preferences, "typography_alignment", TypographySettings.DefaultAlignment)
        });
    }

    public static void Write(TypographySettings settings, IDictionary<string, object?> preferences)
    {
        var normalized = Normalize(settings);

        preferences["typography_font"] = normalized.FontFamily;
        preferences["typography_size"] = normalized.FontSize;
        preferences["typography_line_spacing"] = normalized.LineSpacing;
        preferences["typography_width"] = normalized.MaxWidth;
        preferences["typography_paragraph_spacing"] = normalized.ParagraphSpacing;
        preferences["typography_alignment"] = normalized.Alignment;
    }

    private static string ReadString(
        IReadOnlyDictionary<string, object?> preferences, string key, string fallback)
    {
        return preferences.TryGetValue(key, out var value) && value != null
            ? value.ToString() ?? fallback
            : fallback;
    }

    private static double ReadDouble(
        IReadOnlyDictionary<string, object?> preferences, string key, double fallback)
    {
        if (!preferences.TryGetValue(key, out var value) || value == null)
            return fallback;

        try
        {
            return Convert.ToDouble(value, CultureInfo.InvariantCulture);
        }
        catch
        {
            try
            {
                return Convert.ToDouble(value, CultureInfo.CurrentCulture);
            }
            catch
            {
                return fallback;
            }
        }
    }

    private static double ClampRound(double value, double min, double max, int decimals)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
            value = min;

        var clamped = Math.Max(min, Math.Min(max, value));
        return Math.Round(clamped, decimals);
    }
}
