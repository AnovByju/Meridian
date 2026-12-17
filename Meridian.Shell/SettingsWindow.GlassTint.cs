using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;

namespace Meridian.Shell;

public sealed partial class SettingsWindow
{
    private const string GlassTintSetting = "glass_tint";
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _glassTintSaveTimer;
    private int? _pendingGlassTint;

    private void QueueGlassTintSave(int tint)
    {
        _pendingGlassTint = tint;
        if (_glassTintSaveTimer is null)
        {
            _glassTintSaveTimer = DispatcherQueue.CreateTimer();
            _glassTintSaveTimer.IsRepeating = false;
            _glassTintSaveTimer.Interval = TimeSpan.FromMilliseconds(160);
            _glassTintSaveTimer.Tick += (_, _) => SavePendingGlassTint();
            Closed += (_, _) => SavePendingGlassTint();
        }
        _glassTintSaveTimer.Stop();
        _glassTintSaveTimer.Start();
    }

    private void SavePendingGlassTint()
    {
        _glassTintSaveTimer?.Stop();
        if (_pendingGlassTint is not int tint) return;
        _pendingGlassTint = null;
        _main.Store.SetSetting(GlassTintSetting, tint.ToString(CultureInfo.InvariantCulture));
    }

    private void AddGlassTintSetting()
    {
        var label = new TextBlock { Text = "Glass tint", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
        var slider = new Slider
        {
            Name = "SettingsGlassTintSlider", Minimum = 0, Maximum = 100, StepFrequency = 1,
            SmallChange = 1, LargeChange = 10, HorizontalAlignment = HorizontalAlignment.Stretch,
            SnapsTo = SliderSnapsTo.StepValues, IsThumbToolTipEnabled = true,
            IsTabStop = true, Value = ReadGlassTint()
        };
        AutomationProperties.SetName(slider, "Glass tint");
        AutomationProperties.SetLabeledBy(slider, label);
        AutomationProperties.SetHelpText(slider, "Adjusts Settings, sidebar, and pop-ups as you move the slider. Lower values are clearer; higher values are more tinted.");

        var valueLabel = new TextBlock { HorizontalAlignment = HorizontalAlignment.Right };
        AutomationProperties.SetAccessibilityView(valueLabel, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(label);
        Grid.SetColumn(valueLabel, 1);
        header.Children.Add(valueLabel);

        var endpoints = new Grid { ColumnSpacing = 8 };
        endpoints.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        endpoints.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        endpoints.Children.Add(new TextBlock { Text = "Clearer", FontSize = 11, TextWrapping = TextWrapping.Wrap });
        var more = new TextBlock { Text = "More tinted", FontSize = 11 };
        Grid.SetColumn(more, 1);
        endpoints.Children.Add(more);
        var help = new TextBlock
        {
            Text = "Adjusts the strength of the glass in Settings, the sidebar, and pop-ups. Windows accessibility settings still apply.",
            FontSize = 12, TextWrapping = TextWrapping.Wrap
        };
        var row = new StackPanel { Name = "SettingsGlassTintControl", Spacing = 4,
            MaxWidth = 380, HorizontalAlignment = HorizontalAlignment.Stretch };
        row.Children.Add(header);
        row.Children.Add(CreateSettingsGlassSlider(slider));
        row.Children.Add(endpoints);
        row.Children.Add(help);
        AddSettingsControl(row);

        void ShowValue(int tint)
        {
            valueLabel.Text = tint.ToString(CultureInfo.CurrentCulture) + "%";
            AutomationProperties.SetItemStatus(slider, valueLabel.Text);
        }

        ShowValue((int)slider.Value);
        slider.ValueChanged += (_, args) =>
        {
            var tint = Math.Clamp((int)Math.Round(args.NewValue), 0, 100);
            ShowValue(tint);
            if (tint == ReadGlassTint()) return;
            QueueGlassTintSave(tint);
            _main.ApplyGlassTintPreference(tint);
            ApplySettingsMaterials();
        };
    }

    private Grid CreateSettingsGlassSlider(Slider slider)
    {
        // Windows still owns input, range semantics and keyboard movement.
        // The glass track only paints; it never intercepts pointer input.
        var host = new Grid { Name = "SettingsGlassSliderHost", Height = 30 };
        var artwork = new Grid { Name = "SettingsGlassSliderArtwork", IsHitTestVisible = false };
        AutomationProperties.SetAccessibilityView(artwork, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        var track = new Border { Height = 8, Margin = new Thickness(10, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1) };
        var fill = new Border { Name = "SettingsGlassSliderFill", Height = 6, Margin = new Thickness(10, 0, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
            CornerRadius = new CornerRadius(3) };
        var lens = new Border { Name = "SettingsGlassSliderThumb", Width = 21, Height = 17,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
            CornerRadius = new CornerRadius(8.5), BorderThickness = new Thickness(1) };
        var focus = new Border { CornerRadius = new CornerRadius(9), BorderThickness = new Thickness(1), Visibility = Visibility.Collapsed };
        artwork.Children.Add(track);
        artwork.Children.Add(fill);
        artwork.Children.Add(lens);
        artwork.Children.Add(focus);
        host.Children.Add(artwork);
        host.Children.Add(slider);
        slider.MinHeight = 28;
        slider.VerticalAlignment = VerticalAlignment.Center;

        static LinearGradientBrush TopLight(Color top, Color bottom)
        {
            var brush = new LinearGradientBrush { StartPoint = new Point(.35, 0), EndPoint = new Point(.65, 1) };
            brush.GradientStops.Add(new GradientStop { Offset = 0, Color = top });
            brush.GradientStops.Add(new GradientStop { Offset = 1, Color = bottom });
            return brush;
        }

        void UpdatePosition()
        {
            var travel = Math.Max(0, host.ActualWidth - 21);
            var position = travel * Math.Clamp((slider.Value - slider.Minimum) / Math.Max(1, slider.Maximum - slider.Minimum), 0, 1);
            fill.Width = position;
            lens.Margin = new Thickness(position, 0, 0, 0);
            focus.Visibility = slider.FocusState == FocusState.Keyboard ? Visibility.Visible : Visibility.Collapsed;
        }

        void Repaint()
        {
            var glass = CanUseSettingsGlass;
            slider.Opacity = glass ? 0 : 1;
            artwork.Visibility = glass ? Visibility.Visible : Visibility.Collapsed;
            if (!glass) return;
            var dark = SettingsRoot.ActualTheme == ElementTheme.Dark;
            var accent = SettingsAccent(dark);
            var pearl = Color.FromArgb(255, 250, 252, 255);
            track.Background = TopLight(dark ? Color.FromArgb(165, 79, 88, 103) : Color.FromArgb(127, 189, 198, 210),
                dark ? Color.FromArgb(105, 50, 57, 69) : Color.FromArgb(145, 220, 226, 233));
            track.BorderBrush = new SolidColorBrush(dark ? Color.FromArgb(90, 255, 255, 255) : Color.FromArgb(75, 90, 108, 127));
            fill.Background = TopLight(MixSettings(accent, pearl, .27), MixSettings(accent, Color.FromArgb(255, 14, 36, 66), .19));
            lens.Background = TopLight(pearl, MixSettings(pearl, accent, dark ? .33 : .19, 240));
            lens.BorderBrush = TopLight(pearl, MixSettings(pearl, accent, .62, 222));
            focus.BorderBrush = new SolidColorBrush(accent);
            UpdatePosition();
        }

        host.Tag = (Action)Repaint;
        host.Loaded += (_, _) => Repaint();
        host.SizeChanged += (_, _) => UpdatePosition();
        slider.ValueChanged += (_, _) => UpdatePosition();
        slider.GotFocus += (_, _) => UpdatePosition();
        slider.LostFocus += (_, _) => UpdatePosition();
        Repaint();
        return host;
    }

    private int ReadGlassTint() => _pendingGlassTint ??
        (int.TryParse(_main.Store.GetSetting(GlassTintSetting, "50"), NumberStyles.Integer,
            CultureInfo.InvariantCulture, out var tint) ? Math.Clamp(tint, 0, 100) : 50);

    internal bool VerifySettingsGlassTintForTest()
    {
        var old = _main.Store.GetSetting(GlassTintSetting, "50");
        Slider? FindSlider() => SettingsPaneItems().OfType<StackPanel>()
            .FirstOrDefault(row => row.Name == "SettingsGlassTintControl")?.Children.OfType<Grid>().FirstOrDefault(grid => grid.Name == "SettingsGlassSliderHost")?.Children.OfType<Slider>().SingleOrDefault();
        try
        {
            _main.Store.SetSetting(GlassTintSetting, "");
            SelectPane("Appearance");
            if (FindSlider() is not { Minimum: 0, Maximum: 100, Value: 50, StepFrequency: 1, IsTabStop: true } slider ||
                AutomationProperties.GetName(slider) != "Glass tint") return false;
            var before = SettingsRoot.Background;
            slider.Value = 73;
            if (CanUseSettingsGlass && ReferenceEquals(before, SettingsRoot.Background)) return false;
            var color = SettingsPaneItems().OfType<Grid>().SelectMany(row => row.Children.OfType<ComboBox>())
                .FirstOrDefault(box => box.Items.OfType<ComboBoxItem>().Any(item => Equals(item.Tag, "violet")));
            if (color is null) return false;
            var priorColor = color.SelectedIndex;
            var beforeAccent = SettingsAccent(SettingsRoot.ActualTheme == ElementTheme.Dark);
            color.SelectedIndex = color.Items.OfType<ComboBoxItem>().ToList().FindIndex(item => Equals(item.Tag, "violet"));
            var colorApplied = _main.Store.GetSetting(SettingsColorTint) == "violet" &&
                (priorColor == color.SelectedIndex || SettingsAccent(SettingsRoot.ActualTheme == ElementTheme.Dark) != beforeAccent);
            color.SelectedIndex = priorColor;
            if (!colorApplied) return false;
            SavePendingGlassTint();
            if (_main.Store.GetSetting(GlassTintSetting, "") != "73") return false;
            SelectPane("General");
            SelectPane("Appearance");
            return FindSlider() is { Value: 73 } reopened && !ReferenceEquals(slider, reopened);
        }
        finally
        {
            _main.Store.SetSetting(GlassTintSetting, old);
            _main.ApplyGlassTintPreference(ReadGlassTint());
            SelectPane("Appearance");
        }
    }
}
