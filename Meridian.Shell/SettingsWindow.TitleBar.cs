using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace Meridian.Shell;

public sealed partial class SettingsWindow
{
    private Grid? _settingsCaption;
    private Border? _settingsCaptionDrag;
    private RowDefinition? _settingsCaptionRow;
    private TextBlock? _settingsCaptionTitle;
    private Button? _settingsMaxButton;
    private TextBlock? _settingsMaxGlyph;
    private readonly List<(Ellipse Dot, TextBlock Glyph, Color Color)> _settingsCaptionLights = [];
    private bool _settingsCaptionActive = true;
    private bool _settingsCaptionHover;
    private bool? _settingsUsesCustomCaption;

    private void InitializeSettingsTitleBar()
    {
        _settingsCaptionRow = new RowDefinition { Height = new GridLength(0) };
        SettingsRoot.RowDefinitions.Insert(0, _settingsCaptionRow);
        foreach (var item in SettingsRoot.Children.OfType<FrameworkElement>().ToArray())
            Grid.SetRow(item, Grid.GetRow(item) + 1);

        var caption = new Grid { Height = 37, Visibility = Visibility.Collapsed };
        caption.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        caption.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumnSpan(caption, 2);
        SettingsRoot.Children.Add(caption);
        _settingsCaption = caption;

        var lights = new StackPanel
        {
            Orientation = Orientation.Horizontal, Margin = new Thickness(9, 0, 9, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        lights.PointerEntered += (_, _) => { _settingsCaptionHover = true; PaintSettingsCaption(); };
        lights.PointerExited += (_, _) => { _settingsCaptionHover = false; PaintSettingsCaption(); };
        caption.Children.Add(lights);
        lights.Children.Add(NewSettingsTrafficLight("SettingsCloseTrafficLight", "Close Settings", "\u00d7", Color.FromArgb(255, 255, 95, 87), Close));
        lights.Children.Add(NewSettingsTrafficLight("SettingsMinimizeTrafficLight", "Minimize Settings", "\u2212", Color.FromArgb(255, 254, 188, 46),
            () => (AppWindow.Presenter as OverlappedPresenter)?.Minimize()));
        _settingsMaxButton = NewSettingsTrafficLight("SettingsMaximizeTrafficLight", "Maximize Settings", "\u2197", Color.FromArgb(255, 40, 200, 64), ToggleSettingsMaximize);
        _settingsMaxGlyph = _settingsCaptionLights[^1].Glyph;
        lights.Children.Add(_settingsMaxButton);

        _settingsCaptionTitle = new TextBlock
        {
            Text = Title, FontSize = 12, Opacity = .74, IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 100, 0)
        };
        AutomationProperties.SetAccessibilityView(_settingsCaptionTitle, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        var title = new Grid { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        title.Children.Add(_settingsCaptionTitle);
        _settingsCaptionDrag = new Border { Child = title, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        Grid.SetColumn(_settingsCaptionDrag, 1);
        caption.Children.Add(_settingsCaptionDrag);

        Activated += (_, args) =>
        {
            _settingsCaptionActive = args.WindowActivationState != WindowActivationState.Deactivated;
            if (!_settingsCaptionActive) _settingsCaptionHover = false;
            RefreshSettingsTitleBar();
        };
        AppWindow.Changed += (_, _) => PaintSettingsCaption();
        SettingsRoot.ActualThemeChanged += (_, _) => RefreshSettingsTitleBar();
        RefreshSettingsTitleBar();
    }

    private Button NewSettingsTrafficLight(string name, string label, string mark, Color color, Action command)
    {
        var face = new Grid { Width = 14, Height = 14 };
        var dot = new Ellipse { Width = 13, Height = 13, IsHitTestVisible = false };
        var glyph = new TextBlock
        {
            Text = mark, FontSize = 11, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromArgb(255, 56, 30, 25)),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed, IsHitTestVisible = false
        };
        face.Children.Add(dot);
        face.Children.Add(glyph);
        var button = new Button
        {
            Name = name, Content = face, Width = 28, Height = 32, MinWidth = 0, MinHeight = 0,
            Padding = new Thickness(0), BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), CornerRadius = new CornerRadius(7),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(button, label);
        ToolTipService.SetToolTip(button, label);
        button.Click += (_, _) => command();
        _settingsCaptionLights.Add((dot, glyph, color));
        return button;
    }

    private void ToggleSettingsMaximize()
    {
        if (AppWindow.Presenter is not OverlappedPresenter presenter) return;
        if (presenter.State == OverlappedPresenterState.Maximized) presenter.Restore();
        else presenter.Maximize();
        PaintSettingsCaption();
    }

    private void RefreshSettingsTitleBar()
    {
        if (_settingsCaption is null || _settingsCaptionRow is null || _settingsCaptionDrag is null) return;
        bool highContrast;
        try { highContrast = new AccessibilitySettings().HighContrast; }
        catch { highContrast = false; }
        var use = !highContrast && AppWindowTitleBar.IsCustomizationSupported() &&
            !string.Equals(_main.Store.GetSetting("window_buttons", "safari"), "native", StringComparison.OrdinalIgnoreCase);
        if (_settingsUsesCustomCaption != use)
        {
            _settingsUsesCustomCaption = use;
            if (AppWindow.Presenter is OverlappedPresenter presenter)
            {
                if (use)
                {
                    ExtendsContentIntoTitleBar = true;
                    _settingsCaptionRow.Height = new GridLength(37);
                    _settingsCaption.Visibility = Visibility.Visible;
                    SetTitleBar(_settingsCaptionDrag);
                    presenter.SetBorderAndTitleBar(true, false);
                }
                else
                {
                    presenter.SetBorderAndTitleBar(true, true);
                    ExtendsContentIntoTitleBar = false;
                    _settingsCaption.Visibility = Visibility.Collapsed;
                    _settingsCaptionRow.Height = new GridLength(0);
                }
            }
        }
        PaintSettingsCaption();
    }

    private void PaintSettingsCaption()
    {
        if (_settingsCaptionTitle is not null) _settingsCaptionTitle.Text = Title;
        foreach (var (dot, glyph, color) in _settingsCaptionLights)
        {
            var fill = _settingsCaptionActive ? color : Color.FromArgb(255, 143, 143, 148);
            if (dot.Fill is not SolidColorBrush prior || prior.Color != fill) dot.Fill = new SolidColorBrush(fill);
            glyph.Visibility = _settingsCaptionActive && _settingsCaptionHover ? Visibility.Visible : Visibility.Collapsed;
        }
        var maximized = AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Maximized };
        if (_settingsMaxGlyph is not null) _settingsMaxGlyph.Text = maximized ? "\u2199" : "\u2197";
        if (_settingsMaxButton is not null)
        {
            var label = maximized ? "Restore Settings" : "Maximize Settings";
            AutomationProperties.SetName(_settingsMaxButton, label);
            ToolTipService.SetToolTip(_settingsMaxButton, label);
        }
    }

    internal async Task<(bool Structure, bool MaximizeRestore, bool NativeFallback)> VerifySettingsTrafficLightsForTestAsync()
    {
        if (!AppWindowTitleBar.IsCustomizationSupported() || new AccessibilitySettings().HighContrast)
            return (true, true, _settingsCaption?.Visibility == Visibility.Collapsed);
        if (AppWindow.Presenter is not OverlappedPresenter presenter ||
            _settingsCaption?.Children[0] is not StackPanel lights || _settingsMaxButton is null)
            return (false, false, false);
        var old = _main.Store.GetSetting("window_buttons", "safari");
        var initialState = presenter.State;
        try
        {
            _main.Store.SetSetting("window_buttons", "safari");
            RefreshSettingsTitleBar();
            var children = lights.Children.OfType<Button>().ToArray();
            var structure = false;
            for (int i = 0; i < 15 && !structure; i++)
            {
                SettingsRoot.UpdateLayout();
                structure = _settingsCaption.Visibility == Visibility.Visible && !presenter.HasTitleBar &&
                    children.Select(x => x.Name).SequenceEqual(["SettingsCloseTrafficLight", "SettingsMinimizeTrafficLight", "SettingsMaximizeTrafficLight"]) &&
                    children.All(x => x.ActualWidth >= 24 && x.ActualHeight >= 28 && x.IsTabStop && AutomationProperties.GetName(x).Length > 0) &&
                    _settingsCaptionDrag?.ActualWidth > 0 && Grid.GetRow(SettingsHeader) == 1;
                if (!structure) await Task.Delay(40);
            }
            if (!structure)
                Diagnostics.Log("INFO", $"Settings caption layout fixture: visible={_settingsCaption.Visibility}, native={presenter.HasTitleBar}, drag={_settingsCaptionDrag?.ActualWidth}, headerRow={Grid.GetRow(SettingsHeader)}, controls={string.Join(";", children.Select(x => $"{x.Name}:{x.ActualWidth}x{x.ActualHeight},tab={x.IsTabStop},label={AutomationProperties.GetName(x)}"))}");
            if (presenter.State != OverlappedPresenterState.Restored) presenter.Restore();
            var peer = new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(_settingsMaxButton);
            var command = peer.GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke) as
                Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider;
            command?.Invoke();
            for (int i = 0; i < 15 && presenter.State != OverlappedPresenterState.Maximized; i++) await Task.Delay(35);
            var maximize = presenter.State == OverlappedPresenterState.Maximized &&
                AutomationProperties.GetName(_settingsMaxButton) == "Restore Settings";
            command?.Invoke();
            for (int i = 0; i < 15 && presenter.State != OverlappedPresenterState.Restored; i++) await Task.Delay(35);
            _main.Store.SetSetting("window_buttons", "native");
            RefreshSettingsTitleBar();
            return (structure, maximize && presenter.State == OverlappedPresenterState.Restored,
                _settingsCaption.Visibility == Visibility.Collapsed && presenter.HasTitleBar && !ExtendsContentIntoTitleBar);
        }
        finally
        {
            _main.Store.SetSetting("window_buttons", old);
            if (initialState == OverlappedPresenterState.Maximized) presenter.Maximize();
            RefreshSettingsTitleBar();
        }
    }
}
