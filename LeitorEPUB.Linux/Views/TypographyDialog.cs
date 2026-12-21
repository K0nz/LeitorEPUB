using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using LeitorEPUB.Helpers;
using LeitorEPUB.Models;

namespace LeitorEPUB.Views;

/// <summary>Diálogo de tipografia da leitura (versão Avalonia).</summary>
public sealed class TypographyDialog : Window
{
    private readonly LanguageHelper _lang;
    private readonly bool _rtl;
    private bool _loading = true;

    private readonly TextBlock _titleBlock;
    private readonly TextBlock _introText;
    private readonly TextBlock _fontLabel;
    private readonly ComboBox _fontCombo;
    private readonly TextBlock _sizeLabel;
    private readonly Slider _sizeSlider;
    private readonly TextBlock _sizeValue;
    private readonly TextBlock _lineSpacingLabel;
    private readonly Slider _lineSpacingSlider;
    private readonly TextBlock _lineSpacingValue;
    private readonly TextBlock _widthLabel;
    private readonly Slider _widthSlider;
    private readonly TextBlock _widthValue;
    private readonly TextBlock _paragraphSpacingLabel;
    private readonly Slider _paragraphSpacingSlider;
    private readonly TextBlock _paragraphSpacingValue;
    private readonly TextBlock _alignmentLabel;
    private readonly ComboBox _alignmentCombo;
    private readonly TextBlock _previewLabel;
    private readonly Border _previewBorder;
    private readonly TextBlock _previewParagraph1;
    private readonly TextBlock _previewParagraph2;
    private readonly TextBlock _hintText;
    private readonly Button _resetButton;
    private readonly Button _cancelButton;
    private readonly Button _applyButton;

    public TypographySettings Settings { get; private set; }

