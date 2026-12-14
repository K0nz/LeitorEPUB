using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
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

    private void Typography_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new TypographyDialog(_typography, _lang)
        {
            Owner = this
        };

        if (dialog.ShowDialog() != true)
            return;

        _typography = TypographyHelper.Normalize(dialog.Settings);
        TypographyHelper.Write(_typography, _settings.Preferences);

        if (!_settings.SavePreferences())
            AppLog.Write("Não foi possível salvar as preferências de tipografia.");

        ApplyTypography();
    }

    /// <summary>
    /// Aplica a tipografia sem reconstruir o capítulo. O documento e os
    /// parágrafos já renderizados são atualizados no lugar, então a leitura em
    /// voz e a posição atual não são interrompidas.
    /// </summary>
    private void ApplyTypography()
    {
        _typography = TypographyHelper.Normalize(_typography);

        TextArea.FontFamily = new FontFamily(_typography.FontFamily);
        TextArea.FontSize = _typography.FontSize;
        TextArea.MaxWidth = _typography.MaxWidth;

        if (_renderedDocument != null)
        {
            _renderedDocument.FontFamily = TextArea.FontFamily;
            _renderedDocument.FontSize = _typography.FontSize;
            _renderedDocument.LineHeight = TypographyHelper.GetLineHeight(_typography);
            _renderedDocument.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        }

        foreach (var paragraph in _renderedParagraphs)
        {
            paragraph.Margin = new Thickness(0, 0, 0, _typography.ParagraphSpacing);
            ApplyParagraphDirection(paragraph, ReadingIsRightToLeft);
        }
    }
}
