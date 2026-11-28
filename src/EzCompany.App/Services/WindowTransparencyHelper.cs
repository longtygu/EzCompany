using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using Microsoft.Win32;

namespace EzCompany.App.Services;

/// <summary>
/// Applies true per-pixel alpha transparency cleanly across Windows 10 and Windows 11,
/// with optional DWM blur/acrylic composition when enabled in Windows Personalization settings.
/// </summary>
public static class WindowTransparencyHelper
{
    private const int GwlExStyle = -20;
    private const nint WsExLayered = 0x00080000;

    private const int DwmwaUseImmersiveDarkModeBefore20H1 = 19;
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaSystemBackdropType = 38;
    private const int DwmwaMicaEffect = 1029;

    private const int DwmsbtNone = 1;
    private const int DwmsbtMainWindow = 2;      // Mica
    private const int DwmsbtTransientWindow = 3; // Acrylic
    private const int DwmsbtTabbedWindow = 4;    // Mica Alt (Tabbed)

    private const int WcaAccentPolicy = 19;
    private const int AccentDisabled = 0;
    private const int AccentEnableBlurBehind = 3;
    private const int AccentEnableAcrylicBlurBehind = 4;

    [StructLayout(LayoutKind.Sequential)]
    private struct MARGINS
    {
        public int cxLeftWidth;
        public int cxRightWidth;
        public int cyTopHeight;
        public int cyBottomHeight;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AccentPolicy
    {
        public int AccentState;
        public int AccentFlags;
        public uint GradientColor;
        public int AnimationId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowCompositionAttributeData
    {
        public int Attribute;
        public nint Data;
        public int SizeOfData;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(nint hWnd, ref MARGINS pMarInset);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

    [DllImport("user32.dll")]
    private static extern int SetWindowCompositionAttribute(nint hwnd, ref WindowCompositionAttributeData data);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern nint GetWindowLongPtr64(nint hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern nint SetWindowLongPtr64(nint hWnd, int nIndex, nint dwNewLong);

    public static int OsBuild => Environment.OSVersion.Version.Build;
    public static bool IsWindows11OrGreater => OsBuild >= 22000;
    public static bool SupportsSystemBackdropAttribute => OsBuild >= 22621;
    public static bool SupportsAcrylicAccent => OsBuild >= 17134;

    public static bool IsWindowsTransparencyEffectsEnabled()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            object? value = key?.GetValue("EnableTransparency");
            if (value is int intVal)
            {
                return intVal != 0;
            }
        }
        catch
        {
        }

        return true;
    }

    public static string Apply(
        Window window,
        AppearancePalette palette,
        string backdropType,
        bool isDarkMode,
        bool forceOpaque = false)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(palette);

        string requested = NormalizeBackdropName(backdropType);
        string normalizedBackdrop = forceOpaque ? "None" : requested;
        Color s = palette.WindowSurface;
        Color solidSurface = Color.FromRgb(s.R, s.G, s.B);
        int transparencyPct = forceOpaque
            ? 0
            : Math.Clamp((int)Math.Round((1.0 - s.A / 255.0) * 100.0), 0, 70);

        window.Background = new SolidColorBrush(forceOpaque ? solidSurface : s);
        EnsurePerPixelChrome(window);

        bool isPerPixel = window.AllowsTransparency;
        bool winTransparencyOn = IsWindowsTransparencyEffectsEnabled();
        string description = DescribeEffectiveMaterial(requested, normalizedBackdrop, forceOpaque, transparencyPct, winTransparencyOn);

        nint hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == nint.Zero)
        {
            void OnSourceInitialized(object? sender, EventArgs args)
            {
                window.SourceInitialized -= OnSourceInitialized;
                nint readyHwnd = new WindowInteropHelper(window).Handle;
                if (readyHwnd != nint.Zero)
                {
                    ApplyNative(readyHwnd, palette, normalizedBackdrop, isDarkMode, forceOpaque, solidSurface, isPerPixel);
                }
            }

            window.SourceInitialized += OnSourceInitialized;
            return description;
        }

        ApplyNative(hwnd, palette, normalizedBackdrop, isDarkMode, forceOpaque, solidSurface, isPerPixel);
        return description;
    }

    public static void EnsurePerPixelChrome(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        if (!window.AllowsTransparency)
        {
            EnsureExtendedFrameChrome(window);
            return;
        }

        WindowChrome? existing = WindowChrome.GetWindowChrome(window);
        Thickness targetGlass = new(0);
        Thickness resizeBorder = (window.WindowState != WindowState.Maximized &&
                                  (window.ResizeMode == ResizeMode.CanResize || window.ResizeMode == ResizeMode.CanResizeWithGrip))
            ? new Thickness(6)
            : default;

        if (existing is not null &&
            existing.GlassFrameThickness == targetGlass &&
            existing.ResizeBorderThickness == resizeBorder &&
            existing.CaptionHeight == 0)
        {
            return;
        }

        WindowChrome.SetWindowChrome(
            window,
            new WindowChrome
            {
                CaptionHeight = 0,
                CornerRadius = default,
                GlassFrameThickness = targetGlass,
                ResizeBorderThickness = resizeBorder,
                UseAeroCaptionButtons = false
            });
    }

