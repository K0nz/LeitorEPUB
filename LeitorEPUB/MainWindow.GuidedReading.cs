using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LeitorEPUB.Helpers;
using LeitorEPUB.Models;
using LeitorEPUB.Services;

namespace LeitorEPUB;

/// <summary>
/// Acompanhamento visual da leitura em voz: destaca a frase falada, mantém o
/// trecho na tela, permite começar pelo parágrafo clicado e oferece uma pausa
/// programada. Nada aqui muda o texto que a voz lê.
/// </summary>
public partial class MainWindow
{
    private bool _followReading = true;
    private int _paragraphPauseMs;

    private readonly Dictionary<Paragraph, PhraseLayout> _phraseLayouts = new();
    private Paragraph? _highlightedPhraseParagraph;
    private int _highlightedPhrase = -1;
    private List<Inline> _highlightedPhraseInlines = new();

    private readonly DispatcherTimer _sleepTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private TimeSpan _sleepRemaining;
    private int _sleepMinutes;

    private sealed class PhraseLayout
    {
        public List<SpeechPhrase> Phrases { get; } = new();
        public List<List<Inline>> Inlines { get; } = new();
    }

    private void InitializeGuidedReading()
    {
        _followReading = ReadPreferenceBool("follow_reading", true);

        var savedPause = _settings.Preferences.TryGetValue(
            "paragraph_pause_ms", out var stored) ? stored : null;
        _paragraphPauseMs = PreferenceHelper.NormalizeParagraphPause(savedPause);
        _tts.ParagraphPauseMs = _paragraphPauseMs;

        _sleepTimer.Tick += (s, e) => SleepTimerTick();
    }

    private void RefreshGuidedReadingMenu()
    {
        MenuListening.Header = _lang.T("settings_listening");
        FollowReading.Header = _lang.T("settings_follow_reading");
        FollowReading.IsChecked = _followReading;

        MenuParagraphPause.Header = _lang.T("settings_paragraph_pause");
        PauseNone.Header = _lang.T("pause_none");
        PauseShort.Header = _lang.T("pause_short");
        PauseMedium.Header = _lang.T("pause_medium");
        PauseLong.Header = _lang.T("pause_long");

        PauseNone.IsChecked = _paragraphPauseMs == 0;
        PauseShort.IsChecked = _paragraphPauseMs == 400;
        PauseMedium.IsChecked = _paragraphPauseMs == 800;
        PauseLong.IsChecked = _paragraphPauseMs == 1500;

        MenuSleepTimer.Header = _lang.T("menu_sleep_timer");
        SleepOff.Header = _lang.T("sleep_off");
        Sleep5.Header = FormatSleepMinutes(5);
        Sleep10.Header = FormatSleepMinutes(10);
        Sleep15.Header = FormatSleepMinutes(15);
        Sleep30.Header = FormatSleepMinutes(30);
        Sleep45.Header = FormatSleepMinutes(45);
        Sleep60.Header = FormatSleepMinutes(60);

        SleepOff.IsChecked = _sleepMinutes == 0;
        Sleep5.IsChecked = _sleepMinutes == 5;
        Sleep10.IsChecked = _sleepMinutes == 10;
        Sleep15.IsChecked = _sleepMinutes == 15;
        Sleep30.IsChecked = _sleepMinutes == 30;
        Sleep45.IsChecked = _sleepMinutes == 45;
        Sleep60.IsChecked = _sleepMinutes == 60;

        UpdateSleepTimerText();
    }

    // ============================================================
    // CONFIGURAÇÕES > LEITURA EM VOZ
    // ============================================================

    private void FollowReading_Click(object sender, RoutedEventArgs e)
    {
        _followReading = FollowReading.IsChecked;
        _settings.Preferences["follow_reading"] = _followReading;
        if (!_settings.SavePreferences())
            AppLog.Write("Não foi possível salvar a opção de acompanhar o texto.");

        if (!_followReading)
            ClearPhraseHighlight();

        RefreshGuidedReadingMenu();
    }

