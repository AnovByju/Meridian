using System.Text.Json;

namespace Meridian.Shell;

internal sealed record ToolbarLayout(string[] Order, string[] Hidden, string DownloadsMode)
{
    internal const string SettingsKey = "toolbar_layout_v1";
    internal static readonly string[] OptionalActions = ["downloads", "share", "overview", "pip"];
    internal static readonly string[] Toggleable = ["sidebar", "share", "overview", "pip"];

    internal static ToolbarLayout Default => new([.. OptionalActions], ["pip"], "auto");

    internal static ToolbarLayout FromSettings(string? json)
    {
        if (string.IsNullOrEmpty(json) || json.Length > 4096) return Default;
        try { return JsonSerializer.Deserialize<ToolbarLayout>(json)?.Normalized() ?? Default; }
        catch (JsonException) { return Default; }
    }

    internal string ToSettings() => JsonSerializer.Serialize(Normalized());

    internal ToolbarLayout Normalized() => new(
        (Order ?? []).Where(OptionalActions.Contains).Concat(OptionalActions).Distinct().ToArray(),
        (Hidden ?? []).Where(Toggleable.Contains).Distinct().ToArray(),
        DownloadsMode is "always" or "hidden" ? DownloadsMode : "auto");

    internal bool Allows(string id, bool hasDownloads) => id == "downloads"
        ? DownloadsMode == "always" || (DownloadsMode == "auto" && hasDownloads)
        : !Hidden.Contains(id);
}
