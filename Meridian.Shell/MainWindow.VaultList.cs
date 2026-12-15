using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private VaultListView? _vaultList;
    private bool IsVaultListOpen => VaultHost?.Visibility == Visibility.Visible;

    private async void OnOpenVaultClick(object sender, RoutedEventArgs args) => await ShowVaultListAsync();

    private async Task ShowVaultListAsync(bool focusSearch = true)
    {
        DownloadsFlyout.Hide();
        if (_vaultList is null)
        {
            _vaultList = new VaultListView();
            _vaultList.CloseRequested += () => CloseVaultList(focusSource: true);
            _vaultList.SourceRequested += uri => _ = OpenVaultSourceAsync(uri);
            VaultHost.Child = _vaultList;
        }

        if (!IsVaultListOpen)
        {
            if (IsSidebarVisible) SetSidebarOpenWithMotion(false, animate: false);
            CloseReaderView();
            if (IsTabOverviewOpen) SetTabOverviewOpen(false);
            VaultHost.Visibility = Visibility.Visible;
        }
        if (focusSearch) DispatcherQueue.TryEnqueue(() =>
        {
            if (IsVaultListOpen) _vaultList.FocusSearch();
        });
        await _vaultList.ShowAsync(VaultCatalog);
    }

    private bool CloseVaultList(bool focusSource = false)
    {
        if (!IsVaultListOpen) return false;
        _vaultList?.Hide();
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
        if (IsVaultListOpen && _vaultList is { } list) _ = list.RefreshAsync();
    }

    internal async Task<VaultListView> OpenVaultListForTestAsync()
    {
        await ShowVaultListAsync(focusSearch: false);
        return _vaultList!;
    }

    internal bool VaultListIsOpenForTest => IsVaultListOpen;
    internal bool CloseVaultListForTest() => CloseVaultList();
}
