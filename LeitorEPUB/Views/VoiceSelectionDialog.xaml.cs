using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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

public partial class VoiceSelectionDialog : Window
{
    private readonly List<VoiceInfo> _allVoices;
    public VoiceInfo? SelectedVoice { get; private set; }

    public VoiceSelectionDialog(List<VoiceInfo> voices, VoiceInfo? currentVoice)
    {
        InitializeComponent();

        // Acompanha o tema atual em vez de forçar sempre a barra escura.
        SourceInitialized += (s, e) => ThemeService.ApplyTitleBarTheme(this);

        _allVoices = voices ?? new List<VoiceInfo>();

        RefreshList(_allVoices);

        if (currentVoice != null)
        {
            for (int i = 0; i < VoiceListBox.Items.Count; i++)
            {
                if (VoiceListBox.Items[i] is not VoiceOption option)
                    continue;

                if (string.Equals(option.Voice.Name, currentVoice.Name, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(option.DisplayName, VoiceHelper.GetLabel(currentVoice),
                        StringComparison.OrdinalIgnoreCase))
                {
                    VoiceListBox.SelectedIndex = i;
                    VoiceListBox.ScrollIntoView(VoiceListBox.Items[i]);
                    break;
                }
            }
        }

        if (VoiceListBox.SelectedIndex < 0 && VoiceListBox.Items.Count > 0)
            VoiceListBox.SelectedIndex = 0;

        Loaded += (s, e) => FilterTextBox.Focus();
    }

    private static int EngineRank(VoiceInfo voice)
    {
        if (voice.Name.StartsWith(NeuralVoiceCatalog.KokoroPrefix, StringComparison.OrdinalIgnoreCase))
            return 0;
        if (voice.Name.StartsWith(NeuralVoiceCatalog.PiperPrefix, StringComparison.OrdinalIgnoreCase))
            return 1;
        return 2;
    }

    private void RefreshList(List<VoiceInfo> voices)
    {
        var selected = (VoiceListBox.SelectedItem as VoiceOption)?.Voice;

        var options = voices
            .Select(v => new VoiceOption(v))
            .OrderBy(o => EngineRank(o.Voice))
            .ThenBy(o => o.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        VoiceListBox.ItemsSource = null;
        VoiceListBox.ItemsSource = options;

        if (selected != null)
        {
            var match = options.FirstOrDefault(o =>
                string.Equals(o.Voice.Name, selected.Name, StringComparison.OrdinalIgnoreCase));
            if (match != null)
                VoiceListBox.SelectedItem = match;
        }
    }

    private void FilterTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        // O evento pode disparar durante o InitializeComponent, antes de a
        // lista de vozes ser atribuída.
        if (_allVoices == null)
            return;

        var filter = FilterTextBox.Text.ToLowerInvariant().Trim();

        if (string.IsNullOrEmpty(filter))
        {
            RefreshList(_allVoices);
            return;
        }

        var filtered = _allVoices.Where(v =>
        {
            var label = VoiceHelper.GetLabel(v).ToLowerInvariant();
            var name = (v.Name ?? string.Empty).ToLowerInvariant();
            var culture = v.Culture?.EnglishName?.ToLowerInvariant() ?? string.Empty;
            var lang = v.Culture?.NativeName?.ToLowerInvariant() ?? string.Empty;

            return label.Contains(filter) ||
                   name.Contains(filter) ||
                   culture.Contains(filter) ||
                   lang.Contains(filter);
        }).ToList();

        RefreshList(filtered);
    }

    private void VoiceListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (VoiceListBox.SelectedItem is VoiceOption option)
        {
            SelectedVoice = option.Voice;
            DialogResult = true;
            Close();
        }
    }

    private void OkButton_Click(object sender, RoutedEventArgs e)
    {
        if (VoiceListBox.SelectedItem is VoiceOption option)
        {
            SelectedVoice = option.Voice;
            DialogResult = true;
            Close();
        }
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
