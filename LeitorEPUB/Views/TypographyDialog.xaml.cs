using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using LeitorEPUB.Helpers;
using LeitorEPUB.Models;
using LeitorEPUB.Services;

namespace LeitorEPUB.Views;

public partial class TypographyDialog : Window
{
    private readonly LanguageHelper _lang;
    private readonly bool _rtl;
    private bool _loading = true;

    public TypographySettings Settings { get; private set; }

    public TypographyDialog(TypographySettings settings, LanguageHelper language)
    {
        InitializeComponent();

        _lang = language;
        Settings = TypographyHelper.Normalize(settings);
        _rtl = TextDirectionHelper.IsRightToLeft(language.CurrentLanguage);
        FlowDirection = _rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

        SourceInitialized += (s, e) => ThemeService.ApplyTitleBarTheme(this);
        Loaded += (s, e) => FontCombo.Focus();

        PopulateFonts();
        ApplyLanguage();
        LoadSettings(Settings);
        _loading = false;
        UpdatePreview();
    }

    private void PopulateFonts()
    {
        var fonts = Fonts.SystemFontFamilies
            .Select(font => font.Source)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        if (!fonts.Contains(Settings.FontFamily, StringComparer.OrdinalIgnoreCase))
            fonts.Insert(0, Settings.FontFamily);

        FontCombo.ItemsSource = fonts;
    }

    private void ApplyLanguage()
    {
        Title = _lang.T("typography_title");
        DialogTitle.Text = _lang.T("typography_title");
        IntroText.Text = _lang.T("typography_intro");
        FontLabel.Text = _lang.T("typography_font");
        SizeLabel.Text = _lang.T("typography_size");
        LineSpacingLabel.Text = _lang.T("typography_line_spacing");
        WidthLabel.Text = _lang.T("typography_width");
        ParagraphSpacingLabel.Text = _lang.T("typography_paragraph_spacing");
        AlignmentLabel.Text = _lang.T("typography_alignment");
        PreviewLabel.Text = _lang.T("typography_preview");
        HintText.Text = _lang.T("typography_hint");
        ResetButton.Content = _lang.T("typography_reset");
        ApplyButton.Content = _lang.T("typography_apply");
        CancelButton.Content = _lang.T("cancel");

        AlignmentCombo.Items.Clear();
        AlignmentCombo.Items.Add(new ComboBoxItem
        {
            Content = _lang.T("typography_align_natural"),
            Tag = "left"
        });
        AlignmentCombo.Items.Add(new ComboBoxItem
        {
            Content = _lang.T("typography_align_justify"),
            Tag = "justify"
        });

        PreviewParagraph1.Inlines.Clear();
        PreviewParagraph1.Inlines.Add(new Run(_lang.T("typography_sample")));
        PreviewParagraph2.Inlines.Clear();
        PreviewParagraph2.Inlines.Add(new Run(_lang.T("typography_sample_short")));

        AutomationProperties.SetName(FontCombo, _lang.T("typography_font"));
        AutomationProperties.SetName(SizeSlider, _lang.T("typography_size"));
        AutomationProperties.SetName(LineSpacingSlider, _lang.T("typography_line_spacing"));
        AutomationProperties.SetName(WidthSlider, _lang.T("typography_width"));
        AutomationProperties.SetName(ParagraphSpacingSlider, _lang.T("typography_paragraph_spacing"));
        AutomationProperties.SetName(AlignmentCombo, _lang.T("typography_alignment"));
        AutomationProperties.SetName(PreviewViewer, _lang.T("typography_preview"));
    }

    private void LoadSettings(TypographySettings settings)
    {
        var wasLoading = _loading;
        _loading = true;
        try
        {
            var font = FontCombo.Items
                .Cast<string>()
                .FirstOrDefault(name => string.Equals(
                    name, settings.FontFamily, StringComparison.OrdinalIgnoreCase));

            FontCombo.SelectedItem = font ?? FontCombo.Items.Cast<string>().FirstOrDefault();
            SizeSlider.Value = settings.FontSize;
            LineSpacingSlider.Value = settings.LineSpacing;
            WidthSlider.Value = settings.MaxWidth;
            ParagraphSpacingSlider.Value = settings.ParagraphSpacing;
            SelectAlignment(settings.Alignment);
            UpdateValueLabels();
        }
        finally
        {
            _loading = wasLoading;
        }

        if (!wasLoading)
            UpdatePreview();
    }

    private void SelectAlignment(string alignment)
    {
        foreach (var item in AlignmentCombo.Items.OfType<ComboBoxItem>())
        {
            if (string.Equals(item.Tag?.ToString(), alignment, StringComparison.OrdinalIgnoreCase))
            {
                AlignmentCombo.SelectedItem = item;
                return;
            }
        }

        AlignmentCombo.SelectedIndex = 0;
    }

    private void UpdateValueLabels()
    {
        SizeValue.Text = SizeSlider.Value.ToString("0") + " px";
        LineSpacingValue.Text = LineSpacingSlider.Value.ToString("0.0") + "x";
        WidthValue.Text = WidthSlider.Value.ToString("0") + " px";
        ParagraphSpacingValue.Text = ParagraphSpacingSlider.Value.ToString("0") + " px";
    }

    private void UpdatePreview()
    {
        var settings = ReadSettingsFromControls();
        Settings = settings;

        PreviewBorder.Width = settings.MaxWidth;
        PreviewDocument.FontFamily = new FontFamily(settings.FontFamily);
        PreviewDocument.FontSize = settings.FontSize;
        PreviewDocument.LineHeight = TypographyHelper.GetLineHeight(settings);
        PreviewDocument.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        PreviewDocument.FlowDirection = _rtl
            ? FlowDirection.RightToLeft
            : FlowDirection.LeftToRight;

        var alignment = GetTextAlignment(settings);
        PreviewParagraph1.TextAlignment = alignment;
        PreviewParagraph2.TextAlignment = alignment;
        PreviewParagraph1.Margin = new Thickness(0, 0, 0, settings.ParagraphSpacing);
        PreviewParagraph2.Margin = new Thickness(0, 0, 0, settings.ParagraphSpacing);
    }

    private TextAlignment GetTextAlignment(TypographySettings settings)
    {
        if (TypographyHelper.IsJustified(settings))
            return TextAlignment.Justify;

        return _rtl ? TextAlignment.Right : TextAlignment.Left;
    }

    private TypographySettings ReadSettingsFromControls()
    {
        var font = FontCombo.SelectedItem as string;
        var alignment = (AlignmentCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString();

        return TypographyHelper.Normalize(new TypographySettings
        {
            FontFamily = font ?? TypographySettings.DefaultFontFamily,
            FontSize = SizeSlider.Value,
            LineSpacing = LineSpacingSlider.Value,
            MaxWidth = WidthSlider.Value,
            ParagraphSpacing = ParagraphSpacingSlider.Value,
            Alignment = alignment ?? TypographySettings.DefaultAlignment
        });
    }

    private void OnSettingChanged()
    {
        if (_loading)
            return;

        UpdateValueLabels();
        UpdatePreview();
    }

    private void FontCombo_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        OnSettingChanged();

    private void AlignmentCombo_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        OnSettingChanged();

    private void Slider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) =>
        OnSettingChanged();

    private void ResetButton_Click(object sender, RoutedEventArgs e) =>
        LoadSettings(new TypographySettings());

    private void ApplyButton_Click(object sender, RoutedEventArgs e)
    {
        Settings = ReadSettingsFromControls();
        DialogResult = true;
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }
}