    public TypographyDialog(TypographySettings settings, LanguageHelper language)
    {
        _lang = language;
        Settings = TypographyHelper.Normalize(settings);
        _rtl = TextDirectionHelper.IsRightToLeft(language.CurrentLanguage);

        Ui.InitDialog(this, _lang.T("typography_title"), 820, 720, 720, 620);

        var root = new Grid
        {
            Margin = new Thickness(18),
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,*,Auto,Auto")
        };

        _titleBlock = Ui.Text(_lang.T("typography_title"), 16, FontWeight.Bold);
        _titleBlock.Margin = new Thickness(0, 0, 0, 6);
        root.Children.Add(_titleBlock);

        _introText = Ui.Text(_lang.T("typography_intro"), 13, wrap: true);
        _introText.Opacity = 0.8;
        _introText.Margin = new Thickness(0, 0, 0, 14);
        Grid.SetRow(_introText, 1);
        root.Children.Add(_introText);

        var form = new Grid
        {
            Margin = new Thickness(0, 0, 0, 10),
            ColumnDefinitions = new ColumnDefinitions("150,*,72"),
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,Auto,Auto")
        };

        _fontLabel = MakeLabel(_lang.T("typography_font"), 12);
        form.Children.Add(_fontLabel);
        _fontCombo = new ComboBox
        {
            Height = 30,
            Padding = new Thickness(4),
            MaxDropDownHeight = 280,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(0, 0, 0, 10)
        };
        _fontCombo.SelectionChanged += (_, _) => OnSettingChanged();
        Grid.SetColumn(_fontCombo, 1);
        Grid.SetColumnSpan(_fontCombo, 2);
        form.Children.Add(_fontCombo);

        _sizeLabel = MakeLabel(_lang.T("typography_size"), 13);
        Grid.SetRow(_sizeLabel, 1);
        form.Children.Add(_sizeLabel);
        _sizeSlider = MakeSlider(TypographyHelper.MinFontSize, TypographyHelper.MaxFontSize, 1, 1, 2);
        _sizeSlider.ValueChanged += (_, _) => OnSettingChanged();
        Grid.SetRow(_sizeSlider, 1);
        Grid.SetColumn(_sizeSlider, 1);
        form.Children.Add(_sizeSlider);
        _sizeValue = MakeValueText();
        Grid.SetRow(_sizeValue, 1);
        Grid.SetColumn(_sizeValue, 2);
        form.Children.Add(_sizeValue);

        _lineSpacingLabel = MakeLabel(_lang.T("typography_line_spacing"), 13);
        Grid.SetRow(_lineSpacingLabel, 2);
        form.Children.Add(_lineSpacingLabel);
        _lineSpacingSlider = MakeSlider(TypographyHelper.MinLineSpacing, TypographyHelper.MaxLineSpacing, 0.1, 0.1, 0.2);
        _lineSpacingSlider.ValueChanged += (_, _) => OnSettingChanged();
        Grid.SetRow(_lineSpacingSlider, 2);
        Grid.SetColumn(_lineSpacingSlider, 1);
        form.Children.Add(_lineSpacingSlider);
        _lineSpacingValue = MakeValueText();
        Grid.SetRow(_lineSpacingValue, 2);
        Grid.SetColumn(_lineSpacingValue, 2);
        form.Children.Add(_lineSpacingValue);

        _widthLabel = MakeLabel(_lang.T("typography_width"), 13);
        Grid.SetRow(_widthLabel, 3);
        form.Children.Add(_widthLabel);
        _widthSlider = MakeSlider(TypographyHelper.MinWidth, TypographyHelper.MaxWidth, 10, 10, 50);
        _widthSlider.ValueChanged += (_, _) => OnSettingChanged();
        Grid.SetRow(_widthSlider, 3);
        Grid.SetColumn(_widthSlider, 1);
        form.Children.Add(_widthSlider);
        _widthValue = MakeValueText();
        Grid.SetRow(_widthValue, 3);
        Grid.SetColumn(_widthValue, 2);
        form.Children.Add(_widthValue);

        _paragraphSpacingLabel = MakeLabel(_lang.T("typography_paragraph_spacing"), 13, wrap: true);
        Grid.SetRow(_paragraphSpacingLabel, 4);
        form.Children.Add(_paragraphSpacingLabel);
        _paragraphSpacingSlider = MakeSlider(
            TypographyHelper.MinParagraphSpacing, TypographyHelper.MaxParagraphSpacing, 1, 1, 4);
        _paragraphSpacingSlider.ValueChanged += (_, _) => OnSettingChanged();
        Grid.SetRow(_paragraphSpacingSlider, 4);
        Grid.SetColumn(_paragraphSpacingSlider, 1);
        form.Children.Add(_paragraphSpacingSlider);
        _paragraphSpacingValue = MakeValueText();
        Grid.SetRow(_paragraphSpacingValue, 4);
        Grid.SetColumn(_paragraphSpacingValue, 2);
        form.Children.Add(_paragraphSpacingValue);

        _alignmentLabel = MakeLabel(_lang.T("typography_alignment"), 13);
        Grid.SetRow(_alignmentLabel, 5);
        form.Children.Add(_alignmentLabel);
        _alignmentCombo = new ComboBox
        {
            Height = 30,
            Padding = new Thickness(4),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        _alignmentCombo.SelectionChanged += (_, _) => OnSettingChanged();
        Grid.SetRow(_alignmentCombo, 5);
        Grid.SetColumn(_alignmentCombo, 1);
        Grid.SetColumnSpan(_alignmentCombo, 2);
        form.Children.Add(_alignmentCombo);

        Grid.SetRow(form, 2);
        root.Children.Add(form);

        _previewLabel = Ui.Text(_lang.T("typography_preview"), 12, FontWeight.SemiBold);
        _previewLabel.Margin = new Thickness(0, 0, 0, 6);
        Grid.SetRow(_previewLabel, 3);
        root.Children.Add(_previewLabel);

        _previewParagraph1 = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap
        };
        _previewParagraph2 = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap
        };

