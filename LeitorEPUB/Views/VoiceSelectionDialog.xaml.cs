using System.Collections.Generic;
using System.Linq;
using System.Speech.Synthesis;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LeitorEPUB.Services;

namespace LeitorEPUB.Views;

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

        // Popula a lista com todas as vozes
        RefreshList(_allVoices);

        // Seleciona a voz atual, se existir
        if (currentVoice != null)
        {
            for (int i = 0; i < VoiceListBox.Items.Count; i++)
            {
                var v = (VoiceInfo)VoiceListBox.Items[i];
                if ((v.Description != null && v.Description == currentVoice.Description) ||
                    (v.Name != null && v.Name == currentVoice.Name))
                {
                    VoiceListBox.SelectedIndex = i;
                    VoiceListBox.ScrollIntoView(VoiceListBox.Items[i]);
                    break;
                }
            }
        }

        // Se nada selecionado, seleciona a primeira voz
        if (VoiceListBox.SelectedIndex < 0 && VoiceListBox.Items.Count > 0)
        {
            VoiceListBox.SelectedIndex = 0;
        }

        // Foco no campo de filtro
        Loaded += (s, e) => FilterTextBox.Focus();
    }

    private void RefreshList(List<VoiceInfo> voices)
    {
        // Ordena por descrição para facilitar a busca
        var sorted = voices
            .OrderBy(v => (v.Description ?? v.Name ?? "").ToLower())
            .ToList();

        var selected = VoiceListBox.SelectedItem as VoiceInfo;

        VoiceListBox.ItemsSource = null;
        VoiceListBox.ItemsSource = sorted;

        if (selected != null)
        {
            var match = sorted.FirstOrDefault(v =>
                v.Description == selected.Description && v.Name == selected.Name);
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

        var filter = FilterTextBox.Text.ToLower().Trim();

        if (string.IsNullOrEmpty(filter))
        {
            RefreshList(_allVoices);
        }
        else
        {
            var filtered = _allVoices.Where(v =>
            {
                var desc = (v.Description ?? "").ToLower();
                var name = (v.Name ?? "").ToLower();
                var culture = v.Culture?.EnglishName?.ToLower() ?? "";
                var lang = v.Culture?.NativeName?.ToLower() ?? "";
                
                return desc.Contains(filter) || 
                       name.Contains(filter) || 
                       culture.Contains(filter) ||
                       lang.Contains(filter);
            }).ToList();

            RefreshList(filtered);
        }
    }

    private void VoiceListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (VoiceListBox.SelectedItem is VoiceInfo voice)
        {
            SelectedVoice = voice;
            DialogResult = true;
            Close();
        }
    }

    private void OkButton_Click(object sender, RoutedEventArgs e)
    {
        if (VoiceListBox.SelectedItem is VoiceInfo voice)
        {
            SelectedVoice = voice;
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