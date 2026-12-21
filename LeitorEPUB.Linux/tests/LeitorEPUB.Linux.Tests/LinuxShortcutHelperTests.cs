using Avalonia.Input;
using LeitorEPUB.Helpers;

namespace LeitorEPUB.Tests;

public class LinuxShortcutHelperTests
{
    private static ShortcutHelper.ShortcutCommand Resolve(
        Key key,
        KeyModifiers modifiers = KeyModifiers.None,
        ShortcutHelper.FocusKind focus = ShortcutHelper.FocusKind.Normal,
        bool rtl = false) =>
        ShortcutHelper.Resolve(key, modifiers, focus, rtl);

    [Theory]
    [InlineData(Key.O, ShortcutHelper.ShortcutCommand.OpenBook)]
    [InlineData(Key.W, ShortcutHelper.ShortcutCommand.CloseBook)]
    [InlineData(Key.F, ShortcutHelper.ShortcutCommand.Search)]
    [InlineData(Key.D, ShortcutHelper.ShortcutCommand.AddBookmark)]
    [InlineData(Key.B, ShortcutHelper.ShortcutCommand.ShowBookmarks)]
    public void ControlShortcutsWorkEvenInsideEditableFields(Key key, ShortcutHelper.ShortcutCommand expected)
    {
        Assert.Equal(expected, Resolve(key, KeyModifiers.Control, ShortcutHelper.FocusKind.EditableText));
        Assert.Equal(expected, Resolve(key, KeyModifiers.Control, ShortcutHelper.FocusKind.Normal));
    }

    [Fact]
    public void EditableFieldKeepsTypingKeysAndOnlyAcceptsHelp()
    {
        Assert.Equal(ShortcutHelper.ShortcutCommand.None, Resolve(Key.Left, focus: ShortcutHelper.FocusKind.EditableText));
        Assert.Equal(ShortcutHelper.ShortcutCommand.None, Resolve(Key.Space, focus: ShortcutHelper.FocusKind.EditableText));
        Assert.Equal(ShortcutHelper.ShortcutCommand.None, Resolve(Key.T, focus: ShortcutHelper.FocusKind.EditableText));
        Assert.Equal(ShortcutHelper.ShortcutCommand.Help, Resolve(Key.F1, focus: ShortcutHelper.FocusKind.EditableText));
    }

    [Fact]
    public void ListsAndMenusDoNotStealNavigationKeys()
    {
        foreach (var focus in new[] { ShortcutHelper.FocusKind.List, ShortcutHelper.FocusKind.Menu })
        {
            Assert.Equal(ShortcutHelper.ShortcutCommand.None, Resolve(Key.Right, focus: focus));
            Assert.Equal(ShortcutHelper.ShortcutCommand.None, Resolve(Key.Space, focus: focus));
        }
    }

    [Fact]
    public void SpaceOnButtonIsLeftForTheButtonItself()
    {
        Assert.Equal(ShortcutHelper.ShortcutCommand.None, Resolve(Key.Space, focus: ShortcutHelper.FocusKind.Button));
        Assert.Equal(ShortcutHelper.ShortcutCommand.PlayPause, Resolve(Key.Space, focus: ShortcutHelper.FocusKind.Normal));
    }

    [Theory]
    [InlineData(Key.PageDown, false, ShortcutHelper.ShortcutCommand.NextParagraph)]
    [InlineData(Key.PageUp, false, ShortcutHelper.ShortcutCommand.PreviousParagraph)]
    [InlineData(Key.Right, false, ShortcutHelper.ShortcutCommand.NextParagraph)]
    [InlineData(Key.Left, false, ShortcutHelper.ShortcutCommand.PreviousParagraph)]
    [InlineData(Key.Right, true, ShortcutHelper.ShortcutCommand.PreviousParagraph)]
    [InlineData(Key.Left, true, ShortcutHelper.ShortcutCommand.NextParagraph)]
    [InlineData(Key.Home, false, ShortcutHelper.ShortcutCommand.FirstParagraph)]
    [InlineData(Key.End, true, ShortcutHelper.ShortcutCommand.LastParagraph)]
    [InlineData(Key.T, false, ShortcutHelper.ShortcutCommand.ToggleToc)]
    public void NavigationKeysFollowReadingDirection(
        Key key, bool rtl, ShortcutHelper.ShortcutCommand expected)
    {
        Assert.Equal(expected, Resolve(key, rtl: rtl));
    }

    [Theory]
    [InlineData(Key.Left, false, ShortcutHelper.ShortcutCommand.PreviousChapter)]
    [InlineData(Key.Right, false, ShortcutHelper.ShortcutCommand.NextChapter)]
    [InlineData(Key.Left, true, ShortcutHelper.ShortcutCommand.NextChapter)]
    [InlineData(Key.Right, true, ShortcutHelper.ShortcutCommand.PreviousChapter)]
    public void AltArrowsMoveChaptersFollowingReadingDirection(
        Key key, bool rtl, ShortcutHelper.ShortcutCommand expected)
    {
        Assert.Equal(expected, Resolve(key, KeyModifiers.Alt, rtl: rtl));
    }

    [Theory]
    [InlineData(Key.OemPlus, KeyModifiers.None, ShortcutHelper.ShortcutCommand.SpeedUp)]
    [InlineData(Key.Add, KeyModifiers.None, ShortcutHelper.ShortcutCommand.SpeedUp)]
    [InlineData(Key.OemPlus, KeyModifiers.Shift, ShortcutHelper.ShortcutCommand.SpeedUp)]
    [InlineData(Key.OemMinus, KeyModifiers.None, ShortcutHelper.ShortcutCommand.SpeedDown)]
    [InlineData(Key.Subtract, KeyModifiers.None, ShortcutHelper.ShortcutCommand.SpeedDown)]
    public void SpeedKeysWorkWithPlusAndMinusVariants(
        Key key, KeyModifiers modifiers, ShortcutHelper.ShortcutCommand expected)
    {
        Assert.Equal(expected, Resolve(key, modifiers));
    }

    [Fact]
    public void F1AlwaysOpensHelp()
    {
        Assert.Equal(ShortcutHelper.ShortcutCommand.Help, Resolve(Key.F1));
        Assert.Equal(ShortcutHelper.ShortcutCommand.Help,
            Resolve(Key.F1, KeyModifiers.Control, ShortcutHelper.FocusKind.List));
    }
}
