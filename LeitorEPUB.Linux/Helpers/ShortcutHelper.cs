using Avalonia.Input;

namespace LeitorEPUB.Helpers;

/// <summary>
/// Traduz teclas e tipo de foco em comandos da janela. Mesma regra da versão
/// Windows, usando os tipos de tecla do Avalonia.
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
        KeyModifiers modifiers,
        FocusKind focus,
        bool rightToLeft = false)
    {
        if (key == Key.F1)
            return ShortcutCommand.Help;

        if (focus == FocusKind.EditableText && modifiers != KeyModifiers.Control)
            return ShortcutCommand.None;

        if (modifiers == KeyModifiers.Control)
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

        if (focus is FocusKind.List or FocusKind.Menu)
            return ShortcutCommand.None;

        if (modifiers == KeyModifiers.Alt)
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

        if (modifiers == KeyModifiers.None)
        {
            return key switch
            {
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

        if (modifiers == KeyModifiers.Shift && key is Key.OemPlus or Key.Add)
            return ShortcutCommand.SpeedUp;

        return ShortcutCommand.None;
    }
}
