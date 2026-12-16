using Meridian.Core.Data;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace Meridian.Shell;

public sealed partial class VaultDeskView
{
    internal event Func<VaultDownloadEntry, Task<VaultActionResult>>? DeleteFileRequested;
    internal event Func<string, Task<VaultActionResult>>? DeleteProjectRequested;
    internal event Func<DataPackageView?, string?, bool, Task<VaultActionResult>>? SaveImageRequested;

    private Task<VaultActionResult> DeleteTileFileAsync(VaultDownloadEntry item) =>
        DeleteFileRequested?.Invoke(item) ?? Task.FromResult(new VaultActionResult(false, null));

    private async Task RunTileDeleteAsync(VaultDownloadEntry item)
    {
        var result = await DeleteTileFileAsync(item);
        if (result.Succeeded && _isOpen) await RefreshAsync();
        if (_isOpen && result.Message is { } message) Status.Text = message;
    }

    private async void OnDeleteProjectClick(object sender, RoutedEventArgs e)
    {
        var project = _projects.FirstOrDefault(card => card.Name == _project);
        if (project?.ProjectId is not { } id || DeleteProjectRequested is not { } remove) return;
        var result = await remove(id);
        if (result.Succeeded && _isOpen)
        {
            if (_project == project.Name) _project = null;
            await RefreshAsync();
        }
        if (_isOpen && result.Message is { } message) Status.Text = message;
    }

    private async void OnPasteImageClick(object sender, RoutedEventArgs e)
    {
        if (SaveImageRequested is not { } save) return;
        var result = await save(null, _project, true);
        if (_isOpen && result.Message is { } message) Status.Text = message;
    }

    private void OnDeskImageDragOver(object sender, DragEventArgs e)
    {
        if (_draggingFile || !MainWindow.CanAcceptVaultImage(e.DataView)) return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = "Save image to Findings";
        e.Handled = true;
    }

    private async void OnDeskImageDrop(object sender, DragEventArgs e)
    {
        if (_draggingFile || !MainWindow.CanAcceptVaultImage(e.DataView) || SaveImageRequested is not { } save) return;
        var deferral = e.GetDeferral();
        e.Handled = true;
        try
        {
            var result = await save(e.DataView, _project, false);
            if (_isOpen && result.Message is { } message) Status.Text = message;
        }
        finally { deferral.Complete(); }
    }
}

public sealed partial class VaultDeskTile
{
    private async void OnDeleteTileClick(object sender, RoutedEventArgs e)
    {
        if (_model is { } model) await model.Delete(model.Item);
    }
}

public sealed partial class VaultListView
{
    internal event Func<VaultDownloadEntry, Task<VaultActionResult>>? DeleteFileRequested;

    private async void OnDeleteListFileClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: VaultListRow row } || DeleteFileRequested is not { } remove) return;
        var result = await remove(row.Entry);
        if (result.Succeeded && _isOpen) await RefreshAsync();
        if (_isOpen && result.Message is { } message) StatusLine.Text = message;
    }
}
