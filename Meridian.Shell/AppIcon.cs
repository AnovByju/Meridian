using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;

namespace Meridian.Shell;

internal static class AppIcon
{
    internal const string AppUserModelId = "Meridian.Browser";

    internal static string IconPath =>
        Path.Combine(AppContext.BaseDirectory, "Assets", "Logo", "Meridian.ico");

    internal static string LogoPath =>
        Path.Combine(AppContext.BaseDirectory, "Assets", "Logo", "logo-1024.png");

    internal static void SetAppUserModelId()
    {
        if (SetCurrentProcessExplicitAppUserModelID(AppUserModelId) != 0)
            throw new InvalidOperationException("Could not set the Meridian app user model ID.");
    }

    internal static void Apply(Window window) =>
        window.AppWindow.SetIcon(IconPath);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);
}
