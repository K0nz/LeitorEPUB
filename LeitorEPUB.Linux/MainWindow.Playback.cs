using System;
using System.Globalization;
using Avalonia.Threading;
using LeitorEPUB.Helpers;
using LeitorEPUB.Views;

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
        SpeedValue.Text = _currentSpeed.ToString("0.00", CultureInfo.InvariantCulture) + "x";
    }

    private void SpeedMinusStep()
    {
        var idx = Array.IndexOf(Speeds, _currentSpeed);
        if (idx > 0)
        {
            _currentSpeed = Speeds[idx - 1];
            ApplySpeedChange();
        }
    }

    private void SpeedPlusStep()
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
        _tts.SetSpeed(_currentSpeed);
        _settings.Preferences["speed"] = _currentSpeed;
        UpdateSpeedDisplay();

        _speedSaveTimer.Stop();
        _speedSaveTimer.Start();
    }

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

    private void TogglePlayPause()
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

    private void ShowTtsError()
    {
        if (!string.IsNullOrWhiteSpace(_tts.InitializationError))
            AppLog.Write("TTS: " + _tts.InitializationError);

        MessageDialog.ShowFireAndForget(
            this,
            _lang.T("tts_unavailable"),
            _lang.T("error"),
            error: true);
    }
}
