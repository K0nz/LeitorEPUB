using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Speech.Synthesis;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using LeitorEPUB.Models;
using LeitorEPUB.Services;

namespace LeitorEPUB;

public partial class MainWindow : Window
{
    private readonly EpubService _epub = new();
    private readonly TtsService _tts = new();
    private readonly SettingsService _settings = new();
    private readonly Helpers.LanguageHelper _lang = new();
    private bool _tocOpen;
    private bool _ttsErrorShown;
    private bool _voiceMismatchNotified;
    private bool _closing;
    private string _theme = "system";
    private double _currentSpeed = 1.0;
    private static readonly double[] Speeds = { 0.50, 0.75, 1.00, 1.25, 1.50, 1.75, 2.00 };

    private Chapter? _renderedChapter;
    private FlowDocument? _renderedDocument;
    private readonly List<Paragraph> _renderedParagraphs = new();
    private int _highlightedIndex = -1;

    private static readonly Dictionary<string, string> LanguageToTtsCode = new()
    {
        ["ar"] = "ar", ["de"] = "de", ["en"] = "en", ["es"] = "es",
        ["fr"] = "fr", ["hi"] = "hi", ["it"] = "it", ["jp"] = "ja",
        ["ko"] = "ko", ["pt"] = "pt", ["ru"] = "ru", ["zh"] = "zh"
    };

    public MainWindow()
    {
        InitializeComponent();

        _tts.ReadingUpdate += OnReadingUpdate;
        _tts.ReadingEnded += OnReadingEnded;
        _tts.PlaybackFailed += OnPlaybackFailed;

        PreviewKeyDown += Window_PreviewKeyDown;

        Closing += (s, e) =>
        {
            _closing = true;
            _tts.Stop();
            SaveCurrentProgress();
            _tts.Cleanup();
        };

        _theme = _settings.Preferences["theme"]?.ToString() ?? "system";
        ThemeService.ApplyTheme(_theme);

        var langCode = _settings.Preferences["language"]?.ToString() ?? "pt";
        _lang.LoadLanguage(langCode);

        var ttsLang = LanguageToTtsCode.TryGetValue(langCode, out var code) ? code : "pt";
        _tts.SelectVoiceForLanguage(ttsLang);

        var savedVoice = _settings.Preferences["voice"]?.ToString();
        if (!string.IsNullOrEmpty(savedVoice))
            _tts.SetVoiceByDescription(savedVoice);

        Loaded += (s, e) =>
        {
            ThemeService.ApplyTitleBarTheme(this);
            InitSpeed();
            RefreshAllUI();
            UpdateControlsState();
        };
    }

    // ============================================================
    // EVENTOS DO TTS
    // ============================================================

    private void OnReadingUpdate(int index)
    {
        _epub.GlobalIndex = index;
        ShowParagraph();
        UpdateStatusText();
    }

    private void OnReadingEnded()
    {
        PlayButton.Content = _lang.T("toolbar_play");
        if (_closing || !IsLoaded)
            return;

        MessageBox.Show(_lang.T("end_of_book"), _lang.T("end_title"));
    }

    private void OnPlaybackFailed(string message)
    {
        PlayButton.Content = _lang.T("toolbar_play");
        if (_closing || !IsLoaded || _ttsErrorShown)
            return;

        _ttsErrorShown = true;
        MessageBox.Show(message, _lang.T("error"));
    }

