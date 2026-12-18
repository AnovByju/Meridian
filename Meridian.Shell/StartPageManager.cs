using System.Text.Json;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;

namespace Meridian.Shell;

internal sealed record StartPageSectionState(string Id, string Title, bool Enabled);

internal sealed record CustomBackgroundInfo(string Id, string FullPath, string ThumbPath);

internal static class StartPageManager
{
    private static readonly (string Id, string Title, bool DefaultEnabled)[] DefaultSections =
    [
        ("favorites", "Favorites", true),
        ("frequently_visited", "Suggestions", true),
        ("privacy_report", "Privacy Report", true),
        ("reading_list", "Reading List", false),
        ("recently_closed", "Recently Closed Tabs", false)
    ];

    internal static string GetBackgroundsDir(string profileId)
    {
        var dir = MainWindow.ProfileBackgroundsRoot(profileId);
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static List<StartPageSectionState> GetSections(LocalDataStore store)
    {
        var raw = store.GetSetting("startpage_sections", "");
        var result = new List<StartPageSectionState>();
        if (!string.IsNullOrWhiteSpace(raw))
        {
            foreach (var part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = part.Split(':');
                if (kv.Length == 2)
                {
                    var def = DefaultSections.FirstOrDefault(s => s.Id == kv[0]);
                    if (def.Id is not null)
                        result.Add(new StartPageSectionState(def.Id, def.Title, kv[1] == "1"));
                }
            }
        }
        foreach (var def in DefaultSections)
        {
            if (result.All(r => r.Id != def.Id))
                result.Add(new StartPageSectionState(def.Id, def.Title, def.DefaultEnabled));
        }
        return result;
    }

    public static void SaveSections(LocalDataStore store, IReadOnlyList<StartPageSectionState> sections)
    {
        var raw = string.Join(",", sections.Select(s => $"{s.Id}:{(s.Enabled ? "1" : "0")}"));
        store.SetSetting("startpage_sections", raw);
    }

    public static void SetSectionEnabled(LocalDataStore store, string id, bool enabled)
    {
        var list = GetSections(store);
        var idx = list.FindIndex(s => s.Id == id);
        if (idx >= 0)
        {
            list[idx] = list[idx] with { Enabled = enabled };
            SaveSections(store, list);
        }
    }

    public static void ReorderSection(LocalDataStore store, string id, int newIndex)
    {
        var list = GetSections(store);
        var oldIdx = list.FindIndex(s => s.Id == id);
        if (oldIdx < 0) return;
        newIndex = Math.Clamp(newIndex, 0, list.Count - 1);
        var item = list[oldIdx];
        list.RemoveAt(oldIdx);
        list.Insert(newIndex, item);
        SaveSections(store, list);
    }

    public static List<CustomBackgroundInfo> GetCustomBackgrounds(LocalDataStore store)
    {
        var raw = store.GetSetting("startpage_custom_bgs", "");
        if (string.IsNullOrWhiteSpace(raw)) return [];
        try
        {
            var list = JsonSerializer.Deserialize<List<CustomBackgroundInfo>>(raw) ?? [];
            return list.Where(b => File.Exists(b.FullPath)).ToList();
        }
        catch
        {
            return [];
        }
    }

    private static void SaveCustomBackgrounds(LocalDataStore store, List<CustomBackgroundInfo> list)
    {
        store.SetSetting("startpage_custom_bgs", JsonSerializer.Serialize(list));
    }

    public static async Task<CustomBackgroundInfo?> AddCustomBackgroundAsync(LocalDataStore store, string sourcePath, string profileId = BrowserProfile.DefaultId)
    {
        try
        {
            if (!File.Exists(sourcePath)) return null;
            using var srcStream = File.OpenRead(sourcePath);
            using var ras = srcStream.AsRandomAccessStream();
            var decoder = await BitmapDecoder.CreateAsync(ras);
            if (decoder.PixelWidth == 0 || decoder.PixelHeight == 0) return null;

            var id = "custom-" + Guid.NewGuid().ToString("N")[..8];
            var fullPath = Path.Combine(GetBackgroundsDir(profileId), $"{id}.png");
            var thumbPath = Path.Combine(GetBackgroundsDir(profileId), $"{id}_thumb.png");

            await SaveScaledPngAsync(decoder, fullPath, 1920, 1080);
            await SaveScaledPngAsync(decoder, thumbPath, 160, 100);

            var info = new CustomBackgroundInfo(id, fullPath, thumbPath);
            var list = GetCustomBackgrounds(store);
            list.Add(info);
            SaveCustomBackgrounds(store, list);
            store.SetSetting("startpage_bg", id);
            store.SetSetting("startpage_bg_enabled", "1");
            return info;
        }
        catch (Exception ex)
        {
            Diagnostics.Log("WARN", $"AddCustomBackgroundAsync failed: {ex.GetType().Name}");
            return null;
        }
    }

    public static bool DeleteCustomBackground(LocalDataStore store, string id)
    {
        var list = GetCustomBackgrounds(store);
        var idx = list.FindIndex(b => b.Id == id);
        if (idx < 0) return false;
        var item = list[idx];
        list.RemoveAt(idx);
        SaveCustomBackgrounds(store, list);
        try { if (File.Exists(item.FullPath)) File.Delete(item.FullPath); } catch { }
        try { if (File.Exists(item.ThumbPath)) File.Delete(item.ThumbPath); } catch { }
        if (store.GetSetting("startpage_bg", "none") == id)
            store.SetSetting("startpage_bg", "tahoe-dunes");
        return true;
    }

    private static async Task SaveScaledPngAsync(BitmapDecoder decoder, string destPath, uint maxW, uint maxH)
    {
        double scale = Math.Min(1.0, Math.Min((double)maxW / decoder.PixelWidth, (double)maxH / decoder.PixelHeight));
        uint outW = Math.Max(1, (uint)Math.Round(decoder.PixelWidth * scale));
        uint outH = Math.Max(1, (uint)Math.Round(decoder.PixelHeight * scale));

        var transform = new BitmapTransform
        {
            ScaledWidth = outW,
            ScaledHeight = outH,
            InterpolationMode = BitmapInterpolationMode.Fant
        };
        var pixels = await decoder.GetPixelDataAsync(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Premultiplied,
            transform,
            ExifOrientationMode.RespectExifOrientation,
            ColorManagementMode.DoNotColorManage);

        using var outStream = new FileStream(destPath, FileMode.Create, FileAccess.Write);
        using var outRas = outStream.AsRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, outRas);
        encoder.SetPixelData(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Premultiplied,
            outW, outH, 96, 96,
            pixels.DetachPixelData());
        await encoder.FlushAsync();
    }
}
