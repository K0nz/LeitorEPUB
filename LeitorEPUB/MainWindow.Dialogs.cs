using System;
using System.Linq;
using System.Windows;
using LeitorEPUB.Models;

namespace LeitorEPUB;

public partial class MainWindow
{
    // ============================================================
    // LEITURA: BUSCA E MARCADORES
    // ============================================================

    private void MenuSearch_Click(object sender, RoutedEventArgs e) => ShowSearchDialog();

    private void ShowSearchDialog()
    {
        if (!_epub.HasContent())
            return;

        using var pause = _playback.PauseForDialog();

        var dialog = new Views.SearchDialog(_epub.AllParagraphs, _epub.Chapters, _lang)
        {
            Owner = this
        };
        dialog.Title = _lang.T("search_title");
        dialog.DialogTitle.Text = _lang.T("search_title");
        dialog.QueryTextBox.ToolTip = _lang.T("search_placeholder");
        dialog.SearchButton.Content = _lang.T("search_button");
        dialog.HintText.Text = _lang.T("search_hint");
        dialog.GoButton.Content = _lang.T("search_go");
        dialog.CloseButton.Content = _lang.T("close");

        if (dialog.ShowDialog() == true && dialog.SelectedParagraphIndex is int index)
        {
            // O salto consome o estado capturado antes do diálogo; o Dispose
            // do escopo não deve retomar a fala no ponto antigo.
            pause.Dismiss();
            _playback.MoveTo(index);
        }
    }

    private void AddBookmark_Click(object sender, RoutedEventArgs e)
    {
        if (!_epub.HasContent())
            return;

        var index = _epub.GlobalIndex;
        if (_bookmarks.Any(b => b.GlobalIndex == index))
        {
            ShowNotice(_lang.T("bookmarks_exists"));
            return;
        }

        var paragraph = _epub.GetCurrentParagraph() ?? string.Empty;
        var preview = paragraph.Length > 180
            ? paragraph.Substring(0, 180).TrimEnd() + "…"
            : paragraph;

        _bookmarks.Add(new Bookmark
        {
            GlobalIndex = index,
            ChapterTitle = _epub.GetCurrentChapter()?.Title ?? string.Empty,
            Preview = preview,
            CreatedAt = DateTime.Now
        });
        _bookmarks.Sort((a, b) => a.GlobalIndex.CompareTo(b.GlobalIndex));

        if (_settings.SaveBookmarks(_epub.CurrentFile, _bookmarks, _epub.BookKey))
            ShowNotice(_lang.T("bookmarks_added"));
        else
            MessageBox.Show(_lang.T("error"), _lang.T("error"),
                MessageBoxButton.OK, MessageBoxImage.Error);
    }

    private void MenuBookmarks_Click(object sender, RoutedEventArgs e) => ShowBookmarksDialog();

