using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;

namespace EzCompany.Modules.Office;

public partial class PdfEditorWindow : Window
{
    private const int WmGetMinMaxInfo = 0x0024;
    private const uint MonitorDefaultToNearest = 0x00000002;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left; public int Top; public int Right; public int Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO
    {
        public POINT ptReserved;
        public POINT ptMaxSize;
        public POINT ptMaxPosition;
        public POINT ptMinTrackSize;
        public POINT ptMaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint hwnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(nint hMonitor, ref MONITORINFO lpmi);

    private readonly PdfEditorViewModel _viewModel;
    private HwndSource? _hwndSource;

    public PdfEditorWindow(PdfEditorViewModel viewModel)
    {
        _viewModel = viewModel;
        DataContext = viewModel;

        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        SetResourceReference(ForegroundProperty, "TextFillColorPrimaryBrush");
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 36,
            CornerRadius = new CornerRadius(10),
            GlassFrameThickness = new Thickness(0),
            ResizeBorderThickness = new Thickness(6),
            UseAeroCaptionButtons = false
        });

        InitializeComponent();

        _viewModel.QuadGeometryChanged += (_, _) => Dispatcher.InvokeAsync(UpdateOverlayVisuals);
        _viewModel.PropertyChanged += ViewModel_PropertyChanged;
    }

    public Task LoadPdfAsync(string filePath) => _viewModel.LoadPdfAsync(filePath);

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        nint hwnd = new WindowInteropHelper(this).Handle;
        _hwndSource = HwndSource.FromHwnd(hwnd);
        _hwndSource?.AddHook(WndProcHook);
    }

    protected override void OnClosed(EventArgs e)
    {
        if (_hwndSource is not null)
        {
            _hwndSource.RemoveHook(WndProcHook);
            _hwndSource = null;
        }

        _viewModel.PropertyChanged -= ViewModel_PropertyChanged;
        _viewModel.CleanupTempFiles();
        base.OnClosed(e);
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PdfEditorViewModel.PlacementXPercent)
            or nameof(PdfEditorViewModel.PlacementYPercent)
            or nameof(PdfEditorViewModel.CurrentPageImage))
        {
            Dispatcher.InvokeAsync(UpdateOverlayVisuals);
        }
    }

    private void PageHostGrid_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateOverlayVisuals();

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

    private void UpdateOverlayVisuals()
    {
        double w = PageOverlayCanvas.ActualWidth;
        double h = PageOverlayCanvas.ActualHeight;
        if (w <= 1 || h <= 1)
        {
            return;
        }

        // Update placement crosshair marker
        double mx = (_viewModel.PlacementXPercent / 100.0) * w - PlacementMarker.Width / 2.0;
        double my = (_viewModel.PlacementYPercent / 100.0) * h - PlacementMarker.Height / 2.0;
        Canvas.SetLeft(PlacementMarker, Math.Clamp(mx, 0, Math.Max(0, w - PlacementMarker.Width)));
        Canvas.SetTop(PlacementMarker, Math.Clamp(my, 0, Math.Max(0, h - PlacementMarker.Height)));

        // Update 4-corner A4 quad polygon & draggable handles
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

    private nint WndProcHook(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == WmGetMinMaxInfo && lParam != nint.Zero)
        {
            nint monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
            if (monitor != nint.Zero)
            {
                MONITORINFO info = new() { cbSize = Marshal.SizeOf<MONITORINFO>() };
                if (GetMonitorInfo(monitor, ref info))
                {
                    MINMAXINFO mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
                    mmi.ptMaxPosition.X = Math.Abs(info.rcWork.Left - info.rcMonitor.Left);
                    mmi.ptMaxPosition.Y = Math.Abs(info.rcWork.Top - info.rcMonitor.Top);
                    mmi.ptMaxSize.X = Math.Abs(info.rcWork.Right - info.rcWork.Left);
                    mmi.ptMaxSize.Y = Math.Abs(info.rcWork.Bottom - info.rcWork.Top);
                    Marshal.StructureToPtr(mmi, lParam, true);
                    handled = true;
                }
            }
        }

        return nint.Zero;
    }
}
