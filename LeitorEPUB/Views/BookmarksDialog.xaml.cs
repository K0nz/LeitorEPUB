using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LeitorEPUB.Helpers;
using LeitorEPUB.Models;
using LeitorEPUB.Services;

namespace LeitorEPUB.Views;

public sealed class BookmarkListItem
{
    private readonly int _totalParagraphs;
    private readonly LanguageHelper _lang;

    public BookmarkListItem(Bookmark bookmark, int totalParagraphs, LanguageHelper language)
    {
        Bookmark = bookmark;
        _totalParagraphs = totalParagraphs;
        _lang = language;
    }

    public Bookmark Bookmark { get; }

    public string ChapterTitle =>
        string.IsNullOrWhiteSpace(Bookmark.ChapterTitle)
            ? _lang.T("bookmarks_untitled_chapter")
            : Bookmark.ChapterTitle;

    public string Preview => Bookmark.Preview;

    public string Position => _lang.T("bookmarks_position",
        Bookmark.GlobalIndex + 1, _totalParagraphs);
}

public partial class BookmarksDialog : Window
{
    private readonly List<Bookmark> _bookmarks;
    private readonly int _totalParagraphs;
    private readonly LanguageHelper _lang;

    public int? SelectedGlobalIndex { get; private set; }
    public bool Changed { get; private set; }
    public IReadOnlyList<Bookmark> Bookmarks => _bookmarks;

    public BookmarksDialog(IEnumerable<Bookmark> bookmarks, int totalParagraphs, LanguageHelper language)
    {
        InitializeComponent();

        _bookmarks = (bookmarks ?? Enumerable.Empty<Bookmark>())
            .OrderBy(b => b.GlobalIndex)
            .ToList();
        _totalParagraphs = totalParagraphs;
        _lang = language;

        SourceInitialized += (s, e) => ThemeService.ApplyTitleBarTheme(this);
        RefreshList();
    }

    private void RefreshList()
    {
        var selectedIndex = BookmarkList.SelectedIndex;

        var items = _bookmarks
            .Select(b => new BookmarkListItem(b, _totalParagraphs, _lang))
            .ToList();

        BookmarkList.ItemsSource = items;
        EmptyText.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        if (items.Count > 0)
        {
            BookmarkList.SelectedIndex = Math.Clamp(selectedIndex, 0, items.Count - 1);
        }

        UpdateButtons();
    }

    private void UpdateButtons()
    {
        var hasSelection = BookmarkList.SelectedItem is BookmarkListItem;
        GoButton.IsEnabled = hasSelection;
        RemoveButton.IsEnabled = hasSelection;
    }

    private void BookmarkList_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateButtons();

    private void BookmarkList_MouseDoubleClick(object sender, MouseButtonEventArgs e) => SelectCurrent();

    private void GoButton_Click(object sender, RoutedEventArgs e) => SelectCurrent();

    private void SelectCurrent()
    {
        if (BookmarkList.SelectedItem is not BookmarkListItem item)
            return;

        SelectedGlobalIndex = item.Bookmark.GlobalIndex;
        DialogResult = true;
        Close();
    }

    private void RemoveButton_Click(object sender, RoutedEventArgs e)
    {
        if (BookmarkList.SelectedItem is not BookmarkListItem item)
            return;

        _bookmarks.RemoveAll(b => b.GlobalIndex == item.Bookmark.GlobalIndex);
        Changed = true;
        RefreshList();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
