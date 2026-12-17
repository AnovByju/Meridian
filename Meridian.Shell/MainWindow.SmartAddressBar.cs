using System.Globalization;
using System.Collections.ObjectModel;
using Meridian.Core.Engine;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private enum AddressKind { OpenTab, Favorite, History, RecentSearch, SiteShortcut, Calculator, WebSearch }

    private sealed record AddressSuggestion(AddressKind Kind, string Title, string Detail, string Label, string Glyph,
        string Value, BrowserTab? Tab = null)
    {
        public string AccessibleLabel => string.IsNullOrWhiteSpace(Detail) ? $"{Label}: {Title}" : $"{Label}: {Title}, {Detail}";
        public string? SectionHeading { get; init; }
        public string MatchQuery { get; init; } = "";
        public string TitleBeforeMatch => AddressSuggestionText.Match(Title, MatchQuery).Before;
        public string TitleMatch => AddressSuggestionText.Match(Title, MatchQuery).Match;
        public string TitleAfterMatch => AddressSuggestionText.Match(Title, MatchQuery).After;
        public Microsoft.UI.Xaml.Media.Imaging.BitmapImage? LocalIcon { get; init; }
        public Visibility RowDetailVisibility => Kind == AddressKind.RecentSearch || string.IsNullOrWhiteSpace(Detail) ? Visibility.Collapsed : Visibility.Visible;
        public Visibility HeadingVisibility => SectionHeading is null ? Visibility.Collapsed : Visibility.Visible;
        public Visibility GlyphVisibility => LocalIcon is null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility IconVisibility => LocalIcon is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private List<AddressSuggestion> GetAddressSuggestions(string input)
    {
        var query = input.Trim();
        var results = new List<AddressSuggestion>();
        var destinations = new HashSet<string>(StringComparer.Ordinal);
        var searchable = query.Length <= 500;
        if (!searchable) return results;

        if (AddressBarParser.TryCalculate(query, out var calculated))
        {
            var value = calculated.ToString(CultureInfo.InvariantCulture);
            results.Add(new(AddressKind.Calculator, $"= {value}", "Copy result", "Calculator", "\uE8EF", value));
        }
        if (AddressBarParser.TrySiteShortcut(query, out var shortcut))
            results.Add(new(AddressKind.SiteShortcut, $"Search {shortcut.Host}", SiteLabel(shortcut), "Site shortcut", "\uE774", shortcut.AbsoluteUri));

        bool Matches(string title, string? url) =>
            title.Contains(query, StringComparison.OrdinalIgnoreCase) || (url?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false);

        foreach (var tab in Tabs.Where(tab => !ReferenceEquals(tab, ActiveTab) && Matches(tab.Title, tab.Engine.State.Uri?.AbsoluteUri)).Take(3))
        {
            var uri = tab.Engine.State.Uri;
            var detail = uri is { IsAbsoluteUri: true } && uri.Scheme is ("http" or "https") && uri.UserInfo.Length == 0
                ? SiteLabel(uri) : "Switch to this tab";
            if (uri is { IsAbsoluteUri: true }) destinations.Add(uri.AbsoluteUri);
            results.Add(new(AddressKind.OpenTab, ShortText(tab.Title), detail, "Open tab", "\uE7F4", "", tab));
        }

        var favorites = 0;
        foreach (var bookmark in Store.Bookmarks.Where(item => Matches(item.Title, item.Url)))
        {
            if (!IsSafeSuggestionUrl(bookmark.Url, out var uri) || !destinations.Add(uri.AbsoluteUri)) continue;
            results.Add(new(AddressKind.Favorite, ShortText(bookmark.Title), SiteLabel(uri), "Favorite", "\uE734", uri.AbsoluteUri));
            if (++favorites == 2) break;
        }

        foreach (var recent in Store.RecentSearches.Match(query).Take(2))
            results.Add(new(AddressKind.RecentSearch, recent, "Search again", "Recent search", "\uE721", recent));

        var fromHistory = 0;
        foreach (var item in Store.SearchHistory(query))
        {
            if (!IsSafeSuggestionUrl(item.Url, out var uri) || !destinations.Add(uri.AbsoluteUri)) continue;
            results.Add(new(AddressKind.History, ShortText(item.Title), SiteLabel(uri), "History", "\uE81C", uri.AbsoluteUri));
            if (++fromHistory == 2) break;
        }
        AddressKind? previous = null;
        for (var i = 0; i < results.Count; i++)
        {
            var row = results[i];
            var firstInSection = previous != row.Kind || (i == 1 && query.Length > 0 && results[0].Kind is AddressKind.OpenTab or AddressKind.Favorite or AddressKind.History);
            var uri = row.Kind == AddressKind.OpenTab ? row.Tab?.Engine.State.Uri : null;
            var localIcon = row.Kind is AddressKind.Favorite or AddressKind.History or AddressKind.SiteShortcut
                ? GetCachedAddressIcon(row.Value)
                : uri is { IsAbsoluteUri: true } ? GetCachedAddressIcon(uri.AbsoluteUri) : null;
            var heading = i == 0 && query.Length > 0 && row.Kind is AddressKind.OpenTab or AddressKind.Favorite or AddressKind.History
                ? "Top Hit" : firstInSection ? GetAddressSectionHeading(row.Kind) : null;
            results[i] = row with { SectionHeading = heading, LocalIcon = localIcon, MatchQuery = query };
            previous = row.Kind;
        }
        return results;
    }

    private static string GetAddressSectionHeading(AddressKind kind) => kind switch
    {
        AddressKind.OpenTab => "Open Tabs",
        AddressKind.Favorite => "Bookmarks",
        AddressKind.History => "History",
        AddressKind.RecentSearch => "Recent Searches",
        AddressKind.SiteShortcut => "Site Shortcuts",
        _ => "Calculator"
    };

    private Microsoft.UI.Xaml.Media.Imaging.BitmapImage? GetCachedAddressIcon(string url)
    {
        if (!IsSafeSuggestionUrl(url, out var uri)) return null;
        try
        {
            var path = Store.GetFaviconCachePath(uri.AbsoluteUri);
            return File.Exists(path) ? new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(path)) : null;
        }
        catch { return null; }
    }

    private static bool IsSafeSuggestionUrl(string? value, out Uri uri)
    {
        if (Uri.TryCreate(value, UriKind.Absolute, out var candidate) && candidate.Scheme is ("https" or "http") &&
            candidate.Host.Length > 0 && candidate.UserInfo.Length == 0)
        {
            uri = candidate;
            return true;
        }
        uri = null!;
        return false;
    }

    private static string SiteLabel(Uri uri) => ShortText(uri.GetComponents(UriComponents.Host | UriComponents.Port |
        UriComponents.Path, UriFormat.SafeUnescaped).TrimEnd('/'));

    private static string ShortText(string text) => text.Length <= 220 ? text : text[..219] + "…";

    private readonly ObservableCollection<AddressSuggestion> _liveAddressResults = [];

    private void RefreshSmartAddressSuggestions(AutoSuggestBox source) => BeginSearchSuggestions(source.Text);

    private void PublishAddressResults(AutoSuggestBox source, IReadOnlyList<AddressSuggestion> next, bool openWhenResults = false)
    {
        var open = source.IsSuggestionListOpen || openWhenResults;
        // Keep the same collection bound throughout a typing session. Update
        // common items first and never clear a populated list just to refill it.
        for (var index = 0; index < next.Count; index++)
        {
            if (index == _liveAddressResults.Count) _liveAddressResults.Add(next[index]);
            else if (_liveAddressResults[index] != next[index]) _liveAddressResults[index] = next[index];
        }
        while (_liveAddressResults.Count > next.Count)
            _liveAddressResults.RemoveAt(_liveAddressResults.Count - 1);
        if (!ReferenceEquals(source.ItemsSource, _liveAddressResults))
            source.ItemsSource = _liveAddressResults;
        if (open && next.Count > 0 && !source.IsSuggestionListOpen)
            source.IsSuggestionListOpen = true;
        else if (next.Count == 0)
            source.IsSuggestionListOpen = false;
    }

    private void OnAddressSuggestionContextRequested(UIElement sender, Microsoft.UI.Xaml.Input.ContextRequestedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: AddressSuggestion { Kind: AddressKind.RecentSearch } suggestion })
            return;

        var menu = new MenuFlyout
        {
            MenuFlyoutPresenterStyle = (Style)Application.Current.Resources["MeridianContextMenuPresenterStyle"]
        };
        var remove = new MenuFlyoutItem { Text = "Remove suggestion", Icon = new SymbolIcon(Symbol.Remove) };
        remove.Click += (_, _) => RemoveRecentAddressSuggestion(suggestion);
        menu.Items.Add(remove);
        InitializeContextMenuAcrylic(menu);
        e.Handled = true;
        // Anchor to the address bar, which survives if the suggestion popup loses focus.
        if (e.TryGetPosition(AddressBar, out var point))
            menu.ShowAt(AddressBar, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { Position = point });
        else
            menu.ShowAt(AddressBar);
    }

    private bool RemoveRecentAddressSuggestion(AddressSuggestion item)
    {
        if (item.Kind != AddressKind.RecentSearch || !Store.RecentSearches.Remove(item.Value)) return false;
        if (AddressBar.IsSuggestionListOpen || _isAddressEditing)
            BeginSearchSuggestions(AddressBar.Text);
        return true;
    }

    internal bool VerifyRemoveRecentAddressSuggestionForTest()
    {
        const string prefix = "Meridian remove suggestion fixture";
        var first = prefix + " first";
        var second = prefix + " second";
        Store.RecentSearches.Record(first);
        Store.RecentSearches.Record(second);
        var before = GetAddressSuggestions(prefix);
        try
        {
            var target = before.FirstOrDefault(item => item.Kind == AddressKind.RecentSearch && item.Value == first);
            if (target is null || !RemoveRecentAddressSuggestion(target)) return false;
            var after = GetAddressSuggestions(prefix);
            var reopened = new AddressSearchHistory(Store.RootDir, safeMode: false).Match(prefix);
            return after.Any(item => item.Kind == AddressKind.RecentSearch && item.Value == second) &&
                !after.Any(item => item.Kind == AddressKind.RecentSearch && item.Value == first) &&
                reopened.SequenceEqual(new[] { second }) &&
                !RemoveRecentAddressSuggestion(target with { Kind = AddressKind.History });
        }
        finally
        {
            Store.RecentSearches.Remove(first);
            Store.RecentSearches.Remove(second);
        }
    }
    private async Task SubmitSmartAddressAsync(string input, AddressSuggestion? suggestion, Action<string>? copyForTest = null)
    {
        DismissSearchSuggestions(restoreText: false);
        try
        {
            (string Title, string Message)? egg = input.Trim().ToLowerInvariant() switch
            {
                "meridian://42" => ("The answer is 42", "Your open-tab count is a separate question."),
                "meridian://warp" => ("Warp speed", "Captain, this browser has room for one more tab."),
                "meridian://potato" => ("Potato mode", "Your browser is now powered by one very judgmental potato."),
                "meridian://north-pole" => ("North Pole dispatch", "Santa left a clue: shake the Start Page wallpaper, or type SNOW there."),
                _ => null
            };
            if (egg is { } notice)
            {
                MeridianEggNotice.Title = notice.Title;
                MeridianEggNotice.Message = notice.Message;
                MeridianEggNotice.IsOpen = true;
                if (ActiveTab is { } eggTab)
                {
                    if (eggTab.Engine.Surface is Control browser) browser.Focus(FocusState.Programmatic);
                    if (_isAddressEditing) OnAddressBarLostFocus(AddressBar, new RoutedEventArgs());
                    SyncToolbarToTab(eggTab);
                }
                return;
            }
            if (suggestion is { Kind: AddressKind.OpenTab })
            {
                if (suggestion.Tab is { } tab && Tabs.Contains(tab))
                {
                    SelectTab(tab);
                    if (tab.Engine.Surface is not Control browser || !browser.Focus(FocusState.Programmatic))
                        NewTabButton.Focus(FocusState.Programmatic);
                }
                return;
            }

            if (suggestion is { Kind: AddressKind.Calculator } ||
                (suggestion is null && AddressBarParser.TryCalculate(input, out _)))
            {
                string value;
                if (suggestion is not null) value = suggestion.Value;
                else if (AddressBarParser.TryCalculate(input, out var result))
                    value = result.ToString(CultureInfo.InvariantCulture);
                else return;
                AddressBar.Text = value;
                if (copyForTest is not null) copyForTest(value);
                else
                {
                    var content = new DataPackage();
                    content.SetText(value);
                    Clipboard.SetContent(content);
                }
                return;
            }

            if (ActiveTab is not { } current) return;
            var text = (suggestion?.Value ?? input).Trim();
            if (text.Length == 0) return;
            if (suggestion?.Kind is AddressKind.Favorite or AddressKind.History or AddressKind.SiteShortcut)
            {
                if (IsSafeSuggestionUrl(text, out var saved))
                    await current.Engine.NavigateAsync(saved);
                return;
            }

            var shortcut = AddressBarParser.TrySiteShortcut(text, out var site);
            var target = shortcut ? site! : AddressBarParser.Resolve(text, Store.GetSetting("search_engine", "google"),
                Store.GetSetting("search_custom_url"));
            var search = !shortcut && !AddressBarParser.IsUrl(text);
            await current.Engine.NavigateAsync(target);
            if (search) Store.RecentSearches.Record(text);
        }
        catch (Exception ex)
        {
            Diagnostics.Log("WARN", $"Address action could not complete: {ex.GetType().Name}");
        }
    }

    internal async Task<(bool Categories, bool SwitchTab, bool Calculate, bool ProfileOnly)> VerifySmartAddressBarAsync(BrowserTab other)
    {
        var original = ActiveTab;
        var urlBefore = other.Engine.State.Uri;
        var switchSuggestion = GetAddressSuggestions(other.Title).FirstOrDefault(row => ReferenceEquals(row.Tab, other));
        if (switchSuggestion is not null) await SubmitSmartAddressAsync(other.Title, switchSuggestion);
        var switched = switchSuggestion is not null && ReferenceEquals(ActiveTab, other) && other.Engine.State.Uri == urlBefore;
        if (original is not null) SelectTab(original);

        const string fixture = "Address fixture";
        Store.RecordVisit(fixture + " history", "https://example.com/address-fixture-history");
        Store.AddBookmark(fixture + " favorite", "https://example.com/address-fixture-favorite");
        Store.RecentSearches.Record(fixture + " recent");
        var matches = GetAddressSuggestions(fixture);
        var categories = new[] { AddressKind.Favorite, AddressKind.History, AddressKind.RecentSearch }
            .All(kind => matches.Any(item => item.Kind == kind))
            && GetAddressSuggestions("yt bread").Any(item => item.Kind == AddressKind.SiteShortcut);

        var preview = GetAddressSuggestions("(12 + 3) / 5").FirstOrDefault(item => item.Kind == AddressKind.Calculator);
        string? copied = null;
        var page = ActiveTab?.Engine.State.Uri;
        await SubmitSmartAddressAsync("(12 + 3) / 5", preview, value => copied = value);
        var calculate = preview?.Value == "3" && copied == "3" && ActiveTab?.Engine.State.Uri == page;
        if (ActiveTab is { } current) SyncToolbarToTab(current);

        var persisted = new AddressSearchHistory(Store.RootDir, safeMode: false);
        var isolated = new AddressSearchHistory(Path.Combine(Store.RootDir, "omnibox-test-another-profile"), safeMode: false);
        var profileOnly = persisted.Match(fixture).Count == 1 && isolated.Match(fixture).Count == 0;
        persisted.Clear(TimeSpan.FromMinutes(1));
        return (categories, switched, calculate, profileOnly && new AddressSearchHistory(Store.RootDir, false).Match(fixture).Count == 0);
    }
}
