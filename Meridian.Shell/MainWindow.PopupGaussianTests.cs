using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    internal async Task<bool> VerifySharedPopupGaussianForTestAsync()
    {
        if (!OpticalGlassAllowed()) return true;
        if (RootGrid.XamlRoot is not { } root) return false;
        var theme = RootGrid.RequestedTheme;
        var menu = new MenuFlyout
        {
            MenuFlyoutPresenterStyle = (Style)Application.Current.Resources["MeridianContextMenuPresenterStyle"]
        };
        var invoked = false;
        var command = new MenuFlyoutItem { Text = "Gaussian fixture" };
        command.Click += (_, _) => invoked = true;
        menu.Items.Add(command);
        try
        {
            foreach (var appearance in new[] { ElementTheme.Light, ElementTheme.Dark })
            {
                RootGrid.RequestedTheme = appearance;
                menu.ShowAt(AddressBar);
                MenuFlyoutPresenter? actual = null;
                for (var attempt = 0; attempt < 20; attempt++)
                {
                    actual = VisualTreeHelper.GetOpenPopupsForXamlRoot(root)
                        .Where(p => p.IsOpen && p.Child is not null)
                        .Select(p => FindPresenter(p.Child)).FirstOrDefault(p => p is not null);
                    if (actual is not null && HasGlass(actual, appearance)) break;
                    await Task.Delay(40);
                }
                if (actual is null || !HasGlass(actual, appearance) ||
                    menu.Items.Count != 1 || !ReferenceEquals(menu.Items[0], command)) return false;
                if (appearance == ElementTheme.Dark)
                {
                    var peer = new Microsoft.UI.Xaml.Automation.Peers.MenuFlyoutItemAutomationPeer(command);
                    if (peer.GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke) is not
                        Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider invoke) return false;
                    invoke.Invoke();
                    for (var attempt = 0; attempt < 10 && !invoked; attempt++) await Task.Delay(35);
                }
                menu.Hide();
                await Task.Delay(100);
            }
            return invoked;
        }
        finally
        {
            menu.Hide();
            RootGrid.RequestedTheme = theme;
        }

        static bool HasGlass(MenuFlyoutPresenter presenter, ElementTheme appearance) =>
            presenter.Background is ImageBrush { Opacity: > .75 and < .95 } ||
            presenter.Background is PopupGaussianBrush { IsGaussianActive: true } effect &&
                effect.FallbackColor.R == (appearance == ElementTheme.Dark ? 44 : 244);

        static MenuFlyoutPresenter? FindPresenter(DependencyObject node)
        {
            if (node is MenuFlyoutPresenter presenter) return presenter;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                if (FindPresenter(VisualTreeHelper.GetChild(node, i)) is { } candidate) return candidate;
            return null;
        }
    }
}
