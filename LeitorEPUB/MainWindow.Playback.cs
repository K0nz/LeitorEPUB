using System;
using System.Windows;
using LeitorEPUB.Helpers;

namespace LeitorEPUB;

public partial class MainWindow
{
    // ============================================================
    // VELOCIDADE
    // ============================================================

    private void InitSpeed()
    {
        double savedSpeed = 1.0;
        if (_settings.Preferences.TryGetValue("speed", out var speedObj) && speedObj != null)
        {
            try { savedSpeed = Convert.ToDouble(speedObj); }
            catch { savedSpeed = 1.0; }
        }

        _currentSpeed = ClosestSpeed(savedSpeed);
        _tts.SetSpeed(_currentSpeed);
        UpdateSpeedDisplay();
    }

    private static double ClosestSpeed(double value)
    {
        var nearest = Speeds[0];
        foreach (var speed in Speeds)
        {
            if (Math.Abs(speed - value) < Math.Abs(nearest - value))
                nearest = speed;
        }

        return nearest;
    }

    private void UpdateSpeedDisplay()
    {
        SpeedValue.Text = _currentSpeed.ToString("0.00x");
    }

    private void SpeedMinus_Click(object sender, RoutedEventArgs e)
    {
        var idx = Array.IndexOf(Speeds, _currentSpeed);
        if (idx > 0)
        {
            _currentSpeed = Speeds[idx - 1];
            ApplySpeedChange();
        }
    }

    private void SpeedPlus_Click(object sender, RoutedEventArgs e)
    {
        var idx = Array.IndexOf(Speeds, _currentSpeed);
        if (idx >= 0 && idx < Speeds.Length - 1)
        {
            _currentSpeed = Speeds[idx + 1];
            ApplySpeedChange();
        }
    }

    private void ApplySpeedChange()
    {
        // A nova velocidade é aplicada no próximo parágrafo pelo serviço;
        // não é mais necessário parar e reiniciar a leitura a cada clique.
        _tts.SetSpeed(_currentSpeed);
        _settings.Preferences["speed"] = _currentSpeed;
        UpdateSpeedDisplay();

        // Vários cliques seguidos geram uma única gravação em disco.
        _speedSaveTimer.Stop();
        _speedSaveTimer.Start();
    }

    /// <summary>
    /// Grava a velocidade pendente, se houver, antes de fechar ou trocar de
    /// livro. Fora desses casos o debounce espera o usuário parar de clicar.
    /// </summary>
    private void FlushPendingSpeedSave()
    {
        if (!_speedSaveTimer.IsEnabled)
            return;

        _speedSaveTimer.Stop();
        if (!_settings.SavePreferences())
            AppLog.Write("Não foi possível salvar a velocidade de leitura.");
    }

    // ============================================================
    // CONTROLES DE LEITURA
    // ============================================================

    private void PlayButton_Click(object sender, RoutedEventArgs e)
    {
        if (_tts.IsAwaitingNote)
        {
            ResolveNotePrompt(false);
            return;
        }

        if (!_epub.HasContent())
            return;

        if (!_tts.IsAvailable)
        {
            ShowTtsError();
            return;
        }

        _ttsErrorShown = false;
        _playback.Toggle();
    }

    private void PrevButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_epub.HasContent() || _epub.GlobalIndex <= 0)
            return;

        _playback.MoveTo(_epub.GlobalIndex - 1);
    }

    private void NextButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_epub.HasContent() || _epub.GlobalIndex >= _epub.GetTotalParagraphs() - 1)
            return;

        _playback.MoveTo(_epub.GlobalIndex + 1);
    }

    private void ShowTtsError()
    {
        if (!string.IsNullOrWhiteSpace(_tts.InitializationError))
            AppLog.Write("TTS: " + _tts.InitializationError);

        MessageBox.Show(_lang.T("tts_unavailable"), _lang.T("error"),
            MessageBoxButton.OK, MessageBoxImage.Error);
    }

}
