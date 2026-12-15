using Meridian.Core.Engine;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.Web.WebView2.Core;
using Windows.System;

namespace Meridian.Shell;

/// <summary>Private windows never construct a MainWindow or open a Meridian profile store.</summary>
internal sealed class PrivateBrowsingWindow : Window
{
    private const string PrivateProfile = "MeridianPrivateSession";
    private readonly string _data = Directory.CreateTempSubdirectory("Meridian-Private-").FullName;
    private readonly string? _searchEngine;
    private readonly string? _searchTemplate;
    private readonly TabView _tabs = new() { IsAddTabButtonVisible = true, CanReorderTabs = true };
    private readonly TextBox _address = new() { PlaceholderText = "Search or enter website name" };
    private readonly Button _back = new() { Content = "‹", IsEnabled = false };
    private readonly Button _forward = new() { Content = "›", IsEnabled = false };
    private readonly Dictionary<TabViewItem, Page> _pages = [];
    private Task<CoreWebView2Environment>? _environment;
    private bool _closing;
    private int _pendingTabs;

    private sealed class Page(WebView2 web, TextBlock message)
    {
        internal WebView2 Web { get; } = web;
        internal TextBlock Message { get; } = message;
        internal CoreWebView2? Core { get; set; }
        internal Uri? PendingDestination { get; set; }
        internal bool Closed { get; set; }
    }

