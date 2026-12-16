using Meridian.Core.Data;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace Meridian.Shell;

internal sealed record VaultActionResult(bool Succeeded, string? Message);

public sealed partial class MainWindow
{
    private bool _confirmingVaultRemoval;

    private static string VaultFolderPath(VaultProject project)
    {
        if (!VaultDownloadCatalog.IsValidProjectSegment(project.FolderName))
            throw new IOException("Vault project has an invalid folder.");
        return Path.Combine(VaultRoot, project.FolderName);
    }

    private async Task<VaultActionResult> DeleteVaultFileAsync(VaultDownloadEntry item)
    {
        if (_confirmingVaultRemoval) return new(false, null);
        _confirmingVaultRemoval = true;
        try
        {
            var path = await Task.Run(() => VaultRecycle.GetSafePath(VaultRoot, item.FullPath, directory: false));
            if (!await ConfirmVaultRecycleAsync("Delete file?", Path.GetFileName(path),
                "This moves the file to the Windows Recycle Bin. Apps that reference it, including Premiere, may report it missing."))
                return new(false, null);
            using var lease = VaultFolderLease.TryStartRecycle(Path.GetDirectoryName(path)!);
            if (lease is null) return new(false, "Wait for downloads to finish before deleting files in this folder.");
            var recycled = await Task.Run(() => VaultRecycle.MoveToRecycleBin(VaultRoot, path, directory: false));
            if (!recycled) return new(false, "Windows did not move the file to the Recycle Bin.");
            RemoveRecentVaultDownloads(download => string.Equals(download.FilePath, path, StringComparison.OrdinalIgnoreCase));

            try
            {
                await Task.Run(() => VaultCatalog.RemoveFileRecord(path));
                return new(true, "Moved to the Recycle Bin.");
            }
            catch (Exception ex)
            {
                Diagnostics.Log("Vault", $"File recycled; record cleanup failed ({ex.GetType().Name})");
                return new(true, "Moved to the Recycle Bin, but the Vault record could not be removed.");
            }
        }
        catch (Exception ex)
        {
            Diagnostics.Log("Vault", $"File recycle refused ({ex.GetType().Name})");
            return new(false, "Could not move this file to the Recycle Bin.");
        }
        finally { _confirmingVaultRemoval = false; }
    }

