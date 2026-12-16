using System.Collections.ObjectModel;
using Meridian.Core.Extensions;
using Meridian.Shell.Engine;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Media;
using Windows.Storage.Pickers;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private IExtensionService? _extensionService;
    private bool _popupWebViewInitialized;

    internal IExtensionService ExtensionService =>
        _extensionService ??= new WebView2ExtensionService(
            () => (ActiveTab?.Engine as WebView2TabEngine)?.Profile, _profileId == BrowserProfile.DefaultId ? AppDataRoot : Store.RootDir);

    internal async Task UpdateExtensionsButtonVisibilityAsync()
    {
        try
        {
            var items = await ExtensionService.ListAsync();
            ExtensionsButton.Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            ExtensionsButton.Visibility = Visibility.Collapsed;
            StartupWarningBar.Message = $"Unable to load extensions: {ex.Message}";
            StartupWarningBar.IsOpen = true;
        }
    }

    private sealed record ExtensionMenuItem(string Id, string Name, bool IsEnabled, string? DefaultPopup)
    {
        public bool HasPopup => IsEnabled && !string.IsNullOrWhiteSpace(DefaultPopup);
    }

    private void OnExtensionsButtonClick(object sender, RoutedEventArgs e)
    {
        // Flyout opens automatically via Button.Flyout.
    }

    private async void OnExtensionsFlyoutOpening(object? sender, object e)
    {
        ExtensionPopupHost.Visibility = Visibility.Collapsed;
        ExtensionPopupStatusText.Visibility = Visibility.Collapsed;
        await RefreshExtensionsMenuAsync();
    }

    private async Task RefreshExtensionsMenuAsync()
    {
        try
        {
            var items = await ExtensionService.ListAsync();
            var menuItems = items.Select(x => new ExtensionMenuItem(x.Id, x.Name, x.IsEnabled, x.DefaultPopup)).ToList();
            ExtensionsMenuList.ItemsSource = menuItems;
            ExtensionsMenuEmptyText.Visibility = menuItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            ExtensionsButton.Visibility = menuItems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            ExtensionsMenuEmptyText.Text = $"Unable to load extensions: {ex.Message}";
            ExtensionsMenuEmptyText.Visibility = Visibility.Visible;
        }
    }

    private async void OnOpenExtensionPopupClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: ExtensionMenuItem item } || string.IsNullOrWhiteSpace(item.DefaultPopup))
            return;

        ExtensionPopupStatusText.Visibility = Visibility.Visible;
        ExtensionPopupStatusText.Text = $"Loading popup for {item.Name}...";
        ExtensionPopupHost.Visibility = Visibility.Visible;

        try
        {
            if (!_popupWebViewInitialized)
            {
                var env = await WebView2EngineFactory.GetSharedEnvironmentAsync(
                    _dataRoot,
                    CancellationToken.None);
                await ExtensionPopupWebView.EnsureCoreWebView2Async(env);
                _popupWebViewInitialized = true;
            }

            var popupUri = $"chrome-extension://{item.Id}/{item.DefaultPopup}";
            ExtensionPopupWebView.CoreWebView2.Navigate(popupUri);
            ExtensionPopupStatusText.Text = $"Hosted: {popupUri}";
        }
        catch (Exception ex)
        {
            ExtensionPopupHost.Visibility = Visibility.Collapsed;
            ExtensionPopupStatusText.Text = $"Popup hosting failed (WebView2 has no built-in popup UI): {ex.Message}";
        }
    }

    private async void OnStoreBannerInstallClick(object sender, RoutedEventArgs e)
    {
        if (ActiveTab?.Engine.State.Uri is { } uri)
            await InstallFromStoreAsync(uri.AbsoluteUri);
    }

    internal async Task<bool> InstallFromStoreAsync(string inputOrId, bool silent = false)
    {
        if (!ChromeStoreClient.TryParseExtensionId(inputOrId, out var id))
        {
            if (!silent) await ShowExtensionErrorAsync("Invalid Chrome Web Store URL or 32-character extension ID.");
            return false;
        }
        var baseUrl = Store.GetSetting("store_base_url", ChromeStoreClient.DefaultStoreBaseUrl);
        var url = ChromeStoreClient.BuildUpdateUrl(baseUrl, id, "130.0.0.0");
        byte[] crxBytes;
        try
        {
            using var http = new HttpClient();
            using var resp = await http.GetAsync(url);
            if (!resp.IsSuccessStatusCode)
            {
                if (!silent) await ShowExtensionErrorAsync($"Store returned {(int)resp.StatusCode} ({resp.ReasonPhrase}). The extension may be unserved or unavailable.");
                return false;
            }
            crxBytes = await resp.Content.ReadAsByteArrayAsync();
        }
        catch (Exception ex)
        {
            if (!silent) await ShowExtensionErrorAsync($"Failed to download extension: {ex.Message}");
            return false;
        }

        if (!ChromeStoreClient.VerifyCrx3AndDeriveId(crxBytes, out var derivedId, out var verifyErr))
        {
            if (!silent) await ShowExtensionErrorAsync(verifyErr ?? "CRX3 verification failed.");
            return false;
        }
        if (!string.Equals(derivedId, id, StringComparison.OrdinalIgnoreCase))
        {
            if (!silent) await ShowExtensionErrorAsync($"CRX3 key mismatch: expected {id}, got {derivedId}.");
            return false;
        }

        var tmpCrx = Path.Combine(Path.GetTempPath(), $"meridian_{id}.crx");
        await File.WriteAllBytesAsync(tmpCrx, crxBytes);
        try
        {
            var destDir = ExtensionUnpacker.UnpackPackage(tmpCrx);
            var manifest = ExtensionManifestParser.ParseFile(Path.Combine(destDir, "manifest.json"));
            if (manifest.ManifestVersion < 3)
            {
                if (!silent) await ShowExtensionErrorAsync($"Extension '{manifest.Name}' is Manifest V{manifest.ManifestVersion}; only MV3 extensions are supported from the store.");
                return false;
            }
            if (!silent)
            {
                var warn = manifest.HasBroadHostAccess ? "\n\nWarning: this extension requests broad host access." : "";
                var dlg = new ContentDialog
                {
                    Title = $"Install {manifest.Name}?",
                    Content = $"Version {manifest.Version}{warn}",
                    PrimaryButtonText = "Install",
                    CloseButtonText = "Cancel",
                    XamlRoot = RootGrid.XamlRoot
                };
                if (await dlg.ShowAsync() != ContentDialogResult.Primary) return false;
            }
            await ExtensionService.InstallFromFolderAsync(destDir);
            Store.SetSetting($"ext_source_{id}", url);
            await UpdateExtensionsButtonVisibilityAsync();
            return true;
        }
        catch (Exception ex)
        {
            if (!silent) await ShowExtensionErrorAsync($"Install failed: {ex.Message}");
            return false;
        }
        finally
        {
            try { File.Delete(tmpCrx); } catch { }
        }
    }

    private async Task ShowExtensionErrorAsync(string message)
    {
        var dlg = new ContentDialog
        {
            Title = "Extension Install",
            Content = message,
            CloseButtonText = "OK",
            XamlRoot = RootGrid.XamlRoot
        };
        await dlg.ShowAsync();
    }

    private async void OnManageExtensionsClick(object sender, RoutedEventArgs e)
    {
        ExtensionsFlyout.Hide();
        await Task.Yield();
        await ShowExtensionsManagerAsync();
    }

    internal async Task ShowExtensionsManagerAsync(FrameworkElement? target = null, nint ownerHwnd = 0)
    {
        var anchor = target ?? (ExtensionsButton.IsLoaded && ExtensionsButton.ActualHeight > 0
            ? ExtensionsButton : SidebarButton);
        if (anchor.XamlRoot is not { } xamlRoot) return;
        var rootWidth = xamlRoot.Size.Width;
        var title = new TextBlock { Text = "Manage Extensions", FontSize = 15,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetHeadingLevel(title, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level1);
        var list = new StackPanel { Spacing = 3 };
        var status = new TextBlock { FontSize = 12, Opacity = .8, TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetLiveSetting(status, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        var body = new ScrollViewer { MaxHeight = 270, Content = list,
            HorizontalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var folderButton = new Button { Content = "Add Folder…", FontSize = 11 };
        var packageButton = new Button { Content = "Add .zip / .crx…", FontSize = 11 };
        var footer = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        footer.Children.Add(folderButton);
        footer.Children.Add(packageButton);
        var layout = new StackPanel { Spacing = 7 };
        layout.Children.Add(title);
        layout.Children.Add(body);
        layout.Children.Add(status);
        layout.Children.Add(footer);

        var rim = _isHighContrast ? DownloadPopupBrush("SystemControlForegroundBaseHighBrush")
            : GlassSurface.CreatePanelRim(anchor.ActualTheme == ElementTheme.Dark);
        var dark = anchor.ActualTheme == ElementTheme.Dark;
        var tint = GlassSurface.PanelTone(dark);
        var paint = _isHighContrast ? DownloadPopupBrush("ApplicationPageBackgroundThemeBrush")
            : OpticalGlassAllowed() ? GlassSurface.CreatePanelFill(dark, tint, tint) : new SolidColorBrush(tint);
        var surface = new Border { Width = Math.Clamp(rootWidth - 20, 220, 374), Padding = new Thickness(11),
            CornerRadius = new CornerRadius(15), BorderThickness = new Thickness(1), BorderBrush = rim,
            Background = paint, Child = layout, RequestedTheme = anchor.ActualTheme };
        var flyout = new Flyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight,
            Content = surface, FlyoutPresenterStyle = DownloadsFlyout.FlyoutPresenterStyle };
        var closed = false;
        flyout.Closed += (_, _) => closed = true;

        void ShowStatus(string? text)
        {
            if (closed) return;
            status.Text = text ?? "";
            status.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
        }
        async Task ReloadListAsync()
        {
            try
            {
                var items = await ExtensionService.ListAsync();
                if (closed) return;
                list.Children.Clear();
                ShowStatus(items.Count == 0 ? "No extensions installed." : null);
                foreach (var extension in items)
                {
                    var row = new Grid { ColumnSpacing = 7, MinHeight = 40 };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    var label = new TextBlock { Text = extension.Name, FontSize = 12,
                        VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
                    ToolTipService.SetToolTip(label, extension.Name);
                    var toggle = new ToggleSwitch { IsOn = extension.IsEnabled, OnContent = "", OffContent = "",
                        MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
                    AutomationProperties.SetName(toggle, $"Enable {extension.Name}");
                    var changing = false;
                    toggle.Toggled += async (_, _) =>
                    {
                        if (changing || closed) return;
                        changing = true;
                        toggle.IsEnabled = false;
                        var requested = toggle.IsOn;
                        try
                        {
                            await ExtensionService.SetEnabledAsync(extension.Id, requested);
                            ShowStatus(null);
                        }
                        catch (Exception ex)
                        {
                            toggle.IsOn = !requested;
                            ShowStatus(ex.Message);
                        }
                        finally { toggle.IsEnabled = true; changing = false; }
                    };

                    var remove = new Button { Padding = new Thickness(7, 3, 7, 3), VerticalAlignment = VerticalAlignment.Center,
                        Content = new FontIcon { Glyph = "\uE74D", FontSize = 13 } };
                    AutomationProperties.SetName(remove, $"Remove {extension.Name}");
                    ToolTipService.SetToolTip(remove, $"Remove {extension.Name}");
                    remove.Click += async (_, _) =>
                    {
                        if (closed) return;
                        remove.IsEnabled = false;
                        flyout.Hide();
                        var confirm = new ContentDialog
                        {
                            Title = $"Remove {extension.Name}?", Content = "This removes the extension from this browser profile.",
                            PrimaryButtonText = "Remove", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close,
                            XamlRoot = xamlRoot
                        };
                        await Task.Yield();
                        try
                        {
                            if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
                            await ExtensionService.RemoveAsync(extension.Id);
                            await UpdateExtensionsButtonVisibilityAsync();
                        }
                        catch (Exception ex)
                        {
                            var error = new ContentDialog { Title = "Could not remove extension", Content = ex.Message,
                                CloseButtonText = "OK", XamlRoot = xamlRoot };
                            await error.ShowAsync();
                        }
                    };
                    Grid.SetColumn(toggle, 1);
                    Grid.SetColumn(remove, 2);
                    row.Children.Add(label);
                    row.Children.Add(toggle);
                    row.Children.Add(remove);
                    list.Children.Add(row);
                }
            }
            catch (Exception ex) { ShowStatus(ex.Message); }
        }

        nint PickerOwner() => ownerHwnd != 0 ? ownerHwnd : WinRT.Interop.WindowNative.GetWindowHandle(this);
        folderButton.Click += async (_, _) =>
        {
            var picker = new FolderPicker();
            picker.FileTypeFilter.Add("*");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, PickerOwner());
            flyout.Hide();
            var folder = await picker.PickSingleFolderAsync();
            if (folder is not null) await ConfirmAndInstallFolderAsync(folder.Path, xamlRoot);
        };
        packageButton.Click += async (_, _) =>
        {
            var picker = new FileOpenPicker();
            picker.FileTypeFilter.Add(".zip");
            picker.FileTypeFilter.Add(".crx");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, PickerOwner());
            flyout.Hide();
            var file = await picker.PickSingleFileAsync();
            if (file is null) return;
            try
            {
                var unpackedDir = ExtensionUnpacker.UnpackPackage(file.Path);
                await ConfirmAndInstallFolderAsync(unpackedDir, xamlRoot);
            }
            catch (Exception ex)
            {
                await ShowExtensionErrorAsync("Extension Package Error", ex.Message, xamlRoot);
            }
        };
        ShowStatus("Loading extensions…");
        flyout.ShowAt(anchor);
        await ReloadListAsync();
    }

    private async Task ConfirmAndInstallFolderAsync(string folderPath, XamlRoot ownerRoot)
    {
        ExtensionManifest manifest;
        try
        {
            manifest = ExtensionManifestParser.ParseFile(Path.Combine(folderPath, "manifest.json"));
        }
        catch (Exception ex)
        {
            await ShowExtensionErrorAsync("Invalid Extension Manifest", ex.Message, ownerRoot);
            return;
        }

        var panel = new StackPanel { Spacing = 8, MinWidth = 360 };
        panel.Children.Add(new TextBlock { Text = $"{manifest.Name} (v{manifest.Version})", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        if (!string.IsNullOrWhiteSpace(manifest.Description))
            panel.Children.Add(new TextBlock { Text = manifest.Description, TextWrapping = TextWrapping.Wrap, Opacity = 0.85, FontSize = 12 });

        if (manifest.HasBroadHostAccess)
        {
            panel.Children.Add(new InfoBar
            {
                IsOpen = true,
                IsClosable = false,
                Severity = InfoBarSeverity.Warning,
                Title = "Broad Host Access",
                Message = "This extension requests access to read and change data on all or many websites."
            });
        }

        var allPerms = manifest.Permissions.Concat(manifest.HostPermissions).ToList();
        panel.Children.Add(new TextBlock
        {
            Text = allPerms.Count == 0
                ? "Requested permissions: None"
                : "Requested permissions:\n• " + string.Join("\n• ", allPerms),
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12
        });

        var confirmDlg = new ContentDialog
        {
            Title = "Install Extension?",
            Content = panel,
            PrimaryButtonText = "Install",
            CloseButtonText = "Cancel",
            XamlRoot = ownerRoot
        };

        if (await confirmDlg.ShowAsync() == ContentDialogResult.Primary)
        {
            try
            {
                await ExtensionService.InstallFromFolderAsync(folderPath);
                await UpdateExtensionsButtonVisibilityAsync();
            }
            catch (Exception ex)
            {
                await ShowExtensionErrorAsync("Install Failed", ex.Message, ownerRoot);
            }
        }
    }

    private async Task ShowExtensionErrorAsync(string title, string message, XamlRoot ownerRoot)
    {
        var errDlg = new ContentDialog
        {
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
            CloseButtonText = "OK",
            XamlRoot = ownerRoot
        };
        await errDlg.ShowAsync();
    }
}
