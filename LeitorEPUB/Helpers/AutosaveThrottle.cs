using System;

namespace LeitorEPUB.Helpers;

/// <summary>
/// Decide quando o progresso deve ser gravado em disco. Evita escrever a cada
/// parágrafo, mas grava logo na troca de livro e a cada intervalo enquanto a
/// posição muda.
/// </summary>
public sealed class AutosaveThrottle
{
    private readonly TimeSpan _minimumInterval;
    private string _lastFile = string.Empty;
    private int _lastIndex = -1;
    private DateTime _lastSavedUtc = DateTime.MinValue;

    public AutosaveThrottle(TimeSpan minimumInterval)
    {
        if (minimumInterval < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(minimumInterval));

        _minimumInterval = minimumInterval;
    }

    public bool ShouldSave(string? filePath, int globalIndex, DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return false;

        if (!string.Equals(filePath, _lastFile, StringComparison.OrdinalIgnoreCase))
            return true;

        if (globalIndex == _lastIndex)
            return false;

        return utcNow - _lastSavedUtc >= _minimumInterval;
    }

    public void MarkSaved(string? filePath, int globalIndex, DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return;

        _lastFile = filePath;
        _lastIndex = globalIndex;
        _lastSavedUtc = utcNow;
    }

    public void Reset()
    {
        _lastFile = string.Empty;
        _lastIndex = -1;
        _lastSavedUtc = DateTime.MinValue;
    }
}
