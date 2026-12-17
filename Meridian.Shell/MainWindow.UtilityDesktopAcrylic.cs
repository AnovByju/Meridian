using Windows.UI;

namespace Meridian.Shell;

internal static class UtilityDesktopAcrylicBackdrop
{
    internal static Color DownloadsGlassTone(bool dark, Color? pageTint)
    {
        var neutral = dark ? Color.FromArgb(255, 32, 34, 38) : UtilityPopupNeutral(false);
        if (pageTint is not { } tint) return neutral;
        // Keep the wallpaper hue, but limit how much it can move the text's background.
        byte Blend(byte basis, byte channel) =>
            (byte)Math.Round(basis + (channel - basis) * (dark ? .42 : .26));
        return Color.FromArgb(255, Blend(neutral.R, tint.R), Blend(neutral.G, tint.G), Blend(neutral.B, tint.B));
    }

    internal static Color UtilityPopupNeutral(bool dark) => dark
        ? Color.FromArgb(255, 51, 52, 55) : Color.FromArgb(255, 244, 244, 245);
}
