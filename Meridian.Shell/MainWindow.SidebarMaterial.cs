using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private Image? _sidebarVisibleOpticalFrame;
    private Image? _sidebarPendingOpticalFrame;
    private Image? _sidebarOutgoingOpticalFrame;
    private Storyboard? _sidebarOpticalBlend;
    // The opaque gradient blocks live text; the soft sample contributes only page color.
    private const double SidebarOpticalOpacity = 0.36;

    private bool HasSidebarOpticalFrame => _sidebarVisibleOpticalFrame is not null;

    internal async Task<bool> VerifyContinuousSidebarMaterialAsync()
    {
        var wasOpen = IsSidebarVisible;
        try
        {
            SetSidebarOpenWithMotion(true, animate: false);
            await Task.Delay(100);
            RootGrid.UpdateLayout();
            var position = SidebarOpticalHost.TransformToVisual(SidebarSurfaceRoot)
                .TransformPoint(new Windows.Foundation.Point(0, 0));
            return SidebarSurfaceRoot.ActualHeight > 50 && SidebarSurfaceRoot.ActualWidth > 50 &&
                Math.Abs(position.X) < 1 && Math.Abs(position.Y) < 1 &&
                Math.Abs(SidebarOpticalHost.ActualHeight - SidebarSurfaceRoot.ActualHeight) < 1 &&
                Math.Abs(SidebarOpticalHost.ActualWidth - SidebarSurfaceRoot.ActualWidth) < 1 &&
                !SidebarOpticalHost.IsHitTestVisible && SidebarFooterActions.Children.All(child => child is not Border);
        }
        finally { if (!wasOpen) SetSidebarOpenWithMotion(false, animate: false); }
    }

    internal async Task<bool> VerifySidebarFooterFitsForTestAsync()
    {
        var wasOpen = IsSidebarVisible;
        try
        {
            SetSidebarOpenWithMotion(true, animate: false);
            await Task.Delay(100);
            RootGrid.UpdateLayout();
            var footerBottom = SidebarFooterActions.TransformToVisual(SidebarSurfaceRoot)
                .TransformPoint(new Windows.Foundation.Point(0, SidebarFooterActions.ActualHeight)).Y;
            return SettingsButton.Content is StackPanel panel && panel.Children.Count == 2 &&
                ReferenceEquals(panel.Children[0], TitleBarLogo) && TitleBarLogo.ActualWidth >= 15 &&
                panel.Children[1] is TextBlock { Text: "Settings" } &&
                SidebarSurfaceRoot.ActualHeight - footerBottom >= 14 &&
                SidebarFooterActions.Children.All(child => child is not Border) &&
                FooterOpticalAlpha(0, 700) == 255 && FooterOpticalAlpha(700, 700) == 0 &&
                FooterOpticalAlpha(655, 700) is > 0 and < 255;
        }
        finally { if (!wasOpen) SetSidebarOpenWithMotion(false, animate: false); }
    }

    private static byte FooterOpticalAlpha(double y, double height)
    {
        var fade = Math.Min(96, height * .30);
        if (fade <= 0) return 0;
        var t = Math.Clamp((height - y) / fade, 0, 1);
        return (byte)Math.Round(255 * t * t * (3 - 2 * t));
    }

    private static void FadeSidebarOpticalFooter(byte[] pixels, int width, int height, double panelHeight)
    {
        for (var row = 0; row < height; row++)
        {
            var alpha = FooterOpticalAlpha((row + 0.5) * panelHeight / height, panelHeight);
            if (alpha == 255) continue;
            for (var col = 0; col < width; col++) pixels[(row * width + col) * 4 + 3] = alpha;
        }
    }

    private void PresentSidebarOpticalFrame(BitmapImage bitmap)
    {
        if (SidebarOpticalHost is not { } host) return;
        if (_sidebarPendingOpticalFrame is { } previousPending) host.Children.Remove(previousPending);
        var image = new Image { Stretch = Stretch.Fill, Opacity = 0, IsHitTestVisible = false };
        _sidebarPendingOpticalFrame = image;
        image.ImageOpened += (_, _) => RevealSidebarOpticalFrame(image);
        image.ImageFailed += (_, _) =>
        {
            if (!ReferenceEquals(_sidebarPendingOpticalFrame, image)) return;
            _sidebarPendingOpticalFrame = null;
            host.Children.Remove(image);
        };
        host.Children.Add(image);
        // Allow XAML to open and upload the snapshot without replacing the painted base.
        image.Source = bitmap;
        // SetSourceAsync already decoded this bitmap. Some WinUI builds never
        // raise ImageOpened a second time when an already-decoded source is
        // attached at zero opacity. Keep the permanent base in either case.
        _ = RevealDecodedSidebarFrameAsync(image, bitmap);
    }

    private async Task RevealDecodedSidebarFrameAsync(Image image, BitmapImage bitmap)
    {
        await Task.Delay(40);
        if (ReferenceEquals(_sidebarPendingOpticalFrame, image) &&
            bitmap.PixelWidth > 0 && bitmap.PixelHeight > 0)
            RevealSidebarOpticalFrame(image);
    }

    private void RevealSidebarOpticalFrame(Image image)
    {
        if (!ReferenceEquals(_sidebarPendingOpticalFrame, image)) return;
        SettleSidebarOpticalBlend();
        _sidebarPendingOpticalFrame = null;
        _sidebarOutgoingOpticalFrame = _sidebarVisibleOpticalFrame;
        _sidebarVisibleOpticalFrame = image;
        if (!IsSidebarVisible || !AllowsBrowserMotion())
        {
            SettleSidebarOpticalBlend();
            return;
        }

        var blend = new Storyboard();
        void Fade(FrameworkElement target, double from, double to)
        {
            var animation = new DoubleAnimation
            {
                From = from, To = to, Duration = new Duration(TimeSpan.FromMilliseconds(105)),
                EnableDependentAnimation = true
            };
            Storyboard.SetTarget(animation, target);
            Storyboard.SetTargetProperty(animation, "Opacity");
            blend.Children.Add(animation);
        }
        Fade(image, 0, SidebarOpticalOpacity);
        if (_sidebarOutgoingOpticalFrame is { } outgoing) Fade(outgoing, SidebarOpticalOpacity, 0);
        _sidebarOpticalBlend = blend;
        blend.Completed += (_, _) =>
        {
            if (ReferenceEquals(_sidebarOpticalBlend, blend)) SettleSidebarOpticalBlend();
        };
        try { blend.Begin(); }
        catch { SettleSidebarOpticalBlend(); }
    }

    private void SettleSidebarOpticalBlend()
    {
        _sidebarOpticalBlend?.Stop();
        _sidebarOpticalBlend = null;
        if (_sidebarVisibleOpticalFrame is { } frame) frame.Opacity = SidebarOpticalOpacity;
        if (_sidebarOutgoingOpticalFrame is { } outgoing) SidebarOpticalHost?.Children.Remove(outgoing);
        _sidebarOutgoingOpticalFrame = null;
    }

    private void ClearSidebarOpticalFrame()
    {
        _sidebarOpticalBlend?.Stop();
        _sidebarOpticalBlend = null;
        _sidebarPendingOpticalFrame = null;
        _sidebarVisibleOpticalFrame = null;
        _sidebarOutgoingOpticalFrame = null;
        SidebarOpticalHost?.Children.Clear();
    }

    private void OnSidebarOpticalThemeChanged(FrameworkElement sender, object args)
    {
        ++_opticalSidebarRevision;
        ClearSidebarOpticalFrame();
    }
}
