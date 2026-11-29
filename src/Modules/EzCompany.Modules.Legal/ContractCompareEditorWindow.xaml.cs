using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using EzCompany.Core.Ui;

namespace EzCompany.Modules.Legal;

public static class DiffSegmentsHelper
{
    public static readonly DependencyProperty SegmentsProperty =
        DependencyProperty.RegisterAttached(
            "Segments",
            typeof(IReadOnlyList<DiffTextSegment>),
            typeof(DiffSegmentsHelper),
            new PropertyMetadata(null, OnSegmentsChanged));

    public static readonly DependencyProperty EmptyPlaceholderProperty =
        DependencyProperty.RegisterAttached(
            "EmptyPlaceholder",
            typeof(string),
            typeof(DiffSegmentsHelper),
            new PropertyMetadata(string.Empty, OnSegmentsChanged));

    public static readonly DependencyProperty HighlightColorProperty =
        DependencyProperty.RegisterAttached(
            "HighlightColor",
            typeof(string),
            typeof(DiffSegmentsHelper),
            new PropertyMetadata("#70DC2626", OnSegmentsChanged));

    public static IReadOnlyList<DiffTextSegment>? GetSegments(DependencyObject obj) =>
        (IReadOnlyList<DiffTextSegment>?)obj.GetValue(SegmentsProperty);

    public static void SetSegments(DependencyObject obj, IReadOnlyList<DiffTextSegment>? value) =>
        obj.SetValue(SegmentsProperty, value);

    public static string GetEmptyPlaceholder(DependencyObject obj) =>
        (string)obj.GetValue(EmptyPlaceholderProperty);

    public static void SetEmptyPlaceholder(DependencyObject obj, string value) =>
        obj.SetValue(EmptyPlaceholderProperty, value);

    public static string GetHighlightColor(DependencyObject obj) =>
        (string)obj.GetValue(HighlightColorProperty);

    public static void SetHighlightColor(DependencyObject obj, string value) =>
        obj.SetValue(HighlightColorProperty, value);

    private static void OnSegmentsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBlock tb)
        {
            return;
        }

        tb.Inlines.Clear();
        IReadOnlyList<DiffTextSegment>? segments = GetSegments(tb);
        if (segments is null || segments.Count == 0)
        {
            string placeholder = GetEmptyPlaceholder(tb);
            if (!string.IsNullOrEmpty(placeholder))
            {
                tb.Inlines.Add(new Run(placeholder)
                {
                    FontStyle = FontStyles.Italic,
                    Foreground = new SolidColorBrush(Color.FromArgb(145, 160, 160, 160))
                });
            }

            return;
        }

        Brush highlightBrush;
        try
        {
            var col = (Color)ColorConverter.ConvertFromString(GetHighlightColor(tb));
            highlightBrush = new SolidColorBrush(col);
        }
        catch
        {
            highlightBrush = new SolidColorBrush(Color.FromArgb(112, 220, 38, 38));
        }

        foreach (DiffTextSegment seg in segments)
        {
            var run = new Run(seg.Text);
            if (seg.IsEmphasized)
            {
                run.Background = highlightBrush;
                run.FontWeight = FontWeights.SemiBold;
            }

            tb.Inlines.Add(run);
        }
    }
}

public partial class ContractCompareEditorWindow : EzFluentWindowBase
{
    private readonly ContractCompareEditorViewModel _viewModel;
    private bool _isSyncingScroll;

    public ContractCompareEditorWindow(ContractCompareEditorViewModel viewModel)
    {
        _viewModel = viewModel;
        DataContext = viewModel;
        InitializeComponent();
        PreviewKeyDown += ContractCompareEditorWindow_PreviewKeyDown;
    }

