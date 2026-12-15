using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Animation;

namespace Meridian.Shell;

/// <summary>Only opacity moves. The Desk's native click geometry never changes.</summary>
internal sealed class VaultHostMotion(FrameworkElement host)
{
    private Storyboard? _storyboard;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _settle;
    private long _revision;

    internal void Show(bool animate)
    {
        var from = host.Visibility == Visibility.Visible ? Math.Clamp(host.Opacity, .25, 1) : .90;
        Cancel();
        host.Visibility = Visibility.Visible;
        host.IsHitTestVisible = true;
        SetOpacity(from, 1, animate ? 155 : 0, () => host.Opacity = 1);
    }

    internal void Hide(bool animate)
    {
        var from = host.Opacity;
        Cancel();
        host.IsHitTestVisible = false;
        SetOpacity(from, 0, animate ? 110 : 0, () =>
        {
            host.Visibility = Visibility.Collapsed;
            host.Opacity = 1;
        });
    }

    internal void Cancel()
    {
        ++_revision;
        _settle?.Stop();
        _settle = null;
        var previous = _storyboard;
        _storyboard = null;
        previous?.Stop();
    }

    private void SetOpacity(double from, double to, int milliseconds, Action settled)
    {
        if (milliseconds == 0 || host.XamlRoot is null || Math.Abs(from - to) < .01)
        {
            settled();
            return;
        }
        var revision = _revision;
        var storyboard = new Storyboard();
        var fade = new DoubleAnimation
        {
            From = from, To = to, Duration = new Duration(TimeSpan.FromMilliseconds(milliseconds)),
            EnableDependentAnimation = true, EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(fade, host);
        Storyboard.SetTargetProperty(fade, "Opacity");
        storyboard.Children.Add(fade);
        void Settle()
        {
            if (_revision != revision || !ReferenceEquals(_storyboard, storyboard)) return;
            _storyboard = null;
            _settle?.Stop();
            _settle = null;
            storyboard.Stop();
            settled();
        }
        storyboard.Completed += (_, _) => Settle();
        try
        {
            host.Opacity = from;
            _storyboard = storyboard;
            storyboard.Begin();
            if (ReferenceEquals(_storyboard, storyboard))
            {
                _settle = host.DispatcherQueue.CreateTimer();
                _settle.IsRepeating = false;
                _settle.Interval = TimeSpan.FromMilliseconds(milliseconds + 70);
                _settle.Tick += (_, _) => Settle();
                _settle.Start();
            }
        }
        catch (Exception)
        {
            Cancel();
            settled();
        }
    }
}
