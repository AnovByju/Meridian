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

    private void Attach()
    {
        Detach();
        if (DataContext is not VaultDeskTileModel model) return;
        _model = model;
        var item = model.Item;
        FileName.Text = Path.GetFileName(item.FullPath);
        ToolTipService.SetToolTip(FileName, FileName.Text);
        FileKind.Text = item.FileType is VaultFileType.Unknown ? "Other" : item.FileType.ToString();
        FallbackIcon.Glyph = item.FileType switch
        {
            VaultFileType.Image => "\uEB9F",
            VaultFileType.Video => "\uE714",
            VaultFileType.Audio => "\uE8D6",
            VaultFileType.Font => "\uE8D2",
            VaultFileType.Code => "\uE943",
            _ => "\uE8A5"
        };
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
        _model?.Media.Leave(Media);
        _model = null;
        _visualRequest?.Cancel();
        _visualRequest = null;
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

    private void OnRevealClick(object sender, RoutedEventArgs e)
    {
        if (_model is { } model) model.Reveal(model.Item.FullPath);
    }

    private void OnSourceClick(object sender, RoutedEventArgs e)
    {
        if (_model is { Item.SourcePageUri: { } uri } model) model.OpenSource(uri);
    }
}