    private void ParagraphPause_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem item ||
            !int.TryParse(item.Tag?.ToString(), out var milliseconds))
        {
            return;
        }

        _paragraphPauseMs = PreferenceHelper.NormalizeParagraphPause(milliseconds);
        _tts.ParagraphPauseMs = _paragraphPauseMs;
        _settings.Preferences["paragraph_pause_ms"] = _paragraphPauseMs;
        if (!_settings.SavePreferences())
            AppLog.Write("Não foi possível salvar a pausa entre parágrafos.");

        RefreshGuidedReadingMenu();
    }

    // ============================================================
    // PARAR DEPOIS DE ALGUNS MINUTOS
    // ============================================================

    private void SleepTimer_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem item ||
            !int.TryParse(item.Tag?.ToString(), out var minutes))
        {
            return;
        }

        SetSleepTimer(minutes);
    }

    private void SetSleepTimer(int minutes)
    {
        _sleepMinutes = Math.Clamp(minutes, 0, 180);
        _sleepRemaining = TimeSpan.FromMinutes(_sleepMinutes);

        if (_sleepMinutes == 0)
        {
            _sleepTimer.Stop();
        }
        else
        {
            _sleepTimer.Start();
            ShowNotice(string.Format(
                _lang.T("sleep_armed"), FormatSleepMinutes(_sleepMinutes)));
        }

        RefreshGuidedReadingMenu();
    }

    private void SleepTimerTick()
    {
        if (_sleepMinutes == 0)
        {
            _sleepTimer.Stop();
            return;
        }

        // A contagem só anda enquanto há voz: uma pausa do ouvinte (ou uma
        // nota esperando resposta) não consome o tempo pedido.
        if (!_playback.IsSpeaking || _tts.IsAwaitingNote)
            return;

        _sleepRemaining -= _sleepTimer.Interval;
        if (_sleepRemaining > TimeSpan.Zero)
        {
            UpdateSleepTimerText();
            return;
        }

        _sleepRemaining = TimeSpan.Zero;
        _sleepTimer.Stop();
        _sleepMinutes = 0;

        if (_playback.IsSpeaking)
            _playback.Toggle();

        ShowNotice(_lang.T("sleep_paused"));
        RefreshGuidedReadingMenu();
    }

    private void StopSleepTimer()
    {
        _sleepTimer.Stop();
        _sleepMinutes = 0;
        _sleepRemaining = TimeSpan.Zero;
        RefreshGuidedReadingMenu();
    }

    private void UpdateSleepTimerText()
    {
        if (_sleepMinutes == 0 || _sleepRemaining <= TimeSpan.Zero)
        {
            SleepTimerText.Text = string.Empty;
            SleepTimerText.Visibility = Visibility.Collapsed;
            return;
        }

        var minutes = Math.Max(1, (int)Math.Ceiling(_sleepRemaining.TotalMinutes));
        SleepTimerText.Text = string.Format(
            _lang.T("sleep_remaining"), FormatSleepMinutes(minutes));
        SleepTimerText.Visibility = Visibility.Visible;
    }

    private string FormatSleepMinutes(int minutes)
    {
        try
        {
            return string.Format(_lang.T("sleep_minutes"), minutes);
        }
        catch
        {
            return minutes + " min";
        }
    }

    // ============================================================
    // CLIQUE NO TEXTO: LER DAQUI
    // ============================================================

    private void TextArea_PreviewMouseLeftButtonUp(
        object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left ||
            !_epub.HasContent() ||
            _renderedChapter == null)
        {
            return;
        }

        // Arrastar para selecionar texto não deve começar a leitura.
        if (!TextArea.Selection.IsEmpty)
            return;

        // A barra de rolagem e os botões dela não são texto.
        if (IsInsideScrollBar(e.OriginalSource as DependencyObject))
            return;

        var position = TextArea.GetPositionFromPoint(
            e.GetPosition(TextArea), snapToText: false);
        if (position == null)
            return;

        // O clique em um link de nota ou de trecho continua sendo do link.
        // A checagem usa a posição no documento porque, em um RichTextBox,
        // o elemento visual do clique é o texto inteiro, não o link.
        if (IsInsideHyperlink(position))
            return;

        var paragraph = position.Paragraph;
        if (paragraph == null)
            return;

        var index = _renderedParagraphs.IndexOf(paragraph);
        if (index < 0)
            return;

        // Uma nota esperando comando não deve deixar o aviso preso na tela.
        if (_tts.IsAwaitingNote)
            ResolveNotePrompt(false);

        var globalIndex = _renderedChapter.GlobalStart + index;
        var wasPlaying = _playback.IsPlaying;
        _playback.MoveTo(globalIndex);

        // Clicar no texto é um pedido explícito para ouvir dali, mesmo que a
        // leitura estivesse pausada.
        if (!wasPlaying || _playback.IsPaused)
            _playback.Start();

        ShowNotice(_lang.T("read_from_here"));
    }

    /// <summary>
    /// Diz se a posição clicada está dentro do conteúdo de um Hyperlink.
    /// Percorre os elementos do parágrafo porque o RichTextBox entrega o
    /// clique como texto, sem informar qual Run ou link foi atingido.
    /// </summary>
    private static bool IsInsideHyperlink(TextPointer position)
    {
        var paragraph = position.Paragraph;
        if (paragraph == null)
            return false;

        return ContainsHyperlink(paragraph.Inlines, position);
    }

    private static bool ContainsHyperlink(
        InlineCollection inlines, TextPointer position)
    {
        foreach (var inline in inlines)
        {
            if (inline is Hyperlink link)
            {
                if (position.CompareTo(link.ContentStart) >= 0 &&
                    position.CompareTo(link.ContentEnd) <= 0)
                {
                    return true;
                }
            }

            if (inline is Span span &&
                ContainsHyperlink(span.Inlines, position))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsInsideScrollBar(DependencyObject? source)
    {
        while (source != null)
        {
            if (source is System.Windows.Controls.Primitives.ScrollBar)
                return true;

            source = source is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(source)
                : LogicalTreeHelper.GetParent(source);
        }

        return false;
    }

    // ============================================================
    // DESTAQUE DA FRASE FALADA
    // ============================================================

    private void OnSpeechProgress(SpeechProgressEventArgs e)
    {
        if (!_followReading || e.IsNote || !_epub.HasContent())
            return;

        var chapter = _renderedChapter;
        if (chapter == null || !ReferenceEquals(chapter, _epub.GetCurrentChapter()))
            return;

        var index = e.ParagraphIndex - chapter.GlobalStart;
        if (index < 0 || index >= _renderedParagraphs.Count)
            return;

        var paragraph = _renderedParagraphs[index];
        if (!_phraseLayouts.TryGetValue(paragraph, out var layout) ||
            layout.Phrases.Count == 0)
        {
            return;
        }

        var phraseIndex = SpeechGuideHelper.FindPhraseIndex(
            layout.Phrases, e.TextPosition);
        if (phraseIndex < 0 || phraseIndex >= layout.Inlines.Count)
            return;

        if (ReferenceEquals(paragraph, _highlightedPhraseParagraph) &&
            phraseIndex == _highlightedPhrase)
        {
            return;
        }

        ClearPhraseHighlight();

        var brush = PhraseBrush;
        foreach (var inline in layout.Inlines[phraseIndex])
            SetInlineBackground(inline, brush);

        _highlightedPhraseParagraph = paragraph;
        _highlightedPhrase = phraseIndex;
        _highlightedPhraseInlines = layout.Inlines[phraseIndex];

        var first = _highlightedPhraseInlines.Count > 0
            ? _highlightedPhraseInlines[0]
            : null;
        if (first != null)
            ScrollPointerIntoView(first.ContentStart, force: false);
    }

    private void ClearPhraseHighlight()
    {
        foreach (var inline in _highlightedPhraseInlines)
            SetInlineBackground(inline, Brushes.Transparent);

        _highlightedPhraseInlines = new List<Inline>();
        _highlightedPhraseParagraph = null;
        _highlightedPhrase = -1;
    }

    private static void SetInlineBackground(Inline inline, Brush brush)
    {
        switch (inline)
        {
            case Run run:
                run.Background = brush;
                break;

            case Span span:
                span.Background = brush;
                foreach (var child in span.Inlines)
                    SetInlineBackground(child, brush);
                break;
        }
    }

    /// <summary>
    /// Mantém o trecho falado na faixa confortável da janela. Quando ele já
    /// está nela, não mexe na rolagem para evitar tremor a cada frase.
    /// </summary>
    private void ScrollPointerIntoView(TextPointer pointer, bool force)
    {
        var viewport = TextArea.ViewportHeight;
        if (viewport <= 0)
            return;

        var rect = pointer.GetCharacterRect(LogicalDirection.Forward);
        if (rect.IsEmpty ||
            double.IsNaN(rect.Top) ||
            double.IsInfinity(rect.Top))
        {
            // Fora da área visível o WPF pode não informar o retângulo. O
            // BringIntoView do parágrafo garante que o trecho apareça.
            try { pointer.Paragraph?.BringIntoView(); } catch { }
            return;
        }

        var comfortableTop = viewport * 0.2;
        var comfortableBottom = viewport * 0.8;
        if (!force && rect.Top >= comfortableTop && rect.Bottom <= comfortableBottom)
            return;

        var target = TextArea.VerticalOffset +
                     rect.Top -
                     (viewport - rect.Height) / 2;

        TextArea.ScrollToVerticalOffset(Math.Max(0, target));
    }
}
