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
    private readonly ObservableCollection<VaultDeskProjectCard> _projectTiles = new();
    private bool _creatingFolder;
    private VaultFileType? _fileType;
    private bool _useListLayout;
    private bool _presentedProjects = true;
    private VaultFileSort _projectSort = VaultFileSort.NameAscending;
    private VaultFileSort _fileSort = VaultFileSort.Newest;
    private bool? _sortShowsProjects;
    private bool _settingSortControl;

    internal static ComboBoxItem SortChoice(VaultFileSort order) => new()
    {
        Tag = order,
        Content = order switch
        {
            VaultFileSort.NameAscending => "Name A–Z",
            VaultFileSort.NameDescending => "Name Z–A",
            VaultFileSort.Oldest => "Date: oldest",
            _ => "Date: newest"
        }
    };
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
        ProjectGrid.ItemsSource = _projectTiles;
        FolderSidebar.ItemsSource = _projects;
        FileGrid.ItemsSource = _files;
        ProjectList.ItemsSource = _projectTiles;
        FileList.ItemsSource = _files;
        ProjectGrid.ContainerContentChanging += OnDeskCardPrepared;
        FileGrid.ContainerContentChanging += OnDeskCardPrepared;
        SetSortChoices(showingProjects: true);
        FindingsDeskSort.SelectionChanged += OnDeskSortChanged;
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
        if (showFolders) { _project = null; _fileType = null; TypeRail.SelectedIndex = 0; }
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
        (VaultRail.Visibility == Visibility.Visible ? (Control)TypeRail : OpenRailButton).Focus(FocusState.Programmatic);

    private void OnRailToggleClick(object sender, RoutedEventArgs e)
    {
        var open = VaultRail.Visibility != Visibility.Visible;
        VaultRail.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        OpenRailButton.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
        RailColumn.Width = new GridLength(open ? 156 : 32);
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
    private void OnGridModeClick(object sender, RoutedEventArgs e) => SetDeskLayout(useList: false);
    private void OnListModeClick(object sender, RoutedEventArgs e) => SetDeskLayout(useList: true);

    private void SetDeskLayout(bool useList)
    {
        // Keep the inline controls mutually exclusive even when the selected
        // toggle is pressed again. Do not reload, change filter or switch folders.
        VaultGridModeButton.IsChecked = !useList;
        VaultListModeButton.IsChecked = useList;
        if (_draggingFile || _useListLayout == useList)
        {
            VaultGridModeButton.IsChecked = !_useListLayout;
            VaultListModeButton.IsChecked = _useListLayout;
            return;
        }
        _media.Stop();
        _useListLayout = useList;
        PresentDeskLayout();
        PresentDeskMotion(VisibleDeskItems, 2);
    }

    private ListViewBase VisibleDeskItems => _presentedProjects
        ? (_useListLayout ? ProjectList : ProjectGrid)
        : (_useListLayout ? FileList : FileGrid);

    private void PresentDeskLayout()
    {
        var active = VisibleDeskItems;
        foreach (var surface in new ListViewBase[] { ProjectGrid, ProjectList, FileGrid, FileList })
            surface.Visibility = ReferenceEquals(surface, active) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SetSortChoices(bool showingProjects)
    {
        _settingSortControl = true;
        try
        {
            if (_sortShowsProjects != showingProjects)
            {
                FindingsDeskSort.Items.Clear();
                FindingsDeskSort.Items.Add(SortChoice(VaultFileSort.NameAscending));
                FindingsDeskSort.Items.Add(SortChoice(VaultFileSort.NameDescending));
                if (!showingProjects)
                {
                    FindingsDeskSort.Items.Add(SortChoice(VaultFileSort.Newest));
                    FindingsDeskSort.Items.Add(SortChoice(VaultFileSort.Oldest));
                }
                _sortShowsProjects = showingProjects;
            }

            var selected = showingProjects ? _projectSort : _fileSort;
            FindingsDeskSort.SelectedItem = FindingsDeskSort.Items.OfType<ComboBoxItem>().First(item => Equals(item.Tag, selected));
        }
        finally { _settingSortControl = false; }
    }

    private void OnDeskSortChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_settingSortControl || FindingsDeskSort.SelectedItem is not ComboBoxItem { Tag: VaultFileSort sort }) return;
        if (_draggingFile || _presentedProjects != (_project is null))
        {
            SetSortChoices(_presentedProjects);
            return;
        }

        _sortLoad = ChangeDeskSortAsync(sort);
    }

    private Task _sortLoad = Task.CompletedTask;
    private Task ChangeDeskSortAsync(VaultFileSort sort)
    {
        if (_presentedProjects) _projectSort = sort;
        else _fileSort = sort;
        return LoadAsync(append: false, motion: 2);
    }

    private void OnRecentMenuClick(object sender, RoutedEventArgs e) =>
        DispatcherQueue.TryEnqueue(() => RecentRequested?.Invoke(VaultActionsButton));

    private void OnRecentClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement anchor) RecentRequested?.Invoke(anchor);
    }

    private async void OnNewFolderClick(object sender, RoutedEventArgs e) => await CreateFolderAsync(NewFolderRequested);

    private void OnDeskBackgroundRightTapped(object sender, Microsoft.UI.Xaml.Input.RightTappedRoutedEventArgs e)
    {
        if (e.Handled || !_isOpen || _draggingFile || NewFolderRequested is null ||
            !IsDeskBackground(e.OriginalSource as DependencyObject) ||
            DeskCardPanel.Resources["DeskBackgroundMenu"] is not MenuFlyout menu) return;

        e.Handled = true;
        menu.ShowAt(DeskCardPanel, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { Position = e.GetPosition(DeskCardPanel) });
    }

    private bool IsDeskBackground(DependencyObject? source)
    {
        while (source is UIElement element)
        {
            if (ReferenceEquals(element, DeskCardPanel)) return true;
            if (element is VaultDeskTile or ListViewItem or GridViewItem or Button or
                Microsoft.UI.Xaml.Controls.Primitives.ScrollBar) return false;
            source = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(element);
        }
        return false;
    }

    private async void OnDeskKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Handled || !_isOpen || NewFolderRequested is null || e.Key != Windows.System.VirtualKey.N ||
            !KeyHeld(Windows.System.VirtualKey.Control) || !KeyHeld(Windows.System.VirtualKey.Shift) ||
            KeyHeld(Windows.System.VirtualKey.Menu) ||
            e.OriginalSource is TextBox or PasswordBox or RichEditBox) return;
        e.Handled = true;
        if (!e.KeyStatus.WasKeyDown) await CreateFolderAsync(NewFolderRequested);

        static bool KeyHeld(Windows.System.VirtualKey key) =>
            (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key) &
             Windows.UI.Core.CoreVirtualKeyStates.Down) != 0;
    }

    private async Task CreateFolderAsync(Func<Task<VaultProject?>>? create)
    {
        if (!_isOpen || _creatingFolder || _draggingFile || create is null) return;
        _creatingFolder = true;
        try
        {
            if (await create() is { } folder && _isOpen)
                await NavigateToFolderAsync(folder.Name);
        }
        catch (Exception ex)
        {
            if (_isOpen) Status.Text = "Could not create a folder. Try again.";
            Diagnostics.Log("Vault", $"Folder command unavailable ({ex.GetType().Name})");
        }
        finally { _creatingFolder = false; }
    }

    private Task NavigateToFolderAsync(string? name, bool clearFilter = false)
    {
        var changed = _project != name || (clearFilter && _fileType is not null);
        var backwards = name is null;
        _project = name;
        if (clearFilter) { _fileType = null; TypeRail.SelectedIndex = 0; }
        return LoadAsync(append: false, motion: changed ? (backwards ? -1 : 1) : 0);
    }

    private void OnProjectsClick(object sender, RoutedEventArgs e) => _ = NavigateToFolderAsync(null);

    private async void OnProjectClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is VaultDeskProjectCard project)
            await NavigateToFolderAsync(project.Name);
    }

    private void OnFolderContextOpening(object sender, object e)
    {
        if (sender is not MenuFlyout menu || menu.Items.FirstOrDefault() is not MenuFlyoutItem open) return;
        var project = (menu.Target as FrameworkElement)?.DataContext as VaultDeskProjectCard;
        open.Tag = project;
        open.IsEnabled = _isOpen && !_draggingFile && project is not null;
    }

    private async void OnOpenFolderContextClick(object sender, RoutedEventArgs e)
    {
        if (_isOpen && !_draggingFile && sender is MenuFlyoutItem { Tag: VaultDeskProjectCard project } &&
            _projectTiles.Contains(project))
            await NavigateToFolderAsync(project.Name);
    }
    private void OnTypeClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is ListViewItem { Tag: string tag })
            _ = tag == "Desk" ? NavigateToFolderAsync(null, clearFilter: true) :
                Enum.TryParse<VaultFileType>(tag, out var type) ? SelectTypeAsync(type) : Task.CompletedTask;
    }

    private Task SelectTypeAsync(VaultFileType type)
    {
        if (_fileType == type) return Task.CompletedTask;
        _fileType = type;
        return LoadAsync(append: false, motion: 2);
    }

    private void OnMoreClick(object sender, RoutedEventArgs e)
    {
        if (_project is not null && _pending is null) _ = LoadAsync(append: true);
    }

    private void PresentDeskMotion(UIElement element, int motion)
    {
        if (MotionAllowed?.Invoke() != true || motion == 0) return;
        MotionTokens.RevealChromeOpacity(element, .84f, TimeSpan.FromMilliseconds(motion == 2 ? 140 : 190));
        if (motion == 2) return;
        try
        {
            Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.SetIsTranslationEnabled(element, true);
            var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(element);
            var compositor = visual.Compositor;
            var glide = compositor.CreateVector3KeyFrameAnimation();
            glide.Duration = TimeSpan.FromMilliseconds(190);
            glide.InsertKeyFrame(0, new System.Numerics.Vector3(10 * motion, 0, 0));
            glide.InsertKeyFrame(1, System.Numerics.Vector3.Zero,
                compositor.CreateCubicBezierEasingFunction(new(.22f, 1), new(.36f, 1)));
            visual.Properties.StopAnimation("Translation");
            visual.Properties.StartAnimation("Translation", glide);
        }
        catch { }
    }
    private async Task LoadAsync(bool append, int motion = 0)
    {
        if (!_isOpen || _draggingFile || _catalog is not { } catalog) return;
        _pending?.Cancel();
        var tokenSource = new CancellationTokenSource();
        _pending = tokenSource;
        var project = _project;
        var type = _fileType;
        var offset = append ? _offset : 0;
        var showingProjects = project is null;
        var folderOrder = _projectSort;
        var fileOrder = _fileSort;
        if (!append) _media.Stop();
        MoreButton.IsEnabled = false;

        try
        {
            // Keep the previous surface painted until the next one has its real data.
            // A newer folder or filter cancels this load before it can change the Desk.
            var next = await Task.Run(() =>
            {
                var cards = append ? null : ReadProjectCards(catalog, folderOrder);
                var counts = !append && showingProjects && type is { } fileType
                    ? catalog.CountDeskFilesByProject(fileType) : null;
                var files = project is not null
                    ? catalog.ReadDeskProject(project, PageSize + 1, offset, type, fileOrder)
                    : Array.Empty<VaultDownloadEntry>();
                return (Cards: cards, Counts: counts, Files: files);
            }, tokenSource.Token);
            if (!IsCurrent(tokenSource)) return;
            if (project is not null && next.Cards is { } available && !available.Any(card => card.Name == project))
            {
                await NavigateToFolderAsync(null);
                return;
            }

            _presentedProjects = showingProjects;
            SetSortChoices(showingProjects);
            PresentDeskLayout();
            ProjectsButton.IsEnabled = !showingProjects || type is not null;
            ProjectsButton.Visibility = showingProjects ? Visibility.Collapsed : Visibility.Visible;

            FolderSidebar.MaxHeight = showingProjects ? 0 : double.PositiveInfinity;
            FolderSidebar.IsHitTestVisible = !showingProjects;
            FolderSidebar.IsTabStop = !showingProjects;

            Section.Text = project ?? "Findings";
            if (!append && next.Cards is { } cards)
            {
                if (!_projects.SequenceEqual(cards))
                {
                    _projects.Clear();
                    foreach (var card in cards) _projects.Add(card);
                }
                FolderSidebar.SelectedItem = _projects.FirstOrDefault(card => card.Name == project);
                if (showingProjects)
                {
                    var desired = next.Counts is null
                        ? cards.ToArray()
                        : cards.Where(card => next.Counts.TryGetValue(card.Name, out var count) && count > 0)
                            .Select(card => card with { Count = next.Counts[card.Name] }).ToArray();
                    if (!_projectTiles.SequenceEqual(desired))
                    {
                        _projectTiles.Clear();
                        foreach (var card in desired) _projectTiles.Add(card);
                    }
                }
                _files.Clear();
            }
            DeleteFolderButton.IsEnabled = _projects.Any(card => card.Name == project && card.ProjectId is not null);

            if (showingProjects)
            {
                MoreButton.Visibility = Visibility.Collapsed;
                Status.Text = type is null ? "Everything you download lands here, sorted for you." :
                    _projectTiles.Count == 0 ? "No projects with matching files." : $"{TypeLabel(type.Value)} in your projects.";
            }
            else
            {
                var existing = new HashSet<string>(_files.Select(tile => tile.Item.FullPath), StringComparer.OrdinalIgnoreCase);
                foreach (var item in next.Files.Take(PageSize))
                    if (existing.Add(item.FullPath)) _files.Add(new VaultDeskTileModel(item, _media, Reveal, OpenSource,
                        BeginFileDrag, EndFileDrag, ShowFileDragUnavailable, RunTileDeleteAsync));
                _offset = offset + Math.Min(next.Files.Count, PageSize);
                MoreButton.Visibility = next.Files.Count > PageSize ? Visibility.Visible : Visibility.Collapsed;
                Status.Text = _files.Count == 0 ? (type is null ? "No files in this project yet." : "No files match this type.") : "";
                if (!append && _files.Count > 0) VisibleDeskItems.ScrollIntoView(_files[0]);
            }
            if (!append) PresentDeskMotion(VisibleDeskItems, motion);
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

    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<FrameworkElement, object> _cardFeedback = new();

    private void OnDeskCardPrepared(ListViewBase sender, ContainerContentChangingEventArgs e)
    {
        var card = e.ItemContainer;
        if (card is null) return;
        if (_cardFeedback.TryGetValue(card, out _))
        {
            if (e.InRecycleQueue) ApplyCardMotion(card, 0, 1, animate: false);
            return;
        }
        if (e.InRecycleQueue) return;
        _cardFeedback.Add(card, new object());
        card.PointerEntered += (_, args) =>
        {
            if (args.Pointer.PointerDeviceType.ToString() == "Mouse" && !_draggingFile)
                ApplyCardMotion(card, -2, 1, animate: true);
        };
        card.AddHandler(UIElement.PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, args) =>
        {
            if (args.GetCurrentPoint(card).Properties.IsLeftButtonPressed && !_draggingFile)
                ApplyCardMotion(card, 0, .985f, animate: true);
        }), true);
        card.AddHandler(UIElement.PointerReleasedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, _) =>
            ApplyCardMotion(card, 0, 1, animate: true)), true);
        card.PointerCanceled += (_, _) => ApplyCardMotion(card, 0, 1, animate: true);
        card.PointerCaptureLost += (_, _) => ApplyCardMotion(card, 0, 1, animate: true);
        card.PointerExited += (_, _) => ApplyCardMotion(card, 0, 1, animate: true);
    }

    private void ApplyCardMotion(FrameworkElement card, float y, float scale, bool animate)
    {
        try
        {
            Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.SetIsTranslationEnabled(card, true);
            var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(card);
            if (!animate || MotionAllowed?.Invoke() != true)
            {
                visual.Properties.StopAnimation("Translation");
                visual.StopAnimation("Scale");
                visual.Properties.InsertVector3("Translation", System.Numerics.Vector3.Zero);
                visual.Scale = System.Numerics.Vector3.One;
                return;
            }
            visual.CenterPoint = new((float)card.ActualWidth / 2, (float)card.ActualHeight / 2, 0);
            var compositor = visual.Compositor;
            var move = compositor.CreateVector3KeyFrameAnimation();
            var shrink = compositor.CreateVector3KeyFrameAnimation();
            var ease = compositor.CreateCubicBezierEasingFunction(new(.22f, 1), new(.36f, 1));
            foreach (var effect in new[] { move, shrink })
            {
                effect.Duration = TimeSpan.FromMilliseconds(145);
                effect.InsertExpressionKeyFrame(0, "this.StartingValue");
            }
            move.InsertKeyFrame(1, new(0, y, 0), ease);
            shrink.InsertKeyFrame(1, new(scale, scale, 1), ease);
            visual.Properties.StartAnimation("Translation", move);
            visual.StartAnimation("Scale", shrink);
        }
        catch { /* The Desk remains usable without composition feedback. */ }
    }

    internal async Task<bool> CaptureReferenceDeskForTestAsync(string path)
    {
        await NavigateToFolderAsync(null, clearFilter: true);
        await Task.Delay(350);
        UpdateLayout();
        if (ActualWidth < 1 || ActualHeight < 1) return false;
        var bitmap = new Microsoft.UI.Xaml.Media.Imaging.RenderTargetBitmap();
        var width = (int)Math.Min(1044, ActualWidth);
        var height = Math.Max(1, (int)Math.Round(ActualHeight * width / ActualWidth));
        await bitmap.RenderAsync(this, width, height);
        var data = await bitmap.GetPixelsAsync();
        var pixels = new byte[(int)data.Length];
        using (var pixelsReader = Windows.Storage.Streams.DataReader.FromBuffer(data))
            pixelsReader.ReadBytes(pixels);
        using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        var encoder = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(
            Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8,
            Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied,
            (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, pixels);
        await encoder.FlushAsync();
        stream.Seek(0);
        using var reader = new Windows.Storage.Streams.DataReader(stream.GetInputStreamAt(0));
        await reader.LoadAsync((uint)stream.Size);
        var png = new byte[(int)stream.Size];
        reader.ReadBytes(png);
        await File.WriteAllBytesAsync(path, png);
        return png.Length > 1000;
    }


    internal async Task<bool> VerifyVaultReferenceDeskForTestAsync()
    {
        await NavigateToFolderAsync(null);
        if (_catalog is not { } catalog) return false;
        var realProjectsOnly = _projectTiles.SequenceEqual(_projects);
        var requests = 0;
        var first = new TaskCompletionSource<VaultProject?>();
        Task<VaultProject?> Request()
        {
            requests++;
            return first.Task;
        }

        var create = CreateFolderAsync(Request);
        await CreateFolderAsync(Request); // A second command must not open a second dialog.
        first.SetResult(null); // Cancel the fake dialog; no folder or file is created.
        await create;
        var menuRegistered = NewFolderButton.Text == "New Folder" &&
            DeskCardPanel.Resources["DeskBackgroundMenu"] is MenuFlyout { Items.Count: 1 } context &&
            context.Items[0] is MenuFlyoutItem { Text: "New Folder" };
        await SelectTypeAsync(VaultFileType.Image);
        var counts = catalog.CountDeskFilesByProject(VaultFileType.Image);
        var narrowed = _projectTiles.Count == counts.Count &&
            _projectTiles.All(tile => counts.TryGetValue(tile.Name, out var count) && count == tile.Count);
        var filtered = _fileType == VaultFileType.Image && ProjectGrid.Visibility == Visibility.Visible && narrowed;
        if (_projectTiles.FirstOrDefault() is { } project)
        {
            var expected = catalog.ReadDeskProject(project.Name, PageSize, 0, VaultFileType.Image);
            await NavigateToFolderAsync(project.Name);
            filtered = filtered && FileGrid.Visibility == Visibility.Visible &&
                _files.Select(x => x.Item.FullPath).SequenceEqual(expected.Select(x => x.FullPath));
        }
        await NavigateToFolderAsync(null, clearFilter: true);
        return realProjectsOnly && requests == 1 && menuRegistered && filtered && ProjectGrid.Visibility == Visibility.Visible;
    }
    internal async Task<bool> VerifyVaultLayoutModesForTestAsync(string projectName)
    {
        var wasList = _useListLayout;
        var original = _project;
        var type = _fileType;
        try
        {
            await NavigateToFolderAsync(null);
            OnListModeClick(VaultListModeButton, new RoutedEventArgs());
            var folders = ProjectList.Visibility == Visibility.Visible && ProjectGrid.Visibility == Visibility.Collapsed &&
                VaultListModeButton.IsChecked == true && VaultGridModeButton.IsChecked == false &&
                ReferenceEquals(ProjectGrid.ItemsSource, ProjectList.ItemsSource);
            await NavigateToFolderAsync(projectName);
            var project = _project;
            var saved = _files.ToArray();
            var list = FileList.Visibility == Visibility.Visible && FileGrid.Visibility == Visibility.Collapsed &&
                ReferenceEquals(FileGrid.ItemsSource, FileList.ItemsSource);
            OnGridModeClick(VaultGridModeButton, new RoutedEventArgs());
            return folders && list && project == projectName && _project == project &&
                FileGrid.Visibility == Visibility.Visible && FileList.Visibility == Visibility.Collapsed &&
                VaultGridModeButton.IsChecked == true && VaultListModeButton.IsChecked == false &&
                _fileType == type && _files.SequenceEqual(saved);
        }
        finally
        {
            SetDeskLayout(wasList);
            await NavigateToFolderAsync(original);
        }
    }

    internal async Task<bool> VerifyFindingsSortingForTestAsync(string projectName)
    {
        var original = _project;
        var filter = _fileType;
        var projectSort = _projectSort;
        var fileSort = _fileSort;
        var layout = _useListLayout;
        var catalog = _catalog;
        if (!_isOpen || catalog is null) return false;

        async Task SelectAsync(VaultFileSort order)
        {
            FindingsDeskSort.SelectedItem = FindingsDeskSort.Items.OfType<ComboBoxItem>().First(item => Equals(item.Tag, order));
            await _sortLoad;
        }

        try
        {
            await NavigateToFolderAsync(null);
            await SelectAsync(VaultFileSort.NameDescending);
            var allNames = _projects.Skip(1).Select(card => card.Name).ToArray();
            var foldersSorted = _projects.FirstOrDefault()?.Name == "Unsorted" &&
                allNames.SequenceEqual(allNames.OrderByDescending(name => name, StringComparer.OrdinalIgnoreCase)) &&
                FindingsDeskSort.SelectedItem is ComboBoxItem { Content: "Name Z–A" };

            await NavigateToFolderAsync(projectName);
            if (_project != projectName) return false;
            await SelectAsync(VaultFileSort.NameAscending);
            var expected = catalog.ReadDeskProject(projectName, PageSize, 0, filter, VaultFileSort.NameAscending);
            var byName = _files.Select(tile => tile.Item.FullPath).SequenceEqual(expected.Select(item => item.FullPath));
            await SelectAsync(VaultFileSort.Oldest);
            var byDate = _files.Select(tile => tile.Item.DownloadedUtc).ToArray();
            return foldersSorted && byName && byDate.SequenceEqual(byDate.Order()) &&
                _project == projectName && _fileType == filter && _useListLayout == layout &&
                FindingsDeskSort.SelectedItem is ComboBoxItem { Content: "Date: oldest" };
        }
        finally
        {
            _projectSort = projectSort;
            _fileSort = fileSort;
            await NavigateToFolderAsync(original);
        }
    }

    private static string TypeLabel(VaultFileType type) => type switch
    {
        VaultFileType.Image => "Images",
        VaultFileType.Font => "Fonts",
        _ => type.ToString()
    };

    private bool IsCurrent(CancellationTokenSource source) =>
        _isOpen && ReferenceEquals(_pending, source) && !source.IsCancellationRequested;

    private static IReadOnlyList<VaultDeskProjectCard> ReadProjectCards(VaultDownloadCatalog catalog, VaultFileSort sort)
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
        var sorted = sort == VaultFileSort.NameDescending
            ? cards.Skip(1).OrderByDescending(card => card.Name, StringComparer.OrdinalIgnoreCase)
            : cards.Skip(1).OrderBy(card => card.Name, StringComparer.OrdinalIgnoreCase);
        return sorted.Prepend(cards[0]).ToArray();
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
