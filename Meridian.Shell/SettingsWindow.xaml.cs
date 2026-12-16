using System.Diagnostics;
using System.Text.Json;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using Windows.Graphics;

namespace Meridian.Shell;

public sealed partial class SettingsWindow : Window
{
    private readonly MainWindow _main;
    private string _activePane = "General";
    private string _searchQuery = "";
    internal bool HasAboutLogo => PaneContentHost.Children.OfType<Image>().Any();
    internal bool HasAuthorCredit => PaneContentHost.Children.OfType<TextBlock>()
        .Any(text => text.Text.Contains("Anov Byju") && text.Text.Contains("GPTs"));

    public SettingsWindow(MainWindow main)
    {
        _main = main;
        InitializeComponent();
        PointerSpot.RegisterWindowSurface(SettingsRoot, SettingsSpotlightSurface);
        SettingsRoot.RequestedTheme = _main.Store.GetSetting("theme", "system") switch
        {
            "light" => ElementTheme.Light,
            "dark" => ElementTheme.Dark,
            _ => ElementTheme.Default
        };
        AppIcon.Apply(this);
        AppWindow.Resize(new SizeInt32(760, 560));
        RenderPane(_activePane);
    }

    internal void SelectPane(string paneName)
    {
        _activePane = paneName;
        RenderPane(paneName);
    }

