using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using EzCompany.App.Controls;
using EzCompany.App.Services;
using Xunit;

namespace EzCompany.Tests;

[CollectionDefinition("WpfUiSta")]
public sealed class WpfUiStaCollection;

[Collection("WpfUiSta")]
public sealed class AppearancePaletteTests
{
    [Fact]
    public void Build_WithDifferentAccentsAndTint_ProducesDifferentCardColors()
    {
        AppearancePalette red = AppearancePaletteBuilder.Build(new AppearanceSettings
        {
            IsDarkMode = true,
            AccentColorHex = "#C50F1F",
            CardTintStrength = 0.20
        });

        AppearancePalette blue = AppearancePaletteBuilder.Build(new AppearanceSettings
        {
            IsDarkMode = true,
            AccentColorHex = "#0078D4",
            CardTintStrength = 0.20
        });

        Assert.NotEqual(red.Card, blue.Card);
        Assert.True(red.Card.R > blue.Card.R);
        Assert.True(blue.Card.B > red.Card.B);
    }

    [Fact]
    public void Build_CardOpacity_ScalesCardAlpha()
    {
        AppearancePalette palette = AppearancePaletteBuilder.Build(new AppearanceSettings
        {
            CardOpacity = 0.60
        });

        Assert.InRange(palette.Card.A, (byte)152, (byte)154);
    }

    [Fact]
    public void Build_WindowOpacityWithNoneBackdrop_ScalesWindowSurfaceAlpha()
    {
        AppearancePalette palette = AppearancePaletteBuilder.Build(new AppearanceSettings
        {
            WindowOpacity = 0.50,
            BackdropType = "None"
        });

        Assert.InRange(palette.WindowSurface.A, (byte)126, (byte)129);
    }

    [Fact]
    public void Build_MicaBackdropAtZeroTransparency_IsFullyOpaque()
    {
        AppearancePalette palette = AppearancePaletteBuilder.Build(new AppearanceSettings
        {
            WindowOpacity = 1.00,
            BackdropType = "Mica"
        });

        Assert.Equal(255, palette.WindowSurface.A);
        Assert.Equal(255, palette.Panel.A);
    }

