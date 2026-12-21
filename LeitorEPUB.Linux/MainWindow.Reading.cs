using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LeitorEPUB.Helpers;
using LeitorEPUB.Models;
using LeitorEPUB.Services;

namespace LeitorEPUB;

public partial class MainWindow
{
    private sealed record ParagraphLinkRange(int Start, int End, TextLink Link, int GlobalIndex);

    private readonly List<(Border Container, SelectableTextBlock Block, bool IsHeading)> _endNoteBlocks = new();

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

    private void UpdatePlayButton()
    {
        if (_tts.IsAwaitingNote)
        {
            PlayButton.Content = _lang.T("note_continue");
            ToolTip.SetTip(PlayButton, _lang.T("note_prompt"));
            return;
        }

        PlayButton.Content = _playback.IsSpeaking
            ? _lang.T("toolbar_pause")
            : _lang.T("toolbar_play");
        ToolTip.SetTip(PlayButton,
            _lang.T("toolbar_play") + " / " + _lang.T("toolbar_pause") + " (Space)");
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

    private void ShowNotice(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return;

        NoticeText.Text = message;
        NoticeText.IsVisible = true;
        _noticeTimer.Stop();
        _noticeTimer.Start();
    }

    private void HideNotice()
    {
        _noticeTimer.Stop();
        NoticeText.IsVisible = false;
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

    // ============================================================
    // RENDERIZAÇÃO DO CAPÍTULO
    // ============================================================

    private void ShowParagraph()
    {
        if (!_epub.HasContent())
            return;

        var chapter = _epub.GetCurrentChapter();
        if (chapter == null)
            return;

        Title = _lang.T("title") + " - " + chapter.Title;
        var currentParaInChapter = _epub.GlobalIndex - chapter.GlobalStart;

        if (ReferenceEquals(_renderedChapter, chapter) &&
            _renderedParagraphs.Count == chapter.Paragraphs.Count)
        {
            UpdateHighlight(currentParaInChapter);
            return;
        }

        ClearPhraseHighlight();
        _phraseLayouts.Clear();
        _paragraphLinks.Clear();
        _paragraphTextBlocks.Clear();
        _renderedParagraphs.Clear();
        _endNoteBlocks.Clear();
        ReadingStack.Children.Clear();

        var rtl = ReadingIsRightToLeft;
        for (var i = 0; i < chapter.Paragraphs.Count; i++)
        {
            var info = chapter.Paragraphs[i];
            var globalIndex = chapter.GlobalStart + i;

            var block = CreateReadableTextBlock();
            var container = new Border
            {
                Child = block,
                Background = Brushes.Transparent,
                BorderBrush = Brushes.Transparent,
                CornerRadius = new CornerRadius(3),
                Margin = new Thickness(0, 0, 0, _typography.ParagraphSpacing)
            };

            ApplyParagraphDirection(container, rtl);

            var layout = AddParagraphInlines(block, container, info, globalIndex);
            if (layout != null)
                _phraseLayouts[container] = layout;
            _paragraphTextBlocks[container] = block;

            AttachParagraphPointerHandlers(container, block, info, globalIndex);

            _renderedParagraphs.Add(container);
            ReadingStack.Children.Add(container);
        }

        AddEndNotes(chapter, rtl);

        _renderedChapter = chapter;
        _highlightedIndex = -1;
        ApplyReadingDirection();
        UpdateHighlight(currentParaInChapter);
    }

    private static SelectableTextBlock CreateReadableTextBlock()
    {
        var block = new SelectableTextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Background = Brushes.Transparent,
            LineHeight = double.NaN
        };
        block.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("ForegroundBrush"));
        block.Bind(SelectableTextBlock.SelectionBrushProperty,
            new DynamicResourceExtension("AccentSoftBrush"));
        block.Bind(SelectableTextBlock.SelectionForegroundBrushProperty,
            new DynamicResourceExtension("ForegroundBrush"));
        return block;
    }

