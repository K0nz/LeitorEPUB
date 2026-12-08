using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using LeitorEPUB.Helpers;
using LeitorEPUB.Services;
using Microsoft.Win32;

namespace LeitorEPUB;

public partial class MainWindow
{
    // ============================================================
    // MENU ARQUIVO
    // ============================================================

    private async void OpenEpub_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = _lang.T("open_filter") };
        if (dialog.ShowDialog(this) != true)
            return;

        await OpenBookAsync(dialog.FileName);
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
        var previousCursor = Mouse.OverrideCursor;
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            // Salva o progresso antes de qualquer troca. A leitura é
            // interrompida para que callbacks atrasados do livro antigo não
            // caiam no novo.
            SaveCurrentProgress(force: true);
            FlushPendingSpeedSave();
            _playback.Stop();
            _ttsErrorShown = false;

            var result = await _book.TryOpenAsync(path);

            // Se a janela fechou durante a leitura do arquivo, não mexe em
            // controles que já foram descartados.
            if (_closing)
                return false;

            if (!result.Success)
            {
                RestoreReadingAfterFailedOpen(wasPlaying, wasPaused);
                ShowOpenError(result.Error);
                return false;
            }

            HideNotice();
            BookTitle.Text = string.IsNullOrWhiteSpace(_epub.Title)
                ? Path.GetFileName(path)
                : _epub.Title;
            BookTitle.ToolTip = string.IsNullOrWhiteSpace(_epub.Author) ? null : _epub.Author;

            _bookmarks.Clear();
            _bookmarks.AddRange(_settings.LoadBookmarks(_epub.CurrentFile));

            var progress = _settings.LoadProgress(_epub.CurrentFile);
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
            ApplyTocVisibility();
            if (_tocOpen)
                RefreshChapterList();
            return true;
        }
        finally
        {
            Mouse.OverrideCursor = previousCursor;
            _opening = false;
        }
    }

    /// <summary>
    /// Abre um arquivo recebido do Explorer ("Abrir com"), da linha de comando
    /// ou de um arrastar-e-soltar. Erros aparecem na interface já traduzida.
    /// </summary>
    public async void OpenFromShell(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;

        await OpenBookAsync(path);
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        var path = GetDroppedEpub(e.Data);
        e.Effects = path != null && File.Exists(path)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        var path = GetDroppedEpub(e.Data);
        if (path == null)
            return;

        e.Handled = true;
        await OpenBookAsync(path);
    }

    private static string? GetDroppedEpub(IDataObject data)
    {
        if (!data.GetDataPresent(DataFormats.FileDrop))
            return null;

        return FileDropHelper.GetFirstEpubPath(data.GetData(DataFormats.FileDrop) as string[]);
    }

    private void RestoreWindowPlacement()
    {
        if (!_settings.Preferences.ContainsKey("window_width") ||
            !_settings.Preferences.ContainsKey("window_height"))
        {
            return;
        }

        var saved = new Rect(
            ReadPreferenceDouble("window_left", Left),
            ReadPreferenceDouble("window_top", Top),
            ReadPreferenceDouble("window_width", Width),
            ReadPreferenceDouble("window_height", Height));

        var screen = new Rect(
            SystemParameters.VirtualScreenLeft,
            SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth,
            SystemParameters.VirtualScreenHeight);

        saved = WindowPlacementHelper.Normalize(saved, screen, MinWidth, MinHeight);

        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = saved.Left;
        Top = saved.Top;
        Width = saved.Width;
        Height = saved.Height;

        if (_settings.Preferences.TryGetValue("window_state", out var state) &&
            string.Equals(state?.ToString(), "maximized", StringComparison.OrdinalIgnoreCase))
        {
            WindowState = WindowState.Maximized;
        }
    }

    private void SaveWindowPlacement()
    {
        var bounds = WindowState == WindowState.Normal
            ? new Rect(Left, Top, ActualWidth, ActualHeight)
            : RestoreBounds;

        if (bounds.Width <= 0 || bounds.Height <= 0)
            return;

        _settings.Preferences["window_left"] = bounds.Left;
        _settings.Preferences["window_top"] = bounds.Top;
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
            var value = _settings.Preferences.TryGetValue(key, out var stored) ? stored : null;
            return value == null ? fallback : Convert.ToDouble(value);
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
            var value = _settings.Preferences.TryGetValue(key, out var stored) ? stored : null;
            return value == null ? fallback : Convert.ToBoolean(value);
        }
        catch
        {
            return fallback;
        }
    }

    private void ShowOpenError(string? error)
    {
        // O detalhe técnico fica no log; a janela mostra só o texto traduzido.
        if (!string.IsNullOrWhiteSpace(error))
            AppLog.Write("Falha ao abrir EPUB: " + error);

        MessageBox.Show(_lang.T("open_error"), _lang.T("error"));
    }

    /// <summary>
    /// Se a abertura falhou, o livro anterior continua aberto. Retoma a fala
    /// que tinha sido interrompida para não deixar o usuário no silêncio.
    /// </summary>
    private void RestoreReadingAfterFailedOpen(bool wasPlaying, bool wasPaused)
    {
        if (!wasPlaying || !_epub.HasContent())
            return;

        _playback.Start(wasPaused);
    }

    private void CloseEpub_Click(object sender, RoutedEventArgs e)
    {
        if (!_epub.HasContent())
            return;

        SaveCurrentProgress(force: true);
        _playback.Stop();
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
        _currentSpeed = 1.0;
        _tts.SetSpeed(_currentSpeed);
        _tts.SelectVoiceForLanguage("pt");
        RefreshAllUI();

        if (!success)
            MessageBox.Show(_lang.T("error"), title, MessageBoxButton.OK, MessageBoxImage.Error);
    }

    private void Exit_Click(object sender, RoutedEventArgs e) => Close();

    /// <summary>
    /// Grava o progresso. Sem <paramref name="force"/>, respeita o intervalo
    /// mínimo do autosave; trocar ou fechar o livro sempre grava na hora.
    /// </summary>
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
                _tts.Speed))
        {
            _autosave.MarkSaved(_epub.CurrentFile, _epub.GlobalIndex, now);
        }
        else
        {
            AppLog.Write("Não foi possível salvar o progresso de leitura.");
        }
    }

    /// <summary>
    /// Autosave periódico: um travamento perde no máximo o intervalo
    /// configurado, em vez da sessão inteira.
    /// </summary>
    private void AutosaveProgress() => SaveCurrentProgress();

    private void ResetReaderUi()
    {
        _epub.CloseBook();
        HideNotice();

        BookTitle.Text = _lang.T("messages_no_book_open");
        BookTitle.ToolTip = null;
        Title = "LeitorEPUB";
        TextArea.Document = new FlowDocument();

        _renderedChapter = null;
        _renderedDocument = null;
        _renderedParagraphs.Clear();
        _highlightedIndex = -1;
        _bookmarks.Clear();

        StatusText.Text = _lang.T("messages_no_book_open");
        ChapterList.Items.Clear();
        ApplyTocVisibility();
        ApplyReadingDirection();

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

}
