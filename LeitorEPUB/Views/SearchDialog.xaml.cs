using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LeitorEPUB.Helpers;
using LeitorEPUB.Models;
using LeitorEPUB.Services;

namespace LeitorEPUB.Views;

public partial class SearchDialog : Window
{
    private readonly IReadOnlyList<string> _paragraphs;
    private readonly IReadOnlyList<Chapter> _chapters;
    private readonly LanguageHelper _lang;

    public int? SelectedParagraphIndex { get; private set; }

    public SearchDialog(
        IReadOnlyList<string> paragraphs,
        IReadOnlyList<Chapter> chapters,
        LanguageHelper language)
    {
        InitializeComponent();

        _paragraphs = paragraphs;
        _chapters = chapters;
        _lang = language;

        SourceInitialized += (s, e) => ThemeService.ApplyTitleBarTheme(this);
        Loaded += (s, e) => QueryTextBox.Focus();
    }

    private void SearchButton_Click(object sender, RoutedEventArgs e) => RunSearch();

    private void QueryTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;

        RunSearch();
        e.Handled = true;
    }

    private void RunSearch()
    {
        var query = QueryTextBox.Text.Trim();
        if (query.Length == 0)
        {
            ResultsList.ItemsSource = null;
            ResultCountText.Text = string.Empty;
            GoButton.IsEnabled = false;
            return;
        }

        var outcome = SearchService.Search(_paragraphs, _chapters, query);
        ResultsList.ItemsSource = outcome.Results;
        GoButton.IsEnabled = outcome.Results.Count > 0;

        if (outcome.TotalMatches == 0)
        {
            ResultCountText.Text = _lang.T("search_no_results");
        }
        else if (outcome.Truncated)
        {
            ResultCountText.Text = string.Format(
                _lang.T("search_results_truncated"),
                outcome.Results.Count,
                outcome.TotalMatches);
        }
        else
        {
            ResultCountText.Text = string.Format(
                _lang.T("search_results"),
                outcome.TotalMatches);
        }

        if (outcome.Results.Count > 0)
            ResultsList.SelectedIndex = 0;
    }

    private void ResultsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        GoButton.IsEnabled = ResultsList.SelectedItem is SearchResult;
    }

    private void ResultsList_MouseDoubleClick(object sender, MouseButtonEventArgs e) => SelectCurrent();

    private void GoButton_Click(object sender, RoutedEventArgs e) => SelectCurrent();

    private void SelectCurrent()
    {
        if (ResultsList.SelectedItem is not SearchResult result)
            return;

        SelectedParagraphIndex = result.GlobalIndex;
        DialogResult = true;
        Close();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
