using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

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
        row.Children.Add(slider);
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

    private int ReadGlassTint() => _pendingGlassTint ??
        (int.TryParse(_main.Store.GetSetting(GlassTintSetting, "50"), NumberStyles.Integer,
            CultureInfo.InvariantCulture, out var tint) ? Math.Clamp(tint, 0, 100) : 50);

    internal bool VerifySettingsGlassTintForTest()
    {
        var old = _main.Store.GetSetting(GlassTintSetting, "50");
        Slider? FindSlider() => SettingsPaneItems().OfType<StackPanel>()
            .FirstOrDefault(row => row.Name == "SettingsGlassTintControl")?.Children.OfType<Slider>().SingleOrDefault();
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