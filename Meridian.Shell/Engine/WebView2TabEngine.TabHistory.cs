using System.Text.Json;

namespace Meridian.Shell.Engine;

public sealed partial class WebView2TabEngine
{
    internal sealed record DirectionalHistoryEntry(int Id, string Title, string Url);

    internal async Task<IReadOnlyList<DirectionalHistoryEntry>> GetDirectionalHistoryAsync(bool forward)
    {
        using var result = JsonDocument.Parse(await CallDevToolsProtocolAsync("Page.getNavigationHistory", "{}")
            .WaitAsync(TimeSpan.FromSeconds(2)));
        var root = result.RootElement;
        if (!root.TryGetProperty("currentIndex", out var current) || !current.TryGetInt32(out var index) ||
            !root.TryGetProperty("entries", out var entries) || entries.ValueKind != JsonValueKind.Array ||
            index < 0 || index >= entries.GetArrayLength())
            return [];

        var nearby = new List<DirectionalHistoryEntry>();
        for (var i = index + (forward ? 1 : -1); i >= 0 && i < entries.GetArrayLength() && nearby.Count < 12;
             i += forward ? 1 : -1)
        {
            var entry = entries[i];
            if (entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty("id", out var id) || !id.TryGetInt32(out var entryId))
                continue;
            var title = ReadString(entry, "title");
            var url = ReadString(entry, "url");
            nearby.Add(new(entryId, title, url));
        }
        return nearby;

        static string ReadString(JsonElement entry, string field) =>
            entry.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
    }

    internal async Task GoToHistoryEntryAsync(int id)
    {
        var arguments = JsonSerializer.Serialize(new { entryId = id });
        _ = await CallDevToolsProtocolAsync("Page.navigateToHistoryEntry", arguments)
            .WaitAsync(TimeSpan.FromSeconds(2));
    }
}
