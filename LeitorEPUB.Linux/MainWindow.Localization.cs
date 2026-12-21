using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Media;
using LeitorEPUB.Helpers;
using LeitorEPUB.Services;
using LeitorEPUB.Views;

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
        ToolTip.SetTip(MenuShortcuts, _lang.T("menu_shortcuts") + " (F1)");
        MenuAbout.Header = _lang.T("menu_about");

        // Botões
        PrevButton.Content = _lang.T("toolbar_previous");
        NextButton.Content = _lang.T("toolbar_next");
        ToolTip.SetTip(TocButton, _lang.T("toolbar_chapters") + " (T / Esc)");
        Ui.SetName(TocButton, _lang.T("toolbar_chapters"));
        EmptyTagline.Text = _lang.T("empty_tagline");
        EmptyOpenButton.Content = _lang.T("menu_open_epub");

        // Play/Pause
        UpdatePlayButton();

        // Velocidade
        SpeedLabel.Text = _lang.T("settings_speed") + ":";
        var speed = _lang.T("settings_speed");
        ToolTip.SetTip(SpeedMinus, speed + " (-)");
        ToolTip.SetTip(SpeedPlus, speed + " (+)");
        Ui.SetName(SpeedMinus, speed + " -");
        Ui.SetName(SpeedPlus, speed + " +");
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

        // Checks dos idiomas
        var currentLang = _lang.CurrentLanguage;
        foreach (var (code, item) in _langItems)
            item.IsChecked = string.Equals(code, currentLang, StringComparison.OrdinalIgnoreCase);

        // A interface acompanha o idioma; o texto do livro segue a direção
        // da voz ativa e é reaplicado em ApplyReadingDirection.
        FlowDirection = TextDirectionHelper.IsRightToLeft(_lang.CurrentLanguage)
            ? FlowDirection.RightToLeft
            : FlowDirection.LeftToRight;
        ApplyReadingDirection();
    }

    // ============================================================
    // MENU CONFIGURAÇÕES > IDIOMA
    // ============================================================

    private async void ChangeLanguage(string language)
    {
        if (string.IsNullOrWhiteSpace(language))
            return;

        language = PreferenceHelper.NormalizeLanguage(language);
        if (!_lang.LoadLanguage(language))
        {
            await MessageDialog.ShowAsync(this, _lang.T("error"), _lang.T("error"), error: true);
            return;
        }

        _settings.Preferences["language"] = _lang.CurrentLanguage;
        _settings.SavePreferences();

        Ui.CurrentLanguage = _lang.CurrentLanguage;
        RefreshAllUI();
        UpdateStatusText();
        UpdateControlsState();
    }

    // ============================================================
    // MENU CONFIGURAÇÕES > NOTAS
    // ============================================================

    private void SetNoteMode(bool stopAtNotes)
    {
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

    private void ChangeTheme(string theme)
    {
        if (string.IsNullOrWhiteSpace(theme))
            return;

        _theme = PreferenceHelper.NormalizeTheme(theme);
        _settings.Preferences["theme"] = _theme;
        _settings.SavePreferences();
        ThemeService.ApplyTheme(_theme);
        ThemeService.ApplyTitleBarTheme(this);

        RefreshHighlightColors();
        RefreshAllUI();
    }
}
