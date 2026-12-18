using Meridian.Core.Engine;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Windows.UI;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private string _typedSearchText = "";
    private int _searchSelection = -1;
    private long _searchRequestNumber;
    private CancellationTokenSource? _searchRequest;
    private Func<string, CancellationToken, Task<IReadOnlyList<string>>>? _suggestionFixture;
    private bool _updatingSearchSelection;
    private bool _searchSelectionFromPointer;
    private bool _addressHeadingPressed;
    private long _lastWebSuggestionVersion;

    private AddressSuggestion? SelectedSearchSuggestion =>
        AddressBar.IsSuggestionListOpen && _searchSelection >= 0 && _searchSelection < _liveAddressResults.Count
            ? _liveAddressResults[_searchSelection] : null;

    private ListView? SearchSuggestionList => (_opticalPopup?.Child as Border)?.Child as ListView;

    private void BeginSearchSuggestions(string raw)
    {
        DismissTabHoverPreview();
        CancelSearchFetch();
        var number = _searchRequestNumber;
        _typedSearchText = raw;
        _addressHeadingPressed = false;
        SelectSearchRow(-1, scroll: false);
        var query = raw.Trim();
        if (query.Length == 0 || query.StartsWith("meridian://", StringComparison.OrdinalIgnoreCase))
        {
            PublishAddressResults(AddressBar, []);
            return;
        }
        var local = GetAddressSuggestions(query).Take(10).ToArray();
        PublishAddressResults(AddressBar, local, openWhenResults: true);
        var engine = Store.GetSetting("search_engine", "google");
        if (local.Length == 10 || !AddressSuggestionProvider.AllowsWebQuery(query, engine) ||
            (_isSelfTest && _suggestionFixture is null) ||
            !Store.GetBoolSetting("search_suggestions", false))
            return;
        var request = new CancellationTokenSource();
        _searchRequest = request;
        _ = FetchSearchSuggestionsAsync(raw, query, local, number, request);
    }

    private async Task FetchSearchSuggestionsAsync(string raw, string query, AddressSuggestion[] local,
        long number, CancellationTokenSource request)
    {
        try
        {
            await Task.Delay(_suggestionFixture is null ? 180 : 20, request.Token);
            var phrases = await (_suggestionFixture ?? AddressSuggestionProvider.GoogleAsync)(query, request.Token);
            if (request.IsCancellationRequested || number != _searchRequestNumber || !_isAddressEditing ||
                raw != _typedSearchText || AddressBar.Text != raw || phrases.Count == 0 ||
                !Store.GetSetting("search_engine", "google").Equals("google", StringComparison.OrdinalIgnoreCase) ||
                !Store.GetBoolSetting("search_suggestions", false)) return;

            var names = new HashSet<string>(local.Select(row => row.Title), StringComparer.OrdinalIgnoreCase);
            var results = new List<AddressSuggestion>(local);
            bool first = true;
            foreach (var phrase in phrases)
            {
                if (results.Count == 10) break;
                if (!names.Add(phrase)) continue;
                results.Add(new(AddressKind.WebSearch, phrase, "", "Google suggestion", "\uE721", phrase)
                { SectionHeading = first ? "Google Suggestions" : null, MatchQuery = query });
                first = false;
            }
            if (results.Count == local.Length) return;
            var selected = SelectedSearchSuggestion;
            var selectedIndex = selected is null ? -1 : results.IndexOf(selected);
            PublishAddressResults(AddressBar, results, openWhenResults: true);
            if (selectedIndex >= 0) SelectSearchRow(selectedIndex, scroll: false, fromPointer: _searchSelectionFromPointer);
            _lastWebSuggestionVersion = number;
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (ReferenceEquals(_searchRequest, request)) _searchRequest = null;
            request.Dispose();
        }
    }

    private void CancelSearchFetch()
    {
        ++_searchRequestNumber;
        var request = _searchRequest;
        _searchRequest = null;
        request?.Cancel();
    }

    private void DismissSearchSuggestions(bool restoreText)
    {
        CancelSearchFetch();
        if (restoreText && AddressBar.Text != _typedSearchText)
            AddressBar.Text = _typedSearchText;
        SelectSearchRow(-1, scroll: false);
        AddressBar.IsSuggestionListOpen = false;
        if (restoreText) FindAddressEditor(AddressBar)?.Select(AddressBar.Text.Length, 0);
    }

