using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using EzCompany.App.Controls;
using EzCompany.App.Services;
using EzCompany.Core.Ui;

namespace EzCompany.App.Views;

public partial class QuickSearchWindow : EzFluentWindow
{
    private readonly GlobalQuickSearchService _searchService;
    private readonly AppearanceSettingsService _appearance;
    private CancellationTokenSource? _searchCts;

    public QuickSearchWindow(
        GlobalQuickSearchService searchService,
        AppearanceSettingsService appearance)
    {
        _searchService = searchService;
        _appearance = appearance;
        InitializeComponent();
        _appearance.ApplyToWindow(this);

        Loaded += (_, _) =>
        {
            _appearance.ApplyToWindow(this);
            SearchInputBox.Focus();
            Keyboard.Focus(SearchInputBox);
            RunSearchAsync(string.Empty).SafeFireAndForget(context: "QuickSearchWindow.Loaded");
        };

        Closed += (_, _) =>
        {
            _searchCts?.Cancel();
            _searchCts?.Dispose();
            _searchCts = null;
        };

        PreviewKeyDown += QuickSearchWindow_PreviewKeyDown;
    }

    public QuickSearchItem? SelectedResult { get; private set; }

    private void SearchInputBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        string query = SearchInputBox.Text ?? string.Empty;
        RunSearchAsync(query).SafeFireAndForget(context: "QuickSearchWindow.Search");
    }

    private async Task RunSearchAsync(string query)
    {
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        var cts = new CancellationTokenSource();
        _searchCts = cts;

        if (!string.IsNullOrEmpty(query))
        {
            await Task.Delay(90, cts.Token);
        }

        IReadOnlyList<QuickSearchItem> items = await _searchService.SearchAsync(query, 30, cts.Token);
        if (cts.IsCancellationRequested)
        {
            return;
        }

        ResultsListBox.ItemsSource = items;
        ResultCountText.Text = $"{items.Count} kết quả";
        if (items.Count > 0)
        {
            ResultsListBox.SelectedIndex = 0;
        }
    }

    private void QuickSearchWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            DialogResult = false;
            Close();
            return;
        }

        if (e.Key == Key.Down)
        {
            e.Handled = true;
            MoveSelection(+1);
            return;
        }

        if (e.Key == Key.Up)
        {
            e.Handled = true;
            MoveSelection(-1);
            return;
        }

        if (e.Key == Key.Enter || (e.Key == Key.ImeProcessed && e.ImeProcessedKey == Key.Enter))
        {
            e.Handled = true;
            CommitSelection();
        }
    }

    private void MoveSelection(int delta)
    {
        int count = ResultsListBox.Items.Count;
        if (count == 0)
        {
            return;
        }

        int current = ResultsListBox.SelectedIndex;
        int next = current < 0 ? 0 : Math.Clamp(current + delta, 0, count - 1);
        ResultsListBox.SelectedIndex = next;
        ResultsListBox.ScrollIntoView(ResultsListBox.SelectedItem);
    }

    private void ResultsListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        CommitSelection();
    }

    private void ResultsListBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            CommitSelection();
        }
    }

    private void CommitSelection()
    {
        if (ResultsListBox.SelectedItem is QuickSearchItem item)
        {
            SelectedResult = item;
            DialogResult = true;
            Close();
        }
    }
}
