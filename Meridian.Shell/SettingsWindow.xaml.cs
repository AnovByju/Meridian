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
    internal bool HasAboutLogo => SettingsPaneItems().OfType<Image>().Any();
    internal bool HasAuthorCredit => SettingsPaneItems().OfType<TextBlock>()
        .Any(text => text.Text.Contains("Anov Byju") && text.Text.Contains("GPTs"))
        && SettingsPaneItems().OfType<HyperlinkButton>()
            .Any(link => link.NavigateUri?.AbsoluteUri == AuthorGitHubProfile.AbsoluteUri);
    private static readonly Uri AuthorGitHubProfile = new("https://github.com/AnovByju");

    public SettingsWindow(MainWindow main)
    {
        _main = main;
        InitializeComponent();
        RegisterSettingsButtonMotion();
        PointerSpot.RegisterWindowSurface(SettingsRoot, SettingsSpotlightSurface);
        SettingsRoot.RequestedTheme = _main.Store.GetSetting("theme", "system") switch
        {
            "light" => ElementTheme.Light,
            "dark" => ElementTheme.Dark,
            _ => ElementTheme.Default
        };
        InitializeSettingsDesign();
        InitializeSettingsTitleBar();
        AppIcon.Apply(this);
        SetSettingsPaneTitle("General");
        AppWindow.Resize(new SizeInt32(890, 610));
        RenderPane(_activePane);
    }

    internal void SelectPane(string paneName)
    {
        ResetSettingsPaneMotion();
        var changed = !string.Equals(_activePane, paneName, StringComparison.Ordinal);
        _activePane = paneName;
        SetSettingsPaneTitle(paneName);
        PaintSettingsCaption();
        RenderPane(paneName);
        if (changed) SettingsContentScroll.ChangeView(0, 0, null, true);
    }

    private void OnPaneTabClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string pane })
            SelectSettingsPaneFromUser(pane);
    }

    private bool _settingsSearchUpdatePending;

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        _searchQuery = SettingsSearchBox.Text.Trim();
        if (_settingsSearchUpdatePending) return;
        _settingsSearchUpdatePending = true;
        if (!SettingsRoot.DispatcherQueue.TryEnqueue(() =>
            {
                _settingsSearchUpdatePending = false;
                _searchQuery = SettingsSearchBox.Text.Trim();
                UpdateSettingsNavigation();
            }))
            _settingsSearchUpdatePending = false;
    }

    private void RenderPane(string pane)
    {
        UpdateSettingsNavigation();
        PaneContentHost.Children.Clear();
        _settingsSectionRows = null;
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
        ApplyCompactSettingsButtons();
        AlignSettingsContent(pane);
    }

    private static bool PaneMatchesSearch(string pane, string query) => pane switch
    {
        "General" => "general startup new tab homepage downloads default browser".Contains(query, StringComparison.OrdinalIgnoreCase),
        "Appearance" => "appearance theme light dark glass tint sidebar pop-ups popup transparency window buttons animations".Contains(query, StringComparison.OrdinalIgnoreCase),
        "Tabs" => "tabs link opening ctrl click tab width trackpad touchpad pinch overview gesture show vertical tabs".Contains(query, StringComparison.OrdinalIgnoreCase),
        "Search" => "search engine google bing duckduckgo custom url suggestions".Contains(query, StringComparison.OrdinalIgnoreCase),
        "Privacy" => "privacy tracking prevention clear history cookies automatic drafts save point form recovery".Contains(query, StringComparison.OrdinalIgnoreCase),
        "Websites" => "websites zoom popups camera microphone location notifications".Contains(query, StringComparison.OrdinalIgnoreCase),
        "Extensions" => "extensions addons".Contains(query, StringComparison.OrdinalIgnoreCase),
        "Profiles" => "profiles name symbol color favorites bookmarks windows tabs extensions".Contains(query, StringComparison.OrdinalIgnoreCase),
        "Advanced" => "advanced full url developer tools reset data folder export import extras".Contains(query, StringComparison.OrdinalIgnoreCase),
        "About" => "about version webview2 licenses github author".Contains(query, StringComparison.OrdinalIgnoreCase),
        _ => true
    };

    private void AddHeading(string text) => AddSettingsPaneHeading(text);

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
        AddSettingsControl(CreateSettingsField(label, combo));
        return combo;
    }

    private CheckBox AddCheckRow(string label, string key, bool defaultVal, Action<bool>? onChanged = null)
    {
        var cb = new CheckBox { Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap }, IsChecked = _main.Store.GetBoolSetting(key, defaultVal) };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(cb, label);
        cb.Checked += (_, _) => { _main.Store.SetSetting(key, "1"); onChanged?.Invoke(true); };
        cb.Unchecked += (_, _) => { _main.Store.SetSetting(key, "0"); onChanged?.Invoke(false); };
        AddSettingsControl(cb);
        return cb;
    }

    private void BuildGeneralPane()
    {
        AddHeading("General");
        AddSettingsSection("Session");
        var recovery = CreateSettingsActionRow(365);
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
        AddSettingsControl(recovery);
        AddComboRow("Meridian opens with:", "startup_behavior", _main.ProfileId == BrowserProfile.DefaultId ? "last_session" : "start_page",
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
        AddSettingsControl(CreateSettingsField("Homepage:", hpBox));
        var currentPage = _main.ActiveTab?.Engine.State.Uri;
        var useCurrent = new Button { Content = "Set to Current Page",
            IsEnabled = currentPage?.Scheme is "http" or "https" };
        useCurrent.Click += (_, _) =>
        {
            if (_main.ActiveTab?.Engine.State.Uri is { Scheme: "http" or "https" } uri)
            {
                hpBox.Text = uri.AbsoluteUri;
                _main.Store.SetSetting("homepage", hpBox.Text);
            }
        };
        AddSettingsControl(CreateSettingsField("", useCurrent));

        AddSettingsSection("Downloads");
        var dlDefault = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        var dlBox = new TextBox { Width = 280, Text = _main.Store.GetSetting("downloads_path", dlDefault) };
        dlBox.LostFocus += (_, _) =>
        {
            var val = dlBox.Text.Trim();
            if (string.IsNullOrEmpty(val)) val = dlDefault;
            _main.Store.SetSetting("downloads_path", val);
            dlBox.Text = val;
        };
        AddSettingsControl(CreateSettingsField("Download location:", dlBox));

        var clearDlBtn = new Button { Content = "Clear Download List" };
        clearDlBtn.Click += (_, _) => _main.Store.Downloads.Clear();
        AddSettingsControl(clearDlBtn);

        AddSettingsSection("Default browser");
        var defBtn = new Button { Content = "Make Meridian default..." };
        defBtn.Click += async (_, _) =>
        {
            try
            {
                var registered = Microsoft.Win32.Registry.GetValue(
                    @"HKEY_CURRENT_USER\Software\RegisteredApplications", "Meridian", null) is string;
                var settings = new Uri(registered ? "ms-settings:defaultapps?registeredAppUser=Meridian" : "ms-settings:defaultapps");
                if (!await Windows.System.Launcher.LaunchUriAsync(settings) && registered)
                    await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:defaultapps"));
            }
            catch (Exception ex) { Diagnostics.Log("WARN", $"Could not open Default Apps: {ex.GetType().Name}"); }
        };
        AddSettingsControl(defBtn);
        AddSettingsControl(new TextBlock
        {
            Text = "Windows controls file defaults separately. In Default apps, choose Meridian for PDF, HTML, or whichever supported web file types you want it to open.",
            TextWrapping = TextWrapping.Wrap
        });
    }

    private void BuildAppearancePane()
    {
        AddHeading("Appearance");
        AddSettingsSection("Window and toolbar");
        var toolbar = new Button { Content = "Customize Toolbar…" };
        toolbar.Click += (_, _) =>
        {
            _main.Activate();
            _main.ShowToolbarCustomization();
        };
        AddSettingsControl(toolbar);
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

        AddComboRow("Settings tint color:", SettingsColorTint, "slate",
            [("slate", "Neutral"), ("blue", "Blue"), ("teal", "Teal"), ("violet", "Violet"), ("rose", "Rose")],
            _ => ApplySettingsMaterials());

        AddGlassTintSetting();

        AddComboRow("Window buttons:", "window_buttons", "safari",
            [("safari", "Safari style (left traffic lights)"), ("native", "Windows native")],
            val => { _main.SetWindowButtonsStyle(val); RefreshSettingsTitleBar(); });

        AddSettingsSection("Motion");
        AddComboRow("Animations:", "animations_mode", "system",
            [("system", "Follow Windows"), ("on", "On"), ("off", "Off")]);
    }

    internal CheckBox? FindVerticalTabsCheckBoxForTest() => SettingsPaneItems().OfType<CheckBox>()
        .FirstOrDefault(box => Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(box) == "Show vertical tabs");

    private void BuildTabsPane()
    {
        AddHeading("Tabs");
        AddSettingsSection("Opening and arranging tabs");
        AddComboRow("Open pages in tabs instead of windows:", "tab_creation_policy", "automatically",
            [("automatically", "Automatically"), ("always", "Always"), ("never", "Never")]);
        AddCheckRow("Ctrl-click opens a link in a new tab", "ctrl_click_makes_tabs", true);
        AddCheckRow("Show vertical tabs", "vertical_tabs", false, _main.SetVerticalTabs);
        AddSettingsSection("Trackpad gestures");
        AddCheckRow("Use two-finger swipes for page history", "precision_touchpad_history_swipe", true,
            _ => _main.RefreshPrecisionTouchpadOverview());
        AddCheckRow("Use touchpad pinch for Tab Overview", "precision_touchpad_overview", true,
            _ => _main.RefreshPrecisionTouchpadOverview());
        AddSettingsControl(new TextBlock
        {
            Text = "With a supported Windows Precision Touchpad, pinch in anywhere in Meridian to show all tabs, and pinch out to close the overview. Use Ctrl+scroll to zoom webpages.",
            TextWrapping = TextWrapping.Wrap
        });
        AddSettingsSection("Tab strip");
        AddComboRow("Tab width:", "tab_width_mode", "equal",
            [("compact", "Compact"), ("equal", "Equal"), ("wide", "Wide")]);
    }

    private void BuildSearchPane()
    {
        AddHeading("Search");
        AddSettingsSection("Search provider");
        AddComboRow("Search engine:", "search_engine", "google",
            [("google", "Google"), ("bing", "Bing"), ("duckduckgo", "DuckDuckGo"), ("custom", "Custom URL")]);

        var tplBox = new TextBox { Width = 280, PlaceholderText = "https://example.com/search?q={query}", Text = _main.Store.GetSetting("search_custom_url", "https://www.google.com/search?q={query}") };
        tplBox.LostFocus += (_, _) => _main.Store.SetSetting("search_custom_url", tplBox.Text.Trim());
        AddSettingsControl(CreateSettingsField("Custom URL template:", tplBox));

        AddSettingsSection("Suggestions");
        AddCheckRow("Send eligible address-bar text to Google for suggestions", "search_suggestions", false);
        AddSettingsControl(new TextBlock { Text = "When enabled with Google selected, eligible text can be sent before you press Enter. Local suggestions still work with this off.", TextWrapping = TextWrapping.Wrap });
    }

    private void BuildPrivacyPane()
    {
        AddHeading("Privacy");
        AddSettingsSection("Form recovery");
        AddCheckRow("Automatically save and recover form drafts", MainWindow.AutomaticDraftsSetting, false,
            _main.SetAutomaticDraftsForProfile);
        AddSettingsControl(new TextBlock
        {
            Text = "Keeps supported text encrypted on this PC. Reopening the same page within 24 hours fills matching empty fields. Never used in private windows.",
            TextWrapping = TextWrapping.Wrap
        });
        var forgetDraft = new Button { Content = "Forget draft for current page…" };
        forgetDraft.Click += async (_, _) =>
        {
            if (SettingsRoot.XamlRoot is { } root) await _main.ForgetCurrentAutomaticDraftAsync(root);
        };
        AddSettingsControl(forgetDraft);
        AddSettingsSection("Tracking prevention");
        AddComboRow("Tracking prevention:", "tracking_prevention", "balanced",
            [("off", "Off"), ("basic", "Basic"), ("balanced", "Balanced"), ("strict", "Strict")],
            _main.ApplyTrackingPreference);
        AddSettingsControl(new TextBlock { Text = "WebView2 manages cookies and permissions. Meridian does not offer a separate cookie-blocking policy.", TextWrapping = TextWrapping.Wrap });

        AddSettingsSection("Browsing data");
        var clearRow = CreateSettingsActionRow(390);
        var range = new ComboBox { Width = 155 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(range, "History time range");
        range.Items.Add("Last hour");
        range.Items.Add("Last 24 hours");
        range.Items.Add("Last 7 days");
        range.Items.Add("All history");
        range.SelectedIndex = 0;
        var clearHistory = new Button { Content = "Clear History" };
        var clearSite = new Button { Content = "Clear All History & Site Data" };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        clearHistory.Click += async (_, _) => await ClearAsync(false);
        clearSite.Click += async (_, _) => await ClearAsync(true);
        clearRow.Children.Add(range);
        clearRow.Children.Add(clearHistory);
        AddSettingsControl(clearRow);
        AddSettingsControl(clearSite);
        AddSettingsControl(status);

        async Task ClearAsync(bool allSiteData)
        {
            if (SettingsRoot.XamlRoot is not { } root) return;
            var choice = range.SelectedIndex;
            clearHistory.IsEnabled = clearSite.IsEnabled = false;
            try
            {
                var confirm = new ContentDialog
                {
                    XamlRoot = root,
                    Title = allSiteData ? "Clear all history and site data?" : "Clear history for this profile?",
                    Content = allSiteData
                        ? "This clears all history, cookies, and site storage in this profile. It closes its open tabs, forgets the saved session, and may sign you out. Bookmarks, saved passwords, drafts, and downloaded files are kept."
                        : "This clears browsing and search history for the selected time. Cookies, site data, and saved tabs are kept.",
                    PrimaryButtonText = "Clear",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Close
                };
                if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
                var age = choice switch { 0 => TimeSpan.FromHours(1), 1 => TimeSpan.FromDays(1), 2 => TimeSpan.FromDays(7), _ => (TimeSpan?)null };
                status.Text = "Clearing…";
                await _main.ClearPrivacyDataAsync(age, allSiteData);
                status.Text = allSiteData ? "History and site data cleared." : "Browsing and search history cleared.";
            }
            catch (Exception ex)
            {
                Diagnostics.Log("Privacy", $"Clear failed ({ex.GetType().Name}).");
                status.Text = "Meridian could not finish clearing. Some data may remain.";
            }
            finally { clearHistory.IsEnabled = clearSite.IsEnabled = true; }
        }
    }

    private void BuildWebsitesPane()
    {
        AddHeading("Websites");
        AddSettingsSection("Site permissions");
        AddSettingsControl(new TextBlock
        {
            Text = "WebView2 handles website permission prompts. Meridian does not currently provide a separate per-site permissions editor.",
            TextWrapping = TextWrapping.Wrap
        });
    }

    private void BuildExtensionsPane()
    {
        AddHeading("Extensions");
        AddSettingsSection("AdGuard and extensions");
        AddSettingsControl(new TextBlock { Text = "Chrome Web Store installation is disabled until Meridian can verify package signatures. Existing extensions can be managed below.", TextWrapping = TextWrapping.Wrap });
        var status = new TextBlock { Text = _main.AdGuardDisplayStatus, TextWrapping = TextWrapping.Wrap };
        var extensionLayout = new Grid { ColumnSpacing = 10, RowSpacing = 8, HorizontalAlignment = HorizontalAlignment.Stretch };
        extensionLayout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(200) });
        extensionLayout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        extensionLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        extensionLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var adGuardActions = new StackPanel { Spacing = 7 };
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
        var leftPanel = new StackPanel { Spacing = 9, Padding = new Thickness(12) };
        leftPanel.Children.Add(new TextBlock { Text = "Extensions", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        leftPanel.Children.Add(manage);
        var left = new Border { CornerRadius = new CornerRadius(9), BorderThickness = new Thickness(1),
            BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"], Child = leftPanel };
        extensionLayout.Children.Add(left);
        var information = new StackPanel { Spacing = 9, Padding = new Thickness(14) };
        information.Children.Add(new FontIcon { Glyph = "\uEA86", FontSize = 26, HorizontalAlignment = HorizontalAlignment.Left });
        information.Children.Add(new TextBlock { Text = "AdGuard", FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        information.Children.Add(status);
        information.Children.Add(adGuardActions);
        var right = new Border { CornerRadius = new CornerRadius(9), BorderThickness = new Thickness(1),
            BorderBrush = left.BorderBrush, Child = information };
        Grid.SetColumn(right, 1);
        extensionLayout.Children.Add(right);
        extensionLayout.SizeChanged += (_, args) =>
        {
            bool stack = args.NewSize.Width < 520;
            extensionLayout.ColumnDefinitions[0].Width = stack ? new GridLength(1, GridUnitType.Star) : new GridLength(200);
            extensionLayout.ColumnDefinitions[1].Width = stack ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
            Grid.SetColumn(right, stack ? 0 : 1);
            Grid.SetRow(right, stack ? 1 : 0);
        };
        AddSettingsControl(extensionLayout);
        RefreshAdGuard();
        AddSettingsSection("Diagnostics");
        string wv2Ver;
        try { wv2Ver = CoreWebView2Environment.GetAvailableBrowserVersionString(); }
        catch { wv2Ver = "Unavailable"; }
        AddSettingsControl(new TextBlock { Text = $"Extensions Environment Enabled: {Engine.WebView2EngineFactory.ExtensionsEnvironmentEnabled}" });
        AddSettingsControl(new TextBlock { Text = $"WebView2 Version: {wv2Ver}", Opacity = 0.85 });
        var err = string.IsNullOrEmpty(Engine.WebView2EngineFactory.LastExtensionInitError)
            ? "None"
            : Engine.WebView2EngineFactory.LastExtensionInitError;
        AddSettingsControl(new TextBlock { Text = $"Last Init Error: {err}", Opacity = 0.85, TextWrapping = TextWrapping.Wrap });

        var reloadBtn = new Button { Content = "Reload Open Tabs" };
        reloadBtn.Click += (_, _) =>
        {
            foreach (var t in _main.Tabs)
                t.Engine.Reload();
        };
        AddSettingsControl(reloadBtn);
    }

    private void BuildAdvancedPane()
    {
        AddHeading("Advanced");
        AddSettingsSection("Browser tools");
        AddCheckRow("Show full website address", "show_full_url", false);
        AddCheckRow("Show features for web developers (Developer Tools)", "developer_tools", false);

        AddSettingsSection("Settings and storage");
        var btns = CreateSettingsActionRow(395);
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
        AddSettingsControl(btns);

        AddSettingsSection("Extras");
        _advancedFlux = AddSettingsEggButton("Charge flux capacitor", "Flux capacitor charged. Session Restore is your only time machine.");
    }

    private (Button? Button, TextBlock? Message) _advancedFlux;

    private (Button, TextBlock) AddSettingsEggButton(string label, string text)
    {
        var button = new Button { Content = label, HorizontalAlignment = HorizontalAlignment.Left };
        var message = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(message,
            Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        button.Click += (_, _) => message.Visibility =
            message.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        AddSettingsControl(button);
        AddSettingsControl(message);
        return (button, message);
    }

    internal async Task<(bool Flux, bool DressRemoved, bool TeaRemoved)> VerifySettingsEggButtonsForTestAsync()
    {
        SelectPane("Advanced");
        SettingsRoot.UpdateLayout();
        var teaRemoved = !SettingsPaneItems().OfType<Button>().Any(button => Equals(button.Content, "Brew tea"));
        var flux = await VerifySettingsEggButtonAsync(_advancedFlux.Button, _advancedFlux.Message);
        SelectPane("Appearance");
        SettingsRoot.UpdateLayout();
        var dressRemoved = !SettingsPaneItems().OfType<Button>().Any(button => Equals(button.Content, "Check the dress"));
        return (flux, dressRemoved, teaRemoved);
    }

    private Action? _aboutCompassTap;
    private TextBlock? _aboutCompassEgg;
    private Button? _aboutBonusButton;
    private TextBlock? _aboutBonusMessage;

    internal Task<bool> VerifyAboutBonusForTestAsync() =>
        VerifySettingsEggButtonAsync(_aboutBonusButton, _aboutBonusMessage);

    private static async Task<bool> VerifySettingsEggButtonAsync(Button? button, TextBlock? message)
    {
        if (button is null || message?.Visibility != Visibility.Collapsed) return false;
        var peer = new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(button);
        if (peer.GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)
            is not Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider invoke) return false;
        invoke.Invoke();
        for (var i = 0; i < 20 && message.Visibility != Visibility.Visible; i++) await Task.Delay(25);
        return message.Visibility == Visibility.Visible;
    }

    internal bool VerifyAboutCompassEggForTest()
    {
        SelectPane("About");
        for (var i = 0; i < 4; i++) _aboutCompassTap?.Invoke();
        var staysHidden = _aboutCompassEgg?.Visibility == Visibility.Collapsed;
        _aboutCompassTap?.Invoke();
        return staysHidden && _aboutCompassEgg is { Visibility: Visibility.Visible } && HasAboutLogo;
    }

    private void BuildAboutPane()
    {
        AddHeading("About Meridian");
        AddSettingsSection("Build information");
        var logo = new Image
        {
            Width = 72,
            Height = 72,
            HorizontalAlignment = HorizontalAlignment.Left,
            Stretch = Stretch.Uniform,
            Source = new BitmapImage(new Uri(AppIcon.LogoPath))
        };
        AddSettingsControl(logo);
        var egg = new TextBlock
        {
            Text = "One tab to rule them all. Unfortunately, you opened another.",
            Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(egg,
            Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        _aboutCompassEgg = egg;
        int taps = 0;
        long lastTap = 0;
        _aboutCompassTap = () =>
        {
            var now = Environment.TickCount64;
            if (now - lastTap > 1800) taps = 0;
            lastTap = now;
            if (++taps < 5) return;
            taps = 0;
            egg.Visibility = egg.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        };
        logo.Tapped += (_, _) => _aboutCompassTap();
        AddSettingsControl(egg);
        var bonusMessage = new TextBlock
        {
            Text = "It is dangerous to go alone. Take a bookmark.",
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(bonusMessage,
            Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        var bonusButton = new Button { Content = "Open the bonus chest", HorizontalAlignment = HorizontalAlignment.Left };
        bonusButton.Click += (_, _) => bonusMessage.Visibility =
            bonusMessage.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        _aboutBonusButton = bonusButton;
        _aboutBonusMessage = bonusMessage;
        AddSettingsControl(bonusButton);
        AddSettingsControl(bonusMessage);
        string wv2Ver;
        try { wv2Ver = CoreWebView2Environment.GetAvailableBrowserVersionString(); }
        catch { wv2Ver = "Unavailable"; }
        AddSettingsControl(new TextBlock { Text = $"Meridian Browser - Version {typeof(SettingsWindow).Assembly.GetName().Version?.ToString(3) ?? "1.0.1"}" });
        AddSettingsControl(new TextBlock { Text = "Made by Anov Byju with help from GPTs.", Opacity = 0.8 });
        AddSettingsControl(new HyperlinkButton
        {
            Content = "Anov Byju on GitHub",
            NavigateUri = AuthorGitHubProfile,
            HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(0, 4, 0, 4)
        });
        AddSettingsControl(new TextBlock { Text = $"WebView2 Runtime: {wv2Ver}", Opacity = 0.8 });
        AddSettingsControl(new TextBlock { Text = "Licenses: WinUI 3 (MIT), Microsoft.Web.WebView2, Inter Font (OFL 1.1).", TextWrapping = TextWrapping.Wrap, Opacity = 0.75 });
    }
}
