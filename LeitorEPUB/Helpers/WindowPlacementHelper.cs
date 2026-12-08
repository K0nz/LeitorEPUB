using System;
using System.Windows;

namespace LeitorEPUB.Helpers;

/// <summary>
/// Mantém a janela dentro da área visível mesmo quando a posição salva veio
/// de um monitor que não existe mais ou de uma resolução diferente.
/// </summary>
public static class WindowPlacementHelper
{
    public static Rect Normalize(Rect bounds, Rect screen, double minWidth, double minHeight)
    {
        if (screen.Width <= 0 || screen.Height <= 0)
            return bounds;

        var width = Math.Min(Math.Max(Finite(bounds.Width, minWidth), minWidth), screen.Width);
        var height = Math.Min(Math.Max(Finite(bounds.Height, minHeight), minHeight), screen.Height);
        var left = Math.Min(Math.Max(Finite(bounds.Left, screen.Left), screen.Left), screen.Right - width);
        var top = Math.Min(Math.Max(Finite(bounds.Top, screen.Top), screen.Top), screen.Bottom - height);

        return new Rect(left, top, width, height);
    }

    private static double Finite(double value, double fallback) =>
        double.IsNaN(value) || double.IsInfinity(value) ? fallback : value;
}
