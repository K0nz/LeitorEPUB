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
using LeitorEPUB.Helpers;

namespace LeitorEPUB;

public partial class MainWindow : Window
{
    private readonly BookSession _book = new();
    private EpubService _epub => _book.Current;
    private readonly TtsService _tts = new();
    private readonly PlaybackCoordinator _playback;
    private readonly SettingsService _settings = new();
    private readonly Helpers.LanguageHelper _lang = new();
    private bool _tocOpen;
    private bool _suppressChapterSelection;
    private double _tocWidth = 280;
    private bool _ttsErrorShown;
    private bool _voiceMismatchNotified;
    private bool _closing;
    private bool _opening;
    private string? _failedSavedVoice;
    private string _theme = "system";
    private double _currentSpeed = 1.0;
    private readonly DispatcherTimer _noticeTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    private readonly DispatcherTimer _autosaveTimer = new() { Interval = TimeSpan.FromSeconds(10) };
    private readonly DispatcherTimer _speedSaveTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private readonly AutosaveThrottle _autosave = new(TimeSpan.FromSeconds(30));
    private static readonly double[] Speeds = { 0.50, 0.75, 1.00, 1.25, 1.50, 1.75, 2.00 };

    private Chapter? _renderedChapter;
    private FlowDocument? _renderedDocument;
    private readonly List<Paragraph> _renderedParagraphs = new();
    private int _highlightedIndex = -1;
    private readonly List<Bookmark> _bookmarks = new();
    private int _noteReturnIndex = -1;

    private static readonly Dictionary<string, string> LanguageToTtsCode = new()
    {
        ["ar"] = "ar", ["de"] = "de", ["en"] = "en", ["es"] = "es",
        ["fr"] = "fr", ["hi"] = "hi", ["it"] = "it", ["jp"] = "ja",
        ["ko"] = "ko", ["pt"] = "pt", ["ru"] = "ru", ["zh"] = "zh"
    };

    public MainWindow()
    {
        InitializeComponent();

        _playback = new PlaybackCoordinator(
            _tts,
            () => _epub.HasContent() ? _epub.AllParagraphs : null,
            () => _epub.GlobalIndex,
            SetPosition);
        _playback.StateChanged += UpdatePlayButton;

        _tts.ReadingUpdate += OnReadingUpdate;
        _tts.ReadingEnded += OnReadingEnded;
        _tts.PlaybackFailed += OnPlaybackFailed;
        _tts.NotePromptRequested += OnNotePromptRequested;
        _tts.SpeechProgress += OnSpeechProgress;
        _tts.SegmentProvider = index => _epub.GetSpeechSegments(index);

        PreviewKeyDown += Window_PreviewKeyDown;

        _noticeTimer.Tick += (s, e) => HideNotice();
        _autosaveTimer.Tick += (s, e) => AutosaveProgress();
        _speedSaveTimer.Tick += (s, e) => FlushPendingSpeedSave();
        _autosaveTimer.Start();

        Closing += (s, e) =>
        {
            _closing = true;
            _noticeTimer.Stop();
            _autosaveTimer.Stop();
            _sleepTimer.Stop();
            FlushPendingSpeedSave();

            _playback.Stop();
            SaveCurrentProgress(force: true);
            SaveTocPreferences();
            SaveWindowPlacement();
            _tts.Cleanup();
        };

        var savedTheme = _settings.Preferences["theme"]?.ToString();
        _theme = PreferenceHelper.NormalizeTheme(savedTheme);
        if (!string.IsNullOrWhiteSpace(savedTheme) &&
            !string.Equals(savedTheme, _theme, StringComparison.Ordinal))
        {
            _settings.Preferences["theme"] = _theme;
            _settings.SavePreferences();
        }

        ThemeService.ApplyTheme(_theme);

        var savedLanguage = _settings.Preferences["language"]?.ToString();
        var langCode = PreferenceHelper.NormalizeLanguage(savedLanguage);
        if (!string.IsNullOrWhiteSpace(savedLanguage) &&
            !string.Equals(savedLanguage, langCode, StringComparison.Ordinal))
        {
            _settings.Preferences["language"] = langCode;
            _settings.SavePreferences();
        }

        if (!_lang.LoadLanguage(langCode))
        {
            // O arquivo do idioma pode estar ausente ou corrompido; o helper
            // mantém português como fallback e a preferência é corrigida.
            langCode = "pt";
            _lang.LoadLanguage(langCode);
            _settings.Preferences["language"] = langCode;
            _settings.SavePreferences();
        }

        var ttsLang = LanguageToTtsCode.TryGetValue(langCode, out var code) ? code : "pt";
        _tts.SelectVoiceForLanguage(ttsLang);

        _tocWidth = Math.Clamp(ReadPreferenceDouble("toc_width", 280), 200, 360);
        _tocOpen = ReadPreferenceBool("toc_open", false);
        _tts.StopAtNotes = ReadPreferenceBool("notes_stop", false);
        InitializeGuidedReading();
        LoadTypography();
        RestoreWindowPlacement();

        var savedVoice = _settings.Preferences["voice"]?.ToString();
        if (!string.IsNullOrEmpty(savedVoice) && !_tts.SetVoiceByDescription(savedVoice))
        {
            // A voz salva não existe mais ou o Windows a recusou. Remove a
            // preferência quebrada e mantém a voz escolhida pelo idioma.
            _failedSavedVoice = savedVoice;
            _settings.Preferences.Remove("voice");
            _settings.SavePreferences();
        }

        Loaded += (s, e) =>
        {
            ThemeService.ApplyTitleBarTheme(this);
            InitSpeed();
            ApplyTypography();
            RefreshAllUI();
            ApplyTocVisibility();
            UpdateControlsState();

            if (!string.IsNullOrEmpty(_failedSavedVoice))
            {
                var failed = _failedSavedVoice;
                _failedSavedVoice = null;
                MessageBox.Show(
                    string.Format(_lang.T("dialogs_voice_restore_failed"), failed),
                    _lang.T("error"));
            }
        };
    }

