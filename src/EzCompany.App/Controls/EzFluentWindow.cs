using System.Windows;
using EzCompany.App.Services;
using EzCompany.Core.Ui;

namespace EzCompany.App.Controls;

/// <summary>
/// App-level frameless per-pixel alpha window extending <see cref="EzFluentWindowBase"/>
/// with <see cref="WindowTransparencyHelper"/> material &amp; DWM chrome synchronization.
/// </summary>
public class EzFluentWindow : EzFluentWindowBase
{
    public EzFluentWindow()
    {
        WindowTransparencyHelper.EnsurePerPixelChrome(this);
    }

    protected override void EnsureWindowChromeApplied() =>
        WindowTransparencyHelper.EnsurePerPixelChrome(this);
}
