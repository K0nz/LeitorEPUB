using System;
using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.Threading;
using LeitorEPUB.Helpers;
using LeitorEPUB.Models;
using LeitorEPUB.Services;

namespace LeitorEPUB;

/// <summary>
/// Acompanhamento visual da leitura em voz: destaca a frase falada, mantém o
/// trecho na tela e oferece pausas e temporizador. Nada aqui muda o texto que
/// a voz lê.
/// </summary>
public partial class MainWindow
{
    private bool _followReading = true;
    private int _paragraphPauseMs;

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

        _sleepTimer.Tick += (_, _) => SleepTimerTick();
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
        if (_sleepItems.TryGetValue("0", out var off))
        {
            off.Header = _lang.T("sleep_off");
            off.IsChecked = _sleepMinutes == 0;
        }

        foreach (var minutes in new[] { 5, 10, 15, 30, 45, 60 })
        {
            if (_sleepItems.TryGetValue(minutes.ToString(), out var item))
            {
                item.Header = FormatSleepMinutes(minutes);
                item.IsChecked = _sleepMinutes == minutes;
            }
        }

        UpdateSleepTimerText();
    }

    // ============================================================
    // CONFIGURAÇÕES > LEITURA EM VOZ
    // ============================================================

    private void ToggleFollowReading()
    {
        _followReading = !_followReading;
        _settings.Preferences["follow_reading"] = _followReading;
        if (!_settings.SavePreferences())
            AppLog.Write("Não foi possível salvar a opção de acompanhar o texto.");

        if (!_followReading)
            ClearPhraseHighlight();

        RefreshGuidedReadingMenu();
    }

    private void SetParagraphPause(int milliseconds)
    {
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
            SleepTimerText.IsVisible = false;
            return;
        }

        var minutes = Math.Max(1, (int)Math.Ceiling(_sleepRemaining.TotalMinutes));
        SleepTimerText.Text = string.Format(
            _lang.T("sleep_remaining"), FormatSleepMinutes(minutes));
        SleepTimerText.IsVisible = true;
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
        var inlines = layout.Inlines[phraseIndex];
        foreach (var inline in inlines)
            SetInlineBackground(inline, brush);

        _highlightedPhraseParagraph = paragraph;
        _highlightedPhrase = phraseIndex;
        _highlightedPhraseInlines = inlines;

        ScrollParagraphIntoView(paragraph, force: false);
    }

    private void ClearPhraseHighlight()
    {
        foreach (var inline in _highlightedPhraseInlines)
            SetInlineBackground(inline, Brushes.Transparent);

        _highlightedPhraseInlines = new List<Inline>();
        _highlightedPhraseParagraph = null;
        _highlightedPhrase = -1;
    }

    private static void SetInlineBackground(Inline inline, IBrush brush)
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
}
