using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.AppLifecycle;

namespace Meridian.Shell;

public partial class App : Application
{
    private Window? _window;

    public App()
    {
        InitializeComponent();
        AppIcon.SetAppUserModelId();
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Diagnostics.LogException("AppDomain.UnhandledException", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) =>
            Diagnostics.LogException("TaskScheduler.UnobservedTaskException", e.Exception);
        UnhandledException += (_, e) =>
        {
            Diagnostics.LogException("Application.UnhandledException", e.Exception);
            if (Environment.GetCommandLineArgs().Contains("--startup-smoke", StringComparer.OrdinalIgnoreCase))
            {
                e.Handled = true;
                Environment.Exit(1);
                return;
            }
            e.Handled = true;
            if (_window is MainWindow mw)
            {
                mw.DispatcherQueue.TryEnqueue(async () =>
                {
                    try
                    {
                        var dlg = new ContentDialog
                        {
                            Title = "Meridian encountered an error",
                            Content = e.Exception?.Message ?? "An unexpected error occurred.",
                            PrimaryButtonText = "Restart",
                            SecondaryButtonText = "Restart in Safe Mode",
                            CloseButtonText = "Continue",
                            XamlRoot = mw.Content.XamlRoot
                        };
                        var res = await dlg.ShowAsync();
                        if (res == ContentDialogResult.Primary || res == ContentDialogResult.Secondary)
                        {
                            var exe = Environment.ProcessPath;
                            if (!string.IsNullOrEmpty(exe))
                                Process.Start(new ProcessStartInfo(exe, res == ContentDialogResult.Secondary ? "--safe-mode" : "") { UseShellExecute = true });
                            Environment.Exit(1);
                        }
                    }
                    catch { }
                });
            }
        };
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        var cmd = Environment.GetCommandLineArgs();
        var isTest = cmd.Contains("--selftest", StringComparer.OrdinalIgnoreCase) ||
                     cmd.Contains("--screenshots", StringComparer.OrdinalIgnoreCase) ||
                     cmd.Contains("--perf", StringComparer.OrdinalIgnoreCase) ||
                     cmd.Contains("--spotlight-smoke", StringComparer.OrdinalIgnoreCase) ||
                     cmd.Contains("--startup-smoke", StringComparer.OrdinalIgnoreCase) ||
                     cmd.Contains("--profiles-smoke", StringComparer.OrdinalIgnoreCase) ||
                     cmd.Contains("--adguard-smoke", StringComparer.OrdinalIgnoreCase) ||
                     cmd.Contains("--reader-smoke", StringComparer.OrdinalIgnoreCase);

        if (!isTest)
        {
            var instance = AppInstance.FindOrRegisterForKey("Meridian.Browser.Main");
            if (!instance.IsCurrent)
            {
                await instance.RedirectActivationToAsync(AppInstance.GetCurrent().GetActivatedEventArgs());
                Environment.Exit(0);
                return;
            }
            instance.Activated += OnAppInstanceActivated;
        }

        _window = new MainWindow();
        _window.Activate();

        if (_window is MainWindow mainWindow)
        {
            if (cmd.Contains("--selftest", StringComparer.OrdinalIgnoreCase))
                _ = RunAndExitAsync(() => SelfTestRunner.RunAsync(mainWindow));
            else if (cmd.Contains("--screenshots", StringComparer.OrdinalIgnoreCase))
                _ = RunAndExitAsync(() => ScreenshotRunner.RunAsync(mainWindow));
            else if (cmd.Contains("--perf", StringComparer.OrdinalIgnoreCase))
                _ = RunAndExitAsync(() => PerfRunner.RunAsync(mainWindow));
            else if (cmd.Contains("--profiles-smoke", StringComparer.OrdinalIgnoreCase))
                _ = RunAndExitAsync(() => ProfilesSmokeRunner.RunAsync(mainWindow));
            else if (cmd.Contains("--adguard-smoke", StringComparer.OrdinalIgnoreCase))
                _ = RunAndExitAsync(() => AdGuardSmokeRunner.RunAsync(mainWindow));
            else if (cmd.Contains("--reader-smoke", StringComparer.OrdinalIgnoreCase))
                _ = RunAndExitAsync(() => ReaderViewSmokeRunner.RunAsync(mainWindow));
            else if (cmd.Contains("--spotlight-smoke", StringComparer.OrdinalIgnoreCase) && cmd.Contains("--data-dir", StringComparer.OrdinalIgnoreCase))
                _ = RunAndExitAsync(mainWindow.RunSpotlightSmokeAsync);
            else if (cmd.Contains("--startup-smoke", StringComparer.OrdinalIgnoreCase) &&
                     cmd.Contains("--overview-preview", StringComparer.OrdinalIgnoreCase))
                _ = mainWindow.OpenCheckedOverviewPreviewAsync();
            else if (cmd.Contains("--startup-smoke", StringComparer.OrdinalIgnoreCase) &&
                     cmd.Contains("--sidebar-preview", StringComparer.OrdinalIgnoreCase))
                _ = mainWindow.OpenCheckedSidebarPreviewAsync();
            else if (cmd.Contains("--startup-smoke", StringComparer.OrdinalIgnoreCase) &&
                     cmd.Contains("--settings-preview", StringComparer.OrdinalIgnoreCase))
                _ = mainWindow.OpenSettingsWindow().CheckSettingsPreviewAsync();
            else if (cmd.Contains("--startup-smoke", StringComparer.OrdinalIgnoreCase) &&
                     cmd.Contains("--toolbar-start-preview", StringComparer.OrdinalIgnoreCase))
                _ = mainWindow.CheckToolbarAndStartPagePreviewAsync();
            else if (cmd.Contains("--startup-smoke", StringComparer.OrdinalIgnoreCase) &&
                     cmd.Contains("--chrome-fixes-preview", StringComparer.OrdinalIgnoreCase))
                _ = mainWindow.CheckChromeFixesPreviewAsync();
            else if (cmd.Contains("--startup-smoke", StringComparer.OrdinalIgnoreCase) &&
                     cmd.Contains("--popup-first-paint-preview", StringComparer.OrdinalIgnoreCase))
                _ = mainWindow.CheckPopupFirstPaintPreviewAsync();
            else if (cmd.Contains("--startup-smoke", StringComparer.OrdinalIgnoreCase) &&
                     cmd.Contains("--context-menu-preview", StringComparer.OrdinalIgnoreCase))
                _ = mainWindow.CheckContextMenuPreviewAsync();
            else if (cmd.Contains("--startup-smoke", StringComparer.OrdinalIgnoreCase) &&
                     cmd.Contains("--context-image-preview", StringComparer.OrdinalIgnoreCase))
                _ = mainWindow.CheckContextImageOnlyAsync();
            else if (cmd.Contains("--startup-smoke", StringComparer.OrdinalIgnoreCase) &&
                     cmd.Contains("--chrome-hover-ripple-preview", StringComparer.OrdinalIgnoreCase))
                _ = mainWindow.CheckChromeHoverRippleAsync();
            else if (cmd.Contains("--startup-smoke", StringComparer.OrdinalIgnoreCase) &&
                     cmd.Contains("--startpage-eggs-preview", StringComparer.OrdinalIgnoreCase))
                _ = mainWindow.CheckStartPageEggsPreviewAsync();
            else if (cmd.Contains("--startup-smoke", StringComparer.OrdinalIgnoreCase) &&
                     cmd.Contains("--overview-wallpaper-preview", StringComparer.OrdinalIgnoreCase))
                _ = mainWindow.CheckOverviewWallpaperPreviewAsync();
            else if (cmd.Contains("--startup-smoke", StringComparer.OrdinalIgnoreCase) &&
                     cmd.Contains("--bright-toolbar-preview", StringComparer.OrdinalIgnoreCase))
                _ = mainWindow.CheckBrightToolbarPreviewAsync();
            else if (cmd.Contains("--startup-smoke", StringComparer.OrdinalIgnoreCase) &&
                     cmd.Contains("--safari-tab-hover-preview", StringComparer.OrdinalIgnoreCase))
                _ = mainWindow.CheckSafariTabHoverPreviewAsync();
            else if (cmd.Contains("--startup-smoke", StringComparer.OrdinalIgnoreCase) &&
                     cmd.Contains("--sidebar-edge-tuck-preview", StringComparer.OrdinalIgnoreCase))
                _ = mainWindow.CheckSidebarEdgeTuckPreviewAsync();
            else if (cmd.Contains("--startup-smoke", StringComparer.OrdinalIgnoreCase) &&
                     cmd.Contains("--chrome-button-zoom-preview", StringComparer.OrdinalIgnoreCase))
                _ = mainWindow.CheckChromeButtonZoomAsync();
            else if (cmd.Contains("--startup-smoke", StringComparer.OrdinalIgnoreCase) &&
                     cmd.Contains("--chrome-polish-preview", StringComparer.OrdinalIgnoreCase))
                _ = mainWindow.CheckChromePolishPreviewAsync();
            else if (TryParseLaunchUrl(cmd, out var launchUri))
                _ = mainWindow.OpenTabAsync(launchUri, activate: true);
        }
    }

