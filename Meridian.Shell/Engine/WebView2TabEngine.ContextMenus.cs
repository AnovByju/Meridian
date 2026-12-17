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
    internal Action<MenuFlyoutPresenter>? StylePageContextMenu { get; set; }
    private Action? _dismissPageContextMenu;

    private void InstallPageContextMenus(CoreWebView2 core)
    {
        // Keep the owned projection for the operation's lifetime checks.
        // A WinRT event can project the same native sender as a different wrapper.
        core.ContextMenuRequested += (_, args) =>
        {
            if (ReferenceEquals(_core, core)) OnPageContextMenuRequested(core, args);
        };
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
        bool completed = false, opened = false;
        int? selectedCommand = null;
        ImageSaveTarget? imageTarget = null;
        bool saveImageSelected = false;
        var clickLocation = args.Location;
        var originalDocument = sender.Source;

        async void Complete()
        {
            if (completed) return;
            completed = true;
            _webView.Unloaded -= OnUnloaded;
            sender.NavigationStarting -= OnNavigation;
            if (menu is not null)
            {
                menu.Opened -= OnOpened;
                menu.Closed -= OnClosed;
            }
            if (ReferenceEquals(_pageContextMenu, menu))
            {
                _pageContextMenu = null;
                _dismissPageContextMenu = null;
            }

            try
            {
                if (selectedCommand is { } command)
                {
                    var target = imageTarget;
                    if (saveImageSelected && (target is null || target.Image.Scheme == "data" &&
                        target.Image.OriginalString.StartsWith("data:image/png", StringComparison.OrdinalIgnoreCase) &&
                        !TryDecodeContextPng(target.Image.OriginalString, out _)))
                        target = await TryFindContextPngAtClickAsync(sender, clickLocation, originalDocument) ?? target;
                    if (!(saveImageSelected && target is not null && await TrySaveMenuImageAsync(sender, target)))
                        args.SelectedCommandId = command;
                }
            }
            catch (Exception ex) when (ex is ObjectDisposedException or System.Runtime.InteropServices.COMException)
            {
                Diagnostics.Log("INFO", $"WebView menu target closed before accepting its command ({ex.GetType().Name}).");
            }
            finally
            {
                try { completeDeferral?.Invoke(); }
                catch (Exception ex) when (ex is ObjectDisposedException or System.Runtime.InteropServices.COMException)
                { /* The owning WebView may already have closed. */ }
            }
        }

        void Dismiss()
        {
            try { menu?.Hide(); }
            catch (Exception ex) when (ex is ObjectDisposedException or System.Runtime.InteropServices.COMException)
            { /* The native presenter may already have closed. */ }
            finally { Complete(); }
        }

        void OnUnloaded(object o, RoutedEventArgs e) => Dismiss();
        void OnNavigation(CoreWebView2 o, CoreWebView2NavigationStartingEventArgs e) => Dismiss();

        void OnOpened(object? o, object e)
        {
            opened = true;
            if (StylePageContextMenu is null || menu is null) return;
            var visibleMenu = menu;
            // The root may already have completed layout when this WebView
            // popup opens. Style its own presenter instead of waiting for
            // a future browser window layout change.
            _webView.DispatcherQueue.TryEnqueue(async () =>
            {
                var row = visibleMenu.Items.FirstOrDefault(item => item is not MenuFlyoutSeparator);
                for (var attempt = 0; attempt < 12 && ReferenceEquals(_pageContextMenu, visibleMenu) && visibleMenu.IsOpen; attempt++)
                {
                    for (DependencyObject? parent = row; parent is not null;
                        parent = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(parent))
                    {
                        if (parent is not MenuFlyoutPresenter { ActualWidth: > 8, ActualHeight: > 8 } presenter) continue;
                        StylePageContextMenu?.Invoke(presenter);
                        return;
                    }
                    await Task.Delay(16);
                }
            });
        }

        async void OnClosed(object? o, object e)
        {
            // Native menu dismissal can precede the item's routed Click.
            // Keep the WebView operation alive for that input turn on WinUI.
            await Task.Delay(160);
            Complete();
        }

        void Select(int commandId, string commandName)
        {
            if (completed || selectedCommand.HasValue) return;
            selectedCommand = commandId;
            saveImageSelected = commandName == "saveImageAs";
            // Finish the WebView deferral after the host menu releases input,
            // so commands that open a picker or another window can take focus.
            if (!_webView.DispatcherQueue.TryEnqueue(() =>
            {
                try
                {
                    if (menu?.IsOpen == true) { menu.Hide(); return; }
                }
                catch (Exception ex) when (ex is ObjectDisposedException or System.Runtime.InteropServices.COMException) { }
                Complete();
            })) Complete();
        }

        try
        {
            _dismissPageContextMenu?.Invoke();

            menu = new MenuFlyout { MenuFlyoutPresenterStyle = (Style)Application.Current.Resources["MeridianContextMenuPresenterStyle"] };
            int remaining = 300;
            if (!TryBuildWebMenu(args.MenuItems, menu.Items, Select, 0, ref remaining) || menu.Items.Count == 0)
                return;
            if (menu.Items.OfType<MenuFlyoutItem>().Any(row => row.Tag is "saveImageAs"))
                imageTarget = TryGetImageSaveTarget(sender, args);

            var location = args.Location;
            double scale = _webView.XamlRoot.RasterizationScale;
            if (scale <= 0 || !double.IsFinite(scale)) return;
            var anchor = new Point(Math.Clamp(location.X / scale, 0, Math.Max(0, _webView.ActualWidth - 1)),
                Math.Clamp(location.Y / scale, 0, Math.Max(0, _webView.ActualHeight - 1)));

            completeDeferral = args.GetDeferral().Complete;
            args.Handled = true;
            _pageContextMenu = menu;
            _dismissPageContextMenu = Dismiss;
            _webView.Unloaded += OnUnloaded;
            sender.NavigationStarting += OnNavigation;
            menu.Opened += OnOpened;
            menu.Closed += OnClosed;
            // Keep command input in the browser's XAML root. A separate
            // acrylic popup window can have a different activation/input
            // state from the WebView. The shared style still supplies glass.
            menu.ShouldConstrainToRootBounds = true;
            menu.AreOpenCloseAnimationsEnabled = false;
            menu.ShowAt(_webView, new FlyoutShowOptions
            {
                Position = anchor,
                Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft,
                ShowMode = FlyoutShowMode.Standard
            });
            // ShowAt can finish its presenter asynchronously. Checking IsOpen on
            // this stack can complete WebView's command before an item is clicked.
            _ = CheckPresentedAsync();
        }
        catch (Exception ex)
        {
            // An unsupported runtime, model or presenter must not remove the browser menu.
            Diagnostics.Log("INFO", $"WebView custom menu unavailable ({ex.GetType().Name}); using the native menu.");

            if (!completed) args.Handled = false;
            Dismiss();
        }

        async Task CheckPresentedAsync()
        {
            await Task.Delay(500);
            if (completed) return;
            if (selectedCommand.HasValue) { Dismiss(); return; }
            // A menu that opened and was dismissed is not a failure: do not
            // put another menu under the pointer after Escape or an outside click.
            if (opened) return;
            try
            {
                if (menu?.IsOpen == true) return;
                args.Handled = false;
                Complete();
            }
            catch (Exception ex) when (ex is ObjectDisposedException or System.Runtime.InteropServices.COMException)
            {
                Complete();
            }
        }
    }

    private static bool TryBuildWebMenu(
        IEnumerable<CoreWebView2ContextMenuItem> source, IList<MenuFlyoutItemBase> target,
        Action<int, string> select, int depth, ref int remaining)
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

            // A decorative icon must not send the entire menu back to Chromium.
            // Keep the label and command; don't read or decode icon streams.
            if (kind is not (CoreWebView2ContextMenuItemKind.Command or CoreWebView2ContextMenuItemKind.CheckBox
                or CoreWebView2ContextMenuItemKind.Radio or CoreWebView2ContextMenuItemKind.Submenu))
                return false;

            var (label, accessKey) = ReadWebMenuLabel(item.Label);
            if (string.IsNullOrEmpty(label)) return false;
            if (kind == CoreWebView2ContextMenuItemKind.Submenu)
            {
                var submenu = new MenuFlyoutSubItem { Text = label, IsEnabled = item.IsEnabled };
                ContextMenuAppearance.ApplyRow(submenu);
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
            ContextMenuAppearance.ApplyRow(row);
            row.Text = label;
            var commandName = item.Name;
            row.Tag = commandName;
            row.Icon = ContextMenuAppearance.CreateCommandIcon(commandName);
            row.IsEnabled = item.IsEnabled;
            if (accessKey is not null) row.AccessKey = accessKey;
            string shortcut = item.ShortcutKeyDescription;
            if (!string.IsNullOrWhiteSpace(shortcut)) row.KeyboardAcceleratorTextOverride = shortcut;
            int commandId = item.CommandId;
            row.Command = new RendererMenuCommand(() => select(commandId, commandName));
            row.Click += (_, _) => select(commandId, commandName);
            target.Add(row);
        }
        return true;
    }

    private sealed class RendererMenuCommand(Action invoke) : System.Windows.Input.ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => invoke();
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
