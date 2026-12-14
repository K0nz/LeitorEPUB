using LeitorEPUB.Helpers;
using LeitorEPUB.Models;

namespace LeitorEPUB.Tests;

public class TypographyHelperTests
{
    [Fact]
    public void NormalizeUsesDefaultsWhenSettingsAreNull()
    {
        var settings = TypographyHelper.Normalize(null);

        Assert.Equal(TypographySettings.DefaultFontFamily, settings.FontFamily);
        Assert.Equal(TypographySettings.DefaultFontSize, settings.FontSize);
        Assert.Equal(TypographySettings.DefaultLineSpacing, settings.LineSpacing);
        Assert.Equal(TypographySettings.DefaultMaxWidth, settings.MaxWidth);
        Assert.Equal(TypographySettings.DefaultParagraphSpacing, settings.ParagraphSpacing);
        Assert.Equal(TypographySettings.DefaultAlignment, settings.Alignment);
    }

    [Theory]
    [InlineData(8, 12)]
    [InlineData(17, 17)]
    [InlineData(40, 32)]
    public void NormalizeClampsFontSize(double value, double expected)
    {
        var settings = TypographyHelper.Normalize(new TypographySettings { FontSize = value });

        Assert.Equal(expected, settings.FontSize);
    }

    [Fact]
    public void NormalizeClampsLineSpacingWidthAndParagraphSpacing()
    {
        var settings = TypographyHelper.Normalize(new TypographySettings
        {
            LineSpacing = 9,
            MaxWidth = 10,
            ParagraphSpacing = 90
        });

        Assert.Equal(TypographyHelper.MaxLineSpacing, settings.LineSpacing);
        Assert.Equal(TypographyHelper.MinWidth, settings.MaxWidth);
        Assert.Equal(TypographyHelper.MaxParagraphSpacing, settings.ParagraphSpacing);
    }

    [Theory]
    [InlineData(null, "left")]
    [InlineData("", "left")]
    [InlineData("LEFT", "left")]
    [InlineData("justify", "justify")]
    [InlineData("JUSTIFY", "justify")]
    [InlineData("center", "left")]
    public void NormalizeAlignmentAcceptsOnlyLeftOrJustify(string? value, string expected)
    {
        Assert.Equal(expected, TypographyHelper.NormalizeAlignment(value));
    }

    [Fact]
    public void NormalizeFontFamilyFallsBackAndTrims()
    {
        Assert.Equal(TypographySettings.DefaultFontFamily,
            TypographyHelper.NormalizeFontFamily("  "));
        Assert.Equal("Georgia", TypographyHelper.NormalizeFontFamily("  Georgia  "));
    }

    [Fact]
    public void ReadUsesDefaultsForMissingPreferences()
    {
        var settings = TypographyHelper.Read(new Dictionary<string, object?>());

        Assert.Equal(TypographySettings.DefaultFontFamily, settings.FontFamily);
        Assert.Equal(TypographySettings.DefaultFontSize, settings.FontSize);
        Assert.Equal(TypographySettings.DefaultLineSpacing, settings.LineSpacing);
        Assert.Equal(TypographySettings.DefaultMaxWidth, settings.MaxWidth);
        Assert.Equal(TypographySettings.DefaultParagraphSpacing, settings.ParagraphSpacing);
        Assert.Equal(TypographySettings.DefaultAlignment, settings.Alignment);
    }

    [Fact]
    public void ReadConvertsStoredValuesAndNormalizesThem()
    {
        var preferences = new Dictionary<string, object?>
        {
            ["typography_font"] = "Georgia",
            ["typography_size"] = 20.0,
            ["typography_line_spacing"] = 1.8,
            ["typography_width"] = 500.0,
            ["typography_paragraph_spacing"] = 4.0,
            ["typography_alignment"] = "JUSTIFY"
        };

        var settings = TypographyHelper.Read(preferences);

        Assert.Equal("Georgia", settings.FontFamily);
        Assert.Equal(20, settings.FontSize);
        Assert.Equal(1.8, settings.LineSpacing, 3);
        Assert.Equal(500, settings.MaxWidth);
        Assert.Equal(4, settings.ParagraphSpacing);
        Assert.Equal("justify", settings.Alignment);
    }

    [Fact]
    public void WriteStoresNormalizedValuesAndRoundTrips()
    {
        var preferences = new Dictionary<string, object?>();
        var original = new TypographySettings
        {
            FontFamily = "Cambria",
            FontSize = 22,
            LineSpacing = 1.7,
            MaxWidth = 640,
            ParagraphSpacing = 6,
            Alignment = "justify"
        };

        TypographyHelper.Write(original, preferences);
        var restored = TypographyHelper.Read(preferences);

        Assert.Equal("Cambria", restored.FontFamily);
        Assert.Equal(22, restored.FontSize);
        Assert.Equal(1.7, restored.LineSpacing, 3);
        Assert.Equal(640, restored.MaxWidth);
        Assert.Equal(6, restored.ParagraphSpacing);
        Assert.Equal("justify", restored.Alignment);
    }

    [Fact]
    public void GetLineHeightMultipliesSizeBySpacing()
    {
        var settings = new TypographySettings { FontSize = 17, LineSpacing = 1.6 };

        Assert.Equal(27.2, TypographyHelper.GetLineHeight(settings), 1);
    }

    [Fact]
    public void IsJustifiedOnlyAcceptsJustify()
    {
        Assert.True(TypographyHelper.IsJustified(new TypographySettings { Alignment = "justify" }));
        Assert.False(TypographyHelper.IsJustified(new TypographySettings { Alignment = "left" }));
        Assert.False(TypographyHelper.IsJustified(new TypographySettings { Alignment = "center" }));
    }
}