    private PhraseLayout? AddParagraphInlines(
        SelectableTextBlock block, Border container, ParagraphInfo info, int globalIndex)
    {
        var text = info.Text;
        if (string.IsNullOrEmpty(text))
            return null;

        var layout = new PhraseLayout();
        layout.Phrases.AddRange(SpeechGuideHelper.SplitPhrases(text));
        foreach (var _ in layout.Phrases)
            layout.Inlines.Add(new List<Inline>());

        var ranges = new List<ParagraphLinkRange>();

        Inline CreateInline(int start, int end, TextLink? link)
        {
            var value = text[start..end];
            if (link == null)
                return new Run(value);

            if (link.IsNote && !string.IsNullOrWhiteSpace(link.NoteText))
            {
                return CreateLinkSpan(value);
            }

            if (!link.IsExternal && link.TargetGlobalIndex >= 0)
                return CreateLinkSpan(value);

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
                block.Inlines!.Add(inline);
                if (phraseIndex >= 0 && phraseIndex < layout.Inlines.Count)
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

            if ((link.IsNote && !string.IsNullOrWhiteSpace(link.NoteText)) ||
                (!link.IsExternal && link.TargetGlobalIndex >= 0))
            {
                ranges.Add(new ParagraphLinkRange(
                    link.Start, linkEnd, link, globalIndex));
            }

            textCursor = linkEnd;
        }

        if (textCursor < text.Length)
            AddRange(textCursor, text.Length, null);

        if (ranges.Count > 0)
        {
            _paragraphLinks[container] = ranges;
            ParagraphLinkRange? hovered = null;
            void UpdatePreview(ParagraphLinkRange? next)
            {
                if (ReferenceEquals(hovered, next))
                    return;
                hovered = next;
                ToolTip.SetIsOpen(block, false);
                var note = next?.Link.NoteText;
                ToolTip.SetTip(block, next == null ? null :
                    next.Link.IsNote && !string.IsNullOrWhiteSpace(note)
                        ? _lang.T("note_tooltip", Shorten(note, 420))
                        : _lang.T("link_go_to_target"));
                block.Cursor = next == null ? null : _handCursor;
            }
            block.PointerMoved += (_, e) =>
                UpdatePreview(FindLink(block, ranges, e.GetPosition(block)));
            block.PointerExited += (_, _) => UpdatePreview(null);
        }

        return layout;
    }

    private static Span CreateLinkSpan(string value)
    {
        var span = new Span
        {
            TextDecorations = TextDecorations.Underline
        };
        span.Bind(TextElement.ForegroundProperty, new DynamicResourceExtension("FocusBrush"));
        span.Inlines.Add(new Run(value));
        return span;
    }

    private readonly Cursor _handCursor = new(StandardCursorType.Hand);

    private static ParagraphLinkRange? FindLink(
        SelectableTextBlock block, List<ParagraphLinkRange> ranges, Point point)
    {
        var layout = block.TextLayout;
        if (layout == null || layout.TextLines.Count == 0)
            return null;

        // Use the character under the pointer, not the nearest caret boundary.
        // Avalonia's TextHitTestResult.IsInside compares the layout-wide Y with a
        // single line height, so it reports false for every line after the first.
        // Validate the point against the hit line and character cell instead.
        var hit = layout.HitTestPoint(point);
        var index = hit.CharacterHit.FirstCharacterIndex;

        var lineTop = 0d;
        var lineHeight = 0d;
        for (var i = 0; i < layout.TextLines.Count; i++)
        {
            var line = layout.TextLines[i];
            if (point.Y < lineTop + line.Height || i == layout.TextLines.Count - 1)
            {
                lineHeight = line.Height;
                break;
            }
            lineTop += line.Height;
        }

        if (point.Y < lineTop - 1 || point.Y > lineTop + lineHeight + 1)
            return null;

        var insideCell = false;
        foreach (var rect in layout.HitTestTextRange(index, 1))
        {
            if (rect.Width <= 0)
                continue;
            if (point.X >= rect.Left - 1.5 && point.X <= rect.Right + 1.5)
            {
                insideCell = true;
                break;
            }
        }

        if (!insideCell)
            return null;

        foreach (var range in ranges)
            if (index >= range.Start && index < range.End)
                return range;
        return null;
    }

