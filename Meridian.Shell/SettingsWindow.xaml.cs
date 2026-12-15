using System.Diagnostics;
using System.Text.Json;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Windows.UI.ViewManagement;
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
        ContinuousCorners.Observe(SettingsRoot);
        AppIcon.Apply(this);
        if (_main.Content is FrameworkElement chrome)
            SettingsRoot.RequestedTheme = chrome.RequestedTheme;
        InitializePaneNavigation();
        SettingsRoot.ActualThemeChanged += (_, _) => UpdatePaneNavigation(_activePane);
        AppWindow.Resize(new SizeInt32(900, 600));
        RenderPane(_activePane);
    }

    internal void SelectPane(string paneName)
    {
        var changed = !string.Equals(_activePane, paneName, StringComparison.Ordinal);
        _activePane = paneName;
        RenderPane(paneName);
        if (changed) SettingsPaneScroll.ChangeView(null, 0, null, true);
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

    private sealed record SettingsCategoryVisual(Button Button, FontIcon Icon, TextBlock Label);
    private readonly List<SettingsCategoryVisual> _settingsCategories = new();

    private void InitializePaneNavigation()
    {
        foreach (var button in PaneTabsPanel.Children.OfType<Button>())
        {
            if (button.Tag is not string title) continue;
            var glyph = title switch
            {
                "General" => "\uE713",
                "Appearance" => "\uE790",
                "Tabs" => "\uE8A7",
                "Search" => "\uE721",
                "Privacy" => "\uEA18",
                "Websites" => "\uE774",
                "Extensions" => "\uEA86",
                "Profiles" => "\uE77B",
                "Advanced" => "\uE9D9",
                _ => "\uE946"
            };
            AutomationProperties.SetName(button, title);
            var icon = new FontIcon { Glyph = glyph, FontSize = 20, HorizontalAlignment = HorizontalAlignment.Center };
            var label = new TextBlock { Text = title, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center };
            AutomationProperties.SetAccessibilityView(icon, AccessibilityView.Raw);
            AutomationProperties.SetAccessibilityView(label, AccessibilityView.Raw);
            var stack = new StackPanel { Spacing = 5 };
            stack.Children.Add(icon);
            stack.Children.Add(label);
            button.Content = stack;
            _settingsCategories.Add(new(button, icon, label));
        }
    }

    private void UpdatePaneNavigation(string pane)
    {
        bool highContrast = false;
        var dark = SettingsRoot.ActualTheme == ElementTheme.Dark;
        var accent = Windows.UI.Color.FromArgb(255, dark ? (byte)146 : (byte)7, dark ? (byte)195 : (byte)86, dark ? (byte)255 : (byte)177);
        var selected = Windows.UI.Color.FromArgb(dark ? (byte)46 : (byte)26, 39, 118, 224);
        var ink = Windows.UI.Color.FromArgb(255, dark ? (byte)228 : (byte)47, dark ? (byte)232 : (byte)51, dark ? (byte)242 : (byte)63);
        try
        {
            highContrast = new AccessibilitySettings().HighContrast;
            if (highContrast)
            {
                var colors = new UISettings();
                accent = colors.GetColorValue(UIColorType.Background);
                selected = colors.GetColorValue(UIColorType.Foreground);
                ink = colors.GetColorValue(UIColorType.Foreground);
            }
        }
        catch { /* Colors above are readable fallback colors. */ }

        foreach (var entry in _settingsCategories)
        {
            var title = entry.Button.Tag as string ?? "";
            var active = string.Equals(title, pane, StringComparison.OrdinalIgnoreCase);
            var foreground = new SolidColorBrush(active ? accent : ink);
            entry.Button.Background = active ? new SolidColorBrush(selected) : new SolidColorBrush(Colors.Transparent);
            entry.Button.Opacity = active || highContrast || _searchQuery.Length == 0 || PaneMatchesSearch(title, _searchQuery) ? 1.0 : 0.62;
            AutomationProperties.SetItemStatus(entry.Button, active ? "Selected" : "");
            entry.Icon.Foreground = foreground;
            entry.Label.Foreground = foreground;
            entry.Label.FontWeight = active ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
        }
    }

    private void RenderPane(string pane)
    {
        UpdatePaneNavigation(pane);
        PaneContentHost.Children.Clear();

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
        "Privacy" => "privacy tracking prevention clear history cookies".Contains(query, StringComparison.OrdinalIgnoreCase),
        "Websites" => "websites zoom popups camera microphone location notifications".Contains(query, StringComparison.OrdinalIgnoreCase),
        "Extensions" => "extensions addons".Contains(query, StringComparison.OrdinalIgnoreCase),
        "Profiles" => "profiles name symbol color favorites bookmarks windows tabs extensions".Contains(query, StringComparison.OrdinalIgnoreCase),
        "Advanced" => "advanced full url developer tools reset data folder export import".Contains(query, StringComparison.OrdinalIgnoreCase),
        "About" => "about version webview2 licenses".Contains(query, StringComparison.OrdinalIgnoreCase),
        _ => true
    };

    private void AddHeading(string text)
    {
        var heading = new TextBlock { Text = text, FontSize = 25, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 3) };
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level1);
        PaneContentHost.Children.Add(heading);
    }

    private static Grid CreateSettingRow(string label, FrameworkElement input)
    {
        var row = new Grid { ColumnSpacing = 14, MinHeight = 38 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(212) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var title = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetLabeledBy(input, title);
        row.Children.Add(title);
        input.HorizontalAlignment = HorizontalAlignment.Left;
        input.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(input, 1);
        row.Children.Add(input);
        return row;
    }

    private ComboBox AddComboRow(string label, string key, string defaultVal, (string Value, string Label)[] options, Action<string>? onChanged = null)
    {
        var current = _main.Store.GetSetting(key, defaultVal);
        if (!options.Any(o => o.Value == current))
        {
            current = defaultVal;
            _main.Store.SetSetting(key, defaultVal);
        }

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
        PaneContentHost.Children.Add(CreateSettingRow(label, combo));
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
        AddComboRow("Meridian opens with:", "startup_behavior", "start_page",
            [("start_page", "Start Page"), ("last_session", "All windows from last session"), ("new_window", "A new window")]);
        AddComboRow("New tabs open with:", "new_tab_behavior", "start_page",
            [("start_page", "Start Page"), ("homepage", "Homepage"), ("empty", "Empty Page")]);

        var hpBox = new TextBox { Width = 280, Text = _main.Store.GetSetting("homepage", "https://www.google.com") };
        hpBox.LostFocus += (_, _) =>
        {
            var val = hpBox.Text.Trim();
            if (string.IsNullOrEmpty(val)) val = "https://www.google.com";
            _main.Store.SetSetting("homepage", val);
            hpBox.Text = val;
        };
        PaneContentHost.Children.Add(CreateSettingRow("Homepage:", hpBox));

        var dlDefault = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        var dlBox = new TextBox { Width = 280, Text = _main.Store.GetSetting("downloads_path", dlDefault) };
        dlBox.LostFocus += (_, _) =>
        {
            var val = dlBox.Text.Trim();
            if (string.IsNullOrEmpty(val)) val = dlDefault;
            _main.Store.SetSetting("downloads_path", val);
            dlBox.Text = val;
        };
        PaneContentHost.Children.Add(CreateSettingRow("Download location:", dlBox));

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

        var tplBox = new TextBox { Width = 280, PlaceholderText = "https://example.com/search?q={query}", Text = _main.Store.GetSetting("search_custom_url", "https://www.google.com/search?q={query}") };
        tplBox.LostFocus += (_, _) => _main.Store.SetSetting("search_custom_url", tplBox.Text.Trim());
        PaneContentHost.Children.Add(CreateSettingRow("Custom URL template:", tplBox));

        AddCheckRow("Include search engine suggestions", "search_suggestions", true);
    }

    private void BuildPrivacyPane()
    {
        AddHeading("Privacy");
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
        manage.Click += async (_, _) => await _main.ShowExtensionsManagerAsync();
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