        var previewStack = new StackPanel { Margin = new Thickness(16, 12) };
        previewStack.Children.Add(_previewParagraph1);
        previewStack.Children.Add(_previewParagraph2);
        _previewBorder = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Stretch,
            Child = new ScrollViewer
            {
                Content = previewStack,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            }
        };
        _previewBorder.Classes.Add("textbg");
        _previewBorder.Classes.Add("bordered");
        Grid.SetRow(_previewBorder, 4);
        root.Children.Add(_previewBorder);

        _hintText = Ui.Text(_lang.T("typography_hint"), 11, wrap: true);
        _hintText.Opacity = 0.75;
        _hintText.Margin = new Thickness(0, 8, 0, 0);
        Grid.SetRow(_hintText, 5);
        root.Children.Add(_hintText);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0),
            Spacing = 10
        };
        _resetButton = Ui.Button(_lang.T("typography_reset"), () => LoadSettings(new TypographySettings()),
            "control", minWidth: 130, height: 32);
        _cancelButton = Ui.Button(_lang.T("cancel"), () => Close(false), "control", minWidth: 90, height: 32);
        _cancelButton.IsCancel = true;
        _applyButton = Ui.Button(_lang.T("typography_apply"), Apply, "control", minWidth: 90, height: 32);
        _applyButton.IsDefault = true;
        buttons.Children.Add(_resetButton);
        buttons.Children.Add(_cancelButton);
        buttons.Children.Add(_applyButton);
        Grid.SetRow(buttons, 6);
        root.Children.Add(buttons);

        Content = root;
        FlowDirection = _rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

        PopulateFonts();
        ApplyLanguage();
        LoadSettings(Settings);
        _loading = false;
        UpdatePreview();

        Opened += (_, _) => _fontCombo.Focus();
    }

    private static TextBlock MakeLabel(string text, double fontSize, bool wrap = false)
    {
        var block = Ui.Text(text, fontSize, wrap: wrap);
        block.VerticalAlignment = VerticalAlignment.Center;
        block.Margin = new Thickness(0, 0, 12, 10);
        return block;
    }

    private static Slider MakeSlider(double min, double max, double tick, double small, double large)
    {
        return new Slider
        {
            Minimum = min,
            Maximum = max,
            TickFrequency = tick,
            IsSnapToTickEnabled = true,
            SmallChange = small,
            LargeChange = large,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 10)
        };
    }

    private static TextBlock MakeValueText()
    {
        var block = Ui.Text(string.Empty, 13, align: TextAlignment.Right);
        block.VerticalAlignment = VerticalAlignment.Center;
        block.Margin = new Thickness(396, 0, 0, 10);
        block.Width = 64;
        return block;
    }

    private void PopulateFonts()
    {
        var fonts = new List<string>();
        try
        {
            fonts.AddRange(FontManager.Current.SystemFonts
                .Select(f => f.Name)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase));
        }
        catch
        {
            fonts.AddRange(new[] { "Inter", "Noto Sans", "DejaVu Sans", "Liberation Sans" });
        }

        if (fonts.Count == 0)
            fonts.AddRange(new[] { "Inter", "Noto Sans", "DejaVu Sans", "Liberation Sans" });

        if (!fonts.Contains(Settings.FontFamily, StringComparer.OrdinalIgnoreCase))
            fonts.Insert(0, Settings.FontFamily);

        _fontCombo.ItemsSource = fonts;
    }

    private void ApplyLanguage()
    {
        Title = _lang.T("typography_title");
        _titleBlock.Text = _lang.T("typography_title");
        _introText.Text = _lang.T("typography_intro");
        _fontLabel.Text = _lang.T("typography_font");
        _sizeLabel.Text = _lang.T("typography_size");
        _lineSpacingLabel.Text = _lang.T("typography_line_spacing");
        _widthLabel.Text = _lang.T("typography_width");
        _paragraphSpacingLabel.Text = _lang.T("typography_paragraph_spacing");
        _alignmentLabel.Text = _lang.T("typography_alignment");
        _previewLabel.Text = _lang.T("typography_preview");
        _hintText.Text = _lang.T("typography_hint");
        _resetButton.Content = _lang.T("typography_reset");
        _applyButton.Content = _lang.T("typography_apply");
        _cancelButton.Content = _lang.T("cancel");

        _alignmentCombo.Items.Clear();
        _alignmentCombo.Items.Add(new ComboBoxItem
        {
            Content = _lang.T("typography_align_natural"),
            Tag = "left"
        });
        _alignmentCombo.Items.Add(new ComboBoxItem
        {
            Content = _lang.T("typography_align_justify"),
            Tag = "justify"
        });

        _previewParagraph1.Text = _lang.T("typography_sample");
        _previewParagraph2.Text = _lang.T("typography_sample_short");

        Ui.SetName(_fontCombo, _lang.T("typography_font"));
        Ui.SetName(_sizeSlider, _lang.T("typography_size"));
        Ui.SetName(_lineSpacingSlider, _lang.T("typography_line_spacing"));
        Ui.SetName(_widthSlider, _lang.T("typography_width"));
        Ui.SetName(_paragraphSpacingSlider, _lang.T("typography_paragraph_spacing"));
        Ui.SetName(_alignmentCombo, _lang.T("typography_alignment"));
        Ui.SetName(_previewBorder, _lang.T("typography_preview"));
    }

    private void LoadSettings(TypographySettings settings)
    {
        var wasLoading = _loading;
        _loading = true;
        try
        {
            var fonts = (_fontCombo.ItemsSource as IEnumerable<string>)?.ToList() ?? new List<string>();
            var font = fonts.FirstOrDefault(name => string.Equals(
                name, settings.FontFamily, StringComparison.OrdinalIgnoreCase));
            _fontCombo.SelectedItem = font ?? fonts.FirstOrDefault();
            _sizeSlider.Value = settings.FontSize;
            _lineSpacingSlider.Value = settings.LineSpacing;
            _widthSlider.Value = settings.MaxWidth;
            _paragraphSpacingSlider.Value = settings.ParagraphSpacing;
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
        foreach (var item in _alignmentCombo.Items.OfType<ComboBoxItem>())
        {
            if (string.Equals(item.Tag?.ToString(), alignment, StringComparison.OrdinalIgnoreCase))
            {
                _alignmentCombo.SelectedItem = item;
                return;
            }
        }

        _alignmentCombo.SelectedIndex = 0;
    }

    private void UpdateValueLabels()
    {
        _sizeValue.Text = _sizeSlider.Value.ToString("0") + " px";
        _lineSpacingValue.Text = _lineSpacingSlider.Value.ToString("0.0") + "x";
        _widthValue.Text = _widthSlider.Value.ToString("0") + " px";
        _paragraphSpacingValue.Text = _paragraphSpacingSlider.Value.ToString("0") + " px";
    }

    private void UpdatePreview()
    {
        var settings = ReadSettingsFromControls();
        Settings = settings;

        _previewBorder.Width = settings.MaxWidth;
        var family = new FontFamily(settings.FontFamily);
        var alignment = GetTextAlignment(settings);
        var lineHeight = TypographyHelper.GetLineHeight(settings);
        var direction = _rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

        foreach (var paragraph in new[] { _previewParagraph1, _previewParagraph2 })
        {
            paragraph.FontFamily = family;
            paragraph.FontSize = settings.FontSize;
            paragraph.LineHeight = lineHeight;
            paragraph.TextAlignment = alignment;
            paragraph.FlowDirection = direction;
            paragraph.Margin = new Thickness(0, 0, 0, settings.ParagraphSpacing);
        }
    }

    private TextAlignment GetTextAlignment(TypographySettings settings)
    {
        if (TypographyHelper.IsJustified(settings))
            return TextAlignment.Justify;

        return _rtl ? TextAlignment.Right : TextAlignment.Left;
    }

    private TypographySettings ReadSettingsFromControls()
    {
        var font = _fontCombo.SelectedItem as string;
        var alignment = (_alignmentCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString();

        return TypographyHelper.Normalize(new TypographySettings
        {
            FontFamily = font ?? TypographySettings.DefaultFontFamily,
            FontSize = _sizeSlider.Value,
            LineSpacing = _lineSpacingSlider.Value,
            MaxWidth = _widthSlider.Value,
            ParagraphSpacing = _paragraphSpacingSlider.Value,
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

    private void Apply()
    {
        Settings = ReadSettingsFromControls();
        Close(true);
    }
}