    public Task InitializeAsync(string? leftPath, string? rightPath) =>
        _viewModel.InitializeWithFilesAsync(leftPath, rightPath);

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_viewModel.HasUnsavedChanges)
        {
            MessageBoxResult res = MessageBox.Show(
                this,
                "Bạn có thay đổi hợp đồng chưa lưu. Bạn có chắc chắn muốn đóng cửa sổ không?",
                "Xác nhận đóng cửa sổ So sánh Hợp đồng",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (res != MessageBoxResult.Yes)
            {
                e.Cancel = true;
                return;
            }
        }

        base.OnClosing(e);
    }

    private void ContractCompareEditorWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F7)
        {
            e.Handled = true;
            if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0)
            {
                if (_viewModel.PreviousChangeCommand.CanExecute(null)) _viewModel.PreviousChangeCommand.Execute(null);
            }
            else
            {
                if (_viewModel.NextChangeCommand.CanExecute(null)) _viewModel.NextChangeCommand.Execute(null);
            }

            return;
        }

        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            if (e.Key == Key.Z && !(Keyboard.FocusedElement is TextBox))
            {
                e.Handled = true;
                if (_viewModel.UndoCompareEditCommand.CanExecute(null)) _viewModel.UndoCompareEditCommand.Execute(null);
            }
            else if (e.Key == Key.S)
            {
                e.Handled = true;
                if (_viewModel.SaveRightFileCommand.CanExecute(null)) _viewModel.SaveRightFileCommand.Execute(null);
            }
        }
    }

    private async void LeftPane_Drop(object sender, DragEventArgs e) =>
        await HandlePaneDropAsync(isLeft: true, e);

    private async void RightPane_Drop(object sender, DragEventArgs e) =>
        await HandlePaneDropAsync(isLeft: false, e);

    private async Task HandlePaneDropAsync(bool isLeft, DragEventArgs e)
    {
        try
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
                e.Data.GetData(DataFormats.FileDrop) is string[] files &&
                files.Length > 0 &&
                File.Exists(files[0]))
            {
                await _viewModel.LoadDroppedFileAsync(isLeft, files[0]);
            }
        }
        catch (Exception ex)
        {
            _viewModel.StatusMessage = $"Lỗi mở tệp kéo-thả: {ex.Message}";
        }
    }

    private void LeftCompareListBox_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_isSyncingScroll || !_viewModel.IsSyncScrollEnabled) return;
        SyncListBoxScroll(RightCompareListBox, e.VerticalOffset, e.HorizontalOffset);
    }

    private void RightCompareListBox_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_isSyncingScroll || !_viewModel.IsSyncScrollEnabled) return;
        SyncListBoxScroll(LeftCompareListBox, e.VerticalOffset, e.HorizontalOffset);
    }

    private void LeftFullTextBox_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_isSyncingScroll || !_viewModel.IsSyncScrollEnabled) return;
        _isSyncingScroll = true;
        try
        {
            RightFullTextBox.ScrollToVerticalOffset(e.VerticalOffset);
        }
        finally
        {
            _isSyncingScroll = false;
        }
    }

    private void RightFullTextBox_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_isSyncingScroll || !_viewModel.IsSyncScrollEnabled) return;
        _isSyncingScroll = true;
        try
        {
            LeftFullTextBox.ScrollToVerticalOffset(e.VerticalOffset);
        }
        finally
        {
            _isSyncingScroll = false;
        }
    }

    private void CompareListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ListBox lb && lb.SelectedItem is not null)
        {
            LeftCompareListBox.ScrollIntoView(lb.SelectedItem);
            RightCompareListBox.ScrollIntoView(lb.SelectedItem);
        }
    }

    private void SyncListBoxScroll(ListBox target, double verticalOffset, double horizontalOffset)
    {
        ScrollViewer? sv = FindScrollViewer(target);
        if (sv is null) return;

        _isSyncingScroll = true;
        try
        {
            sv.ScrollToVerticalOffset(verticalOffset);
            sv.ScrollToHorizontalOffset(horizontalOffset);
        }
        finally
        {
            _isSyncingScroll = false;
        }
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        if (root is ScrollViewer sv) return sv;
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            ScrollViewer? child = FindScrollViewer(VisualTreeHelper.GetChild(root, i));
            if (child is not null) return child;
        }

        return null;
    }
}