    private void OnAppInstanceActivated(object? sender, AppActivationArguments e)
    {
        if (_window is not MainWindow previousWindow) return;
        previousWindow.DispatcherQueue.TryEnqueue(() =>
        {
            var mainWindow = MainWindow.FindProfileWindow(BrowserProfile.DefaultId) ?? MainWindow.OpenProfile(MainWindow.ReadDefaultProfile());
            _window = mainWindow;
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(mainWindow);
            ShowWindow(hwnd, 9);
            SetForegroundWindow(hwnd);
            mainWindow.Activate();
            if (e.Data is Windows.ApplicationModel.Activation.ILaunchActivatedEventArgs launch &&
                TryParseLaunchUrl(launch.Arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries), out var uri))
            {
                _ = mainWindow.OpenTabAsync(uri, activate: true);
            }
        });
    }

    internal static bool TryParseLaunchUrl(string[] args, out Uri? uri)
    {
        uri = null;
        foreach (var a in args)
        {
            var value = a.Trim('"');
            if (value.StartsWith("--", StringComparison.Ordinal)) continue;
            if (Uri.TryCreate(value, UriKind.Absolute, out var u) && (u.Scheme == "http" || u.Scheme == "https"))
            {
                uri = u;
                return true;
            }
        }
        return false;
    }

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    private static async Task RunAndExitAsync(Func<Task<int>> runner)
    {
        var code = await runner();
        Environment.Exit(code);
    }
}
