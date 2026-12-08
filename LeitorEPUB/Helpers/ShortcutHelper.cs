using System.Windows.Input;

namespace LeitorEPUB.Helpers;

/// <summary>
/// Traduz teclas e tipo de foco em comandos da janela. Manter a regra aqui
/// permite testar a navegação sem instanciar a interface. Quando o idioma
/// da voz é RTL, as setas horizontais acompanham o sentido da leitura:
/// ← avança e → volta.
/// </summary>
public static class ShortcutHelper
{
    public enum ShortcutCommand
    {
        None,
        OpenBook,
        CloseBook,
        Search,
        AddBookmark,
        ShowBookmarks,
        PlayPause,
        PreviousParagraph,
        NextParagraph,
        FirstParagraph,
        LastParagraph,
        PreviousChapter,
        NextChapter,
        ToggleToc,
        SpeedDown,
        SpeedUp,
        Help
    }

    public enum FocusKind
    {
        Normal,
        EditableText,
        List,
        Menu,
        Button
    }

    public static ShortcutCommand Resolve(
        Key key,
        ModifierKeys modifiers,
        FocusKind focus,
        bool rightToLeft = false)
    {
        // F1 abre a ajuda em qualquer lugar, inclusive em campos de texto.
        if (key == Key.F1)
            return ShortcutCommand.Help;

        // Em um campo editável, as teclas pertencem ao campo. Atalhos globais
        // com Ctrl continuam valendo para não quebrar o fluxo do aplicativo.
        if (focus == FocusKind.EditableText && modifiers != ModifierKeys.Control)
            return ShortcutCommand.None;

        if (modifiers == ModifierKeys.Control)
        {
            return key switch
            {
                Key.O => ShortcutCommand.OpenBook,
                Key.W => ShortcutCommand.CloseBook,
                Key.F => ShortcutCommand.Search,
                Key.D => ShortcutCommand.AddBookmark,
                Key.B => ShortcutCommand.ShowBookmarks,
                _ => ShortcutCommand.None
            };
        }

        // Listas e menus usam setas, Home/End, PageUp/PageDown e letras para
        // navegação/type-ahead; não devemos sequestrar essas teclas.
        if (focus is FocusKind.List or FocusKind.Menu)
            return ShortcutCommand.None;

        if (modifiers == ModifierKeys.Alt)
        {
            return key switch
            {
                Key.Left => rightToLeft
                    ? ShortcutCommand.NextChapter
                    : ShortcutCommand.PreviousChapter,
                Key.Right => rightToLeft
                    ? ShortcutCommand.PreviousChapter
                    : ShortcutCommand.NextChapter,
                _ => ShortcutCommand.None
            };
        }

        if (modifiers == ModifierKeys.None)
        {
            return key switch
            {
                // PageUp/PageDown mantêm o sentido absoluto do livro;
                // somente as setas horizontais seguem a direção da voz.
                Key.PageDown => ShortcutCommand.NextParagraph,
                Key.PageUp => ShortcutCommand.PreviousParagraph,
                Key.Right => rightToLeft
                    ? ShortcutCommand.PreviousParagraph
                    : ShortcutCommand.NextParagraph,
                Key.Left => rightToLeft
                    ? ShortcutCommand.NextParagraph
                    : ShortcutCommand.PreviousParagraph,
                Key.Home => ShortcutCommand.FirstParagraph,
                Key.End => ShortcutCommand.LastParagraph,
                Key.T => ShortcutCommand.ToggleToc,
                Key.Space => focus == FocusKind.Button
                    ? ShortcutCommand.None
                    : ShortcutCommand.PlayPause,
                Key.Add or Key.OemPlus => ShortcutCommand.SpeedUp,
                Key.Subtract or Key.OemMinus => ShortcutCommand.SpeedDown,
                _ => ShortcutCommand.None
            };
        }

        // O sinal de mais exige Shift na maioria dos teclados.
        if (modifiers == ModifierKeys.Shift && key is Key.OemPlus or Key.Add)
            return ShortcutCommand.SpeedUp;

        return ShortcutCommand.None;
    }
}
