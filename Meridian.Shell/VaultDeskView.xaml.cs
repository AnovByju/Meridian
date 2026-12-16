using System.Collections.ObjectModel;
using System.Diagnostics;
using Meridian.Core.Data;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace Meridian.Shell;

public sealed partial class VaultDeskView : UserControl
{
    private const int PageSize = 60;
    private readonly ObservableCollection<VaultDeskProjectCard> _projects = new();
    private readonly ObservableCollection<VaultDeskTileModel> _files = new();
    private readonly VaultDeskMediaPreview _media = new();
    private VaultDownloadCatalog? _catalog;
    private CancellationTokenSource? _pending;
    private string? _project;
    private int _offset;
    private bool _isOpen;
    private bool _draggingFile;
    private bool _refreshAfterDrag;

    public VaultDeskView()
    {
        InitializeComponent();
        ProjectGrid.ItemsSource = _projects;
        FolderSidebar.ItemsSource = _projects;
        FileGrid.ItemsSource = _files;
    }

    internal event Action? CloseRequested;
    internal event Action? ListRequested;
    internal event Func<Task<VaultProject?>>? NewFolderRequested;
    internal event Action<FrameworkElement>? RecentRequested;
    internal event Action<Uri>? SourceRequested;
    internal Func<bool>? MotionAllowed { get; set; }
    internal event Func<bool>? FileDragStarted;
    internal event Action<DataPackageOperation>? FileDragFinished;

    internal Task ShowAsync(VaultDownloadCatalog catalog, bool showFolders)
    {
        _isOpen = true;
        _catalog = catalog;
        if (showFolders) _project = null;
        return RefreshAsync();
    }

    internal void Hide()
    {
        _isOpen = false;
        EndFileDrag(DataPackageOperation.None);
        _pending?.Cancel();
        _media.Stop();
    }

    internal void FocusDesk() =>
        (VaultRail.Visibility == Visibility.Visible ? NewFolderButton : OpenRailButton).Focus(FocusState.Programmatic);

    private void OnRailToggleClick(object sender, RoutedEventArgs e)
    {
        var open = VaultRail.Visibility != Visibility.Visible;
        VaultRail.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        OpenRailButton.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
        RailColumn.Width = new GridLength(open ? 184 : 32);
        var target = open ? CloseRailButton : OpenRailButton;
        target.Focus(FocusState.Programmatic);
        if (open && MotionAllowed?.Invoke() == true)
            MotionTokens.RevealChromeOpacity(VaultRail, .86f, TimeSpan.FromMilliseconds(155));
    }

    internal bool VerifyNativeVaultSidebarForTest()
    {
        var project = _project;
        var initiallyOpen = VaultRail.Visibility == Visibility.Visible;
        if (!initiallyOpen) OnRailToggleClick(OpenRailButton, new RoutedEventArgs());
        OnRailToggleClick(CloseRailButton, new RoutedEventArgs());
        var closed = VaultRail.Visibility == Visibility.Collapsed && OpenRailButton.Visibility == Visibility.Visible;
        OnRailToggleClick(OpenRailButton, new RoutedEventArgs());
        var reopened = VaultRail.Visibility == Visibility.Visible && OpenRailButton.Visibility == Visibility.Collapsed;
        if (!initiallyOpen) OnRailToggleClick(CloseRailButton, new RoutedEventArgs());
        return closed && reopened && _project == project;
    }

    internal Task RefreshAsync()
    {
        if (!_draggingFile) return LoadAsync(append: false);
        _refreshAfterDrag = true;
        return Task.CompletedTask;
    }

    private bool BeginFileDrag()
    {
        if (!_isOpen || _draggingFile || FileDragStarted?.Invoke() != true) return false;
        _draggingFile = true;
        _pending?.Cancel();
        _media.Stop();
        return true;
    }

    private void EndFileDrag(DataPackageOperation result)
    {
        if (!_draggingFile) return;
        _draggingFile = false;
        var refresh = _refreshAfterDrag;
        _refreshAfterDrag = false;
        FileDragFinished?.Invoke(result);
        if (refresh && _isOpen) _ = RefreshAsync();
    }