    public static void EnsureExtendedFrameChrome(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        if (window.AllowsTransparency)
        {
            EnsurePerPixelChrome(window);
            return;
        }

        WindowChrome? existing = WindowChrome.GetWindowChrome(window);
        Thickness targetGlass = new(-1);
        if (existing is not null && existing.GlassFrameThickness == targetGlass)
        {
            return;
        }

        Thickness resizeBorder = (window.ResizeMode == ResizeMode.CanResize || window.ResizeMode == ResizeMode.CanResizeWithGrip)
            ? new Thickness(4)
            : default;

        WindowChrome.SetWindowChrome(
            window,
            new WindowChrome
            {
                CaptionHeight = 0,
                CornerRadius = default,
                GlassFrameThickness = targetGlass,
                ResizeBorderThickness = resizeBorder,
                UseAeroCaptionButtons = false
            });
    }

    private static void ApplyNative(
        nint hwnd,
        AppearancePalette palette,
        string normalizedBackdrop,
        bool isDarkMode,
        bool forceOpaque,
        Color solidSurface,
        bool isPerPixel)
    {
        if (isPerPixel)
        {
            try
            {
                HwndSource? source = HwndSource.FromHwnd(hwnd);
                if (source?.CompositionTarget is not null)
                {
                    source.CompositionTarget.BackgroundColor = Colors.Transparent;
                }
            }
            catch
            {
            }

            ApplyDarkModeFrame(hwnd, isDarkMode);
            ApplyPerPixelAccent(hwnd, palette, forceOpaque ? "None" : normalizedBackdrop);
            return;
        }

        try
        {
            MARGINS margins = new()
            {
                cxLeftWidth = -1,
                cxRightWidth = -1,
                cyTopHeight = -1,
                cyBottomHeight = -1
            };
            _ = DwmExtendFrameIntoClientArea(hwnd, ref margins);
        }
        catch
        {
        }

        try
        {
            HwndSource? source = HwndSource.FromHwnd(hwnd);
            if (source?.CompositionTarget is not null)
            {
                source.CompositionTarget.BackgroundColor = forceOpaque ? solidSurface : Colors.Transparent;
            }
        }
        catch
        {
        }

        ClearLayeredStyleIfPresent(hwnd);
        ApplyDarkModeFrame(hwnd, isDarkMode);
        ApplyMaterial(hwnd, palette, forceOpaque ? "None" : normalizedBackdrop);
    }

    private static void ApplyPerPixelAccent(nint hwnd, AppearancePalette palette, string normalizedBackdrop)
    {
        if (string.Equals(normalizedBackdrop, "None", StringComparison.OrdinalIgnoreCase) ||
            !IsWindowsTransparencyEffectsEnabled())
        {
            SetAccentPolicy(hwnd, AccentDisabled, 0);
            return;
        }

        if (string.Equals(normalizedBackdrop, "Acrylic", StringComparison.OrdinalIgnoreCase) && SupportsAcrylicAccent)
        {
            Color surface = palette.WindowSurface;
            uint abgr = (0x01u << 24)
                | ((uint)surface.B << 16)
                | ((uint)surface.G << 8)
                | surface.R;
            SetAccentPolicy(hwnd, AccentEnableAcrylicBlurBehind, abgr);
            return;
        }

        SetAccentPolicy(hwnd, AccentEnableBlurBehind, 0);
    }

    private static void ClearLayeredStyleIfPresent(nint hwnd)
    {
        try
        {
            nint style = GetWindowLongPtr64(hwnd, GwlExStyle);
            if ((style & WsExLayered) != 0)
            {
                _ = SetWindowLongPtr64(hwnd, GwlExStyle, style & ~WsExLayered);
            }
        }
        catch
        {
        }
    }

    private static void ApplyDarkModeFrame(nint hwnd, bool isDarkMode)
    {
        if (OsBuild < 17763)
        {
            return;
        }

        int attr = OsBuild >= 18985 ? DwmwaUseImmersiveDarkMode : DwmwaUseImmersiveDarkModeBefore20H1;
        SetDwmIntAttribute(hwnd, attr, isDarkMode ? 1 : 0);
    }

