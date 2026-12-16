using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.Web.WebView2.Core;
using Windows.Foundation;

namespace Meridian.Shell.Engine;

public sealed partial class WebView2TabEngine
{
    private MenuFlyout? _pageContextMenu;

    private void InstallPageContextMenus(CoreWebView2 core)
    {
        core.ContextMenuRequested += OnPageContextMenuRequested;
    }

    private void OnPageContextMenuRequested(CoreWebView2 sender, CoreWebView2ContextMenuRequestedEventArgs args)
    {
        // A WebView request, not a XAML RightTapped handler, is the source of truth.
        // This preserves a page cancelling the event and WebView deciding what belongs in it.
        if (args.Handled || _webView.XamlRoot is null || !_webView.IsLoaded ||
            _webView.ActualWidth <= 0 || _webView.ActualHeight <= 0)
            return;

        MenuFlyout? menu = null;
        Action? completeDeferral = null;
        bool completed = false;
        bool shown = false;
        void Complete()
        {
            if (completed) return;
            completed = true;
            _webView.Unloaded -= OnUnloaded;
            sender.NavigationStarting -= OnNavigation;
            if (menu is not null)
                menu.Closed -= OnClosed;
            if (ReferenceEquals(_pageContextMenu, menu))
                _pageContextMenu = null;
            completeDeferral?.Invoke();
        }
        void Dismiss()
        {
            try { menu?.Hide(); }
            finally { Complete(); }
        }
        void OnUnloaded(object o, RoutedEventArgs e) => Dismiss();
        void OnNavigation(CoreWebView2 o, CoreWebView2NavigationStartingEventArgs e) => Dismiss();
        void OnClosed(object? o, object e)
        {
            // Preserve the selected command if WinUI closes the popup before raising Click.
            if (!_webView.DispatcherQueue.TryEnqueue(Complete)) Complete();
        }
        void Select(int commandId)
        {
            if (!shown || completed) return;
            args.SelectedCommandId = commandId;
        }

        try
        {
            _pageContextMenu?.Hide();
            menu = new MenuFlyout { MenuFlyoutPresenterStyle = (Style)Application.Current.Resources["MeridianContextMenuPresenterStyle"] };
            int remaining = 300;
            if (!TryBuildWebMenu(args.MenuItems, menu.Items, Select, 0, ref remaining) || menu.Items.Count == 0)
                return;

            var location = args.Location;
            double scale = _webView.XamlRoot.RasterizationScale;
            if (scale <= 0 || !double.IsFinite(scale)) return;
            var anchor = new Point(Math.Clamp(location.X / scale, 0, Math.Max(0, _webView.ActualWidth - 1)),
                Math.Clamp(location.Y / scale, 0, Math.Max(0, _webView.ActualHeight - 1)));

            completeDeferral = args.GetDeferral().Complete;
            _pageContextMenu = menu;
            _webView.Unloaded += OnUnloaded;
            sender.NavigationStarting += OnNavigation;
            menu.Closed += OnClosed;
            MainWindow.PrepareContextMenuAcrylic(menu, _webView);
            menu.ShowAt(_webView, new FlyoutShowOptions
            {
                Position = anchor,
                Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft,
                ShowMode = FlyoutShowMode.Standard
            });
            if (!menu.IsOpen)
            {
                Complete();
                return;
            }
            args.Handled = true;
            shown = true;
        }
        catch
        {
            // An unsupported runtime, model or presenter must not remove the browser menu.
            if (!completed) args.Handled = false;
            Dismiss();
        }
    }

    private static bool TryBuildWebMenu(
        IEnumerable<CoreWebView2ContextMenuItem> source, IList<MenuFlyoutItemBase> target,
        Action<int> select, int depth, ref int remaining)
    {
        if (depth > 10) return false;
        string? radioGroup = null;
        foreach (var item in source)
        {
            if (--remaining < 0) return false;
            var kind = item.Kind;
            if (kind != CoreWebView2ContextMenuItemKind.Radio) radioGroup = null;
            if (kind == CoreWebView2ContextMenuItemKind.Separator)
            {
                target.Add(new MenuFlyoutSeparator());
                continue;
            }

            // An extension may provide SVG/bitmap icons. Keep its native menu rather
            // than presenting an incomplete item or decoding unbounded assets on right-click.
            if (item.Icon is not null) return false;
            if (kind is not (CoreWebView2ContextMenuItemKind.Command or CoreWebView2ContextMenuItemKind.CheckBox
                or CoreWebView2ContextMenuItemKind.Radio or CoreWebView2ContextMenuItemKind.Submenu))
                return false;

            var (label, accessKey) = ReadWebMenuLabel(item.Label);
            if (string.IsNullOrEmpty(label)) return false;
            if (kind == CoreWebView2ContextMenuItemKind.Submenu)
            {
                var submenu = new MenuFlyoutSubItem { Text = label, IsEnabled = item.IsEnabled };
                CompactPageMenuRow(submenu);
                if (accessKey is not null) submenu.AccessKey = accessKey;
                if (!TryBuildWebMenu(item.Children, submenu.Items, select, depth + 1, ref remaining))
                    return false;
                target.Add(submenu);
                continue;
            }

            var row = kind switch
            {
                CoreWebView2ContextMenuItemKind.CheckBox => new ToggleMenuFlyoutItem { IsChecked = item.IsChecked },
                CoreWebView2ContextMenuItemKind.Radio => new RadioMenuFlyoutItem
                {
                    GroupName = radioGroup ??= Guid.NewGuid().ToString("N"),
                    IsChecked = item.IsChecked
                },
                _ => new MenuFlyoutItem()
            };
            CompactPageMenuRow(row);
            row.Text = label;
            row.IsEnabled = item.IsEnabled;
            if (accessKey is not null) row.AccessKey = accessKey;
            string shortcut = item.ShortcutKeyDescription;
            if (!string.IsNullOrWhiteSpace(shortcut)) row.KeyboardAcceleratorTextOverride = shortcut;
            int commandId = item.CommandId;
            row.Click += (_, _) => select(commandId);
            target.Add(row);
        }
        return true;
    }

    private static void CompactPageMenuRow(MenuFlyoutItemBase row)
    {
        // Keep the native item template, focus visuals and UI Automation contract.
        // The larger system density remains available in contrast themes.
        try
        {
            if (new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast) return;
        }
        catch { return; }

        row.Padding = new Thickness(9, 3, 9, 3);
        row.MinHeight = 30;
    }
    internal static (string Label, string? AccessKey) ReadWebMenuLabel(string text)
    {
        var label = new StringBuilder(text.Length);
        string? key = null;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] != '&' || i + 1 >= text.Length)
            {
                label.Append(text[i]);
                continue;
            }
            char next = text[++i];
            label.Append(next);
            if (next != '&' && char.IsLetterOrDigit(next))
                key ??= char.ToUpperInvariant(next).ToString();
        }
        return (label.ToString(), key);
    }
}
