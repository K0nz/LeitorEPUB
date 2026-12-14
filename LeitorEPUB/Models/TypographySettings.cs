namespace LeitorEPUB.Models;

/// <summary>
/// Preferências visuais do texto. A leitura em voz alta não usa estes valores;
/// eles existem apenas para quem também quer acompanhar com os olhos.
/// </summary>
public sealed class TypographySettings
{
    public const string DefaultFontFamily = "Segoe UI";
    public const double DefaultFontSize = 17;
    public const double DefaultLineSpacing = 1.6;
    public const double DefaultMaxWidth = 600;
    public const double DefaultParagraphSpacing = 10;
    public const string DefaultAlignment = "left";

    public string FontFamily { get; set; } = DefaultFontFamily;
    public double FontSize { get; set; } = DefaultFontSize;
    public double LineSpacing { get; set; } = DefaultLineSpacing;
    public double MaxWidth { get; set; } = DefaultMaxWidth;
    public double ParagraphSpacing { get; set; } = DefaultParagraphSpacing;
    public string Alignment { get; set; } = DefaultAlignment;
}
