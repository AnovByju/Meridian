using System.Diagnostics;
using System.Numerics;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private void OnOverviewCardHover(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (sender is FrameworkElement card && e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse)
            SetOverviewCardHover(card, true);
    }

    private void OnOverviewCardHoverEnd(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (sender is FrameworkElement card) SetOverviewCardHover(card, false);
    }

    private void OnOverviewCardUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement card) SetOverviewCardHover(card, false);
    }

    private static void SetOverviewCardHover(FrameworkElement card, bool hovered)
    {
        var rim = card.FindName("OverviewHoverRim") as Border ??
            SearchRowDescendants(card).OfType<Border>().FirstOrDefault(element => element.Name == "OverviewHoverRim");
        if (rim is not null)
            rim.Visibility = hovered ? Visibility.Visible : Visibility.Collapsed;
    }

    private static readonly TimeSpan OverviewOpenDuration = MotionTokens.Extended(250);
    private static readonly TimeSpan OverviewCloseDuration = MotionTokens.Extended(270);
    private static readonly TimeSpan OverviewPinchFadeDuration = MotionTokens.Extended(195);
    private static readonly Vector3 OverviewPinchStartScale = new(0.989f, 0.989f, 1);
    private static readonly Vector3 OverviewPinchEndScale = new(1.012f, 1.012f, 1);
    private static readonly Vector3 OverviewRestingScale = new(0.974f, 0.974f, 1);
    private const float OverviewCloseGlassHoldEnd = 0.53f;
    private const float OverviewCloseGlassFadeEnd = 0.97f;
    private const float OverviewCloseCardHoldEnd = 0.96f;
    private bool _isTabOverviewOpen;
    private int _tabOverviewRevision;
    private WeakReference<Control>? _preOverviewFocus;
    private Canvas? _overviewFlightLayer;
    private OverviewFlight? _overviewFlight;
    private int _overviewSnapshotEnterCount;
    private int _overviewSnapshotExitCount;

    private sealed record OverviewFlight(BrowserTab Tab, ImageSource Source, Rect From, Rect To,
        long Started, TimeSpan Duration, bool Opening, Image Image);

    private bool IsTabOverviewOpen => _isTabOverviewOpen;

    private bool DismissTabOverviewFromEscape()
    {
        if (!IsTabOverviewOpen) return false;
        SetTabOverviewOpen(false);
        return true;
    }

    internal async Task<(bool Reverse, bool Escape, bool Select, bool Reduced, bool? Snapshot, bool CloseZoom)> VerifyTabOverviewMotionAsync()
    {
        var initial = ActiveTab!;
        var other = Tabs.First(tab => !ReferenceEquals(tab, initial));
        var setting = Store.GetSetting("animations_mode", "system");
        try
        {
            Store.SetSetting("animations_mode", "system");
            var usesMotion = MotionTokens.ShouldAnimate(Store);
            var oldEnters = _overviewSnapshotEnterCount;
            var oldExits = _overviewSnapshotExitCount;

            SetTabOverviewOpen(true);
            // Capture may legitimately be too slow on a busy machine. Once a real preview is
            // ready, exercise the same geometry/Composition path without a production timeout.
            for (var i = 0; i < 16 && initial.PreviewImage is null; i++) await Task.Delay(75);
            if (usesMotion && _overviewSnapshotEnterCount == oldEnters && initial.PreviewImage is { } image)
                TryStartOverviewFlight(initial, image, open: true, _tabOverviewRevision);
            SetTabOverviewOpen(false);
            SetTabOverviewOpen(true);
            await Task.Delay(OverviewOpenDuration + TimeSpan.FromMilliseconds(180));
            var reverse = IsTabOverviewOpen && TabOverviewOverlay.Visibility == Visibility.Visible &&
                TabOverviewOverlay.IsHitTestVisible;

            var escapeHandled = DismissTabOverviewFromEscape();
            var ignoresInputDuringClose = !TabOverviewOverlay.IsHitTestVisible;
            var zoom = !usesMotion || _overviewFlight is { Opening: false } closing &&
                closing.To.Width > closing.From.Width && closing.To.Height > closing.From.Height &&
                Math.Abs(closing.Image.Width - closing.To.Width) < 1 &&
                Math.Abs(closing.Image.Height - closing.To.Height) < 1 &&
                closing.Image.Stretch == Stretch.Fill && !closing.Image.IsHitTestVisible &&
                OverviewCloseGlassHoldEnd > 0.5f && OverviewCloseCardHoldEnd >= 0.95f &&
                OverviewCloseCardHoldEnd + 0.025f >= OverviewCloseGlassFadeEnd;
            await Task.Delay(OverviewCloseDuration + TimeSpan.FromMilliseconds(180));
            var escape = escapeHandled && ignoresInputDuringClose && !IsTabOverviewOpen &&
                TabOverviewOverlay.Visibility == Visibility.Collapsed && _overviewFlight is null;

            SetTabOverviewOpen(true);
            var exitsBeforeCard = _overviewSnapshotExitCount;
            SelectOverviewCard(other);
            var cardUsesSurfaceFade = ReferenceEquals(ActiveTab, other) && !TabOverviewOverlay.IsHitTestVisible &&
                _overviewFlight is null && _overviewSnapshotExitCount == exitsBeforeCard;
            await Task.Delay(OverviewPinchFadeDuration + TimeSpan.FromMilliseconds(130));
            var select = cardUsesSurfaceFade && ReferenceEquals(ActiveTab, other) && !IsTabOverviewOpen &&
                TabOverviewOverlay.Visibility == Visibility.Collapsed && !TabOverviewOverlay.IsHitTestVisible;

            bool? snapshot = usesMotion
                ? _overviewSnapshotEnterCount > oldEnters && _overviewSnapshotExitCount > oldExits && _overviewFlight is null
                : null;
            var entries = _overviewSnapshotEnterCount;
            var exits = _overviewSnapshotExitCount;
            Store.SetSetting("animations_mode", "off");
            SetTabOverviewOpen(true);
            var shown = TabOverviewOverlay.Visibility == Visibility.Visible;
            SetTabOverviewOpen(false);
            var reduced = shown && TabOverviewOverlay.Visibility == Visibility.Collapsed &&
                !TabOverviewOverlay.IsHitTestVisible && _overviewFlight is null &&
                _overviewSnapshotEnterCount == entries && _overviewSnapshotExitCount == exits;
            return (reverse, escape, select, reduced, snapshot, zoom);
        }
        finally
        {
            Store.SetSetting("animations_mode", setting);
            SetTabOverviewOpen(false);
            SelectTab(initial);
        }
    }

    private void SelectOverviewCard(BrowserTab tab)
    {
        if (!IsTabOverviewOpen || !Tabs.Contains(tab)) return;

        // Card activation follows the same whole-overview motion as toolbar/pinch.
        // Selection and input are handed to the live tab without a snapshot flight.
        SetTabOverviewOpen(false, tab, surfaceMotion: true);
    }

    private void OnTabOverviewToolbarClick(object sender, RoutedEventArgs e) =>
        SetTabOverviewOpen(!IsTabOverviewOpen, select: null, surfaceMotion: true);

    private void SetTabOverviewOpen(bool open) => SetTabOverviewOpen(open, null);

    private void SetTabOverviewOpen(bool open, BrowserTab? select, bool preservePageInput = false,
        bool pinchClose = false, bool surfaceMotion = false)
    {
        if (open == IsTabOverviewOpen || (open && Tabs.Count == 0)) return;
        var useSurfaceMotion = surfaceMotion || preservePageInput || pinchClose;
        var revision = ++_tabOverviewRevision;
        var wasCollapsed = TabOverviewOverlay.Visibility == Visibility.Collapsed;
        var previousFlight = _overviewFlight;
        ClearOverviewFlight();
        _isTabOverviewOpen = open;
        if (open) DismissTabHoverPreview();
        if (!open) ClearOverviewBatchSelection();
        UpdateToolbarCustomizationVisibility();
        SidebarDownloadsButton.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
        if (open) DownloadsFlyout.Hide();
        HideToolbarTooltip();

        if (open)
        {
            if (FocusManager.GetFocusedElement(RootGrid.XamlRoot) is Control focused &&
                !IsInsideTabOverview(focused))
                _preOverviewFocus = new(focused);

            UpdateTabOverviewPalette();
            _overviewExpandedStacks.Clear();
            AddressBar.IsSuggestionListOpen = false;
            TabOverviewSearchBox.Visibility = Visibility.Visible;
            CenterOverviewSearchText();
            DispatcherQueue.TryEnqueue(CenterOverviewSearchText);
            TabOverviewSearchBox.Text = "";
            RefreshOverviewTiles();
            TabOverviewInputShield.Visibility = Visibility.Visible;
            TabOverviewInputShield.IsHitTestVisible = true;
            TabOverviewOverlay.Visibility = Visibility.Visible;
            TabOverviewOverlay.IsHitTestVisible = true;
            DispatcherQueue.TryEnqueue(UpdateOverviewCardLayout);
            TabOverviewGrid.SelectedItem = ActiveTab;
            if (ActiveTab is { } active) TabOverviewGrid.ScrollIntoView(active);
            // Pinch zoom messages follow the focused input HWND on some Windows
            // drivers. Leave the WebView focused for the return gesture; a
            // keyboard/button open still places focus in the overview search.
            if (!preservePageInput && !TabOverviewSearchBox.Focus(FocusState.Programmatic))
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (revision == _tabOverviewRevision) TabOverviewSearchBox.Focus(FocusState.Programmatic);
                });
            var resumed = !useSurfaceMotion && ActiveTab is { } activeTab && previousFlight is { Opening: false } returning &&
                ReferenceEquals(returning.Tab, activeTab) &&
                TryStartOverviewFlight(activeTab, returning.Source, open: true, revision, CurrentFlightBounds(returning));
            var usedCachedPreview = !useSurfaceMotion && !resumed && ActiveTab is { PreviewImage: { } cached } cachedTab &&
                TryStartOverviewFlight(cachedTab, cached, open: true, revision);
            _ = RefreshTabOverviewPreviewsAsync(revision, allowActiveFlight: !useSurfaceMotion && !resumed && !usedCachedPreview);

        }
        else
        {
            TabOverviewOverlay.IsHitTestVisible = false;
            TabOverviewInputShield.IsHitTestVisible = false;
            TabOverviewInputShield.Visibility = Visibility.Collapsed;
            var destinationTab = select ?? ActiveTab;
            // Resolve the current card before selecting another tab can refresh the viewport.
            if (!useSurfaceMotion && destinationTab is { PreviewImage: { } preview })
            {
                var interrupted = previousFlight is { Opening: true } opening && ReferenceEquals(opening.Tab, destinationTab)
                    ? CurrentFlightBounds(opening) : (Rect?)null;
                TryStartOverviewFlight(destinationTab, preview, open: false, revision, interrupted);
            }
            if (select is not null) SelectTab(select);
            RestoreFocusAfterOverview(select);
        }

        AnimateTabOverview(open, wasCollapsed, revision, gestureMotion: useSurfaceMotion);
    }

    private void OnOverviewGridSizeChanged(object sender, SizeChangedEventArgs e) => UpdateOverviewCardLayout();

    private void CenterOverviewSearchText()
    {
        if (!IsTabOverviewOpen) return;
        TabOverviewSearchBox.ApplyTemplate();
        CenterParts(TabOverviewSearchBox);

        static void CenterParts(DependencyObject parent)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is FrameworkElement { Name: "ContentElement" or "PlaceholderTextContentPresenter" } element)
                    element.VerticalAlignment = VerticalAlignment.Center;
                else CenterParts(child);
            }
        }
    }

    private void UpdateOverviewCardLayout()
    {
        if (!IsTabOverviewOpen || TabOverviewGrid.ItemsPanelRoot is not ItemsWrapGrid panel ||
            TabOverviewGrid.ActualWidth < 40) return;
        var width = Math.Max(40, TabOverviewGrid.ActualWidth - 16); // reserve the scroll gutter
        var columns = Math.Clamp((int)Math.Floor(width / 226), 1, 3);
        var itemWidth = Math.Floor(width / columns);
        panel.ItemWidth = itemWidth;
        panel.ItemHeight = Math.Clamp((itemWidth - 20) * .73 + 12, 150, 405);
        if (!_isHighContrast) RequestOverviewWallpaper(RootGrid.ActualTheme == ElementTheme.Dark);
    }

    private void OnOverviewOutsidePointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!IsTabOverviewOpen || e.OriginalSource is not DependencyObject element)
            return;
        var pointer = e.GetCurrentPoint(RootGrid);
        if (pointer.Properties.PointerUpdateKind == Microsoft.UI.Input.PointerUpdateKind.MiddleButtonPressed)
        {
            var (handled, tab) = ResolveOverviewMiddleClick(element);
            if (handled)
            {
                e.Handled = true;
                _ = ExecuteOverviewPointerCommandAsync(tab);
            }
            return;
        }
        if (e.Pointer.PointerDeviceType.ToString() == "Mouse" && !pointer.Properties.IsLeftButtonPressed)
            return;

        for (DependencyObject? current = element; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (ReferenceEquals(current, TabOverviewButton) || current is GridViewItem or Button or TextBox
                or Microsoft.UI.Xaml.Controls.Primitives.ScrollBar or Microsoft.UI.Xaml.Controls.Primitives.Thumb)
                return;
            if (ReferenceEquals(current, TabOverviewOverlay))
                break;
        }

        DismissOverviewByPointer();
    }

    private (bool Handled, BrowserTab? Tab) ResolveOverviewMiddleClick(DependencyObject source)
    {
        if (!IsTabOverviewOpen || _overviewBatchClosing) return (false, null);

        var overCard = false;
        for (DependencyObject? current = source; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is FrameworkElement { Name: "OverviewPageCard" or "OverviewNewTabCard" })
                overCard = true;
            if (current is GridViewItem item && TabOverviewGrid.IndexFromContainer(item) >= 0)
            {
                // The item container includes the gap around the visible card.
                if (!overCard) return (true, null);
                var content = TabOverviewGrid.ItemFromContainer(item);
                return content is BrowserTab tab
                    ? (Tabs.Contains(tab), tab)
                    : (ReferenceEquals(content, OverviewTileTemplateSelector.NewTabMarker), null);
            }
            if (current is TextBox or Microsoft.UI.Xaml.Controls.Primitives.ScrollBar or Microsoft.UI.Xaml.Controls.Primitives.Thumb ||
                ReferenceEquals(current, OverviewBatchControls))
                return (false, null);
            if (ReferenceEquals(current, TabOverviewOverlay))
                return (true, null);
        }
        return (false, null);
    }

    private async Task ExecuteOverviewPointerCommandAsync(BrowserTab? tab)
    {
        if (!IsTabOverviewOpen || _overviewBatchClosing) return;
        try
        {
            if (tab is null)
            {
                await OpenNewTabFromOverviewAsync();
                return;
            }
            if (!Tabs.Contains(tab)) return;
            await CloseTabAsync(tab);
            if (IsTabOverviewOpen) RefreshOverviewTiles();
        }
        catch (Exception ex) { Diagnostics.Log("WARN", $"Overview middle-click failed: {ex.GetType().Name}"); }
    }

    private const Windows.System.VirtualKey OverviewLegacyKey = (Windows.System.VirtualKey)0xDC;


    private bool IsInsideTabOverview(DependencyObject element)
    {
        for (DependencyObject? current = element; current is not null; current = VisualTreeHelper.GetParent(current))
            if (ReferenceEquals(current, TabOverviewOverlay) || ReferenceEquals(current, TabOverviewSearchBox)) return true;
        return false;
    }

    private void RestoreFocusAfterOverview(BrowserTab? select)
    {
        if (select?.Engine.Surface is UIElement web && web.Focus(FocusState.Programmatic)) return;
        if (_preOverviewFocus?.TryGetTarget(out var prior) == true &&
            prior.IsEnabled && prior.Visibility == Visibility.Visible &&
            prior.Focus(FocusState.Programmatic)) return;
        TabOverviewButton.Focus(FocusState.Programmatic);
    }

    private void DismissOverviewByPointer() => SetTabOverviewOpen(false, select: null, surfaceMotion: true);

    private async Task RefreshTabOverviewPreviewsAsync(int revision, bool allowActiveFlight)
    {
        var began = Stopwatch.GetTimestamp();
        var active = ActiveTab;
        var tabs = Tabs.OrderByDescending(tab => ReferenceEquals(tab, active))
            .ThenByDescending(tab => tab.LastActiveUtc).ToArray();
        foreach (var tab in tabs)
        {
            if (revision != _tabOverviewRevision || !IsTabOverviewOpen) return;
            var isActive = ReferenceEquals(tab, ActiveTab);
            if (!isActive && tab.PreviewImage is not null && tab.OverviewPreviewUri == tab.Engine.State.Uri) continue;
            var image = await CaptureOverviewThumbnailAsync(tab, revision, stageBackground: !isActive);
            if (image is not null && allowActiveFlight && ReferenceEquals(tab, active) &&
                ReferenceEquals(tab, ActiveTab) && Stopwatch.GetElapsedTime(began).TotalMilliseconds < 190 &&
                IsTabOverviewOpen && revision == _tabOverviewRevision)
                TryStartOverviewFlight(tab, image, open: true, revision);
        }
    }

    private readonly SemaphoreSlim _overviewCaptureGate = new(1, 1);

    private async Task<Microsoft.UI.Xaml.Media.Imaging.BitmapImage?> CaptureOverviewThumbnailAsync(
        BrowserTab tab, int? revision = null, bool stageBackground = false, Func<bool>? stillNeeded = null)
    {
        await _overviewCaptureGate.WaitAsync();
        try
        {
            bool Current() => Tabs.Contains(tab) && (stillNeeded?.Invoke() ?? true) &&
                (!revision.HasValue || (revision.Value == _tabOverviewRevision && IsTabOverviewOpen));
            if (!Current() || tab.Engine.State.Uri is not { } uri ||
                tab.Engine.Surface is not FrameworkElement surface)
                return null;
            if (!stageBackground && !ReferenceEquals(tab, ActiveTab)) return null;

            var staged = stageBackground && !ReferenceEquals(tab, ActiveTab) &&
                surface.Visibility != Visibility.Visible;
            var wasHitTestVisible = surface.IsHitTestVisible;
            var oldZ = Canvas.GetZIndex(surface);
            byte[] bytes = [];
            try
            {
                if (staged)
                {
                    // WebView2 cannot reliably capture a collapsed controller. Let it paint
                    // behind the active surface without selecting it or taking input.
                    Canvas.SetZIndex(surface, -1);
                    surface.IsHitTestVisible = false;
                    surface.Visibility = Visibility.Visible;
                    WebViewHost.UpdateLayout();
                    await Task.Delay(110);
                }
                for (var i = 0; i < 6 && Current() && tab.Engine.State.IsLoading; i++)
                    await Task.Delay(60);
                if (!Current() || tab.Engine.State.Uri != uri || tab.Engine.State.IsLoading) return null;
                bytes = await tab.Engine.CapturePreviewAsync();
            }
            finally
            {
                if (staged)
                {
                    Canvas.SetZIndex(surface, oldZ);
                    surface.IsHitTestVisible = wasHitTestVisible;
                    if (!ReferenceEquals(tab, ActiveTab)) surface.Visibility = Visibility.Collapsed;
                }
            }
            if (!Current() || tab.Engine.State.Uri != uri || bytes.Length == 0) return null;
            using var stream = new MemoryStream(bytes);
            var image = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage();
            await image.SetSourceAsync(stream.AsRandomAccessStream());
            if (!Current() || tab.Engine.State.Uri != uri || image.PixelWidth < 8 || image.PixelHeight < 8)
                return null;
            tab.OverviewPreviewUri = uri;
            tab.PreviewImage = image;
            return image;
        }
        catch { return null; } // Preserve any earlier successful frame.
        finally { _overviewCaptureGate.Release(); }
    }

    private async Task CacheOverviewThumbnailAfterLoadAsync(BrowserTab tab, Uri uri)
    {
        await Task.Delay(145);
        if (ReferenceEquals(tab, ActiveTab) && tab.Engine.State.Uri == uri)
            await CaptureOverviewThumbnailAsync(tab);
    }

    internal async Task<bool> VerifyOverviewPointerDismissAndBackgroundThumbnailAsync()
    {
        var active = ActiveTab;
        var background = Tabs.FirstOrDefault(tab => !ReferenceEquals(tab, active) &&
            tab.Engine.State.Uri?.Scheme is "http" or "https");
        if (background is null) return false;
        SetTabOverviewOpen(true, select: null, surfaceMotion: true);
        var result = await CaptureOverviewThumbnailAsync(background, _tabOverviewRevision, stageBackground: true);
        var inBackground = result is { PixelWidth: > 8, PixelHeight: > 8 } &&
            background.Engine.Surface is FrameworkElement { Visibility: Visibility.Collapsed } &&
            ReferenceEquals(active, ActiveTab);
        var exits = _overviewSnapshotExitCount;
        DismissOverviewByPointer();
        await Task.Delay(OverviewPinchFadeDuration + TimeSpan.FromMilliseconds(90));
        return inBackground && !IsTabOverviewOpen && _overviewFlight is null && exits == _overviewSnapshotExitCount;
    }



    private bool TryStartOverviewFlight(BrowserTab tab, ImageSource source, bool open, int revision, Rect? from = null)
    {
        if (revision != _tabOverviewRevision || !MotionTokens.ShouldAnimate(Store)) return false;
        try
        {
            if (_overviewFlightLayer is null)
            {
                var layer = new Canvas { IsHitTestVisible = false };
                AutomationProperties.SetAccessibilityView(layer, AccessibilityView.Raw);
                Grid.SetRow(layer, Grid.GetRow(TabOverviewOverlay));
                Grid.SetRowSpan(layer, Grid.GetRowSpan(TabOverviewOverlay));
                Canvas.SetZIndex(layer, 40);
                RootGrid.Children.Add(layer);
                _overviewFlightLayer = layer;
            }

            RootGrid.UpdateLayout();
            if (TabOverviewGrid.ContainerFromItem(tab) is not DependencyObject card ||
                FindPreviewImage(card) is not { } preview ||
                OverviewBounds(preview, _overviewFlightLayer) is not { } cardBounds ||
                OverviewBounds(WebViewHost, _overviewFlightLayer) is not { } pageBounds)
                return false;

            var start = from ?? (open ? pageBounds : cardBounds);
            var end = open ? cardBounds : pageBounds;
            // Close from a page-sized image: scaling a thumbnail crop to full screen
            // left the screenshot enlarged/cropped when the actual page took over.
            var artwork = open ? start : end;
            var image = new Image
            {
                Source = source, Width = artwork.Width, Height = artwork.Height,
                Stretch = open ? Stretch.UniformToFill : Stretch.Fill,
                IsHitTestVisible = false
            };
            AutomationProperties.SetAccessibilityView(image, AccessibilityView.Raw);
            _overviewFlightLayer.Children.Add(image);
            ElementCompositionPreview.SetIsTranslationEnabled(image, true);
            image.Translation = new Vector3((float)start.X, (float)start.Y, 0);

            var visual = ElementCompositionPreview.GetElementVisual(image);
            var comp = visual.Compositor;
            var corners = comp.CreateRoundedRectangleGeometry();
            corners.Size = new Vector2((float)artwork.Width, (float)artwork.Height);
            var fromScale = new Vector3((float)(start.Width / artwork.Width), (float)(start.Height / artwork.Height), 1);
            var toScale = new Vector3((float)(end.Width / artwork.Width), (float)(end.Height / artwork.Height), 1);
            var startRadius = open ? new Vector2(6) : new Vector2(9 / fromScale.X, 9 / fromScale.Y);
            corners.CornerRadius = startRadius;
            if (!open) visual.Scale = fromScale;
            visual.Clip = comp.CreateGeometricClip(corners);
            var duration = open ? OverviewOpenDuration : OverviewCloseDuration;
            var ease = CreateOverviewEase(comp, open);
            var position = comp.CreateVector3KeyFrameAnimation();
            position.InsertKeyFrame(1, new Vector3((float)end.X, (float)end.Y, 0), ease);
            position.Duration = duration;
            var scale = comp.CreateVector3KeyFrameAnimation();
            scale.InsertKeyFrame(1, toScale, ease);
            scale.Duration = duration;
            var fade = comp.CreateScalarKeyFrameAnimation();
            if (open)
            {
                fade.InsertKeyFrame(0.82f, 1);
                fade.InsertKeyFrame(1, 0);
            }
            else
            {
                var linear = comp.CreateLinearEasingFunction();
                fade.InsertKeyFrame(OverviewCloseCardHoldEnd, 1, linear);
                fade.InsertKeyFrame(1, 0, linear);
            }
            fade.Duration = duration;

            var flight = new OverviewFlight(tab, source, start, end, Stopwatch.GetTimestamp(), duration, open, image);
            _overviewFlight = flight;
            var batch = comp.CreateScopedBatch(CompositionBatchTypes.Animation);
            batch.Completed += (_, _) => DispatcherQueue.TryEnqueue(() =>
            {
                if (revision == _tabOverviewRevision && ReferenceEquals(_overviewFlight, flight)) ClearOverviewFlight();
            });
            visual.Properties.StartAnimation("Translation", position);
            visual.StartAnimation("Scale", scale);
            visual.StartAnimation("Opacity", fade);
            if (!open)
            {
                var radius = comp.CreateVector2KeyFrameAnimation();
                radius.Duration = duration;
                radius.InsertKeyFrame(0, startRadius);
                radius.InsertKeyFrame(0.82f, Vector2.Zero, ease);
                corners.StartAnimation("CornerRadius", radius);
            }
            batch.End();
            if (open) _overviewSnapshotEnterCount++; else _overviewSnapshotExitCount++;
            Diagnostics.Log("INFO", open ? "Tab overview page-to-card transition started" : "Tab overview card-to-page transition started");
            return true;
        }
        catch
        {
            ClearOverviewFlight();
            return false;
        }
    }

    private static Image? FindPreviewImage(DependencyObject node)
    {
        if (node is Image { Name: "OverviewPreviewImage" } image && image.ActualWidth > 0 && image.ActualHeight > 0) return image;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            if (FindPreviewImage(VisualTreeHelper.GetChild(node, i)) is { } found) return found;
        return null;
    }

    private static Rect? OverviewBounds(FrameworkElement element, Canvas layer)
    {
        if (element.ActualWidth <= 4 || element.ActualHeight <= 4 || layer.ActualWidth <= 4 || layer.ActualHeight <= 4)
            return null;
        var bounds = element.TransformToVisual(layer).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
        var left = Math.Max(0, bounds.X);
        var top = Math.Max(0, bounds.Y);
        var right = Math.Min(layer.ActualWidth, bounds.X + bounds.Width);
        var bottom = Math.Min(layer.ActualHeight, bounds.Y + bounds.Height);
        return right - left > 4 && bottom - top > 4 ? new Rect(left, top, right - left, bottom - top) : null;
    }

    private static (Vector2 First, Vector2 Second) OverviewEaseControlPoints(bool opening) =>
        opening
            ? (new Vector2(0.19f, 0.74f), new Vector2(0.30f, 1))
            : (new Vector2(0.42f, 0), new Vector2(1, 1));

    private static CompositionEasingFunction CreateOverviewEase(Compositor compositor, bool opening)
    {
        var (first, second) = OverviewEaseControlPoints(opening);
        return compositor.CreateCubicBezierEasingFunction(first, second);
    }

    private static double OverviewEaseProgress(double clockProgress, bool opening)
    {
        if (clockProgress <= 0 || clockProgress >= 1) return Math.Clamp(clockProgress, 0, 1);
        var (first, second) = OverviewEaseControlPoints(opening);
        static double Bezier(double t, double a, double b)
        {
            var remaining = 1 - t;
            return 3 * remaining * remaining * t * a + 3 * remaining * t * t * b + t * t * t;
        }

        // Composition eases by time (curve X), not by the spline parameter.
        // Match its rectangle on a reversal without a compositor readback.
        double lo = 0, hi = 1;
        for (var i = 0; i < 18; i++)
        {
            var t = (lo + hi) * 0.5;
            if (Bezier(t, first.X, second.X) < clockProgress) lo = t;
            else hi = t;
        }
        return Bezier((lo + hi) * 0.5, first.Y, second.Y);
    }

    private static Rect CurrentFlightBounds(OverviewFlight flight)
    {
        var time = Math.Clamp(Stopwatch.GetElapsedTime(flight.Started).TotalMilliseconds / flight.Duration.TotalMilliseconds, 0, 1);
        var t = OverviewEaseProgress(time, flight.Opening);
        double At(double from, double to) => from + (to - from) * t;
        return new Rect(At(flight.From.X, flight.To.X), At(flight.From.Y, flight.To.Y),
            At(flight.From.Width, flight.To.Width), At(flight.From.Height, flight.To.Height));
    }

    private void ClearOverviewFlight()
    {
        _overviewFlight = null;
        _overviewFlightLayer?.Children.Clear();
    }

    private void AnimateTabOverview(bool open, bool wasCollapsed, int revision, bool gestureMotion)
    {
        if (!MotionTokens.ShouldAnimate(Store))
        {
            CompleteTabOverviewMotion(open, revision);
            return;
        }

        try
        {
            var visual = ElementCompositionPreview.GetElementVisual(TabOverviewOverlay);
            var comp = visual.Compositor;
            var width = TabOverviewOverlay.ActualWidth > 0 ? TabOverviewOverlay.ActualWidth : WebViewHost.ActualWidth;
            var height = TabOverviewOverlay.ActualHeight > 0 ? TabOverviewOverlay.ActualHeight : WebViewHost.ActualHeight;
            visual.CenterPoint = new Vector3((float)width / 2, (float)height / 2, 0);
            if (open && wasCollapsed)
            {
                visual.Opacity = 0;
                visual.Scale = gestureMotion ? OverviewPinchStartScale : OverviewRestingScale;
            }

            var duration = gestureMotion ? OverviewPinchFadeDuration : open ? OverviewOpenDuration : OverviewCloseDuration;
            var ease = CreateOverviewEase(comp, open);
            var opacity = comp.CreateScalarKeyFrameAnimation();
            opacity.InsertExpressionKeyFrame(0, "this.StartingValue");
            var zoomingBack = !open && _overviewFlight is { Opening: false };
            if (zoomingBack)
            {
                // Don't show the stationary WebView through the glass while the preview
                // is still traveling. The expanded card owns the handoff near the end.
                opacity.InsertExpressionKeyFrame(OverviewCloseGlassHoldEnd, "this.StartingValue");
                opacity.InsertKeyFrame(OverviewCloseGlassFadeEnd, 0, ease);
            }
            opacity.InsertKeyFrame(1, open ? 1 : 0, ease);
            opacity.Duration = duration;
            var scale = comp.CreateVector3KeyFrameAnimation();
            scale.InsertExpressionKeyFrame(0, "this.StartingValue");
            // The card moves on close, not the grid behind it.
            scale.InsertKeyFrame(1, open || zoomingBack ? Vector3.One :
                gestureMotion ? OverviewPinchEndScale : OverviewRestingScale, ease);
            scale.Duration = duration;

            var batch = comp.CreateScopedBatch(CompositionBatchTypes.Animation);
            batch.Completed += (_, _) => DispatcherQueue.TryEnqueue(() => CompleteTabOverviewMotion(open, revision));
            visual.StartAnimation("Opacity", opacity);
            visual.StartAnimation("Scale", scale);
            batch.End();

        }
        catch { CompleteTabOverviewMotion(open, revision); }
    }

    private void CompleteTabOverviewMotion(bool open, int revision)
    {
        if (revision != _tabOverviewRevision) return; // a reversed transition owns the current state
        if (!open)
        {
            TabOverviewOverlay.Visibility = Visibility.Collapsed;
            TabOverviewWallpaper.Background = null;
        }
        try
        {
            var visual = ElementCompositionPreview.GetElementVisual(TabOverviewOverlay);
            visual.StopAnimation("Opacity");
            visual.StopAnimation("Scale");
            visual.Opacity = 1;
            visual.Scale = Vector3.One;
        }
        catch { }
    }


    private void RefreshTabOverviewGlassTint()
    {
        if (IsTabOverviewOpen) UpdateTabOverviewPalette();
    }

    internal void UpdateTabOverviewPalette()
    {
        if (!IsTabOverviewOpen) return;
        var dark = RootGrid.ActualTheme == ElementTheme.Dark;
        TabOverviewOverlay.RequestedTheme = ElementTheme.Default;
        OverviewSearchPill.MaxWidth = 166;
        if (_isHighContrast)
        {
            TabOverviewOverlay.Background = (Brush)Application.Current.Resources["ApplicationPageBackgroundThemeBrush"];
            TabOverviewOverlay.BorderBrush = (Brush)Application.Current.Resources["SystemControlForegroundBaseHighBrush"];
            TabOverviewTint.Background = null;
            _overviewWallpaperPending = null;
            TabOverviewWallpaper.Background = null;
        }
        else
        {
            // The base is opaque: the current webpage never contributes to the overview wallpaper.
            TabOverviewOverlay.Background = new SolidColorBrush(dark ? Color.FromArgb(255, 39, 46, 57) :
                Color.FromArgb(255, 240, 244, 249));
            TabOverviewOverlay.BorderBrush = SidebarGlass.CreateLensRim(dark, inset: false);
            var wash = (byte)Math.Round((dark ? 26 : 12) + Math.Clamp(_glassTintStrength, 0, 100) * .40);
            TabOverviewTint.Background = new SolidColorBrush(dark ? Color.FromArgb(wash, 12, 20, 31) :
                Color.FromArgb(wash, 247, 250, 255));
            RequestOverviewWallpaper(dark);
        }
        foreach (var card in _overviewShadowCards)
            ApplyOverviewCardShadow(card);
    }

    internal bool VerifyTabOverviewGlassForTest()
    {
        var wasOpen = IsTabOverviewOpen;
        SetTabOverviewOpen(true);
        try
        {
            if (!IsTabOverviewOpen) return false;
            if (_isHighContrast) return TabOverviewWallpaper.Background is null && TabOverviewTint.Background is null;
            var tint = _glassTintStrength;
            try
            {
                _glassTintStrength = 0;
                RefreshTabOverviewGlassTint();
                var clear = (TabOverviewTint.Background as SolidColorBrush)?.Color.A;
                _glassTintStrength = 100;
                RefreshTabOverviewGlassTint();
                var tinted = (TabOverviewTint.Background as SolidColorBrush)?.Color.A;
                return clear < tinted && TabOverviewOverlay.RequestedTheme == ElementTheme.Default &&
                    TabOverviewOverlay.Background is SolidColorBrush { Color.A: 255 };
            }
            finally
            {
                _glassTintStrength = tint;
                RefreshTabOverviewGlassTint();
            }
        }
        finally { if (!wasOpen) SetTabOverviewOpen(false); }
    }

    private void OnChromePinchCompleted(object sender, ManipulationCompletedRoutedEventArgs e)
    {
        // Require a real XAML touch scale. Never infer a pinch from Ctrl+wheel.
        if (e.PointerDeviceType.ToString() != "Touch" || e.Cumulative.Scale is <= 0 or >= 0.82f ||
            IsTabOverviewOpen || Tabs.Count == 0)
            return;

        e.Handled = true;
        SetTabOverviewOpen(true, select: null, preservePageInput: true);
    }

    private void OnOverviewPointerWheel(object sender, PointerRoutedEventArgs e)
    {
        // Over the overview, the WebView is no longer the input target.
        // An expanding pinch can arrive as a positive Ctrl-marked wheel.
        if (!IsTabOverviewOpen || _precisionOverview?.CanUseWebViewPinch != true ||
            (e.KeyModifiers & Windows.System.VirtualKeyModifiers.Control) == 0 ||
            e.GetCurrentPoint(TabOverviewOverlay).Properties.MouseWheelDelta <= 0)
            return;

        e.Handled = true;
        QueueTouchpadOverview(TouchpadOverviewMode.Close);
    }

    private void OnOverviewPinchCompleted(object sender, ManipulationCompletedRoutedEventArgs e)
    {
        if (e.PointerDeviceType.ToString() is not ("Touch" or "Touchpad") || e.Cumulative.Scale <= 1.16f ||
            !IsTabOverviewOpen)
            return;

        e.Handled = true;
        SetTabOverviewOpen(false, select: null, pinchClose: true);
    }

    internal async Task<bool> VerifyOverviewPinchFadeAsync()
    {
        var tab = ActiveTab;
        var enters = _overviewSnapshotEnterCount;
        SetTabOverviewOpen(true, select: null, preservePageInput: true);
        await Task.Delay(OverviewPinchFadeDuration + TimeSpan.FromMilliseconds(85));
        var gestureOpen = IsTabOverviewOpen && _overviewFlight is null && _overviewSnapshotEnterCount == enters;
        var exits = _overviewSnapshotExitCount;
        SetTabOverviewOpen(false, select: null, pinchClose: true);
        var inputReleased = !TabOverviewOverlay.IsHitTestVisible && !TabOverviewInputShield.IsHitTestVisible &&
            TabOverviewInputShield.Visibility == Visibility.Collapsed && _overviewFlight is null;
        await Task.Delay(OverviewPinchFadeDuration + TimeSpan.FromMilliseconds(80));
        return gestureOpen && inputReleased && _overviewSnapshotExitCount == exits && ReferenceEquals(ActiveTab, tab) &&
            TabOverviewOverlay.Visibility == Visibility.Collapsed;
    }
    internal async Task<bool> VerifyOverviewToolbarMotionAsync()
    {
        var tab = ActiveTab;
        var enters = _overviewSnapshotEnterCount;
        var exits = _overviewSnapshotExitCount;
        OnTabOverviewToolbarClick(TabOverviewButton, new RoutedEventArgs());
        await Task.Delay(OverviewPinchFadeDuration + TimeSpan.FromMilliseconds(85));
        var opened = IsTabOverviewOpen && TabOverviewOverlay.IsHitTestVisible && _overviewFlight is null &&
            _overviewSnapshotEnterCount == enters;
        OnTabOverviewToolbarClick(TabOverviewButton, new RoutedEventArgs());
        var released = !TabOverviewOverlay.IsHitTestVisible && _overviewFlight is null;
        await Task.Delay(OverviewPinchFadeDuration + TimeSpan.FromMilliseconds(85));
        return opened && released && _overviewSnapshotExitCount == exits && ReferenceEquals(ActiveTab, tab) &&
            !IsTabOverviewOpen && TabOverviewOverlay.Visibility == Visibility.Collapsed;
    }

    private readonly HashSet<string> _overviewExpandedStacks = new(StringComparer.Ordinal);
    private string OverviewStackKey(BrowserTab tab) =>
        tab.Engine.State.Uri is { } uri && !IsStartPageUri(uri) ? $"{tab.IsPinned}:{uri.AbsoluteUri}" : "";

    private void RefreshOverviewTiles()
    {
        if (!IsTabOverviewOpen || TabOverviewGrid is null) return;
        var query = TabOverviewSearchBox.Text.Trim();
        var meme = query.ToLowerInvariant() switch
        {
            ":fine" => "This is fine. The tabs are not on fire.",
            ":scooby" => "Mystery solved: it was the duplicate tab all along.",
            _ => null
        };
        OverviewMemeNotice.Visibility = meme is not null ? Visibility.Visible : Visibility.Collapsed;
        if (meme is not null)
        {
            OverviewMemeText.Text = meme;
            query = "";
        }
        var selected = TabOverviewGrid.SelectedItem as BrowserTab ?? ActiveTab;
        foreach (var tab in Tabs) tab.OverviewStackLabel = "";
        var matches = Tabs.Where(tab => query.Length == 0 ||
            tab.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            (tab.Engine.State.Uri?.AbsoluteUri.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)).ToArray();
        var groups = query.Length == 0
            ? matches.Where(t => OverviewStackKey(t).Length != 0).GroupBy(OverviewStackKey, StringComparer.Ordinal)
                .Where(g => g.Count() > 1).ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.Ordinal)
            : new Dictionary<string, BrowserTab[]>(StringComparer.Ordinal);
        var shown = new List<object>();
        foreach (var tab in matches)
        {
            var key = OverviewStackKey(tab);
            if (groups.TryGetValue(key, out var group))
            {
                var representative = group.Contains(ActiveTab) ? ActiveTab : group[0];
                var expanded = _overviewExpandedStacks.Contains(key);
                if (ReferenceEquals(tab, representative))
                    tab.OverviewStackLabel = expanded ? "−" : $"×{group.Length}";
                if (!expanded && !ReferenceEquals(tab, representative)) continue;
            }
            shown.Add(tab);
        }
        TabOverviewNoResults.Visibility = shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (query.Length == 0) shown.Add(OverviewTileTemplateSelector.NewTabMarker);
        TabOverviewGrid.ItemsSource = shown;
        PruneOverviewBatchSelection(shown.OfType<BrowserTab>().ToArray());
        if (selected is not null && shown.Contains(selected)) TabOverviewGrid.SelectedItem = selected;
        else if (shown.OfType<BrowserTab>().FirstOrDefault() is { } first) TabOverviewGrid.SelectedItem = first;
    }

    private void OnOverviewStackClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: BrowserTab tab }) return;
        var key = OverviewStackKey(tab);
        if (!_overviewExpandedStacks.Add(key)) _overviewExpandedStacks.Remove(key);
        RefreshOverviewTiles();
    }

    private async void OnCloseOverviewTabClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: BrowserTab tab })
            await ExecuteOverviewPointerCommandAsync(tab);
    }

    internal async Task<bool> VerifyOverviewReferenceForTestAsync()
    {
        var original = _toolbarLayout;
        try
        {
            _toolbarLayout = new ToolbarLayout(["downloads", "pip", "overview", "share"], [], "always");
            ApplyToolbarCustomization();
            var before = DownloadsButton.Visibility == Visibility.Visible;
            SetTabOverviewOpen(true);
            var chrome = OverviewSearchPill.Children.Contains(TabOverviewSearchBox) &&
                TabOverviewOverlay.Visibility == Visibility.Visible && AddressBrowsingContent.Visibility == Visibility.Visible;
            RootGrid.UpdateLayout();
            UpdateOverviewCardLayout();
            var adaptive = TabOverviewGrid.ItemsPanelRoot is ItemsWrapGrid panel &&
                panel.ItemWidth >= 120 && panel.ItemHeight >= 150;
            var hidden = DownloadsButton.Visibility == Visibility.Collapsed && SidebarDownloadsButton.Visibility == Visibility.Collapsed;
            TabOverviewSearchBox.Text = "meridian-overview-no-tab-has-this-title-9ceaf";
            for (var i = 0; i < 30 && TabOverviewGrid.Items.Count != 0; i++) await Task.Delay(14);
            var empty = TabOverviewGrid.Items.Count == 0 && TabOverviewNoResults.Visibility == Visibility.Visible;
            SetTabOverviewOpen(false);
            return before && chrome && adaptive && empty && hidden && AddressBrowsingContent.Visibility == Visibility.Visible &&
                !IsTabOverviewOpen && DownloadsButton.Visibility == Visibility.Visible &&
                SidebarDownloadsButton.Visibility == Visibility.Visible;
        }
        finally
        {
            SetTabOverviewOpen(false);
            _toolbarLayout = original;
            ApplyToolbarCustomization();
        }
    }

    internal async Task OpenCheckedOverviewPreviewAsync()
    {
        var result = "FAIL: No Start Page was ready.";
        try
        {
            for (var attempt = 0; attempt < 80 && (ActiveTab is null || ActiveTab.Engine.State.IsLoading); attempt++)
                await Task.Delay(75);
            if (ActiveTab is null) return;
            if (Tabs.Count == 1) await OpenProfileNewTabAsync();
            var reference = await VerifyOverviewReferenceForTestAsync();
            await Task.Delay(OverviewCloseDuration + TimeSpan.FromMilliseconds(50));
            var pinchAttached = PrecisionTouchpadOverviewAttachedForTest;
            QueueTouchpadOverview(TouchpadOverviewMode.Open);
            await Task.Delay(OverviewPinchFadeDuration + TimeSpan.FromMilliseconds(100));
            var pinchIn = IsTabOverviewOpen;
            QueueTouchpadOverview(TouchpadOverviewMode.Close);
            await Task.Delay(OverviewPinchFadeDuration + TimeSpan.FromMilliseconds(100));
            var pinchOut = !IsTabOverviewOpen && TabOverviewOverlay.Visibility == Visibility.Collapsed;
            SetTabOverviewOpen(true, select: null, surfaceMotion: true);
            await Task.Delay(OverviewPinchFadeDuration + TimeSpan.FromMilliseconds(100));
            RootGrid.UpdateLayout();
            UpdateOverviewCardLayout();
            var tiles = TabOverviewGrid.Items.OfType<BrowserTab>().Count();
            var noDefaultHighlight = OverviewUsesPlainCards();
            var plus = false;
            for (var attempt = 0; attempt < 18 && !plus; attempt++)
            {
                RootGrid.UpdateLayout();
                plus = OverviewShowsCorrectTileTemplates();
                if (!plus) await Task.Delay(35);
            }
            var columns = TabOverviewGrid.ItemsPanelRoot is ItemsWrapGrid panel && panel.ItemWidth > 0
                ? (int)Math.Floor(TabOverviewGrid.ActualWidth / panel.ItemWidth) : 0;
            result = $"{(reference && plus && tiles >= 2 && columns >= 2 && noDefaultHighlight && pinchAttached && pinchIn && pinchOut ? "PASS" : "FAIL")}: " +
                $"search={reference}; cards={tiles}; plus={plus}; columns={columns}; plainCards={noDefaultHighlight}; pinchAttached={pinchAttached}; pinchIn={pinchIn}; pinchOut={pinchOut}";
        }
        catch (Exception ex) { result = $"FAIL: {ex.GetType().Name}: {ex.Message}"; }
        finally { File.WriteAllText(Path.Combine(RequestedDataRoot ?? Store.RootDir, "overview-preview.txt"), result); }
    }

    private bool OverviewShowsCorrectTileTemplates()
    {
        var marker = OverviewTileTemplateSelector.NewTabMarker;
        if (!ReferenceEquals(TabOverviewGrid.Items.LastOrDefault(), marker) ||
            TabOverviewGrid.ContainerFromItem(marker) is not DependencyObject plus ||
            !HasNamedChild(plus, "OverviewNewTabCard") || FindPreviewImage(plus) is not null) return false;

        var cards = TabOverviewGrid.Items.OfType<BrowserTab>()
            .Select(tab => TabOverviewGrid.ContainerFromItem(tab)).OfType<DependencyObject>().ToArray();
        return cards.Length > 0 && cards.All(card => FindPreviewImage(card) is not null && !HasNamedChild(card, "OverviewNewTabCard"));

        static bool HasNamedChild(DependencyObject element, string name)
        {
            if (element is FrameworkElement control && control.Name == name) return true;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
                if (HasNamedChild(VisualTreeHelper.GetChild(element, i), name)) return true;
            return false;
        }
    }

    private bool OverviewUsesPlainCards()
    {
        var presenters = TabOverviewGrid.Items.OfType<BrowserTab>()
            .Select(tab => TabOverviewGrid.ContainerFromItem(tab) is DependencyObject item ? FindPresenter(item) : null)
            .Where(presenter => presenter is not null).ToArray();
        return presenters.Length > 0 && presenters.All(p => p is not null &&
            Clear(p.Background) && Clear(p.PointerOverBackground) && Clear(p.PressedBackground) &&
            Clear(p.SelectedBackground) && Clear(p.SelectedPointerOverBackground) && Clear(p.SelectedPressedBackground));

        static bool Clear(Brush? brush) => brush is null or SolidColorBrush { Color.A: 0 };
        static Microsoft.UI.Xaml.Controls.Primitives.ListViewItemPresenter? FindPresenter(DependencyObject parent)
        {
            if (parent is Microsoft.UI.Xaml.Controls.Primitives.ListViewItemPresenter presenter) return presenter;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
                if (FindPresenter(VisualTreeHelper.GetChild(parent, i)) is { } child) return child;
            return null;
        }
    }

    internal bool VerifyOverviewUsesPlainCardsForTest()
    {
        SetTabOverviewOpen(true, select: null, surfaceMotion: true);
        try
        {
            RootGrid.UpdateLayout();
            return OverviewUsesPlainCards();
        }
        finally { SetTabOverviewOpen(false, select: null, surfaceMotion: true); }
    }

    private async Task OpenNewTabFromOverviewAsync()
    {
        if (!IsTabOverviewOpen) return;
        SetTabOverviewOpen(false, select: null, pinchClose: true);
        try { await OpenProfileNewTabAsync(); }
        catch (Exception ex) { Diagnostics.Log("WARN", $"Overview could not open a tab: {ex.GetType().Name}"); }
    }

    internal async Task<bool> VerifyOverviewNewTabTileAsync()
    {
        var total = Tabs.Count;
        SetTabOverviewOpen(true);
        var hasTile = TabOverviewGrid.Items.OfType<BrowserTab>().Count() <= total &&
            ReferenceEquals(TabOverviewGrid.Items.LastOrDefault(), OverviewTileTemplateSelector.NewTabMarker) &&
            Grid.GetRow(TabOverviewOverlay) == 1 && Grid.GetRowSpan(TabOverviewOverlay) == 4;
        await OpenNewTabFromOverviewAsync();
        var opened = Tabs.Count == total + 1 && !IsTabOverviewOpen;
        if (opened && ActiveTab is { } tab) await CloseTabAsync(tab);
        return hasTile && opened;
    }
}

public sealed class OverviewTileTemplateSelector : DataTemplateSelector
{
    internal static readonly object NewTabMarker = new();
    public DataTemplate? PageTile { get; set; }
    public DataTemplate? NewTabTile { get; set; }

    protected override DataTemplate SelectTemplateCore(object item) =>
        (ReferenceEquals(item, NewTabMarker) ? NewTabTile : PageTile)!;

    protected override DataTemplate SelectTemplateCore(object item, DependencyObject container) =>
        SelectTemplateCore(item);
}
