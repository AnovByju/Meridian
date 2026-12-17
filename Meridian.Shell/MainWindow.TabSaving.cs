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

    private Uri? GetSaveableTabUri(object sender) =>
        sender is FrameworkElement { Tag: BrowserTab tab } && Tabs.Contains(tab) &&
            IsSavableWebsite(tab.Engine.State.Uri) ? tab.Engine.State.Uri : null;

    private static string SavedTabTitle(BrowserTab tab, Uri uri)
    {
        var title = tab.Title.Trim();
        return title.Length == 0 ? uri.Host : (title.Length > 200 ? title[..200] : title);
    }

    private void OnAddTabToFavoritesClick(object sender, RoutedEventArgs e)
    {
        if (GetSaveableTabUri(sender) is not { } uri ||
            sender is not FrameworkElement { Tag: BrowserTab tab } ||
            Store.Bookmarks.Any(entry => string.Equals(entry.Url, uri.AbsoluteUri, StringComparison.OrdinalIgnoreCase)))
            return;
        Store.AddBookmark(SavedTabTitle(tab, uri), uri.AbsoluteUri);
    }

    private void OnAddTabToReadingListClick(object sender, RoutedEventArgs e)
    {
        if (GetSaveableTabUri(sender) is not { } uri || sender is not FrameworkElement { Tag: BrowserTab tab }) return;

        var items = ReadSavedReadingList();
        if (items.Any(entry => string.Equals(entry.Url, uri.AbsoluteUri, StringComparison.Ordinal))) return;
        items.Insert(0, new ReadingListItem(SavedTabTitle(tab, uri), uri.AbsoluteUri));
        Store.SetSetting(SavedReadingListKey, JsonSerializer.Serialize(items.Take(ReadingListLimit)));
        // Adding the first item makes the existing Start Page section discoverable.
        if (items.Count == 1) StartPageManager.SetSectionEnabled(Store, "reading_list", true);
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
            sb.Append($"<a class='suggestion-card' href='{WebUtility.HtmlEncode(uri.AbsoluteUri)}'><span style='min-width:0'>" +
                $"<span class='suggestion-title'>{title}</span><span class='suggestion-site'>{WebUtility.HtmlEncode(uri.Host)}</span></span></a>");
        }
        sb.Append("</div>");
    }
}
