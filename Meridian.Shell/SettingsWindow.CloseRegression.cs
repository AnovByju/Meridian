using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Windows.UI.ViewManagement;

namespace Meridian.Shell;

public sealed partial class SettingsWindow
{
    [DllImport("user32.dll", EntryPoint = "PostMessageW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostSettingsWindowMessage(nint hwnd, uint message, nuint wParam, nint lParam);

    internal static async Task<(bool RedButton, bool NativeClose, bool Reopened, int CloseExceptions)> VerifySettingsCloseForTestAsync(MainWindow main)
    {
        var oldStyle = main.Store.GetSetting("window_buttons", "safari");
        var exceptions = 0;
        void OnUnhandled(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs args)
        {
            if (args.Exception?.HResult == SettingsWindowAlreadyClosed) exceptions++;
        }
        Application.Current.UnhandledException += OnUnhandled;
        SettingsWindow? first = null, second = null, third = null;
        bool firstClosed = false, nativeClosed = false;
        try
        {
            var safariAvailable = AppWindowTitleBar.IsCustomizationSupported() && !new AccessibilitySettings().HighContrast;
            main.Store.SetSetting("window_buttons", "safari");
            first = main.OpenSettingsWindow("Appearance");
            first.Closed += (_, _) => firstClosed = true;
            if (safariAvailable)
            {
                for (var step = 0; step < 30 && first._settingsCaption?.ActualWidth <= 0; step++)
                    await Task.Delay(25);
                if (first._settingsCaption?.Children.FirstOrDefault() is StackPanel lights &&
                    lights.Children.OfType<Button>().FirstOrDefault(x => x.Name == "SettingsCloseTrafficLight") is { } button &&
                    new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke) is IInvokeProvider close)
                    close.Invoke();
            }
            else first.Close();
            for (var step = 0; step < 30 && !firstClosed; step++) await Task.Delay(25);
            if (!firstClosed) return (false, false, false, exceptions);

            main.Store.SetSetting("window_buttons", "native");
            second = main.OpenSettingsWindow("Privacy");
            second.Closed += (_, _) => nativeClosed = true;
            var hasNativeCaption = second.AppWindow.Presenter is OverlappedPresenter { HasTitleBar: true };
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(second);
            if (hwnd != 0 && PostSettingsWindowMessage(hwnd, 0x0010 /* WM_CLOSE */, 0, 0))
                for (var step = 0; step < 35 && !nativeClosed; step++) await Task.Delay(25);
            if (!nativeClosed) return (firstClosed, false, false, exceptions);

            third = main.OpenSettingsWindow("General");
            await Task.Delay(100);
            return (firstClosed, hasNativeCaption && nativeClosed,
                !ReferenceEquals(first, second) && !ReferenceEquals(second, third) &&
                third.Title.StartsWith("General", StringComparison.Ordinal), exceptions);
        }
        finally
        {
            if (second is not null && !nativeClosed) second.Close();
            if (first is not null && !firstClosed) first.Close();
            third?.Close();
            Application.Current.UnhandledException -= OnUnhandled;
            main.Store.SetSetting("window_buttons", oldStyle);
        }
    }
}