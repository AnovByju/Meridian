using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private VaultListView? _vaultList;
    private VaultDeskView? _vaultDesk;
    private bool IsVaultListOpen => VaultHost?.Visibility == Visibility.Visible;

    private async void OnOpenVaultClick(object sender, RoutedEventArgs args) =>
        await ShowVaultListAsync(useDesk: true);

    private async Task ShowVaultListAsync(bool focusSearch = true, bool useDesk = false)
    {
        DownloadsFlyout.Hide();
        if (!IsVaultListOpen)
        {
            if (IsSidebarVisible) SetSidebarOpenWithMotion(false, animate: false);
            CloseReaderView();
            if (IsTabOverviewOpen) SetTabOverviewOpen(false);
            VaultHost.Visibility = Visibility.Visible;
        }

        if (useDesk)
        {
            _vaultList?.Hide();
            if (_vaultDesk is null)
            {
                _vaultDesk = new VaultDeskView();
                _vaultDesk.CloseRequested += () => CloseVaultList(focusSource: true);
                _vaultDesk.ListRequested += () => _ = ShowVaultListAsync();
                _vaultDesk.SourceRequested += uri => _ = OpenVaultSourceAsync(uri);
                _vaultDesk.FileDragStarted += ExposePageForVaultFileDrag;
                _vaultDesk.FileDragFinished += RestoreAfterVaultFileDrag;
            }
            VaultHost.Child = _vaultDesk;
            if (focusSearch) DispatcherQueue.TryEnqueue(() =>
            {
                if (IsVaultListOpen && ReferenceEquals(VaultHost.Child, _vaultDesk)) _vaultDesk.FocusDesk();
            });
            await _vaultDesk.ShowAsync(VaultCatalog);
        }
        else
        {
            _vaultDesk?.Hide();
            if (_vaultList is null)
            {
                _vaultList = new VaultListView();
                _vaultList.CloseRequested += () => CloseVaultList(focusSource: true);
                _vaultList.SourceRequested += uri => _ = OpenVaultSourceAsync(uri);
                _vaultList.DeskRequested += () => _ = ShowVaultListAsync(useDesk: true);
            }
            VaultHost.Child = _vaultList;
            if (focusSearch) DispatcherQueue.TryEnqueue(() =>
            {
                if (IsVaultListOpen && ReferenceEquals(VaultHost.Child, _vaultList)) _vaultList.FocusSearch();
            });
            await _vaultList.ShowAsync(VaultCatalog);
        }
    }

    private bool CloseVaultList(bool focusSource = false)
    {
        if (!IsVaultListOpen) return false;
        _vaultList?.Hide();
        _vaultDesk?.Hide();
        VaultHost.Visibility = Visibility.Collapsed;
        if (focusSource && (ActiveTab?.Engine.Surface is not Control browser || !browser.Focus(FocusState.Programmatic)))
            NewTabButton.Focus(FocusState.Programmatic);
        return true;
    }

    private async Task OpenVaultSourceAsync(Uri uri)
    {
        try
        {
            CloseVaultList();
            await OpenTabAsync(uri, activate: true);
        }
        catch (Exception ex) { Diagnostics.Log("Vault", $"Source page could not open ({ex.GetType().Name})"); }
    }

    private void RefreshVaultListIfOpen()
    {
        if (!IsVaultListOpen) return;
        if (VaultHost.Child is VaultDeskView desk) _ = desk.RefreshAsync();
        else if (VaultHost.Child is VaultListView list) _ = list.RefreshAsync();
    }

    internal async Task<VaultListView> OpenVaultListForTestAsync()
    {
        await ShowVaultListAsync(focusSearch: false);
        return _vaultList!;
    }

    internal async Task<VaultDeskView> OpenVaultDeskForTestAsync()
    {
        await ShowVaultListAsync(focusSearch: false, useDesk: true);
        return _vaultDesk!;
    }

    internal bool VaultListIsOpenForTest => IsVaultListOpen;
    internal bool CloseVaultListForTest() => CloseVaultList();
}
