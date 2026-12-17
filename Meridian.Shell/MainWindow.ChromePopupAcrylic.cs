using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private void OnStyledContextTargetLoaded(object sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: BookmarkEntry } bookmark)
            ContextMenuAppearance.ApplySidebarButtonHover(bookmark);
        if (sender is FrameworkElement { ContextFlyout: MenuFlyout menu })
            InitializeContextMenuAcrylic(menu);
    }

    private void InitializeContextMenuAcrylic(MenuFlyout menu)
    {
        // Never allocate an independent acrylic window for a menu. With a
        // root-hosted presenter the material paints together with its items.
        menu.SystemBackdrop = null;
        menu.ShouldConstrainToRootBounds = true;
        RegisterContextPopupMotion(menu);
    }

    private void RefreshChromePopupAcrylic()
    {
        if (RootGrid.XamlRoot is not { } root) return;
        try
        {
            foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(root))
                if (popup.IsOpen && popup.Child is { } child) SetMenuPresenterAppearance(child, AddressMenuTheme, 0);
        }
        catch (InvalidOperationException) { /* Popup closed during enumeration. */ }
        catch (System.Runtime.InteropServices.COMException) { /* Native popup disconnected. */ }
    }
}
