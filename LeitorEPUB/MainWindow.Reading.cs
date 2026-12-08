using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LeitorEPUB.Helpers;
using LeitorEPUB.Services;

namespace LeitorEPUB;

public partial class MainWindow
{
    /// <summary>
    /// Idioma que define a direção da leitura. Com um livro aberto, a voz
    /// ativa é a referência porque é ela que dita o sentido em que o livro é
    /// ouvido; o idioma do livro fica como reserva quando o TTS não está
    /// disponível. Sem livro, vale a direção da interface.
    /// </summary>
    private bool ReadingIsRightToLeft =>
        !_epub.HasContent()
            ? TextDirectionHelper.IsRightToLeft(_lang.CurrentLanguage)
            : TextDirectionHelper.IsRightToLeftReading(
                _tts.IsAvailable ? _tts.GetCurrentVoiceLanguageCode() : null,
                _epub.Language);

    private void UpdateControlsState()
    {
        var hasBook = _epub.HasContent();

        MenuCloseEpub.IsEnabled = hasBook;
        MenuSearch.IsEnabled = hasBook;
        MenuAddBookmark.IsEnabled = hasBook;
        MenuBookmarks.IsEnabled = hasBook;
        PrevButton.IsEnabled = hasBook;
        NextButton.IsEnabled = hasBook;
        PlayButton.IsEnabled = hasBook;
        TocButton.IsEnabled = hasBook;
        SpeedMinus.IsEnabled = hasBook;
        SpeedPlus.IsEnabled = hasBook;
    }

    /// <summary>
    /// Único lugar que traduz o estado da leitura para o rótulo do botão.
    /// </summary>
    private void UpdatePlayButton()
    {
        PlayButton.Content = _playback.IsSpeaking
            ? _lang.T("toolbar_pause")
            : _lang.T("toolbar_play");
        PlayButton.ToolTip = _lang.T("toolbar_play") + " / " + _lang.T("toolbar_pause") + " (Space)";
    }

    private void SetPosition(int index)
    {
        _epub.GlobalIndex = index;
        ShowParagraph();
        UpdateStatusText();
        SyncTocSelection();
    }

    private void MoveParagraph(int delta)
    {
        if (!_epub.HasContent())
            return;

        var target = Math.Clamp(
            _epub.GlobalIndex + delta, 0, _epub.GetTotalParagraphs() - 1);
        _playback.MoveTo(target);
    }

    private void MoveToChapter(int index)
    {
        if (!_epub.HasContent() || index < 0 || index >= _epub.Chapters.Count)
            return;

        _playback.MoveTo(_epub.Chapters[index].GlobalStart);
    }

    private void MoveChapter(int delta)
    {
        var current = _epub.GetCurrentChapter();
        if (current == null)
            return;

        MoveToChapter(_epub.Chapters.IndexOf(current) + delta);
    }

    /// <summary>
    /// Mostra um aviso curto sem competir com a posição do parágrafo na barra
    /// de status. O aviso some sozinho depois de alguns segundos.
    /// </summary>
    private void ShowNotice(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return;

        NoticeText.Text = message;
        NoticeText.Visibility = Visibility.Visible;
        _noticeTimer.Stop();
        _noticeTimer.Start();
    }

