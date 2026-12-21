using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using LeitorEPUB.Helpers;
using LeitorEPUB.Models;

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

public sealed class BookmarksDialog : Window
{
    private readonly List<Bookmark> _bookmarks;
    private readonly int _totalParagraphs;
    private readonly LanguageHelper _lang;
    private readonly ListBox _bookmarkList;
    private readonly TextBlock _emptyText;
    private readonly Button _goButton;
    private readonly Button _removeButton;

    public int? SelectedGlobalIndex { get; private set; }
    public bool Changed { get; private set; }
    public IReadOnlyList<Bookmark> Bookmarks => _bookmarks;

    public BookmarksDialog(IEnumerable<Bookmark> bookmarks, int totalParagraphs, LanguageHelper language)
    {
        _bookmarks = (bookmarks ?? Enumerable.Empty<Bookmark>())
            .OrderBy(b => b.GlobalIndex)
            .ToList();
        _totalParagraphs = totalParagraphs;
        _lang = language;

        Ui.InitDialog(this, _lang.T("bookmarks_title"), 620, 480, 420, 320);

        var root = new Grid
        {
            Margin = new Thickness(15),
            RowDefinitions = new RowDefinitions("Auto,*,Auto")
        };

        var title = Ui.Text(_lang.T("bookmarks_title"), 15, FontWeight.Bold);
        title.Margin = new Thickness(0, 0, 0, 10);
        root.Children.Add(title);

        _bookmarkList = new ListBox
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0)
        };
        _bookmarkList.SelectionChanged += (_, _) => UpdateButtons();
        _bookmarkList.DoubleTapped += (_, _) => SelectCurrent();

        _emptyText = Ui.Text(_lang.T("bookmarks_empty"), 13, wrap: true, align: TextAlignment.Center);
        _emptyText.Opacity = 0.75;
        _emptyText.IsVisible = false;
        _emptyText.HorizontalAlignment = HorizontalAlignment.Center;
        _emptyText.VerticalAlignment = VerticalAlignment.Center;

        var listHost = new Grid();
        listHost.Children.Add(_bookmarkList);
        listHost.Children.Add(_emptyText);

        var listBorder = new Border
        {
            Child = listHost,
            Padding = new Thickness(2)
        };
        listBorder.Classes.Add("textbg");
        listBorder.Classes.Add("bordered");
        Grid.SetRow(listBorder, 1);
        root.Children.Add(listBorder);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0),
            Spacing = 10
        };
        _removeButton = Ui.Button(_lang.T("bookmarks_remove"), RemoveCurrent, "control", width: 90, height: 30);
        _removeButton.IsEnabled = false;
        _goButton = Ui.Button(_lang.T("search_go"), SelectCurrent, "control", width: 90, height: 30);
        _goButton.IsEnabled = false;
        _goButton.IsDefault = true;
        var closeButton = Ui.Button(_lang.T("close"), () => Close((int?)null), "control", width: 90, height: 30);
        closeButton.IsCancel = true;
        buttons.Children.Add(_removeButton);
        buttons.Children.Add(_goButton);
        buttons.Children.Add(closeButton);
        Grid.SetRow(buttons, 2);
        root.Children.Add(buttons);

        Content = root;
        RefreshList();
    }

    private void RefreshList()
    {
        var selectedIndex = _bookmarkList.SelectedIndex;
        _bookmarkList.Items.Clear();

        var items = _bookmarks
            .Select(b => new BookmarkListItem(b, _totalParagraphs, _lang))
            .ToList();

        foreach (var item in items)
        {
            var visual = new StackPanel { Margin = new Thickness(4, 3) };
            var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            var chapter = Ui.Text(item.ChapterTitle, 12, FontWeight.SemiBold);
            chapter.TextTrimming = TextTrimming.CharacterEllipsis;
            var position = Ui.Text(item.Position, 10);
            position.Opacity = 0.6;
            position.HorizontalAlignment = HorizontalAlignment.Right;
            position.Margin = new Thickness(8, 0, 0, 0);
            Grid.SetColumn(position, 1);
            header.Children.Add(chapter);
            header.Children.Add(position);

            var preview = Ui.Text(item.Preview, 13, wrap: true);
            preview.Margin = new Thickness(0, 4, 0, 0);
            preview.Opacity = 0.9;

            visual.Children.Add(header);
            visual.Children.Add(preview);
            _bookmarkList.Items.Add(new ListBoxItem { Content = visual, Tag = item });
        }

        _emptyText.IsVisible = items.Count == 0;
        if (items.Count > 0)
            _bookmarkList.SelectedIndex = Math.Clamp(selectedIndex, 0, items.Count - 1);

        UpdateButtons();
    }

    private void UpdateButtons()
    {
        var hasSelection = _bookmarkList.SelectedItem is ListBoxItem { Tag: BookmarkListItem };
        _goButton.IsEnabled = hasSelection;
        _removeButton.IsEnabled = hasSelection;
    }

    private void SelectCurrent()
    {
        if (_bookmarkList.SelectedItem is not ListBoxItem { Tag: BookmarkListItem item })
            return;

        SelectedGlobalIndex = item.Bookmark.GlobalIndex;
        Close((int?)item.Bookmark.GlobalIndex);
    }

    private void RemoveCurrent()
    {
        if (_bookmarkList.SelectedItem is not ListBoxItem { Tag: BookmarkListItem item })
            return;

        _bookmarks.RemoveAll(b => b.GlobalIndex == item.Bookmark.GlobalIndex);
        Changed = true;
        RefreshList();
    }
}