    private void ShowBookmarksDialog()
    {
        if (!_epub.HasContent())
            return;

        using var pause = _playback.PauseForDialog();

        var dialog = new Views.BookmarksDialog(
            _bookmarks, _epub.GetTotalParagraphs(), _lang)
        {
            Owner = this
        };
        dialog.Title = _lang.T("bookmarks_title");
        dialog.DialogTitle.Text = _lang.T("bookmarks_title");
        dialog.EmptyText.Text = _lang.T("bookmarks_empty");
        dialog.RemoveButton.Content = _lang.T("bookmarks_remove");
        dialog.GoButton.Content = _lang.T("search_go");
        dialog.CloseButton.Content = _lang.T("close");

        var accepted = dialog.ShowDialog() == true;

        if (dialog.Changed)
        {
            _bookmarks.Clear();
            _bookmarks.AddRange(dialog.Bookmarks);
            if (!_settings.SaveBookmarks(_epub.CurrentFile, _bookmarks, _epub.BookKey))
            {
                MessageBox.Show(_lang.T("error"), _lang.T("error"),
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        if (accepted && dialog.SelectedGlobalIndex is int index)
        {
            pause.Dismiss();
            _playback.MoveTo(index);
        }
    }

    // ============================================================
    // AJUDA: ATALHOS DE TECLADO
    // ============================================================

    private void Shortcuts_Click(object sender, RoutedEventArgs e) => ShowShortcutsHelp();

    private void ShowShortcutsHelp()
    {
        var rtl = ReadingIsRightToLeft;
        var previousArrow = rtl ? "→" : "←";
        var nextArrow = rtl ? "←" : "→";

        var lines = new[]
        {
            "Ctrl+O: " + _lang.T("menu_open_epub"),
            "Ctrl+W: " + _lang.T("menu_close_epub"),
            "Ctrl+F: " + _lang.T("menu_search"),
            "Ctrl+D: " + _lang.T("menu_add_bookmark"),
            "Ctrl+B: " + _lang.T("menu_bookmarks"),
            "Space: " + _lang.T("toolbar_play") + " / " + _lang.T("toolbar_pause"),
            "Enter / Esc: " + _lang.T("shortcuts_note_prompt"),
            "Backspace: " + _lang.T("shortcuts_note_return"),
            _lang.T("shortcuts_click_read"),
            "PageUp / " + previousArrow + ": " + _lang.T("toolbar_previous"),
            "PageDown / " + nextArrow + ": " + _lang.T("toolbar_next"),
            "Home / End: " + _lang.T("shortcuts_book_bounds"),
            "Alt+" + previousArrow + " / Alt+" + nextArrow + ": " + _lang.T("shortcuts_chapters"),
            "T: " + _lang.T("shortcuts_toggle_toc"),
            "Esc: " + _lang.T("shortcuts_close_toc"),
            "+ / -: " + _lang.T("shortcuts_speed"),
            "F1: " + _lang.T("menu_shortcuts")
        };

        MessageBox.Show(
            string.Join(Environment.NewLine, lines),
            _lang.T("menu_shortcuts"));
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
            string.Equals(v.Name, _tts.CurrentVoiceName, StringComparison.OrdinalIgnoreCase))
            ?? allVoices.FirstOrDefault(v => Helpers.VoiceHelper.GetLabel(v) == _tts.CurrentVoice);

        using var pause = _playback.PauseForDialog();

        var dialog = new Views.VoiceSelectionDialog(allVoices, currentVoice)
        {
            Owner = this
        };

        dialog.Title = _lang.T("dialogs_select_voice");
        dialog.DialogTitle.Text = _lang.T("dialogs_choose_voice");
        dialog.FilterLabel.Text = _lang.T("dialogs_filter");
        dialog.CancelButton.Content = _lang.T("cancel");

        if (dialog.ShowDialog() == true && dialog.SelectedVoice != null)
        {
            var selected = dialog.SelectedVoice;
            pause.Dismiss();
            _playback.Stop();

            if (_tts.SetVoice(selected))
            {
                // O Name é a identidade estável; a Description pode estar
                // vazia ou repetida entre vozes.
                var voiceId = string.IsNullOrWhiteSpace(selected.Name)
                    ? Helpers.VoiceHelper.GetLabel(selected)
                    : selected.Name;

                _settings.Preferences["voice"] = voiceId;
                _settings.SavePreferences();

                // Com um livro aberto, a escolha também fica guardada nele.
                // Assim cada livro volta com a sua voz, sem mudar os outros.
                if (_epub.HasContent() && !string.IsNullOrWhiteSpace(_epub.CurrentFile) &&
                    !_settings.SaveBookVoice(_epub.CurrentFile, voiceId, _epub.BookKey))
                {
                    Helpers.AppLog.Write("Não foi possível salvar a voz deste livro.");
                }

                // A direção da leitura acompanha a língua da voz ativa.
                ApplyReadingDirection();
            }
            else
            {
                MessageBox.Show(
                    string.Format(_lang.T("dialogs_voice_select_failed"),
                        Helpers.VoiceHelper.GetLabel(selected)),
                    _lang.T("error"), MessageBoxButton.OK, MessageBoxImage.Error);
            }

            if (pause.WasPlaying)
                _playback.Start(pause.WasPaused);
        }
    }

}