private void SelectSearchRow(int index, bool scroll, bool fromPointer = false)
    {
        if (_updatingSearchSelection) return;
        _updatingSearchSelection = true;
        try
        {
            _searchSelection = index >= 0 && index < _liveAddressResults.Count ? index : -1;
            _searchSelectionFromPointer = _searchSelection >= 0 && fromPointer;
            if (SearchSuggestionList is { } list)
            {
                if (list.SelectedIndex != _searchSelection) list.SelectedIndex = _searchSelection;
                // Paint explicitly; template reassignment can make native SelectionChanged
                // run before the visible row's selection state reaches its content.
                SizeVisibleSearchRows(list);
                if (scroll && _searchSelection >= 0)
                    list.ScrollIntoView(_liveAddressResults[_searchSelection]);
            }
            UpdateAddressInlinePreview(_searchSelection < 0 ? null : _liveAddressResults[_searchSelection]);
        }
        finally { _updatingSearchSelection = false; }
    }

    private void UpdateAddressInlinePreview(AddressSuggestion? selection)
    {
        var editor = FindAddressEditor(AddressBar);
        if (editor is not null)
        {
            editor.Opacity = selection is not null && !_isHighContrast ? 0 : 1;
            editor.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        }
        AddressInlineSuggestion.Inlines.Clear();
        if (selection is null || _isHighContrast)
        {
            AddressInlineSuggestion.Visibility = Visibility.Collapsed;
            return;
        }
        var parts = AddressSuggestionText.Match(selection.Title, _typedSearchText);
        AddressInlineSuggestion.Inlines.Add(new Run { Text = parts.Before });
        AddressInlineSuggestion.Inlines.Add(new Run { Text = parts.Match, FontWeight = Microsoft.UI.Text.FontWeights.Bold });
        AddressInlineSuggestion.Inlines.Add(new Run { Text = parts.After });
        var engine = Store.GetSetting("search_engine", "google").ToLowerInvariant() switch
        {
            "bing" => "Bing", "duckduckgo" => "DuckDuckGo", "custom" => "the web", _ => "Google"
        };
        if (selection.Kind is AddressKind.WebSearch or AddressKind.RecentSearch)
        {
            var ink = !_brightToolbarInkApplied && AddressMenuTheme == ElementTheme.Dark
                ? Color.FromArgb(188, 225, 238, 255) : Color.FromArgb(225, 41, 68, 101);
            AddressInlineSuggestion.Inlines.Add(new Run { Text = $" — Search {engine}", Foreground = new SolidColorBrush(ink) });
        }
        AddressInlineSuggestion.Visibility = Visibility.Visible;
    }

    private bool TryHandleSearchSuggestionKey(VirtualKey key, bool requireFocus = true,
        Func<string, AddressSuggestion?, Task>? submit = null)
    {
        if (!_isAddressEditing || (requireFocus && !(AddressBar.FocusState != FocusState.Unfocused ||
            FindAddressEditor(AddressBar)?.FocusState is FocusState.Keyboard or FocusState.Pointer or FocusState.Programmatic)))
            return false;
        _addressHeadingPressed = false;
        if (key == VirtualKey.Escape && (AddressBar.IsSuggestionListOpen || _searchRequest is not null))
        {
            DismissSearchSuggestions(restoreText: true);
            return true;
        }
        if (!AddressBar.IsSuggestionListOpen || _liveAddressResults.Count == 0) return false;
        if (key is VirtualKey.Up or VirtualKey.Down)
        {
            SelectSearchRow(AddressSuggestionText.Step(_searchSelection, key == VirtualKey.Up ? -1 : 1,
                _liveAddressResults.Count), scroll: true);
            return true;
        }
        if (key == VirtualKey.Enter && SelectedSearchSuggestion is { } selected)
        {
            if (submit is null) _ = SubmitSmartAddressAsync(_typedSearchText, selected);
            else _ = submit(_typedSearchText, selected);
            return true;
        }
        return false;
    }

    private void OnSearchSuggestionPointerEntered(object sender, PointerRoutedEventArgs args)
    {
        if (args.Pointer.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Mouse ||
            sender is not FrameworkElement { DataContext: AddressSuggestion row } body ||
            !AddressBar.IsSuggestionListOpen) return;
        var position = args.GetCurrentPoint(body).Position;
        if (position.X < 0 || position.X >= body.ActualWidth ||
            position.Y < 0 || position.Y >= body.ActualHeight) return;
        int index = _liveAddressResults.IndexOf(row);
        _addressHeadingPressed = false;
        if (index < 0) return;
        if (index != _searchSelection || !_searchSelectionFromPointer)
            SelectSearchRow(index, scroll: false, fromPointer: true);
        // The native popup can appear before our optical observer has cached it.
        if (SearchSuggestionList is null)
            for (DependencyObject? parent = body; parent is not null; parent = VisualTreeHelper.GetParent(parent))
                if (parent is ListView list)
                {
                    if (list.SelectedIndex != index) list.SelectedIndex = index;
                    SizeVisibleSearchRows(list);
                    break;
                }
    }

    private void ClearAddressHeadingHover()
    {
        // A section heading is just a label. Do not discard an arrow-key selection
        // when a user rests the pointer over it.
        if (_searchSelectionFromPointer) SelectSearchRow(-1, scroll: false);
    }

    private void OnAddressSectionTitleEntered(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse && _searchSelectionFromPointer)
            ClearAddressHeadingHover();
    }

    private void OnAddressSectionTitlePressed(object sender, PointerRoutedEventArgs e)
    {
        ClearAddressHeadingHover();
        _addressHeadingPressed = true;
        e.Handled = true;
    }

    private void OnAddressSectionTitleReleased(object sender, PointerRoutedEventArgs e) => e.Handled = true;
    private void OnAddressSectionTitleTapped(object sender, TappedRoutedEventArgs e) => e.Handled = true;

    internal async Task<(bool First, bool Keyboard, bool Empty, bool Stale, bool Offline)> VerifyModernSearchFlowAsync()
    {
        const string seed = "meridian fixture garden";
        const string stale = "meridian fixture stale";
        const string fresh = "meridian fixture fresh";
        var oldEngine = Store.GetSetting("search_engine", "google");
        var oldSuggestions = Store.GetSetting("search_suggestions", "0");
        var slow = new TaskCompletionSource<IReadOnlyList<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            Store.SetSetting("search_engine", "google");
            Store.SetSetting("search_suggestions", "1");
            Store.RecentSearches.Record(seed);
            FocusAddressBarForTest();
            AddressBar.Text = "meridian fixture g";
            BeginSearchSuggestions(AddressBar.Text);
            var first = AddressBar.IsSuggestionListOpen && _liveAddressResults.Any(r => r.Value == seed);
            var down = TryHandleSearchSuggestionKey(VirtualKey.Down, requireFocus: false);
            var up = TryHandleSearchSuggestionKey(VirtualKey.Up, requireFocus: false);
            var inline = AddressInlineSuggestion.Visibility == Visibility.Visible;
            var captured = false;
            var enter = TryHandleSearchSuggestionKey(VirtualKey.Enter, requireFocus: false,
                submit: (typed, row) => { captured = typed == "meridian fixture g" && row is not null; return Task.CompletedTask; });
            var escape = TryHandleSearchSuggestionKey(VirtualKey.Escape, requireFocus: false) &&
                !AddressBar.IsSuggestionListOpen && AddressBar.Text == "meridian fixture g" &&
                AddressInlineSuggestion.Visibility == Visibility.Collapsed;
            AddressBar.Text = "";
            BeginSearchSuggestions("");
            var empty = !AddressBar.IsSuggestionListOpen && _liveAddressResults.Count == 0;
            _suggestionFixture = (q, _) => q == stale ? slow.Task : Task.FromResult<IReadOnlyList<string>>([fresh + " result"]);
            AddressBar.Text = stale;
            BeginSearchSuggestions(stale);
            await Task.Delay(65);
            AddressBar.Text = fresh;
            BeginSearchSuggestions(fresh);
            for (var i = 0; i < 20 && _lastWebSuggestionVersion != _searchRequestNumber; i++) await Task.Delay(35);
            slow.TrySetResult([stale + " result"]);
            await Task.Delay(65);
            var latest = _liveAddressResults.Any(r => r.Value == fresh + " result") &&
                _liveAddressResults.All(r => r.Value != stale + " result");
            _suggestionFixture = (_, _) => Task.FromResult<IReadOnlyList<string>>([]);
            AddressBar.Text = "meridian fixture g";
            BeginSearchSuggestions(AddressBar.Text);
            for (var i = 0; i < 20 && _searchRequest is not null; i++) await Task.Delay(35);
            var offline = _liveAddressResults.Any(r => r.Value == seed) &&
                _liveAddressResults.All(r => r.Kind != AddressKind.WebSearch);
            return (first, down && up && inline && enter && captured && escape, empty, latest, offline);
        }
        finally
        {
            slow.TrySetResult([]);
            _suggestionFixture = null;
            DismissSearchSuggestions(restoreText: false);
            ExitAddressEditingForTest();
            Store.SetSetting("search_engine", oldEngine);
            Store.SetSetting("search_suggestions", oldSuggestions);
            Store.RecentSearches.Remove(seed);
        }
    }
}