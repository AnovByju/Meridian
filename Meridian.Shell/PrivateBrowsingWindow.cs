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
    private static readonly Lazy<Windows.UI.ViewManagement.AccessibilitySettings> Accessibility = new(() => new());
    private const string LandingCopy = "Meridian won't save your browsing history or restore these tabs. Site data is separate from your regular windows. Downloads can remain on this device, and websites and your network may still see your activity.";
    private string? _data;
    private const string PrivateSearchEngine = "duckduckgo";
    private readonly TabView _tabs = new() { Height = 42, IsAddTabButtonVisible = true, CanReorderTabs = true };
    private readonly Grid _pageSlot = new();
    private readonly TextBox _address = new() { PlaceholderText = "Search or enter website name" };
    private readonly Button _back = new() { Content = "‹", IsEnabled = false };
    private readonly Button _forward = new() { Content = "›", IsEnabled = false };
    private readonly Dictionary<TabViewItem, Page> _pages = [];
    private readonly Grid _shell;
    private Task<CoreWebView2Environment>? _environment;
    private bool _closing;
    private int _pendingTabs;

    internal static Uri ResolvePrivateAddress(string text) => AddressBarParser.Resolve(text, PrivateSearchEngine, null);

    private sealed class Page(TabViewItem tab, Grid host, Border landing, TextBlock title, TextBlock details)
    {
        internal TabViewItem Tab { get; } = tab;
        internal Grid Host { get; } = host;
        internal Border Landing { get; } = landing;
        internal TextBlock Title { get; } = title;
        internal TextBlock Details { get; } = details;
        internal WebView2? Web { get; set; }
        internal CoreWebView2? Core { get; set; }
        internal Uri? PendingDestination { get; set; }
        internal bool Starting { get; set; }
        internal bool Closed { get; set; }
    }

    internal PrivateBrowsingWindow(ElementTheme theme)
    {
        Title = "Meridian - Private Browsing";
        AppIcon.Apply(this);
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1000, 710));
        var shell = _shell = new Grid { RequestedTheme = theme };
        shell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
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
        Grid.SetRow(_pageSlot, 2);
        shell.Children.Add(_pageSlot);
        shell.ActualThemeChanged += (_, _) => ApplyColors();
        ApplyColors();
        MotionTokens.AttachWindowButtonFeedback(shell, null);
        Content = shell;

        _tabs.AddTabButtonClick += (_, _) => _ = AddTabAsync();
        _tabs.TabCloseRequested += (_, args) =>
        {
            if (args.Item is TabViewItem tab) CloseTab(tab);
        };
        _tabs.SelectionChanged += (_, _) => { SyncVisiblePage(); SyncAddress(); };
        _back.Click += (_, _) => { if (Selected?.Core is { CanGoBack: true } core) core.GoBack(); };
        _forward.Click += (_, _) => { if (Selected?.Core is { CanGoForward: true } core) core.GoForward(); };
        _address.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Enter) return;
            e.Handled = true;
            _ = SubmitAddressAsync(_address.Text);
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

    private void ApplyColors()
    {
        _shell.Background = PrivateBrush(23, 24, 29, 243, 244, 246);
        foreach (var page in _pages.Values) ApplyLandingColors(page);
    }

    private Microsoft.UI.Xaml.Media.SolidColorBrush PrivateBrush(byte dr, byte dg, byte db, byte lr, byte lg, byte lb,
        bool foreground = false)
    {
        if (Accessibility.Value.HighContrast)
        {
            var type = foreground ? Windows.UI.ViewManagement.UIColorType.Foreground : Windows.UI.ViewManagement.UIColorType.Background;
            return new(new Windows.UI.ViewManagement.UISettings().GetColorValue(type));
        }
        return new(_shell.ActualTheme == ElementTheme.Dark
            ? Windows.UI.Color.FromArgb(255, dr, dg, db) : Windows.UI.Color.FromArgb(255, lr, lg, lb));
    }

    private void ApplyLandingColors(Page page)
    {
        page.Host.Background = _shell.Background;
        page.Landing.Background = PrivateBrush(36, 37, 46, 255, 255, 255);
        page.Landing.BorderBrush = PrivateBrush(65, 67, 80, 216, 219, 226, foreground: true);
        page.Title.Foreground = PrivateBrush(246, 247, 251, 26, 30, 39, foreground: true);
        page.Details.Foreground = PrivateBrush(201, 205, 221, 67, 74, 92, foreground: true);
    }

    internal async Task<CoreWebView2?> AddTabAsync(Uri? initial = null, bool activate = true)
    {
        if (_closing) return null;
        // Do not create/attach a browser surface while showing the native landing page.
        // The address bar is usable even when the WebView2 runtime is cold or unavailable.
        var title = new TextBlock
        {
            Text = "Private Browsing", FontSize = 29, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap
        };
        var details = new TextBlock
        {
            Text = LandingCopy, FontSize = 15, TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center, MaxWidth = 484
        };
        var body = new StackPanel { Spacing = 12 };
        body.Children.Add(title);
        body.Children.Add(details);
        var landing = new Border
        {
            Child = body, Padding = new Thickness(26), Margin = new Thickness(18), MaxWidth = 580,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(18)
        };
        var host = new Grid { Visibility = Visibility.Collapsed };
        host.Children.Add(landing);
        // The stock TabView content presenter can measure to the landing card or to zero
        // when the card is hidden. Keep WebViews in our explicit, star-sized content row.
        var tab = new TabViewItem { Header = "Private Tab" };
        var page = new Page(tab, host, landing, title, details);
        ApplyLandingColors(page);
        _pages.Add(tab, page);
        _pageSlot.Children.Add(host);
        _tabs.TabItems.Add(tab);
        if (activate || _tabs.SelectedItem is null)
        {
            _tabs.SelectedItem = tab;
            FocusAddress();
        }
        SyncVisiblePage();
        return initial is not null && CanNavigate(initial) ? await NavigatePageAsync(page, initial) : null;
    }

    internal Task<CoreWebView2?> SubmitAddressAsync(string text)
    {
        if (_closing || Selected is not { } page || string.IsNullOrWhiteSpace(text))
            return Task.FromResult<CoreWebView2?>(null);
        var address = ResolvePrivateAddress(text);
        return CanNavigate(address) ? NavigatePageAsync(page, address) : Task.FromResult<CoreWebView2?>(null);
    }

    private async Task<CoreWebView2?> NavigatePageAsync(Page page, Uri address)
    {
        if (_closing || page.Closed) return null;
        if (page.Core is { } existing)
        {
            existing.Navigate(address.AbsoluteUri);
            return existing;
        }
        page.PendingDestination = address;
        if (page.Starting) return null;
        page.Starting = true;
        page.Details.Text = "Opening private page...";
        _pendingTabs++;
        try
        {
            var env = await (_environment ??= CreateEnvironmentAsync());
            if (_closing || page.Closed) return null;
            var view = new WebView2 { Visibility = Visibility.Collapsed };
            page.Web = view;
            page.Host.Children.Insert(0, view);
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
                page.Tab.Header = string.IsNullOrWhiteSpace(core.DocumentTitle) ? "Private Tab" : core.DocumentTitle;
            core.SourceChanged += (_, _) => { if (ReferenceEquals(Selected, page)) SyncAddress(); };
            core.HistoryChanged += (_, _) => { if (ReferenceEquals(Selected, page)) SyncAddress(); };
            core.NavigationStarting += (_, e) =>
            {
                if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) || !CanNavigate(uri)) e.Cancel = true;
            };
            core.NavigationCompleted += (_, e) =>
            {
                if (page.Closed) return;
                if (e.IsSuccess)
                {
                    view.Visibility = Visibility.Visible;
                    page.Landing.Visibility = Visibility.Collapsed;
                }
                else
                {
                    view.Visibility = Visibility.Collapsed;
                    page.Landing.Visibility = Visibility.Visible;
                    page.Details.Text = "This page couldn't load. Check the address or try a different site.";
                }
                if (ReferenceEquals(Selected, page)) SyncAddress();
            };
            await Engine.MiddleClickRoute.AttachAsync(core, uri =>
            {
                if (!_closing && !page.Closed && CanNavigate(uri)) _ = AddTabAsync(uri, activate: false);
            });
            if (_closing || page.Closed) return null;
            core.NewWindowRequested += (sender, e) =>
            {
                e.Handled = true;
                if (e.IsUserInitiated && Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) && CanNavigate(uri))
                    _ = AddTabAsync(uri);
            };
            core.LaunchingExternalUriScheme += (_, e) => e.Cancel = true;
            var target = page.PendingDestination ?? address;
            page.PendingDestination = null;
            core.Navigate(target.AbsoluteUri);
            return core;
        }
        catch (Exception ex)
        {
            page.Web?.Close();
            page.Web = null;
            page.Core = null;
            if (!_closing && !page.Closed)
            {
                page.Details.Text = "This private tab couldn't start. Close the private window and try again.";
                // Do not place an address, search or site content in a Meridian log.
                Diagnostics.Log("WARN", $"Private WebView initialization failed ({ex.GetType().Name}).");
            }
            return null;
        }
        finally
        {
            page.Starting = false;
            _pendingTabs--;
            if (_closing && _pendingTabs == 0 && _environment is not { IsCompletedSuccessfully: true })
                TryEraseDirectory();
        }
    }

    private async Task<CoreWebView2Environment> CreateEnvironmentAsync()
    {
        var path = _data ??= Directory.CreateTempSubdirectory("Meridian-Private-").FullName;
        var env = await CoreWebView2Environment.CreateWithOptionsAsync(null, path, new CoreWebView2EnvironmentOptions
        {
            AreBrowserExtensionsEnabled = false,
            AllowSingleSignOnUsingOSPrimaryAccount = false
        });
        if (!string.Equals(Path.GetFullPath(env.UserDataFolder), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("WebView2 overrode the private data path.");
        env.BrowserProcessExited += (_, _) =>
        {
            // An abnormal exit while this window remains in use must not remove its active directory.
            if (_closing) TryEraseDirectory();
        };
        return env;
    }

    private void SyncVisiblePage()
    {
        var selected = Selected;
        foreach (var page in _pages.Values)
            page.Host.Visibility = ReferenceEquals(page, selected) ? Visibility.Visible : Visibility.Collapsed;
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
        page.Web?.Close();
        _pageSlot.Children.Remove(page.Host);
        _tabs.TabItems.Remove(tab);
        if (_pages.Count == 0) Close();
    }

    private void EndSession()
    {
        _closing = true;
        foreach (var page in _pages.Values)
        {
            page.Closed = true;
            page.Web?.Close();
        }
        _pages.Clear();
        if (_pendingTabs == 0 && _environment is not { IsCompletedSuccessfully: true })
            TryEraseDirectory();
    }

    private void TryEraseDirectory()
    {
        try
        {
            if (_data is not { } path) return;
            var dir = new DirectoryInfo(path);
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
