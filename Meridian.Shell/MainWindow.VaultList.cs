using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private VaultListView? _vaultList;
    private VaultDeskView? _vaultDesk;
    private bool _vaultShown;
    private VaultHostMotion? _vaultMotion;
    private VaultHostMotion VaultMotion => _vaultMotion ??= new(VaultHost);
    private bool IsVaultListOpen => _vaultShown;

    private async void OnToggleVaultToolbarClick(object sender, RoutedEventArgs args) =>
        await ToggleVaultToolbarAsync(focus: true);

    internal async Task ToggleVaultToolbarAsync(bool focus)
    {
        if (CloseVaultList(focusSource: focus)) return;
        await ShowVaultListAsync(focusSearch: focus, useDesk: true, showFolders: true);
    }

    private async void OnOpenVaultClick(object sender, RoutedEventArgs args) =>
        await ShowVaultListAsync(useDesk: true, showFolders: true);

    private async Task ShowVaultListAsync(bool focusSearch = true, bool useDesk = false, bool showFolders = false)
    {
        DownloadsFlyout.Hide();
        var wasOpen = IsVaultListOpen;
        var animate = focusSearch && AllowsBrowserMotion();
        if (!wasOpen)
        {
            if (IsSidebarVisible) SetSidebarOpenWithMotion(false, animate: false);
            CloseReaderView();
            if (IsTabOverviewOpen) SetTabOverviewOpen(false);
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
                _vaultDesk.DeleteFileRequested += DeleteVaultFileAsync;
                _vaultDesk.DeleteProjectRequested += DeleteVaultProjectAsync;
                _vaultDesk.SaveImageRequested += SaveVaultImageAsync;
                _vaultDesk.NewFolderRequested += () => ShowVaultProjectDialogAsync(fromDesk: true);
                _vaultDesk.RecentRequested += anchor => DownloadsFlyout.ShowAt(anchor);
                _vaultDesk.MotionAllowed = AllowsBrowserMotion;
            }
            ShowVaultContent(_vaultDesk, wasOpen, animate);
            if (focusSearch) DispatcherQueue.TryEnqueue(() =>
            {
                if (IsVaultListOpen && ReferenceEquals(VaultHost.Child, _vaultDesk)) VaultToolbarSearchBox.Focus(FocusState.Programmatic);
            });
            await _vaultDesk.ShowAsync(VaultCatalog, showFolders || !wasOpen);
        }
        else
        {
            _vaultDesk?.Hide();
            if (_vaultList is null)
            {
                _vaultList = new VaultListView();
                _vaultList.CloseRequested += () => CloseVaultList(focusSource: true);
                _vaultList.SourceRequested += uri => _ = OpenVaultSourceAsync(uri);
                _vaultList.DeskRequested += () =>
                {
                    _vaultSearchReturnedFromDesk = false;
                    VaultToolbarSearchBox.Text = "";
                    _ = ShowVaultListAsync(useDesk: true);
                };
                _vaultList.DeleteFileRequested += DeleteVaultFileAsync;
            }
            ShowVaultContent(_vaultList, wasOpen, animate);
            if (focusSearch) DispatcherQueue.TryEnqueue(() =>
            {
                if (IsVaultListOpen && ReferenceEquals(VaultHost.Child, _vaultList)) VaultToolbarSearchBox.Focus(FocusState.Programmatic);
            });
            _vaultList.SetToolbarSearch(VaultToolbarSearchBox.Text);
            await _vaultList.ShowAsync(VaultCatalog);
        }
    }

    private bool _vaultSearchReturnedFromDesk;

    private async void OnVaultToolbarSearchChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsVaultListOpen) return;
        var query = VaultToolbarSearchBox.Text.Trim();
        if (ReferenceEquals(VaultHost.Child, _vaultDesk) && query.Length > 0)
        {
            _vaultSearchReturnedFromDesk = true;
            await ShowVaultListAsync(focusSearch: false);
        }
        else if (ReferenceEquals(VaultHost.Child, _vaultList))
        {
            if (query.Length == 0 && _vaultSearchReturnedFromDesk)
            {
                _vaultSearchReturnedFromDesk = false;
                await ShowVaultListAsync(focusSearch: false, useDesk: true);
            }
            else _vaultList?.SetToolbarSearch(query);
        }
    }

    private void OnVaultToolbarSearchKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Escape) return;
        if (VaultToolbarSearchBox.Text.Length > 0) VaultToolbarSearchBox.Text = "";
        else CloseVaultList(focusSource: true);
        e.Handled = true;
    }

    internal async Task<bool> VerifyVaultToolbarSearchAsync(string fileName)
    {
        var tab = ActiveTab;
        await ShowVaultListAsync(focusSearch: false, useDesk: true, showFolders: true);
        var usedAddress = VaultToolbarSearchBox.Visibility == Visibility.Visible &&
            AddressBrowsingContent.Visibility == Visibility.Collapsed;
        VaultToolbarSearchBox.Text = fileName;
        for (var i = 0; i < 110 && _vaultList?.DisplayedQueryForTest != fileName; i++) await Task.Delay(15);
        var found = ReferenceEquals(VaultHost.Child, _vaultList) &&
            _vaultList?.VisibleRowsForTest.Any(row => row.Name == fileName) == true;
        VaultToolbarSearchBox.Text = "";
        for (var i = 0; i < 60 && !ReferenceEquals(VaultHost.Child, _vaultDesk); i++) await Task.Delay(15);
        var back = ReferenceEquals(VaultHost.Child, _vaultDesk);
        CloseVaultList();
        return usedAddress && found && back && ReferenceEquals(tab, ActiveTab) &&
            AddressBrowsingContent.Visibility == Visibility.Visible &&
            VaultToolbarSearchBox.Visibility == Visibility.Collapsed;
    }

    private void ShowVaultContent(FrameworkElement view, bool wasOpen, bool animate)
    {
        var changed = !ReferenceEquals(VaultHost.Child, view);
        if (changed) VaultHost.Child = view;
        _vaultShown = true;
        AddressBar.IsSuggestionListOpen = false;
        AddressBrowsingContent.Visibility = Visibility.Collapsed;
        VaultToolbarSearchBox.Visibility = Visibility.Visible;
        if (!wasOpen) VaultMotion.Show(animate);
        else if (changed && animate) MotionTokens.RevealChromeOpacity(view, .90f, TimeSpan.FromMilliseconds(125));
    }

    private bool CloseVaultList(bool focusSource = false)
    {
        if (!IsVaultListOpen) return false;
        _vaultShown = false;
        _vaultSearchReturnedFromDesk = false;
        VaultToolbarSearchBox.Text = "";
        VaultToolbarSearchBox.Visibility = Visibility.Collapsed;
        AddressBrowsingContent.Visibility = IsTabOverviewOpen ? Visibility.Collapsed : Visibility.Visible;
        _vaultList?.Hide();
        _vaultDesk?.Hide();
        VaultMotion.Hide(focusSource && AllowsBrowserMotion());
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

    internal async Task<bool> VerifyVaultMotionForTestAsync()
    {
        CloseVaultList();
        VaultMotion.Show(animate: true);
        var interactive = VaultHost.Visibility == Visibility.Visible && VaultHost.IsHitTestVisible;
        VaultMotion.Hide(animate: true);
        var released = !VaultHost.IsHitTestVisible;
        await Task.Delay(28);
        VaultMotion.Show(animate: true);
        await Task.Delay(275);
        var recovered = VaultHost.Visibility == Visibility.Visible && VaultHost.IsHitTestVisible && VaultHost.Opacity > .99;
        VaultMotion.Hide(animate: false);
        return interactive && released && recovered && VaultHost.Visibility == Visibility.Collapsed && !VaultHost.IsHitTestVisible;
    }

    internal bool VaultListIsOpenForTest => IsVaultListOpen;
    internal bool CloseVaultListForTest() => CloseVaultList();
}