    [Fact]
    public void Build_ZeroTintInDarkMode_PreservesExactBaseCardRgb()
    {
        AppearancePalette palette = AppearancePaletteBuilder.Build(new AppearanceSettings
        {
            IsDarkMode = true,
            AccentColorHex = "#C50F1F",
            CardTintStrength = 0.00
        });

        Assert.Equal(Color.FromRgb(0x2A, 0x2D, 0x35).R, palette.Card.R);
        Assert.Equal(Color.FromRgb(0x2A, 0x2D, 0x35).G, palette.Card.G);
        Assert.Equal(Color.FromRgb(0x2A, 0x2D, 0x35).B, palette.Card.B);
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr64(nint hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern nint SendMessage(nint hWnd, uint msg, nint wParam, nint lParam);

    [Fact]
    public void EzFluentWindow_And_WindowTransparencyHelper_EnablePerPixelTransparencyAndTitleBarHitTest()
    {
        Exception? threadEx = null;
        string blurMaterial = string.Empty;
        string noneMaterial = string.Empty;
        Color compBg = default;
        bool usesPerPixel = false;
        bool allowsTransparency = false;
        WindowStyle winStyle = WindowStyle.SingleBorderWindow;
        Thickness glass = new(-99);
        Thickness resizeBorder = default;
        nint exStyle = 0;
        byte opaqueAlpha = 0;
        byte blurSurfaceAlpha = 0;
        byte noneSurfaceAlpha = 0;
        byte restoredAlpha = 0;
        int hitTitle = 0;
        int hitEdgeRight = 0;

        Thread sta = new(() =>
        {
            try
            {
                var window = new EzFluentWindow
                {
                    Width = 480,
                    Height = 320,
                    Left = 100,
                    Top = 100,
                    ShowInTaskbar = false,
                    ShowActivated = false
                };

                window.Resources.MergedDictionaries.Add(new Wpf.Ui.Markup.ThemesDictionary());
                window.Resources.MergedDictionaries.Add(new Wpf.Ui.Markup.ControlsDictionary());

                var grid = new System.Windows.Controls.Grid();
                grid.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = GridLength.Auto });
                grid.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                var titleBar = new Wpf.Ui.Controls.TitleBar { Title = "Probe" };
                System.Windows.Controls.Grid.SetRow(titleBar, 0);
                grid.Children.Add(titleBar);
                window.Content = grid;

                window.Show();
                allowsTransparency = window.AllowsTransparency;
                winStyle = window.WindowStyle;

                var frame = new System.Windows.Threading.DispatcherFrame();
                System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
                    System.Windows.Threading.DispatcherPriority.ApplicationIdle,
                    new Action(() => frame.Continue = false));
                System.Windows.Threading.Dispatcher.PushFrame(frame);

                AppearancePalette solidPalette = AppearancePaletteBuilder.Build(new AppearanceSettings
                {
                    IsDarkMode = true,
                    WindowOpacity = 1.00,
                    BackdropType = "Blur"
                });
                _ = WindowTransparencyHelper.Apply(window, solidPalette, "Blur", isDarkMode: true, forceOpaque: true);
                opaqueAlpha = ((SolidColorBrush)window.Background).Color.A;

                AppearancePalette blurPalette = AppearancePaletteBuilder.Build(new AppearanceSettings
                {
                    IsDarkMode = true,
                    AccentColorHex = "#C50F1F",
                    WindowOpacity = 0.40,
                    BackdropType = "Blur",
                    CardTintStrength = 0.25
                });
                blurMaterial = WindowTransparencyHelper.Apply(window, blurPalette, "Blur", isDarkMode: true);
                blurSurfaceAlpha = ((SolidColorBrush)window.Background).Color.A;

                nint hwnd = new WindowInteropHelper(window).Handle;
                HwndSource? hs = HwndSource.FromHwnd(hwnd);
                Assert.NotNull(hs?.CompositionTarget);
                compBg = hs!.CompositionTarget!.BackgroundColor;
                usesPerPixel = hs.CompositionTarget.UsesPerPixelOpacity;
                WindowChrome? chrome = WindowChrome.GetWindowChrome(window);
                glass = chrome?.GlassFrameThickness ?? new Thickness(-99);
                resizeBorder = chrome?.ResizeBorderThickness ?? default;
                exStyle = GetWindowLongPtr64(hwnd, -20);

                DpiScale dpi = VisualTreeHelper.GetDpi(window);
                int tx = (int)Math.Round((window.Left + 200) * dpi.DpiScaleX);
                int ty = (int)Math.Round((window.Top + 20) * dpi.DpiScaleY);
                int ex = (int)Math.Round((window.Left + window.Width - 2) * dpi.DpiScaleX);
                int ey = (int)Math.Round((window.Top + 160) * dpi.DpiScaleY);
                nint titlePt = (nint)((ty << 16) | (tx & 0xFFFF));
                nint edgePt = (nint)((ey << 16) | (ex & 0xFFFF));
                hitTitle = SendMessage(hwnd, 0x0084, nint.Zero, titlePt).ToInt32();
                hitEdgeRight = SendMessage(hwnd, 0x0084, nint.Zero, edgePt).ToInt32();

                AppearancePalette nonePalette = AppearancePaletteBuilder.Build(new AppearanceSettings
                {
                    IsDarkMode = true,
                    AccentColorHex = "#C50F1F",
                    WindowOpacity = 0.40,
                    BackdropType = "None"
                });
                noneMaterial = WindowTransparencyHelper.Apply(window, nonePalette, "None", isDarkMode: true);
                noneSurfaceAlpha = ((SolidColorBrush)window.Background).Color.A;

                _ = WindowTransparencyHelper.Apply(window, solidPalette, "None", isDarkMode: true, forceOpaque: true);
                restoredAlpha = ((SolidColorBrush)window.Background).Color.A;

                window.Close();
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
        });

        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        sta.Join();

        Assert.Null(threadEx);
        Assert.True(allowsTransparency);
        Assert.Equal(WindowStyle.None, winStyle);
        Assert.True(usesPerPixel);
        Assert.Equal(Colors.Transparent, compBg);
        Assert.Equal(new Thickness(0), glass);
        Assert.Equal(new Thickness(6), resizeBorder);
        Assert.NotEqual(0, exStyle & 0x00080000);
        Assert.Equal(255, opaqueAlpha);
        Assert.InRange(blurSurfaceAlpha, (byte)101, (byte)103);
        Assert.InRange(noneSurfaceAlpha, (byte)101, (byte)103);
        Assert.Equal(255, restoredAlpha);
        Assert.Equal(2, hitTitle);
        Assert.Equal(11, hitEdgeRight);
        Assert.Contains("Trong suốt", blurMaterial, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Trong suốt", noneMaterial, StringComparison.OrdinalIgnoreCase);
    }
}
