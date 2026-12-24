using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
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
    /// Associa todos os formatos de livro suportados ao executável atual no
    /// perfil do usuário. Não exige administrador e não substitui
    /// silenciosamente a escolha do Windows.
    /// </summary>
    private void AssociateEpub_Click(object sender, RoutedEventArgs e)
    {
        if (!FileAssociationHelper.Register(out var error))
        {
            MessageBox.Show(
                _lang.T("association_error") + "\n\n" + error,
                _lang.T("association_title"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            return;
        }

        var message = FileAssociationHelper.IsDefaultForAllFormats
            ? _lang.T("association_done")
            : _lang.T("association_needs_default");

        MessageBox.Show(
            message,
            _lang.T("association_title"),
            MessageBoxButton.OK,
            MessageBoxImage.Information);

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
                ShowOpenError(result.Error, _book.LastErrorKey);
                return false;
            }

            HideNotice();
            _noteReturnIndex = -1;
            UpdateBookHeader();

            var progress = _settings.LoadProgress(_epub.CurrentFile, _epub.BookKey);
            var totalParagraphs = _epub.GetTotalParagraphs();
            var legacyTotal = progress?.TotalParagraphs ?? 0;

            // As notas deixaram de ocupar posições no texto. Um progresso
            // salvo pela versão antiga é convertido pela proporção para o
            // ouvinte não voltar para o começo do livro.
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
    /// Reencontra os marcadores depois que as notas saíram do fluxo. A prévia
    /// do texto é a pista mais confiável; a proporção fica como reserva.
    /// </summary>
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

            // Dois marcadores antigos podem cair no mesmo parágrafo quando
            // o trecho entre eles era uma nota removida.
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

    /// <summary>
    /// Traz a janela existente para frente quando outra instância recebe um
    /// arquivo do Windows.
    /// </summary>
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

        return FileDropHelper.GetFirstBookPath(data.GetData(DataFormats.FileDrop) as string[]);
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

    /// <summary>
    /// Atualiza o cabeçalho com a identidade do livro: capa (ou monograma
    /// gerado), título, autor e progresso. O mesmo método cobre o estado sem
    /// livro, para a janela nunca mostrar dados da obra anterior.
    /// </summary>
    private void UpdateBookHeader()
    {
        var hasBook = _epub.HasContent();
        EmptyState.Visibility = hasBook ? Visibility.Collapsed : Visibility.Visible;
        BookHeader.Visibility = hasBook ? Visibility.Visible : Visibility.Collapsed;
        PlaybackBar.Visibility = hasBook ? Visibility.Visible : Visibility.Collapsed;

        if (!hasBook)
        {
            BookTitle.Text = _lang.T("messages_no_book_open");
            BookTitle.ToolTip = null;
            BookAuthor.Text = string.Empty;
            BookAuthor.Visibility = Visibility.Collapsed;
            BookProgressPanel.Visibility = Visibility.Collapsed;
            CoverFrame.Visibility = Visibility.Collapsed;
            CoverImage.Source = null;
            CoverInitials.Text = string.Empty;
            Title = _lang.T("title");
            return;
        }

        var displayTitle = string.IsNullOrWhiteSpace(_epub.Title)
            ? Path.GetFileNameWithoutExtension(_epub.CurrentFile)
            : _epub.Title;

        BookTitle.Text = displayTitle;
        BookTitle.ToolTip = displayTitle;
        BookAuthor.Text = _epub.Author;
        BookAuthor.Visibility = string.IsNullOrWhiteSpace(_epub.Author)
            ? Visibility.Collapsed
            : Visibility.Visible;
        CoverFrame.Visibility = Visibility.Visible;
        CoverFrame.Background = GetCoverBrush(_epub.BookKey);
        CoverInitials.Text = GetInitials(displayTitle);
        CoverImage.Source = CreateCoverImage(_epub.CoverImage);
        CoverInitials.Visibility = CoverImage.Source == null
            ? Visibility.Visible
            : Visibility.Collapsed;

        UpdateBookProgress();
    }

    private void UpdateBookProgress()
    {
        if (!_epub.HasContent())
        {
            BookProgressPanel.Visibility = Visibility.Collapsed;
            BookProgressBar.Value = 0;
            BookProgressText.Text = string.Empty;
            return;
        }

        var percentage = Math.Clamp(_epub.GetProgressPercentage(), 0, 100);
        BookProgressPanel.Visibility = Visibility.Visible;
        BookProgressBar.Value = percentage;
        BookProgressText.Text = percentage.ToString("F0") + "%";
    }

    private static Brush GetCoverBrush(string? bookKey)
    {
        var hash = 2166136261u;
        foreach (var ch in bookKey ?? string.Empty)
        {
            hash ^= ch;
            hash *= 16777619u;
        }

        var color = CoverColors[hash % (uint)CoverColors.Length];
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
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

    private static ImageSource? CreateCoverImage(byte[]? bytes)
    {
        if (bytes == null || bytes.Length == 0)
            return null;

        try
        {
            using var stream = new MemoryStream(bytes);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 120;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch
        {
            return null;
        }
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

    private void ShowOpenError(string? error, string? errorKey = null)
    {
        // O detalhe técnico fica no log; a janela mostra o texto traduzido
        // específico quando existe (por exemplo, DRM) ou o genérico.
        if (!string.IsNullOrWhiteSpace(error))
            AppLog.Write("Falha ao abrir livro: " + error);

        var key = string.IsNullOrWhiteSpace(errorKey) ? "open_error" : errorKey;
        MessageBox.Show(_lang.T(key), _lang.T("error"));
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

    /// <summary>
    /// Autosave periódico: um travamento perde no máximo o intervalo
    /// configurado, em vez da sessão inteira.
    /// </summary>
    private void AutosaveProgress() => SaveCurrentProgress();

    private void ResetReaderUi()
    {
        _epub.CloseBook();
        HideNotice();

        UpdateBookHeader();
        TextArea.Document = new FlowDocument();

        _renderedChapter = null;
        _renderedDocument = null;
        _renderedParagraphs.Clear();
        _phraseLayouts.Clear();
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

    private void AlignVoiceWithBook()
    {
        if (!_tts.IsAvailable)
            return;

        // Ao instalar vozes neurais pela primeira vez, preferências antigas que
        // apontavam para vozes SAPI deixam de prender o leitor a elas; escolhas
        // posteriores são respeitadas.
        var migrated = false;
        if (_tts.HasNeuralVoices && !IsNeuralVoiceMigrationDone())
            migrated = MigrateLegacyVoicesToNeural();

        // A voz escolhida para este livro vence qualquer preferência geral.
        var bookVoice = _settings.LoadBookVoice(_epub.CurrentFile, _epub.BookKey);
        if (!string.IsNullOrWhiteSpace(bookVoice))
        {
            if (_tts.SetVoiceByDescription(bookVoice))
                return;

            // A voz pode ter sido removida do Windows. Descarta apenas esta
            // escolha e deixa a abertura do livro seguir normalmente.
            _settings.SaveBookVoice(_epub.CurrentFile, null, _epub.BookKey);
            AppLog.Write("A voz salva deste livro não está mais disponível: " + bookVoice);
        }

        if (migrated)
        {
            var neuralLanguage = string.IsNullOrWhiteSpace(_epub.Language)
                ? _tts.CurrentLanguage
                : _epub.Language;
            if (_tts.SelectVoiceForLanguage(neuralLanguage) != null)
                return;
        }

        if (string.IsNullOrWhiteSpace(_epub.Language))
            return;

        // Sem escolha para o livro, vale a voz padrão do aplicativo.
        var savedVoice = _settings.Preferences.TryGetValue("voice", out var savedVoiceValue)
            ? savedVoiceValue?.ToString()
            : null;
        if (!string.IsNullOrWhiteSpace(savedVoice) && _tts.SetVoiceByDescription(savedVoice))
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

    private bool IsNeuralVoiceMigrationDone()
    {
        return _settings.Preferences.TryGetValue("neural_voice_migrated", out var value) &&
               value is bool done && done;
    }

    private bool MigrateLegacyVoicesToNeural()
    {
        _settings.Preferences["neural_voice_migrated"] = true;
        var cleared = false;

        var legacyBookVoice = _settings.LoadBookVoice(_epub.CurrentFile, _epub.BookKey);
        if (!string.IsNullOrWhiteSpace(legacyBookVoice) && !_tts.IsNeuralVoiceReference(legacyBookVoice))
        {
            if (_settings.SaveBookVoice(_epub.CurrentFile, null, _epub.BookKey))
                cleared = true;
            else
                AppLog.Write("Não foi possível limpar a voz antiga deste livro.");
        }

        var legacyGlobal = _settings.Preferences.TryGetValue("voice", out var voiceValue)
            ? voiceValue?.ToString()
            : null;
        if (!string.IsNullOrWhiteSpace(legacyGlobal) && !_tts.IsNeuralVoiceReference(legacyGlobal))
        {
            _settings.Preferences["voice"] = null;
            cleared = true;
        }

        if (!_settings.SavePreferences())
            AppLog.Write("Não foi possível salvar a migração para voz neural.");

        return cleared;
    }

}