    private async Task<VaultActionResult> DeleteVaultProjectAsync(string projectId)
    {
        if (_confirmingVaultRemoval) return new(false, null);
        _confirmingVaultRemoval = true;
        try
        {
            var project = VaultCatalog.ReadProjects().SingleOrDefault(p => p.Id == projectId);
            if (project is null) return new(false, "Only named project folders can be deleted.");
            var path = await Task.Run(() => VaultRecycle.GetSafePath(VaultRoot, VaultFolderPath(project), directory: true));
            if (!await ConfirmVaultRecycleAsync("Delete project folder?", path,
                "This moves the folder and everything inside it to the Windows Recycle Bin, including files added in Explorer. Apps that reference those files may report them missing."))
                return new(false, null);
            using var lease = VaultFolderLease.TryStartRecycle(path);
            if (lease is null) return new(false, "Wait for downloads to finish before deleting this project.");
            var recycled = await Task.Run(() => VaultRecycle.MoveToRecycleBin(VaultRoot, path, directory: true));
            if (!recycled) return new(false, "Windows did not move the folder to the Recycle Bin.");
            var prefix = Path.TrimEndingDirectorySeparator(path) + Path.DirectorySeparatorChar;
            RemoveRecentVaultDownloads(download => download.FilePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

            try
            {
                await Task.Run(() => VaultCatalog.RemoveProjectAndRecords(project.Id, VaultRoot));
                RefreshVaultProjectLabel();
                return new(true, "Project folder moved to the Recycle Bin.");
            }
            catch (Exception ex)
            {
                Diagnostics.Log("Vault", $"Folder recycled; catalog cleanup failed ({ex.GetType().Name})");
                return new(true, "Folder recycled, but the Findings project record could not be removed.");
            }
        }
        catch (Exception ex)
        {
            Diagnostics.Log("Vault", $"Project recycle refused ({ex.GetType().Name})");
            return new(false, "Could not move that project folder to the Recycle Bin.");
        }
        finally { _confirmingVaultRemoval = false; }
    }

    private async Task<bool> ConfirmVaultRecycleAsync(string title, string name, string description)
    {
        if (RootGrid.XamlRoot is not { } root) return false;
        var content = new StackPanel { Spacing = 8 };
        content.Children.Add(new TextBlock { Text = name, TextWrapping = TextWrapping.Wrap, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        content.Children.Add(new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap });
        var dialog = new ContentDialog
        {
            Title = title, Content = content, XamlRoot = root, RequestedTheme = RootGrid.ActualTheme,
            PrimaryButtonText = "Move to Recycle Bin", CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private void RemoveRecentVaultDownloads(Func<DownloadItem, bool> predicate)
    {
        foreach (var download in Store.Downloads.Where(predicate).ToArray()) Store.Downloads.Remove(download);
        UpdateDownloadsIndicator();
    }

    private async Task<VaultActionResult> SaveVaultImageAsync(DataPackageView? data, string? projectName, bool paste)
    {
        if (_vaultDragExposesPage) return new(false, "Cancel the current drag first.");
        try
        {
            var project = projectName switch
            {
                null => VaultCatalog.GetActiveProject(),
                "Unsorted" => null,
                _ => VaultCatalog.ReadProjects().SingleOrDefault(p => p.Name == projectName)
            };
            if (project is null && projectName is not (null or "Unsorted"))
                return new(false, "That project is no longer available.");
            var folder = project is null ? Path.Combine(VaultRoot, "Unsorted") : VaultFolderPath(project);
            using var lease = VaultFolderLease.StartWrite(folder);
            VaultRelocation.EnsureCurrentRoute(VaultCatalog, project);
            var image = paste ? await VaultImageCapture.ReadClipboardBitmapAsync(CancellationToken.None) : null;
            Uri? sourcePage = null;
            if (image is null && (data ?? (paste ? Clipboard.GetContent() : null)) is { } view)
            {
                image = await VaultImageCapture.ReadAsync(view, CancellationToken.None);
                if (image is null && await ReadRenderedVaultImageAsync(view) is { } rendered)
                {
                    image = rendered.Image;
                    sourcePage = rendered.Page;
                }
            }
            if (image is null) return new(false, "No image data found. Try Copy image, then Paste image.");

            var catalog = VaultCatalog;
            var name = SafeVaultFileName(image.SuggestedName);
            var organization = project?.Name ?? "Unsorted";
            var path = await Task.Run(async () =>
            {
                Directory.CreateDirectory(folder);
                var incoming = Path.Combine(VaultRoot, ".incoming");
                Directory.CreateDirectory(incoming);
                var temporary = Path.Combine(incoming, Guid.NewGuid().ToString("N") + Path.GetExtension(name));
                await File.WriteAllBytesAsync(temporary, image.Bytes);
                return MoveCompletedVaultFile(temporary, folder, name);
            });
            try
            {
                await Task.Run(() => catalog.Record(path, sourcePage, DateTimeOffset.UtcNow, organization));
                ReportVaultDownload(Path.GetFileName(path), path, "Saved to Vault");
                return new(true, $"Image saved to {organization}.");
            }
            catch (Exception ex)
            {
                Diagnostics.Log("Vault", $"Image saved; record unavailable ({ex.GetType().Name})");
                ReportVaultDownload(Path.GetFileName(path), path, "Saved; Vault record unavailable");
                return new(true, "The image was saved, but its Vault record could not be created.");
            }
        }
        catch (Exception ex)
        {
            Diagnostics.Log("Vault", $"Image save failed ({ex.GetType().Name})");
            return new(false, "Could not save this image to the Vault.");
        }
    }

    internal static bool CanAcceptVaultImage(DataPackageView data) =>
        data.Contains(StandardDataFormats.Bitmap) || data.Contains(StandardDataFormats.StorageItems) ||
        data.Contains(StandardDataFormats.Html) || data.Contains(StandardDataFormats.WebLink);

    private void OnSidebarVaultImageDragOver(object sender, DragEventArgs e)
    {
        if (_vaultDragExposesPage || !CanAcceptVaultImage(e.DataView)) return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = "Save image to Findings";
        e.Handled = true;
    }

    private async void OnSidebarVaultImageDrop(object sender, DragEventArgs e)
    {
        if (_vaultDragExposesPage || !CanAcceptVaultImage(e.DataView)) return;
        e.Handled = true;
        var deferral = e.GetDeferral();
        try { await SaveVaultImageAsync(e.DataView, null, paste: false); }
        finally { deferral.Complete(); }
    }

    internal Task<VaultActionResult> SaveVaultImageForTestAsync(DataPackageView source, string project) =>
        SaveVaultImageAsync(source, project, paste: false);
}