    internal PrivateBrowsingWindow(ElementTheme theme, string? searchEngine, string? searchTemplate)
    {
        _searchEngine = searchEngine;
        _searchTemplate = searchTemplate;
        Title = "Meridian - Private Browsing";
        AppIcon.Apply(this);
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1000, 710));
        var shell = new Grid { RequestedTheme = theme };
        shell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        shell.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var bar = new Grid { Margin = new Thickness(12, 8, 12, 8), ColumnSpacing = 6 };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_back, "Back");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_forward, "Forward");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_address, "Private address bar");
        bar.Children.Add(_back);
        Grid.SetColumn(_forward, 1);
        bar.Children.Add(_forward);
        Grid.SetColumn(_address, 2);
        bar.Children.Add(_address);
        var badge = new TextBlock
        {
            Text = "Private Browsing", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0)
        };
        Grid.SetColumn(badge, 3);
        bar.Children.Add(badge);
        shell.Children.Add(bar);
        Grid.SetRow(_tabs, 1);
        shell.Children.Add(_tabs);
        Content = shell;

        _tabs.AddTabButtonClick += (_, _) => _ = AddTabAsync();
        _tabs.TabCloseRequested += (_, args) =>
        {
            if (args.Item is TabViewItem tab) CloseTab(tab);
        };
        _tabs.SelectionChanged += (_, _) => SyncAddress();
        _back.Click += (_, _) => { if (Selected?.Core is { CanGoBack: true } core) core.GoBack(); };
        _forward.Click += (_, _) => { if (Selected?.Core is { CanGoForward: true } core) core.GoForward(); };
        _address.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Enter || string.IsNullOrWhiteSpace(_address.Text)) return;
            e.Handled = true;
            var uri = AddressBarParser.Resolve(_address.Text, _searchEngine, _searchTemplate);
            if (CanNavigate(uri) && Selected is { } page)
            {
                if (page.Core is { } core) core.Navigate(uri.AbsoluteUri);
                else page.PendingDestination = uri;
            }
        };
        AddShortcut(shell, VirtualKey.T, VirtualKeyModifiers.Control, () => _ = AddTabAsync());
        AddShortcut(shell, VirtualKey.N, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, () => _ = AddTabAsync());
        AddShortcut(shell, VirtualKey.L, VirtualKeyModifiers.Control, FocusAddress);
        AddShortcut(shell, VirtualKey.W, VirtualKeyModifiers.Control, () =>
        {
            if (_tabs.SelectedItem is TabViewItem tab) CloseTab(tab);
        });
        Closed += (_, _) => EndSession();
    }

    private static void AddShortcut(UIElement element, VirtualKey key, VirtualKeyModifiers modifiers, Action run)
    {
        var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
        accelerator.Invoked += (_, e) => { e.Handled = true; run(); };
        element.KeyboardAccelerators.Add(accelerator);
    }

    private static bool CanNavigate(Uri uri) =>
        (uri.Scheme is "https" or "http") && string.IsNullOrEmpty(uri.UserInfo);

    private Page? Selected => _tabs.SelectedItem is TabViewItem tab ? _pages.GetValueOrDefault(tab) : null;

    internal async Task<CoreWebView2?> AddTabAsync(Uri? initial = null)
    {
        if (_closing) return null;
        var view = new WebView2 { Visibility = Visibility.Collapsed };
        var message = new TextBlock
        {
            Text = "Private Browsing\n\nMeridian won’t save your browsing history or restore these tabs. Site data is isolated from your regular windows. Files you download can remain on this device. Websites and your network may still see your activity.",
            TextWrapping = TextWrapping.Wrap, MaxWidth = 560, Margin = new Thickness(28),
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center
        };
        var pane = new Grid();
        pane.Children.Add(view);
        pane.Children.Add(message);
        var tab = new TabViewItem { Header = "Private Tab", Content = pane };
        var page = new Page(view, message);
        _pages.Add(tab, page);
        _tabs.TabItems.Add(tab);
        _tabs.SelectedItem = tab;
        FocusAddress();
        _pendingTabs++;
        try
        {
            var env = await (_environment ??= CreateEnvironmentAsync());
            if (_closing || page.Closed) return null;
            var options = env.CreateCoreWebView2ControllerOptions();
            options.ProfileName = PrivateProfile;
            options.IsInPrivateModeEnabled = true;
            await view.EnsureCoreWebView2Async(env, options);
            if (_closing || page.Closed) return null;
            var core = view.CoreWebView2;
            if (core is null || !core.Profile.IsInPrivateModeEnabled)
                throw new InvalidOperationException("WebView2 did not provide an InPrivate profile.");

            core.Profile.IsPasswordAutosaveEnabled = false;
            core.Profile.IsGeneralAutofillEnabled = false;
            page.Core = core;
            core.DocumentTitleChanged += (_, _) =>
                tab.Header = string.IsNullOrWhiteSpace(core.DocumentTitle) ? "Private Tab" : core.DocumentTitle;
            core.SourceChanged += (_, _) => { if (ReferenceEquals(Selected, page)) SyncAddress(); };
            core.HistoryChanged += (_, _) => { if (ReferenceEquals(Selected, page)) SyncAddress(); };
            core.NavigationStarting += (_, e) =>
            {
                if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) || !CanNavigate(uri)) { e.Cancel = true; return; }
                view.Visibility = Visibility.Visible;
                message.Visibility = Visibility.Collapsed;
            };
            core.NewWindowRequested += (sender, e) =>
            {
                e.Handled = true;
                if (e.IsUserInitiated && Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) && CanNavigate(uri))
                    _ = AddTabAsync(uri);
            };
            core.LaunchingExternalUriScheme += (_, e) => e.Cancel = true;
            if ((page.PendingDestination ?? initial) is { } target && CanNavigate(target))
                core.Navigate(target.AbsoluteUri);
            page.PendingDestination = null;
            return core;
        }
        catch (Exception ex)
        {
            view.Close();
            if (!_closing && !page.Closed)
            {
                message.Text = "This private tab couldn’t start. Close the private window and try again.";
                // Do not place an address, search or site content in a Meridian log.
                Diagnostics.Log("WARN", $"Private WebView initialization failed ({ex.GetType().Name}).");
            }
            return null;
        }
        finally
        {
            _pendingTabs--;
            if (_closing && _pendingTabs == 0 && _environment is not { IsCompletedSuccessfully: true })
                TryEraseDirectory();
        }
    }

    private async Task<CoreWebView2Environment> CreateEnvironmentAsync()
    {
        var env = await CoreWebView2Environment.CreateWithOptionsAsync(null, _data, new CoreWebView2EnvironmentOptions
        {
            AreBrowserExtensionsEnabled = false,
            AllowSingleSignOnUsingOSPrimaryAccount = false
        });
        if (!string.Equals(Path.GetFullPath(env.UserDataFolder), Path.GetFullPath(_data), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("WebView2 overrode the private data path.");
        env.BrowserProcessExited += (_, _) =>
        {
            // An abnormal exit while this window remains in use must not remove its active directory.
            if (_closing) TryEraseDirectory();
        };
        return env;
    }

    private void SyncAddress()
    {
        var core = Selected?.Core;
        _address.Text = core?.Source is { Length: > 0 } address && address != "about:blank" ? address : "";
        _back.IsEnabled = core?.CanGoBack == true;
        _forward.IsEnabled = core?.CanGoForward == true;
    }

    private void FocusAddress()
    {
        _address.Focus(FocusState.Programmatic);
        _address.SelectAll();
    }

    private void CloseTab(TabViewItem tab)
    {
        if (!_pages.Remove(tab, out var page)) return;
        page.Closed = true;
        page.Web.Close();
        _tabs.TabItems.Remove(tab);
        if (_pages.Count == 0) Close();
    }

    private void EndSession()
    {
        _closing = true;
        foreach (var page in _pages.Values)
        {
            page.Closed = true;
            page.Web.Close();
        }
        _pages.Clear();
        if (_pendingTabs == 0 && _environment is not { IsCompletedSuccessfully: true })
            TryEraseDirectory();
    }

    private void TryEraseDirectory()
    {
        try
        {
            var dir = new DirectoryInfo(_data);
            var parent = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar);
            if (dir.Exists && string.Equals(dir.Parent?.FullName, parent, StringComparison.OrdinalIgnoreCase)
                && dir.Name.StartsWith("Meridian-Private-", StringComparison.Ordinal)
                && (dir.Attributes & FileAttributes.ReparsePoint) == 0)
                dir.Delete(recursive: true);
        }
        catch (IOException) { /* An interrupted or busy runtime may retain its temporary folder; never reopen it. */ }
        catch (UnauthorizedAccessException) { /* Off-the-record site data is not restored from a temporary folder. */ }
    }
}