    private void HideNotice()
    {
        _noticeTimer.Stop();
        NoticeText.Visibility = Visibility.Collapsed;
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
            catch (Exception ex)
            {
                AppLog.Write("Falha ao formatar a posição do parágrafo: " + ex.Message);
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

        var rtl = ReadingIsRightToLeft;
        var doc = new FlowDocument
        {
            FontFamily = TextArea.FontFamily,
            FontSize = TextArea.FontSize,
            LineHeight = 27,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight
        };
        _renderedParagraphs.Clear();

        for (var i = 0; i < chapter.Paragraphs.Count; i++)
        {
            var paragraph = new Paragraph
            {
                Margin = new Thickness(0, 0, 0, 10),
                BorderBrush = Brushes.Transparent
            };
            ApplyParagraphDirection(paragraph, rtl);
            paragraph.Inlines.Add(new Run(chapter.Paragraphs[i]));
            doc.Blocks.Add(paragraph);
            _renderedParagraphs.Add(paragraph);
        }

        TextArea.Document = doc;
        _renderedDocument = doc;
        _renderedChapter = chapter;
        _highlightedIndex = -1;
        ApplyReadingDirection();
        UpdateHighlight(currentParaInChapter);
    }

    /// <summary>
    /// O texto e a navegação seguem o idioma da voz ativa, não o da interface.
    /// Assim um livro árabe fica RTL mesmo com o menu em português. Sem voz,
    /// o idioma do livro decide.
    /// </summary>
    private void ApplyReadingDirection()
    {
        var rtl = ReadingIsRightToLeft;
        var direction = rtl
            ? FlowDirection.RightToLeft
            : FlowDirection.LeftToRight;

        TextArea.FlowDirection = direction;
        if (_renderedDocument != null)
            _renderedDocument.FlowDirection = direction;

        foreach (var paragraph in _renderedParagraphs)
            ApplyParagraphDirection(paragraph, rtl);

        // O índice, a posição e o título trazem texto do livro, não da
        // interface: um livro em português mantém "1. Título" mesmo com o
        // menu em árabe. Sem livro, o título volta a herdar a direção da UI.
        ChapterList.FlowDirection = direction;
        StatusText.FlowDirection = direction;
        if (_epub.HasContent())
            BookTitle.FlowDirection = direction;
        else
            BookTitle.ClearValue(FlowDirectionProperty);

        UpdateNavigationToolTips(rtl);
    }

    private static void ApplyParagraphDirection(Paragraph paragraph, bool rtl)
    {
        paragraph.TextAlignment = rtl ? TextAlignment.Right : TextAlignment.Left;
        paragraph.FlowDirection = rtl
            ? FlowDirection.RightToLeft
            : FlowDirection.LeftToRight;

        // A margem do destaque é uma borda reservada, não um caractere no
        // texto: copiar ou usar leitor de tela não mostra mais o "►".
        paragraph.BorderThickness = rtl
            ? new Thickness(0, 0, 4, 0)
            : new Thickness(4, 0, 0, 0);
        paragraph.Padding = rtl
            ? new Thickness(0, 1, 6, 1)
            : new Thickness(6, 1, 0, 1);
    }

    private void UpdateNavigationToolTips(bool rtl)
    {
        var previousArrow = rtl ? "→" : "←";
        var nextArrow = rtl ? "←" : "→";

        PrevButton.ToolTip =
            _lang.T("toolbar_previous") + " (PageUp / " + previousArrow + ")";
        NextButton.ToolTip =
            _lang.T("toolbar_next") + " (PageDown / " + nextArrow + ")";
    }

    private DispatcherOperation? _pendingBringIntoView;

    private void UpdateHighlight(int index)
    {
        if (_highlightedIndex >= 0 && _highlightedIndex < _renderedParagraphs.Count)
            SetHighlight(_renderedParagraphs[_highlightedIndex], false);

        if (index >= 0 && index < _renderedParagraphs.Count)
            SetHighlight(_renderedParagraphs[index], true);

        _highlightedIndex = index;

        if (index >= 0 && index < _renderedParagraphs.Count)
        {
            // Só o último BringIntoView interessa; cancelar o anterior evita
            // uma fila de rolagens quando a leitura avança rápido.
            _pendingBringIntoView?.Abort();
            _pendingBringIntoView = Dispatcher.BeginInvoke(new Action(() =>
            {
                _pendingBringIntoView = null;
                try { _renderedParagraphs[index].BringIntoView(); } catch { }
            }), DispatcherPriority.Loaded);
        }
    }

    private static readonly SolidColorBrush HighlightDark =
        CreateFrozenBrush(Color.FromRgb(70, 70, 0));
    private static readonly SolidColorBrush HighlightLight =
        CreateFrozenBrush(Color.FromRgb(255, 255, 0));
    private static readonly SolidColorBrush AccentDark =
        CreateFrozenBrush(Color.FromRgb(210, 180, 40));
    private static readonly SolidColorBrush AccentLight =
        CreateFrozenBrush(Color.FromRgb(180, 140, 0));

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static void SetHighlight(Paragraph paragraph, bool highlighted)
    {
        var dark = ThemeService.IsDarkMode;
        paragraph.Background = highlighted
            ? (dark ? HighlightDark : HighlightLight)
            : Brushes.Transparent;
        paragraph.BorderBrush = highlighted
            ? (dark ? AccentDark : AccentLight)
            : Brushes.Transparent;
    }

    private void RefreshHighlightColors()
    {
        for (var i = 0; i < _renderedParagraphs.Count; i++)
            SetHighlight(_renderedParagraphs[i], i == _highlightedIndex);
    }

    // ============================================================
    // ÍNDICE DE CAPÍTULOS
    // ============================================================

    private void TocToggle_Click(object sender, RoutedEventArgs e) =>
        SetTocOpen(!_tocOpen, persist: true);

    private void SetTocOpen(bool open, bool persist)
    {
        if (!open)
            CaptureTocWidth();

        _tocOpen = open;
        ApplyTocVisibility();

        if (open)
            RefreshChapterList();

        if (persist)
            SaveTocPreferences();
    }

    private void ApplyTocVisibility()
    {
        var visible = _tocOpen && _epub.HasContent();

        ChapterPanel.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        TocSplitter.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        TocColumn.MinWidth = visible ? ChapterPanel.MinWidth : 0;
        TocColumn.MaxWidth = visible ? ChapterPanel.MaxWidth : double.PositiveInfinity;
        TocColumn.Width = visible ? new GridLength(_tocWidth) : new GridLength(0);
        TocButton.Content = visible ? "×" : "☰";
    }

    private void CaptureTocWidth()
    {
        if (TocColumn.ActualWidth >= ChapterPanel.MinWidth)
            _tocWidth = Math.Clamp(TocColumn.ActualWidth, 200, 360);
    }

    private void SaveTocPreferences()
    {
        _settings.Preferences["toc_open"] = _tocOpen;
        _settings.Preferences["toc_width"] = _tocWidth;
        _settings.SavePreferences();
    }

    private void TocSplitter_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        CaptureTocWidth();
        SaveTocPreferences();
    }

