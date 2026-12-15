using System.Collections.ObjectModel;
using Meridian.Core.Extensions;
using Meridian.Shell.Engine;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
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
        await ShowExtensionsManagerAsync();
        await UpdateExtensionsButtonVisibilityAsync();
    }

    internal async Task ShowExtensionsManagerAsync()
    {
        var listPanel = new StackPanel { Spacing = 8 };
        var statusText = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };

        async Task ReloadListAsync()
        {
            listPanel.Children.Clear();
            var items = await ExtensionService.ListAsync();
            if (items.Count == 0)
            {
                listPanel.Children.Add(new TextBlock { Text = "No extensions installed.", Opacity = 0.65, FontSize = 12 });
                return;
            }

            foreach (var ext in items)
            {
                var row = new Grid { ColumnSpacing = 8 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var nameBlock = new TextBlock
                {
                    Text = ext.Name,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                Grid.SetColumn(nameBlock, 0);

                var toggle = new ToggleSwitch
                {
                    IsOn = ext.IsEnabled,
                    OnContent = "On",
                    OffContent = "Off",
                    MinWidth = 0
                };
                toggle.Toggled += async (_, _) =>
                {
                    try
                    {
                        await ExtensionService.SetEnabledAsync(ext.Id, toggle.IsOn);
                    }
                    catch (Exception ex)
                    {
                        statusText.Text = ex.Message;
                        statusText.Visibility = Visibility.Visible;
                    }
                };
                Grid.SetColumn(toggle, 1);

                var removeBtn = new Button { Content = "Remove", FontSize = 11, Padding = new Thickness(8, 4, 8, 4) };
                removeBtn.Click += async (_, _) =>
                {
                    try
                    {
                        await ExtensionService.RemoveAsync(ext.Id);
                        await ReloadListAsync();
                        await UpdateExtensionsButtonVisibilityAsync();
                    }
                    catch (Exception ex)
                    {
                        statusText.Text = ex.Message;
                        statusText.Visibility = Visibility.Visible;
                    }
                };
                Grid.SetColumn(removeBtn, 2);

                row.Children.Add(nameBlock);
                row.Children.Add(toggle);
                row.Children.Add(removeBtn);
                listPanel.Children.Add(row);
            }
        }

        await ReloadListAsync();

        var addFolderBtn = new Button { Content = "Add Unpacked Folder..." };
        var addPackageBtn = new Button { Content = "Add .zip / .crx..." };
        var actionsRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        actionsRow.Children.Add(addFolderBtn);
        actionsRow.Children.Add(addPackageBtn);

        var noteText = new TextBlock
        {
            Text = "Chrome Web Store installs are not supported. Install from an unpacked folder or a .zip / .crx file.",
            FontSize = 12,
            Opacity = 0.75,
            TextWrapping = TextWrapping.Wrap
        };

        var root = new StackPanel { Spacing = 12, MinWidth = 420 };
        root.Children.Add(noteText);
        root.Children.Add(actionsRow);
        root.Children.Add(statusText);
        root.Children.Add(new ScrollViewer { MaxHeight = 280, Content = listPanel });

        var dlg = new ContentDialog
        {
            Title = "Extensions",
            Content = root,
            CloseButtonText = "Close",
            XamlRoot = Content.XamlRoot
        };

        addFolderBtn.Click += async (_, _) =>
        {
            var picker = new FolderPicker();
            picker.FileTypeFilter.Add("*");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            var folder = await picker.PickSingleFolderAsync();
            if (folder is null) return;

            dlg.Hide();
            await ConfirmAndInstallFolderAsync(folder.Path);
        };

        addPackageBtn.Click += async (_, _) =>
        {
            var picker = new FileOpenPicker();
            picker.FileTypeFilter.Add(".zip");
            picker.FileTypeFilter.Add(".crx");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            var file = await picker.PickSingleFileAsync();
            if (file is null) return;

            dlg.Hide();
            try
            {
                var unpackedDir = ExtensionUnpacker.UnpackPackage(file.Path);
                await ConfirmAndInstallFolderAsync(unpackedDir);
            }
            catch (Exception ex)
            {
                await ShowExtensionErrorAsync("Extension Package Error", ex.Message);
            }
        };

        await dlg.ShowAsync();
    }

    private async Task ConfirmAndInstallFolderAsync(string folderPath)
    {
        ExtensionManifest manifest;
        try
        {
            manifest = ExtensionManifestParser.ParseFile(Path.Combine(folderPath, "manifest.json"));
        }
        catch (Exception ex)
        {
            await ShowExtensionErrorAsync("Invalid Extension Manifest", ex.Message);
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
            XamlRoot = Content.XamlRoot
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
                await ShowExtensionErrorAsync("Install Failed", ex.Message);
            }
        }
    }

    private async Task ShowExtensionErrorAsync(string title, string message)
    {
        var errDlg = new ContentDialog
        {
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
            CloseButtonText = "OK",
            XamlRoot = Content.XamlRoot
        };
        await errDlg.ShowAsync();
    }
}
