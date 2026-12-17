using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private readonly TranslateTransform _addressPopupOffset = new();
    private bool _addressPopupPlacementQueued;
    private bool _addressLayoutObserved;
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<ListView, object> _compactSearchLists = new();

    // The menu follows Appearance. Its backdrop can still carry softened page color.
    // Its light/dark choice follows Appearance (or Windows when set to System).
    private ElementTheme AddressMenuTheme => RootGrid.RequestedTheme switch
    {
        ElementTheme.Light => ElementTheme.Light,
        ElementTheme.Dark => ElementTheme.Dark,
        _ => RootGrid.ActualTheme == ElementTheme.Dark ? ElementTheme.Dark : ElementTheme.Light
    };

    private long _chromeMenuThemeTick = long.MinValue / 2;

    private void InitializeChromeMenuAppearance()
    {
        PrepareNativeAddressPaint();
        RootGrid.ActualThemeChanged += (_, _) => PrepareNativeAddressPaint();
        AddressBar.Loaded += (_, _) => ObserveOpticalPopup();
        AddressBar.GotFocus += (_, _) => PrepareNativeAddressPaint();
        RootGrid.LayoutUpdated += (_, _) =>
        {
            var now = Environment.TickCount64;
            if (now - _chromeMenuThemeTick < 60 || RootGrid.XamlRoot is not { } root) return;
            _chromeMenuThemeTick = now;
            try
            {
                foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(root))
                    if (popup.IsOpen && popup.Child is { } child) SetMenuPresenterAppearance(child, AddressMenuTheme, 0);
            }
            catch (Exception) { /* A native popup may be closing during the layout pass. */ }
        };
    }

    private void SetMenuPresenterAppearance(DependencyObject node, ElementTheme theme, int depth)
    {
        if (depth > 4) return;
        if (node is MenuFlyoutPresenter presenter)
        {
            if (presenter.RequestedTheme != theme) presenter.RequestedTheme = theme;
            ApplyContextGlassTint(presenter, theme);
            return;
        }
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            SetMenuPresenterAppearance(VisualTreeHelper.GetChild(node, i), theme, depth + 1);
    }

    private void ApplyAddressMenuMaterial(Border panel)
    {
        panel.CornerRadius = new CornerRadius(17);
        // Keep the suggestions inset, but let the ScrollViewer's own
        // scrollbar sit close to the glass rim instead of the text column.
        panel.Padding = new Thickness(6, 4, 1, 5);
        panel.BorderThickness = new Thickness(1);
        var theme = AddressMenuTheme;
        panel.RequestedTheme = theme;
        var dark = theme == ElementTheme.Dark;
        // One owner for background and rim. The native host, suggestions list,
        // and any dismissed frame must never paint another surface underneath.
        var highContrast = _isHighContrast;
        try { highContrast |= new AccessibilitySettings().HighContrast; } catch { }
        if (highContrast)
        {
            var colors = new UISettings();
            panel.Background = new SolidColorBrush(colors.GetColorValue(UIColorType.Background));
            panel.BorderBrush = new SolidColorBrush(colors.GetColorValue(UIColorType.Foreground));
        }
        else
        {
            var transparent = OpticalGlassAllowed();
            if (transparent && _addressPageFrostReady && AddressFrostDocumentIsCurrent())
            {
                panel.Background = CreateSearchGlassOverStartPage(dark, _glassTintStrength);
            }
            else if (transparent && !HasCurrentSearchBitmap(panel))
            {
                var fallback = AddressFrostTone(dark);
                if (panel.Background is not PopupGaussianBrush brush || brush.FallbackColor != fallback ||
                    brush.TintStrength != _glassTintStrength || !brush.UseStrongerBackdrop)
                {
                    panel.Background = new PopupGaussianBrush
                    {
                        FallbackColor = fallback, TintStrength = _glassTintStrength, UseStrongerBackdrop = true,
                        UseAddressTint = true
                    };
                }
            }
            else if (!transparent)
            {
                panel.Background = CreateAddressFirstPaint(dark, translucency: false);
            }
            panel.BorderBrush = transparent ? SidebarGlass.CreateLensRim(dark, inset: false) :
                new SolidColorBrush(dark ? Color.FromArgb(255, 105, 106, 109) : Color.FromArgb(255, 157, 158, 160));
        }
        if (panel.Child is ListView rows)
        {
            if (!_compactSearchLists.TryGetValue(rows, out _))
            {
                _compactSearchLists.Add(rows, new object());
                rows.SelectionChanged += (_, _) => SizeVisibleSearchRows(rows);
                rows.ContainerContentChanging += (_, args) =>
                {
                    if (!args.InRecycleQueue && args.ItemContainer is ListViewItem item &&
                        args.Item is AddressSuggestion suggestion) ApplyCompactSearchRow(item, suggestion);
                };
            }
            SizeVisibleSearchRows(rows);
            rows.Background = null;
            rows.BorderBrush = null;
            rows.BorderThickness = new Thickness(0);
        }
    }

    private static void ApplyCompactSearchRow(ListViewItem row, AddressSuggestion suggestion, bool? selected = null)
    {
        double scale = 1;
        try { scale = Math.Max(1, new UISettings().TextScaleFactor); } catch { }
        var height = Math.Ceiling((ContextMenuAppearance.SuggestionRowHeight + (suggestion.SectionHeading is null ? 0 : 21)) * scale);
        ApplySearchRowContent(row, scale, selected ?? row.IsSelected);
        if (row.Height == height && row.MinHeight == 0 && row.MaxHeight == height) return;
        row.MinHeight = 0;
        row.MaxHeight = height;
        row.Height = height;
        row.Padding = new Thickness(0);
        row.Margin = new Thickness(0);
        row.VerticalContentAlignment = VerticalAlignment.Stretch;
    }

    private void SizeVisibleSearchRows(ListView rows)
    {
        for (var index = 0; index < _liveAddressResults.Count; index++)
            if (rows.ContainerFromIndex(index) is ListViewItem row)
                ApplyCompactSearchRow(row, _liveAddressResults[index], index == _searchSelection);
    }

    private static Color AddressFrostTone(bool dark) =>
        dark ? Color.FromArgb(255, 30, 32, 36) : Color.FromArgb(255, 248, 249, 250);

    private bool HasExpectedAddressPaint(Border panel) => OpticalGlassAllowed() && !_isHighContrast
        ? panel.Background is PopupGaussianBrush { UseStrongerBackdrop: true, UseAddressTint: true } ||
          HasCurrentSearchBitmap(panel) ||
          _addressPageFrostReady && AddressFrostDocumentIsCurrent() && panel.Background is LinearGradientBrush
        : panel.Background is LinearGradientBrush or SolidColorBrush;

    private void PrepareNativeAddressPaint()
    {
        // AutoSuggestBox is sealed and can instantiate its flyout just before
        // Opened. Update the template's brush in place before it can draw.
        // Both normal dictionaries follow Appearance even when the address
        // editor itself temporarily follows the active site's color scheme.
        var wanted = CreateAddressFirstPaint(AddressMenuTheme == ElementTheme.Dark, OpticalGlassAllowed(), _glassTintStrength);
        foreach (var key in new[] { "Default", "Light" })
        {
            if (!AddressBar.Resources.ThemeDictionaries.TryGetValue(key, out var item) ||
                item is not ResourceDictionary dictionary ||
                !dictionary.TryGetValue("AutoSuggestBoxSuggestionsListBackground", out var value) ||
                value is not LinearGradientBrush native) continue;
            for (var i = 0; i < Math.Min(native.GradientStops.Count, wanted.GradientStops.Count); i++)
                native.GradientStops[i].Color = wanted.GradientStops[i].Color;
        }
    }

    internal static bool VerifyAddressFrostAlphaForTest() => new[] { false, true }.All(dark =>
    {
        var translucent = CreateAddressFirstPaint(dark, translucency: true).GradientStops;
        var fallback = CreateAddressFirstPaint(dark, translucency: false).GradientStops;
        return translucent.Count == 3 && translucent.All(stop => stop.Color.A is >= 215 and < 235 ) &&
            translucent[1].Color.A < translucent[0].Color.A &&
            fallback.All(stop => stop.Color.A == 255);
    });

    private static LinearGradientBrush CreateAddressFirstPaint(bool dark, bool translucency, int tintStrength = 50)
    {
        byte Alpha(byte value) => !translucency ? (byte)255 : (byte)Math.Clamp(
            value + (tintStrength - 50) * 2 / 5, 198, 249);
        var brush = new LinearGradientBrush { StartPoint = new Point(0.0, 0.0), EndPoint = new Point(.69, 1) };
        // Keep enough tint for stable text contrast even over bright or dark
        // pages, with a lighter edge and a softer translucent center.
        brush.GradientStops.Add(new GradientStop { Offset = 0, Color = dark
            ? Color.FromArgb(Alpha(229), 54, 56, 60) : Color.FromArgb(Alpha(229), 253, 254, 254) });
        brush.GradientStops.Add(new GradientStop { Offset = .43, Color = dark
            ? Color.FromArgb(Alpha(218), 39, 41, 45) : Color.FromArgb(Alpha(218), 246, 246, 247) });
        brush.GradientStops.Add(new GradientStop { Offset = 1, Color = dark
            ? Color.FromArgb(Alpha(224), 28, 30, 34) : Color.FromArgb(Alpha(224), 232, 233, 234) });
        return brush;
    }

    internal static double AddressMenuWidth(double addressWidth, double windowWidth, double? center = null)
    {
        const double inset = 8;
        var axis = Math.Clamp(center ?? windowWidth / 2, inset, Math.Max(inset, windowWidth - inset));
        var available = 2 * Math.Min(axis - inset, windowWidth - inset - axis);
        // Match the narrower marked guides, centered below the address editor.
        return Math.Clamp(Math.Floor(addressWidth * 1.17), 1, Math.Max(1, available));
    }

    private (double X, double Y, double Width, double Height) GetAddressMenuBounds()
    {
        var field = AddressFieldBorder.TransformToVisual(RootGrid)
            .TransformBounds(new Rect(0, 0, AddressFieldBorder.ActualWidth, AddressFieldBorder.ActualHeight));
        var center = Math.Clamp(field.X + field.Width / 2, 8, Math.Max(8, RootGrid.ActualWidth - 8));
        var width = AddressMenuWidth(field.Width, RootGrid.ActualWidth, center);
        var y = field.Bottom + 6;
        return (center - width / 2, y, width, Math.Max(42, Math.Min(330, RootGrid.ActualHeight - y - 8)));
    }

    private void PrepareAddressMenuGeometry(Border panel)
    {
        if (RootGrid.ActualWidth < 100 || AddressFieldBorder.ActualWidth < 20) return;
        var wanted = GetAddressMenuBounds();
        if (panel.MinWidth != 0) panel.MinWidth = 0;
        if (panel.MaxWidth != wanted.Width) panel.MaxWidth = wanted.Width;
        if (panel.Width != wanted.Width) panel.Width = wanted.Width;
        if (panel.MaxHeight != wanted.Height) panel.MaxHeight = wanted.Height;
    }

    private void AttachAddressMenuLayout(Border panel)
    {
        ApplyAddressMenuMaterial(panel);
        PrepareAddressMenuGeometry(panel);
        panel.RenderTransform = _addressPopupOffset;
        // Keep the first *visible* frame at the aligned attachment point.
        // Opacity does not change the Popup's native layout or input.
        panel.Opacity = 0;
        panel.SizeChanged += (_, _) => QueueAddressMenuPosition();
        panel.LayoutUpdated += (_, _) =>
        {
            if (_opticalPopup is { IsOpen: true } && ReferenceEquals(_opticalPopup.Child, panel) &&
                !AddressMenuIsAligned) QueueAddressMenuPosition();
        };
        if (_addressLayoutObserved) return;
        _addressLayoutObserved = true;
        RootGrid.SizeChanged += (_, _) => QueueAddressMenuPosition();
        AddressFieldBorder.SizeChanged += (_, _) => QueueAddressMenuPosition();
        RootGrid.ActualThemeChanged += (_, _) =>
        {
            if (_opticalPopup?.Child is Border menu) ApplyAddressMenuMaterial(menu);
        };
    }

    private bool AddressMenuIsAligned
    {
        get
        {
            if (_opticalPopup is not { IsOpen: true, Child: Border panel } ||
                RootGrid.ActualWidth < 100 || AddressFieldBorder.ActualWidth < 20) return false;
            try
            {
                var wanted = GetAddressMenuBounds();
                var actual = panel.TransformToVisual(RootGrid)
                    .TransformBounds(new Rect(0, 0, panel.ActualWidth, panel.ActualHeight));
                return Math.Abs(actual.Left - wanted.X) <= 2 && Math.Abs(actual.Top - wanted.Y) <= 2 &&
                    Math.Abs(actual.Right - (wanted.X + wanted.Width)) <= 2;
            }
            catch { return false; }
        }
    }

    private void QueueAddressMenuPosition()
    {
        if (_addressPopupPlacementQueued || _opticalPopup is not { IsOpen: true, Child: Border } ||
            RootGrid.ActualWidth < 100 || AddressFieldBorder.ActualWidth < 20) return;
        _addressPopupPlacementQueued = true;
        if (!DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.High, () =>
        {
            _addressPopupPlacementQueued = false;
            AlignAddressMenu();
        })) _addressPopupPlacementQueued = false;
    }

    private void AlignAddressMenu()
    {
        if (_opticalPopup is not { IsOpen: true, Child: Border panel } ||
            RootGrid.ActualWidth < 100 || AddressFieldBorder.ActualWidth < 20) return;
        try
        {
            var wanted = GetAddressMenuBounds();
            if (panel.MinWidth != 0) panel.MinWidth = 0;
            if (panel.MaxWidth != wanted.Width) panel.MaxWidth = wanted.Width;
            if (panel.Width != wanted.Width) panel.Width = wanted.Width;
            if (panel.MaxHeight != wanted.Height) panel.MaxHeight = wanted.Height;
            if (panel.ActualWidth < 1 || panel.ActualHeight < 1) return;
            var at = panel.TransformToVisual(RootGrid).TransformPoint(new Point());
            if (!double.IsFinite(at.X + at.Y)) return;

            // Correct the difference in one compositor frame. Never strip
            // the last working offset while the native Popup is on screen.
            var dx = wanted.X - at.X;
            var dy = wanted.Y - at.Y;
            if (Math.Abs(dx) > .5) _addressPopupOffset.X += dx;
            if (Math.Abs(dy) > .5) _addressPopupOffset.Y += dy;
            if (AddressMenuIsAligned)
            {
                if (panel.Child is ListView rows) SizeVisibleSearchRows(rows);
                QueueStartPageSearchFrost(panel);
                QueueWebsiteSearchFrost(panel);
                if (panel.Opacity < 1) panel.Opacity = 1;
                RevealAddressResults(panel);
            }
        }
        catch (ArgumentException) { /* Native popup is being detached. */ }
        catch (InvalidOperationException) { /* Wait for the next layout. */ }
    }

    private async Task<(bool Resized, bool AboveWeb, double Scale, string Detail)> VerifyCurrentAddressViewportAsync(Border frame)
    {
        var original = AppWindow.Size;
        var before = RootGrid.ActualWidth;
        var scale = RootGrid.XamlRoot?.RasterizationScale ?? 1;
        var above = RootGrid.XamlRoot is { } root && _opticalPopup is { IsOpen: true } popup &&
            VisualTreeHelper.GetOpenPopupsForXamlRoot(root).Contains(popup) &&
            ReferenceEquals(frame, popup.Child) && frame.Opacity > 0 &&
            VisualTreeHelper.GetParent(frame) != WebViewHost;
        var presenter = AppWindow.Presenter as Microsoft.UI.Windowing.OverlappedPresenter;
        var maximized = presenter?.State == Microsoft.UI.Windowing.OverlappedPresenterState.Maximized;
        try
        {
            if (maximized) presenter!.Restore();
            var targetWidth = Math.Max(700, original.Width - 160);
            if (targetWidth == original.Width) targetWidth += 120;
            AppWindow.Resize(new Windows.Graphics.SizeInt32(targetWidth, original.Height));
            for (var i = 0; i < 30 && (Math.Abs(RootGrid.ActualWidth - before) < 30 || !AddressMenuIsAligned); i++)
            {
                // Keep a temporary focus loss from the automated native-drag analogue
                // distinct from stale geometry. Reopen on the same rows if needed.
                if (!AddressBar.IsSuggestionListOpen && _liveAddressResults.Count > 0)
                    AddressBar.IsSuggestionListOpen = true;
                ObserveOpticalPopup();
                await Task.Delay(50);
            }
            var resized = Math.Abs(RootGrid.ActualWidth - before) >= 30 && AddressMenuIsAligned;
            return (resized, above, scale, $"initial={before:F0} resized={RootGrid.ActualWidth:F0} aligned={AddressMenuIsAligned}");
        }
        finally
        {
            AppWindow.Resize(original);
            if (maximized) presenter!.Maximize();
            await Task.Delay(120);
        }
    }

    internal async Task<(bool Light, bool Dark, bool Position, bool RowsStable, (bool Resized, bool AboveWeb, double Scale, string Detail) Viewport)> VerifyAddressGlassForTestAsync()
    {
        var original = RootGrid.RequestedTheme;
        var viewport = (Resized: false, AboveWeb: false, Scale: 1.0, Detail: "native layout never settled");
        try
        {
            var light = await Check(ElementTheme.Light);
            var dark = await Check(ElementTheme.Dark);
            return (light.Material, dark.Material, light.Position && dark.Position, light.RowsStable && dark.RowsStable, viewport);
        }
        finally { RootGrid.RequestedTheme = original; }

        async Task<(bool Material, bool Position, bool RowsStable)> Check(ElementTheme theme)
        {
            RootGrid.RequestedTheme = theme;
            PublishAddressResults(AddressBar, GetAddressSuggestions("=2+2"));
            try
            {
                AddressBar.IsSuggestionListOpen = true;
                for (var i = 0; i < 30; i++)
                {
                    ObserveOpticalPopup();
                    if (_opticalPopup is { IsOpen: true, SystemBackdrop: null, Child: Border panel } &&
                        panel.RequestedTheme == theme && panel.CornerRadius.Equals(new CornerRadius(17)) &&
                        panel.Child is ListView { Background: null, BorderBrush: null } &&
                        HasExpectedAddressPaint(panel) &&
                        (OpticalGlassAllowed() && !_isHighContrast ? panel.BorderBrush is LinearGradientBrush : panel.BorderBrush is SolidColorBrush) && AddressMenuIsAligned)
                    {
                        var origin = panel.TransformToVisual(RootGrid).TransformPoint(new Point());
                        for (var sample = 0; sample < 4; sample++)
                        {
                            // Simulate variable-height results on a single opening.
                            PublishAddressResults(AddressBar, Enumerable.Range(0, sample % 2 == 0 ? 6 : 2)
                                .Select(n => new AddressSuggestion(AddressKind.Calculator, $"= {n}", "Copy result",
                                    "Calculator", "\uE8EF", $"{n}")).ToList());
                            // The native popup is arranged on a separate compositor pass.
                            // Verify the same popup and exact anchor after that pass, not on a fixed frame.
                            await Task.Delay(55);
                            for (var layout = 0; layout < 8 && !AddressMenuIsAligned &&
                                 _opticalPopup is { IsOpen: true, Child: Border frame } &&
                                 ReferenceEquals(frame, panel); layout++)
                            {
                                QueueAddressMenuPosition();
                                await Task.Delay(35);
                            }
                            if (!AddressMenuIsAligned || _opticalPopup is not { SystemBackdrop: null, Child: Border stillOpen } ||
                                stillOpen.Child is not ListView { Background: null, BorderBrush: null } ||
                                !HasExpectedAddressPaint(stillOpen) ||
                                !ReferenceEquals(panel, stillOpen) || !ReferenceEquals(AddressBar.ItemsSource, _liveAddressResults))
                            {
                                Diagnostics.Log("INFO", $"Address row fixture: theme={theme}, sample={sample}, native open={_opticalPopup?.IsOpen}, aligned={AddressMenuIsAligned}.");
                                return (true, true, false);
                            }
                            var at = panel.TransformToVisual(RootGrid).TransformPoint(new Point());
                            if (Math.Abs(at.X - origin.X) > 3 || Math.Abs(at.Y - origin.Y) > 3)
                                return (true, true, false);
                        }
                        if (theme == ElementTheme.Dark) viewport = await VerifyCurrentAddressViewportAsync(panel);
                        return (true, true, true);
                    }
                    await Task.Delay(75);
                }
                var border = _opticalPopup?.Child as Border;
                Diagnostics.Log("INFO", $"Address glass check: requested={theme}; actual={border?.RequestedTheme}; width={border?.ActualWidth:F0}; aligned={AddressMenuIsAligned}");
                return (_opticalPopup?.SystemBackdrop is null && border is not null && border.RequestedTheme == theme && border.CornerRadius.Equals(new CornerRadius(17)), AddressMenuIsAligned, false);
            }
            finally
            {
                AddressBar.IsSuggestionListOpen = false;
                AddressBar.ItemsSource = null;
                await Task.Delay(100);
            }
        }
    }
}
