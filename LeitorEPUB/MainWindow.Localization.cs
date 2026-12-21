using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using LeitorEPUB.Helpers;
using LeitorEPUB.Services;

namespace LeitorEPUB;

public partial class MainWindow
{
    private void RefreshAllUI()
    {
        // Menu Arquivo
        MenuFile.Header = _lang.T("menu_file");
        MenuOpen.Header = _lang.T("menu_open_epub");
        MenuAssociateEpub.Header = _lang.T("menu_associate_epub");
        MenuCloseEpub.Header = _lang.T("menu_close_epub");
        MenuDelete.Header = _lang.T("menu_delete_data");
        MenuExit.Header = _lang.T("menu_exit");

        // Menu Leitura
        MenuReading.Header = _lang.T("menu_reading");
        MenuSearch.Header = _lang.T("menu_search");
        MenuAddBookmark.Header = _lang.T("menu_add_bookmark");
        MenuBookmarks.Header = _lang.T("menu_bookmarks");

        // Menu Configurações
        MenuSettings.Header = _lang.T("menu_settings");
        MenuLanguage.Header = _lang.T("settings_language");
        MenuVoice.Header = _lang.T("settings_voice");
        MenuTheme.Header = _lang.T("settings_theme");
        MenuTypography.Header = _lang.T("settings_typography");
        MenuNotes.Header = _lang.T("settings_notes");
        NoteModeAuto.Header = _lang.T("settings_notes_auto");
        NoteModeAsk.Header = _lang.T("settings_notes_ask");
        NoteModeAuto.IsChecked = !_tts.StopAtNotes;
        NoteModeAsk.IsChecked = _tts.StopAtNotes;
        RefreshGuidedReadingMenu();

        // Submenu Tema
        ThemeLight.Header = _lang.T("themes_light");
        ThemeDark.Header = _lang.T("themes_dark");
        ThemeSystem.Header = _lang.T("themes_system");

        ThemeLight.IsChecked = _theme == "light";
        ThemeDark.IsChecked = _theme == "dark";
        ThemeSystem.IsChecked = _theme == "system";

        // Menu Ajuda e Sobre
        MenuShortcuts.Header = _lang.T("menu_shortcuts");
        MenuShortcuts.ToolTip = _lang.T("menu_shortcuts") + " (F1)";
        MenuAbout.Header = _lang.T("menu_about");

        // Botões
        PrevButton.Content = _lang.T("toolbar_previous");
        NextButton.Content = _lang.T("toolbar_next");
        TocButton.ToolTip = _lang.T("toolbar_chapters") + " (T / Esc)";
        AutomationProperties.SetName(TocButton, _lang.T("toolbar_chapters"));
        EmptyTagline.Text = _lang.T("empty_tagline");
        EmptyOpenButton.Content = _lang.T("menu_open_epub");

        // Play/Pause
        UpdatePlayButton();

        // Velocidade
        SpeedLabel.Text = _lang.T("settings_speed") + ":";
        var speed = _lang.T("settings_speed");
        SpeedMinus.ToolTip = speed + " (-)";
        SpeedPlus.ToolTip = speed + " (+)";
        AutomationProperties.SetName(SpeedMinus, speed + " -");
        AutomationProperties.SetName(SpeedPlus, speed + " +");
        UpdateSpeedDisplay();

        // Índice
        TocTitle.Text = _lang.T("toolbar_chapters");

        // Status
        if (_epub.HasContent())
            UpdateStatusText();
        else
            StatusText.Text = _lang.T("messages_no_book_open");

        // Identidade do livro no cabeçalho
        UpdateBookHeader();
        if (_epub.HasContent() && _epub.GetCurrentChapter() is { } currentChapter)
            Title = _lang.T("title") + " - " + currentChapter.Title;

        // Atualizar checks dos idiomas
        var currentLang = _lang.CurrentLanguage;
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

        // A interface inteira acompanha o idioma; o texto do livro usa a
        // direção da voz ativa e é reaplicado em ApplyReadingDirection.
        FlowDirection = TextDirectionHelper.IsRightToLeft(_lang.CurrentLanguage)
            ? FlowDirection.RightToLeft
            : FlowDirection.LeftToRight;
        ApplyReadingDirection();
    }
    // ============================================================
    // MENU CONFIGURAÇÕES > IDIOMA
    // ============================================================

    private void Language_Click(object sender, RoutedEventArgs e)
    {
        var language = (sender as MenuItem)?.Tag?.ToString();
        if (string.IsNullOrWhiteSpace(language))
            return;

        language = PreferenceHelper.NormalizeLanguage(language);
        if (!_lang.LoadLanguage(language))
        {
            MessageBox.Show(_lang.T("error"), _lang.T("error"), MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        _settings.Preferences["language"] = _lang.CurrentLanguage;
        _settings.SavePreferences();

        // O texto do livro não muda com o idioma da interface; não há motivo
        // para reconstruir o capítulo inteiro (custava ~300 ms em capítulos
        // grandes). Apenas os rótulos da interface são atualizados.
        RefreshAllUI();
        UpdateStatusText();
        UpdateControlsState();
    }

    // ============================================================
    // MENU CONFIGURAÇÕES > NOTAS
    // ============================================================

    private void NoteMode_Click(object sender, RoutedEventArgs e)
    {
        var mode = (sender as MenuItem)?.Tag?.ToString();
        if (string.IsNullOrWhiteSpace(mode))
            return;

        var stopAtNotes = string.Equals(mode, "ask", StringComparison.OrdinalIgnoreCase);

        // Mudar a opção no meio de uma nota pendente não deve deixar a
        // leitura parada: ao desligar, a nota é lida e o texto continua.
        if (!stopAtNotes && _tts.IsAwaitingNote)
            ResolveNotePrompt(true);

        _tts.StopAtNotes = stopAtNotes;
        _settings.Preferences["notes_stop"] = stopAtNotes;
        _settings.SavePreferences();

        NoteModeAuto.IsChecked = !stopAtNotes;
        NoteModeAsk.IsChecked = stopAtNotes;
    }

    // ============================================================
    // MENU CONFIGURAÇÕES > TEMA
    // ============================================================

    private void Theme_Click(object sender, RoutedEventArgs e)
    {
        var theme = (sender as MenuItem)?.Tag?.ToString();
        if (string.IsNullOrWhiteSpace(theme))
            return;

        _theme = PreferenceHelper.NormalizeTheme(theme);
        _settings.Preferences["theme"] = _theme;
        _settings.SavePreferences();
        ThemeService.ApplyTheme(_theme);
        ThemeService.ApplyTitleBarTheme(this);

        // Trocar o tema só precisa recalcular as cores do destaque; reconstruir
        // o FlowDocument causava a mesma pausa de ~300 ms da troca de idioma.
        RefreshHighlightColors();
        RefreshAllUI();
    }

}