    private void AttachParagraphPointerHandlers(
        Border container, SelectableTextBlock block, ParagraphInfo info, int globalIndex)
    {
        Point pressPoint = default;
        var pressed = false;

        block.AddHandler(InputElement.PointerPressedEvent,
            (_, e) =>
            {
                if (!e.GetCurrentPoint(block).Properties.IsLeftButtonPressed)
                    return;

                pressPoint = e.GetPosition(block);
                pressed = true;
            }, RoutingStrategies.Tunnel, handledEventsToo: true);

        block.AddHandler(InputElement.PointerReleasedEvent,
            (_, e) =>
            {
                if (!pressed)
                    return;

                pressed = false;
                if (e.InitialPressMouseButton != MouseButton.Left)
                    return;

                var releasePoint = e.GetPosition(block);
                if (Math.Abs(releasePoint.X - pressPoint.X) +
                    Math.Abs(releasePoint.Y - pressPoint.Y) > 4)
                {
                    return;
                }

                if (!string.IsNullOrEmpty(block.SelectedText))
                    return;

                HandleParagraphClick(container, block, info, globalIndex, releasePoint, e);
            }, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    private void HandleParagraphClick(
        Border container,
        SelectableTextBlock block,
        ParagraphInfo info,
        int globalIndex,
        Point point,
        PointerReleasedEventArgs e)
    {
        if (!_epub.HasContent() || _closing)
            return;

        if (_paragraphLinks.TryGetValue(container, out var ranges))
        {
            if (FindLink(block, ranges, point) is { } range)
            {
                e.Handled = true;

                if (range.Link.IsNote && !string.IsNullOrWhiteSpace(range.Link.NoteText))
                {
                    var wasPlaying = _playback.IsPlaying;
                    if (range.GlobalIndex != _epub.GlobalIndex || !wasPlaying)
                    {
                        _noteReturnIndex = _epub.GlobalIndex;
                        _playback.MoveTo(range.GlobalIndex);
                    }

                    if (!wasPlaying)
                        _playback.Start();

                    ShowNotice(_lang.T("note_return_hint"));
                    return;
                }

                if (!range.Link.IsExternal && range.Link.TargetGlobalIndex >= 0)
                {
                    _playback.MoveTo(range.Link.TargetGlobalIndex);
                    return;
                }
            }
        }

        e.Handled = true;

        if (_tts.IsAwaitingNote)
            ResolveNotePrompt(false);

        var targetIndex = Math.Clamp(globalIndex, 0, Math.Max(0, _epub.GetTotalParagraphs() - 1));
        var wasSpeaking = _playback.IsPlaying;
        _playback.MoveTo(targetIndex);

        if (!wasSpeaking || _playback.IsPaused)
            _playback.Start();

        ShowNotice(_lang.T("read_from_here"));
    }

    private void AddEndNotes(Chapter chapter, bool rtl)
    {
        if (chapter.EndNotes.Count == 0)
            return;

        var separatorBlock = CreateReadableTextBlock();
        separatorBlock.Text = "\u25C6 \u25C6 \u25C6";
        separatorBlock.TextAlignment = TextAlignment.Center;
        separatorBlock.Bind(TextBlock.ForegroundProperty,
            new DynamicResourceExtension("MutedForegroundBrush"));
        var separator = new Border
        {
            Child = separatorBlock,
            Margin = new Thickness(0, _typography.ParagraphSpacing * 2, 0,
                _typography.ParagraphSpacing)
        };
        ApplyParagraphDirection(separator, rtl);
        ReadingStack.Children.Add(separator);

        var headingBlock = CreateReadableTextBlock();
        headingBlock.Text = _lang.T("settings_notes");
        headingBlock.FontWeight = FontWeight.Bold;
        headingBlock.FontSize = Math.Max(12, _typography.FontSize * 0.95);
        var heading = new Border
        {
            Child = headingBlock,
            Margin = new Thickness(0, 0, 0, _typography.ParagraphSpacing)
        };
        ApplyParagraphDirection(heading, rtl);
        _endNoteBlocks.Add((heading, headingBlock, true));
        ReadingStack.Children.Add(heading);

        foreach (var note in chapter.EndNotes)
        {
            if (string.IsNullOrWhiteSpace(note))
                continue;

            var noteBlock = CreateReadableTextBlock();
            noteBlock.Text = note;
            noteBlock.FontStyle = FontStyle.Italic;
            noteBlock.FontSize = Math.Max(11, _typography.FontSize * 0.88);
            noteBlock.Bind(TextBlock.ForegroundProperty,
                new DynamicResourceExtension("MutedForegroundBrush"));
            var paragraph = new Border
            {
                Child = noteBlock,
                Margin = new Thickness(0, 0, 0, _typography.ParagraphSpacing)
            };
            ApplyParagraphDirection(paragraph, rtl);
            _endNoteBlocks.Add((paragraph, noteBlock, false));
            ReadingStack.Children.Add(paragraph);
        }
    }

    private static string Shorten(string? text, int limit)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        var clean = text.Trim();
        return clean.Length <= limit ? clean : clean[..limit].TrimEnd() + "\u2026";
    }

    // ============================================================
    // DIREÇÃO DA LEITURA
    // ============================================================

    private void ApplyReadingDirection()
    {
        var rtl = ReadingIsRightToLeft;
        var direction = rtl
            ? FlowDirection.RightToLeft
            : FlowDirection.LeftToRight;

        ReadingStack.FlowDirection = direction;
        foreach (var paragraph in _renderedParagraphs)
            ApplyParagraphDirection(paragraph, rtl);
        foreach (var (container, _, _) in _endNoteBlocks)
            ApplyParagraphDirection(container, rtl);

        ChapterList.FlowDirection = direction;
        StatusText.FlowDirection = direction;
        if (_epub.HasContent())
            BookTitle.FlowDirection = direction;
        else
            BookTitle.ClearValue(FlowDirectionProperty);

        UpdateNavigationToolTips(rtl);
    }

    private void ApplyParagraphDirection(Border paragraph, bool rtl)
    {
        var alignment = TypographyHelper.IsJustified(_typography)
            ? TextAlignment.Justify
            : rtl ? TextAlignment.Right : TextAlignment.Left;

        if (paragraph.Child is SelectableTextBlock block)
            block.TextAlignment = alignment;

        paragraph.FlowDirection = rtl
            ? FlowDirection.RightToLeft
            : FlowDirection.LeftToRight;

        paragraph.BorderThickness = rtl
            ? new Thickness(0, 0, 4, 0)
            : new Thickness(4, 0, 0, 0);
        paragraph.Padding = rtl
            ? new Thickness(0, 1, 6, 1)
            : new Thickness(6, 1, 0, 1);
    }

    private void UpdateNavigationToolTips(bool rtl)
    {
        var previousArrow = rtl ? "\u2192" : "\u2190";
        var nextArrow = rtl ? "\u2190" : "\u2192";

        ToolTip.SetTip(PrevButton,
            _lang.T("toolbar_previous") + " (PageUp / " + previousArrow + ")");
        ToolTip.SetTip(NextButton,
            _lang.T("toolbar_next") + " (PageDown / " + nextArrow + ")");
    }

    // ============================================================
    // DESTAQUE DO PARÁGRAFO ATUAL
    // ============================================================

    private static readonly SolidColorBrush HighlightDark =
        new(Color.FromRgb(58, 58, 24));
    private static readonly SolidColorBrush HighlightLight =
        new(Color.FromRgb(255, 248, 214));
    private static readonly SolidColorBrush AccentDark =
        new(Color.FromRgb(150, 132, 42));
    private static readonly SolidColorBrush AccentLight =
        new(Color.FromRgb(176, 146, 0));
    private static readonly SolidColorBrush PhraseDark =
        new(Color.FromRgb(92, 81, 21));
    private static readonly SolidColorBrush PhraseLight =
        new(Color.FromRgb(255, 224, 138));

    private static IBrush PhraseBrush =>
        ThemeService.IsDarkMode ? PhraseDark : PhraseLight;

    private static void SetHighlight(Border paragraph, bool highlighted)
    {
        var dark = ThemeService.IsDarkMode;
        paragraph.Background = highlighted
            ? (dark ? HighlightDark : HighlightLight)
            : Brushes.Transparent;
        paragraph.BorderBrush = highlighted
            ? (dark ? AccentDark : AccentLight)
            : Brushes.Transparent;
    }

    private void UpdateHighlight(int index)
    {
        if (_highlightedIndex >= 0 && _highlightedIndex < _renderedParagraphs.Count)
            SetHighlight(_renderedParagraphs[_highlightedIndex], false);

        if (index >= 0 && index < _renderedParagraphs.Count)
            SetHighlight(_renderedParagraphs[index], true);

        if (_highlightedPhraseParagraph != null &&
            (index < 0 || index >= _renderedParagraphs.Count ||
             !ReferenceEquals(_renderedParagraphs[index], _highlightedPhraseParagraph)))
        {
            ClearPhraseHighlight();
        }

        _highlightedIndex = index;

        if (index >= 0 && index < _renderedParagraphs.Count)
        {
            var target = _renderedParagraphs[index];
            Dispatcher.UIThread.Post(new Action(() =>
            {
                if (_renderedParagraphs.Contains(target))
                    ScrollParagraphIntoView(target, force: false);
            }), DispatcherPriority.Loaded);
        }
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

    private void ScrollParagraphIntoView(Border paragraph, bool force)
    {
        if (ReadingScroll.Viewport.Height <= 0 || paragraph.Bounds.Height <= 0)
        {
            try { paragraph.BringIntoView(); } catch { }
            return;
        }

        var viewport = ReadingScroll.Viewport.Height;
        var offset = ReadingScroll.Offset.Y;
        var top = paragraph.Bounds.Y + ReadingStack.Margin.Top - offset;
        var bottom = top + paragraph.Bounds.Height;

        var comfortableTop = viewport * 0.2;
        var comfortableBottom = viewport * 0.8;
        if (!force && top >= comfortableTop && bottom <= comfortableBottom)
            return;

        var maxOffset = Math.Max(0, ReadingScroll.Extent.Height - viewport);
        var desired = offset + top - (viewport - paragraph.Bounds.Height) / 2;
        ReadingScroll.Offset = new Vector(
            ReadingScroll.Offset.X,
            Math.Clamp(desired, 0, maxOffset));
    }

    // ============================================================
    // ÍNDICE DE CAPÍTULOS
    // ============================================================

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

        ChapterPanel.IsVisible = visible;
        TocSplitter.IsVisible = visible;
        TocColumn.MinWidth = visible ? ChapterPanel.MinWidth : 0;
        TocColumn.MaxWidth = visible ? ChapterPanel.MaxWidth : double.PositiveInfinity;
        TocColumn.Width = visible ? new GridLength(_tocWidth) : new GridLength(0);
        TocButton.Content = visible ? "\u2715" : "\u2630";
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
            if (index >= 0 && index < ChapterList.ItemCount)
                ChapterList.ScrollIntoView(index);
        }
        finally
        {
            _suppressChapterSelection = false;
        }
    }

    private void SyncTocSelection()
    {
        if (!_tocOpen || !ChapterPanel.IsVisible)
            return;

        if (!_epub.HasContent() || ChapterList.ItemCount != _epub.Chapters.Count)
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
            ChapterList.ScrollIntoView(index);
        }
        finally
        {
            _suppressChapterSelection = false;
        }
    }

    private void ChapterList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressChapterSelection)
            return;

        if (ChapterList.SelectedIndex >= 0)
            MoveToChapter(ChapterList.SelectedIndex);
    }

    private void ChapterList_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_suppressChapterSelection)
            return;

        var point = e.GetCurrentPoint(ChapterList);
        if (!point.Properties.IsLeftButtonPressed)
            return;

        var source = e.Source as Visual;
        var item = source?.FindAncestorOfType<ListBoxItem>(includeSelf: true);
        if (item == null || !item.IsSelected)
            return;

        var index = ChapterList.IndexFromContainer(item);
        if (index >= 0)
        {
            MoveToChapter(index);
            e.Handled = true;
        }
    }
}
