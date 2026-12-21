using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using LeitorEPUB.Helpers;
using LeitorEPUB.Models;
using LeitorEPUB.Views;

namespace LeitorEPUB;

public partial class MainWindow
{
    private TypographySettings _typography = new();

    private void LoadTypography()
    {
        _typography = TypographyHelper.Read(_settings.Preferences);
    }

    private async Task ShowTypographyDialogAsync()
    {
        var dialog = new TypographyDialog(_typography, _lang);

        var accepted = await dialog.ShowDialog<bool>(this);
        if (!accepted)
            return;

        _typography = TypographyHelper.Normalize(dialog.Settings);
        TypographyHelper.Write(_typography, _settings.Preferences);

        if (!_settings.SavePreferences())
            AppLog.Write("Não foi possível salvar as preferências de tipografia.");

        ApplyTypography();
    }

    /// <summary>
    /// Aplica a tipografia sem reconstruir o capítulo. O texto já renderizado
    /// é atualizado no lugar, então a leitura em voz e a posição atual não são
    /// interrompidas.
    /// </summary>
    private void ApplyTypography()
    {
        _typography = TypographyHelper.Normalize(_typography);

        var family = new FontFamily(_typography.FontFamily);
        var lineHeight = TypographyHelper.GetLineHeight(_typography);
        var spacing = _typography.ParagraphSpacing;
        var rtl = ReadingIsRightToLeft;

        if (ReadingFrame != null)
            ReadingFrame.MaxWidth = _typography.MaxWidth + 48;

        foreach (var paragraph in _renderedParagraphs)
        {
            paragraph.Margin = new Thickness(0, 0, 0, spacing);
            if (_paragraphTextBlocks.TryGetValue(paragraph, out var block))
            {
                block.FontFamily = family;
                block.FontSize = _typography.FontSize;
                block.LineHeight = lineHeight;
            }

            ApplyParagraphDirection(paragraph, rtl);
        }

        foreach (var (container, block, heading) in _endNoteBlocks)
        {
            block.FontFamily = family;
            block.FontSize = heading
                ? Math.Max(12, _typography.FontSize * 0.95)
                : Math.Max(11, _typography.FontSize * 0.88);
            block.LineHeight = lineHeight;
            container.Margin = new Thickness(0, 0, 0, spacing);
            ApplyParagraphDirection(container, rtl);
        }
    }
}
