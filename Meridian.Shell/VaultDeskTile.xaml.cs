using Meridian.Core.Data;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;

namespace Meridian.Shell;

public sealed partial class VaultDeskTile : UserControl
{
    private VaultDeskTileModel? _model;
    private VaultDeskTileModel? _draggingModel;
    private CancellationTokenSource? _visualRequest;

    public VaultDeskTile()
    {
        InitializeComponent();
        Loaded += (_, _) => Attach();
        Unloaded += (_, _) => Detach();
        DataContextChanged += (_, _) => { if (IsLoaded) Attach(); };
    }

    // The list template uses this same tile and its preview, drag and action
    // handlers; only the native arrangement of those elements changes.
    public bool IsListLayout
    {
        get => (bool)GetValue(IsListLayoutProperty);
        set => SetValue(IsListLayoutProperty, value);
    }

    public static readonly DependencyProperty IsListLayoutProperty =
        DependencyProperty.Register(nameof(IsListLayout), typeof(bool), typeof(VaultDeskTile),
            new PropertyMetadata(false, static (sender, args) =>
            {
                if (sender is VaultDeskTile tile && args.NewValue is true) tile.ApplyListLayout();
            }));

    private void ApplyListLayout()
    {
        FileTileSurface.ClearValue(FrameworkElement.WidthProperty);
        FileTileSurface.Height = 44;
        FileTileSurface.Margin = new Thickness(1);
        FileTileSurface.Padding = new Thickness(4, 3, 5, 3);
        TabSpotTarget.RowDefinitions.Clear();
        TabSpotTarget.ColumnDefinitions.Clear();
        TabSpotTarget.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });
        TabSpotTarget.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        TabSpotTarget.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        TabSpotTarget.ColumnSpacing = 6;
        Grid.SetRow(FileMetadata, 0);
        Grid.SetColumn(FileMetadata, 1);
        Grid.SetRow(FileActions, 0);
        Grid.SetColumn(FileActions, 2);
        FileMetadata.VerticalAlignment = VerticalAlignment.Center;
        FileActions.VerticalAlignment = VerticalAlignment.Center;
        FilePreviewSurface.CornerRadius = new CornerRadius(5);
        FallbackIcon.Width = 21;
        FallbackIcon.Height = 26;
        PreviewNote.Visibility = Visibility.Collapsed;
    }

    private void Attach()
    {
        Detach();
        if (DataContext is not VaultDeskTileModel model) return;
        _model = model;
        var item = model.Item;
        FileName.Text = Path.GetFileName(item.FullPath);
        ToolTipService.SetToolTip(FileName, FileName.Text);
        FileKind.Text = item.FileType is VaultFileType.Unknown ? "Other" : item.FileType.ToString();
        FallbackIcon.FileName = FileName.Text;
        var canPreview = VaultDeskMediaPreview.CanPreview(item);
        PreviewNote.Text = canPreview ? "Hover to preview" : FileKind.Text;
        PreviewButton.Visibility = canPreview ? Visibility.Visible : Visibility.Collapsed;
        SourceButton.IsEnabled = item.SourcePageUri is not null;
        var request = new CancellationTokenSource();
        _visualRequest = request;
        _ = DrawVisualAsync(model, request);
    }

    private async Task DrawVisualAsync(VaultDeskTileModel model, CancellationTokenSource request)
    {
        try
        {
            var visual = await VaultDeskVisuals.LoadAsync(model.Item, request.Token);
            if (!ReferenceEquals(_visualRequest, request) || !ReferenceEquals(_model, model) || request.IsCancellationRequested) return;
            if (visual.Artwork is not null)
            {
                Artwork.Source = visual.Artwork;
                Artwork.Visibility = Visibility.Visible;
                FallbackIcon.Visibility = Visibility.Collapsed;
            }

            if (visual.Swatches.Count > 0)
            {
                Swatches.ColumnDefinitions.Clear();
                Swatches.Children.Clear();
                for (var index = 0; index < Math.Min(visual.Swatches.Count, 8); index++)
                {
                    Swatches.ColumnDefinitions.Add(new ColumnDefinition());
                    var patch = new Border { Background = new SolidColorBrush(visual.Swatches[index]) };
                    Grid.SetColumn(patch, index);
                    Swatches.Children.Add(patch);
                }
                Swatches.Visibility = Visibility.Visible;
                FallbackIcon.Visibility = Visibility.Collapsed;
                FileKind.Text = "Palette";
            }
            if (visual.Note is { Length: > 0 } note && visual.Artwork is null && visual.Swatches.Count == 0)
                PreviewNote.Text = note;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) { Diagnostics.Log("Vault", $"Tile preview unavailable ({ex.GetType().Name})"); }
        finally
        {
            if (ReferenceEquals(_visualRequest, request)) _visualRequest = null;
            request.Dispose();
        }
    }

    private void Detach()
    {
        ContextFlyout?.Hide();
        _model?.Media.Leave(Media);
        _model = null;
        _visualRequest?.Cancel();
        _visualRequest = null;
        FallbackIcon.Visibility = Visibility.Visible;
        Artwork.Source = null;
        Artwork.Visibility = Visibility.Collapsed;
        Swatches.Visibility = Visibility.Collapsed;
        Swatches.Children.Clear();
    }

    private void OnPreviewEnter(object sender, PointerRoutedEventArgs e)
    {
        if (_model is { } model) _ = model.Media.EnterAsync(model.Item, Media);
    }

    private void OnPreviewExit(object sender, PointerRoutedEventArgs e) => _model?.Media.Leave(Media);

    private async void OnPreviewClick(object sender, RoutedEventArgs e)
    {
        if (_model is { } model) await model.Media.EnterAsync(model.Item, Media);
    }

    private async void OnFileDragStarting(UIElement sender, DragStartingEventArgs args)
    {
        var deferral = args.GetDeferral();
        try
        {
            if (_model is not { } model) { args.Cancel = true; return; }
            if (!await VaultFileDrag.SetCopyFileAsync(args.Data, model.Item) ||
                !IsLoaded || !ReferenceEquals(_model, model) || !model.BeginFileDrag())
            {
                args.Cancel = true;
                model.FileDragUnavailable();
                return;
            }
            args.AllowedOperations = DataPackageOperation.Copy;
            _draggingModel = model;
        }
        catch (Exception ex)
        {
            args.Cancel = true;
            Diagnostics.Log("Vault", $"File drag could not start ({ex.GetType().Name})");
        }
        finally { deferral.Complete(); }
    }

    private void OnFileDropCompleted(UIElement sender, DropCompletedEventArgs args)
    {
        var model = _draggingModel;
        _draggingModel = null;
        model?.EndFileDrag(args.DropResult);
    }

    private void OnFileContextOpening(object sender, object e)
    {
        var item = _model?.Item;
        ContextPreview.IsEnabled = item is not null && VaultDeskMediaPreview.CanPreview(item);
        ContextReveal.IsEnabled = item is not null;
        ContextSource.IsEnabled = item?.SourcePageUri is not null;
        ContextDelete.IsEnabled = item is not null;
        if (sender is MenuFlyout menu)
            _model?.ConfigureMenu?.Invoke(menu, 3, item is null ? null : new FindingsTarget(item, null));
    }
    private void OnRevealClick(object sender, RoutedEventArgs e)
    {
        if (_model is { } model) model.Reveal(model.Item.FullPath);
    }

    private void OnSourceClick(object sender, RoutedEventArgs e)
    {
        if (_model is { Item.SourcePageUri: { } uri } model) model.OpenSource(uri);
    }
}