    private void RefreshChapterList()
    {
        _suppressChapterSelection = true;
        try
        {
            ChapterList.Items.Clear();
            if (!_epub.HasContent())
                return;

            for (var i = 0; i < _epub.Chapters.Count; i++)
                ChapterList.Items.Add((i + 1) + ". " + _epub.Chapters[i].Title);

            var current = _epub.GetCurrentChapter();
            var index = current == null ? -1 : _epub.Chapters.IndexOf(current);
            ChapterList.SelectedIndex = index;
            if (index >= 0 && index < ChapterList.Items.Count)
                ChapterList.ScrollIntoView(ChapterList.Items[index]);
        }
        finally
        {
            _suppressChapterSelection = false;
        }
    }

    /// <summary>
    /// Acompanha a leitura sem reconstruir a lista a cada parágrafo.
    /// </summary>
    private void SyncTocSelection()
    {
        if (!_tocOpen || ChapterPanel.Visibility != Visibility.Visible)
            return;

        if (!_epub.HasContent() || ChapterList.Items.Count != _epub.Chapters.Count)
            return;

        var current = _epub.GetCurrentChapter();
        if (current == null)
            return;

        var index = _epub.Chapters.IndexOf(current);
        if (index < 0 || ChapterList.SelectedIndex == index)
            return;

        _suppressChapterSelection = true;
        try
        {
            ChapterList.SelectedIndex = index;
            ChapterList.ScrollIntoView(ChapterList.Items[index]);
        }
        finally
        {
            _suppressChapterSelection = false;
        }
    }

    private void ChapterList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressChapterSelection)
            return;

        MoveToChapter(ChapterList.SelectedIndex);
    }

    /// <summary>
    /// Clicar no capítulo já selecionado não dispara SelectionChanged; nesse
    /// caso o clique volta ao início do capítulo mesmo assim.
    /// </summary>
    private void ChapterList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var item = ItemsControl.ContainerFromElement(
            ChapterList, e.OriginalSource as DependencyObject) as ListBoxItem;
        if (item == null || !item.IsSelected)
            return;

        MoveToChapter(ChapterList.ItemContainerGenerator.IndexFromContainer(item));
        e.Handled = true;
    }
}
