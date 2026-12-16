using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private const int AddressDismissMilliseconds = 119;
    private long _addressExitStarted;
    private Canvas? _addressExitCanvas;
    private Border? _addressExitShell;
    private DispatcherTimer? _addressExitTimer;
    private double _addressExitX, _addressExitY, _addressExitWidth, _addressExitHeight;
    private CornerRadius _addressExitRadius;
    private float _addressOpeningOpacity = 0.90f;

    private void RememberAddressExitGeometry()
    {
        if (_addressRevealTarget is not Border panel || _opticalPopup?.IsOpen != true ||
            panel.ActualWidth < 10 || panel.ActualHeight < 10 || !AllowsBrowserMotion()) return;
        var bounds = GetAddressMenuBounds();
        _addressExitX = bounds.X; _addressExitY = bounds.Y;
        _addressExitWidth = panel.ActualWidth; _addressExitHeight = panel.ActualHeight;
        _addressExitRadius = panel.CornerRadius;
    }

    private void ShowAddressExitFrame()
    {
        if (!AllowsBrowserMotion() || RootGrid.XamlRoot is null || _addressExitWidth < 10 || _addressExitHeight < 10) return;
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
            Canvas.SetLeft(shell, _addressExitX);
            Canvas.SetTop(shell, _addressExitY);
            _addressExitCanvas.Children.Add(shell);
            var visual = ElementCompositionPreview.GetElementVisual(shell);
            visual.CenterPoint = new Vector3((float)_addressExitWidth / 2, 0, 0);
            var comp = visual.Compositor;
            var fade = comp.CreateScalarKeyFrameAnimation();
            fade.Target = "Opacity";
            fade.Duration = TimeSpan.FromMilliseconds(AddressDismissMilliseconds);
            fade.InsertKeyFrame(0, .74f);
            fade.InsertKeyFrame(1, 0, MotionTokens.ChromeExitEase(comp));
            var scale = comp.CreateVector3KeyFrameAnimation();
            scale.Target = "Scale";
            scale.Duration = fade.Duration;
            scale.InsertKeyFrame(0, Vector3.One);
            scale.InsertKeyFrame(1, new Vector3(1, .985f, 1), MotionTokens.ChromeExitEase(comp));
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
        _addressOpeningOpacity = _addressExitShell is null ? .90f :
            Math.Clamp(1f - (Environment.TickCount64 - _addressExitStarted) / (float)AddressDismissMilliseconds,
                .86f, .98f);
        CancelAddressExitFrame();
        _addressExitWidth = _addressExitHeight = 0;
    }
}
