using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using LeitorEPUB.Helpers;
using LeitorEPUB.Models;
using LeitorEPUB.Views;

namespace LeitorEPUB;

public partial class MainWindow
{
    // ============================================================
    // LEITURA: BUSCA E MARCADORES
    // ============================================================

    private async Task ShowSearchDialogAsync()
    {
        if (!_epub.HasContent())
            return;

        using var pause = _playback.PauseForDialog();

        var dialog = new SearchDialog(_epub.AllParagraphs, _epub.Chapters, _lang);

        var result = await dialog.ShowDialog<int?>(this);
        if ((result.HasValue || dialog.SelectedParagraphIndex.HasValue) &&
            dialog.SelectedParagraphIndex is int index)
        {
            pause.Dismiss();
            _playback.MoveTo(index);
        }
    }

    private async Task AddBookmarkAsync()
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
            ? paragraph.Substring(0, 180).TrimEnd() + "\u2026"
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
            await MessageDialog.ShowAsync(this, _lang.T("error"), _lang.T("error"), error: true);
    }

    private async Task ShowBookmarksDialogAsync()
    {
        if (!_epub.HasContent())
            return;

        using var pause = _playback.PauseForDialog();

        var dialog = new BookmarksDialog(
            _bookmarks, _epub.GetTotalParagraphs(), _lang);

        var result = await dialog.ShowDialog<int?>(this);

        if (dialog.Changed)
        {
            _bookmarks.Clear();
            _bookmarks.AddRange(dialog.Bookmarks);
            if (!_settings.SaveBookmarks(_epub.CurrentFile, _bookmarks, _epub.BookKey))
            {
                await MessageDialog.ShowAsync(this, _lang.T("error"), _lang.T("error"), error: true);
            }
        }

        var selected = result ?? dialog.SelectedGlobalIndex;
        if (selected is int index)
        {
            pause.Dismiss();
            _playback.MoveTo(index);
        }
    }

    // ============================================================
    // AJUDA: ATALHOS DE TECLADO
    // ============================================================

    private async Task ShowShortcutsHelpAsync()
    {
        var rtl = ReadingIsRightToLeft;
        var previousArrow = rtl ? "\u2192" : "\u2190";
        var nextArrow = rtl ? "\u2190" : "\u2192";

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

        await MessageDialog.ShowAsync(
            this,
            string.Join(Environment.NewLine, lines),
            _lang.T("menu_shortcuts"));
    }

    // ============================================================
    // CONFIGURAÇÕES > VOZ
    // ============================================================

    private async Task ShowVoiceDialogAsync()
    {
        if (!_tts.IsAvailable)
        {
            ShowTtsError();
            return;
        }

        var allVoices = _tts.AvailableVoices.ToList();
        var currentVoice = allVoices.FirstOrDefault(v =>
            string.Equals(v.Name, _tts.CurrentVoiceName, StringComparison.OrdinalIgnoreCase))
            ?? allVoices.FirstOrDefault(v => VoiceHelper.GetLabel(v) == _tts.CurrentVoice);

        using var pause = _playback.PauseForDialog();

        var dialog = new VoiceSelectionDialog(allVoices, currentVoice, _lang);

        var accepted = await dialog.ShowDialog<bool>(this);
        if (accepted && dialog.SelectedVoice != null)
        {
            var selected = dialog.SelectedVoice;
            pause.Dismiss();
            _playback.Stop();

            if (_tts.SetVoice(selected))
            {
                var voiceId = string.IsNullOrWhiteSpace(selected.Name)
                    ? VoiceHelper.GetLabel(selected)
                    : selected.Name;

                _settings.Preferences["voice"] = voiceId;
                _settings.SavePreferences();

                if (_epub.HasContent() && !string.IsNullOrWhiteSpace(_epub.CurrentFile) &&
                    !_settings.SaveBookVoice(_epub.CurrentFile, voiceId, _epub.BookKey))
                {
                    AppLog.Write("Não foi possível salvar a voz deste livro.");
                }

                ApplyReadingDirection();
            }
            else
            {
                await MessageDialog.ShowAsync(
                    this,
                    string.Format(_lang.T("dialogs_voice_select_failed"),
                        VoiceHelper.GetLabel(selected)),
                    _lang.T("error"),
                    error: true);
            }

            if (pause.WasPlaying)
                _playback.Start(pause.WasPaused);
        }
    }
}
