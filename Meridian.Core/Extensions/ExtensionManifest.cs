using System.Text.Json;

namespace Meridian.Core.Extensions;

public sealed record ExtensionManifest(
    string Name,
    string Version,
    int ManifestVersion,
    string Description,
    IReadOnlyList<string> Permissions,
    IReadOnlyList<string> HostPermissions,
    bool HasBroadHostAccess,
    string? DefaultPopup);

public static class ExtensionManifestParser
{
    private static readonly string[] BroadHostPatterns =
    {
        "<all_urls>",
        "*://*/*",
        "http://*/*",
        "https://*/*",
        "*://*/"
    };

    public static ExtensionManifest ParseFile(string manifestPath)
    {
        if (!File.Exists(manifestPath))
            throw new FileNotFoundException("manifest.json not found in extension folder.", manifestPath);

        var json = File.ReadAllText(manifestPath);
        return ParseJson(json);
    }

    public static ExtensionManifest ParseJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("manifest.json root must be a JSON object.");

        var name = GetRequiredString(root, "name");
        var version = GetRequiredString(root, "version");

        if (!root.TryGetProperty("manifest_version", out var mvProp) || mvProp.ValueKind != JsonValueKind.Number || !mvProp.TryGetInt32(out var manifestVersion))
            throw new InvalidDataException("manifest.json missing integer 'manifest_version'.");
        if (manifestVersion is not (2 or 3))
            throw new InvalidDataException($"Unsupported manifest_version: {manifestVersion}. Expected 2 or 3.");

        var description = root.TryGetProperty("description", out var descProp) && descProp.ValueKind == JsonValueKind.String
            ? descProp.GetString() ?? ""
            : "";

        var permissions = new List<string>();
        var hostPermissions = new List<string>();

        if (root.TryGetProperty("permissions", out var permsProp) && permsProp.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in permsProp.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String) continue;
                var val = item.GetString();
                if (string.IsNullOrWhiteSpace(val)) continue;
                if (IsHostPattern(val))
                    hostPermissions.Add(val);
                else
                    permissions.Add(val);
            }
        }

        if (root.TryGetProperty("host_permissions", out var hostPermsProp) && hostPermsProp.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in hostPermsProp.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String) continue;
                var val = item.GetString();
                if (!string.IsNullOrWhiteSpace(val))
                    hostPermissions.Add(val);
            }
        }

        var hasBroadHostAccess = hostPermissions.Any(IsBroadHostPattern);
        var defaultPopup = ExtractDefaultPopup(root);

        return new ExtensionManifest(
            name,
            version,
            manifestVersion,
            description,
            permissions,
            hostPermissions,
            hasBroadHostAccess,
            defaultPopup);
    }

    private static string GetRequiredString(JsonElement root, string propName)
    {
        if (!root.TryGetProperty(propName, out var prop) || prop.ValueKind != JsonValueKind.String)
            throw new InvalidDataException($"manifest.json missing required string '{propName}'.");
        var val = prop.GetString();
        if (string.IsNullOrWhiteSpace(val))
            throw new InvalidDataException($"manifest.json '{propName}' cannot be empty.");
        return val;
    }

    private static bool IsHostPattern(string value) =>
        value == "<all_urls>" || value.Contains("://", StringComparison.Ordinal);

    private static bool IsBroadHostPattern(string pattern)
    {
        if (BroadHostPatterns.Contains(pattern, StringComparer.OrdinalIgnoreCase))
            return true;
        var schemeIdx = pattern.IndexOf("://", StringComparison.Ordinal);
        if (schemeIdx < 0) return false;
        var rest = pattern[(schemeIdx + 3)..];
        var slashIdx = rest.IndexOf('/');
        var host = slashIdx >= 0 ? rest[..slashIdx] : rest;
        return host == "*" || host.StartsWith("*.", StringComparison.Ordinal);
    }

    private static string? ExtractDefaultPopup(JsonElement root)
    {
        foreach (var key in new[] { "action", "browser_action", "page_action" })
        {
            if (root.TryGetProperty(key, out var actionProp) &&
                actionProp.ValueKind == JsonValueKind.Object &&
                actionProp.TryGetProperty("default_popup", out var popupProp) &&
                popupProp.ValueKind == JsonValueKind.String)
            {
                var popup = popupProp.GetString();
                if (!string.IsNullOrWhiteSpace(popup))
                    return popup.TrimStart('/');
            }
        }
        return null;
    }
}
