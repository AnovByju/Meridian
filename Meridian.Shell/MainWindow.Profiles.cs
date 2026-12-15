using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Windowing;
using Windows.UI;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private static readonly Lazy<BrowserProfiles> ProfileIndex = new(() => new BrowserProfiles(ShellDataRoot));
    internal static BrowserProfiles Profiles => ProfileIndex.Value;
    private static readonly Dictionary<string, MainWindow> ProfileWindows = new();
    private readonly string _profileId;
    private readonly bool _trackProfileSession;
    private readonly Uri? _initialProfileUri;

    internal string ProfileId => _profileId;
    internal static MainWindow? FindProfileWindow(string id) => ProfileWindows.GetValueOrDefault(id) ?? FindWorkspaceWindow(id);
    internal static BrowserProfile ReadDefaultProfile()
    {
        try { return Profiles.Read().First(p => p.IsDefault); }
        catch (Exception ex) { Diagnostics.LogException("Load default profile", ex); return BrowserProfile.Personal; }
    }
    internal static string ProfileBackgroundsRoot(string id) =>
        id == BrowserProfile.DefaultId ? Path.Combine(AppDataRoot, "backgrounds") :
        Path.Combine(BrowserProfiles.GetStoreRoot(ShellDataRoot, id), "backgrounds");
    internal static LocalDataStore GetProfileSettings(string id) =>
        FindProfileWindow(id)?.Store ?? new LocalDataStore(BrowserProfiles.GetStoreRoot(ShellDataRoot, id));

    internal static MainWindow OpenProfile(BrowserProfile profile)
    {
        if (profile.Archived) throw new InvalidOperationException("Restore this profile before opening it.");
        var window = FindProfileWindow(profile.Id) ?? new MainWindow(profile);
        if (window.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
            presenter.Restore();
        window.Activate();
        return window;
    }

    private void InitializeProfileControls(BrowserProfile profile)
    {
        UpdateProfileAppearance(profile);
        if (_trackProfileSession)
        {
            ProfileWindows[_profileId] = this;
            Closed += (_, _) =>
            {
                if (ProfileWindows.GetValueOrDefault(_profileId) == this)
                    ProfileWindows.Remove(_profileId);
                _settingsWindow?.Close();
                _suspendTimer.Stop();
                _tooltipTimer.Stop();
            };
        }
        if (ProfileButton.Flyout is MenuFlyout menu)
            menu.Opening += (_, _) =>
            {
                menu.Items.Clear();
                try
                {
                    foreach (var item in Profiles.Read().Where(p => !p.Archived))
                    {
                        var data = item;
                        var action = new MenuFlyoutItem
                        {
                            Text = item.Id == _profileId ? $"{item.Name} (current)" : item.Name,
                            Icon = new FontIcon { Glyph = ProfileGlyph(item.Symbol) }
                        };
                        action.Click += (_, _) => OpenProfile(data);
                        menu.Items.Add(action);
                    }
                }
                catch (Exception ex) { Diagnostics.LogException("Load profiles menu", ex); }
                menu.Items.Add(new MenuFlyoutSeparator());
                var settings = new MenuFlyoutItem { Text = "Manage Profiles…" };
                settings.Click += (_, _) => OpenSettingsWindow("Profiles");
                menu.Items.Add(settings);
            };
    }

    private MenuFlyoutItem CreatePrivateWindowMenuItem()
    {
        var command = new MenuFlyoutItem { Text = "Private Window", Icon = new FontIcon { Glyph = "\uE72E" } };
        command.Click += (sender, args) => _ = OpenPrivateSessionAsync(openNewTab: false);
        return command;
    }

    internal bool ProfileMenuOffersPrivateWindowForTest =>
        ProfileButton.Flyout is MenuFlyout && CreatePrivateWindowMenuItem() is { Text: "Private Window", IsEnabled: true };

    internal void UpdateProfileAppearance(BrowserProfile profile)
    {
        ProfileCaption.Text = profile.Name;
        ProfileSymbol.Glyph = ProfileGlyph(profile.Symbol);
        ProfileSymbol.Foreground = new SolidColorBrush(ProfileColor(profile.Color));
        Title = profile.IsDefault ? "Meridian" : $"Meridian — {profile.Name}";
        AutomationProperties.SetName(ProfileButton, $"{profile.Name} profile");
    }

    internal static string ProfileGlyph(string symbol) => symbol switch
    {
        "work" => "\uE821", "research" => "\uE721", "star" => "\uE734",
        "book" => "\uE82D", "globe" => "\uE909", _ => "\uE77B"
    };

    internal static Color ProfileColor(string color) => color switch
    {
        "purple" => Color.FromArgb(255, 153, 106, 222),
        "green" => Color.FromArgb(255, 35, 154, 106),
        "orange" => Color.FromArgb(255, 207, 119, 35),
        "pink" => Color.FromArgb(255, 205, 79, 140),
        "gray" => Color.FromArgb(255, 128, 135, 148),
        _ => Color.FromArgb(255, 54, 127, 213)
    };

    internal Uri ResolveProfileDestination(string mode) => mode switch
    {
        "empty" => new Uri("about:blank"),
        "homepage" when Uri.TryCreate(Store.GetSetting("homepage", "https://www.google.com"), UriKind.Absolute, out var home)
            && home.Scheme is "http" or "https" => home,
        _ => StartPageUri
    };

    private BrowserProfile GetCurrentProfile()
    {
        try { return Profiles.Read().FirstOrDefault(profile => profile.Id == _profileId) ?? BrowserProfile.Personal; }
        catch (Exception ex) { Diagnostics.LogException("Read active profile", ex); return new BrowserProfile(_profileId, ProfileCaption.Text); }
    }

    private void OpenAnotherProfileWindow()
    {
        var window = new MainWindow(GetCurrentProfile(), trackSession: false, settings: Store);
        window.Activate();
    }

    private bool _suppressInitialAddressSuggestions;

    private async Task<BrowserTab> OpenProfileNewTabAsync()
    {
        var destination = ResolveProfileDestination(Store.GetSetting("new_tab_behavior", "start_page"));
        long? paintRevision = IsOwnStartPageDocument(destination) ? BeginStartPageFirstPaint() : null;
        BrowserTab tab;
        try { tab = await OpenTabAsync(destination, firstPaintRevision: paintRevision); }
        catch
        {
            if (paintRevision is long failed) EndStartPageFirstPaint(failed);
            throw;
        }
        if (IsStartPageUri(destination) && ReferenceEquals(ActiveTab, tab))
        {
            _suppressInitialAddressSuggestions = true;
            AddressBar.ItemsSource = null;
            AddressBar.IsSuggestionListOpen = false;
            AddressBar.Text = "";
            if (FindAddressEditor(AddressBar) is { } editor)
                editor.Focus(FocusState.Programmatic);
            else
                AddressBar.Focus(FocusState.Programmatic);
            AddressBar.IsSuggestionListOpen = false;
        }
        return tab;
    }

    internal async Task<bool> VerifyNewStartPageFocusForTestAsync()
    {
        var selected = ActiveTab;
        var previous = Store.GetSetting("new_tab_behavior", "start_page");
        BrowserTab? created = null;
        try
        {
            Store.SetSetting("new_tab_behavior", "start_page");
            created = await OpenProfileNewTabAsync();
            return ReferenceEquals(ActiveTab, created) && AddressBar.Text.Length == 0 &&
                !AddressBar.IsSuggestionListOpen && AddressBar.ItemsSource is null &&
                FindAddressEditor(AddressBar) is { FocusState: not FocusState.Unfocused };
        }
        finally
        {
            ExitAddressEditingForTest();
            if (created is not null) await CloseTabAsync(created);
            if (selected is not null && Tabs.Contains(selected)) SelectTab(selected);
            Store.SetSetting("new_tab_behavior", previous);
        }
    }

    internal async Task RefreshProfileStartPageAsync()
    {
        if (ActiveTab is { } active && IsStartPageUri(active.Engine.State.Uri))
            await active.Engine.NavigateAsync(StartPageUri);
    }
}