    // ============================================================
    // ATALHOS
    // ============================================================

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.O && Keyboard.Modifiers == ModifierKeys.Control)
        {
            OpenEpub_Click(this, new RoutedEventArgs());
            e.Handled = true;
            return;
        }

        if (e.Key == Key.W && Keyboard.Modifiers == ModifierKeys.Control)
        {
            CloseEpub_Click(this, new RoutedEventArgs());
            e.Handled = true;
            return;
        }

        if (e.Key != Key.Space || Keyboard.Modifiers != ModifierKeys.None)
            return;

        // Não sequestra o Espaço de botões, campos editáveis, listas ou menus:
        // isso causava duplo acionamento e impedia a navegação normal.
        if (Keyboard.FocusedElement is ButtonBase or ListBox or ListBoxItem or MenuItem)
            return;

        if (Keyboard.FocusedElement is TextBoxBase textBox && !textBox.IsReadOnly)
            return;

        PlayButton_Click(this, new RoutedEventArgs());
        e.Handled = true;
    }

    // ============================================================
    // VELOCIDADE
    // ============================================================

    private void InitSpeed()
    {
        double savedSpeed = 1.0;
        if (_settings.Preferences.TryGetValue("speed", out var speedObj) && speedObj != null)
        {
            try { savedSpeed = Convert.ToDouble(speedObj); }
            catch { savedSpeed = 1.0; }
        }

        _currentSpeed = ClosestSpeed(savedSpeed);
        _tts.SetSpeed(_currentSpeed);
        UpdateSpeedDisplay();
    }

    private static double ClosestSpeed(double value)
    {
        var nearest = Speeds[0];
        foreach (var speed in Speeds)
        {
            if (Math.Abs(speed - value) < Math.Abs(nearest - value))
                nearest = speed;
        }

        return nearest;
    }

    private void UpdateSpeedDisplay()
    {
        SpeedValue.Text = _currentSpeed.ToString("0.00x");
    }

    private void SpeedMinus_Click(object sender, RoutedEventArgs e)
    {
        var idx = Array.IndexOf(Speeds, _currentSpeed);
        if (idx > 0)
        {
            _currentSpeed = Speeds[idx - 1];
            ApplySpeedChange();
        }
    }

    private void SpeedPlus_Click(object sender, RoutedEventArgs e)
    {
        var idx = Array.IndexOf(Speeds, _currentSpeed);
        if (idx >= 0 && idx < Speeds.Length - 1)
        {
            _currentSpeed = Speeds[idx + 1];
            ApplySpeedChange();
        }
    }

    private void ApplySpeedChange()
    {
        // A nova velocidade é aplicada no próximo parágrafo pelo serviço;
        // não é mais necessário parar e reiniciar a leitura a cada clique.
        _tts.SetSpeed(_currentSpeed);
        _settings.Preferences["speed"] = _currentSpeed;
        _settings.SavePreferences();
        UpdateSpeedDisplay();
    }

    // ============================================================
    // MÉTODOS DE INTERFACE (UI)
    // ============================================================

    private void RefreshAllUI()
    {
        // Menu Arquivo
        MenuFile.Header = _lang.T("menu_file");
        MenuOpen.Header = _lang.T("menu_open_epub");
        MenuCloseEpub.Header = _lang.T("menu_close_epub");
        MenuDelete.Header = _lang.T("menu_delete_data");
        MenuExit.Header = _lang.T("menu_exit");

        // Menu Configurações
        MenuSettings.Header = _lang.T("menu_settings");
        MenuLanguage.Header = _lang.T("settings_language");
        MenuVoice.Header = _lang.T("settings_voice");
        MenuTheme.Header = _lang.T("settings_theme");

        // Submenu Tema
        ThemeLight.Header = _lang.T("themes_light");
        ThemeDark.Header = _lang.T("themes_dark");
        ThemeSystem.Header = _lang.T("themes_system");

        ThemeLight.IsChecked = _theme == "light";
        ThemeDark.IsChecked = _theme == "dark";
        ThemeSystem.IsChecked = _theme == "system";

        // Menu Sobre
        MenuAbout.Header = _lang.T("menu_about");

        // Botões
        PrevButton.Content = _lang.T("toolbar_previous");
        NextButton.Content = _lang.T("toolbar_next");
        TocButton.ToolTip = _lang.T("toolbar_chapters");

        // Play/Pause
        PlayButton.Content = _tts.IsPlaying && !_tts.IsPaused
            ? _lang.T("toolbar_pause")
            : _lang.T("toolbar_play");

        // Velocidade
        SpeedLabel.Text = _lang.T("settings_speed") + ":";
        UpdateSpeedDisplay();

        // Índice
        TocTitle.Text = _lang.T("toolbar_chapters");

        // Status
        if (_epub.HasContent())
            UpdateStatusText();
        else
            StatusText.Text = _lang.T("messages_no_book_open");

        // Título do livro na barra superior
        if (!_epub.HasContent())
            BookTitle.Text = _lang.T("messages_no_book_open");

        // Atualizar checks dos idiomas
        var currentLang = _settings.Preferences["language"]?.ToString() ?? "pt";
        Lang_pt.IsChecked = currentLang == "pt";
        Lang_en.IsChecked = currentLang == "en";
        Lang_es.IsChecked = currentLang == "es";
        Lang_fr.IsChecked = currentLang == "fr";
        Lang_de.IsChecked = currentLang == "de";
        Lang_it.IsChecked = currentLang == "it";
        Lang_ar.IsChecked = currentLang == "ar";
        Lang_hi.IsChecked = currentLang == "hi";
        Lang_zh.IsChecked = currentLang == "zh";
        Lang_jp.IsChecked = currentLang == "jp";
        Lang_ko.IsChecked = currentLang == "ko";
        Lang_ru.IsChecked = currentLang == "ru";
    }

    private void UpdateControlsState()
    {
        var hasBook = _epub.HasContent();

        MenuCloseEpub.IsEnabled = hasBook;
        PrevButton.IsEnabled = hasBook;
        NextButton.IsEnabled = hasBook;
        PlayButton.IsEnabled = hasBook;
        TocButton.IsEnabled = hasBook;
        SpeedMinus.IsEnabled = hasBook;
        SpeedPlus.IsEnabled = hasBook;
    }

    private void UpdateStatusText()
    {
        if (_epub.HasContent())
        {
            var chapter = _epub.GetCurrentChapter();
            var chapterTitle = chapter?.Title ?? string.Empty;
            var format = _lang.T("paragraph_position");

            try
            {
                StatusText.Text = string.Format(format,
                    _epub.GlobalIndex + 1,
                    _epub.GetTotalParagraphs(),
                    _epub.GetProgressPercentage().ToString("F0") + "%",
                    chapterTitle);
            }
            catch
            {
                StatusText.Text = (_epub.GlobalIndex + 1) + "/" + _epub.GetTotalParagraphs();
            }
        }
        else
        {
            StatusText.Text = _lang.T("messages_no_book_open");
        }
    }

    private void ShowParagraph()
    {
        if (!_epub.HasContent())
            return;

        var chapter = _epub.GetCurrentChapter();
        if (chapter == null)
            return;

        Title = _lang.T("title") + " - " + chapter.Title;
        var currentParaInChapter = _epub.GlobalIndex - chapter.GlobalStart;

        // Se o capítulo já está renderizado, só move o destaque. Isso evita
        // reconstruir centenas de parágrafos a cada atualização da leitura.
        if (_renderedChapter == chapter &&
            _renderedDocument == TextArea.Document &&
            _renderedParagraphs.Count == chapter.Paragraphs.Count)
        {
            UpdateHighlight(currentParaInChapter);
            return;
        }

        var doc = new FlowDocument();
        _renderedParagraphs.Clear();

        for (var i = 0; i < chapter.Paragraphs.Count; i++)
        {
            var paragraph = new Paragraph
            {
                Margin = new Thickness(0, 2, 0, 2)
            };
            paragraph.Inlines.Add(new Run("  " + chapter.Paragraphs[i]));
            doc.Blocks.Add(paragraph);
            _renderedParagraphs.Add(paragraph);
        }

        TextArea.Document = doc;
        _renderedDocument = doc;
        _renderedChapter = chapter;
        _highlightedIndex = -1;
        UpdateHighlight(currentParaInChapter);
    }

    private void UpdateHighlight(int index)
    {
        if (_highlightedIndex >= 0 && _highlightedIndex < _renderedParagraphs.Count)
            SetHighlight(_renderedParagraphs[_highlightedIndex], false);

        if (index >= 0 && index < _renderedParagraphs.Count)
            SetHighlight(_renderedParagraphs[index], true);

        _highlightedIndex = index;

        if (index >= 0 && index < _renderedParagraphs.Count)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                try { _renderedParagraphs[index].BringIntoView(); } catch { }
            }), DispatcherPriority.Loaded);
        }
    }

    private static void SetHighlight(Paragraph paragraph, bool highlighted)
    {
        paragraph.Background = highlighted
            ? (ThemeService.IsDarkMode
                ? new SolidColorBrush(Color.FromRgb(70, 70, 0))
                : new SolidColorBrush(Color.FromRgb(255, 255, 0)))
            : Brushes.Transparent;

        if (paragraph.Inlines.FirstInline is Run run)
        {
            var text = run.Text;
            var content = text.Length >= 2 ? text.Substring(2) : text;
            run.Text = (highlighted ? "► " : "  ") + content;
        }
    }

    // ============================================================
    // MENU ARQUIVO
    // ============================================================

    private void OpenEpub_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "EPUB|*.epub|Todos os arquivos|*.*" };
        if (dialog.ShowDialog() != true)
            return;

        // Salva o livro atual antes de trocar; antes esse progresso era perdido.
        SaveCurrentProgress();
        _tts.Stop();
        PlayButton.Content = _lang.T("toolbar_play");
        _ttsErrorShown = false;

        if (!_epub.LoadBook(dialog.FileName))
        {
            var error = _epub.LastError;
            ResetReaderUi();

            var message = _lang.T("no_content");
            if (!string.IsNullOrWhiteSpace(error))
                message += "\n\n" + error;

            MessageBox.Show(message, _lang.T("error"));
            return;
        }

        BookTitle.Text = string.IsNullOrWhiteSpace(_epub.Title)
            ? Path.GetFileName(dialog.FileName)
            : _epub.Title;
        BookTitle.ToolTip = string.IsNullOrWhiteSpace(_epub.Author) ? null : _epub.Author;

        var progress = _settings.LoadProgress(dialog.FileName);
        if (progress != null &&
            progress.GlobalIndex >= 0 &&
            progress.GlobalIndex < _epub.GetTotalParagraphs())
        {
            _epub.GlobalIndex = progress.GlobalIndex;
            if (progress.Speed > 0)
            {
                _currentSpeed = ClosestSpeed(progress.Speed);
                _tts.SetSpeed(_currentSpeed);
                UpdateSpeedDisplay();
            }
        }
        else
        {
            _epub.GlobalIndex = 0;
        }

        AlignVoiceWithBook();
        ShowParagraph();
        UpdateStatusText();
        UpdateControlsState();
    }

    private void CloseEpub_Click(object sender, RoutedEventArgs e)
    {
        if (!_epub.HasContent())
            return;

        SaveCurrentProgress();
        _tts.Stop();
        PlayButton.Content = _lang.T("toolbar_play");
        ResetReaderUi();
    }

    private void DeleteData_Click(object sender, RoutedEventArgs e)
    {
        var title = _lang.T("delete_data_title");
        var message = _lang.T("delete_data_msg");

        if (MessageBox.Show(message, title, MessageBoxButton.YesNo, MessageBoxImage.Warning)
            != MessageBoxResult.Yes)
        {
            return;
        }

        _tts.Stop();
        var success = _settings.DeleteAllData();
        ResetReaderUi();

        _theme = "system";
        _ttsErrorShown = false;
        _voiceMismatchNotified = false;
        ThemeService.ApplyTheme(_theme);
        ThemeService.ApplyTitleBarTheme(this);
        _lang.LoadLanguage("pt");
        _currentSpeed = 1.0;
        _tts.SetSpeed(_currentSpeed);
        _tts.SelectVoiceForLanguage("pt");
        RefreshAllUI();

        if (!success)
            MessageBox.Show(_lang.T("error"), title, MessageBoxButton.OK, MessageBoxImage.Error);
    }

    private void Exit_Click(object sender, RoutedEventArgs e) => Close();

    private void SaveCurrentProgress()
    {
        if (!_epub.HasContent() || string.IsNullOrEmpty(_epub.CurrentFile))
            return;

        _settings.SaveProgress(
            _epub.CurrentFile,
            _epub.GlobalIndex,
            _epub.GetTotalParagraphs(),
            _tts.Speed);
    }

    private void ResetReaderUi()
    {
        _epub.CloseBook();

        BookTitle.Text = _lang.T("messages_no_book_open");
        BookTitle.ToolTip = null;
        Title = "LeitorEPUB";
        TextArea.Document = new FlowDocument();

        _renderedChapter = null;
        _renderedDocument = null;
        _renderedParagraphs.Clear();
        _highlightedIndex = -1;

        StatusText.Text = _lang.T("messages_no_book_open");
        _tocOpen = false;
        ChapterPanel.Visibility = Visibility.Collapsed;
        TocButton.Content = "T";
        ChapterList.Items.Clear();

        UpdateControlsState();
    }

    private void AlignVoiceWithBook()
    {
        if (!_tts.IsAvailable || string.IsNullOrWhiteSpace(_epub.Language))
            return;

        // Respeita uma voz escolhida explicitamente pelo usuário.
        var savedVoice = _settings.Preferences["voice"]?.ToString();
        if (!string.IsNullOrEmpty(savedVoice))
            return;

        var current = _tts.GetCurrentVoiceLanguageCode();
        if (string.Equals(current, _epub.Language, StringComparison.OrdinalIgnoreCase))
            return;

        var selected = _tts.SelectVoiceForLanguage(_epub.Language);
        if (selected == null && !_voiceMismatchNotified)
        {
            _voiceMismatchNotified = true;
            MessageBox.Show(
                string.Format(_lang.T("dialogs_no_compatible_voice"), _epub.Language),
                _lang.T("error"));
        }
    }

    // ============================================================
    // MENU CONFIGURAÇÕES > VOZ
    // ============================================================

    private void MenuVoice_Click(object sender, RoutedEventArgs e) => ShowVoiceDialog();

    private void ShowVoiceDialog()
    {
        if (!_tts.IsAvailable)
        {
            ShowTtsError();
            return;
        }

        var allVoices = _tts.AvailableVoices.ToList();
        var currentVoice = allVoices.FirstOrDefault(v =>
            (v.Description ?? v.Name) == _tts.CurrentVoice);

        var wasPlaying = _tts.IsPlaying;
        var wasPaused = _tts.IsPaused;

        if (wasPlaying && !wasPaused)
            _tts.Pause();

        var dialog = new Views.VoiceSelectionDialog(allVoices, currentVoice)
        {
            Owner = this
        };

        dialog.Title = _lang.T("dialogs_select_voice");
        dialog.DialogTitle.Text = _lang.T("dialogs_choose_voice");
        dialog.CancelButton.Content = _lang.T("cancel");

        if (dialog.ShowDialog() == true && dialog.SelectedVoice != null)
        {
            var selected = dialog.SelectedVoice;
            _tts.Stop();

            if (_tts.SetVoice(selected))
            {
                _settings.Preferences["voice"] = selected.Description ?? selected.Name;
                _settings.SavePreferences();
            }
            else
            {
                MessageBox.Show(_lang.T("error"), _lang.T("error"), MessageBoxButton.OK, MessageBoxImage.Error);
            }

            if (wasPlaying && _epub.HasContent())
            {
                _tts.StartReading(_epub.AllParagraphs, _epub.GlobalIndex, wasPaused);
                PlayButton.Content = wasPaused
                    ? _lang.T("toolbar_play")
                    : _lang.T("toolbar_pause");
            }
        }
        else if (wasPlaying && !wasPaused)
        {
            _tts.Resume();
            PlayButton.Content = _lang.T("toolbar_pause");
        }
    }

    // ============================================================
    // MENU CONFIGURAÇÕES > IDIOMA
    // ============================================================

    private void Language_Click(object sender, RoutedEventArgs e)
    {
        var language = (sender as MenuItem)?.Tag?.ToString();
        if (string.IsNullOrEmpty(language))
            return;

        if (!_lang.LoadLanguage(language))
        {
            MessageBox.Show(_lang.T("error"), _lang.T("error"), MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        _settings.Preferences["language"] = language;
        _settings.SavePreferences();

        _renderedChapter = null;
        RefreshAllUI();
        ShowParagraph();
        UpdateStatusText();
        UpdateControlsState();
    }

    // ============================================================
    // MENU CONFIGURAÇÕES > TEMA
    // ============================================================

    private void Theme_Click(object sender, RoutedEventArgs e)
    {
        var theme = (sender as MenuItem)?.Tag?.ToString();
        if (theme == null)
            return;

        _theme = theme;
        _settings.Preferences["theme"] = theme;
        _settings.SavePreferences();
        ThemeService.ApplyTheme(theme);
        ThemeService.ApplyTitleBarTheme(this);

        _renderedChapter = null;
        ShowParagraph();
        RefreshAllUI();
    }

    // ============================================================
    // ÍNDICE DE CAPÍTULOS
    // ============================================================

    private void TocToggle_Click(object sender, RoutedEventArgs e)
    {
        _tocOpen = !_tocOpen;
        ChapterPanel.Visibility = _tocOpen ? Visibility.Visible : Visibility.Collapsed;
        TocButton.Content = _tocOpen ? ">" : "T";

        if (!_tocOpen)
            return;

        ChapterList.Items.Clear();
        for (var i = 0; i < _epub.Chapters.Count; i++)
            ChapterList.Items.Add((i + 1) + ". " + _epub.Chapters[i].Title);
    }

    private void ChapterList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var index = ChapterList.SelectedIndex;
        if (index < 0 || index >= _epub.Chapters.Count)
            return;

        var wasPlaying = _tts.IsPlaying;
        var wasPaused = _tts.IsPaused;

        _epub.GlobalIndex = _epub.Chapters[index].GlobalStart;
        ShowParagraph();
        UpdateStatusText();

        if (wasPlaying)
        {
            _tts.StartReading(_epub.AllParagraphs, _epub.GlobalIndex, wasPaused);
            PlayButton.Content = wasPaused
                ? _lang.T("toolbar_play")
                : _lang.T("toolbar_pause");
        }
    }

    // ============================================================
    // CONTROLES DE LEITURA
    // ============================================================

    private void PlayButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_epub.HasContent())
            return;

        if (!_tts.IsAvailable)
        {
            ShowTtsError();
            return;
        }

        _ttsErrorShown = false;

        if (_tts.IsPlaying && !_tts.IsPaused)
        {
            _tts.Pause();
            PlayButton.Content = _lang.T("toolbar_play");
        }
        else if (_tts.IsPlaying && _tts.IsPaused)
        {
            _tts.Resume();
            PlayButton.Content = _lang.T("toolbar_pause");
        }
        else
        {
            if (_tts.StartReading(_epub.AllParagraphs, _epub.GlobalIndex))
                PlayButton.Content = _lang.T("toolbar_pause");
            else
                PlayButton.Content = _lang.T("toolbar_play");
        }
    }

    private void PrevButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_epub.HasContent() || _epub.GlobalIndex <= 0)
            return;

        MoveTo(_epub.GlobalIndex - 1);
    }

    private void NextButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_epub.HasContent() || _epub.GlobalIndex >= _epub.GetTotalParagraphs() - 1)
            return;

        MoveTo(_epub.GlobalIndex + 1);
    }

    /// <summary>
    /// Move a posição e, se estiver lendo, reinicia a fala na nova posição.
    /// O serviço cancela a sessão anterior de forma assíncrona, sem Wait na UI.
    /// </summary>
    private void MoveTo(int index)
    {
        var wasPlaying = _tts.IsPlaying;
        var wasPaused = _tts.IsPaused;

        _epub.GlobalIndex = Math.Clamp(index, 0, Math.Max(0, _epub.GetTotalParagraphs() - 1));
        ShowParagraph();
        UpdateStatusText();

        if (!wasPlaying)
            return;

        var started = _tts.StartReading(_epub.AllParagraphs, _epub.GlobalIndex, wasPaused);
        PlayButton.Content = started
            ? (wasPaused ? _lang.T("toolbar_play") : _lang.T("toolbar_pause"))
            : _lang.T("toolbar_play");
    }

    private void ShowTtsError()
    {
        var message = string.IsNullOrWhiteSpace(_tts.InitializationError)
            ? "Não foi possível iniciar a leitura de voz."
            : _tts.InitializationError;

        MessageBox.Show(message, _lang.T("error"), MessageBoxButton.OK, MessageBoxImage.Error);
    }

    // ============================================================
    // MENU SOBRE
    // ============================================================

    private void About_Click(object sender, RoutedEventArgs e)
    {
        MessageBox.Show(_lang.T("messages_about_text"), _lang.T("menu_about"));
    }
}
