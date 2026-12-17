using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private const string SavedReadingListKey = "startpage_reading_list";
    private const int ReadingListLimit = 100;
    private sealed record ReadingListItem(string Title, string Url);

    private static bool IsSavableWebsite(Uri? uri) =>
        uri is { IsAbsoluteUri: true, Scheme: "http" or "https" } &&
        uri.Host.Length != 0 && uri.UserInfo.Length == 0 && uri.AbsoluteUri.Length <= 4096;

    private static Uri? GetSavableTabUri(BrowserTab tab)
    {
        var state = tab.Engine.State;
        // New/background tabs can receive their first document after their tab button is visible.
        // Prefer an in-flight navigation to the previous site's committed address.
        var uri = tab.PendingChromeNavigation ??
            (state.Uri is null || state.Uri.AbsoluteUri == "about:blank" ? tab.InitialTabAddress : state.Uri);
        return IsSavableWebsite(uri) ? uri : null;
    }

    private Uri? GetSaveableTabUri(object sender) =>
        sender is FrameworkElement { Tag: BrowserTab tab } && Tabs.Contains(tab) ? GetSavableTabUri(tab) : null;

    private static string SavedTabTitle(BrowserTab tab, Uri uri)
    {
        var title = tab.Title.Trim();
        return title.Length == 0 ? uri.Host : (title.Length > 200 ? title[..200] : title);
    }

    private void OnAddTabToFavoritesClick(object sender, RoutedEventArgs e)
    {
        if (GetSaveableTabUri(sender) is not { } uri ||
            sender is not FrameworkElement { Tag: BrowserTab tab }) return;
        SaveFavorite(uri, SavedTabTitle(tab, uri));
    }

    private bool SaveFavorite(Uri? uri, string? title)
    {
        if (!IsSavableWebsite(uri)) return false;
        var address = uri!.AbsoluteUri;
        var cleanTitle = string.IsNullOrWhiteSpace(title) ? uri.Host : title.Trim();
        var added = !Store.Bookmarks.Any(entry => string.Equals(entry.Url, address, StringComparison.Ordinal));
        if (added) Store.AddBookmark(cleanTitle[..Math.Min(cleanTitle.Length, 200)], address);
        if (!StartPageManager.GetSections(Store).Any(section => section.Id == "favorites" && section.Enabled))
            StartPageManager.SetSectionEnabled(Store, "favorites", true);
        BroadcastSavedStartPageUpdate();
        return added;
    }

    private void OnAddTabToReadingListClick(object sender, RoutedEventArgs e)
    {
        if (GetSaveableTabUri(sender) is not { } uri || sender is not FrameworkElement { Tag: BrowserTab tab }) return;

        var items = ReadSavedReadingList();
        if (!items.Any(entry => string.Equals(entry.Url, uri.AbsoluteUri, StringComparison.Ordinal)))
        {
            items.Insert(0, new ReadingListItem(SavedTabTitle(tab, uri), uri.AbsoluteUri));
            Store.SetSetting(SavedReadingListKey, JsonSerializer.Serialize(items.Take(ReadingListLimit)));
        }
        if (!StartPageManager.GetSections(Store).Any(section => section.Id == "reading_list" && section.Enabled))
            StartPageManager.SetSectionEnabled(Store, "reading_list", true);
        BroadcastSavedStartPageUpdate();
    }

    private long _savedHomeRevision;

    private void BroadcastSavedStartPageUpdate()
    {
        // An already-open document is patched in place. Also regenerate the HTML for
        // session/history entries that load the profile's file directly.
        _ = StartPageUri;
        QueueSavedStartPageUpdate();
        if (!WorkspaceWindows.TryGetValue(_profileId, out var windows)) return;
        foreach (var window in windows.ToArray())
            if (!ReferenceEquals(window, this) && ReferenceEquals(window.Store, Store))
                window.QueueSavedStartPageUpdate();
    }

    private void QueueSavedStartPageUpdate()
    {
        ++_savedHomeRevision;
        if (ActiveTab is { } current) _ = ApplySavedStartPageUpdateAsync(current);
    }

    private async Task ApplySavedStartPageUpdateAsync(BrowserTab tab)
    {
        var revision = _savedHomeRevision;
        var documentRevision = tab.SavedStartPageDocumentRevision;
        if (tab.AppliedSavedHomeRevision >= revision || !ReferenceEquals(tab, ActiveTab)) return;
        if (tab.Engine.State is not { IsLoading: false, Uri: { } uri } || !IsOwnStartPageDocument(uri)) return;
        try
        {
            var reading = new StringBuilder();
            AppendStartPageReadingList(reading);
            var payload = JsonSerializer.Serialize(new
            {
                revision,
                favorites = Store.Bookmarks.Where(item => Uri.TryCreate(item.Url, UriKind.Absolute, out var linked) &&
                    IsSavableWebsite(linked)).Select(item => new
                    {
                        url = item.Url, title = item.Title, icon = Store.GetCachedFaviconDataUri(item.Url)
                    }).ToArray(),
                reading = reading.ToString(),
                enabled = StartPageManager.GetSections(Store).Where(section => section.Id is "favorites" or "reading_list")
                    .ToDictionary(section => section.Id, section => section.Enabled)
            });
            var destination = JsonSerializer.Serialize(uri.AbsoluteUri);
            var result = await tab.Engine.ExecuteScriptAsync(
                $"location.href === {destination} && window.meridianRefreshSavedSections?.({payload}) === true");
            if (result == "true" && tab.SavedStartPageDocumentRevision == documentRevision)
                tab.AppliedSavedHomeRevision = Math.Max(tab.AppliedSavedHomeRevision, revision);
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            // A page that is navigating or being torn down needs no immediate mutation.
        }
    }

    internal async Task<bool> VerifySavedLinksUpdateOpenStartPageAsync(BrowserTab site, BrowserTab home)
    {
        if (!IsTestRun || !Tabs.Contains(site) || !Tabs.Contains(home) ||
            !IsOwnStartPageDocument(home.Engine.State.Uri) || site.Engine.State.Uri is not { } url ||
            !IsSavableWebsite(url) || ReferenceEquals(home, site))
            return false;

        var encoded = JsonSerializer.Serialize(url.AbsoluteUri);
        var check = "document.querySelectorAll('section').length > 0 && " +
            "['favorites','reading_list'].every(id => [...document.querySelectorAll('section[data-section='+id+'] a')]" +
            ".some(link => link.href === " + encoded + ") && !document.querySelector('section[data-section='+id+']').hidden)";
        const string marker = "window.__meridianSavedLinksProbe = 1729";
        SelectTab(home);
        if (await home.Engine.ExecuteScriptAsync(marker) != "1729") return false;
        var foreground = Tabs.FirstOrDefault(tab => !ReferenceEquals(tab, site) && !ReferenceEquals(tab, home));
        if (foreground is null) return false;
        SelectTab(foreground);
        var boundMenuItem = new Button { Tag = site };
        OnAddTabToFavoritesClick(boundMenuItem, new RoutedEventArgs());
        OnAddTabToReadingListClick(boundMenuItem, new RoutedEventArgs());
        if (!ReferenceEquals(ActiveTab, foreground)) return false;
        SelectTab(home);
        for (var retry = 0; retry < 35; retry++)
        {
            if (await home.Engine.ExecuteScriptAsync(check) == "true")
            {
                var reopened = new LocalDataStore(Store.RootDir);
                return await home.Engine.ExecuteScriptAsync("window.__meridianSavedLinksProbe") == "1729" &&
                    reopened.Bookmarks.Any(entry => entry.Url == url.AbsoluteUri) &&
                    reopened.GetSetting(SavedReadingListKey, "").Contains(url.AbsoluteUri, StringComparison.Ordinal);
            }
            await Task.Delay(50);
        }
        return false;
    }

    private List<ReadingListItem> ReadSavedReadingList()
    {
        try
        {
            var stored = Store.GetSetting(SavedReadingListKey, "[]");
            if (stored.Length > 1_200_000) return [];
            return (JsonSerializer.Deserialize<List<ReadingListItem>>(stored) ?? [])
                .Where(item => item is { Title.Length: > 0 and <= 200 } &&
                    Uri.TryCreate(item.Url, UriKind.Absolute, out var uri) && IsSavableWebsite(uri))
                .Take(ReadingListLimit).ToList();
        }
        catch (JsonException) { return []; }
    }

    private void RemoveSavedReadingListItem(Uri uri)
    {
        var items = ReadSavedReadingList();
        if (items.RemoveAll(item => string.Equals(item.Url, uri.AbsoluteUri, StringComparison.Ordinal)) == 0) return;
        Store.SetSetting(SavedReadingListKey, JsonSerializer.Serialize(items));
        BroadcastSavedStartPageUpdate();
    }

    private void AppendStartPageReadingList(StringBuilder sb)
    {
        sb.Append("<h2>Reading List</h2>");
        var items = ReadSavedReadingList();
        if (items.Count == 0)
        {
            sb.Append("<div class='privacy'><div>No saved Reading List items yet.</div></div>");
            return;
        }

        sb.Append("<div class='suggestion-grid'>");
        foreach (var item in items)
        {
            var title = WebUtility.HtmlEncode(item.Title);
            var uri = new Uri(item.Url);
            var url = WebUtility.HtmlEncode(uri.AbsoluteUri);
            sb.Append($"<div class='reading-list-card'><a class='suggestion-card' href='{url}'><span style='min-width:0'>" +
                $"<span class='suggestion-title'>{title}</span><span class='suggestion-site'>{WebUtility.HtmlEncode(uri.Host)}</span></span></a>" +
                $"<button type='button' class='reading-list-remove' data-remove-reading='{url}' aria-label='Remove {title} from Reading List' title='Remove from Reading List'>&times;</button></div>");
        }
        sb.Append("</div>");
    }
}
