using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.System;
using Windows.UI.Core;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private readonly HashSet<BrowserTab> _overviewBatchTabs = new();
    private BrowserTab? _overviewBatchAnchor;
    private bool _overviewBatchClosing;

    private static bool OverviewModifierDown(VirtualKey modifier) =>
        (InputKeyboardSource.GetKeyStateForCurrentThread(modifier) & CoreVirtualKeyStates.Down) != 0;

    private BrowserTab[] VisibleOverviewCards() =>
        (TabOverviewGrid.ItemsSource as IEnumerable<object> ?? Array.Empty<object>()).OfType<BrowserTab>().ToArray();

    private void SetOverviewBatchSelected(BrowserTab tab, bool selected)
    {
        if (selected) _overviewBatchTabs.Add(tab);
        else _overviewBatchTabs.Remove(tab);
        tab.OverviewBatchSelected = selected;
    }

    private void ClearOverviewBatchSelection()
    {
        foreach (var tab in _overviewBatchTabs.ToArray()) SetOverviewBatchSelected(tab, false);
        _overviewBatchAnchor = null;
        RefreshOverviewBatchCommands();
    }

    private void PruneOverviewBatchSelection(IReadOnlyCollection<BrowserTab> visible)
    {
        foreach (var tab in _overviewBatchTabs.Where(tab => !visible.Contains(tab)).ToArray())
            SetOverviewBatchSelected(tab, false);
        if (_overviewBatchAnchor is not null && !visible.Contains(_overviewBatchAnchor))
            _overviewBatchAnchor = null;
        RefreshOverviewBatchCommands();
    }

    private void RefreshOverviewBatchCommands()
    {
        OverviewSelectAllButton.IsEnabled = !_overviewBatchClosing && VisibleOverviewCards().Length != 0;
        OverviewClearSelectionButton.IsEnabled = !_overviewBatchClosing && _overviewBatchTabs.Count != 0;
        OverviewBatchCount.Text = $"Selected: {_overviewBatchTabs.Count}";
        OverviewBatchControls.Visibility = _overviewBatchTabs.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        OverviewBatchCount.Visibility = OverviewBatchControls.Visibility;
    }

    private void ActivateOverviewCard(BrowserTab tab, bool control, bool shift)
    {
        if (!IsTabOverviewOpen || _overviewBatchClosing || !Tabs.Contains(tab)) return;
        if (!control && !shift)
        {
            SelectOverviewCard(tab);
            return;
        }

        var ordered = VisibleOverviewCards();
        var target = Array.IndexOf(ordered, tab);
        if (target < 0) return;
        if (shift)
        {
            var origin = Array.IndexOf(ordered, _overviewBatchAnchor ?? ActiveTab);
            if (origin < 0) origin = target;
            if (!control)
                foreach (var existing in _overviewBatchTabs.ToArray()) SetOverviewBatchSelected(existing, false);
            for (var i = Math.Min(origin, target); i <= Math.Max(origin, target); i++)
                SetOverviewBatchSelected(ordered[i], true);
            _overviewBatchAnchor = ordered[origin];
        }
        else
        {
            SetOverviewBatchSelected(tab, !_overviewBatchTabs.Contains(tab));
            _overviewBatchAnchor = tab;
        }
        RefreshOverviewBatchCommands();
    }

    private void OnOverviewSelectionPreviewKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.A || !OverviewModifierDown(VirtualKey.Control)) return;
        if (OverviewModifierDown(VirtualKey.Shift)) OnClearOverviewCards(sender, e);
        else OnSelectAllOverviewCards(sender, e);
        e.Handled = true;
    }

    private void OnSelectAllOverviewCards(object sender, RoutedEventArgs e)
    {
        if (!IsTabOverviewOpen || _overviewBatchClosing) return;
        var ordered = VisibleOverviewCards();
        foreach (var tab in ordered) SetOverviewBatchSelected(tab, true);
        _overviewBatchAnchor ??= ordered.FirstOrDefault();
        RefreshOverviewBatchCommands();
    }

    private void OnClearOverviewCards(object sender, RoutedEventArgs e)
    {
        if (!_overviewBatchClosing) ClearOverviewBatchSelection();
    }

    private void OnOverviewSelectionMenuOpening(object sender, object args)
    {
        if (sender is not MenuFlyout menu) return;
        foreach (var item in menu.Items.OfType<MenuFlyoutItem>())
            if (item.Tag is string action)
                item.IsEnabled = IsTabOverviewOpen && !_overviewBatchClosing && (action == "all"
                    ? VisibleOverviewCards().Length != 0 : _overviewBatchTabs.Count != 0);
    }

    private async void OnCloseSelectedOverviewCards(object sender, RoutedEventArgs e) =>
        await CloseSelectedOverviewCardsAsync();

    private async Task CloseSelectedOverviewCardsAsync()
    {
        if (!IsTabOverviewOpen || _overviewBatchClosing || _overviewBatchTabs.Count == 0) return;
        var selected = Tabs.Where(_overviewBatchTabs.Contains).ToArray();
        _overviewBatchClosing = true;
        RefreshOverviewBatchCommands();
        try
        {
            // Normal tab close handles pins, recovery and the fresh Start Page
            // when the last tab closes. No unselected tab is in this snapshot.
            foreach (var tab in selected)
                if (Tabs.Contains(tab)) await CloseTabAsync(tab);
        }
        catch (Exception ex)
        {
            Diagnostics.Log("INFO", $"Could not close all selected overview tabs ({ex.GetType().Name})");
        }
        finally
        {
            _overviewBatchClosing = false;
            foreach (var tab in selected.Where(tab => !Tabs.Contains(tab))) SetOverviewBatchSelected(tab, false);
            if (IsTabOverviewOpen) RefreshOverviewTiles();
            else ClearOverviewBatchSelection();
        }
    }
}

internal sealed partial class BrowserTab
{
    private bool _overviewBatchSelected;
    internal bool OverviewBatchSelected
    {
        get => _overviewBatchSelected;
        set
        {
            if (_overviewBatchSelected == value) return;
            _overviewBatchSelected = value;
            Changed(nameof(OverviewBatchSelectionVisibility));
            Changed(nameof(OverviewBatchSelectionStatus));
        }
    }
    public Visibility OverviewBatchSelectionVisibility => _overviewBatchSelected ? Visibility.Visible : Visibility.Collapsed;
    public string OverviewBatchSelectionStatus => _overviewBatchSelected ? "Selected for tab actions" : "";
}
