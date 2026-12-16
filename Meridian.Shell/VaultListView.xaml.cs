using System.Collections.ObjectModel;
using System.Diagnostics;
using Meridian.Core.Data;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Meridian.Shell;

public sealed partial class VaultListView : UserControl
{
    private const int PageSize = 100;
    private const int SearchDebounceMs = 90;
    private readonly ObservableCollection<VaultListRow> _rows = new();
    private VaultDownloadCatalog? _catalog;
    private CancellationTokenSource? _queryCancellation;
    private Task _pending = Task.CompletedTask;
    private bool _isOpen;
    private bool _hasMore;
    private int _nextOffset;
    private string? _displayedQuery;
    private VaultFileSort _sort = VaultFileSort.Newest;

    public VaultListView()
    {
        InitializeComponent();
        FilesList.ItemsSource = _rows;
        foreach (var order in new[] { VaultFileSort.NameAscending, VaultFileSort.NameDescending, VaultFileSort.Newest, VaultFileSort.Oldest })
            FindingsCatalogSort.Items.Add(VaultDeskView.SortChoice(order));
        FindingsCatalogSort.SelectedIndex = 2;
        FindingsCatalogSort.SelectionChanged += (_, _) =>
        {
            if (FindingsCatalogSort.SelectedItem is not ComboBoxItem { Tag: VaultFileSort order } || _sort == order) return;
            _sort = order;
            _ = RefreshAsync();
        };
    }

    internal event Action? CloseRequested;
    internal event Action? DeskRequested;
    internal event Action<Uri>? SourceRequested;

    internal Task ShowAsync(VaultDownloadCatalog catalog)
    {
        _catalog = catalog;
        _isOpen = true;
        return RefreshAsync();
    }

    private string _searchText = "";
    internal void SetToolbarSearch(string text)
    {
        text = text.Trim();
        if (string.Equals(_searchText, text, StringComparison.Ordinal)) return;
        _searchText = text;
        if (_isOpen) _ = StartQuery(debounce: true, append: false);
    }
    internal string? DisplayedQueryForTest => _displayedQuery;

    internal void Hide()
    {
        _isOpen = false;
        _queryCancellation?.Cancel();
    }

    internal Task RefreshAsync() => StartQuery(debounce: false, append: false);

    private void OnLoadMoreClick(object sender, RoutedEventArgs args)
    {
        if (_hasMore && _pending.IsCompleted) _ = StartQuery(debounce: false, append: true);
    }

    private Task StartQuery(bool debounce, bool append)
    {
        if (!_isOpen || _catalog is not { } catalog) return Task.CompletedTask;
        _queryCancellation?.Cancel();
        var current = new CancellationTokenSource();
        _queryCancellation = current;
        var query = _searchText;
        if (!append) LoadMoreButton.Visibility = Visibility.Collapsed;
        LoadMoreButton.IsEnabled = false;
        _pending = ReadFilesAsync(catalog, query, _sort, debounce, append, current);
        return _pending;
    }

    private async Task ReadFilesAsync(VaultDownloadCatalog catalog, string query, VaultFileSort sort,
        bool debounce, bool append, CancellationTokenSource current)
    {
        try
        {
            if (debounce) await Task.Delay(SearchDebounceMs, current.Token);
            var offset = append ? _nextOffset : 0;
            var entries = await Task.Run(() => catalog.Search(query, PageSize + 1, offset, sort), current.Token);
            if (!_isOpen || !ReferenceEquals(_queryCancellation, current) || current.IsCancellationRequested ||
                !string.Equals(_searchText, query, StringComparison.Ordinal)) return;

            if (!append) _rows.Clear();
            var existing = new HashSet<string>(_rows.Select(row => row.FullPath), StringComparer.OrdinalIgnoreCase);
            foreach (var entry in entries.Take(PageSize))
                if (existing.Add(entry.FullPath)) _rows.Add(new VaultListRow(entry));
            _nextOffset = offset + Math.Min(entries.Count, PageSize);
            _hasMore = entries.Count > PageSize;
            LoadMoreButton.Visibility = _hasMore ? Visibility.Visible : Visibility.Collapsed;
            StatusLine.Text = _rows.Count == 0
                ? query.Length == 0 ? "No files in Findings yet." : "No matching files."
                : $"{_rows.Count} {(_rows.Count == 1 ? "file" : "files")}{(_hasMore ? " shown" : "")}";
            if (!append && _rows.Count > 0) FilesList.ScrollIntoView(_rows[0]);
            _displayedQuery = query;
        }
        catch (OperationCanceledException) when (current.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!_isOpen || !ReferenceEquals(_queryCancellation, current) || current.IsCancellationRequested ||
                !string.Equals(_searchText, query, StringComparison.Ordinal)) return;
            if (!append) _rows.Clear();
            _hasMore = false;
            LoadMoreButton.Visibility = Visibility.Collapsed;
            StatusLine.Text = "Could not read Findings. Close it and try again.";
            Diagnostics.Log("Vault", $"Search unavailable ({ex.GetType().Name})");
        }
        finally
        {
            if (ReferenceEquals(_queryCancellation, current))
            {
                _queryCancellation = null;
                LoadMoreButton.IsEnabled = true;
            }
            current.Dispose();
        }
    }

    private void OnDoneClick(object sender, RoutedEventArgs args) => CloseRequested?.Invoke();
    private void OnDeskClick(object sender, RoutedEventArgs args) => DeskRequested?.Invoke();

    private void OnRevealClick(object sender, RoutedEventArgs args)
    {
        if (sender is not FrameworkElement { Tag: VaultListRow row }) return;
        if (!File.Exists(row.FullPath))
        {
            StatusLine.Text = "This file is no longer at its saved location.";
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{row.FullPath}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            StatusLine.Text = "Could not show this file in Explorer.";
            Diagnostics.Log("Vault", $"File reveal unavailable ({ex.GetType().Name})");
        }
    }

    private void OnSourceClick(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { Tag: VaultListRow { SourcePage: { } uri } } &&
            uri.Scheme is "http" or "https")
            SourceRequested?.Invoke(uri);
    }

    internal async Task SetSearchForTestAsync(string text)
    {
        SetToolbarSearch(text);
        // The WinUI TextChanged notification can arrive after a dispatcher
        // yield. Measure the actual results for this query, never the prior task.
        var expected = text.Trim();
        var wait = Stopwatch.StartNew();
        while (!string.Equals(_displayedQuery, expected, StringComparison.Ordinal) && wait.ElapsedMilliseconds < 2100)
            await Task.Delay(15);
    }

    internal IReadOnlyList<VaultListRow> VisibleRowsForTest => _rows;
    internal string StatusForTest => StatusLine.Text;
}

public sealed class VaultListRow
{
    internal VaultListRow(VaultDownloadEntry item)
    {
        Entry = item;
        FullPath = item.FullPath;
        Name = Path.GetFileName(item.FullPath);
        SourcePage = item.SourcePageUri;
        Project = item.Organization;
        Type = item.FileType == VaultFileType.Unknown ? "Other" : item.FileType.ToString();
        Website = SourcePage?.Host ?? "";
        Details = string.Join("  •  ", new[] { Type, Project,
            Website.Length > 0 ? Website : "Source unavailable", item.DownloadedUtc.ToLocalTime().ToString("g") });
    }

    internal VaultDownloadEntry Entry { get; }
    internal string FullPath { get; }
    internal Uri? SourcePage { get; }
    internal string Project { get; }
    internal string Type { get; }
    internal string Website { get; }
    public string Name { get; }
    public string Details { get; }
    public bool HasSource => SourcePage is not null;
}
