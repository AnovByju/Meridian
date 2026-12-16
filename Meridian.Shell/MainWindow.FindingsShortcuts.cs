using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _findingsHoldTimer;
    private Button? _findingsHoldButton;
    private Button? _findingsHeldButton;
    private uint _findingsHoldPointer;
    private Point _findingsHoldOrigin;
    private long _findingsSuppressClickUntil;

    private void InitializeFindingsShortcuts()
    {
        // Show the normal downloads flyout explicitly so releasing a long
        // press cannot open it over Findings.
        DownloadsButton.Flyout = null;
        DownloadsButton.Click += OnDownloadsToolbarClick;
        var toolbarMenu = CreateToolbarContextMenu();
        toolbarMenu.Items.Insert(0, CreateOpenFindingsMenuItem());
        DownloadsButton.ContextFlyout = toolbarMenu;

        _findingsHoldTimer = DispatcherQueue.CreateTimer();
        _findingsHoldTimer.IsRepeating = false;
        _findingsHoldTimer.Interval = TimeSpan.FromMilliseconds(550);
        _findingsHoldTimer.Tick += (_, _) => _ = CompleteFindingsHoldAsync();
        foreach (var button in new[] { DownloadsButton, SidebarDownloadsButton })
        {
            button.IsHoldingEnabled = false;
            button.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnFindingsPointerPressed), true);
            button.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(OnFindingsPointerReleased), true);
            button.PointerMoved += OnFindingsPointerMoved;
            button.PointerCanceled += OnFindingsPointerCancelled;
            button.PointerCaptureLost += OnFindingsPointerCancelled;
            button.PointerExited += OnFindingsPointerCancelled;
        }
        Closed += (_, _) => CancelFindingsHold();
        Activated += (_, args) =>
        {
            if (args.WindowActivationState == WindowActivationState.Deactivated)
                CancelFindingsHold();
        };
    }

    private MenuFlyoutItem CreateOpenFindingsMenuItem()
    {
        var item = new MenuFlyoutItem { Text = "Open Findings", Icon = new SymbolIcon(Symbol.OpenFile) };
        item.Click += OnOpenVaultClick;
        return item;
    }

    private void OnDownloadsToolbarClick(object sender, RoutedEventArgs e)
    {
        if (!ConsumeFindingsHoldClick(sender)) DownloadsFlyout.ShowAt(DownloadsButton);
    }

    private void OnFindingsPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not Button button) return;
        var point = e.GetCurrentPoint(button);
        if (point.PointerDeviceType == PointerDeviceType.Mouse ? !point.Properties.IsLeftButtonPressed : !point.IsInContact)
            return;
        BeginFindingsHold(button, e.Pointer.PointerId, point.Position);
    }

    private void BeginFindingsHold(Button button, uint pointer, Point origin)
    {
        CancelFindingsHold();
        _findingsHeldButton = null;
        _findingsHoldButton = button;
        _findingsHoldPointer = pointer;
        _findingsHoldOrigin = origin;
        _findingsHoldTimer?.Start();
    }

    private void OnFindingsPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!ReferenceEquals(sender, _findingsHoldButton) || e.Pointer.PointerId != _findingsHoldPointer ||
            sender is not Button button) return;
        var point = e.GetCurrentPoint(button).Position;
        if (Math.Abs(point.X - _findingsHoldOrigin.X) > 8 || Math.Abs(point.Y - _findingsHoldOrigin.Y) > 8)
            CancelFindingsHold();
    }

    private void OnFindingsPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (ReferenceEquals(sender, _findingsHoldButton) && e.Pointer.PointerId == _findingsHoldPointer)
            CancelFindingsHold();
        if (ReferenceEquals(sender, _findingsHeldButton) && e.Pointer.PointerId == _findingsHoldPointer)
            _findingsSuppressClickUntil = Environment.TickCount64 + 500;
    }

    private void OnFindingsPointerCancelled(object sender, PointerRoutedEventArgs e)
    {
        if (ReferenceEquals(sender, _findingsHoldButton) && e.Pointer.PointerId == _findingsHoldPointer)
            CancelFindingsHold();
        if (ReferenceEquals(sender, _findingsHeldButton) && e.Pointer.PointerId == _findingsHoldPointer)
            _findingsSuppressClickUntil = Environment.TickCount64 + 500;
    }

    private void CancelFindingsHold()
    {
        _findingsHoldTimer?.Stop();
        _findingsHoldButton = null;
    }

    private async Task CompleteFindingsHoldAsync()
    {
        var button = _findingsHoldButton;
        CancelFindingsHold();
        if (button is not { IsEnabled: true, Visibility: Visibility.Visible }) return;
        _findingsHeldButton = button;
        _findingsSuppressClickUntil = long.MaxValue;
        await ShowVaultListAsync(useDesk: true, showFolders: true);
    }

    private bool ConsumeFindingsHoldClick(object sender)
    {
        if (!ReferenceEquals(_findingsHeldButton, sender)) return false;
        _findingsHeldButton = null;
        return Environment.TickCount64 <= _findingsSuppressClickUntil;
    }

    internal async Task<bool> VerifyFindingsDownloadShortcutsForTestAsync()
    {
        if (DownloadsButton.ContextFlyout is not MenuFlyout toolbarMenu ||
            toolbarMenu.Items.OfType<MenuFlyoutItem>().FirstOrDefault() is not { Text: "Open Findings" } toolbarOpen)
            return false;
        PopulateVaultProjectMenu();
        if (VaultProjectMenu.Items.OfType<MenuFlyoutItem>().FirstOrDefault() is not { Text: "Open Findings" })
            return false;
        try
        {
            CloseVaultList();
            BeginFindingsHold(DownloadsButton, 1, new Point(0, 0));
            CancelFindingsHold();
            await CompleteFindingsHoldAsync();
            if (IsVaultListOpen) return false;
            BeginFindingsHold(DownloadsButton, 1, new Point(0, 0));
            await CompleteFindingsHoldAsync();
            if (!IsVaultListOpen || !ReferenceEquals(VaultHost.Child, _vaultDesk)) return false;
            OnDownloadsToolbarClick(DownloadsButton, new RoutedEventArgs());
            if (_downloadsPopupOpen || !IsVaultListOpen) return false;
            CloseVaultList();
            toolbarMenu.ShowAt(DownloadsButton);
            await Task.Delay(100);
            var peer = new MenuFlyoutItemAutomationPeer(toolbarOpen);
            if (peer.GetPattern(PatternInterface.Invoke) is not IInvokeProvider invoke) return false;
            invoke.Invoke();
            for (var i = 0; i < 30 && !IsVaultListOpen; i++) await Task.Delay(35);
            return IsVaultListOpen && ReferenceEquals(VaultHost.Child, _vaultDesk);
        }
        finally
        {
            toolbarMenu.Hide();
            CloseVaultList();
            CancelFindingsHold();
            _findingsHeldButton = null;
        }
    }
}