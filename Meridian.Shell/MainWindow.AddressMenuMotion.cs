using System.Collections.Specialized;
using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private const int AddressDismissMilliseconds = 119;
    private long _addressPixelsRevision;
    private long _addressExitStarted;
    private RenderTargetBitmap? _addressExitBitmap;
    private Canvas? _addressExitCanvas;
    private Border? _addressExitShell;
    private DispatcherTimer? _addressExitTimer;
    private double _addressExitX, _addressExitY, _addressExitWidth, _addressExitHeight;
    private CornerRadius _addressExitRadius;
    private float _addressOpeningOpacity = 0.72f;

    private void AddressRowsChangedForMotion(object? sender, NotifyCollectionChangedEventArgs args) =>
        QueueAddressExitSnapshot();

    private async void QueueAddressExitSnapshot()
    {
        var revision = ++_addressPixelsRevision;
        _addressExitBitmap = null;
        if (_addressRevealTarget is not Border panel || _opticalPopup?.IsOpen != true ||
            panel.ActualWidth < 10 || panel.ActualHeight < 10 || !AllowsBrowserMotion()) return;
        var bounds = GetAddressMenuBounds();
        _addressExitX = bounds.X; _addressExitY = bounds.Y;
        _addressExitWidth = panel.ActualWidth; _addressExitHeight = panel.ActualHeight;
        _addressExitRadius = panel.CornerRadius;

        try
        {
            // Debounce while typing; this snapshot is only a compositor handoff.
            // It never replaces the live list and never leaves this window.
            await Task.Delay(152);
            if (revision != _addressPixelsRevision || !ReferenceEquals(panel, _addressRevealTarget) ||
                _opticalPopup?.IsOpen != true) return;
            var bitmap = new RenderTargetBitmap();
            var scale = Math.Min(1, 850 / Math.Max(panel.ActualWidth, panel.ActualHeight));
            await bitmap.RenderAsync(panel, Math.Max(1, (int)Math.Round(panel.ActualWidth * scale)),
                Math.Max(1, (int)Math.Round(panel.ActualHeight * scale)));
            if (revision == _addressPixelsRevision && ReferenceEquals(panel, _addressRevealTarget) &&
                _opticalPopup?.IsOpen == true && bitmap.PixelWidth > 0 && bitmap.PixelHeight > 0)
                _addressExitBitmap = bitmap;
        }
        catch { /* A glass rim is used if the compositor cannot snapshot the native popup. */ }
    }

    private void ShowAddressExitFrame()
    {
        if (!AllowsBrowserMotion() || RootGrid.XamlRoot is null || _addressExitWidth < 10 || _addressExitHeight < 10) return;
        var bitmap = _addressExitBitmap;
        CancelAddressExitFrame();
        try
        {
            if (_addressExitCanvas is null)
            {
                _addressExitCanvas = new Canvas { IsHitTestVisible = false };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetAccessibilityView(_addressExitCanvas,
                    Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
                Grid.SetRowSpan(_addressExitCanvas, Math.Max(1, RootGrid.RowDefinitions.Count));
                RootGrid.Children.Add(_addressExitCanvas);
            }
            var shell = _addressExitShell = new Border
            {
                IsHitTestVisible = false, Width = _addressExitWidth, Height = _addressExitHeight
            };
            ApplyAddressMenuMaterial(shell);
            shell.CornerRadius = _addressExitRadius;
            if (bitmap is not null)
                shell.Background = new ImageBrush { ImageSource = bitmap, Stretch = Stretch.Fill };
            Canvas.SetLeft(shell, _addressExitX);
            Canvas.SetTop(shell, _addressExitY);
            _addressExitCanvas.Children.Add(shell);
            var visual = ElementCompositionPreview.GetElementVisual(shell);
            visual.CenterPoint = new Vector3((float)_addressExitWidth / 2, 0, 0);
            var comp = visual.Compositor;
            var fade = comp.CreateScalarKeyFrameAnimation();
            fade.Target = "Opacity";
            fade.Duration = TimeSpan.FromMilliseconds(AddressDismissMilliseconds);
            fade.InsertKeyFrame(0, bitmap is null ? .68f : .92f);
            fade.InsertKeyFrame(1, 0, MotionTokens.ChromeEase(comp));
            var scale = comp.CreateVector3KeyFrameAnimation();
            scale.Target = "Scale";
            scale.Duration = fade.Duration;
            scale.InsertKeyFrame(0, Vector3.One);
            scale.InsertKeyFrame(1, new Vector3(1, .94f, 1), MotionTokens.ChromeEase(comp));
            var group = comp.CreateAnimationGroup();
            group.Add(fade); group.Add(scale);
            _addressExitStarted = Environment.TickCount64;
            visual.StartAnimationGroup(group);
            if (_addressExitTimer is null)
            {
                _addressExitTimer = new DispatcherTimer();
                _addressExitTimer.Tick += (_, _) =>
                {
                    if (Environment.TickCount64 - _addressExitStarted >= AddressDismissMilliseconds)
                        CancelAddressExitFrame();
                };
            }
            _addressExitTimer.Interval = TimeSpan.FromMilliseconds(AddressDismissMilliseconds + 12);
            _addressExitTimer.Start();
        }
        catch { CancelAddressExitFrame(); }
    }

    private void CancelAddressExitFrame()
    {
        _addressExitTimer?.Stop();
        if (_addressExitShell is { } shell)
        {
            _addressExitCanvas?.Children.Remove(shell);
            _addressExitShell = null;
        }
    }

    private void PrepareAddressRevealReversal()
    {
        _addressOpeningOpacity = _addressExitShell is null ? .72f :
            Math.Clamp(1f - (Environment.TickCount64 - _addressExitStarted) / (float)AddressDismissMilliseconds,
                .45f, .96f);
        CancelAddressExitFrame();
        _addressExitBitmap = null;
        ++_addressPixelsRevision;
    }
}
