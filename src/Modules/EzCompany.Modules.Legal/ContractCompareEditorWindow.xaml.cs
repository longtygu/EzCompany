using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;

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
                tb.Inlines.Add(new Run(placeholder) { FontStyle = FontStyles.Italic, Foreground = new SolidColorBrush(Color.FromArgb(145, 160, 160, 160)) });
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

public partial class ContractCompareEditorWindow : Window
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

    private readonly ContractCompareEditorViewModel _viewModel;
    private HwndSource? _hwndSource;
    private bool _isSyncingScroll;

    public ContractCompareEditorWindow(ContractCompareEditorViewModel viewModel)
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
    }

    public Task InitializeAsync(string? leftPath, string? rightPath) =>
        _viewModel.InitializeWithFilesAsync(leftPath, rightPath);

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

        base.OnClosed(e);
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