    private void OnPaneTabClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string pane })
            SelectPane(pane);
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        _searchQuery = SettingsSearchBox.Text.Trim();
        RenderPane(_activePane);
    }

    private void RenderPane(string pane)
    {
        foreach (var child in PaneTabsPanel.Children.OfType<Button>())
        {
            var isSelected = string.Equals(child.Tag as string, pane, StringComparison.OrdinalIgnoreCase);
            child.FontWeight = isSelected ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
            if (!string.IsNullOrEmpty(_searchQuery))
            {
                var matches = PaneMatchesSearch(child.Tag as string ?? "", _searchQuery);
                child.Opacity = matches ? 1.0 : 0.45;
            }
            else
            {
                child.Opacity = 1.0;
            }
        }

        PaneContentHost.Children.Clear();
        AlignSettingsContent(pane);
        switch (pane)
        {
            case "General": BuildGeneralPane(); break;
            case "Appearance": BuildAppearancePane(); break;
            case "Tabs": BuildTabsPane(); break;
            case "Search": BuildSearchPane(); break;
            case "Privacy": BuildPrivacyPane(); break;
            case "Websites": BuildWebsitesPane(); break;
            case "Extensions": BuildExtensionsPane(); break;
            case "Profiles": BuildProfilesPane(); break;
            case "Advanced": BuildAdvancedPane(); break;
            case "About": BuildAboutPane(); break;
        }
    }

    private static bool PaneMatchesSearch(string pane, string query) => pane switch
    {
        "General" => "general startup new tab homepage downloads default browser".Contains(query, StringComparison.OrdinalIgnoreCase),
        "Appearance" => "appearance theme light dark glass window buttons animations".Contains(query, StringComparison.OrdinalIgnoreCase),
        "Tabs" => "tabs link opening ctrl click tab width trackpad touchpad pinch overview gesture".Contains(query, StringComparison.OrdinalIgnoreCase),
        "Search" => "search engine google bing duckduckgo custom url suggestions".Contains(query, StringComparison.OrdinalIgnoreCase),
        "Privacy" => "privacy tracking prevention clear history cookies automatic drafts save point form recovery".Contains(query, StringComparison.OrdinalIgnoreCase),
        "Websites" => "websites zoom popups camera microphone location notifications".Contains(query, StringComparison.OrdinalIgnoreCase),
        "Extensions" => "extensions addons".Contains(query, StringComparison.OrdinalIgnoreCase),
        "Profiles" => "profiles name symbol color favorites bookmarks windows tabs extensions".Contains(query, StringComparison.OrdinalIgnoreCase),
        "Advanced" => "advanced full url developer tools reset data folder export import".Contains(query, StringComparison.OrdinalIgnoreCase),
        "About" => "about version webview2 licenses".Contains(query, StringComparison.OrdinalIgnoreCase),
        _ => true
    };

    private void AddHeading(string text) =>
        PaneContentHost.Children.Add(new TextBlock { Text = text, FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) });

    private ComboBox AddComboRow(string label, string key, string defaultVal, (string Value, string Label)[] options, Action<string>? onChanged = null)
    {
        var current = _main.Store.GetSetting(key, defaultVal);
        if (!options.Any(o => o.Value == current))
        {
            current = defaultVal;
            _main.Store.SetSetting(key, defaultVal);
        }

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        row.Children.Add(new TextBlock { Text = label, Width = 200, VerticalAlignment = VerticalAlignment.Center });
        var combo = new ComboBox { Width = 240 };
        foreach (var opt in options)
            combo.Items.Add(new ComboBoxItem { Content = opt.Label, Tag = opt.Value });
        combo.SelectedIndex = Math.Max(0, Array.FindIndex(options, o => o.Value == current));
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is ComboBoxItem { Tag: string val })
            {
                _main.Store.SetSetting(key, val);
                onChanged?.Invoke(val);
            }
        };
        row.Children.Add(combo);
        PaneContentHost.Children.Add(row);
        return combo;
    }

    private CheckBox AddCheckRow(string label, string key, bool defaultVal, Action<bool>? onChanged = null)
    {
        var cb = new CheckBox { Content = label, IsChecked = _main.Store.GetBoolSetting(key, defaultVal) };
        cb.Checked += (_, _) => { _main.Store.SetSetting(key, "1"); onChanged?.Invoke(true); };
        cb.Unchecked += (_, _) => { _main.Store.SetSetting(key, "0"); onChanged?.Invoke(false); };
        PaneContentHost.Children.Add(cb);
        return cb;
    }

    private void BuildGeneralPane()
    {
        AddHeading("General");
        var recovery = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var quitWithWindows = new Button { Content = "Quit and save windows" };
        quitWithWindows.Click += (_, _) => _main.QuitAndSaveWindows();
        recovery.Children.Add(quitWithWindows);
        var restoreWindows = new Button { Content = "Restore Last Session", IsEnabled = _main.CanRestorePreviousWorkspace };
        restoreWindows.Click += async (_, _) =>
        {
            restoreWindows.IsEnabled = false;
            await _main.RestorePreviousWorkspaceAsync();
        };
        recovery.Children.Add(restoreWindows);
        PaneContentHost.Children.Add(recovery);
        AddComboRow("Meridian opens with:", "startup_behavior", _main.ProfileId == BrowserProfile.DefaultId ? "last_session" : "start_page",
            [("start_page", "Start Page"), ("last_session", "All windows from last session"), ("new_window", "A new window")]);
        AddComboRow("New tabs open with:", "new_tab_behavior", "start_page",
            [("start_page", "Start Page"), ("homepage", "Homepage"), ("empty", "Empty Page")]);

        var hpRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        hpRow.Children.Add(new TextBlock { Text = "Homepage:", Width = 200, VerticalAlignment = VerticalAlignment.Center });
        var hpBox = new TextBox { Width = 280, Text = _main.Store.GetSetting("homepage", "https://www.google.com") };
        hpBox.LostFocus += (_, _) =>
        {
            var val = hpBox.Text.Trim();
            if (string.IsNullOrEmpty(val)) val = "https://www.google.com";
            _main.Store.SetSetting("homepage", val);
            hpBox.Text = val;
        };
        hpRow.Children.Add(hpBox);
        PaneContentHost.Children.Add(hpRow);

        var dlDefault = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        var dlRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        dlRow.Children.Add(new TextBlock { Text = "Download location:", Width = 200, VerticalAlignment = VerticalAlignment.Center });
        var dlBox = new TextBox { Width = 280, Text = _main.Store.GetSetting("downloads_path", dlDefault) };
        dlBox.LostFocus += (_, _) =>
        {
            var val = dlBox.Text.Trim();
            if (string.IsNullOrEmpty(val)) val = dlDefault;
            _main.Store.SetSetting("downloads_path", val);
            dlBox.Text = val;
        };
        dlRow.Children.Add(dlBox);
        PaneContentHost.Children.Add(dlRow);

        var clearDlBtn = new Button { Content = "Clear Download List" };
        clearDlBtn.Click += (_, _) => _main.Store.Downloads.Clear();
        PaneContentHost.Children.Add(clearDlBtn);

        var defBtn = new Button { Content = "Set as Default Browser (Windows Settings)..." };
        defBtn.Click += (_, _) => Process.Start(new ProcessStartInfo("ms-settings:defaultapps") { UseShellExecute = true });
        PaneContentHost.Children.Add(defBtn);
    }

    private void BuildAppearancePane()
    {
        AddHeading("Appearance");
        var toolbar = new Button { Content = "Customize Toolbar…" };
        toolbar.Click += (_, _) =>
        {
            _main.Activate();
            _main.ShowToolbarCustomization();
        };
        PaneContentHost.Children.Add(toolbar);
        AddComboRow("Theme:", "theme", "system",
            [("system", "System"), ("light", "Light"), ("dark", "Dark")],
            val =>
            {
                var theme = val switch
                {
                    "light" => ElementTheme.Light,
                    "dark" => ElementTheme.Dark,
                    _ => ElementTheme.Default
                };
                SettingsRoot.RequestedTheme = theme;
                _ = _main.SetThemeAsync(theme);
            });

        AddComboRow("Glass intensity:", "glass_intensity", "medium",
            [("low", "Low"), ("medium", "Medium"), ("high", "High")]);

        AddComboRow("Window buttons:", "window_buttons", "safari",
            [("safari", "Safari style (left traffic lights)"), ("native", "Windows native")],
            val => _main.SetWindowButtonsStyle(val));

        AddComboRow("Animations:", "animations_mode", "system",
            [("system", "Follow Windows"), ("on", "On"), ("off", "Off")]);
    }

    private void BuildTabsPane()
    {
        AddHeading("Tabs");
        AddComboRow("Open pages in tabs instead of windows:", "tab_creation_policy", "automatically",
            [("automatically", "Automatically"), ("always", "Always"), ("never", "Never")]);
        AddCheckRow("Ctrl-click opens a link in a new tab", "ctrl_click_makes_tabs", true);
        AddCheckRow("Show vertical tabs", "vertical_tabs", false, _main.SetVerticalTabs);
        AddCheckRow("Use two-finger swipes for page history", "precision_touchpad_history_swipe", true,
            _ => _main.RefreshPrecisionTouchpadOverview());
        AddCheckRow("Use touchpad pinch for Tab Overview", "precision_touchpad_overview", false,
            _ => _main.RefreshPrecisionTouchpadOverview());
        PaneContentHost.Children.Add(new TextBlock
        {
            Text = "With a supported Windows Precision Touchpad, pinch in anywhere in Meridian to show all tabs, and pinch out to close the overview. Use Ctrl+scroll to zoom webpages.",
            TextWrapping = TextWrapping.Wrap
        });
        AddComboRow("Tab width:", "tab_width_mode", "equal",
            [("compact", "Compact"), ("equal", "Equal"), ("wide", "Wide")]);
    }

    private void BuildSearchPane()
    {
        AddHeading("Search");
        AddComboRow("Search engine:", "search_engine", "google",
            [("google", "Google"), ("bing", "Bing"), ("duckduckgo", "DuckDuckGo"), ("custom", "Custom URL")]);

        var tplRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        tplRow.Children.Add(new TextBlock { Text = "Custom URL template:", Width = 200, VerticalAlignment = VerticalAlignment.Center });
        var tplBox = new TextBox { Width = 280, PlaceholderText = "https://example.com/search?q={query}", Text = _main.Store.GetSetting("search_custom_url", "https://www.google.com/search?q={query}") };
        tplBox.LostFocus += (_, _) => _main.Store.SetSetting("search_custom_url", tplBox.Text.Trim());
        tplRow.Children.Add(tplBox);
        PaneContentHost.Children.Add(tplRow);

        AddCheckRow("Include search engine suggestions", "search_suggestions", true);
    }

    private void BuildPrivacyPane()
    {
        AddHeading("Privacy");
        AddCheckRow("Automatically save and recover form drafts", MainWindow.AutomaticDraftsSetting, false,
            _main.SetAutomaticDraftsForProfile);
        PaneContentHost.Children.Add(new TextBlock
        {
            Text = "Keeps supported text encrypted on this PC. Reopening the same page within 24 hours fills matching empty fields. Never used in private windows.",
            TextWrapping = TextWrapping.Wrap
        });
        var forgetDraft = new Button { Content = "Forget draft for current page…" };
        forgetDraft.Click += async (_, _) =>
        {
            if (SettingsRoot.XamlRoot is { } root) await _main.ForgetCurrentAutomaticDraftAsync(root);
        };
        PaneContentHost.Children.Add(forgetDraft);
        AddComboRow("Tracking prevention:", "tracking_prevention", "balanced",
            [("off", "Off"), ("basic", "Basic"), ("balanced", "Balanced"), ("strict", "Strict")]);

        AddComboRow("Cookie policy:", "cookie_policy", "block_third_party",
            [("allow_all", "Allow all cookies"), ("block_third_party", "Block third-party cookies"), ("block_all", "Block all cookies")]);

        var clearRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var rangeCombo = new ComboBox { Width = 180 };
        rangeCombo.Items.Add(new ComboBoxItem { Content = "Last hour", Tag = "1h" });
        rangeCombo.Items.Add(new ComboBoxItem { Content = "Last 24 hours", Tag = "24h" });
        rangeCombo.Items.Add(new ComboBoxItem { Content = "Last 7 days", Tag = "7d" });
        rangeCombo.Items.Add(new ComboBoxItem { Content = "All history", Tag = "all" });
        rangeCombo.SelectedIndex = 3;
        var clearBtn = new Button { Content = "Clear History & Site Data" };
        clearBtn.Click += (_, _) => _main.Store.ClearHistory();
        clearRow.Children.Add(rangeCombo);
        clearRow.Children.Add(clearBtn);
        PaneContentHost.Children.Add(clearRow);
    }

    private void BuildWebsitesPane()
    {
        AddHeading("Websites");
        PaneContentHost.Children.Add(new TextBlock { Text = "Per-site permissions (Zoom, Pop-ups, Camera, Microphone, Location, Notifications):", Opacity = 0.75 });
        var raw = _main.Store.GetSetting("site_settings", "");
        var sites = string.IsNullOrWhiteSpace(raw)
            ? new List<string> { "example.com | Zoom: 100% | Pop-ups: Block | Camera: Ask" }
            : raw.Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();

        foreach (var site in sites)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row.Children.Add(new TextBlock { Text = site, VerticalAlignment = VerticalAlignment.Center, Width = 440 });
            var rem = new Button { Content = "Remove", Tag = site };
            rem.Click += (_, _) =>
            {
                sites.Remove(site);
                _main.Store.SetSetting("site_settings", string.Join("\n", sites));
                RenderPane("Websites");
            };
            row.Children.Add(rem);
            PaneContentHost.Children.Add(row);
        }
    }

    private void BuildExtensionsPane()
    {
        AddHeading("Extensions & Diagnostics");
        var status = new TextBlock { Text = _main.AdGuardDisplayStatus, TextWrapping = TextWrapping.Wrap };
        PaneContentHost.Children.Add(status);
        var adGuardActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var install = new Button { Content = "Install or retry AdGuard" };
        var skip = new Button { Content = "Keep automatic install off" };
        var manage = new Button { Content = "Manage extensions" };
        void RefreshAdGuard()
        {
            status.Text = _main.AdGuardDisplayStatus;
            install.IsEnabled = !_main.AdGuardWasProvisioned && !_main.AdGuardIsInstalling;
            skip.IsEnabled = !_main.AdGuardWasProvisioned && !_main.AdGuardSkipped;
        }
        install.Click += async (_, _) =>
        {
            var installation = _main.ProvisionAdGuardAsync(explicitRequest: true);
            RefreshAdGuard();
            await installation;
            RefreshAdGuard();
        };
        skip.Click += (_, _) =>
        {
            try { _main.SkipAdGuardProvisioning(); RefreshAdGuard(); }
            catch (Exception ex) { status.Text = $"Could not save the preference: {ex.Message}"; }
        };
        manage.Click += async (sender, _) => await _main.ShowExtensionsManagerAsync((FrameworkElement)sender, WinRT.Interop.WindowNative.GetWindowHandle(this));
        adGuardActions.Children.Add(install);
        adGuardActions.Children.Add(skip);
        adGuardActions.Children.Add(manage);
        PaneContentHost.Children.Add(adGuardActions);
        RefreshAdGuard();
        string wv2Ver;
        try { wv2Ver = CoreWebView2Environment.GetAvailableBrowserVersionString(); }
        catch { wv2Ver = "Unavailable"; }
        PaneContentHost.Children.Add(new TextBlock { Text = $"Extensions Environment Enabled: {Engine.WebView2EngineFactory.ExtensionsEnvironmentEnabled}" });
        PaneContentHost.Children.Add(new TextBlock { Text = $"WebView2 Version: {wv2Ver}", Opacity = 0.85 });
        var err = string.IsNullOrEmpty(Engine.WebView2EngineFactory.LastExtensionInitError)
            ? "None"
            : Engine.WebView2EngineFactory.LastExtensionInitError;
        PaneContentHost.Children.Add(new TextBlock { Text = $"Last Init Error: {err}", Opacity = 0.85, TextWrapping = TextWrapping.Wrap });

        var reloadBtn = new Button { Content = "Reload Open Tabs" };
        reloadBtn.Click += (_, _) =>
        {
            foreach (var t in _main.Tabs)
                t.Engine.Reload();
        };
        PaneContentHost.Children.Add(reloadBtn);
    }

    private void BuildAdvancedPane()
    {
        AddHeading("Advanced");
        AddCheckRow("Show full website address", "show_full_url", false);
        AddCheckRow("Show features for web developers (Developer Tools)", "developer_tools", false);

        var btns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var resetBtn = new Button { Content = "Reset Settings to Defaults" };
        resetBtn.Click += (_, _) =>
        {
            _main.Store.SetSetting("theme", "system");
            _main.Store.SetSetting("window_buttons", "safari");
            _main.Store.SetSetting("show_full_url", "0");
            _main.SetWindowButtonsStyle("safari");
            SettingsRoot.RequestedTheme = ElementTheme.Default;
            _ = _main.SetThemeAsync(ElementTheme.Default);
            RenderPane("Advanced");
        };
        var openDataBtn = new Button { Content = "Open Data Folder" };
        openDataBtn.Click += (_, _) =>
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Meridian");
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo("explorer.exe", dir) { UseShellExecute = true });
        };
        btns.Children.Add(resetBtn);
        btns.Children.Add(openDataBtn);
        PaneContentHost.Children.Add(btns);
    }

    private void BuildAboutPane()
    {
        AddHeading("About Meridian");
        PaneContentHost.Children.Add(new Image
        {
            Width = 72,
            Height = 72,
            HorizontalAlignment = HorizontalAlignment.Left,
            Stretch = Stretch.Uniform,
            Source = new BitmapImage(new Uri(AppIcon.LogoPath))
        });
        string wv2Ver;
        try { wv2Ver = CoreWebView2Environment.GetAvailableBrowserVersionString(); }
        catch { wv2Ver = "Unavailable"; }
        PaneContentHost.Children.Add(new TextBlock { Text = "Meridian Browser — Version 1.0.0" });
        PaneContentHost.Children.Add(new TextBlock { Text = "Made by Anov Byju with help from GPTs.", Opacity = 0.8 });
        PaneContentHost.Children.Add(new TextBlock { Text = $"WebView2 Runtime: {wv2Ver}", Opacity = 0.8 });
        PaneContentHost.Children.Add(new TextBlock { Text = "Licenses: WinUI 3 (MIT), Microsoft.Web.WebView2, Inter Font (OFL 1.1).", TextWrapping = TextWrapping.Wrap, Opacity = 0.75 });
    }
}
