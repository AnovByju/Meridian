using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Meridian.Shell;

/// <summary>A decorative, packaged file icon; adjacent controls retain the file's accessible name.</summary>
public sealed class MeridianFileIcon : UserControl
{
    private const string IconAssetUri = "ms-appx:///Assets/FileIcons/";
    private readonly Image _image = new() { Stretch = Stretch.Uniform, IsHitTestVisible = false };
    private static readonly Lazy<IReadOnlyDictionary<string, string>> Map = new(ReadMap);
    internal bool IsDecodedForTest { get; private set; }

    public static readonly DependencyProperty FileNameProperty = DependencyProperty.Register(
        nameof(FileName), typeof(string), typeof(MeridianFileIcon),
        new PropertyMetadata("", (sender, _) => ((MeridianFileIcon)sender).Refresh()));

    public string FileName
    {
        get => (string?)GetValue(FileNameProperty) ?? "";
        set => SetValue(FileNameProperty, value);
    }

    public MeridianFileIcon()
    {
        IsHitTestVisible = false;
        IsTabStop = false;
        AutomationProperties.SetAccessibilityView(this, AccessibilityView.Raw);
        _image.ImageOpened += (_, _) => IsDecodedForTest = true;
        Content = _image;
        Refresh();
    }

    private void Refresh()
    {
        IsDecodedForTest = false;
        var stem = ResolveStem(FileName);
        var svg = new SvgImageSource();
        svg.OpenFailed += (_, _) =>
        {
            // Recycled containers may have selected another file before decode completed.
            if (ReferenceEquals(_image.Source, svg))
                _image.Source = new BitmapImage(new Uri(IconAssetUri + "png-2x/" + stem + ".png"));
        };
        _image.Source = svg;
        svg.UriSource = new Uri(IconAssetUri + "svg/" + stem + ".svg");
    }

    internal static string ResolveStem(string? fileName)
    {
        var extension = Path.GetExtension(fileName);
        return extension is { Length: > 1 } && Map.Value.TryGetValue(extension[1..], out var stem)
            ? stem : "file";
    }

    private static IReadOnlyDictionary<string, string> ReadMap()
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var stream = typeof(MeridianFileIcon).Assembly.GetManifestResourceStream("Meridian.FileIcons.IconMap");
            if (stream is null) return result;
            using var document = JsonDocument.Parse(stream);
            foreach (var entry in document.RootElement.GetProperty("icons").EnumerateObject())
            {
                var path = entry.Value.GetString();
                if (path is null || !path.StartsWith("svg/", StringComparison.Ordinal) ||
                    !path.EndsWith(".svg", StringComparison.Ordinal)) continue;
                var stem = path[4..^4];
                if (stem.Length > 0 && stem.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-'))
                    result[entry.Name] = stem;
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException or KeyNotFoundException)
        {
            Diagnostics.Log("Vault", $"File icon map unavailable ({ex.GetType().Name})");
        }
        return result;
    }
}