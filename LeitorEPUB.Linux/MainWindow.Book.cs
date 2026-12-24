using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using LeitorEPUB.Helpers;
using LeitorEPUB.Models;
using LeitorEPUB.Services;
using LeitorEPUB.Views;

namespace LeitorEPUB;

public partial class MainWindow
{
    // ============================================================
    // MENU ARQUIVO
    // ============================================================

    private async Task OpenEpubWithDialogAsync()
    {
        if (_opening)
            return;

        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = _lang.T("menu_open_epub"),
                AllowMultiple = false,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType("EPUB")
                    {
                        Patterns = new[] { "*.epub" },
                        MimeTypes = new[] { "application/epub+zip" },
                        AppleUniformTypeIdentifiers = new[] { "org.idpf.epub-container" }
                    },
                    new FilePickerFileType("HTML")
                    {
                        Patterns = new[] { "*.html", "*.htm", "*.xhtml", "*.xht" },
                        MimeTypes = new[] { "text/html", "application/xhtml+xml" },
                        AppleUniformTypeIdentifiers = new[] { "public.html" }
                    },
                    new FilePickerFileType("Markdown")
                    {
                        Patterns = new[] { "*.md", "*.markdown" },
                        MimeTypes = new[] { "text/markdown", "text/x-markdown" },
                        AppleUniformTypeIdentifiers = new[] { "net.daringfireball.markdown" }
                    },
                    new FilePickerFileType("MOBI / AZW3")
                    {
                        Patterns = new[] { "*.mobi", "*.azw3", "*.azw", "*.prc" },
                        MimeTypes = new[]
                        {
                            "application/x-mobipocket-ebook",
                            "application/vnd.amazon.mobi8-ebook",
                            "application/x-palm-database"
                        }
                    }
                }
            });

            var file = files.FirstOrDefault();
            var path = file?.TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(path))
                await OpenBookAsync(path);
        }
        catch (Exception ex)
        {
            AppLog.Write("Falha ao abrir o seletor de arquivos: " + ex.Message);
        }
    }

    private async Task AssociateEpubAsync()
    {
        if (!FileAssociationHelper.Register(out var error))
        {
            await MessageDialog.ShowAsync(
                this,
                _lang.T("association_error") + "\n\n" + error,
                _lang.T("association_title"),
                error: true);
            return;
        }

        var message = FileAssociationHelper.IsDefaultForAllFormats
            ? _lang.T("association_done")
            : _lang.T("association_needs_default");

        await MessageDialog.ShowAsync(this, message, _lang.T("association_title"));

        if (!FileAssociationHelper.IsDefaultForAllFormats)
            FileAssociationHelper.OpenDefaultAppsSettings();
    }

    /// <summary>
    /// Abre um livro sem destruir a sessão atual quando o arquivo é inválido.
    /// O novo EPUB é carregado em uma instância separada, fora da thread da
    /// interface, e só substitui o atual depois que a leitura termina com
    /// sucesso.
    /// </summary>
    private async Task<bool> OpenBookAsync(string path)
    {
        if (_opening || string.IsNullOrWhiteSpace(path))
            return false;

        _opening = true;
        var wasPlaying = _playback.IsPlaying;
        var wasPaused = _playback.IsPaused;
        var previousCursor = Cursor;
        Cursor = new Cursor(StandardCursorType.Wait);
        try
        {
            SaveCurrentProgress(force: true);
            FlushPendingSpeedSave();
            _playback.Stop();
            _ttsErrorShown = false;

            var result = await _book.TryOpenAsync(path);

            if (_closing)
                return false;

            if (!result.Success)
            {
                RestoreReadingAfterFailedOpen(wasPlaying, wasPaused);
                await ShowOpenError(result.Error, _book.LastErrorKey);
                return false;
            }

            HideNotice();
            _noteReturnIndex = -1;
            UpdateBookHeader();

            var progress = _settings.LoadProgress(_epub.CurrentFile, _epub.BookKey);
            var totalParagraphs = _epub.GetTotalParagraphs();
            var legacyTotal = progress?.TotalParagraphs ?? 0;

            var startIndex = 0;
            if (progress != null)
            {
                startIndex = progress.GlobalIndex;
                if (legacyTotal > 0 && legacyTotal != totalParagraphs)
                    startIndex = _epub.MapLegacyIndex(startIndex, legacyTotal);

                if (startIndex < 0 || startIndex >= totalParagraphs)
                    startIndex = 0;

                if (progress.Speed > 0)
                {
                    _currentSpeed = ClosestSpeed(progress.Speed);
                    _tts.SetSpeed(_currentSpeed);
                    UpdateSpeedDisplay();
                }
            }

            _epub.GlobalIndex = startIndex;
            MigrateBookmarks(legacyTotal);

            await AlignVoiceWithBookAsync();
            ShowParagraph();
            UpdateStatusText();
            UpdateControlsState();
            ApplyTocVisibility();
            if (_tocOpen)
                RefreshChapterList();
            return true;
        }
        finally
        {
            Cursor = previousCursor;
            _opening = false;
        }
    }

    private void MigrateBookmarks(int legacyTotal)
    {
        _bookmarks.Clear();

        var loaded = _settings.LoadBookmarks(_epub.CurrentFile, _epub.BookKey);
        var total = _epub.GetTotalParagraphs();
        if (loaded.Count == 0 || total <= 0)
            return;

        var changed = false;
        var used = new HashSet<int>();

        foreach (var bookmark in loaded)
        {
            var hint = bookmark.GlobalIndex;
            if (legacyTotal > 0 && legacyTotal != total)
                hint = _epub.MapLegacyIndex(hint, legacyTotal);
            hint = Math.Clamp(hint, 0, total - 1);

            var found = _epub.FindParagraphByPreview(bookmark.Preview, hint);
            var index = found >= 0 ? found : hint;
            var chapterTitle = _epub.GetChapterAt(index)?.Title ?? bookmark.ChapterTitle;

            if (index != bookmark.GlobalIndex ||
                !string.Equals(chapterTitle, bookmark.ChapterTitle, StringComparison.Ordinal))
            {
                changed = true;
            }

            bookmark.GlobalIndex = index;
            bookmark.ChapterTitle = chapterTitle;

            if (!used.Add(index))
            {
                changed = true;
                continue;
            }

            _bookmarks.Add(bookmark);
        }

        if (changed)
            _settings.SaveBookmarks(_epub.CurrentFile, _bookmarks, _epub.BookKey);
    }

    public async void OpenFromShell(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;

        await OpenBookAsync(path);
    }

    public void ActivateReaderWindow()
    {
        if (_closing)
            return;

        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;

        Show();
        Activate();
        Topmost = true;
        Topmost = false;
    }

    private void Window_DragOver(object? sender, DragEventArgs e)
    {
        var path = GetDroppedEpub(e);
        e.DragEffects = path != null && File.Exists(path)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    private async void Window_Drop(object? sender, DragEventArgs e)
    {
        var path = GetDroppedEpub(e);
        if (path == null)
            return;

        e.Handled = true;
        await OpenBookAsync(path);
    }

    private static string? GetDroppedEpub(DragEventArgs e)
    {
        try
        {
            var files = e.DataTransfer?.TryGetFiles();
            if (files == null)
                return null;

            var paths = files.Select(item => item.TryGetLocalPath()).OfType<string>();
            return FileDropHelper.GetFirstBookPath(paths);
        }
        catch
        {
            return null;
        }
    }

    // ============================================================
    // IDENTIDADE VISUAL DO LIVRO
    // ============================================================

    private static readonly Color[] CoverColors =
    {
        Color.FromRgb(166, 75, 42),
        Color.FromRgb(63, 102, 86),
        Color.FromRgb(75, 93, 122),
        Color.FromRgb(122, 75, 99),
        Color.FromRgb(122, 90, 46),
        Color.FromRgb(76, 92, 58)
    };

    private void UpdateBookHeader()
    {
        var hasBook = _epub.HasContent();
        EmptyState.IsVisible = !hasBook;
        BookHeader.IsVisible = hasBook;
        PlaybackBar.IsVisible = hasBook;

        if (!hasBook)
        {
            BookTitle.Text = _lang.T("messages_no_book_open");
            ToolTip.SetTip(BookTitle, null);
            BookAuthor.Text = string.Empty;
            BookAuthor.IsVisible = false;
            BookProgressPanel.IsVisible = false;
            CoverFrame.IsVisible = false;
            CoverImage.Source = null;
            CoverInitials.Text = string.Empty;
            Title = _lang.T("title");
            return;
        }

        var displayTitle = string.IsNullOrWhiteSpace(_epub.Title)
            ? Path.GetFileNameWithoutExtension(_epub.CurrentFile)
            : _epub.Title;

        BookTitle.Text = displayTitle;
        ToolTip.SetTip(BookTitle, displayTitle);
        BookAuthor.Text = _epub.Author;
        BookAuthor.IsVisible = !string.IsNullOrWhiteSpace(_epub.Author);
        CoverFrame.IsVisible = true;
        CoverFrame.Background = GetCoverBrush(_epub.BookKey);
        CoverInitials.Text = GetInitials(displayTitle);
        CoverImage.Source = CreateCoverImage(_epub.CoverImage);
        CoverInitials.IsVisible = CoverImage.Source == null;

        UpdateBookProgress();
    }

    private void UpdateBookProgress()
    {
        if (!_epub.HasContent())
        {
            BookProgressPanel.IsVisible = false;
            BookProgressBar.Value = 0;
            BookProgressText.Text = string.Empty;
            return;
        }

        var percentage = Math.Clamp(_epub.GetProgressPercentage(), 0, 100);
        BookProgressPanel.IsVisible = true;
        BookProgressBar.Value = percentage;
        BookProgressText.Text = percentage.ToString("F0") + "%";
    }

    private static IBrush GetCoverBrush(string? bookKey)
    {
        var hash = 2166136261u;
        foreach (var ch in bookKey ?? string.Empty)
        {
            hash ^= ch;
            hash *= 16777619u;
        }

        return new SolidColorBrush(CoverColors[hash % (uint)CoverColors.Length]);
    }

    private static string GetInitials(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
            return "?";

        var words = Regex.Matches(title, @"[\p{L}\p{N}]+")
            .Select(match => match.Value)
            .Where(word => word.Length > 0)
            .Take(2)
            .ToList();

        if (words.Count == 0)
            return "?";

        if (words.Count == 1)
        {
            var word = words[0];
            return word.Length == 1
                ? word.ToUpperInvariant()
                : word[..2].ToUpperInvariant();
        }

        return (char.ToUpperInvariant(words[0][0]).ToString() +
                char.ToUpperInvariant(words[1][0])).ToString();
    }

    private static Bitmap? CreateCoverImage(byte[]? bytes)
    {
        if (bytes == null || bytes.Length == 0)
            return null;

        try
        {
            using var stream = new MemoryStream(bytes);
            return new Bitmap(stream);
        }
        catch
        {
            return null;
        }
    }

    // ============================================================
    // POSIÇÃO E TAMANHO DA JANELA
    // ============================================================

    private Rect? _normalBounds;
    private double _windowScaling = 1.0;

    private Screen? CurrentScreen()
    {
        try
        {
            if (Screens != null)
            {
                var screen = Screens.ScreenFromWindow(this);
                if (screen != null)
                    return screen;
                return Screens.Primary ?? Screens.All.FirstOrDefault();
            }
        }
        catch { }

        return null;
    }

    private Rect ScreenWorkingAreaDip(Screen? screen)
    {
        if (screen == null)
            return new Rect(0, 0, 1280, 720);

        var scale = screen.Scaling > 0 ? screen.Scaling : 1.0;
        var area = screen.WorkingArea;
        return new Rect(
            area.X / scale,
            area.Y / scale,
            area.Width / scale,
            area.Height / scale);
    }

    private void RestoreWindowPlacement()
    {
        var screen = CurrentScreen();
        _windowScaling = screen?.Scaling > 0 ? screen.Scaling : 1.0;

        if (!_settings.Preferences.ContainsKey("window_width") ||
            !_settings.Preferences.ContainsKey("window_height"))
        {
            return;
        }

        var saved = new Rect(
            ReadPreferenceDouble("window_left", 0),
            ReadPreferenceDouble("window_top", 0),
            ReadPreferenceDouble("window_width", Width),
            ReadPreferenceDouble("window_height", Height));

        var area = ScreenWorkingAreaDip(screen);
        saved = WindowPlacementHelper.Normalize(saved, area, MinWidth, MinHeight);

        WindowStartupLocation = WindowStartupLocation.Manual;
        Position = new PixelPoint(
            (int)Math.Round(saved.X * _windowScaling),
            (int)Math.Round(saved.Y * _windowScaling));
        Width = saved.Width;
        Height = saved.Height;
        _normalBounds = saved;

        if (_settings.Preferences.TryGetValue("window_state", out var state) &&
            string.Equals(state?.ToString(), "maximized", StringComparison.OrdinalIgnoreCase))
        {
            WindowState = WindowState.Maximized;
        }
    }

    private void CaptureNormalBounds()
    {
        if (!_opened || _closing)
            return;

        if (WindowState != WindowState.Normal)
            return;

        var scale = CurrentScreen()?.Scaling;
        if (scale is > 0)
            _windowScaling = scale.Value;

        if (Width <= 0 || Height <= 0)
            return;

        _normalBounds = new Rect(
            Position.X / _windowScaling,
            Position.Y / _windowScaling,
            Width,
            Height);
    }

    private void SaveWindowPlacement()
    {
        var scale = _windowScaling > 0 ? _windowScaling : 1.0;
        Rect bounds;

        if (WindowState == WindowState.Maximized && _normalBounds is { } normal)
        {
            bounds = normal;
        }
        else if (Width > 0 && Height > 0)
        {
            bounds = new Rect(
                Position.X / scale,
                Position.Y / scale,
                Width,
                Height);
        }
        else
        {
            return;
        }

        if (bounds.Width <= 0 || bounds.Height <= 0)
            return;

        _settings.Preferences["window_left"] = bounds.X;
        _settings.Preferences["window_top"] = bounds.Y;
        _settings.Preferences["window_width"] = bounds.Width;
        _settings.Preferences["window_height"] = bounds.Height;
        _settings.Preferences["window_state"] =
            WindowState == WindowState.Maximized ? "maximized" : "normal";
        _settings.SavePreferences();
    }

    private double ReadPreferenceDouble(string key, double fallback)
    {
        try
        {
            return _settings.Preferences.TryGetValue(key, out var value) && value != null
                ? Convert.ToDouble(value)
                : fallback;
        }
        catch
        {
            return fallback;
        }
    }

    private bool ReadPreferenceBool(string key, bool fallback)
    {
        try
        {
            return _settings.Preferences.TryGetValue(key, out var value) && value != null
                ? Convert.ToBoolean(value)
                : fallback;
        }
        catch
        {
            return fallback;
        }
    }

    private async Task ShowOpenError(string? error, string? errorKey = null)
    {
        if (!string.IsNullOrWhiteSpace(error))
            AppLog.Write("Falha ao abrir livro: " + error);

        var key = string.IsNullOrWhiteSpace(errorKey) ? "open_error" : errorKey;
        await MessageDialog.ShowAsync(this, _lang.T(key), _lang.T("error"), error: true);
    }

    private void RestoreReadingAfterFailedOpen(bool wasPlaying, bool wasPaused)
    {
        if (!wasPlaying || !_epub.HasContent())
            return;

        _playback.Start(wasPaused);
    }

    private void CloseCurrentBook()
    {
        if (!_epub.HasContent())
            return;

        SaveCurrentProgress(force: true);
        _playback.Stop();
        ResetReaderUi();
    }

    private async Task DeleteDataAsync()
    {
        var title = _lang.T("delete_data_title");
        var message = _lang.T("delete_data_msg");

        var confirmed = await MessageDialog.ShowAsync(this, message, title, yesNo: true);
        if (!confirmed)
            return;

        _playback.Stop();
        var success = _settings.DeleteAllData();
        _bookmarks.Clear();
        _tocOpen = false;
        _tocWidth = 280;
        ResetReaderUi();

        _theme = "system";
        _ttsErrorShown = false;
        _voiceMismatchNotified = false;
        ThemeService.ApplyTheme(_theme);
        ThemeService.ApplyTitleBarTheme(this);
        _lang.LoadLanguage("pt");
        Ui.CurrentLanguage = _lang.CurrentLanguage;
        _currentSpeed = 1.0;
        _tts.SetSpeed(_currentSpeed);
        _tts.SelectVoiceForLanguage("pt");
        RefreshAllUI();

        if (!success)
        {
            await MessageDialog.ShowAsync(this, _lang.T("error"), title, error: true);
        }
    }

    private void SaveCurrentProgress(bool force = false)
    {
        if (!_epub.HasContent() || string.IsNullOrEmpty(_epub.CurrentFile))
            return;

        var now = DateTime.UtcNow;
        if (!force && !_autosave.ShouldSave(_epub.CurrentFile, _epub.GlobalIndex, now))
            return;

        if (_settings.SaveProgress(
                _epub.CurrentFile,
                _epub.GlobalIndex,
                _epub.GetTotalParagraphs(),
                _tts.Speed,
                _epub.BookKey))
        {
            _autosave.MarkSaved(_epub.CurrentFile, _epub.GlobalIndex, now);
        }
        else
        {
            AppLog.Write("Não foi possível salvar o progresso de leitura.");
        }
    }

    private void ResetReaderUi()
    {
        _epub.CloseBook();
        HideNotice();

        UpdateBookHeader();
        ReadingStack.Children.Clear();
        _renderedParagraphs.Clear();
        _paragraphTextBlocks.Clear();
        _paragraphLinks.Clear();
        _phraseLayouts.Clear();
        _endNoteBlocks.Clear();

        _renderedChapter = null;
        ClearPhraseHighlight();
        _highlightedIndex = -1;
        _bookmarks.Clear();
        _noteReturnIndex = -1;
        StopSleepTimer();

        StatusText.Text = _lang.T("messages_no_book_open");
        ChapterList.Items.Clear();
        ApplyTocVisibility();
        ApplyReadingDirection();

        UpdateControlsState();
    }

    private async Task AlignVoiceWithBookAsync()
    {
        if (!_tts.IsAvailable)
            return;

        // Ao atualizar para uma versão com vozes neurais, preferências antigas
        // que apontavam para vozes robóticas (SSIP/espeak) deixam de prender o
        // leitor a elas uma única vez; escolhas posteriores são respeitadas.
        if (_tts.HasNeuralVoices && !IsNeuralVoiceMigrationDone())
            MigrateLegacyVoicesToNeural();

        var bookVoice = _settings.LoadBookVoice(_epub.CurrentFile, _epub.BookKey);
        if (!string.IsNullOrWhiteSpace(bookVoice))
        {
            if (_tts.SetVoiceByDescription(bookVoice))
                return;

            _settings.SaveBookVoice(_epub.CurrentFile, null, _epub.BookKey);
            AppLog.Write("A voz salva deste livro não está mais disponível: " + bookVoice);
        }

        if (string.IsNullOrWhiteSpace(_epub.Language))
            return;

        var savedVoice = _settings.Preferences["voice"]?.ToString();
        if (!string.IsNullOrWhiteSpace(savedVoice) && _tts.SetVoiceByDescription(savedVoice))
            return;

        var current = _tts.GetCurrentVoiceLanguageCode();
        if (string.Equals(current, _epub.Language, StringComparison.OrdinalIgnoreCase))
            return;

        var selected = _tts.SelectVoiceForLanguage(_epub.Language);
        if (selected == null && !_voiceMismatchNotified)
        {
            _voiceMismatchNotified = true;
            await MessageDialog.ShowAsync(
                this,
                string.Format(_lang.T("dialogs_no_compatible_voice"), _epub.Language),
                _lang.T("error"),
                error: true);
        }
    }

    private bool IsNeuralVoiceMigrationDone()
    {
        return _settings.Preferences.TryGetValue("neural_voice_migrated", out var value) &&
               value is bool done && done;
    }

    private void MigrateLegacyVoicesToNeural()
    {
        _settings.Preferences["neural_voice_migrated"] = true;

        var legacyBookVoice = _settings.LoadBookVoice(_epub.CurrentFile, _epub.BookKey);
        if (!string.IsNullOrWhiteSpace(legacyBookVoice) && !_tts.IsNeuralVoiceReference(legacyBookVoice))
        {
            if (!_settings.SaveBookVoice(_epub.CurrentFile, null, _epub.BookKey))
                AppLog.Write("Não foi possível limpar a voz antiga deste livro.");
        }

        var legacyGlobal = _settings.Preferences.TryGetValue("voice", out var voiceValue)
            ? voiceValue?.ToString()
            : null;
        if (!string.IsNullOrWhiteSpace(legacyGlobal) && !_tts.IsNeuralVoiceReference(legacyGlobal))
            _settings.Preferences["voice"] = null;

        if (!_settings.SavePreferences())
            AppLog.Write("Não foi possível salvar a migração para voz neural.");
    }
}
