using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using LeitorEPUB.Helpers;
using LeitorEPUB.Services;

namespace LeitorEPUB.Views;

public sealed class VoiceOption
{
    public VoiceOption(VoiceInfo voice)
    {
        Voice = voice;
    }

    public VoiceInfo Voice { get; }

    public string DisplayName => VoiceHelper.GetLabel(Voice);

    public string Details
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(Voice.Name) &&
                !string.Equals(Voice.Name, DisplayName, StringComparison.OrdinalIgnoreCase))
            {
                parts.Add(Voice.Name);
            }

            if (!string.IsNullOrWhiteSpace(Voice.Culture?.DisplayName))
                parts.Add(Voice.Culture.DisplayName);

            return string.Join(" · ", parts);
        }
    }
}

public sealed class VoiceSelectionDialog : Window
{
    private readonly List<VoiceInfo> _allVoices;
    private readonly LanguageHelper _lang;
    private readonly TextBox _filterBox;
    private readonly ListBox _voiceList;
    private VoiceInfo? _selectedVoice;

    public VoiceInfo? SelectedVoice => _selectedVoice;

    public VoiceSelectionDialog(List<VoiceInfo> voices, VoiceInfo? currentVoice, LanguageHelper? language = null)
    {
        _allVoices = voices ?? new List<VoiceInfo>();
        _lang = language ?? new LanguageHelper();

        Ui.InitDialog(this, _lang.T("dialogs_select_voice"), 440, 520, 360, 320);

        var root = new Grid
        {
            Margin = new Thickness(15),
            RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto")
        };

        var title = Ui.Text(_lang.T("dialogs_choose_voice"), 14, FontWeight.Bold);
        title.Margin = new Thickness(0, 0, 0, 10);
        root.Children.Add(title);

        var filterPanel = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        var filterLabel = Ui.Text(_lang.T("dialogs_filter"), 13);
        filterLabel.Margin = new Thickness(0, 0, 0, 4);
        _filterBox = new TextBox { Padding = new Thickness(6) };
        _filterBox.TextChanged += (_, _) => ApplyFilter();
        filterPanel.Children.Add(filterLabel);
        filterPanel.Children.Add(_filterBox);
        Grid.SetRow(filterPanel, 1);
        root.Children.Add(filterPanel);

        _voiceList = new ListBox
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0)
        };
        _voiceList.DoubleTapped += (_, _) => SelectCurrent();
        var listBorder = new Border { Child = _voiceList };
        listBorder.Classes.Add("textbg");
        listBorder.Classes.Add("bordered");
        Grid.SetRow(listBorder, 2);
        root.Children.Add(listBorder);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 15, 0, 0),
            Spacing = 10
        };
        var okButton = Ui.Button(Ui.CommonText("ok"), SelectCurrent, "choice", width: 80, height: 30);
        okButton.IsDefault = true;
        var cancelButton = Ui.Button(_lang.T("cancel"), () => Close(false), "choice", width: 80, height: 30);
        cancelButton.IsCancel = true;
        buttons.Children.Add(okButton);
        buttons.Children.Add(cancelButton);
        Grid.SetRow(buttons, 3);
        root.Children.Add(buttons);

        Content = root;
        Populate(_allVoices, currentVoice, null);
        Opened += (_, _) => _filterBox.Focus();
    }

    private void ApplyFilter()
    {
        var filter = (_filterBox.Text ?? string.Empty).ToLowerInvariant().Trim();
        if (filter.Length == 0)
        {
            Populate(_allVoices, null, CurrentSelectedVoice());
            return;
        }

        var filtered = _allVoices.Where(v =>
        {
            var label = VoiceHelper.GetLabel(v).ToLowerInvariant();
            var name = (v.Name ?? string.Empty).ToLowerInvariant();
            var culture = v.Culture?.EnglishName?.ToLowerInvariant() ?? string.Empty;
            var lang = v.Culture?.NativeName?.ToLowerInvariant() ?? string.Empty;

            return label.Contains(filter, StringComparison.Ordinal) ||
                   name.Contains(filter, StringComparison.Ordinal) ||
                   culture.Contains(filter, StringComparison.Ordinal) ||
                   lang.Contains(filter, StringComparison.Ordinal);
        }).ToList();

        Populate(filtered, null, CurrentSelectedVoice());
    }

    private VoiceInfo? CurrentSelectedVoice()
    {
        if (_voiceList.SelectedItem is ListBoxItem { Tag: VoiceOption option })
            return option.Voice;

        return _selectedVoice;
    }

    private void Populate(List<VoiceInfo> voices, VoiceInfo? preferred, VoiceInfo? preserve)
    {
        _voiceList.Items.Clear();
        var options = voices
            .Select(v => new VoiceOption(v))
            .OrderBy(o => o.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        foreach (var option in options)
        {
            var visual = new StackPanel { Margin = new Thickness(2) };
            var name = Ui.Text(option.DisplayName, 13, FontWeight.SemiBold);
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            var details = Ui.Text(option.Details, 11);
            details.Opacity = 0.7;
            details.TextTrimming = TextTrimming.CharacterEllipsis;
            details.Margin = new Thickness(0, 2, 0, 0);
            visual.Children.Add(name);
            visual.Children.Add(details);
            _voiceList.Items.Add(new ListBoxItem { Content = visual, Tag = option });
        }

        var target = preferred ?? preserve;
        var selectIndex = -1;
        if (target != null)
        {
            for (var i = 0; i < options.Count; i++)
            {
                if (string.Equals(options[i].Voice.Name, target.Name, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(options[i].DisplayName, VoiceHelper.GetLabel(target),
                        StringComparison.OrdinalIgnoreCase))
                {
                    selectIndex = i;
                    break;
                }
            }
        }

        if (selectIndex < 0 && options.Count > 0)
            selectIndex = 0;

        if (selectIndex >= 0)
        {
            _voiceList.SelectedIndex = selectIndex;
            var item = _voiceList.Items[selectIndex];
            if (item != null)
                _voiceList.ScrollIntoView(item);
        }
    }

    private void SelectCurrent()
    {
        if (_voiceList.SelectedItem is not ListBoxItem { Tag: VoiceOption option })
            return;

        _selectedVoice = option.Voice;
        Close(true);
    }
}
