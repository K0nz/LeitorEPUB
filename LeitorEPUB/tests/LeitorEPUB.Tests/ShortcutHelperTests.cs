using System.Windows.Input;
using LeitorEPUB.Helpers;

namespace LeitorEPUB.Tests;

public class ShortcutHelperTests
{
    [Fact]
    public void F1OpensHelpEvenInEditableText()
    {
        Assert.Equal(
            ShortcutHelper.ShortcutCommand.Help,
            ShortcutHelper.Resolve(Key.F1, ModifierKeys.None, ShortcutHelper.FocusKind.EditableText));
    }

    [Theory]
    [InlineData(Key.O, ShortcutHelper.ShortcutCommand.OpenBook)]
    [InlineData(Key.W, ShortcutHelper.ShortcutCommand.CloseBook)]
    [InlineData(Key.F, ShortcutHelper.ShortcutCommand.Search)]
    [InlineData(Key.D, ShortcutHelper.ShortcutCommand.AddBookmark)]
    [InlineData(Key.B, ShortcutHelper.ShortcutCommand.ShowBookmarks)]
    public void ControlShortcutsMapToMainActions(
        Key key, ShortcutHelper.ShortcutCommand expected)
    {
        Assert.Equal(expected, ShortcutHelper.Resolve(
            key, ModifierKeys.Control, ShortcutHelper.FocusKind.Normal));
    }

    [Theory]
    [InlineData(Key.PageDown)]
    [InlineData(Key.Right)]
    public void NextParagraphKeys(Key key)
    {
        Assert.Equal(ShortcutHelper.ShortcutCommand.NextParagraph, ShortcutHelper.Resolve(
            key, ModifierKeys.None, ShortcutHelper.FocusKind.Normal));
    }

    [Theory]
    [InlineData(Key.PageUp)]
    [InlineData(Key.Left)]
    public void PreviousParagraphKeys(Key key)
    {
        Assert.Equal(ShortcutHelper.ShortcutCommand.PreviousParagraph, ShortcutHelper.Resolve(
            key, ModifierKeys.None, ShortcutHelper.FocusKind.Normal));
    }

    [Fact]
    public void HomeAndEndGoToBookBounds()
    {
        Assert.Equal(ShortcutHelper.ShortcutCommand.FirstParagraph, ShortcutHelper.Resolve(
            Key.Home, ModifierKeys.None, ShortcutHelper.FocusKind.Normal));
        Assert.Equal(ShortcutHelper.ShortcutCommand.LastParagraph, ShortcutHelper.Resolve(
            Key.End, ModifierKeys.None, ShortcutHelper.FocusKind.Normal));
    }

    [Theory]
    [InlineData(Key.Left, ShortcutHelper.ShortcutCommand.PreviousChapter)]
    [InlineData(Key.Right, ShortcutHelper.ShortcutCommand.NextChapter)]
    public void AltArrowsMoveOneChapter(Key key, ShortcutHelper.ShortcutCommand expected)
    {
        Assert.Equal(expected, ShortcutHelper.Resolve(
            key, ModifierKeys.Alt, ShortcutHelper.FocusKind.Normal));
    }

    [Theory]
    [InlineData(Key.Left, ShortcutHelper.ShortcutCommand.NextParagraph)]
    [InlineData(Key.Right, ShortcutHelper.ShortcutCommand.PreviousParagraph)]
    public void HorizontalArrowsFollowRightToLeftReading(
        Key key, ShortcutHelper.ShortcutCommand expected)
    {
        Assert.Equal(expected, ShortcutHelper.Resolve(
            key, ModifierKeys.None, ShortcutHelper.FocusKind.Normal, rightToLeft: true));
    }

    [Theory]
    [InlineData(Key.Left, ShortcutHelper.ShortcutCommand.NextChapter)]
    [InlineData(Key.Right, ShortcutHelper.ShortcutCommand.PreviousChapter)]
    public void AltArrowsFollowRightToLeftReading(
        Key key, ShortcutHelper.ShortcutCommand expected)
    {
        Assert.Equal(expected, ShortcutHelper.Resolve(
            key, ModifierKeys.Alt, ShortcutHelper.FocusKind.Normal, rightToLeft: true));
    }