    // ============================================================
    // EVENTOS DO TTS
    // ============================================================

    private void OnReadingUpdate(int index)
    {
        SetPosition(index);
    }

    private void OnReadingEnded()
    {
        UpdatePlayButton();
        ClearPhraseHighlight();
        StopSleepTimer();

        if (_closing || !IsLoaded)
            return;

        MessageBox.Show(_lang.T("end_of_book"), _lang.T("end_title"));
    }

    private void OnPlaybackFailed(string message)
    {
        UpdatePlayButton();
        ClearPhraseHighlight();
        StopSleepTimer();

        if (_closing || !IsLoaded || _ttsErrorShown)
            return;

        _ttsErrorShown = true;
        MessageBox.Show(message, _lang.T("error"));
    }

    /// <summary>
    /// A leitura encontrou uma nota com a opção "parar nas notas" ligada.
    /// O aviso fica visível até o ouvinte escolher.
    /// </summary>
    private void OnNotePromptRequested(NotePromptEventArgs e)
    {
        if (_closing || !IsLoaded)
            return;

        _noticeTimer.Stop();
        NoticeText.Text = _lang.T("note_prompt");
        NoticeText.Visibility = Visibility.Visible;
        UpdatePlayButton();
    }

    private void ResolveNotePrompt(bool readNote)
    {
        if (!_tts.IsAwaitingNote)
            return;

        _tts.ResolveNotePrompt(readNote);
        HideNotice();
        UpdatePlayButton();
    }

    // ============================================================
    // ATALHOS
    // ============================================================

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var modifiers = Keyboard.Modifiers;

        // A nota está esperando uma decisão: Enter ouve, Esc segue o texto.
        if (_tts.IsAwaitingNote)
        {
            if (key == Key.Enter)
            {
                ResolveNotePrompt(true);
                e.Handled = true;
                return;
            }

            if (key == Key.Escape)
            {
                ResolveNotePrompt(false);
                e.Handled = true;
                return;
            }
        }

