using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using EzCompany.Core.Ui;

namespace EzCompany.Modules.Office;

public partial class PdfEditorWindow : EzFluentWindowBase
{
    private readonly PdfEditorViewModel _viewModel;

    public PdfEditorWindow(PdfEditorViewModel viewModel)
    {
        _viewModel = viewModel;
        DataContext = viewModel;
        InitializeComponent();

        _viewModel.QuadGeometryChanged += (_, _) => Dispatcher.InvokeAsync(UpdateOverlayVisuals);
        _viewModel.TextOverlaysChanged += (_, _) => Dispatcher.InvokeAsync(RebuildTextBlockOverlays);
        _viewModel.RequestInspectorTabSwitch += (_, tabIdx) => Dispatcher.InvokeAsync(() =>
        {
            if (InspectorTabControl is not null && tabIdx >= 0 && tabIdx < InspectorTabControl.Items.Count)
            {
                InspectorTabControl.SelectedIndex = tabIdx;
            }
        });
        _viewModel.PropertyChanged += ViewModel_PropertyChanged;
        PreviewKeyDown += PdfEditorWindow_PreviewKeyDown;
    }

    public Task LoadPdfAsync(string filePath) => _viewModel.LoadPdfAsync(filePath);

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_viewModel.HasUnsavedChanges)
        {
            MessageBoxResult res = MessageBox.Show(
                this,
                "Tệp PDF đang có thay đổi chưa lưu. Bạn có chắc muốn đóng cửa sổ không?",
                "Xác nhận đóng Trình chỉnh sửa PDF",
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

    protected override void OnClosed(EventArgs e)
    {
        _viewModel.PropertyChanged -= ViewModel_PropertyChanged;
        _viewModel.CleanupTempFiles();
        base.OnClosed(e);
    }

    private void PdfEditorWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0)
        {
            return;
        }

        if (e.Key == Key.Z && !(Keyboard.FocusedElement is TextBox) && _viewModel.UndoCommand.CanExecute(null))
        {
            e.Handled = true;
            _viewModel.UndoCommand.Execute(null);
        }
        else if (e.Key == Key.S && _viewModel.SaveOverwriteCommand.CanExecute(null))
        {
            e.Handled = true;
            _viewModel.SaveOverwriteCommand.Execute(null);
        }
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PdfEditorViewModel.PlacementXPercent)
            or nameof(PdfEditorViewModel.PlacementYPercent)
            or nameof(PdfEditorViewModel.CurrentPageImage))
        {
            Dispatcher.InvokeAsync(UpdateOverlayVisuals);
        }
        else if (e.PropertyName is nameof(PdfEditorViewModel.ShowTextBlockOverlays)
                 or nameof(PdfEditorViewModel.IsPerspectiveMode)
                 or nameof(PdfEditorViewModel.SelectedTextBlock))
        {
            Dispatcher.InvokeAsync(RebuildTextBlockOverlays);
        }
    }

    private void PageHostGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateOverlayVisuals();
        RebuildTextBlockOverlays();
    }

    private void PageHostGrid_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is Thumb) return;

        double w = PageOverlayCanvas.ActualWidth;
        double h = PageOverlayCanvas.ActualHeight;
        if (w <= 1 || h <= 1) return;

        Point pt = e.GetPosition(PageOverlayCanvas);
        _viewModel.SetPlacementFromClick(pt.X / w, pt.Y / h);
        UpdateOverlayVisuals();
    }

    private void PlacementMarker_DragDelta(object sender, DragDeltaEventArgs e)
    {
        double w = PageOverlayCanvas.ActualWidth;
        double h = PageOverlayCanvas.ActualHeight;
        if (w <= 1 || h <= 1) return;

        double curLeft = Canvas.GetLeft(PlacementMarker);
        double curTop = Canvas.GetTop(PlacementMarker);
        if (double.IsNaN(curLeft)) curLeft = 0;
        if (double.IsNaN(curTop)) curTop = 0;

        double cx = curLeft + PlacementMarker.Width / 2.0 + e.HorizontalChange;
        double cy = curTop + PlacementMarker.Height / 2.0 + e.VerticalChange;
        _viewModel.SetPlacementFromClick(cx / w, cy / h);
        UpdateOverlayVisuals();
    }

    private void CornerThumb_DragDelta(object sender, DragDeltaEventArgs e)
    {
        if (sender is not Thumb thumb || thumb.Tag is not string tagStr || !int.TryParse(tagStr, out int cornerIdx))
        {
            return;
        }

        double w = PageOverlayCanvas.ActualWidth;
        double h = PageOverlayCanvas.ActualHeight;
        if (w <= 1 || h <= 1) return;

        double curLeft = Canvas.GetLeft(thumb);
        double curTop = Canvas.GetTop(thumb);
        if (double.IsNaN(curLeft)) curLeft = 0;
        if (double.IsNaN(curTop)) curTop = 0;

        double centerX = curLeft + thumb.Width / 2.0 + e.HorizontalChange;
        double centerY = curTop + thumb.Height / 2.0 + e.VerticalChange;

        _viewModel.UpdateQuadCorner(cornerIdx, centerX / w, centerY / h);
    }

    private void RebuildTextBlockOverlays()
    {
        if (TextBlocksOverlayLayer is null)
        {
            return;
        }

        TextBlocksOverlayLayer.Children.Clear();
        double w = PageOverlayCanvas.ActualWidth;
        double h = PageOverlayCanvas.ActualHeight;
        if (w <= 1 || h <= 1 || !_viewModel.ShowTextBlockOverlays || _viewModel.IsPerspectiveMode)
        {
            return;
        }

        foreach (PdfPageTextBlock block in _viewModel.TextBlocks)
        {
            bool isSelected = _viewModel.SelectedTextBlock?.Index == block.Index;
            var box = new Border
            {
                Width = Math.Max(14, block.WidthPercent / 100.0 * w + 4),
                Height = Math.Max(10, block.HeightPercent / 100.0 * h + 4),
                BorderBrush = new SolidColorBrush(isSelected ? Color.FromRgb(14, 165, 233) : Color.FromArgb(95, 59, 130, 246)),
                Background = new SolidColorBrush(isSelected ? Color.FromArgb(45, 14, 165, 233) : Color.FromArgb(14, 59, 130, 246)),
                BorderThickness = new Thickness(isSelected ? 1.8 : 0.8),
                Cursor = Cursors.Hand,
                ToolTip = $"Nhấn để sửa: {block.Preview}",
                Tag = block
            };

            box.MouseLeftButtonDown += (s, ev) =>
            {
                if (s is Border { Tag: PdfPageTextBlock b })
                {
                    _viewModel.SelectedTextBlock = b;
                    if (InspectorTabControl is not null) InspectorTabControl.SelectedIndex = 0;
                    ev.Handled = true;
                }
            };

            Canvas.SetLeft(box, Math.Max(0, block.XPercent / 100.0 * w - 2));
            Canvas.SetTop(box, Math.Max(0, block.YPercent / 100.0 * h - 2));
            TextBlocksOverlayLayer.Children.Add(box);
        }
    }

    private void UpdateOverlayVisuals()
    {
        double w = PageOverlayCanvas.ActualWidth;
        double h = PageOverlayCanvas.ActualHeight;
        if (w <= 1 || h <= 1)
        {
            return;
        }

        double mx = (_viewModel.PlacementXPercent / 100.0) * w - PlacementMarker.Width / 2.0;
        double my = (_viewModel.PlacementYPercent / 100.0) * h - PlacementMarker.Height / 2.0;
        Canvas.SetLeft(PlacementMarker, Math.Clamp(mx, 0, Math.Max(0, w - PlacementMarker.Width)));
        Canvas.SetTop(PlacementMarker, Math.Clamp(my, 0, Math.Max(0, h - PlacementMarker.Height)));

        var p0 = new Point(_viewModel.QuadTopLeftX * w, _viewModel.QuadTopLeftY * h);
        var p1 = new Point(_viewModel.QuadTopRightX * w, _viewModel.QuadTopRightY * h);
        var p2 = new Point(_viewModel.QuadBottomRightX * w, _viewModel.QuadBottomRightY * h);
        var p3 = new Point(_viewModel.QuadBottomLeftX * w, _viewModel.QuadBottomLeftY * h);

        QuadPolygon.Points = new PointCollection([p0, p1, p2, p3]);
        PlaceThumb(ThumbTL, p0);
        PlaceThumb(ThumbTR, p1);
        PlaceThumb(ThumbBR, p2);
        PlaceThumb(ThumbBL, p3);
    }

    private static void PlaceThumb(Thumb thumb, Point center)
    {
        Canvas.SetLeft(thumb, center.X - thumb.Width / 2.0);
        Canvas.SetTop(thumb, center.Y - thumb.Height / 2.0);
    }
}