    private static void ApplyMaterial(nint hwnd, AppearancePalette palette, string normalizedBackdrop)
    {
        if (string.Equals(normalizedBackdrop, "None", StringComparison.OrdinalIgnoreCase))
        {
            SetAccentPolicy(hwnd, AccentDisabled, 0);
            if (SupportsSystemBackdropAttribute)
            {
                SetDwmIntAttribute(hwnd, DwmwaSystemBackdropType, DwmsbtNone);
            }
            else if (IsWindows11OrGreater)
            {
                SetDwmIntAttribute(hwnd, DwmwaMicaEffect, 0);
            }

            return;
        }

        if (SupportsSystemBackdropAttribute)
        {
            switch (normalizedBackdrop)
            {
                case "Mica":
                    SetAccentPolicy(hwnd, AccentDisabled, 0);
                    SetDwmIntAttribute(hwnd, DwmwaSystemBackdropType, DwmsbtMainWindow);
                    break;
                case "Acrylic":
                    SetAccentPolicy(hwnd, AccentDisabled, 0);
                    SetDwmIntAttribute(hwnd, DwmwaSystemBackdropType, DwmsbtTransientWindow);
                    break;
                case "Tabbed":
                    SetAccentPolicy(hwnd, AccentDisabled, 0);
                    SetDwmIntAttribute(hwnd, DwmwaSystemBackdropType, DwmsbtTabbedWindow);
                    break;
                default: // Blur
                    SetDwmIntAttribute(hwnd, DwmwaSystemBackdropType, DwmsbtNone);
                    SetAccentPolicy(hwnd, AccentEnableBlurBehind, 0);
                    break;
            }

            return;
        }

        if (IsWindows11OrGreater && string.Equals(normalizedBackdrop, "Mica", StringComparison.OrdinalIgnoreCase))
        {
            SetAccentPolicy(hwnd, AccentDisabled, 0);
            SetDwmIntAttribute(hwnd, DwmwaMicaEffect, 1);
            return;
        }

        if (IsWindows11OrGreater)
        {
            SetDwmIntAttribute(hwnd, DwmwaMicaEffect, 0);
        }

        if (string.Equals(normalizedBackdrop, "Acrylic", StringComparison.OrdinalIgnoreCase) && SupportsAcrylicAccent)
        {
            Color surface = palette.WindowSurface;
            uint abgr = (0x10u << 24)
                | ((uint)surface.B << 16)
                | ((uint)surface.G << 8)
                | surface.R;
            SetAccentPolicy(hwnd, AccentEnableAcrylicBlurBehind, abgr);
            return;
        }

        SetAccentPolicy(hwnd, AccentEnableBlurBehind, 0);
    }

    private static void SetDwmIntAttribute(nint hwnd, int attribute, int value)
    {
        try
        {
            int v = value;
            _ = DwmSetWindowAttribute(hwnd, attribute, ref v, sizeof(int));
        }
        catch
        {
        }
    }

    private static void SetAccentPolicy(nint hwnd, int accentState, uint gradientColor)
    {
        nint accentPtr = nint.Zero;
        try
        {
            AccentPolicy policy = new()
            {
                AccentState = accentState,
                AccentFlags = accentState == AccentDisabled ? 0 : 2,
                GradientColor = gradientColor,
                AnimationId = 0
            };

            int size = Marshal.SizeOf<AccentPolicy>();
            accentPtr = Marshal.AllocHGlobal(size);
            Marshal.StructureToPtr(policy, accentPtr, false);

            WindowCompositionAttributeData data = new()
            {
                Attribute = WcaAccentPolicy,
                SizeOfData = size,
                Data = accentPtr
            };

            _ = SetWindowCompositionAttribute(hwnd, ref data);
        }
        catch
        {
        }
        finally
        {
            if (accentPtr != nint.Zero)
            {
                Marshal.FreeHGlobal(accentPtr);
            }
        }
    }

    private static string NormalizeBackdropName(string? backdropType)
    {
        if (string.Equals(backdropType, "Blur", StringComparison.OrdinalIgnoreCase)) return "Blur";
        if (string.Equals(backdropType, "Acrylic", StringComparison.OrdinalIgnoreCase)) return "Acrylic";
        if (string.Equals(backdropType, "Mica", StringComparison.OrdinalIgnoreCase)) return "Mica";
        if (string.Equals(backdropType, "Tabbed", StringComparison.OrdinalIgnoreCase)) return "Tabbed";
        return "None";
    }

    private static string DescribeEffectiveMaterial(
        string requested,
        string normalizedBackdrop,
        bool forceOpaque,
        int transparencyPct,
        bool winTransparencyOn)
    {
        if (forceOpaque)
        {
            return $"Đặc 100% (0% trong suốt{(requested != "None" ? $" — tạm tắt hiệu ứng {requested}" : string.Empty)}) — Windows build {OsBuild}";
        }

        if (string.Equals(normalizedBackdrop, "None", StringComparison.OrdinalIgnoreCase))
        {
            return $"Trong suốt kính thuần ({transparencyPct}% trong suốt) — Windows build {OsBuild}";
        }

        if (!winTransparencyOn)
        {
            return $"Trong suốt kính thuần ({transparencyPct}% — Windows đang tắt 'Transparency effects' nên tạm không làm mờ {normalizedBackdrop}) — Windows build {OsBuild}";
        }

        string label = normalizedBackdrop switch
        {
            "Acrylic" when SupportsAcrylicAccent => "Acrylic",
            "Mica" => IsWindows11OrGreater ? "Mica / Kính mờ" : "Mica → Kính mờ",
            "Tabbed" => IsWindows11OrGreater ? "Mica Alt / Kính mờ" : "Mica Alt → Kính mờ",
            _ => "Kính mờ (Blur)"
        };

        return $"{label} + Trong suốt {transparencyPct}% — Windows build {OsBuild}";
    }
}
