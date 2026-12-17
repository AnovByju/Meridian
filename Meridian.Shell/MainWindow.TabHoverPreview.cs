using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.UI;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private static readonly TimeSpan TabHoverDelay = TimeSpan.FromMilliseconds(600);
    private static readonly TimeSpan TabHoverRevealDuration = TimeSpan.FromMilliseconds(115);
    private double _tabHoverRevealHeight;
    private Point? _tabHoverPointer;
    private readonly ConditionalWeakTable<FrameworkElement, object> _tabHoverTargets = new();
    private Popup? _tabHoverPopup;
    private FrameworkElement? _tabHoverAnchor;
    private BrowserTab? _tabHoverTarget;
    private long _tabHoverGeneration;
    private long _tabHoverBlockedUntil;
    private bool _checkingTabHoverPreview;
    private Border? _tabHoverCard;
    private Border? _tabHoverFooter;
    private Image? _tabHoverImage;
    private FontIcon? _tabHoverPlaceholder;
    private Grid? _tabHoverThumbnail;
    private TextBlock? _tabHoverTitle;

    private void AttachTabHoverPreview(FrameworkElement anchor)
    {
        if (_tabHoverTargets.TryGetValue(anchor, out _)) return;
        _tabHoverTargets.Add(anchor, new object());
        anchor.AddHandler(UIElement.PointerEnteredEvent, new PointerEventHandler(OnTabHoverPreviewPointer), true);
        anchor.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(OnTabHoverPreviewPointer), true);
        anchor.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) =>
        {
            _tabHoverBlockedUntil = Environment.TickCount64 + 450;
            DismissTabHoverPreview();
        }), true);
        anchor.PointerExited += (_, _) => { if (ReferenceEquals(_tabHoverAnchor, anchor)) DismissTabHoverPreview(); };
        anchor.PointerCanceled += (_, _) => { if (ReferenceEquals(_tabHoverAnchor, anchor)) DismissTabHoverPreview(); };
        anchor.Unloaded += (_, _) => { if (ReferenceEquals(_tabHoverAnchor, anchor)) DismissTabHoverPreview(); };
    }

    private void OnTabHoverPreviewPointer(object sender, PointerRoutedEventArgs args)
    {
        if (args.Pointer.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Mouse ||
            sender is not FrameworkElement { Tag: BrowserTab tab } anchor) return;
        var point = args.GetCurrentPoint(anchor);
        if (point.Position.X < 0 || point.Position.Y < 0 || point.Position.X >= anchor.ActualWidth ||
            point.Position.Y >= anchor.ActualHeight || point.Properties.IsLeftButtonPressed ||
            point.Properties.IsRightButtonPressed || point.Properties.IsMiddleButtonPressed ||
            Environment.TickCount64 < _tabHoverBlockedUntil) return;
        for (var source = args.OriginalSource as DependencyObject; source is not null && !ReferenceEquals(source, anchor);
             source = VisualTreeHelper.GetParent(source))
            if (source is ButtonBase)
            {
                if (ReferenceEquals(_tabHoverAnchor, anchor)) DismissTabHoverPreview();
                return;
            }
        QueueTabHoverPreview(anchor, tab, args.GetCurrentPoint(RootGrid).Position);
    }

    private bool CanShowTabHoverPreview(FrameworkElement anchor, BrowserTab tab) =>
        (_isWindowActive || _checkingTabHoverPreview) && !IsTabOverviewOpen && !AddressBar.IsSuggestionListOpen && !DownloadsFlyout.IsOpen &&
        _activeTabContextMenu?.Flyout.IsOpen != true && anchor.IsLoaded && anchor.XamlRoot == RootGrid.XamlRoot &&
        ReferenceEquals(anchor.Tag, tab) && Tabs.Contains(tab);

    private void QueueTabHoverPreview(FrameworkElement anchor, BrowserTab tab, Point? pointer = null)
    {
        if (!CanShowTabHoverPreview(anchor, tab)) return;
        if (ReferenceEquals(_tabHoverAnchor, anchor) && ReferenceEquals(_tabHoverTarget, tab))
        {
            if (_tabHoverPopup?.IsOpen != true && pointer.HasValue) _tabHoverPointer = pointer;
            return;
        }
        DismissTabHoverPreview();
        _tabHoverAnchor = anchor;
        _tabHoverTarget = tab;
        _tabHoverPointer = pointer;
        _ = ShowTabHoverPreviewAsync(anchor, tab, ++_tabHoverGeneration);
    }

    private async Task ShowTabHoverPreviewAsync(FrameworkElement anchor, BrowserTab tab, long generation)
    {
        bool Current() => generation == _tabHoverGeneration && CanShowTabHoverPreview(anchor, tab);
        try
        {
            await Task.Delay(TabHoverDelay);
            if (!Current()) return;
            var bounds = anchor.TransformToVisual(RootGrid)
                .TransformBounds(new Rect(0, 0, anchor.ActualWidth, anchor.ActualHeight));
            var viewportWidth = RootGrid.ActualWidth;
            var viewportHeight = RootGrid.ActualHeight;
            if (viewportWidth < 156 || viewportHeight < 136) return;
            var width = Math.Min(292, viewportWidth - 16);
            var height = Math.Min(width * .66, viewportHeight - 62);
            var footprint = height + 36;
            var pointer = _tabHoverPointer ?? new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
            double x = _appliedVerticalTabs && bounds.Right + width + 10 <= viewportWidth
                ? bounds.Right + 7 : pointer.X - width / 2;
            double y = _appliedVerticalTabs ? pointer.Y : Math.Max(bounds.Bottom + 4, pointer.Y + 8);
            if (!_appliedVerticalTabs && y + footprint + 7 > viewportHeight && bounds.Top >= footprint + 7)
                y = bounds.Top - footprint - 5;
            x = Math.Clamp(x, 7, Math.Max(7, viewportWidth - width - 7));
            y = Math.Clamp(y, 7, Math.Max(7, viewportHeight - footprint - 7));

            EnsureTabHoverPreview();
            var dark = RootGrid.ActualTheme == ElementTheme.Dark;
            _tabHoverCard!.Width = width;
            _tabHoverCard.BorderBrush = _isHighContrast
                ? (Brush)Application.Current.Resources["SystemControlForegroundBaseHighBrush"] : GlassSurface.CreatePanelRim(dark);
            _tabHoverThumbnail!.Height = height;
            _tabHoverThumbnail.Background = new SolidColorBrush(dark
                ? Color.FromArgb(255, 40, 48, 63) : Color.FromArgb(255, 223, 232, 244));
            _tabHoverFooter!.Background = _isHighContrast
                ? (Brush)Application.Current.Resources["ApplicationPageBackgroundThemeBrush"]
                : new SolidColorBrush(dark ? Color.FromArgb(255, 24, 30, 40) : Color.FromArgb(255, 246, 249, 253));
            _tabHoverTitle!.Text = string.IsNullOrWhiteSpace(tab.Title) ? "New Tab" : tab.Title;
            _tabHoverTitle.Foreground = _isHighContrast
                ? (Brush)Application.Current.Resources["SystemControlForegroundBaseHighBrush"]
                : new SolidColorBrush(dark ? Microsoft.UI.Colors.White : Color.FromArgb(255, 30, 43, 62));
            var uri = tab.Engine.State.Uri;
            var bitmap = tab.OverviewPreviewUri == uri ? tab.PreviewImage : null;
            SetTabHoverImage(bitmap);
            _tabHoverPopup!.HorizontalOffset = x;
            _tabHoverPopup.VerticalOffset = y;
            _tabHoverRevealHeight = footprint;
            // Reveal from the top edge without moving the thumbnail or title.
            if (AllowsBrowserMotion())
                StartAnchoredPopupSqueeze(_tabHoverCard, width, width / 2, TabHoverRevealDuration,
                    open: true, revealHeight: _tabHoverRevealHeight);
            _tabHoverPopup.IsOpen = true;
            if (bitmap is not null || uri is null || tab.IsSuspended || tab.Engine.State.IsLoading) return;

            // Reuse the existing, in-memory WebView thumbnail path. It never captures
            // the desktop and never activates a background tab to take a preview.
            bitmap = await CaptureOverviewThumbnailAsync(tab, stageBackground: !ReferenceEquals(tab, ActiveTab),
                stillNeeded: Current);
            if (Current() && _tabHoverPopup.IsOpen && tab.Engine.State.Uri == uri) SetTabHoverImage(bitmap);
        }
        catch (Exception ex)
        {
            if (generation == _tabHoverGeneration) DismissTabHoverPreview();
            Diagnostics.Log("INFO", $"Tab hover preview unavailable ({ex.GetType().Name}).");
        }
    }

    private void EnsureTabHoverPreview()
    {
        if (_tabHoverPopup is not null) return;
        _tabHoverPlaceholder = new FontIcon { Glyph = "\uE774", FontSize = 24, Opacity = .58,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        _tabHoverImage = new Image { Stretch = Stretch.UniformToFill };
        _tabHoverThumbnail = new Grid();
        _tabHoverThumbnail.Children.Add(_tabHoverPlaceholder);
        _tabHoverThumbnail.Children.Add(_tabHoverImage);
        _tabHoverTitle = new TextBlock { FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1, VerticalAlignment = VerticalAlignment.Center };
        _tabHoverFooter = new Border { Height = 35, Padding = new Thickness(12, 0, 12, 0), Child = _tabHoverTitle };
        var content = new StackPanel();
        content.Children.Add(_tabHoverThumbnail);
        content.Children.Add(_tabHoverFooter);
        _tabHoverCard = new Border { Child = content, CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1), IsHitTestVisible = false, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        _tabHoverPopup = new Popup { Child = _tabHoverCard, IsHitTestVisible = false, IsLightDismissEnabled = false };
        _tabHoverPopup.Opened += (sender, args) =>
        {
            if (_tabHoverPopup.IsOpen && AllowsBrowserMotion() && !_utilitySqueezes.TryGetValue(_tabHoverCard, out _))
                StartAnchoredPopupSqueeze(_tabHoverCard, _tabHoverCard.Width, _tabHoverCard.Width / 2,
                    TabHoverRevealDuration, open: true, revealHeight: _tabHoverRevealHeight);
        };
        RootGrid.Children.Add(_tabHoverPopup);
        RootGrid.SizeChanged += (_, _) => DismissTabHoverPreview();
    }

    private void SetTabHoverImage(BitmapImage? bitmap)
    {
        _tabHoverImage!.Source = bitmap;
        _tabHoverPlaceholder!.Visibility = bitmap is null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void DismissTabHoverPreview()
    {
        if (_tabHoverAnchor is null && _tabHoverPopup?.IsOpen != true) return;
        ++_tabHoverGeneration;
        _tabHoverAnchor = null;
        _tabHoverTarget = null;
        _tabHoverPointer = null;
        if (_tabHoverPopup is not null) _tabHoverPopup.IsOpen = false;
        if (_tabHoverCard is not null) StopUtilitySqueeze(_tabHoverCard);
        if (_tabHoverImage is not null) _tabHoverImage.Source = null;
    }
}
