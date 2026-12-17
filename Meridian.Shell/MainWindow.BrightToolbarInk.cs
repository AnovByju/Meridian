using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private sealed record ToolbarWallpaperKey(string Css, string? Path, int Height, int Rows);
    private ToolbarWallpaperKey? _toolbarWallpaperPending;
    private (ToolbarWallpaperKey Key, double Brightness)? _toolbarWallpaperSample;
    private bool _brightToolbarInkApplied;
    private readonly Dictionary<(DependencyObject Element, DependencyProperty Property), object> _oldToolbarInk = new();
    internal static readonly Color BrightBackgroundInk = Color.FromArgb(255, 18, 20, 24);

    private async void RefreshBrightToolbarInk(Color? visiblePageTint)
    {
        if (_isHighContrast || !IsOwnStartPageDocument(ActiveTab?.Engine.State.Uri))
        {
            _toolbarWallpaperPending = null;
            ApplyBrightToolbarInk(!_isHighContrast && visiblePageTint is { } color &&
                ShouldDarkenBrightToolbar(ChromeLuminance(color), _brightToolbarInkApplied));
            return;
        }

        var (css, path) = ResolveStartPageWallpaper(CurrentTheme == ElementTheme.Dark);
        const int width = 112;
        var ratio = Math.Clamp(Math.Max(100, RootGrid.ActualWidth) / Math.Max(100, RootGrid.ActualHeight), .55, 3.6);
        var height = (int)Math.Round(width / ratio / 4) * 4;
        var rows = Math.Clamp((int)Math.Ceiling(height * TitleBarGrid.ActualHeight / Math.Max(1, RootGrid.ActualHeight)), 2, height / 3);
        var key = new ToolbarWallpaperKey(css, path, height, rows);
        if (_toolbarWallpaperSample is { } cached && cached.Key == key)
        {
            _toolbarWallpaperPending = null;
            ApplyBrightToolbarInk(ShouldDarkenBrightToolbar(cached.Brightness, _brightToolbarInkApplied));
            return;
        }
        if (_toolbarWallpaperPending == key) return;
        _toolbarWallpaperPending = key;
        try
        {
            var brightness = await Task.Run(async () =>
            {
                var pixels = path is null ? RasterStartPageField(css, width, height)
                    : await DecodeOverviewWallpaperAsync(path, width, height) ?? RasterStartPageField(css, width, height);
                return ToolbarStripBrightness(pixels, width, rows);
            });
            if (!ReferenceEquals(_toolbarWallpaperPending, key) || _isHighContrast ||
                !IsOwnStartPageDocument(ActiveTab?.Engine.State.Uri)) return;
            _toolbarWallpaperSample = (key, brightness);
            ApplyBrightToolbarInk(ShouldDarkenBrightToolbar(brightness, _brightToolbarInkApplied));
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(_toolbarWallpaperPending, key)) ApplyBrightToolbarInk(false);
            Diagnostics.Log("INFO", $"Toolbar brightness retained theme ink ({ex.GetType().Name}).");
        }
        finally
        {
            if (ReferenceEquals(_toolbarWallpaperPending, key)) _toolbarWallpaperPending = null;
        }
    }

    // Require most of the toolbar strip to be very bright, not one white spot.
    private static double ToolbarStripBrightness(byte[] pixels, int width, int rows)
    {
        var values = new double[width * rows];
        for (var i = 0; i < values.Length; i++)
            values[i] = ChromeLuminance(Color.FromArgb(255, pixels[i * 4 + 2], pixels[i * 4 + 1], pixels[i * 4]));
        Array.Sort(values);
        return values[(int)((values.Length - 1) * .30)];
    }

    private static bool ShouldDarkenBrightToolbar(double luminance, bool currentlyDarkened) =>
        luminance >= (currentlyDarkened ? .52 : .58);

    private void ApplyBrightToolbarInk(bool enabled)
    {
        if (!enabled)
        {
            if (!_brightToolbarInkApplied) return;
            _brightToolbarInkApplied = false;
            foreach (var ((element, property), previous) in _oldToolbarInk)
            {
                if (ReferenceEquals(previous, DependencyProperty.UnsetValue)) element.ClearValue(property);
                else element.SetValue(property, previous);
            }
            _oldToolbarInk.Clear();
        }
        else
        {
            var ink = new SolidColorBrush(BrightBackgroundInk);
            foreach (var control in new Control[]
            {
                SidebarButton, BackButton, ForwardButton, AddressBar, AddressZoomResetButton,
                AddressRefreshButton, DownloadsButton, ShareButton, NewTabButton, TabOverviewButton,
                PictureInPictureButton
            }) Put(control, Control.ForegroundProperty, ink);
            foreach (var label in new[] { AddressReadout, AddressInlineSuggestion })
                Put(label, TextBlock.ForegroundProperty, ink);
            foreach (var glyph in new[] { AddressEditGlyph, AddressSecurityIcon })
                Put(glyph, IconElement.ForegroundProperty, ink);
            if (FindAddressEditor(AddressBar) is { } editor) Put(editor, Control.ForegroundProperty, ink);
            if (_brightToolbarInkApplied) return;
            _brightToolbarInkApplied = true;
        }

        RefreshTabPalette();
        if (_isAddressEditing) UpdateAddressInlinePreview(SelectedSearchSuggestion);

        void Put(DependencyObject target, DependencyProperty property, Brush ink)
        {
            if (!_oldToolbarInk.TryAdd((target, property), target.ReadLocalValue(property))) return;
            target.SetValue(property, ink);
        }
    }
}