        // O clique na nota leva ao ponto dela; Backspace volta ao texto.
        if (key == Key.Back && _noteReturnIndex >= 0 && _epub.HasContent())
        {
            var target = Math.Clamp(
                _noteReturnIndex, 0, _epub.GetTotalParagraphs() - 1);
            _noteReturnIndex = -1;
            _playback.MoveTo(target);
            ShowNotice(_lang.T("note_back"));
            e.Handled = true;
            return;
        }

        if (key == Key.Escape && _tocOpen)
        {
            SetTocOpen(false, persist: true);
            e.Handled = true;
            return;
        }

        var command = ShortcutHelper.Resolve(
            key, modifiers, GetShortcutFocus(), ReadingIsRightToLeft);
        if (command == ShortcutHelper.ShortcutCommand.None)
            return;

        e.Handled = true;

        switch (command)
        {
            case ShortcutHelper.ShortcutCommand.OpenBook:
                OpenEpub_Click(this, new RoutedEventArgs());
                break;
            case ShortcutHelper.ShortcutCommand.CloseBook:
                CloseEpub_Click(this, new RoutedEventArgs());
                break;
            case ShortcutHelper.ShortcutCommand.Search:
                MenuSearch_Click(this, new RoutedEventArgs());
                break;
            case ShortcutHelper.ShortcutCommand.AddBookmark:
                AddBookmark_Click(this, new RoutedEventArgs());
                break;
            case ShortcutHelper.ShortcutCommand.ShowBookmarks:
                MenuBookmarks_Click(this, new RoutedEventArgs());
                break;
            case ShortcutHelper.ShortcutCommand.PlayPause:
                PlayButton_Click(this, new RoutedEventArgs());
                break;
            case ShortcutHelper.ShortcutCommand.PreviousParagraph:
                MoveParagraph(-1);
                break;
            case ShortcutHelper.ShortcutCommand.NextParagraph:
                MoveParagraph(1);
                break;
            case ShortcutHelper.ShortcutCommand.FirstParagraph:
                if (_epub.HasContent())
                    _playback.MoveTo(0);
                break;
            case ShortcutHelper.ShortcutCommand.LastParagraph:
                if (_epub.HasContent())
                    _playback.MoveTo(_epub.GetTotalParagraphs() - 1);
                break;
            case ShortcutHelper.ShortcutCommand.PreviousChapter:
                MoveChapter(-1);
                break;
            case ShortcutHelper.ShortcutCommand.NextChapter:
                MoveChapter(1);
                break;
            case ShortcutHelper.ShortcutCommand.ToggleToc:
                if (_epub.HasContent())
                    SetTocOpen(!_tocOpen, persist: true);
                break;
            case ShortcutHelper.ShortcutCommand.SpeedDown:
                if (_epub.HasContent())
                    SpeedMinus_Click(this, new RoutedEventArgs());
                break;
            case ShortcutHelper.ShortcutCommand.SpeedUp:
                if (_epub.HasContent())
                    SpeedPlus_Click(this, new RoutedEventArgs());
                break;
            case ShortcutHelper.ShortcutCommand.Help:
                ShowShortcutsHelp();
                break;
        }
    }

    /// <summary>
    /// Classifica o foco para não roubar teclas de campos de texto, listas
    /// e menus. O texto do livro é somente leitura, então aceita atalhos.
    /// </summary>
    private static ShortcutHelper.FocusKind GetShortcutFocus()
    {
        return Keyboard.FocusedElement switch
        {
            TextBoxBase textBox when !textBox.IsReadOnly => ShortcutHelper.FocusKind.EditableText,
            ListBox or ListBoxItem => ShortcutHelper.FocusKind.List,
            MenuBase or MenuItem => ShortcutHelper.FocusKind.Menu,
            ButtonBase => ShortcutHelper.FocusKind.Button,
            _ => ShortcutHelper.FocusKind.Normal
        };
    }

    // ============================================================
    // MENU SOBRE
    // ============================================================

    private void About_Click(object sender, RoutedEventArgs e)
    {
        MessageBox.Show(_lang.T("messages_about_text"), _lang.T("menu_about"));
    }
}
