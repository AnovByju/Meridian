using System.Text.Json;

namespace Meridian.Shell;

internal sealed record BrowserProfile(string Id, string Name, string Symbol = "person",
    string Color = "blue", bool Archived = false)
{
    public const string DefaultId = "default";
    public bool IsDefault => Id == DefaultId;
    public static BrowserProfile Personal { get; } = new(DefaultId, "Personal");
}

internal sealed class BrowserProfiles(string shellRoot)
{
    private readonly string _index = Path.Combine(shellRoot, "browser-profiles.json");
    internal static bool IsValidId(string id) => id == BrowserProfile.DefaultId ||
        Guid.TryParseExact(id, "N", out var guid) && guid.ToString("N") == id;

    internal static string GetStoreRoot(string root, string id)
    {
        if (!IsValidId(id)) throw new ArgumentException("Invalid profile ID.", nameof(id));
        return id == BrowserProfile.DefaultId ? root : Path.Combine(root, "Profiles", id, "Shell");
    }

    internal static string GetWebRoot(string root, string id)
    {
        if (!IsValidId(id)) throw new ArgumentException("Invalid profile ID.", nameof(id));
        return id == BrowserProfile.DefaultId ? Path.Combine(root, "Profiles", "Default") :
            Path.Combine(root, "Profiles", id, "WebView");
    }

    internal List<BrowserProfile> Read()
    {
        if (!File.Exists(_index)) return [BrowserProfile.Personal];
        var profiles = JsonSerializer.Deserialize<List<BrowserProfile>>(File.ReadAllText(_index)) ?? [];
        var result = profiles.Where(p => p is not null && IsValidId(p.Id))
            .DistinctBy(p => p.Id).ToList();
        var personal = result.FirstOrDefault(p => p.IsDefault) ?? BrowserProfile.Personal;
        return [personal with { Archived = false }, .. result.Where(p => !p.IsDefault)];
    }

    internal BrowserProfile Create()
    {
        var all = Read();
        var name = "Profile";
        for (var i = 2; all.Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)); i++)
            name = $"Profile {i}";
        var profile = new BrowserProfile(Guid.NewGuid().ToString("N"), name);
        all.Add(profile);
        Write(all);
        return profile;
    }

    internal void Update(BrowserProfile profile)
    {
        var all = Read();
        var index = all.FindIndex(p => p.Id == profile.Id);
        if (index < 0) throw new InvalidOperationException("The profile no longer exists.");
        var name = profile.Name.Trim();
        if (name.Length is < 1 or > 40 || name.Any(char.IsControl) ||
            all.Any(p => p.Id != profile.Id && string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("Enter a unique profile name between 1 and 40 characters.");
        all[index] = profile with { Name = name, Archived = profile.Archived && !profile.IsDefault };
        Write(all);
    }

    private void Write(List<BrowserProfile> profiles)
    {
        var parent = Path.GetDirectoryName(_index)!;
        Directory.CreateDirectory(parent);
        var temp = Path.Combine(parent, $".profiles-{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(profiles));
            if (File.Exists(_index)) File.Replace(temp, _index, null);
            else File.Move(temp, _index);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
