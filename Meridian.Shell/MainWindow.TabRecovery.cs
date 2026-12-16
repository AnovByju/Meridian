using Meridian.Shell.Engine;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using VirtualKey = Windows.System.VirtualKey;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private PrivateBrowsingWindow? _privateWindow;

    private Task OpenPrivateTabAsync() => OpenPrivateSessionAsync(openNewTab: true);

    private async Task OpenPrivateSessionAsync(bool openNewTab)
    {
        var needsTab = _privateWindow is null;
        if (_privateWindow is null)
        {
            var window = new PrivateBrowsingWindow(RootGrid.RequestedTheme);
            _privateWindow = window;
            window.Closed += (_, _) => { if (ReferenceEquals(_privateWindow, window)) _privateWindow = null; };
        }
        var current = _privateWindow;
        if (current.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter
            { State: Microsoft.UI.Windowing.OverlappedPresenterState.Minimized } presenter) presenter.Restore();
        current.Activate();
        if (needsTab || openNewTab) await current.AddTabAsync();
    }

    private DispatcherQueueTimer? _historyHoldTimer;
    private Button? _historyHoldButton;
    private uint? _historyHoldPointer;
    private Button? _skipHeldNavigationClick;

    private void InitializeTabRecovery()
    {
        var menu = new MenuFlyout { MenuFlyoutPresenterStyle = (Style)Application.Current.Resources["MeridianContextMenuPresenterStyle"] };
        menu.Opening += (_, _) => PopulateRecentlyClosedMenu(menu);
        InitializeContextMenuAcrylic(menu);
        NewTabButton.ContextFlyout = menu;
        var newPrivateTab = new KeyboardAccelerator
        {
            Key = VirtualKey.N,
            Modifiers = Windows.System.VirtualKeyModifiers.Control | Windows.System.VirtualKeyModifiers.Shift
        };
        newPrivateTab.Invoked += (sender, e) => { e.Handled = true; _ = OpenPrivateTabAsync(); };
        RootGrid.KeyboardAccelerators.Add(newPrivateTab);
        _historyHoldTimer = DispatcherQueue.CreateTimer();
        _historyHoldTimer.Interval = TimeSpan.FromMilliseconds(450);
        _historyHoldTimer.IsRepeating = false;
        _historyHoldTimer.Tick += (_, _) =>
        {
            if (_historyHoldButton is not { IsEnabled: true } button || button.ContextFlyout is not MenuFlyout history) return;
            _skipHeldNavigationClick = button;
            _historyHoldButton = null;
            _historyHoldPointer = null;
            HideToolbarTooltip();
            try { history.ShowAt(button); }
            catch
            {
                _skipHeldNavigationClick = null;
            }
        };
        Closed += (_, _) => CancelHistoryPress();
        AttachDirectionalHistory(BackButton, forward: false);
        AttachDirectionalHistory(ForwardButton, forward: true);
    }

    private void AttachDirectionalHistory(Button button, bool forward)
    {
        var menu = new MenuFlyout { MenuFlyoutPresenterStyle = (Style)Application.Current.Resources["MeridianContextMenuPresenterStyle"] };
        var generation = 0;
        menu.Opening += (_, _) => _ = PopulateDirectionalHistoryAsync(menu, ++generation, () => generation, forward);
        menu.Closed += (_, _) => generation++;
        InitializeContextMenuAcrylic(menu);
        button.ContextFlyout = menu;
        button.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((_, e) =>
        {
            if (ReferenceEquals(_skipHeldNavigationClick, button) && e.Key is (VirtualKey.Enter or VirtualKey.Space))
                _skipHeldNavigationClick = null;
        }), true);
        button.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            if (!button.IsEnabled || (e.Pointer.PointerDeviceType != PointerDeviceType.Touch &&
                !e.GetCurrentPoint(button).Properties.IsLeftButtonPressed)) return;
            CancelHistoryPress();
            _skipHeldNavigationClick = null; // a new pointer press begins a fresh ordinary click
            _historyHoldButton = button;
            _historyHoldPointer = e.Pointer.PointerId;
            _historyHoldTimer?.Start();
        }), true);
        button.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, e) =>
        {
            if (_historyHoldPointer == e.Pointer.PointerId) CancelHistoryPress();
        }), true);
        button.PointerExited += (_, e) => { if (_historyHoldPointer == e.Pointer.PointerId) CancelHistoryPress(); };
        button.PointerCanceled += (_, e) => { if (_historyHoldPointer == e.Pointer.PointerId) CancelHistoryPress(); };
        button.PointerCaptureLost += (_, e) => { if (_historyHoldPointer == e.Pointer.PointerId) CancelHistoryPress(); };
    }

    private void CancelHistoryPress()
    {
        _historyHoldTimer?.Stop();
        _historyHoldButton = null;
        _historyHoldPointer = null;
    }

    private bool SkipNavigationClickAfterHold(Button button)
    {
        if (!ReferenceEquals(_skipHeldNavigationClick, button)) return false;
        _skipHeldNavigationClick = null;
        return true;
    }

    internal bool VerifyPrivateTabEntryForTest()
    {
        var menu = new MenuFlyout();
        PopulateRecentlyClosedMenu(menu);
        return ReferenceEquals(NewTabButton.ContextFlyout, null) == false &&
            menu.Items.OfType<MenuFlyoutItem>().Any(item => item.IsEnabled && item.Text == "New Private Tab") &&
            RootGrid.KeyboardAccelerators.Any(a => a.Key == VirtualKey.N &&
                a.Modifiers == (Windows.System.VirtualKeyModifiers.Control | Windows.System.VirtualKeyModifiers.Shift));
    }

    private void PopulateRecentlyClosedMenu(MenuFlyout menu)
    {
        menu.Items.Clear();
        var privateTab = new MenuFlyoutItem
        {
            Text = "New Private Tab",
            Icon = new FontIcon { Glyph = "\uE72E" },
            KeyboardAcceleratorTextOverride = "Ctrl+Shift+N"
        };
        privateTab.Click += (_, _) => _ = OpenPrivateTabAsync();
        menu.Items.Add(privateTab);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(DisabledMenuLabel("Recently Closed Tabs"));
        var items = _closedTabs.Take(12).ToArray();
        foreach (var entry in items)
        {
            var item = new MenuFlyoutItem { Text = TabHistoryLabel(entry.Title, entry.Uri.AbsoluteUri) };
            item.Click += (_, _) => _ = ReopenRecentEntryAsync(entry);
            menu.Items.Add(item);
        }
        if (items.Length == 0) menu.Items.Add(DisabledMenuLabel("No recently closed tabs"));
        AddRecoveryCustomizeEntry(menu);
    }

    private async Task<BrowserTab?> ReopenRecentEntryAsync((Uri Uri, bool IsPinned, string Title, Guid Id) requested)
    {
        var entries = _closedTabs.ToArray();
        var i = Array.FindIndex(entries, item => item.IsPinned == requested.IsPinned &&
            item.Title == requested.Title && item.Uri.AbsoluteUri == requested.Uri.AbsoluteUri);
        if (i < 0) return null;
        _closedTabs.Clear();
        for (var k = entries.Length - 1; k >= 0; k--)
            if (k != i) _closedTabs.Push(entries[k]);
        try
        {
            return await OpenTabAsync(requested.Uri, activate: true, isPinned: requested.IsPinned);
        }
        catch (Exception ex)
        {
            _closedTabs.Push(requested);
            Diagnostics.Log("WARN", $"Could not reopen closed tab: {ex.GetType().Name}");
            return null;
        }
    }

    private async Task PopulateDirectionalHistoryAsync(MenuFlyout menu, int version, Func<int> generation, bool forward)
    {
        menu.Items.Clear();
        menu.Items.Add(DisabledMenuLabel(forward ? "Forward History" : "Back History"));
        menu.Items.Add(DisabledMenuLabel("Loading…"));
        AddRecoveryCustomizeEntry(menu);
        if (ActiveTab is not { Engine: WebView2TabEngine engine } tab)
        {
            ((MenuFlyoutItem)menu.Items[1]).Text = "History is unavailable";
            return;
        }

        var source = engine.State.Uri?.AbsoluteUri;
        try
        {
            var entries = await engine.GetDirectionalHistoryAsync(forward);
            if (generation() != version) return;
            menu.Items.RemoveAt(1);
            if (!ReferenceEquals(ActiveTab, tab) || engine.State.Uri?.AbsoluteUri != source)
            {
                menu.Items.Insert(1, DisabledMenuLabel("The active page changed"));
                return;
            }
            if (entries.Count == 0) menu.Items.Insert(1, DisabledMenuLabel("No pages in this direction"));
            for (var i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                var row = new MenuFlyoutItem { Text = TabHistoryLabel(entry.Title, entry.Url) };
                row.Click += async (_, _) =>
                {
                    if (!ReferenceEquals(ActiveTab, tab) || engine.State.Uri?.AbsoluteUri != source || engine.State.IsLoading) return;
                    try { await engine.GoToHistoryEntryAsync(entry.Id); }
                    catch (Exception ex) { Diagnostics.Log("WARN", $"Could not restore tab history entry: {ex.GetType().Name}"); }
                };
                menu.Items.Insert(1 + i, row);
            }
        }
        catch (Exception ex)
        {
            if (generation() == version && menu.Items.Count > 1)
            {
                menu.Items.Clear();
                menu.Items.Add(DisabledMenuLabel(forward ? "Forward History" : "Back History"));
                menu.Items.Add(DisabledMenuLabel("History could not be loaded"));
                AddRecoveryCustomizeEntry(menu);
            }
            Diagnostics.Log("WARN", $"Could not read tab history: {ex.GetType().Name}");
        }
    }

    private static MenuFlyoutItem DisabledMenuLabel(string text) => new() { Text = text, IsEnabled = false };

    private void AddRecoveryCustomizeEntry(MenuFlyout menu)
    {
        menu.Items.Add(new MenuFlyoutSeparator());
        var customize = new MenuFlyoutItem { Text = "Customize Toolbar…" };
        customize.Click += (_, _) => OpenToolbarEditorAfterMenuCloses(menu);
        menu.Items.Add(customize);
    }

    private static string TabHistoryLabel(string title, string url)
    {
        var safe = string.Concat(title.Where(c => !char.IsControl(c) &&
            c is not ('\u202a' or '\u202b' or '\u202c' or '\u202d' or '\u202e' or '\u2066' or '\u2067' or '\u2068' or '\u2069'))).Trim();
        if (string.IsNullOrWhiteSpace(safe) && Uri.TryCreate(url, UriKind.Absolute, out var uri))
            safe = uri.Scheme is "http" or "https" ? uri.Host : uri.IsFile ? "Local file" : "Untitled page";
        return string.IsNullOrWhiteSpace(safe) ? "Untitled page" : safe.Length <= 64 ? safe : safe[..63] + "…";
    }

    internal async Task<(bool Recent, bool Back, bool Forward)> VerifyTabRecoveryForTestAsync(BrowserTab tab, Uri earlier, Uri later)
    {
        if (tab.Engine is not WebView2TabEngine engine) return (false, false, false);
        var back = await engine.GetDirectionalHistoryAsync(forward: false);
        var older = back.FirstOrDefault(entry => entry.Url == earlier.AbsoluteUri);
        if (older is null) return (false, false, false);
        await engine.GoToHistoryEntryAsync(older.Id);
        for (var i = 0; i < 60 && (engine.State.Uri != earlier || engine.State.IsLoading); i++) await Task.Delay(40);
        var backwardWorked = engine.State.Uri == earlier && !engine.State.IsLoading;
        var forward = await engine.GetDirectionalHistoryAsync(forward: true);
        var newer = forward.FirstOrDefault(entry => entry.Url == later.AbsoluteUri);
        if (newer is not null)
        {
            await engine.GoToHistoryEntryAsync(newer.Id);
            for (var i = 0; i < 60 && (engine.State.Uri != later || engine.State.IsLoading); i++) await Task.Delay(40);
        }
        var forwardWorked = newer is not null && engine.State.Uri == later && !engine.State.IsLoading;

        var previousEntries = _closedTabs.ToArray();
        var entry = (new Uri("about:blank"), true, "Recovery sample", Guid.NewGuid());
        _closedTabs.Push(entry);
        var menu = new MenuFlyout();
        PopulateRecentlyClosedMenu(menu);
        var visible = menu.Items.OfType<MenuFlyoutItem>().Any(item => item.IsEnabled && item.Text == entry.Item3);
        var reopened = await ReopenRecentEntryAsync(entry);
        var reopenedAndPinned = reopened?.IsPinned == true && !_closedTabs.Contains(entry);
        if (reopened is not null) await CloseTabAsync(reopened);
        _closedTabs.Clear();
        foreach (var original in previousEntries.Reverse()) _closedTabs.Push(original);
        SelectTab(tab);
        return (visible && reopenedAndPinned, backwardWorked, forwardWorked);
    }
}
