using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private VaultListView? _vaultList;
    private VaultDeskView? _vaultDesk;
    private bool _vaultShown;
    private VaultHostMotion? _vaultMotion;
    private VaultHostMotion VaultMotion => _vaultMotion ??= new(VaultWindowFrame);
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
                if (_vaultDesk.Content is Grid deskSurface)
                    deskSurface.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
                _vaultDesk.CloseRequested += () => CloseVaultList(focusSource: true);
                _vaultDesk.FindingsMenuRequested = ConfigureFindingsMenu;
                _vaultDesk.SearchRequested += () => VaultToolbarSearchBox.Focus(FocusState.Keyboard);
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
                if (_vaultList.Content is Grid listSurface)
                    listSurface.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
                _vaultList.CloseRequested += () => CloseVaultList(focusSource: true);
                _vaultList.FindingsMenuRequested = ConfigureFindingsMenu;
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

    private void OnCloseVaultPanelClick(object sender, RoutedEventArgs e) => CloseVaultList(focusSource: true);

    private void OnVaultViewportSizeChanged(object sender, SizeChangedEventArgs e) =>
        SizeVaultPanel(e.NewSize.Width, e.NewSize.Height);

    private void SizeVaultPanel(double width, double height)
    {
        if (width > 0) VaultWindowFrame.Width = Math.Max(1, Math.Min(920, Math.Min(width * .88, width - 20)));
        if (height > 0) VaultWindowFrame.Height = Math.Max(1, Math.Min(575, Math.Min(height * .85, height - 20)));
    }
    private void ShowVaultContent(FrameworkElement view, bool wasOpen, bool animate)
    {
        var changed = !ReferenceEquals(VaultHost.Child, view);
        if (changed) VaultHost.Child = view;
        VaultWindowHeaderRow.Height = new GridLength(view is VaultDeskView ? 0 : 31);
        _vaultShown = true;
        AddressBar.IsSuggestionListOpen = false;
        AddressBrowsingContent.Visibility = Visibility.Collapsed;
        VaultToolbarSearchBox.Visibility = Visibility.Visible;
        if (!wasOpen)
        {
            SizeVaultPanel(WebViewHost.ActualWidth, WebViewHost.ActualHeight);
            VaultOutsideSurface.Visibility = Visibility.Visible;
            VaultOutsideSurface.IsHitTestVisible = true;
            VaultMotion.Show(animate);
        }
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
        VaultOutsideSurface.IsHitTestVisible = false;
        VaultOutsideSurface.Visibility = Visibility.Collapsed;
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
        var interactive = VaultWindowFrame.Visibility == Visibility.Visible && VaultWindowFrame.IsHitTestVisible;
        VaultMotion.Hide(animate: true);
        var released = !VaultWindowFrame.IsHitTestVisible;
        await Task.Delay(28);
        VaultMotion.Show(animate: true);
        await Task.Delay(275);
        var recovered = VaultWindowFrame.Visibility == Visibility.Visible && VaultWindowFrame.IsHitTestVisible && VaultWindowFrame.Opacity > .99;
        VaultMotion.Hide(animate: false);
        return interactive && released && recovered && VaultWindowFrame.Visibility == Visibility.Collapsed && !VaultWindowFrame.IsHitTestVisible;
    }

    internal async Task<bool> VerifyCompactVaultDismissalForTestAsync()
    {
        static bool Invoke(Button button)
        {
            var peer = new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(button);
            if (peer.GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke) is not
                Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider provider) return false;
            provider.Invoke();
            return true;
        }

        var tab = ActiveTab;
        try
        {
            await ShowVaultListAsync(focusSearch: false, useDesk: true, showFolders: true);
            RootGrid.UpdateLayout();
            var compact = VaultWindowFrame.ActualWidth > 0 && VaultWindowFrame.ActualHeight > 0 &&
                VaultWindowFrame.ActualWidth < VaultOutsideSurface.ActualWidth &&
                VaultWindowFrame.ActualHeight < VaultOutsideSurface.ActualHeight &&
                VaultOutsideSurface.IsHitTestVisible;
            if (_vaultDesk?.FindName("DeskCloseButton") is not Button deskClose ||
                VaultWindowHeaderRow.Height.Value != 0 || !Invoke(deskClose)) return false;
            for (var i = 0; i < 30 && IsVaultListOpen; i++) await Task.Delay(25);
            if (IsVaultListOpen || VaultOutsideSurface.IsHitTestVisible) return false;
            await ShowVaultListAsync(focusSearch: false, useDesk: true, showFolders: true);
            RootGrid.UpdateLayout();
            if (!Invoke(VaultOutsideSurface)) return false;
            for (var i = 0; i < 30 && IsVaultListOpen; i++) await Task.Delay(25);
            return compact && !IsVaultListOpen && ReferenceEquals(tab, ActiveTab) &&
                AddressBrowsingContent.Visibility == Visibility.Visible && !VaultOutsideSurface.IsHitTestVisible;
        }
        finally { CloseVaultList(); }
    }
    internal bool VaultListIsOpenForTest => IsVaultListOpen;
    internal bool CloseVaultListForTest() => CloseVaultList();
}
