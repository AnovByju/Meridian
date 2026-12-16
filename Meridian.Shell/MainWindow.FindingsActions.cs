using Meridian.Core.Data;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private bool _findingsCommandRunning;
    private VaultDownloadEntry? _findingsCut;
    private (VaultDownloadEntry Item, long Length, DateTime Modified)? _lastFindingsCreation;
    private static readonly string[] FindingsTagNames = ["Red", "Orange", "Yellow", "Green", "Blue", "Purple", "Gray", "None"];

    private void ConfigureFindingsMenu(MenuFlyout menu, int at, FindingsTarget? target)
    {
        if (target is null)
        {
            FindingsContextCommands.Replace(menu, at, null, null, [], false, false, []);
            return;
        }
        var destinations = new List<(string Label, string Id)> { ("Unsorted", "") };
        try { destinations.AddRange(VaultCatalog.ReadProjects().Select(project => (project.Name, project.Id))); }
        catch (Exception ex) { Diagnostics.Log("Vault", $"Findings destinations unavailable ({ex.GetType().Name})"); }
        var editors = FindingsWindowsIntegration.GetInstalledEditors()
            .Select(editor => ($"Open in {editor.Label}", editor.App.ToString())).ToArray();
        var tag = target.Folder?.ProjectId is { } id ? Store.GetSetting("findings_folder_tag_" + id) : null;
        FindingsContextCommands.Replace(menu, at, target, RunFindingsCommandAsync, destinations,
            _lastFindingsCreation.HasValue, _findingsCut is not null, editors, tag);
    }

    private async Task RunFindingsCommandAsync(FindingsTarget target, FindingsAction command, string? value)
    {
        if (_findingsCommandRunning || _vaultDragExposesPage || !IsVaultListOpen ||
            RootGrid.XamlRoot is not { } root) return;
        _findingsCommandRunning = true;
        try
        {
            if (command == FindingsAction.UndoCreated)
            {
                await UndoFindingsCreationAsync();
                return;
            }
            var project = target.Folder?.ProjectId is { } id
                ? VaultCatalog.ReadProjects().SingleOrDefault(p => p.Id == id && p.Name == target.Folder.Name)
                      ?? throw new IOException("This Findings folder has changed. Open its menu again.")
                : null;
            var raw = target.File?.FullPath ?? (project is not null ? VaultFolderPath(project) :
                target.Folder?.Name == "Unsorted" ? Path.Combine(VaultRoot, "Unsorted") :
                throw new IOException("This folder is no longer available."));
            var path = await Task.Run(() => VaultRecycle.GetSafePath(VaultRoot, raw, directory: target.IsFolder));
            var name = Path.GetFileName(path);
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);

            switch (command)
            {
                case FindingsAction.OpenInNewTab when target.Folder is { } folder:
                    await OpenTabAsync(StartPageUri, activate: true);
                    await ShowVaultListAsync(focusSearch: false, useDesk: true, showFolders: true);
                    if (_vaultDesk is not null) await _vaultDesk.ShowFindingsFolderAsync(folder.Name);
                    break;
                case FindingsAction.GetInfo:
                case FindingsAction.QuickLook:
                    await ShowFindingsInfoAsync(root, path, target, command == FindingsAction.QuickLook);
                    break;
                case FindingsAction.Rename:
                    var entered = await AskFindingsRenameAsync(root, project?.Name ?? name);
                    if (string.IsNullOrWhiteSpace(entered)) break;
                    if (project is not null)
                    {
                        var renamedProject = await Task.Run(() => VaultRelocation.RenameProject(VaultCatalog, VaultRoot, project, entered));
                        var oldFolderPrefix = Path.TrimEndingDirectorySeparator(path) + Path.DirectorySeparatorChar;
                        RemoveRecentVaultDownloads(row => row.FilePath.StartsWith(oldFolderPrefix, StringComparison.OrdinalIgnoreCase));
                        if (_vaultDesk?.CurrentFindingsFolder == project.Name)
                            await _vaultDesk.ShowFindingsFolderAsync(renamedProject.Name);
                        RefreshVaultProjectLabel();
                    }
                    else if (target.File is { } file)
                    {
                        await Task.Run(() => VaultRelocation.RenameFile(VaultCatalog, VaultRoot, file, entered));
                        RemoveRecentVaultDownloads(row => string.Equals(row.FilePath, path, StringComparison.OrdinalIgnoreCase));
                    }
                    await FindingsFilesChangedAsync("Renamed.");
                    break;
                case FindingsAction.BatchRename when project is not null:
                    await BatchRenameFindingsFolderAsync(root, project);
                    break;
                case FindingsAction.CopyWithin when target.File is { } internalCopy:
                    await CopyIntoFindingsAsync(internalCopy, string.IsNullOrEmpty(value) ? null : value);
                    break;
                case FindingsAction.MoveOut when target.File is { } exporting:
                    var moveDestination = ResolveFindingsDestination(value) ?? await PickFindingsFolderAsync(hwnd);
                    if (moveDestination is not null) await MoveOutsideFindingsAsync(root, exporting, moveDestination);
                    break;
                case FindingsAction.Copy:
                    var item = target.IsFolder ? (IStorageItem)await StorageFolder.GetFolderFromPathAsync(path) :
                        await StorageFile.GetFileFromPathAsync(path);
                    var data = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
                    data.SetStorageItems(new[] { item }, readOnly: true);
                    Clipboard.SetContent(data);
                    ShowFindingsStatus("Copied.");
                    break;
                case FindingsAction.CopyPath:
                case FindingsAction.CopyName:
                    var text = new DataPackage();
                    text.SetText(command == FindingsAction.CopyPath ? path : name);
                    Clipboard.SetContent(text);
                    ShowFindingsStatus(command == FindingsAction.CopyPath ? "Path copied." : "Name copied.");
                    break;
                case FindingsAction.Cut when target.File is { } cut:
                    // Do not advertise a shell Cut action that could move the file
                    // without updating its Findings record.
                    _findingsCut = cut;
                    ShowFindingsStatus("Ready to move. Right-click a Findings folder and choose Paste Moved File.");
                    break;
                case FindingsAction.PasteMove when _findingsCut is { } pending && target.Folder is not null:
                    await MoveFindingsFileAsync(root, pending, project?.Id);
                    break;
                case FindingsAction.MoveTo when target.File is { } moving:
                    await MoveFindingsFileAsync(root, moving, string.IsNullOrEmpty(value) ? null : value);
                    break;
                case FindingsAction.Duplicate:
                case FindingsAction.Compress:
                    await CreateFindingsCopyAsync(path, target, project, command);
                    break;
                case FindingsAction.CopyTo:
                case FindingsAction.Backup:
                    var destination = ResolveFindingsDestination(value) ?? await PickFindingsFolderAsync(hwnd);
                    if (destination is null) break;
                    RefuseUnindexedDestination(destination);
                    await Task.Run(() => FindingsCopyTools.CopyTo(VaultRoot, path, destination));
                    ShowFindingsStatus(command == FindingsAction.Backup ? "Backup copy created." : "Copy created.");
                    break;
                case FindingsAction.Alias:
                    var aliasFolder = await PickFindingsFolderAsync(hwnd);
                    if (aliasFolder is null) break;
                    RefuseUnindexedDestination(aliasFolder);
                    await Task.Run(() => FindingsWindowsIntegration.CreateAlias(path, aliasFolder));
                    ShowFindingsStatus("Shortcut created.");
                    break;
                case FindingsAction.ShowInExplorer:
                    FindingsWindowsIntegration.ShowInExplorer(path);
                    break;
                case FindingsAction.OpenWith when !target.IsFolder:
                    FindingsWindowsIntegration.OpenWith(hwnd, path);
                    break;
                case FindingsAction.OpenInEditor:
                    if (Enum.TryParse<FindingsWindowsIntegration.AppChoice>(value, out var editor))
                        FindingsWindowsIntegration.OpenInEditor(editor, path);
                    break;
                case FindingsAction.Share when !target.IsFolder:
                    if (_shareDataTransferManager is not null)
                        _shareDataTransferManager.DataRequested -= OnShareDataRequested;
                    await FindingsWindowsIntegration.ShareAsync(hwnd, path);
                    break;
                case FindingsAction.SetTag when project is not null && value is not null && FindingsTagNames.Contains(value):
                    Store.SetSetting("findings_folder_tag_" + project.Id, value == "None" ? "" : value);
                    ShowFindingsStatus(value == "None" ? "Folder color tag cleared." : $"Folder tagged {value.ToLowerInvariant()}.");
                    break;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException
            or NotSupportedException or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.COMException)
        {
            Diagnostics.Log("Vault", $"Findings action unavailable ({command}: {ex.GetType().Name})");
            var message = ex is IOException or ArgumentException or InvalidOperationException ? ex.Message
                : "Windows couldn’t complete that Findings action.";
            ShowFindingsStatus(message);
        }
        finally { _findingsCommandRunning = false; }
    }

    private static async Task<string?> AskFindingsRenameAsync(XamlRoot root, string initial)
    {
        var input = new TextBox { Text = initial, Header = "New name", MaxLength = 180 };
        var dialog = new ContentDialog
        {
            XamlRoot = root, Title = "Rename in Findings", PrimaryButtonText = "Rename",
            CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close, Content = input
        };
        dialog.Opened += (_, _) => { input.Focus(FocusState.Programmatic); input.SelectAll(); };
        return await dialog.ShowAsync() == ContentDialogResult.Primary ? input.Text.Trim() : null;
    }

    private async Task MoveFindingsFileAsync(XamlRoot root, VaultDownloadEntry source, string? targetProjectId)
    {
        var targetName = targetProjectId is null ? "Unsorted" :
            VaultCatalog.ReadProjects().SingleOrDefault(p => p.Id == targetProjectId)?.Name
                ?? throw new IOException("That Findings destination is no longer available.");
        if (targetName.Equals(source.Organization, StringComparison.OrdinalIgnoreCase))
        {
            ShowFindingsStatus("The file is already in that folder.");
            return;
        }
        var dialog = new ContentDialog
        {
            XamlRoot = root, Title = "Move file?", PrimaryButtonText = "Move", CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            Content = new TextBlock
            {
                Text = $"Move {Path.GetFileName(source.FullPath)} to {targetName}? Apps that reference the old path may report the file missing.",
                TextWrapping = TextWrapping.Wrap
            }
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        await Task.Run(() => VaultRelocation.MoveFile(VaultCatalog, VaultRoot, source, targetProjectId));
        RemoveRecentVaultDownloads(row => string.Equals(row.FilePath, source.FullPath, StringComparison.OrdinalIgnoreCase));
        if (ReferenceEquals(_findingsCut, source)) _findingsCut = null;
        await FindingsFilesChangedAsync($"Moved to {targetName}.");
    }

    private async Task BatchRenameFindingsFolderAsync(XamlRoot root, VaultProject project)
    {
        var input = new TextBox { Header = "Prefix to add to each name", MaxLength = 40 };
        var request = new ContentDialog
        {
            XamlRoot = root, Title = "Batch Rename", Content = input,
            PrimaryButtonText = "Preview", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close
        };
        if (await request.ShowAsync() != ContentDialogResult.Primary || string.IsNullOrWhiteSpace(input.Text)) return;
        var prefix = input.Text.Trim();
        var preview = await Task.Run(() => VaultRelocation.PreviewBatchPrefixRename(VaultCatalog, VaultRoot, project, prefix));
        var rows = new StackPanel { Spacing = 6 };
        rows.Children.Add(new TextBlock
        {
            Text = $"Rename {preview.Count} file(s) in {project.Name}? Apps that use the old names may report the files missing.",
            TextWrapping = TextWrapping.Wrap
        });
        foreach (var (old, next) in preview)
            rows.Children.Add(new TextBlock
            {
                Text = $"{Path.GetFileName(old.FullPath)} → {Path.GetFileName(next.FullPath)}",
                TextWrapping = TextWrapping.Wrap
            });
        var confirm = new ContentDialog
        {
            XamlRoot = root, Title = "Review new names", Content = new ScrollViewer { Content = rows, MaxHeight = 360 },
            PrimaryButtonText = "Rename Files", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close
        };
        if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
        var renamed = await Task.Run(() => VaultRelocation.BatchPrefixRename(VaultCatalog, VaultRoot, project, prefix, confirmed: preview));
        var oldPaths = renamed.Select(pair => pair.Old.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        RemoveRecentVaultDownloads(row => oldPaths.Contains(row.FilePath));
        await FindingsFilesChangedAsync($"Renamed {renamed.Count} file(s).");
    }

    private async Task CopyIntoFindingsAsync(VaultDownloadEntry item, string? targetProjectId)
    {
        var project = targetProjectId is null ? null : VaultCatalog.ReadProjects().SingleOrDefault(p => p.Id == targetProjectId)
            ?? throw new IOException("That Findings destination is no longer available.");
        var directory = project is null ? Path.Combine(VaultRoot, "Unsorted") : VaultFolderPath(project);
        using var lease = VaultFolderLease.StartWrite(directory);
        if (project is not null) VaultRelocation.EnsureCurrentRoute(VaultCatalog, project);
        if (project is null && !Directory.Exists(directory)) Directory.CreateDirectory(directory);
        var output = await Task.Run(() => FindingsCopyTools.CopyTo(VaultRoot, item.FullPath, directory));
        var record = VaultCatalog.Record(output, item.SourcePageUri, DateTimeOffset.UtcNow, project?.Name ?? "Unsorted");
        var info = new FileInfo(output);
        _lastFindingsCreation = (record, info.Length, info.LastWriteTimeUtc);
        await FindingsFilesChangedAsync("Copy created in Findings.");
    }

    private async Task MoveOutsideFindingsAsync(XamlRoot root, VaultDownloadEntry item, string destination)
    {
        RefuseUnindexedDestination(destination);
        var shownTarget = await Task.Run(() => VaultRelocation.PreviewMoveFileOut(VaultCatalog, VaultRoot, item, destination));
        var dialog = new ContentDialog
        {
            XamlRoot = root, Title = "Move out of Findings?", PrimaryButtonText = "Move",
            CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close,
            Content = new TextBlock
            {
                Text = $"Move {Path.GetFileName(item.FullPath)} to {shownTarget}? It will leave Findings. Apps using the old path may report it missing.",
                TextWrapping = TextWrapping.Wrap
            }
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        await Task.Run(() => VaultRelocation.MoveFileOut(VaultCatalog, VaultRoot, item, destination, confirmedPath: shownTarget));
        RemoveRecentVaultDownloads(row => string.Equals(row.FilePath, item.FullPath, StringComparison.OrdinalIgnoreCase));
        if (ReferenceEquals(_findingsCut, item)) _findingsCut = null;
        await FindingsFilesChangedAsync("Moved out of Findings.");
    }

    private async Task CreateFindingsCopyAsync(string path, FindingsTarget target, VaultProject? sourceFolder, FindingsAction command)
    {
        // Folder archives are regular files, filed in Unsorted. Duplicating a
        // folder creates a new, separately indexed project instead of an orphan.
        var parent = target.IsFolder ? (command == FindingsAction.Compress ? Path.Combine(VaultRoot, "Unsorted") : VaultRoot)
            : Path.GetDirectoryName(path)!;
        if (!Directory.Exists(parent))
        {
            if (parent != Path.Combine(VaultRoot, "Unsorted")) throw new IOException("The Findings destination is missing.");
            VaultRecycle.GetSafePath(VaultRoot, path, directory: target.IsFolder);
            Directory.CreateDirectory(parent);
        }
        using var sourceLease = VaultFolderLease.StartWrite(target.IsFolder ? path : Path.GetDirectoryName(path)!);
        if (sourceFolder is not null) VaultRelocation.EnsureCurrentRoute(VaultCatalog, sourceFolder);
        using var destinationLease = VaultFolderLease.StartWrite(parent);
        var sourceUri = target.File?.SourcePageUri;
        var result = await Task.Run(() => command == FindingsAction.Compress
            ? FindingsCopyTools.CompressZip(VaultRoot, path, parent)
            : FindingsCopyTools.Duplicate(VaultRoot, path));
        try
        {
            if (Directory.Exists(result))
            {
                var leaf = Path.GetFileName(result);
                using var newFolderLease = VaultFolderLease.StartWrite(result);
                var createdProject = VaultCatalog.CreateProject(leaf, leaf, activate: false);
                var entries = await Task.Run(() => Directory.EnumerateFiles(result, "*", SearchOption.AllDirectories).ToArray());
                foreach (var entry in entries)
                    VaultCatalog.Record(entry, null, DateTimeOffset.UtcNow, createdProject.Name);
                await FindingsFilesChangedAsync("Folder duplicated.");
            }
            else
            {
                var item = VaultCatalog.Record(result, sourceUri, DateTimeOffset.UtcNow,
                    target.IsFolder ? "Unsorted" : target.File?.Organization ?? "Unsorted");
                var info = new FileInfo(result);
                _lastFindingsCreation = (item, info.Length, info.LastWriteTimeUtc);
                await FindingsFilesChangedAsync(command == FindingsAction.Compress ? "ZIP archive created." : "File duplicated.");
            }
        }
        catch (Exception ex)
        {
            // A successful copy is the user's file. Never erase it because a
            // separate catalog write failed; leave it available in Explorer.
            Diagnostics.Log("Vault", $"Created Findings copy could not be fully indexed ({ex.GetType().Name})");
            ShowFindingsStatus($"Created on disk, but not fully listed in Findings: {Path.GetFileName(result)}");
        }
    }

    private async Task UndoFindingsCreationAsync()
    {
        if (_lastFindingsCreation is not { } creation) return;
        var path = VaultRecycle.GetSafePath(VaultRoot, creation.Item.FullPath, directory: false);
        var current = new FileInfo(path);
        if (current.Length != creation.Length || current.LastWriteTimeUtc != creation.Modified)
        {
            _lastFindingsCreation = null;
            ShowFindingsStatus("The created file has changed. Undo wasn’t applied.");
            return;
        }
        var result = await DeleteVaultFileAsync(creation.Item);
        if (result.Succeeded) { _lastFindingsCreation = null; await FindingsFilesChangedAsync(result.Message ?? "Moved to the Recycle Bin."); }
        else if (result.Message is { } message) ShowFindingsStatus(message);
    }

    private static string? ResolveFindingsDestination(string? value) => value switch
    {
        "Desktop" => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        "Documents" => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        "Downloads" => Path.GetDirectoryName(VaultRoot),
        _ => null
    };

    private static void RefuseUnindexedDestination(string destination)
    {
        if (string.IsNullOrWhiteSpace(destination)) throw new IOException("Choose an available local folder.");
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(VaultRoot));
        var chosen = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        if (chosen.Equals(root, StringComparison.OrdinalIgnoreCase) ||
            chosen.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Use Findings’ Move To or Duplicate for items that should stay in Findings.");
    }

    private static async Task<string?> PickFindingsFolderAsync(nint hwnd)
    {
        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.Downloads };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
        return (await picker.PickSingleFolderAsync())?.Path;
    }

    private static async Task ShowFindingsInfoAsync(XamlRoot root, string path, FindingsTarget target, bool preview)
    {
        var info = await Task.Run(() => FindingsCopyTools.GetInfo(VaultRoot, path));
        var panel = new StackPanel { Spacing = 8, MaxWidth = 500 };
        if (preview && target.File is { } entry)
        {
            var visual = await VaultDeskVisuals.LoadAsync(entry, CancellationToken.None);
            if (visual.Artwork is { } artwork)
                panel.Children.Add(new Image { Source = artwork, MaxHeight = 270, Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform });
            else
                panel.Children.Add(new TextBlock { Text = "No still preview for this file. Use Play Preview for supported audio or video.", TextWrapping = TextWrapping.Wrap });
        }
        foreach (var value in new[]
        {
            Path.GetFileName(info.FullPath),
            info.IsDirectory ? $"{info.FileCount} files · {info.FolderCount} folders · {FormatReceivedBytes(info.SizeBytes)}" : FormatReceivedBytes(info.SizeBytes),
            $"Created: {info.CreatedUtc.LocalDateTime:G}",
            $"Modified: {info.ModifiedUtc.LocalDateTime:G}",
            info.FullPath
        }) panel.Children.Add(new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
        await new ContentDialog { XamlRoot = root, Title = preview ? "Quick Look" : "Get Info",
            Content = panel, CloseButtonText = "Done" }.ShowAsync();
    }

    private async Task FindingsFilesChangedAsync(string message)
    {
        if (VaultHost.Child is VaultDeskView desk) await desk.RefreshAsync();
        else if (VaultHost.Child is VaultListView catalog) await catalog.RefreshAsync();
        await RefreshDownloadsPopupHistoryAsync();
        ShowFindingsStatus(message);
    }

    private void ShowFindingsStatus(string message)
    {
        _vaultDesk?.ShowFindingsMessage(message);
        _vaultList?.ShowFindingsMessage(message);
    }
}