    [Theory]
    [InlineData(Key.PageUp, ShortcutHelper.ShortcutCommand.PreviousParagraph)]
    [InlineData(Key.PageDown, ShortcutHelper.ShortcutCommand.NextParagraph)]
    public void PageKeysKeepTheirAbsoluteDirectionInRightToLeft(
        Key key, ShortcutHelper.ShortcutCommand expected)
    {
        Assert.Equal(expected, ShortcutHelper.Resolve(
            key, ModifierKeys.None, ShortcutHelper.FocusKind.Normal, rightToLeft: true));
    }

    [Fact]
    public void TAndEscapeControlTheChapterList()
    {
        Assert.Equal(ShortcutHelper.ShortcutCommand.ToggleToc, ShortcutHelper.Resolve(
            Key.T, ModifierKeys.None, ShortcutHelper.FocusKind.Normal));
        Assert.Equal(ShortcutHelper.ShortcutCommand.None, ShortcutHelper.Resolve(
            Key.Escape, ModifierKeys.None, ShortcutHelper.FocusKind.Normal));
    }

    [Theory]
    [InlineData(Key.OemPlus, ModifierKeys.None)]
    [InlineData(Key.OemPlus, ModifierKeys.Shift)]
    [InlineData(Key.Add, ModifierKeys.None)]
    public void PlusKeysSpeedUp(Key key, ModifierKeys modifiers)
    {
        Assert.Equal(ShortcutHelper.ShortcutCommand.SpeedUp, ShortcutHelper.Resolve(
            key, modifiers, ShortcutHelper.FocusKind.Normal));
    }

    [Theory]
    [InlineData(Key.OemMinus)]
    [InlineData(Key.Subtract)]
    public void MinusKeysSlowDown(Key key)
    {
        Assert.Equal(ShortcutHelper.ShortcutCommand.SpeedDown, ShortcutHelper.Resolve(
            key, ModifierKeys.None, ShortcutHelper.FocusKind.Normal));
    }

    [Fact]
    public void SpaceTogglesPlaybackOnlyOutsideInteractiveControls()
    {
        Assert.Equal(ShortcutHelper.ShortcutCommand.PlayPause, ShortcutHelper.Resolve(
            Key.Space, ModifierKeys.None, ShortcutHelper.FocusKind.Normal));

        foreach (var focus in new[]
                 {
                     ShortcutHelper.FocusKind.Button,
                     ShortcutHelper.FocusKind.List,
                     ShortcutHelper.FocusKind.EditableText
                 })
        {
            Assert.Equal(ShortcutHelper.ShortcutCommand.None, ShortcutHelper.Resolve(
                Key.Space, ModifierKeys.None, focus));
        }
    }

    [Theory]
    [InlineData(ShortcutHelper.FocusKind.List)]
    [InlineData(ShortcutHelper.FocusKind.Menu)]
    [InlineData(ShortcutHelper.FocusKind.EditableText)]
    public void NavigationKeysAreLeftToTheFocusedControl(ShortcutHelper.FocusKind focus)
    {
        foreach (var key in new[]
                 {
                     Key.Left, Key.Right, Key.PageUp, Key.PageDown,
                     Key.Home, Key.End, Key.T
                 })
        {
            Assert.Equal(ShortcutHelper.ShortcutCommand.None, ShortcutHelper.Resolve(
                key, ModifierKeys.None, focus));
        }
    }

    [Fact]
    public void UnknownCombinationsAreNotHandled()
    {
        Assert.Equal(ShortcutHelper.ShortcutCommand.None, ShortcutHelper.Resolve(
            Key.O, ModifierKeys.Control | ModifierKeys.Shift, ShortcutHelper.FocusKind.Normal));
        Assert.Equal(ShortcutHelper.ShortcutCommand.None, ShortcutHelper.Resolve(
            Key.A, ModifierKeys.None, ShortcutHelper.FocusKind.Normal));
    }
}
