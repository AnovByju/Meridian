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
    // The independent live base supplies most of the material. The sampled frame
    // adds the small optical correction rather than replacing what was already visible.
    private const double SidebarOpticalOpacity = 0.36;

    private bool CanShowLiveGlassBackdrop() =>
        OpticalGlassAllowed() &&
        ActiveTab is { Engine.State: { IsLoading: false, Uri.Scheme: "http" or "https" or "file" } } tab &&
        tab.Engine.Surface is FrameworkElement { IsLoaded: true, Visibility: Visibility.Visible,
            ActualWidth: >= 8, ActualHeight: >= 8 };

    private bool HasSidebarOpticalFrame => _sidebarVisibleOpticalFrame is not null;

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
