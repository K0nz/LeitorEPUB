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
using LeitorEPUB.Models;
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
        MenuSleepTimer.IsEnabled = hasBook;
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
        if (_tts.IsAwaitingNote)
        {
            PlayButton.Content = _lang.T("note_continue");
            PlayButton.ToolTip = _lang.T("note_prompt");
            return;
        }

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
        UpdateBookProgress();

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

        ClearPhraseHighlight();
        _phraseLayouts.Clear();

        var rtl = ReadingIsRightToLeft;
        var doc = new FlowDocument
        {
            FontFamily = new FontFamily(_typography.FontFamily),
            FontSize = _typography.FontSize,
            LineHeight = TypographyHelper.GetLineHeight(_typography),
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight
        };
        _renderedParagraphs.Clear();

        for (var i = 0; i < chapter.Paragraphs.Count; i++)
        {
            var paragraph = new Paragraph
            {
                Margin = new Thickness(0, 0, 0, _typography.ParagraphSpacing),
                BorderBrush = Brushes.Transparent
            };
            ApplyParagraphDirection(paragraph, rtl);
            var layout = AddParagraphInlines(
                paragraph, chapter.Paragraphs[i], chapter.GlobalStart + i);
            if (layout != null)
                _phraseLayouts[paragraph] = layout;
            doc.Blocks.Add(paragraph);
            _renderedParagraphs.Add(paragraph);
        }

        AddEndNotes(doc, chapter, rtl);

        TextArea.Document = doc;
        _renderedDocument = doc;
        _renderedChapter = chapter;
        _highlightedIndex = -1;
        ApplyReadingDirection();
        UpdateHighlight(currentParaInChapter);
    }

    /// <summary>
    /// Monta o texto do parágrafo com os links reais. Notas viram um link
    /// curto (o próprio número no texto); links externos ficam como texto
    /// simples, por segurança.
    /// </summary>
    /// <remarks>
    /// O texto é dividido em frases curtas, e cada frase guarda os elementos
    /// visuais que precisam mudar de cor durante a fala. A divisão não altera
    /// o texto lido: serve só para o destaque acompanhar a voz.
    /// </remarks>
    private PhraseLayout? AddParagraphInlines(
        Paragraph paragraph, ParagraphInfo info, int globalIndex)
    {
        var text = info.Text;
        if (string.IsNullOrEmpty(text))
            return null;

        var layout = new PhraseLayout();
        layout.Phrases.AddRange(SpeechGuideHelper.SplitPhrases(text));
        foreach (var _ in layout.Phrases)
            layout.Inlines.Add(new List<Inline>());

        Inline CreateInline(int start, int end, TextLink? link)
        {
            var value = text[start..end];

            if (link == null)
                return new Run(value);

            if (link.IsNote && !string.IsNullOrWhiteSpace(link.NoteText))
            {
                var hyperlink = new Hyperlink(new Run(value))
                {
                    Tag = new NoteLinkTag(globalIndex, link),
                    ToolTip = _lang.T("note_tooltip", Shorten(link.NoteText, 420))
                };
                hyperlink.SetResourceReference(
                    TextElement.ForegroundProperty, "FocusBrush");
                hyperlink.Click += NoteLink_Click;
                return hyperlink;
            }

            if (!link.IsExternal && link.TargetGlobalIndex >= 0)
            {
                var hyperlink = new Hyperlink(new Run(value))
                {
                    Tag = link.TargetGlobalIndex,
                    ToolTip = _lang.T("link_go_to_target")
                };
                hyperlink.SetResourceReference(
                    TextElement.ForegroundProperty, "FocusBrush");
                hyperlink.Click += InternalLink_Click;
                return hyperlink;
            }

            // Links externos são apenas lidos; não criam hiperlink.
            return new Run(value);
        }

        void AddRange(int start, int end, TextLink? link)
        {
            var cursor = start;
            while (cursor < end)
            {
                var phraseIndex = -1;
                var chunkEnd = end;

                for (var i = 0; i < layout.Phrases.Count; i++)
                {
                    var phrase = layout.Phrases[i];
                    if (cursor >= phrase.Start && cursor < phrase.End)
                    {
                        phraseIndex = i;
                        chunkEnd = Math.Min(end, phrase.End);
                        break;
                    }

                    if (cursor < phrase.Start)
                    {
                        chunkEnd = Math.Min(end, phrase.Start);
                        break;
                    }
                }

                if (chunkEnd <= cursor)
                    chunkEnd = end;

                var inline = CreateInline(cursor, chunkEnd, link);
                paragraph.Inlines.Add(inline);
                if (phraseIndex >= 0)
                    layout.Inlines[phraseIndex].Add(inline);

                cursor = chunkEnd;
            }
        }

        var textCursor = 0;
        foreach (var link in info.Links)
        {
            if (link.Start < textCursor || link.Start >= text.Length)
                continue;

            var linkEnd = Math.Min(link.End, text.Length);
            if (linkEnd <= link.Start)
                continue;

            if (link.Start > textCursor)
                AddRange(textCursor, link.Start, null);

            AddRange(link.Start, linkEnd, link);
            textCursor = linkEnd;
        }

        if (textCursor < text.Length)
            AddRange(textCursor, text.Length, null);

        return layout;
    }

    private void AddEndNotes(FlowDocument doc, Chapter chapter, bool rtl)
    {
        if (chapter.EndNotes.Count == 0)
            return;

        var separator = new Paragraph
        {
            Margin = new Thickness(0, _typography.ParagraphSpacing * 2, 0,
                _typography.ParagraphSpacing)
        };
        ApplyParagraphDirection(separator, rtl);
        separator.TextAlignment = TextAlignment.Center;
        separator.Inlines.Add(new Run("• • •")
        {
            Foreground = Brushes.Gray
        });
        doc.Blocks.Add(separator);

        var heading = new Paragraph
        {
            Margin = new Thickness(0, 0, 0, _typography.ParagraphSpacing),
            FontWeight = FontWeights.Bold,
            FontSize = Math.Max(12, _typography.FontSize * 0.95)
        };
        ApplyParagraphDirection(heading, rtl);
        heading.Inlines.Add(new Run(_lang.T("settings_notes")));
        doc.Blocks.Add(heading);

        foreach (var note in chapter.EndNotes)
        {
            if (string.IsNullOrWhiteSpace(note))
                continue;

            var paragraph = new Paragraph
            {
                Margin = new Thickness(0, 0, 0, _typography.ParagraphSpacing),
                FontSize = Math.Max(11, _typography.FontSize * 0.88),
                FontStyle = FontStyles.Italic
            };
            ApplyParagraphDirection(paragraph, rtl);
            paragraph.Inlines.Add(new Run(note));
            doc.Blocks.Add(paragraph);
        }
    }

    private static string Shorten(string? text, int limit)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        var clean = text.Trim();
        return clean.Length <= limit ? clean : clean[..limit].TrimEnd() + "…";
    }

    private sealed record NoteLinkTag(int ParagraphIndex, TextLink Link);

    private void NoteLink_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Hyperlink hyperlink ||
            hyperlink.Tag is not NoteLinkTag tag)
        {
            return;
        }

        e.Handled = true;
        var wasPlaying = _playback.IsPlaying;

        // O link leva ao ponto do texto em que a nota será lida. A voz já
        // lê a nota no meio da frase; o clique serve para quem está olhando.
        if (tag.ParagraphIndex != _epub.GlobalIndex || !wasPlaying)
        {
            _noteReturnIndex = _epub.GlobalIndex;
            _playback.MoveTo(tag.ParagraphIndex);
        }

        if (!wasPlaying)
            _playback.Start();

        ShowNotice(_lang.T("note_return_hint"));
    }

    private void InternalLink_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Hyperlink hyperlink || hyperlink.Tag is not int target)
            return;

        e.Handled = true;
        _playback.MoveTo(target);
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

    private void ApplyParagraphDirection(Paragraph paragraph, bool rtl)
    {
        paragraph.TextAlignment = TypographyHelper.IsJustified(_typography)
            ? TextAlignment.Justify
            : rtl ? TextAlignment.Right : TextAlignment.Left;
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

        // Ao trocar de parágrafo, a frase anterior não deve continuar acesa.
        if (_highlightedPhraseParagraph != null &&
            (index < 0 || index >= _renderedParagraphs.Count ||
             !ReferenceEquals(_renderedParagraphs[index], _highlightedPhraseParagraph)))
        {
            ClearPhraseHighlight();
        }

        _highlightedIndex = index;

        if (index >= 0 && index < _renderedParagraphs.Count)
        {
            // Só o último BringIntoView interessa; cancelar o anterior evita
            // uma fila de rolagens quando a leitura avança rápido.
            _pendingBringIntoView?.Abort();
            _pendingBringIntoView = Dispatcher.BeginInvoke(new Action(() =>
            {
                _pendingBringIntoView = null;
                try
                {
                    ScrollPointerIntoView(
                        _renderedParagraphs[index].ContentStart, force: false);
                }
                catch { }
            }), DispatcherPriority.Loaded);
        }
    }

    private static readonly SolidColorBrush HighlightDark =
        CreateFrozenBrush(Color.FromRgb(58, 58, 24));
    private static readonly SolidColorBrush HighlightLight =
        CreateFrozenBrush(Color.FromRgb(255, 248, 214));
    private static readonly SolidColorBrush AccentDark =
        CreateFrozenBrush(Color.FromRgb(150, 132, 42));
    private static readonly SolidColorBrush AccentLight =
        CreateFrozenBrush(Color.FromRgb(176, 146, 0));
    private static readonly SolidColorBrush PhraseDark =
        CreateFrozenBrush(Color.FromRgb(92, 81, 21));
    private static readonly SolidColorBrush PhraseLight =
        CreateFrozenBrush(Color.FromRgb(255, 224, 138));

    private static SolidColorBrush PhraseBrush =>
        ThemeService.IsDarkMode ? PhraseDark : PhraseLight;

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

        if (_highlightedPhraseInlines.Count == 0)
            return;

        var brush = PhraseBrush;
        foreach (var inline in _highlightedPhraseInlines)
            SetInlineBackground(inline, brush);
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
