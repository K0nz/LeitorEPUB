using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using LeitorEPUB.Helpers;
using LeitorEPUB.Models;
using LeitorEPUB.Services;

namespace LeitorEPUB.Views;

/// <summary>Janela de busca no texto do livro (versão Avalonia).</summary>
public sealed class SearchDialog : Window
{
    private readonly IReadOnlyList<string> _paragraphs;
    private readonly IReadOnlyList<Chapter> _chapters;
    private readonly LanguageHelper _lang;
    private readonly TextBox _queryBox;
    private readonly ListBox _resultsList;
    private readonly TextBlock _resultCount;
    private readonly Button _goButton;
    private int? _selectedParagraphIndex;

    public int? SelectedParagraphIndex => _selectedParagraphIndex;

    public SearchDialog(
        IReadOnlyList<string> paragraphs,
        IReadOnlyList<Chapter> chapters,
        LanguageHelper language)
    {
        _paragraphs = paragraphs;
        _chapters = chapters;
        _lang = language;

        Ui.InitDialog(this, _lang.T("search_title"), 680, 540, 480, 380);

        var root = new Grid
        {
            Margin = new Thickness(15),
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*,Auto,Auto")
        };

        var title = Ui.Text(_lang.T("search_title"), 15, FontWeight.Bold);
        title.Margin = new Thickness(0, 0, 0, 10);
        root.Children.Add(title);

        var queryRow = new Grid
        {
            Margin = new Thickness(0, 0, 0, 8),
            ColumnDefinitions = new ColumnDefinitions("*,Auto")
        };
        _queryBox = new TextBox
        {
            FontSize = 14,
            Padding = new Thickness(7),
            VerticalAlignment = VerticalAlignment.Center
        };
        Ui.SetTip(_queryBox, _lang.T("search_placeholder"));
        _queryBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                RunSearch();
                e.Handled = true;
            }
        };
        Grid.SetColumn(_queryBox, 0);
        queryRow.Children.Add(_queryBox);

        var searchButton = Ui.Button(_lang.T("search_button"), RunSearch, "control", minWidth: 90, height: 32);
        searchButton.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(searchButton, 1);
        queryRow.Children.Add(searchButton);
        Grid.SetRow(queryRow, 1);
        root.Children.Add(queryRow);

        _resultCount = Ui.Text(string.Empty, 13);
        _resultCount.Opacity = 0.85;
        _resultCount.Margin = new Thickness(0, 0, 0, 6);
        Grid.SetRow(_resultCount, 2);
        root.Children.Add(_resultCount);

        _resultsList = new ListBox
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0)
        };
        _resultsList.SelectionChanged += (_, _) => UpdateButtons();
        _resultsList.DoubleTapped += (_, _) => SelectCurrent();
        var listBorder = new Border
        {
            Child = _resultsList,
            Padding = new Thickness(2)
        };
        listBorder.Classes.Add("textbg");
        listBorder.Classes.Add("bordered");
        Grid.SetRow(listBorder, 3);
        root.Children.Add(listBorder);

        var hint = Ui.Text(_lang.T("search_hint"), 11, wrap: true);
        hint.Opacity = 0.75;
        hint.Margin = new Thickness(0, 8, 0, 0);
        Grid.SetRow(hint, 4);
        root.Children.Add(hint);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0),
            Spacing = 10
        };
        _goButton = Ui.Button(_lang.T("search_go"), SelectCurrent, "control", width: 90, height: 30);
        _goButton.IsEnabled = false;
        _goButton.IsDefault = true;
        var closeButton = Ui.Button(_lang.T("close"), () => Close((int?)null), "control", width: 90, height: 30);
        closeButton.IsCancel = true;
        buttons.Children.Add(_goButton);
        buttons.Children.Add(closeButton);
        Grid.SetRow(buttons, 5);
        root.Children.Add(buttons);

        Content = root;
        Opened += (_, _) => _queryBox.Focus();
    }

    private void RunSearch()
    {
        var query = _queryBox.Text?.Trim() ?? string.Empty;
        _resultsList.Items.Clear();
        if (query.Length == 0)
        {
            _resultCount.Text = string.Empty;
            UpdateButtons();
            return;
        }

        var outcome = SearchService.Search(_paragraphs, _chapters, query);
        foreach (var result in outcome.Results)
        {
            var visual = new StackPanel { Margin = new Thickness(4, 3) };
            var chapter = Ui.Text(result.ChapterTitle, 11, FontWeight.SemiBold);
            chapter.Opacity = 0.75;
            chapter.TextTrimming = TextTrimming.CharacterEllipsis;
            var snippet = Ui.Text(result.Snippet, 13, wrap: true);
            snippet.Margin = new Thickness(0, 3, 0, 0);
            visual.Children.Add(chapter);
            visual.Children.Add(snippet);
            _resultsList.Items.Add(new ListBoxItem { Content = visual, Tag = result });
        }

        UpdateButtons();

        if (outcome.TotalMatches == 0)
            _resultCount.Text = _lang.T("search_no_results");
        else if (outcome.Truncated)
            _resultCount.Text = string.Format(_lang.T("search_results_truncated"), outcome.Results.Count, outcome.TotalMatches);
        else
            _resultCount.Text = string.Format(_lang.T("search_results"), outcome.TotalMatches);

        if (_resultsList.ItemCount > 0)
            _resultsList.SelectedIndex = 0;
    }

    private void UpdateButtons()
    {
        _goButton.IsEnabled = _resultsList.SelectedItem is ListBoxItem { Tag: SearchResult };
    }

    private void SelectCurrent()
    {
        if (_resultsList.SelectedItem is not ListBoxItem { Tag: SearchResult result })
            return;

        _selectedParagraphIndex = result.GlobalIndex;
        Close((int?)result.GlobalIndex);
    }
}
