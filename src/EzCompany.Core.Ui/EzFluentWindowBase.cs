using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;

namespace EzCompany.Core.Ui;

/// <summary>
/// Shared frameless per-pixel alpha window base for Ez Company main windows and module studios.
/// Preserves taskbar bounds on maximize via <c>WM_GETMINMAXINFO</c> and custom resize chrome.
/// </summary>
public class EzFluentWindowBase : Window
{
    private const int WmGetMinMaxInfo = 0x0024;
    private const uint MonitorDefaultToNearest = 0x00000002;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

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

    private HwndSource? _hwndSource;

    public EzFluentWindowBase()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        Background = Brushes.Transparent;
        BorderThickness = new Thickness(1);
        SetResourceReference(ForegroundProperty, "TextFillColorPrimaryBrush");
        SetResourceReference(BorderBrushProperty, "AppCardBorderBrush");
        ApplyDefaultWindowChrome();
    }

    /// <summary>XAML compatibility property retained for existing window declarations.</summary>
    public bool ExtendsContentIntoTitleBar { get; set; } = true;

    /// <summary>XAML compatibility property retained for existing window declarations.</summary>
    public Wpf.Ui.Controls.WindowBackdropType WindowBackdropType { get; set; } = Wpf.Ui.Controls.WindowBackdropType.None;

    protected virtual double TitleBarCaptionHeight => 0;

    protected virtual void EnsureWindowChromeApplied() => ApplyDefaultWindowChrome();

    private void ApplyDefaultWindowChrome()
    {
        Thickness resizeBorder = (WindowState != WindowState.Maximized &&
                                  (ResizeMode == ResizeMode.CanResize || ResizeMode == ResizeMode.CanResizeWithGrip))
            ? new Thickness(6)
            : default;

        WindowChrome.SetWindowChrome(
            this,
            new WindowChrome
            {
                CaptionHeight = TitleBarCaptionHeight,
                CornerRadius = default,
                GlassFrameThickness = new Thickness(0),
                ResizeBorderThickness = resizeBorder,
                UseAeroCaptionButtons = false
            });
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        nint hwnd = new WindowInteropHelper(this).Handle;
        _hwndSource = HwndSource.FromHwnd(hwnd);
        _hwndSource?.AddHook(WndProcHook);
    }

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        BorderThickness = WindowState == WindowState.Maximized ? new Thickness(0) : new Thickness(1);
        EnsureWindowChromeApplied();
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

    private nint WndProcHook(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == WmGetMinMaxInfo && lParam != nint.Zero)
        {
            ApplyWorkAreaMaxBounds(hwnd, lParam);
            handled = true;
        }

        return nint.Zero;
    }

    private void ApplyWorkAreaMaxBounds(nint hwnd, nint lParam)
    {
        nint monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        if (monitor == nint.Zero)
        {
            return;
        }

        MONITORINFO info = new() { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(monitor, ref info))
        {
            return;
        }

        MINMAXINFO mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
        RECT rcWork = info.rcWork;
        RECT rcMon = info.rcMonitor;

        mmi.ptMaxPosition.X = Math.Abs(rcWork.Left - rcMon.Left);
        mmi.ptMaxPosition.Y = Math.Abs(rcWork.Top - rcMon.Top);
        mmi.ptMaxSize.X = Math.Abs(rcWork.Right - rcWork.Left);
        mmi.ptMaxSize.Y = Math.Abs(rcWork.Bottom - rcWork.Top);

        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        if (MinWidth > 0 && !double.IsInfinity(MinWidth))
        {
            mmi.ptMinTrackSize.X = Math.Min(mmi.ptMaxSize.X, (int)Math.Ceiling(MinWidth * dpi.DpiScaleX));
        }

        if (MinHeight > 0 && !double.IsInfinity(MinHeight))
        {
            mmi.ptMinTrackSize.Y = Math.Min(mmi.ptMaxSize.Y, (int)Math.Ceiling(MinHeight * dpi.DpiScaleY));
        }

        Marshal.StructureToPtr(mmi, lParam, true);
    }
}