    private void ShowFileDragUnavailable()
    {
        if (_isOpen) Status.Text = "This file is not available to drag.";
    }

    private void OnDoneClick(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();
    private void OnListClick(object sender, RoutedEventArgs e) => ListRequested?.Invoke();

    private void OnRecentClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement anchor) RecentRequested?.Invoke(anchor);
    }

    private async void OnNewFolderClick(object sender, RoutedEventArgs e)
    {
        if (NewFolderRequested is { } create && await create() is { } folder && _isOpen)
            await NavigateToFolderAsync(folder.Name);
    }

    private Task NavigateToFolderAsync(string? name)
    {
        _project = name;
        return LoadAsync(append: false);
    }

    private void OnProjectsClick(object sender, RoutedEventArgs e)
    {
        _ = NavigateToFolderAsync(null);
    }

    private void OnProjectClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not VaultDeskProjectCard project) return;
        _ = NavigateToFolderAsync(project.Name);
    }

    private void OnMoreClick(object sender, RoutedEventArgs e)
    {
        if (_project is not null && _pending is null) _ = LoadAsync(append: true);
    }

    private async Task LoadAsync(bool append)
    {
        if (!_isOpen || _draggingFile || _catalog is not { } catalog) return;
        _pending?.Cancel();
        var tokenSource = new CancellationTokenSource();
        _pending = tokenSource;
        var project = _project;
        var offset = append ? _offset : 0;
        if (!append)
        {
            _media.Stop();
            _files.Clear();
            MoreButton.Visibility = Visibility.Collapsed;
        }

        var showingProjects = project is null;
        var switchSurface = ProjectGrid.Visibility == Visibility.Visible != showingProjects;
        ProjectGrid.Visibility = showingProjects ? Visibility.Visible : Visibility.Collapsed;
        FileGrid.Visibility = showingProjects ? Visibility.Collapsed : Visibility.Visible;
        ProjectsButton.IsEnabled = !showingProjects;
        DeleteFolderButton.IsEnabled = false;
        FolderSidebar.SelectedItem = _projects.FirstOrDefault(card => card.Name == project);
        if (switchSurface && MotionAllowed?.Invoke() == true)
            MotionTokens.RevealChromeOpacity(showingProjects ? ProjectGrid : FileGrid, .88f, TimeSpan.FromMilliseconds(138));
        Section.Text = project ?? "Projects";
        MoreButton.IsEnabled = false;
        Status.Text = showingProjects ? "Choose a project to see its files." : "Loading project...";
        try
        {
            if (!append)
            {
                var cards = await Task.Run(() => ReadProjectCards(catalog), tokenSource.Token);
                if (!IsCurrent(tokenSource)) return;
                if (!_projects.SequenceEqual(cards))
                {
                    _projects.Clear();
                    foreach (var card in cards) _projects.Add(card);
                }
                var selected = _projects.FirstOrDefault(card => card.Name == project);
                FolderSidebar.SelectedItem = selected;
                DeleteFolderButton.IsEnabled = selected?.ProjectId is not null;
                if (project is not null && selected is null)
                {
                    await NavigateToFolderAsync(null);
                    return;
                }
            }
            else
            {
                DeleteFolderButton.IsEnabled = _projects.Any(card => card.Name == project && card.ProjectId is not null);
            }

            if (project is not null)
            {
                var results = await Task.Run(() => catalog.ReadDeskProject(project, PageSize + 1, offset), tokenSource.Token);
                if (!IsCurrent(tokenSource)) return;
                var existing = new HashSet<string>(_files.Select(tile => tile.Item.FullPath), StringComparer.OrdinalIgnoreCase);
                foreach (var item in results.Take(PageSize))
                    if (existing.Add(item.FullPath)) _files.Add(new VaultDeskTileModel(item, _media, Reveal, OpenSource,
                        BeginFileDrag, EndFileDrag, ShowFileDragUnavailable, RunTileDeleteAsync));
                _offset = offset + Math.Min(results.Count, PageSize);
                var more = results.Count > PageSize;
                MoreButton.Visibility = more ? Visibility.Visible : Visibility.Collapsed;
                Status.Text = _files.Count == 0 ? "No files in this project yet." :
                    $"{_files.Count} {(_files.Count == 1 ? "file" : "files")}{(more ? " shown" : "")}  ·  Drag a preview to an app or to the page below.";
                if (!append && _files.Count > 0) FileGrid.ScrollIntoView(_files[0]);
            }
        }
        catch (OperationCanceledException) when (tokenSource.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!IsCurrent(tokenSource)) return;
            Status.Text = "Could not load the Desk. Close it and try again.";
            Diagnostics.Log("Vault", $"Desk unavailable ({ex.GetType().Name})");
        }
        finally
        {
            if (ReferenceEquals(_pending, tokenSource))
            {
                _pending = null;
                MoreButton.IsEnabled = true;
            }
            tokenSource.Dispose();
        }
    }

    private bool IsCurrent(CancellationTokenSource source) =>
        _isOpen && ReferenceEquals(_pending, source) && !source.IsCancellationRequested;

    private static IReadOnlyList<VaultDeskProjectCard> ReadProjectCards(VaultDownloadCatalog catalog)
    {
        var counts = catalog.CountDeskFilesByProject();
        var active = catalog.GetActiveProject();
        var cards = new List<VaultDeskProjectCard>
        {
            new("Unsorted", counts.GetValueOrDefault("Unsorted"), active is null)
        };
        foreach (var project in catalog.ReadProjects())
            cards.Add(new VaultDeskProjectCard(project.Name, counts.GetValueOrDefault(project.Name), active?.Id == project.Id, ProjectId: project.Id));

        // If an earlier version recorded a project label without a project row,
        // its files remain reachable without guessing or changing their paths.
        var known = new HashSet<string>(cards.Select(card => card.Name), StringComparer.OrdinalIgnoreCase);
        foreach (var entry in counts.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
            if (known.Add(entry.Key)) cards.Add(new VaultDeskProjectCard(entry.Key, entry.Value, false));
        return cards;
    }

    private void Reveal(string path)
    {
        if (!File.Exists(path))
        {
            Status.Text = "This file is no longer at its saved location.";
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Status.Text = "Could not show this file in Explorer.";
            Diagnostics.Log("Vault", $"Desk reveal unavailable ({ex.GetType().Name})");
        }
    }

    private void OpenSource(Uri uri)
    {
        if (uri.Scheme is "http" or "https") SourceRequested?.Invoke(uri);
    }

    internal IReadOnlyList<VaultDeskProjectCard> ProjectsForTest => _projects;
    internal IReadOnlyList<VaultDeskTileModel> FilesForTest => _files;
    internal Task OpenProjectForTestAsync(string name) => NavigateToFolderAsync(name);
    internal Task BackToFoldersForTestAsync() => NavigateToFolderAsync(null);
    internal bool FolderNavigationForTest(string? name, bool canDelete) =>
        FolderSidebar.Visibility == Visibility.Visible &&
        (FolderSidebar.SelectedItem as VaultDeskProjectCard)?.Name == name &&
        ProjectsButton.IsEnabled == (name is not null) &&
        DeleteFolderButton.IsEnabled == canDelete &&
        NewFolderButton.IsEnabled;
}

public sealed record VaultDeskProjectCard(string Name, int Count, bool IsActive, string? ProjectId = null)
{
    public string Details => $"{Count} {(Count == 1 ? "file" : "files")}{(IsActive ? "  ·  Active" : "")}";
}

internal sealed record VaultDeskTileModel(VaultDownloadEntry Item, VaultDeskMediaPreview Media,
    Action<string> Reveal, Action<Uri> OpenSource, Func<bool> BeginFileDrag,
    Action<DataPackageOperation> EndFileDrag, Action FileDragUnavailable, Func<VaultDownloadEntry, Task> Delete);
