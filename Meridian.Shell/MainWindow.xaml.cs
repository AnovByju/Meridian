using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Runtime.InteropServices.WindowsRuntime;
using Meridian.Core.Engine;
using Meridian.Shell.Engine;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI;

namespace Meridian.Shell;

public sealed partial class MainWindow : Window
{
    private static readonly bool IsTestRun = Environment.GetCommandLineArgs().Any(arg =>
        arg.Equals("--selftest", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("--screenshots", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("--perf", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("--spotlight-smoke", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("--startup-smoke", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("--profiles-smoke", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("--adguard-smoke", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("--reader-smoke", StringComparison.OrdinalIgnoreCase));
    private static readonly string? RequestedDataRoot = GetRequestedDataRoot();
    internal static string AppDataRoot { get; } = ResolveAppDataRoot();
    private static string ShellDataRoot =>
        RequestedDataRoot ?? (IsTestRun ? AppDataRoot : Path.Combine(AppDataRoot, "Shell"));

    private readonly EngineRegistry _registry = new();
    private readonly string _dataRoot;
    private readonly DispatcherTimer _suspendTimer = new() { Interval = TimeSpan.FromMinutes(1) };
    private readonly DispatcherTimer _tooltipTimer = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private int _addressLoadingAnimationId;
    private FrameworkElement? _tooltipTarget;
    private DataTransferManager? _shareDataTransferManager;
    private readonly Stack<(Uri Uri, bool IsPinned, string Title, Guid Id)> _closedTabs = new();
    private bool _closingLastTab;
    private int _toolbarTintVersion;
    private ElementTheme _chromeTheme = ElementTheme.Default;
    private Color? _chromePageTint;
    private bool _isAddressEditing;

    internal bool IsToolbarTooltipOpen => ToolbarTooltipPopup.IsOpen;
    internal FrameworkElement TooltipTestTarget => BackButton;
    internal bool IsDownloadsButtonVisible => DownloadsButton.Visibility == Visibility.Visible;
    internal bool IsExtensionsButtonVisible => ExtensionsButton.Visibility == Visibility.Visible;
    internal bool IsSidebarVisible => _sidebarTargetOpen;
    internal bool AddressBarHasBlueFocusHighlight =>
        AddressFieldBorder.BorderBrush is SolidColorBrush brush &&
        brush.Color.A == 255 && brush.Color.R == 74 && brush.Color.G == 144 && brush.Color.B == 255 &&
        AddressFieldBorder.BorderThickness.Left == 2;
    internal bool StartPageChromeOverlaysPage =>
        IsStartPageUri(ActiveTab?.Engine.State.Uri) &&
        Grid.GetRow(WebViewHost) == 0 && Grid.GetRowSpan(WebViewHost) == 5 &&
        ToolbarGlassSurface.Visibility == Visibility.Collapsed &&
        ToolbarPageBackdrop.Visibility == Visibility.Collapsed;
    internal Color? ToolbarTintColorForTest =>
        (ToolbarGlassSurface.Background as AcrylicBrush)?.TintColor;
    internal (ElementTheme Toolbar, ElementTheme Tabs, Brush Navigation, Brush Address) ChromePaletteForTest =>
        (TitleBarGrid.ActualTheme, TabStripContainer.ActualTheme, NewTabButton.Foreground, AddressBar.Foreground);
    internal bool ChromeUsesBundledTypefaceForTest =>
        AddressBar.FontFamily.Source.Contains("#Inter 18pt", StringComparison.Ordinal) &&
        NewTabButton.FontFamily.Source.Contains("#Inter 18pt", StringComparison.Ordinal);
    internal bool DownloadsFlyoutHasCompactPanelForTest => DownloadsFlyout.FlyoutPresenterStyle is not null && DownloadsList.MaxHeight is >= 120 and <= 396;
    internal bool ToolbarChromeHasNoTabDivider =>
        Grid.GetRowSpan(ToolbarGlassSurface) == 2 &&
        ToolbarGlassSurface.BorderThickness.Bottom == 0;
    internal bool ToolbarShowsPageBackdrop =>
        ToolbarGlassSurface.Visibility == Visibility.Visible &&
        ToolbarPageBackdrop.Visibility == Visibility.Visible &&
        ToolbarPageBackdrop.Background is ImageBrush
        {
            ImageSource: BitmapImage,
            Stretch: Stretch.UniformToFill,
            AlignmentY: AlignmentY.Top
        };
    internal bool ToolbarControlsUseLargerTargets =>
        RootGrid.RowDefinitions[0].Height.Value >= 52 &&
        BackButton.Width >= 34 && AddressFieldBorder.Height >= 38 &&
        TabStripContainer.Height >= 38;
    internal bool SidebarUsesLiquidGlass => SidebarGlass.IsStableOpeningFill(SidebarPanel.Background);
    internal bool NavigationPillUsesLiquidGlass =>
        NavPill.Background is LinearGradientBrush &&
        NavPill.BorderThickness.Top > 0;
    internal bool ChromeSurfacesUseLiquidGlass =>
        new[] { SidebarPill, NavPill, RightActionsPill }.All(surface =>
            surface.Background is LinearGradientBrush brush &&
            brush.GradientStops.Count == 3 &&
            brush.GradientStops.All(stop => stop.Color.A <= 64)) &&
        TabStripContainer.Background is SolidColorBrush { Color.A: 0 };
    internal bool ToolbarButtonsAvoidAcrylicFill =>
        new[] { SidebarButton, BackButton, ForwardButton, DownloadsButton, ShareButton, NewTabButton, TabOverviewButton }
            .All(button => button.Background is not AcrylicBrush);
    internal bool TabBrushesAvoidAcrylic =>
        Tabs.All(tab => tab.SelectedBrush is not AcrylicBrush && tab.UnselectedBrush is not AcrylicBrush);
    internal bool InvokeNavigationButtonForTest(bool forward)
    {
        var button = forward ? ForwardButton : BackButton;
        if (!button.IsEnabled) return false;
        var peer = new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(button);
        if (peer.GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)
            is not Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider provider)
            return false;
        provider.Invoke();
        return true;
    }

    internal bool NavigationButtonsUseChevrons =>
        BackButton.Content is FontIcon { Glyph: "\uE76B" } &&
        ForwardButton.Content is FontIcon { Glyph: "\uE76C" };
    internal (int Row, double Width) AddressLayoutForTest =>
        (Grid.GetRow(AddressFieldBorder), AddressFieldBorder.ActualWidth);
    internal double AddressFieldCenterOffsetForTest
    {
        get
        {
            var origin = AddressFieldBorder.TransformToVisual(TitleBarGrid).TransformPoint(new Windows.Foundation.Point(0, 0));
            return origin.X + AddressFieldBorder.ActualWidth / 2 - TitleBarGrid.ActualWidth / 2;
        }
    }
    internal bool ToolbarButtonsHaveAccessibleNames => new FrameworkElement[]
    {
        SidebarButton, ProfileButton, SidebarCloseButton, SidebarStartPageButton, SidebarHistoryButton,
        SidebarDownloadsButton, BackButton, ForwardButton, AddressRefreshButton, DownloadsButton,
        ShareButton, NewTabButton, TabOverviewButton, SettingsButton
    }.All(element => !string.IsNullOrWhiteSpace(
        Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(element)));
    private readonly bool _isSelfTest;

    internal LocalDataStore Store { get; }
    internal ObservableCollection<BrowserTab> Tabs { get; } = [];
    internal BrowserTab? ActiveTab => TabStrip.SelectedItem as BrowserTab;
    internal bool IsTabStripVisible => TabStrip.Visibility == Visibility.Visible;
    internal bool TabStripUsesSharedTrackForTest => TabStripTrack.Visibility == Visibility.Visible &&
        TabStripTrack.CornerRadius.TopLeft >= 15 && !TabStripTrack.IsHitTestVisible;
    internal bool HasTitleBarLogo => TitleBarLogo.Source is not null;
    internal bool IsTitleBarLogoVisible => TitleBarLogo.Visibility == Visibility.Visible;
    internal ElementTheme CurrentTheme => RootGrid.ActualTheme;

    internal Uri StartPageUri
    {
        get
        {
            var path = Path.Combine(Store.RootDir, "startpage.html");
            File.WriteAllText(path, BuildStartPageHtml(CurrentTheme == ElementTheme.Dark), Encoding.UTF8);
            return new Uri(path);
        }
    }

    private static string? GetRequestedDataRoot()
    {
        var args = Environment.GetCommandLineArgs();
        for (var i = 0; i < args.Length; i++)
        {
            if (!args[i].Equals("--data-dir", StringComparison.OrdinalIgnoreCase))
                continue;
            if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1]) || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException("--data-dir requires a directory path.");
            return Path.GetFullPath(args[i + 1]);
        }
        return null;
    }

    private static string ResolveAppDataRoot()
    {
        if (RequestedDataRoot is not null)
            return RequestedDataRoot;
        if (IsTestRun)
            return Path.Combine(Path.GetTempPath(), "Meridian-Shell-Tests", Environment.ProcessId.ToString());
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Meridian");
    }

    internal bool IsStartPageUri(Uri? uri) =>
        uri is { IsFile: true, IsLoopback: true } &&
        string.Equals(uri.LocalPath, Path.Combine(Store.RootDir, "startpage.html"), StringComparison.OrdinalIgnoreCase);

    private readonly Task _workspaceStartup;

    internal async Task OpenExternalTabAsync(Uri uri)
    {
        try
        {
            // Keep normal startup/session restoration; then open the activation
            // document in its own tab rather than letting startup steal selection.
            await _workspaceStartup;
            await OpenTabAsync(uri, activate: true);
        }
        catch (Exception ex)
        {
            Diagnostics.Log("WARN", $"External tab activation failed: {ex.GetType().Name}");
        }
    }

    public MainWindow() : this(ReadDefaultProfile()) { }

    private MainWindow(BrowserProfile profile, Uri? initialUri = null, bool trackSession = true, LocalDataStore? settings = null, WorkspaceWindow? workspaceWindow = null)
    {
        _profileId = profile.Id;
        _initialProfileUri = initialUri;
        _initialWorkspaceWindow = workspaceWindow;
        _trackProfileSession = trackSession;
        _dataRoot = BrowserProfiles.GetWebRoot(ShellDataRoot, profile.Id);
        var safeMode = Environment.GetCommandLineArgs().Contains("--safe-mode", StringComparer.OrdinalIgnoreCase);
        Store = settings ?? new LocalDataStore(BrowserProfiles.GetStoreRoot(ShellDataRoot, profile.Id), safeMode);
        InitializeComponent();
        RootGrid.RequestedTheme = Store.GetSetting("theme", "system") switch
        {
            "light" => ElementTheme.Light,
            "dark" => ElementTheme.Dark,
            _ => ElementTheme.Default
        };
        RootGrid.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnOverviewOutsidePointerPressed), handledEventsToo: true);
        PointerSpot.RegisterWindowSurface(RootGrid, WindowSpotlightSurface);
        PointerSpot.Attach(AddressFieldBorder, AddressHoverGlow);
        AppIcon.Apply(this);
        TitleBarLogo.Source = new BitmapImage(new Uri(AppIcon.LogoPath));
        InitializeProfileControls(profile);
        if (Store.StartupWarnings.Count > 0)
        {
            StartupWarningBar.Message = string.Join("; ", Store.StartupWarnings);
            StartupWarningBar.IsOpen = true;
        }
        _isSelfTest = Environment.GetCommandLineArgs().Contains("--selftest", StringComparer.OrdinalIgnoreCase);
        var isShots = Environment.GetCommandLineArgs().Contains("--screenshots", StringComparer.OrdinalIgnoreCase);
        _registry.Register(new WebView2EngineFactory(), makeDefault: true);

        SystemBackdrop = new MicaBackdrop();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBarGrid);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        InitTrafficLights();
        GlassSurface.Apply(ToolbarGlassSurface);
        GlassSurface.ApplyLiquidGlass(SidebarPill);
        GlassSurface.ApplyLiquidGlass(NavPill, useSoftRim: true);
        GlassSurface.ApplyLiquidGlass(RightActionsPill);
        GlassSurface.ApplyLiquidGlass(AddressFieldBorder);
        AddressBar.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnIntentionalAddressPress), true);
        AddressFieldBorder.ActualThemeChanged += (_, _) =>
        {
            if (_isAddressEditing) ApplyAddressFocusRing();
        };
        // Keep the interactive sidebar in the window plane; 3D shadow elevation
        // can leave WinUI hit testing out of sync with the painted controls.
        GlassSurface.Apply(SidebarPanel, withShadow: false, isSidebar: true);
        SidebarPanel.SizeChanged += (_, _) => RefreshOpticalSidebar();
        SidebarPanel.ActualThemeChanged += (_, _) => RefreshOpticalSidebar();
        InitializeToolbarCustomization();
        InitializeAutomaticDrafts();
        InitializeChromeMenuAppearance();
        ApplyGlassTintPreference(int.TryParse(Store.GetSetting("glass_tint", "50"), System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture, out var glassTint) ? glassTint : 50);
        InitializeTabRecovery();
        InitializeBrowserMotion();
        InitializeAddressZoomChip();
        foreach (var button in new Button[]
        {
            SidebarButton, BackButton, ForwardButton, AddressRefreshButton, AddressZoomResetButton, DownloadsButton,
            ShareButton, NewTabButton, TabOverviewButton, ProfileButton, SidebarCloseButton, SidebarNewTabButton,
            SidebarStartPageButton, SidebarHistoryButton, SidebarDownloadsButton,
            PictureInPictureButton, SettingsButton
        })
            MotionTokens.AttachGlassButtonFeedback(button, Store);

        foreach (var row in new[] { SidebarStartPageButton,
            SidebarHistoryButton, SidebarDownloadsButton, SettingsButton })
            ContextMenuAppearance.ApplySidebarButtonHover(row);

        AddressBar.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(OnAddressMenuPointerReleased), true);
        AddressBar.AddHandler(UIElement.RightTappedEvent, new RightTappedEventHandler(OnAddressMenuRightTapped), true);
        AddressBar.Loaded += (_, _) =>
        {
            UpdateAddressTextAlignment();
            if (FindAddressEditor(AddressBar) is { } editor)
            {
                editor.Paste -= OnAddressEditorPaste;
                editor.Paste += OnAddressEditorPaste;
                _addressEditorMenu = CreateAddressEditorMenu(editor, ReadAddressClipboard);
                _addressMenuEditor = editor;
                editor.ContextMenuOpening -= OnAddressEditorContextMenuOpening;
                editor.ContextMenuOpening += OnAddressEditorContextMenuOpening;
            }
            if (_brightToolbarInkApplied) ApplyBrightToolbarInk(true);
        };
        AddressFieldBorder.SizeChanged += (_, _) =>
            UpdateDragRegions(RootGrid.XamlRoot?.RasterizationScale ?? 1);
        TitleBarGrid.Loaded += (_, _) => UpdateTitleBarInsets();
        TitleBarGrid.SizeChanged += (_, _) =>
        {
            UpdateTitleBarInsets();
            if (IsOwnStartPageDocument(ActiveTab?.Engine.State.Uri)) RefreshBrightToolbarInk(null);
        };
        RootGrid.ActualThemeChanged += (_, _) =>
        {
            if (IsOwnStartPageDocument(ActiveTab?.Engine.State.Uri)) RefreshBrightToolbarInk(null);
        };
        RightActionsPill.SizeChanged += (_, _) => UpdateTitleBarInsets();
        SidebarDockHeader.SizeChanged += (_, _) => UpdateDragRegions(RootGrid.XamlRoot?.RasterizationScale ?? 1);
        AppWindow.Changed += (_, args) =>
        {
            if (args.DidSizeChange || args.DidPositionChange)
                UpdateTitleBarInsets();
        };

        TabStrip.ItemsSource = Tabs;
        TabStrip.Loaded += (_, _) => BindTabTrackScrolling();
        FavoritesBar.ItemsSource = Store.Bookmarks;
        InitializeDownloadsPopup();
        UpdateDownloadsIndicator();
        RegisterShortcuts();
        InitializeReaderView();
        RefreshPrecisionTouchpadOverview();

        _suspendTimer.Tick += async (_, _) => await SuspendIdleTabsAsync();
        _suspendTimer.Start();
        _tooltipTimer.Tick += (_, _) => PollTooltipBounds();
        Activated += (_, e) => { if (e.WindowActivationState == WindowActivationState.Deactivated) HideToolbarTooltip(); };

        AttachWorkspaceSession();
        _workspaceStartup = InitializeWorkspaceStartupAsync(_isSelfTest || isShots);
    }

    internal string BuildStartPageHtml(bool isDark)
    {
        var bgEnabled = Store.GetBoolSetting("startpage_bg_enabled", false);
        var activeBgId = Store.GetSetting("startpage_bg", "tahoe-dunes");
        var bgColor = isDark ? "#1c1c1e" : "#f5f5f7";
        var fg = isDark ? "#f5f5f7" : "#1d1d1f";
        var sub = isDark ? "#b0b0b5" : "#55555a";
        var card = isDark ? "rgba(44,44,46,0.82)" : "rgba(255,255,255,0.84)";
        var popBg = isDark ? "rgba(38,38,40,0.92)" : "rgba(250,250,252,0.94)";
        var editOpaque = isDark ? "#26262B" : "#FAFAFC";
        var editFrost = isDark ? "rgba(23,24,31,.64)" : "rgba(248,250,253,.72)";
        var editThumb = isDark ? "rgba(229,233,245,.47)" : "rgba(53,63,82,.48)";
        var editThumbHover = isDark ? "rgba(241,245,255,.70)" : "rgba(37,48,70,.68)";
        var glassEdge = isDark ? "rgba(255,255,255,0.22)" : "rgba(255,255,255,0.72)";
        // Keep almost all of the wallpaper unfiltered. Only the chrome edge needs a veil;
        // the text below gets its own high-contrast surface rather than a page-wide dimmer.
        var scrim = isDark ? "linear-gradient(180deg,rgba(18,18,20,.14),transparent 23%)"
            : "linear-gradient(180deg,rgba(255,255,255,.09),transparent 23%)";

        var logoUri = new Uri(AppIcon.LogoPath).AbsoluteUri;

        var customBgs = StartPageManager.GetCustomBackgrounds(Store);
        string bgCss = bgColor;
        if (bgEnabled)
        {
            var custom = customBgs.FirstOrDefault(c => c.Id == activeBgId);
            if (custom is not null)
                bgCss = $"url('https://meridian.backgrounds/{Path.GetFileName(custom.FullPath)}') center/cover no-repeat fixed";
            else
                bgCss = GetBuiltInWallpaperCss(activeBgId);
        }

        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html><html><head><meta charset='utf-8'><title>Start Page</title>");
        sb.Append($"<link rel='icon' type='image/png' href='{logoUri}' /><style>");
        // App.xaml uses these same Inter 18pt outlines for native controls.
        foreach (var (face, weight) in new[] { ("Regular", 400), ("Medium", 500), ("SemiBold", 600), ("Bold", 700) })
        {
            var font = new Uri(Path.Combine(AppContext.BaseDirectory, "Assets", "Fonts", $"Inter_18pt-{face}.ttf")).AbsoluteUri;
            sb.Append($"@font-face{{font-family:'Inter 18pt';src:url('{font}') format('truetype');font-weight:{weight};font-display:swap;}}");
        }
        sb.Append($"body{{font-family:'Inter 18pt','Segoe UI Variable','Segoe UI',sans-serif;background:{bgColor};color:{fg};margin:0;min-height:100vh;position:relative;overflow-x:hidden;}}");
        sb.Append("button,input,select,textarea{font-family:inherit;}");
        sb.Append($"#bgLayer{{position:fixed;inset:0;background:{bgCss};background-position:center;z-index:0;transition:opacity 0.7s ease;}}");
        sb.Append($"#scrim{{position:fixed;inset:0;background:{scrim};opacity:{(bgEnabled ? 1 : 0)};z-index:1;pointer-events:none;transition:opacity 0.6s ease;}}");
        sb.Append($".start-dark:not(.has-wallpaper) #bgLayer{{background:{StartPageFrostFieldCss(true)};}}");
        sb.Append($".start-light:not(.has-wallpaper) #bgLayer{{background:{StartPageFrostFieldCss(false)};}}");
        sb.Append("""
            .start-dark:not(.has-wallpaper) #bgLayer{
                --start-glass-fill:rgba(44,51,63,.58);--start-glass-edge:rgba(225,239,255,.20);
            }
            @supports (backdrop-filter:blur(18px)){
                body.start-dark:not(.has-wallpaper) .content{--start-glass-fill:rgba(44,51,63,.64);--start-glass-edge:rgba(225,239,255,.20);}
                body.start-light:not(.has-wallpaper) .content{--start-glass-fill:rgba(255,255,255,.60);--start-glass-edge:rgba(255,255,255,.88);}
                body:not(.has-wallpaper) .content :is(.privacy,.suggestion-card,.recently-closed-pill){
                    backdrop-filter:blur(18px) saturate(115%);
                    background:var(--start-glass-fill);
                    border:1px solid var(--start-glass-edge);
                }
                body:not(.has-wallpaper) .content :is(.suggestion-card,.recently-closed-pill):is(:hover,:focus-visible){
                    box-shadow:0 0 0 1px var(--start-glass-edge),0 6px 16px rgba(0,0,0,.12);
                }
            }
            @media(prefers-reduced-transparency:reduce),(forced-colors:active){
                body:not(.has-wallpaper) #bgLayer{background:none;}
                body:not(.has-wallpaper) .content :is(.privacy,.suggestion-card,.recently-closed-pill){
                    backdrop-filter:none;background:Canvas;border-color:CanvasText;
                }
            }
            """);
        AppendStartPageWallpaperContrastCss(sb, isDark);
        sb.Append(".content{position:relative;z-index:2;margin-left:12%;max-width:1000px;padding:132px 48px 96px 0;box-sizing:border-box;}");
        sb.Append(".meridian-mark{width:28px;height:28px;margin:0 0 18px 0;border-radius:50%;overflow:hidden;opacity:.88;box-shadow:0 3px 12px rgba(0,0,0,.16);}");
        sb.Append(".meridian-mark img{width:100%;height:100%;object-fit:cover;display:block;}");
        sb.Append("@media(max-width:720px){.content{margin-left:24px;padding:132px 24px 88px 0;}}");
        sb.Append("h2{font-size:22px;font-weight:700;margin:0 0 18px 0;letter-spacing:-0.01em;}");
        sb.Append(".grid{display:grid;grid-template-columns:repeat(auto-fill,minmax(96px,1fr));gap:20px;margin-bottom:40px;}");
        sb.Append(".tile{display:flex;flex-direction:column;align-items:center;text-decoration:none;color:inherit;cursor:pointer;}");
        sb.Append(".icon{width:72px;height:72px;border-radius:16px;display:flex;align-items:center;justify-content:center;font-size:28px;font-weight:600;color:#fff;box-shadow:0 6px 16px rgba(0,0,0,0.14);margin-bottom:8px;overflow:hidden;transition:transform 0.45s ease;}");
        sb.Append(".tile:hover .icon{transform:translateY(-2px);}");
        sb.Append(".suggestion-grid{display:grid;grid-template-columns:repeat(auto-fill,minmax(210px,1fr));gap:10px;margin-bottom:36px;}");
        sb.Append($".suggestion-card{{display:flex;align-items:center;gap:12px;min-height:58px;padding:10px 14px;box-sizing:border-box;border:1px solid rgba(255,255,255,.16);border-radius:14px;background:{card};color:inherit;text-decoration:none;box-shadow:0 4px 14px rgba(0,0,0,.08);transition:transform .45s ease,background .45s ease;}}");
        sb.Append(".suggestion-card:hover{transform:translateY(-2px);background:rgba(128,128,128,.22);}");
        sb.Append("""
            .suggestion-mark{display:grid;place-items:center;flex:0 0 28px;width:28px;height:28px;overflow:hidden;border-radius:8px;}
            .suggestion-mark>*{grid-area:1/1;}.suggestion-icon{width:28px;height:28px;object-fit:contain;}
            img[data-site-icon]:not([data-icon-ready]){display:none;}
            .suggestion-mark:has(img[data-icon-ready]) .suggestion-initial,.icon:has(img[data-icon-ready]) .favorite-initial{display:none;}
            .icon.letter-tile{background:var(--favorite-letter-color);}
            .reading-list-card{position:relative;min-width:0;}
            .reading-list-card>.suggestion-card{padding-right:43px;}
            .reading-list-remove{position:absolute;right:9px;top:50%;transform:translateY(-50%);width:27px;height:27px;
                display:grid;place-items:center;padding:0;border:1px solid currentColor;border-radius:50%;
                background:transparent;color:inherit;font-size:17px;line-height:1;cursor:pointer;opacity:.76;}
            .reading-list-remove:hover,.reading-list-remove:focus-visible{opacity:1;background:rgba(128,128,128,.25);}
            """);
        sb.Append(".suggestion-initial{width:28px;height:28px;flex:0 0 28px;display:grid;place-items:center;border-radius:8px;color:#fff;font-size:13px;font-weight:700;}");
        sb.Append(".suggestion-title{display:block;font-size:13px;font-weight:600;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;}");
        sb.Append($".suggestion-site{{display:block;margin-top:3px;font-size:11px;color:{sub};white-space:nowrap;overflow:hidden;text-overflow:ellipsis;}}");
        sb.Append(".recently-closed-list{display:grid;grid-template-columns:repeat(auto-fill,minmax(220px,1fr));gap:8px;margin-bottom:36px;}");
        sb.Append($".recently-closed-pill{{display:block;min-width:0;padding:9px 14px;border:1px solid rgba(255,255,255,.14);border-radius:999px;background:{card};color:inherit;text-decoration:none;font-size:12px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;transition:background .45s ease;}}");
        sb.Append(".recently-closed-pill:hover{background:rgba(128,128,128,.28);}");
        sb.Append(".favorite-tile{position:relative;}");
        sb.Append($".icon.cached-site-icon{{background:{card};}}.icon.cached-site-icon img{{width:40px;height:40px;object-fit:contain;border-radius:8px;}}");
        sb.Append(".favorite-link{display:flex;flex-direction:column;align-items:center;text-decoration:none;color:inherit;}");
        sb.Append(".favorite-link .icon{margin-bottom:4px;}");
        sb.Append(".favorite-name-input{width:92px;box-sizing:border-box;border:1px solid #0a84ff;border-radius:6px;padding:3px 5px;background:rgba(30,30,32,.92);color:#fff;font:inherit;font-size:11px;text-align:center;}");
        sb.Append($".favorite-context-menu{{position:fixed;z-index:30;display:none;min-width:150px;padding:6px;border-radius:10px;background:{popBg};box-shadow:0 12px 32px rgba(0,0,0,.35);}}");
        sb.Append(".favorite-context-menu.open{display:block;}");
        sb.Append(".favorite-context-menu button{display:block;width:100%;border:0;border-radius:7px;padding:8px 10px;text-align:left;background:transparent;color:inherit;cursor:pointer;font:inherit;font-size:12px;}");
        sb.Append(".favorite-context-menu button:hover,.favorite-context-menu button:focus-visible{background:rgba(128,128,128,.24);outline:none;}");
        sb.Append(".favorite-context-menu .remove-favorite{color:#ff6961;}");
        sb.Append(".favorite-dialog{position:fixed;inset:0;z-index:31;display:none;align-items:center;justify-content:center;background:rgba(0,0,0,.35);}");
        sb.Append(".favorite-dialog.open{display:flex;}");
        sb.Append($".favorite-dialog form{{width:min(360px,calc(100vw - 40px));padding:20px;border-radius:16px;background:{popBg};box-shadow:0 18px 48px rgba(0,0,0,.32);color:{fg};}}");
        sb.Append(".favorite-dialog label{display:block;margin-top:12px;font-size:12px;font-weight:600;}");
        sb.Append(".favorite-dialog input{width:100%;box-sizing:border-box;margin-top:5px;border:1px solid rgba(255,255,255,.18);border-radius:8px;padding:9px;background:rgba(0,0,0,.18);color:#fff;font:inherit;}");
        sb.Append(".favorite-dialog-actions{display:flex;justify-content:flex-end;gap:8px;margin-top:18px;}");
        sb.Append(".favorite-dialog-actions button{border:0;border-radius:8px;padding:8px 14px;cursor:pointer;font:inherit;font-weight:600;}");
        sb.Append(".favorite-dialog-actions .cancel{background:rgba(128,128,128,.22);color:inherit;}");
        sb.Append(".favorite-dialog-actions .save{background:#0a84ff;color:#fff;}");
        sb.Append($".label{{font-size:12px;color:{sub};text-align:center;max-width:92px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;font-weight:500;}}");
        sb.Append($".privacy{{background:{card};border-radius:16px;padding:18px 22px;max-width:720px;box-shadow:0 4px 14px rgba(0,0,0,0.08);display:flex;align-items:center;gap:14px;margin-bottom:36px;}}");
        sb.Append($".privacy-detail{{color:{sub};}}");
        // The Edit button is a sheer material, never a dark card or solid active chip.
        sb.Append("""
            #editBtn{
                position:fixed;right:24px;bottom:20px;z-index:10;
                --edit-edge:rgba(236,244,255,.54);--edit-ink:#fff;
                --edit-ink-shadow:0 1px 2px rgba(0,0,0,.56);
                border:1px solid var(--edit-edge);border-radius:999px;padding:8px 18px;
                font-size:13px;font-weight:600;cursor:pointer;color:var(--edit-ink);
                text-shadow:var(--edit-ink-shadow);
                background-color:rgba(255,255,255,.09);
                background-image:linear-gradient(145deg,rgba(255,255,255,.14),rgba(255,255,255,.03) 66%,transparent);
                backdrop-filter:blur(20px) saturate(1.3);
                box-shadow:inset 0 1px 0 rgba(255,255,255,.32);
                transition:transform .54s cubic-bezier(.16,1,.3,1),background-color .48s ease,border-color .48s ease;
            }
            .start-light:not(.has-wallpaper) #editBtn,.has-wallpaper.has-light-wallpaper #editBtn{
                --edit-edge:rgba(45,65,91,.34);--edit-ink:#172133;--edit-ink-shadow:none;
            }
            #editBtn:hover{background-color:rgba(255,255,255,.20);}
            @media(hover:hover) and (pointer:fine){#editBtn:hover{transform:scale(1.02);}}
            #editBtn:active{transform:scale(1.04);transition-duration:.12s,.48s,.48s;}
            #editBtn.zoom-click{animation:edit-zoom-click .4s cubic-bezier(.16,1,.3,1);}
            @keyframes edit-zoom-click{0%,20%{transform:scale(1.04);}}
            body.no-button-motion #editBtn{transform:none;animation:none;transition-property:background-color,border-color;}
            #editBtn.active{background-color:rgba(73,151,245,.13);border-color:#5da8ff;}
            #editBtn.active:hover{background-color:rgba(73,151,245,.20);}
            #editBtn:focus-visible{outline:2px solid #0a84ff;outline-offset:2px;}
            @media(prefers-reduced-transparency:reduce){#editBtn{backdrop-filter:none;}}
            @media(prefers-reduced-motion:reduce){#editBtn,#editBtn:hover,#editBtn:active,#editBtn.zoom-click{transition:none;transform:none;animation:none;}}
            @media(forced-colors:active){
                #editBtn,#editBtn:hover,#editBtn.active,#editBtn.active:hover{
                    background:ButtonFace;border-color:ButtonText;color:ButtonText;text-shadow:none;
                    box-shadow:none;backdrop-filter:none;
                }
                #editBtn:focus-visible{outline-color:Highlight;}
                #editBtn,#editBtn:hover,#editBtn:active,#editBtn.zoom-click{transform:none;animation:none;transition:none;}
            }
            """);
        sb.Append($"#editPopover{{position:fixed;right:24px;bottom:64px;z-index:11;box-sizing:border-box;width:min(264px,calc(100vw - 48px));max-height:calc(100vh - 76px);overflow:auto;background:{editOpaque};--edit-thumb:{editThumb};--edit-thumb-hover:{editThumbHover};color:{fg};border:1px solid {glassEdge};border-radius:24px;padding:9px;box-shadow:0 10px 30px rgba(0,0,0,.22);opacity:0;transform-origin:right bottom;transform:translateY(6px) scale(.98);pointer-events:none;transition:opacity .48s ease,transform .48s ease;}}");
        // The fallback is fully solid unless a compositor is available and Windows permits effects.
        if (OpticalGlassAllowed())
            sb.Append($"@supports (backdrop-filter:blur(1px)){{#editPopover{{background:{editFrost};backdrop-filter:blur(22px) saturate(1.28);box-shadow:inset 0 1px 0 rgba(255,255,255,.22),0 12px 30px rgba(0,0,0,.24);}}}}");
        sb.Append($"@media(prefers-reduced-transparency:reduce){{#editPopover{{background:{editOpaque};backdrop-filter:none;}}}}");
        sb.Append("#editPopover.open{opacity:1;transform:translateY(0) scale(1);pointer-events:auto;}");
        sb.Append("#editPopover[aria-hidden='true']{visibility:hidden;}");
        sb.Append(".pop-title{font-size:12px;font-weight:600;opacity:.75;margin:4px 5px 5px;}");
        sb.Append("""
            #startPageExtras{margin-top:10px;}
            #startPageEgg{margin-top:6px;}
            .meridian-snow{position:fixed;inset:0;overflow:hidden;pointer-events:none;z-index:10;}
            .meridian-snow span{position:absolute;top:-2rem;color:#fff;text-shadow:0 1px 3px #435d85;
                animation:meridian-snowfall 2.4s ease-in both;}
            @keyframes meridian-snowfall{0%{opacity:0;transform:translateY(-5vh);}15%{opacity:.95;}
                82%{opacity:.85;}100%{opacity:0;transform:translate(32px,105vh);}}
            @media(prefers-reduced-motion:reduce), (forced-colors:active){.meridian-snow{display:none;}}
            """);
        sb.Append(".bg-option{padding:9px 6px 3px;border-top:1px solid rgba(128,128,128,.24);margin-top:6px;font-size:13px;}");
        sb.Append(".bg-option label{display:flex;align-items:center;gap:8px;cursor:pointer;}");
        sb.Append("#editPopover input[type=checkbox]{width:15px;height:15px;margin:0;flex:none;accent-color:#0878ef;cursor:pointer;}");
        sb.Append(".sec-icon{width:16px;text-align:center;opacity:.67;}");
        sb.Append("@media(prefers-reduced-motion:reduce){#editPopover{transition:none;}}");
        sb.Append(".sec-row{display:flex;align-items:center;gap:8px;padding:5px 6px;border-radius:8px;font-size:13px;cursor:grab;}");
        sb.Append(".sec-row:hover{background:rgba(128,128,128,0.12);}");
        sb.Append(".sec-row.dragging{opacity:0.45;}");
        sb.Append(".sec-row.drop-before{box-shadow:0 -2px #0a84ff;}");
        sb.Append(".sec-row.drop-after{box-shadow:0 2px #0a84ff;}");
        sb.Append(".drag-grip{opacity:0.55;cursor:grab;user-select:none;}");
        sb.Append(".move-actions{display:flex;gap:2px;margin-left:auto;opacity:0;}.sec-row:hover .move-actions,.sec-row:focus-within .move-actions{opacity:1;}");
        sb.Append(".move-actions button{border:0;border-radius:6px;padding:2px 6px;color:inherit;background:rgba(128,128,128,0.14);cursor:pointer;}");
        sb.Append(".move-actions button:hover{background:rgba(128,128,128,0.28);}");
        sb.Append(".bg-row{display:flex;gap:8px;overflow-x:auto;overflow-y:hidden;padding:6px 2px 8px;scroll-padding-inline:2px;scrollbar-width:thin;scrollbar-color:var(--edit-thumb) transparent;}");
        sb.Append(".bg-row:hover,.bg-row:focus-within{scrollbar-color:var(--edit-thumb-hover) transparent;}");
        sb.Append(".bg-row:focus-visible,.bg-thumb:focus-visible{outline:2px solid #0a84ff;outline-offset:-2px;}");
        sb.Append("@supports not (scrollbar-width:thin){.bg-row::-webkit-scrollbar{height:5px;}.bg-row::-webkit-scrollbar-track{background:transparent;}.bg-row::-webkit-scrollbar-thumb{background:var(--edit-thumb);border-radius:999px;}.bg-row:hover::-webkit-scrollbar-thumb,.bg-row:focus-within::-webkit-scrollbar-thumb{background:var(--edit-thumb-hover);}}");
        sb.Append("@media(forced-colors:active){#editPopover{background:Canvas;color:CanvasText;border-color:CanvasText;backdrop-filter:none;box-shadow:none;}.bg-row,.bg-row:hover,.bg-row:focus-within{scrollbar-color:auto;scrollbar-width:auto;}.bg-row:focus-visible,.bg-thumb:focus-visible{outline-color:Highlight;}}");
        sb.Append(".bg-thumb{width:102px;height:60px;border-radius:8px;flex:0 0 auto;cursor:pointer;border:2px solid transparent;position:relative;overflow:hidden;display:flex;align-items:center;justify-content:center;background:rgba(128,128,128,0.18);font-size:18px;}");
        sb.Append(".bg-thumb.active{border-color:#0a84ff;}");
        sb.Append("@media (hover:hover) and (pointer:fine) and (forced-colors:none){");
        sb.Append("body button[data-pointer-spot]:enabled:hover:not(:active), #editBtn[data-pointer-spot]:enabled:hover:not(:active), .favorite-context-menu button[data-pointer-spot]:enabled:hover:not(:active), .move-actions button[data-pointer-spot]:enabled:hover:not(:active){background-image:radial-gradient(circle 33px at var(--spot-x) var(--spot-y),rgba(255,255,255,.07),rgba(255,255,255,.028) 50%,transparent);}}");
        var pageClasses = (isDark ? "start-dark" : "start-light") +
            (bgEnabled ? " has-wallpaper" : "") +
            (bgEnabled && IsLightBuiltInWallpaper(activeBgId) ? " has-light-wallpaper" : "");
        var textShadow = StartPageTextPreference(Store.GetSetting("startpage_text_shadow", "auto"));
        var textBackground = StartPageTextPreference(Store.GetSetting("startpage_text_background", "auto"));
        sb.Append(".meridian-egg-note{position:fixed;z-index:12;left:50%;bottom:24px;transform:translateX(-50%);max-width:80vw;padding:10px 16px;border-radius:14px;background:#1d293a;color:#fff;border:1px solid #93a4bf;box-shadow:0 3px 14px #0004;font-size:13px;pointer-events:none}.meridian-egg-note:empty{display:none}@media(forced-colors:active){.meridian-egg-note{background:Canvas;color:CanvasText;border-color:CanvasText}}");
        sb.Append(StartPageDismissStyles);
        if (!MotionTokens.ShouldAnimate(Store)) pageClasses += " no-button-motion";
        sb.Append($"</style></head><body class='{pageClasses}' data-start-text-shadow='{textShadow}' data-start-text-background='{textBackground}'>");
        sb.Append("<div id='bgLayer'></div><div id='scrim'></div><div class='content'>");
        sb.Append($"<div class='meridian-mark' aria-label='Meridian'><img src='{logoUri}' alt='' /></div>");

        var sections = StartPageManager.GetSections(Store);
        foreach (var sec in sections.Where(s => s.Enabled))
        {
            sb.Append($"<section data-section='{sec.Id}'>");
            if (sec.Id == "favorites")
            {
                sb.Append("<h2>Favorites</h2><div class='grid'>");
                foreach (var b in Store.Bookmarks)
                {
                    var safeTitle = WebUtility.HtmlEncode(b.Title);
                    var safeUrl = WebUtility.HtmlEncode(b.Url);
                    var cachedIcon = Store.GetCachedFaviconDataUri(b.Url);
                    var letter = string.IsNullOrWhiteSpace(b.Title) ? "?" : b.Title.Trim()[0].ToString().ToUpperInvariant();
                    var hue = (uint)b.Title.GetHashCode() % 360;
                    var icon = cachedIcon is null ? "" : $"<img data-site-icon src='{cachedIcon}' alt=''/>";
                    sb.Append($"<div class='tile favorite-tile' data-favorite-url='{safeUrl}' data-favorite-title='{safeTitle}'><a class='favorite-link' href='{safeUrl}'><div class='icon letter-tile' style='--favorite-letter-color:hsl({hue},62%,48%)'><span class='favorite-initial' aria-hidden='true'>{WebUtility.HtmlEncode(letter)}</span>{icon}</div><span class='label'>{safeTitle}</span></a></div>");
                }
                sb.Append("</div>");
            }
            else if (sec.Id == "frequently_visited")
            {
                var dismissed = ReadStartPageDismissals(DismissedSuggestionSetting);
                var suggestions = Store.GetFrequentlyVisited(int.MaxValue)
                    .Where(row => !dismissed.Contains(SuggestionDismissId(row.Url)))
                    .Take(StartPageItemLimit).ToList();
                sb.Append("<h2>Suggestions for you</h2>");
                if (suggestions.Count == 0)
                    sb.Append("<div class='privacy'>Sites you visit often will appear here.</div>");
                else
                {
                    sb.Append("<div class='suggestion-grid'>");
                    foreach (var h in suggestions)
                    {
                        var safeTitle = WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(h.Title) ? h.Url : h.Title);
                        var safeUrl = WebUtility.HtmlEncode(h.Url);
                        var hue = (uint)h.Url.GetHashCode() % 360;
                        var site = Uri.TryCreate(h.Url, UriKind.Absolute, out var suggestionUri) ? suggestionUri.Host : h.Url;
                        var safeSite = WebUtility.HtmlEncode(site);
                        var icon = Store.GetCachedFaviconDataUri(h.Url);
                        var shortSite = site.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? site[4..] : site;
                        var initial = WebUtility.HtmlEncode(shortSite.Length > 0 ? shortSite[..1].ToUpperInvariant() : "?");
                        var image = icon is null ? "" : $"<img class='suggestion-icon' data-site-icon src='{icon}' alt='' />";
                        var mark = $"<span class='suggestion-mark' aria-hidden='true'><span class='suggestion-initial' style='background:hsl({hue},55%,45%)'>{initial}</span>{image}</span>";
                        AppendStartPageDismissibleItem(sb, "suggestion", SuggestionDismissId(h.Url), h.Url, safeTitle,
                            $"<a class='suggestion-card' href='{safeUrl}'>{mark}<span style='min-width:0'><span class='suggestion-title'>{safeTitle}</span><span class='suggestion-site'>{safeSite}</span></span></a>");
                    }
                    sb.Append("</div>");
                }
            }
            else if (sec.Id == "privacy_report")
            {
                sb.Append("<h2>Privacy Report</h2>");
                sb.Append("<div class='privacy'><span style='font-size:20px'>&#x1F6E1;</span><div><div style='font-weight:600;font-size:14px'>Tracking prevention is on</div>");
                sb.Append($"<div style='font-size:12px;color:{sub};margin-top:2px'>WebView2 Balanced tracking prevention is active.</div></div></div>");
            }
            else if (sec.Id == "reading_list")
            {
                AppendStartPageReadingList(sb);
            }
            else if (sec.Id == "recently_closed")
            {
                sb.Append("<h2>Recently Closed Tabs</h2>");
                var dismissed = ReadStartPageDismissals(DismissedClosedSetting);
                var closedTabs = _closedTabs.Where(row => !dismissed.Contains(ClosedDismissId(row.Id)))
                    .Take(StartPageItemLimit).ToList();
                if (closedTabs.Count == 0)
                {
                    sb.Append("<div class='privacy'><div>No recently closed tabs.</div></div>");
                }
                else
                {
                    sb.Append("<div class='recently-closed-list'>");
                    foreach (var closed in closedTabs)
                    {
                        var title = string.IsNullOrWhiteSpace(closed.Title)
                            ? closed.Uri.Host
                            : closed.Title;
                        var safeTitle = WebUtility.HtmlEncode(title);
                        var safeUrl = WebUtility.HtmlEncode(closed.Uri.AbsoluteUri);
                        AppendStartPageDismissibleItem(sb, "closed", ClosedDismissId(closed.Id), closed.Uri.AbsoluteUri, safeTitle,
                            $"<a class='recently-closed-pill' data-reopen-uri='{safeUrl}' href='{safeUrl}' title='{safeTitle}'><span class='recently-closed-title'>{safeTitle}</span></a>");
                    }
                    sb.Append("</div>");
                }
            }
            sb.Append("</section>");
        }

        sb.Append("</div>");
        sb.Append("<button id='editBtn' type='button' aria-controls='editPopover' aria-expanded='false' aria-label='Customize start page'>Edit</button>");
        sb.Append("<div id='editPopover' role='region' aria-label='Start Page settings' aria-hidden='true'><div class='pop-title'>Drag to reorder</div><div id='secList'>");
        foreach (var sec in sections)
        {
            var chk = sec.Enabled ? "checked" : "";
            var title = WebUtility.HtmlEncode(sec.Title);
            var icon = sec.Id switch
            {
                "favorites" => "&#9734;",
                "frequently_visited" => "&#9687;",
                "privacy_report" => "&#9671;",
                "reading_list" => "&#8734;",
                "recently_closed" => "&#9635;",
                _ => "&#183;"
            };
            sb.Append($"<div class='sec-row' draggable='true' data-id='{sec.Id}'><input type='checkbox' {chk} aria-label='Show {title}' /><span class='sec-icon' aria-hidden='true'>{icon}</span><span>{title}</span><span class='move-actions'><button type='button' data-move='-1' aria-label='Move {title} up'>↑</button><button type='button' data-move='1' aria-label='Move {title} down'>↓</button></span></div>");
        }
        sb.Append("</div><div class='bg-option'><label><input id='backgroundToggle' type='checkbox' " + (bgEnabled ? "checked" : "") + " /> Background Image</label></div>");
        sb.Append("<div class='bg-option'><label><input id='textShadowToggle' type='checkbox' role='switch' /> Text shadow</label>" +
            "<label><input id='textBackgroundToggle' type='checkbox' role='switch' /> Text background</label></div>");
        sb.Append("<div id='wallpaperScroller' class='bg-row' role='region' tabindex='0' aria-label='Wallpaper choices'><div id='pickBg' class='bg-thumb' role='button' tabindex='0' aria-label='Choose custom background'>+</div>");
        foreach (var id in new[] { "tahoe-dunes", "coastal-mist", "alpine-glow", "nordic-slate", "forest-canopy", "aurora-arc" })
        {
            var cls = bgEnabled && activeBgId == id ? "bg-thumb active" : "bg-thumb";
            var light = IsLightBuiltInWallpaper(id) ? " data-light-wallpaper='true'" : "";
            sb.Append($"<div class='{cls}' data-bg-id='{id}'{light} role='button' tabindex='0' aria-label='Use {id.Replace("-", " ")} background' style=\"background:{GetBuiltInWallpaperCss(id)}\"></div>");
        }
        foreach (var c in customBgs)
        {
            var cls = bgEnabled && activeBgId == c.Id ? "bg-thumb active" : "bg-thumb";
            var thumbName = Uri.EscapeDataString(Path.GetFileName(File.Exists(c.ThumbPath) ? c.ThumbPath : c.FullPath));
            var fullName = Uri.EscapeDataString(Path.GetFileName(c.FullPath));
            sb.Append($"<div class='{cls}' data-bg-id='{c.Id}' data-bg-full='https://meridian.backgrounds/{fullName}' role='button' tabindex='0' aria-label='Use custom background' style=\"background:url('https://meridian.backgrounds/{thumbName}') center/cover\"></div>");
        }
        sb.Append("</div><input id='bgFile' type='file' accept='image/*' hidden />");
        sb.Append("<details id='startPageExtras' class='pop-title'><summary style='cursor:pointer'>Extras</summary>" +
            "<details id='startPageEgg'><summary style='cursor:pointer'>Press F</summary><p>Respect paid to all the tabs we meant to come back to.</p></details>" +
            "</details></div>");
        sb.Append(BuildEditorScript());
        sb.Append(StartPageDismissScript);
        sb.Append("</body></html>");
        return sb.ToString();
    }

    private static string StartPageTextPreference(string value) => value is "on" or "off" ? value : "auto";

    private static void AppendStartPageWallpaperContrastCss(StringBuilder sb, bool isDark)
    {
        var surface = isDark ? "rgba(19,22,29,.78)" : "rgba(252,253,255,.86)";
        var hover = isDark ? "rgba(37,43,55,.94)" : "rgba(255,255,255,.95)";
        var solid = isDark ? "#191D27" : "#FDFDFF";
        var ink = isDark ? "#F7F8FC" : "#182033";
        var detail = isDark ? "#DFE6F2" : "#414C64";
        var edge = isDark ? "rgba(230,240,255,.19)" : "rgba(40,65,105,.18)";
        sb.Append($".has-wallpaper .content{{--wallpaper-text-surface:{surface};--wallpaper-text-hover:{hover};--wallpaper-text-solid:{solid};--wallpaper-text-ink:{ink};--wallpaper-text-detail:{detail};--wallpaper-text-edge:{edge};}}");
        sb.Append("""
            .has-wallpaper .content h2,.has-wallpaper .content .label,
            .has-wallpaper .content .privacy,.has-wallpaper .content .suggestion-card,
            .has-wallpaper .content .recently-closed-pill{
                color:var(--wallpaper-text-ink);background:var(--wallpaper-text-surface);
                box-shadow:inset 0 0 0 1px var(--wallpaper-text-edge),0 3px 9px #0002;
            }
            .has-wallpaper .content h2{width:fit-content;max-width:100%;box-sizing:border-box;padding:5px 10px;border-radius:10px;}
            .has-wallpaper .content .label{box-sizing:border-box;padding:2px 7px;border-radius:8px;font-weight:600;}
            .has-wallpaper .content .suggestion-site,.has-wallpaper .content .privacy .privacy-detail{color:var(--wallpaper-text-detail);}
            .has-wallpaper .content .suggestion-card:hover,.has-wallpaper .content .suggestion-card:focus-visible,
            .has-wallpaper .content .recently-closed-pill:hover,.has-wallpaper .content .recently-closed-pill:focus-visible,
            .has-wallpaper .content .favorite-link:hover .label,.has-wallpaper .content .favorite-link:focus-visible .label{
                background:var(--wallpaper-text-hover);
            }
            @media(forced-colors:none){
                .start-light:not(.has-wallpaper) .content h2,.start-light:not(.has-wallpaper) .content .label,
                .has-wallpaper.has-light-wallpaper .content h2,.has-wallpaper.has-light-wallpaper .content .label,
                .has-wallpaper.has-light-wallpaper .content .favorite-link:hover .label,
                .has-wallpaper.has-light-wallpaper .content .favorite-link:focus-visible .label{
                    color:#161a23;background:transparent;box-shadow:none;
                }
            }
            @media(forced-colors:none) and (prefers-contrast:no-preference){
                .has-wallpaper.has-open-wallpaper-labels .content h2,.has-wallpaper.has-open-wallpaper-labels .content .label,
                .has-wallpaper.has-open-wallpaper-labels .content .favorite-link:hover .label,
                .has-wallpaper.has-open-wallpaper-labels .content .favorite-link:focus-visible .label{
                    color:#101b2d;background:transparent;box-shadow:none;
                    text-shadow:0 1px 2px #fffe,0 0 4px #fffb;
                }
                .start-dark.has-wallpaper.has-open-wallpaper-labels .content h2,
                .start-dark.has-wallpaper.has-open-wallpaper-labels .content .label{
                    color:#f9fbff;text-shadow:0 1px 3px #09121bef,0 0 5px #09121bbd;
                }
            }
            @media(forced-colors:none){
                body[data-start-text-background="on"] .content :is(h2,.label){
                    box-sizing:border-box;padding:2px 7px;border-radius:8px;
                    color:#f7f8fc!important;background:rgba(19,22,29,.85)!important;
                    box-shadow:inset 0 0 0 1px rgba(230,240,255,.19),0 2px 8px #0002!important;
                }
                body[data-start-text-background="on"] .content h2{width:fit-content;max-width:100%;}
                body[data-start-text-background="off"] .content :is(h2,.label){
                    background:transparent!important;box-shadow:none!important;
                }
                body[data-start-text-shadow="on"] .content :is(h2,.label){
                    text-shadow:0 1px 2px #fffe,0 0 4px #fffb!important;
                }
                body.start-dark[data-start-text-shadow="on"] .content :is(h2,.label),
                body[data-start-text-background="on"][data-start-text-shadow="on"] .content :is(h2,.label){
                    text-shadow:0 1px 3px #09121bef,0 0 5px #09121bbd!important;
                }
                body[data-start-text-shadow="off"] .content :is(h2,.label){text-shadow:none!important;}
            }
            @media(forced-colors:none) and (prefers-reduced-transparency:reduce),
                  (forced-colors:none) and (prefers-contrast:more){
                body[data-start-text-background="on"] .content :is(h2,.label){background:#191d27!important;}
            }
            @media(prefers-reduced-transparency:reduce), (prefers-contrast:more){
                .has-wallpaper .content{--wallpaper-text-surface:var(--wallpaper-text-solid);--wallpaper-text-hover:var(--wallpaper-text-solid);}
            }
            @media(prefers-reduced-motion:reduce){
                #bgLayer,#scrim,.has-wallpaper .content .suggestion-card,.has-wallpaper .content .recently-closed-pill{transition:none;}
            }
            @media(forced-colors:active){
                #bgLayer,#scrim{display:none;}
                .has-wallpaper .content h2,.has-wallpaper .content .label,.has-wallpaper .content .privacy,
                .has-wallpaper .content .suggestion-card,.has-wallpaper .content .recently-closed-pill{
                    background:Canvas;color:CanvasText;box-shadow:none;
                }
            }
            """);
    }
    private static string BuildEditorScript() => """
        <script>
        (() => {
          let litButton = null;
          function clearSpot() {
            litButton?.removeAttribute("data-pointer-spot");
            litButton = null;
          }
          document.addEventListener("pointermove", e => {
            const button = e.pointerType === "mouse" && !e.buttons && e.target instanceof Element
              ? e.target.closest("button:enabled") : null;
            if (button !== litButton) clearSpot();
            if (!button) return;
            const r = button.getBoundingClientRect();
            button.style.setProperty("--spot-x", (e.clientX - r.left) + "px");
            button.style.setProperty("--spot-y", (e.clientY - r.top) + "px");
            button.setAttribute("data-pointer-spot", "");
            litButton = button;
          }, { passive: true });
          document.documentElement.addEventListener("pointerleave", clearSpot);
          document.addEventListener("pointercancel", clearSpot);
          document.addEventListener("pointerdown", clearSpot);
          window.addEventListener("blur", clearSpot);
          const key = "meridian.startpage.editor.v1";
          const hasHost = !!window.chrome?.webview;
          const content = document.querySelector(".content");
          const editBtn = document.getElementById("editBtn");
          editBtn.addEventListener("click", () => {
            if (document.body.classList.contains("no-button-motion") ||
                matchMedia("(prefers-reduced-motion:reduce), (forced-colors:active)").matches) return;
            editBtn.classList.remove("zoom-click");
            void editBtn.offsetWidth;
            editBtn.classList.add("zoom-click");
          });
          editBtn.addEventListener("animationend", event => {
            if (event.animationName === "edit-zoom-click") editBtn.classList.remove("zoom-click");
          });
          const popover = document.getElementById("editPopover");
          const bgLayer = document.getElementById("bgLayer");
          const scrimLayer = document.getElementById("scrim");
          const bgFile = document.getElementById("bgFile");
          const backgroundToggle = document.getElementById("backgroundToggle");
          const textShadowToggle = document.getElementById("textShadowToggle");
          const textBackgroundToggle = document.getElementById("textBackgroundToggle");
          const rows = [...document.querySelectorAll(".sec-row")];
          const labels = {
            favorites: "Favorites",
            frequently_visited: "Suggestions",
            privacy_report: "Privacy Report",
            reading_list: "Reading List",
            recently_closed: "Recently Closed Tabs"
          };
          const initial = {
            order: rows.map(row => row.dataset.id),
            enabled: Object.fromEntries(rows.map(row => [
              row.dataset.id,
              row.querySelector('input[type="checkbox"]').checked
            ])),
            backgroundEnabled: backgroundToggle.checked,
            textShadow: document.body.dataset.startTextShadow,
            textBackground: document.body.dataset.startTextBackground,
            backgroundId:
              document.querySelector(".bg-thumb.active[data-bg-id]")?.dataset.bgId ||
              "tahoe-dunes",
            customBackground: ""
          };
          let state = initial;
          if (!hasHost) {
            try {
              const saved = JSON.parse(localStorage.getItem(key));
              if (saved?.order) {
                state = {
                  ...initial,
                  ...saved,
                  enabled: { ...initial.enabled, ...saved.enabled }
                };
              }
            } catch {
              state = initial;
            }
          }

          const save = () => {
            if (!hasHost) localStorage.setItem(key, JSON.stringify(state));
          };
          const post = message => {
            if (hasHost) window.chrome.webview.postMessage(JSON.stringify(message));
          };
          const bookmarkKey = "meridian.startpage.bookmarks.v1";
          let bookmarkState = { renamed: {}, removed: [], added: [] };
          if (!hasHost) {
            try {
              bookmarkState = {
                renamed: {},
                removed: [],
                added: [],
                ...JSON.parse(localStorage.getItem(bookmarkKey))
              };
            } catch {
              bookmarkState = { renamed: {}, removed: [], added: [] };
            }
          }
          const saveBookmarks = () => {
            if (!hasHost)
              localStorage.setItem(bookmarkKey, JSON.stringify(bookmarkState));
          };
          document.body.insertAdjacentHTML("beforeend", `
            <div id="favoriteContextMenu" class="favorite-context-menu" role="menu">
              <button type="button" data-action="edit" role="menuitem">Edit name</button>
              <button type="button" data-action="remove" class="remove-favorite" role="menuitem">Remove favorite</button>
              <button type="button" data-action="add" role="menuitem">Add favorite</button>
            </div>
            <div id="favoriteDialog" class="favorite-dialog" role="dialog" aria-modal="true" aria-labelledby="favoriteDialogTitle">
              <form>
                <h2 id="favoriteDialogTitle">Add favorite</h2>
                <label>Title<input name="title" maxlength="200" required /></label>
                <label>URL<input name="url" type="url" required placeholder="https://example.com" /></label>
                <div class="favorite-dialog-actions">
                  <button type="button" class="cancel">Cancel</button>
                  <button type="submit" class="save">Add favorite</button>
                </div>
              </form>
            </div>
          `);
          const favoriteMenu = document.getElementById("favoriteContextMenu");
          const favoriteDialog = document.getElementById("favoriteDialog");
          const favoriteForm = favoriteDialog.querySelector("form");
          let currentFavoriteTile = null;

          const closeFavoriteMenu = () => {
            favoriteMenu.classList.remove("open");
            currentFavoriteTile = null;
          };
          const openFavoriteMenu = (tile, event) => {
            event.preventDefault();
            event.stopPropagation();
            currentFavoriteTile = tile;
            favoriteMenu.style.left = `${Math.min(event.clientX, window.innerWidth - 170)}px`;
            favoriteMenu.style.top = `${Math.min(event.clientY, window.innerHeight - 125)}px`;
            favoriteMenu.classList.add("open");
            favoriteMenu.querySelector("button").focus();
          };
          const showDecodedSiteIcon = image => {
            if (!image?.matches?.("img[data-site-icon]")) return;
            const ready = image.complete && image.naturalWidth > 0;
            image.toggleAttribute("data-icon-ready", ready);
            if (image.parentElement?.matches(".icon")) {
              image.parentElement.classList.toggle("cached-site-icon", ready);
              image.parentElement.classList.toggle("letter-tile", !ready);
            }
          };
          document.addEventListener("load", event => showDecodedSiteIcon(event.target), true);
          document.addEventListener("error", event => showDecodedSiteIcon(event.target), true);
          document.querySelectorAll("img[data-site-icon]").forEach(showDecodedSiteIcon);
          const paintFavoriteIcon = (icon, source) => {
            if (!icon) return;
            const old = icon.querySelector("img[data-site-icon]");
            if (typeof source !== "string" || !source.startsWith("data:image/")) {
              old?.remove();
              icon.classList.remove("cached-site-icon");
              icon.classList.add("letter-tile");
              return;
            }
            if (old?.getAttribute("src") === source) return;
            old?.remove();
            const image = document.createElement("img");
            image.dataset.siteIcon = "";
            image.alt = "";
            image.src = source;
            icon.append(image);
            showDecodedSiteIcon(image);
          };
          const createFavoriteTile = ({ url, title, icon: imageSource }) => {
            const tile = document.createElement("div");
            tile.className = "tile favorite-tile";
            tile.dataset.favoriteUrl = url;
            tile.dataset.favoriteTitle = title;
            const link = document.createElement("a");
            link.className = "favorite-link";
            link.href = url;
            const icon = document.createElement("div");
            icon.className = "icon letter-tile";
            let hash = 0;
            for (let index = 0; index < url.length; index++)
              hash = (hash * 31 + url.charCodeAt(index)) | 0;
            icon.style.setProperty("--favorite-letter-color", `hsl(${Math.abs(hash) % 360},62%,48%)`);
            const initial = document.createElement("span");
            initial.className = "favorite-initial";
            initial.setAttribute("aria-hidden", "true");
            initial.textContent = title.trim()[0]?.toUpperCase() || "?";
            icon.append(initial);
            paintFavoriteIcon(icon, imageSource);
            const label = document.createElement("span");
            label.className = "label";
            label.textContent = title;
            link.append(icon, label);
            tile.append(link);
            bindFavoriteTile(tile);
            return tile;
          };
          const applyFavoriteState = () => {
            document.querySelectorAll(".favorite-tile").forEach(tile => {
              const url = tile.dataset.favoriteUrl;
              if (bookmarkState.removed.includes(url)) {
                tile.remove();
                return;
              }
              const title = bookmarkState.renamed[url];
              if (title) {
                tile.dataset.favoriteTitle = title;
                tile.querySelector(".label").textContent = title;
              }
            });
            bookmarkState.added.forEach(item => {
              if (document.querySelector(`[data-favorite-url="${item.url}"]`)) return;
              const grid = document.querySelector(
                'section[data-section="favorites"] .grid'
              );
              if (grid) grid.append(createFavoriteTile(item));
            });
          };
          const renameFavorite = (tile, title, label) => {
            const cleanTitle = title.trim().slice(0, 200);
            if (!cleanTitle) return;
            const url = tile.dataset.favoriteUrl;
            tile.dataset.favoriteTitle = cleanTitle;
            label.textContent = cleanTitle;
            bookmarkState.renamed[url] = cleanTitle;
            saveBookmarks();
            post({ type: "renameBookmark", url, title: cleanTitle });
          };
          const removeFavorite = tile => {
            const url = tile.dataset.favoriteUrl;
            if (!bookmarkState.removed.includes(url))
              bookmarkState.removed.push(url);
            saveBookmarks();
            post({ type: "removeBookmark", url });
            tile.remove();
          };
          const startFavoriteRename = tile => {
            const label = tile.querySelector(".label");
            const input = document.createElement("input");
            input.className = "favorite-name-input";
            input.value = tile.dataset.favoriteTitle;
            input.setAttribute("aria-label", "Favorite name");
            label.replaceWith(input);
            input.focus();
            input.select();
            let finished = false;
            const finish = save => {
              if (finished) return;
              finished = true;
              if (save) renameFavorite(tile, input.value, label);
              input.replaceWith(label);
            };
            input.addEventListener("keydown", keyEvent => {
              if (keyEvent.key === "Enter") {
                keyEvent.preventDefault();
                finish(true);
              } else if (keyEvent.key === "Escape") {
                keyEvent.preventDefault();
                finish(false);
              }
            });
            input.addEventListener("blur", () => finish(true));
          };
          const showAddFavoriteDialog = () => {
            favoriteForm.reset();
            favoriteDialog.classList.add("open");
            favoriteForm.elements.title.focus();
          };
          const bindFavoriteTile = tile => {
            tile.querySelector(".icon").addEventListener("contextmenu", event =>
              openFavoriteMenu(tile, event)
            );
          };
          favoriteMenu.addEventListener("click", event => {
            const action = event.target.dataset.action;
            if (!action) return;
            if (action === "edit" && currentFavoriteTile)
              startFavoriteRename(currentFavoriteTile);
            else if (action === "remove" && currentFavoriteTile)
              removeFavorite(currentFavoriteTile);
            else if (action === "add")
              showAddFavoriteDialog();
            closeFavoriteMenu();
          });
          favoriteForm.addEventListener("submit", event => {
            event.preventDefault();
            const title = favoriteForm.elements.title.value.trim().slice(0, 200);
            const url = favoriteForm.elements.url.value.trim();
            let parsed;
            try {
              parsed = new URL(url);
            } catch {
              return;
            }
            if (!["http:", "https:"].includes(parsed.protocol)) return;
            const item = { url: parsed.href, title };
            if (!hasHost) {
              const existingTile = [...document.querySelectorAll(".favorite-tile")]
                .find(tile => tile.dataset.favoriteUrl === item.url);
              if (existingTile) {
                renameFavorite(
                  existingTile,
                  item.title,
                  existingTile.querySelector(".label")
                );
              } else {
                bookmarkState.added.push(item);
                saveBookmarks();
                const grid = document.querySelector(
                  'section[data-section="favorites"] .grid'
                );
                if (grid) grid.append(createFavoriteTile(item));
              }
            }
            post({ type: "addBookmark", ...item });
            favoriteDialog.classList.remove("open");
          });
          favoriteDialog.querySelector(".cancel").addEventListener("click", () =>
            favoriteDialog.classList.remove("open")
          );
          document.addEventListener("click", event => {
            if (!favoriteMenu.contains(event.target)) closeFavoriteMenu();
          });
          document.addEventListener("keydown", event => {
            if (event.key === "Escape") {
              closeFavoriteMenu();
              favoriteDialog.classList.remove("open");
            }
          });
          document.querySelectorAll(".favorite-tile").forEach(bindFavoriteTile);
          applyFavoriteState();
          document.querySelectorAll("[data-reopen-uri]").forEach(anchor =>
            anchor.addEventListener("click", event => {
              if (!hasHost) return;
              event.preventDefault();
              post({ type: "reopenClosed", uri: anchor.dataset.reopenUri });
            })
          );
          const wallpaperScroller = document.getElementById("wallpaperScroller");
          wallpaperScroller.addEventListener("wheel", event => {
            // Keep native sideways trackpad and Shift+wheel scrolling. Let the containing
            // popover scroll vertically when the wallpaper row reaches its end.
            if (event.ctrlKey || event.shiftKey || Math.abs(event.deltaX) >= Math.abs(event.deltaY)) return;
            const maximum = wallpaperScroller.scrollWidth - wallpaperScroller.clientWidth;
            const before = wallpaperScroller.scrollLeft;
            if (maximum <= 0 || (event.deltaY < 0 && before <= 0) ||
                (event.deltaY > 0 && before >= maximum - 1)) return;
            const unit = event.deltaMode === 1 ? 16 : event.deltaMode === 2 ? wallpaperScroller.clientWidth : 1;
            wallpaperScroller.scrollLeft = Math.max(0, Math.min(maximum, before + event.deltaY * unit));
            event.preventDefault();
          }, { passive: false });
          wallpaperScroller.addEventListener("keydown", event => {
            if (event.target !== wallpaperScroller || event.altKey || event.ctrlKey || event.metaKey) return;
            let next = wallpaperScroller.scrollLeft;
            switch (event.key) {
              case "ArrowLeft": next -= 110; break;
              case "ArrowRight": next += 110; break;
              case "Home": next = 0; break;
              case "End": next = wallpaperScroller.scrollWidth; break;
              default: return;
            }
            wallpaperScroller.scrollLeft = next;
            event.preventDefault();
          });
          const setOpen = open => {
            popover.classList.toggle("open", open);
            popover.setAttribute("aria-hidden", String(!open));
            editBtn.setAttribute("aria-expanded", String(open));
            editBtn.classList.toggle("active", open);
          };
          const ensureSection = id => {
            let wrapper = content.querySelector(`section[data-section="${id}"]`);
            if (wrapper) return wrapper;
            wrapper = document.createElement("section");
            wrapper.dataset.section = id;
            const heading = document.createElement("h2");
            heading.textContent = labels[id];
            const empty = document.createElement("div");
            empty.className = "privacy";
            empty.textContent = id === "reading_list"
              ? "No saved Reading List items yet."
              : "No recently closed tabs.";
            wrapper.append(heading, empty);
            content.append(wrapper);
            return wrapper;
          };
          const applySections = () => {
            state.order.forEach(id => {
              const wrapper = ensureSection(id);
              wrapper.hidden = !state.enabled[id];
              content.append(wrapper);
            });
            rows.forEach(row => {
              row.querySelector('input[type="checkbox"]').checked =
                state.enabled[row.dataset.id];
            });
          };
          if (hasHost) {
            let savedSectionRevision = 0;
            window.meridianRefreshSavedSections = snapshot => {
              if (!snapshot || snapshot.revision < savedSectionRevision) return false;
              const favoritesSection = ensureSection("favorites");
              let grid = favoritesSection.querySelector(".grid");
              if (!grid) {
                grid = document.createElement("div");
                grid.className = "grid";
                favoritesSection.querySelector(".privacy")?.remove();
                favoritesSection.append(grid);
              }
              const incoming = new Map(snapshot.favorites.map(item => [item.url, item]));
              const visible = new Set();
              for (const tile of grid.querySelectorAll(".favorite-tile")) {
                const key = tile.dataset.favoriteUrl;
                const item = incoming.get(key);
                if (!item || visible.has(key)) { tile.remove(); continue; }
                if (tile.dataset.favoriteTitle !== item.title) {
                  tile.dataset.favoriteTitle = item.title;
                  tile.querySelector(".label").textContent = item.title;
                }
                paintFavoriteIcon(tile.querySelector(".icon"), item.icon);
                visible.add(key);
              }
              for (const item of incoming.values())
                if (!visible.has(item.url)) grid.append(createFavoriteTile(item));
              const readingSection = ensureSection("reading_list");
              // Reading rows come only from the host-generated, encoded Start Page renderer.
              readingSection.innerHTML = snapshot.reading;
              state.enabled.favorites = snapshot.enabled.favorites;
              state.enabled.reading_list = snapshot.enabled.reading_list;
              savedSectionRevision = snapshot.revision;
              applySections();
              return true;
            };
          }
          document.addEventListener("click", event => {
            const remove = event.target?.closest?.("button[data-remove-reading]");
            if (!hasHost || !remove?.closest("section[data-section='reading_list']")) return;
            post({type:"removeReadingList", url:remove.dataset.removeReading});
          });

          const setSection = (id, enabled) => {
            state.enabled[id] = enabled;
            save();
            applySections();
            post({ type: "toggleSection", id, enabled });
          };
          const reorder = (id, requestedIndex) => {
            const next = state.order.filter(item => item !== id);
            const index = Math.max(0, Math.min(requestedIndex, next.length));
            next.splice(index, 0, id);
            state.order = next;
            save();
            applySections();
            post({ type: "reorderSection", id, index });
          };
          const textMode = value => value === "on" || value === "off" ? value : "auto";
          const forcedColors = matchMedia("(forced-colors:active)");
          const applyTextOptions = () => {
            const shadow = textMode(state.textShadow);
            const backing = textMode(state.textBackground);
            document.body.dataset.startTextShadow = shadow;
            document.body.dataset.startTextBackground = backing;
            const label = content.querySelector("h2,.label");
            const computed = label ? getComputedStyle(label) : null;
            const color = computed?.backgroundColor;
            const hasBackground = !!color && color !== "transparent" && !/^rgba\([^)]*,\s*0\)$/.test(color);
            textShadowToggle.checked = !forcedColors.matches && (shadow === "auto"
              ? !!computed && computed.textShadow !== "none" : shadow === "on");
            textBackgroundToggle.checked = forcedColors.matches || (backing === "auto" ? hasBackground : backing === "on");
            textShadowToggle.disabled = textBackgroundToggle.disabled = forcedColors.matches;
          };
          const bindTextOption = (toggle, stateKey) => toggle.addEventListener("change", () => {
            state[stateKey] = toggle.checked ? "on" : "off";
            applyTextOptions();
            save();
            post({ type: "setTextOption", id: stateKey, enabled: toggle.checked });
          });
          bindTextOption(textShadowToggle, "textShadow");
          bindTextOption(textBackgroundToggle, "textBackground");
          forcedColors.addEventListener("change", applyTextOptions);
          let wallpaperContrastRevision = 0;
          const applyWallpaperContrast = (thumb, customSource) => {
            const revision = ++wallpaperContrastRevision;
            document.body.classList.toggle("has-light-wallpaper",
              state.backgroundEnabled && thumb?.dataset.lightWallpaper === "true");
            document.body.classList.remove("has-open-wallpaper-labels");
            applyTextOptions();
            if (!state.backgroundEnabled || thumb?.dataset.lightWallpaper === "true" || !customSource) return;
            const local = customSource.startsWith("https://meridian.backgrounds/");
            if (!local && !/^data:image\/[a-z0-9.+-]+;base64,/i.test(customSource)) return;
            const image = new Image();
            if (local) image.crossOrigin = "anonymous";
            image.onload = () => {
              if (revision !== wallpaperContrastRevision) return;
              try {
                // Examine only a small, in-memory color sample of the already selected wallpaper.
                // A handful of illustrated details may be dark; dark/busy surfaces or failed reads keep the backing.
                const canvas = document.createElement("canvas");
                canvas.width = canvas.height = 72;
                const ctx = canvas.getContext("2d", { willReadFrequently: true });
                if (!ctx) return;
                ctx.drawImage(image, 0, 0, canvas.width, canvas.height);
                const pixels = ctx.getImageData(0, 0, canvas.width, canvas.height).data;
                const mode = wallpaperLabelMode(pixels);
                document.body.classList.toggle("has-light-wallpaper", mode === "uniform");
                document.body.classList.toggle("has-open-wallpaper-labels", mode === "open");
                applyTextOptions();
              } catch { /* A failed read leaves the contrast backing in place. */ }
            };
            image.src = customSource;
          };
          const wallpaperLabelMode = pixels => {
            if (!pixels.length || pixels.length % 4 !== 0) return "backed";
            let darkest = 255, brightest = 0, shadowCount = 0;
            const lightness = [];
            const linear = byte => {
              const value = byte / 255;
              return value <= .04045 ? value / 12.92 : ((value + .055) / 1.055) ** 2.4;
            };
            const table = Array.from({length:256}, (_, i) => linear(i));
            for (let i = 0; i < pixels.length; i += 4) {
              if (pixels[i + 3] < 250) return "backed";
              const [r, g, b] = [pixels[i], pixels[i + 1], pixels[i + 2]];
              const brightness = r * .2126 + g * .7152 + b * .0722;
              darkest = Math.min(darkest, brightness);
              brightest = Math.max(brightest, brightness);
              const luminance = table[r] * .2126 + table[g] * .7152 + table[b] * .0722;
              if (luminance < .10) shadowCount++;
              lightness.push(luminance);
            }
            if (darkest >= 196 && brightest - darkest <= 44) return "uniform";
            lightness.sort((a, b) => a - b);
            const q = fraction => lightness[Math.floor((lightness.length - 1) * fraction)];
            return q(.25) >= .17 && q(.50) >= .23 && shadowCount <= lightness.length * .12
              ? "open" : "backed";
          };
          const applyBackground = () => {
            document.body.classList.toggle("has-wallpaper", state.backgroundEnabled);
            backgroundToggle.checked = state.backgroundEnabled;
            scrimLayer.style.opacity = state.backgroundEnabled ? "1" : "0";
            document.querySelectorAll(".bg-thumb[data-bg-id]").forEach(thumb =>
              thumb.classList.toggle(
                "active",
                state.backgroundEnabled && state.backgroundId === thumb.dataset.bgId
              )
            );
            if (!state.backgroundEnabled) {
              applyWallpaperContrast(null, null);
              bgLayer.style.removeProperty("background");
              return;
            }
            if (state.backgroundId === "custom" && state.customBackground) {
              applyWallpaperContrast(null, state.customBackground);
              bgLayer.style.background = getComputedStyle(document.body).backgroundColor;
              bgLayer.style.backgroundImage = `url("${state.customBackground}")`;
              bgLayer.style.backgroundSize = "cover";
              bgLayer.style.backgroundPosition = "center";
              return;
            }
            const thumb = document.querySelector(
              `.bg-thumb[data-bg-id="${state.backgroundId}"]`
            );
            applyWallpaperContrast(thumb, thumb?.dataset.bgFull);
            if (thumb) {
              const fullImage = thumb.dataset.bgFull;
              bgLayer.style.background = fullImage
                ? `url("${fullImage}") center / cover no-repeat fixed`
                : thumb.style.background;
              bgLayer.style.backgroundPosition = "center";
            }
          };
          const selectBackground = id => {
            state.backgroundEnabled = true;
            state.backgroundId = id;
            save();
            applyBackground();
            post({ type: "selectBg", id });
          };

          editBtn.addEventListener("click", () =>
            setOpen(!popover.classList.contains("open"))
          );
          document.addEventListener("keydown", event => {
            if (event.key === "Escape") setOpen(false);
          });
          document.addEventListener("click", event => {
            if (
              popover.classList.contains("open") &&
              !popover.contains(event.target) &&
              event.target !== editBtn
            ) setOpen(false);
          });

          let dragId = null;
          rows.forEach(row => {
            const id = row.dataset.id;
            row.querySelector('input[type="checkbox"]').addEventListener(
              "change",
              event => setSection(id, event.target.checked)
            );
            row.addEventListener("dragstart", event => {
              dragId = id;
              row.classList.add("dragging");
              event.dataTransfer.effectAllowed = "move";
              event.dataTransfer.setData("text/plain", id);
            });
            row.addEventListener("dragend", () => {
              dragId = null;
              row.classList.remove("dragging");
              document.querySelectorAll(".drop-before,.drop-after").forEach(item =>
                item.classList.remove("drop-before", "drop-after")
              );
            });
            row.addEventListener("dragover", event => {
              event.preventDefault();
              if (!dragId || dragId === id) return;
              const rect = row.getBoundingClientRect();
              const after = event.clientY > rect.top + rect.height / 2;
              row.classList.toggle("drop-before", !after);
              row.classList.toggle("drop-after", after);
            });
            row.addEventListener("drop", event => {
              event.preventDefault();
              if (!dragId || dragId === id) return;
              const rect = row.getBoundingClientRect();
              const after = event.clientY > rect.top + rect.height / 2;
              const target = state.order.indexOf(id) + (after ? 1 : 0);
              reorder(dragId, target);
              dragId = null;
            });
            row.querySelectorAll("[data-move]").forEach(button =>
              button.addEventListener("click", () => {
                const target = state.order.indexOf(id) +
                  Number(button.dataset.move);
                reorder(id, target);
              })
            );
          });

          backgroundToggle.addEventListener("change", () => {
            state.backgroundEnabled = backgroundToggle.checked;
            save();
            applyBackground();
            post({ type: "toggleBg", enabled: state.backgroundEnabled });
          });
          document.querySelectorAll(".bg-thumb[data-bg-id]").forEach(thumb => {
            const select = () => selectBackground(thumb.dataset.bgId);
            thumb.addEventListener("click", select);
            thumb.addEventListener("keydown", event => {
              if (event.key === "Enter" || event.key === " ") {
                event.preventDefault();
                select();
              }
            });
          });
          const pickBg = document.getElementById("pickBg");
          const chooseFile = () => {
            if (hasHost) post({ type: "pickBg" });
            else bgFile.click();
          };
          pickBg.addEventListener("click", chooseFile);
          pickBg.addEventListener("keydown", event => {
            if (event.key === "Enter" || event.key === " ") {
              event.preventDefault();
              chooseFile();
            }
          });
          bgFile.addEventListener("change", () => {
            const file = bgFile.files[0];
            if (!file) return;
            const reader = new FileReader();
            reader.onload = () => {
              state.backgroundEnabled = true;
              state.backgroundId = "custom";
              state.customBackground = reader.result;
              save();
              applyBackground();
            };
            reader.readAsDataURL(file);
          });

          // Stay local to this generated page; never record or forward keys.
          const sequence = ["ArrowUp","ArrowUp","ArrowDown","ArrowDown","ArrowLeft","ArrowRight","ArrowLeft","ArrowRight","b","a"];
          let keyStep = 0, keyTime = 0, eggTimer;
          const eggNote = document.createElement("div");
          eggNote.id = "meridian-konami-egg";
          eggNote.className = "meridian-egg-note";
          eggNote.setAttribute("role", "status");
          document.body.append(eggNote);
          const showEggNote = text => {
            eggNote.textContent = text;
            clearTimeout(eggTimer);
            eggTimer = setTimeout(() => eggNote.textContent = "", 4500);
          };
          let snow;
          const shakeSnowGlobe = () => {
            showEggNote("Merry Christmas! No tabs were snowed in.");
            snow?.remove();
            if (matchMedia("(prefers-reduced-motion: reduce), (forced-colors: active)").matches) return;
            const layer = document.createElement("div");
            layer.className = "meridian-snow";
            layer.setAttribute("aria-hidden", "true");
            for (let i = 0; i < 20; i++) {
              const flake = document.createElement("span");
              flake.textContent = String.fromCodePoint(0x2744);
              flake.style.left = (i * 37 % 97) + "%";
              flake.style.fontSize = (10 + i * 7 % 15) + "px";
              flake.style.animationDelay = (i * 53 % 470) + "ms";
              layer.append(flake);
            }
            snow = layer;
            document.body.append(layer);
            setTimeout(() => layer.remove(), 3000);
          };
          // Treat the empty wallpaper like the glass of a snow globe.
          let shake = null;
          const editorOpen = () => editBtn.getAttribute("aria-expanded") === "true";
          const isBareWallpaper = element => element === document.body || element === document.documentElement ||
            element?.matches?.(".content,#bgLayer,#scrim");
          document.addEventListener("pointerdown", event => {
            shake = event.button === 0 && event.isPrimary && event.pointerType === "mouse" &&
              !editorOpen() && isBareWallpaper(event.target)
              ? { id:event.pointerId, x:event.clientX, y:event.clientY, at:performance.now(), direction:0, turns:0 }
              : null;
          }, {passive:true});
          document.addEventListener("pointermove", event => {
            if (!shake || event.pointerId !== shake.id) return;
            if (event.buttons !== 1 || editorOpen() || performance.now() - shake.at > 1300 ||
                Math.abs(event.clientY - shake.y) > 48) {
              shake = null;
              return;
            }
            const dx = event.clientX - shake.x;
            if (Math.abs(dx) < 24) return;
            const direction = Math.sign(dx);
            if (shake.direction && direction !== shake.direction) shake.turns++;
            shake.direction = direction;
            shake.x = event.clientX;
            if (shake.turns < 3) return;
            shake = null;
            shakeSnowGlobe();
          }, {passive:true});
          const stopShake = () => { shake = null; };
          document.addEventListener("pointerup", stopShake, {passive:true});
          document.addEventListener("pointercancel", stopShake, {passive:true});
          addEventListener("blur", stopShake);

          let secretLetters = "";
          document.addEventListener("keydown", event => {
            if (event.repeat || event.altKey || event.ctrlKey || event.metaKey || event.isComposing ||
                editorOpen() || event.target?.closest?.("input,textarea,select,[contenteditable],button,a,summary,[role=button]")) {
              secretLetters = "";
              return;
            }
            if (Date.now() - keyTime > 3500) {
              keyStep = 0;
              secretLetters = "";
            }
            keyTime = Date.now();
            const key = event.key.length === 1 ? event.key.toLowerCase() : event.key;
            secretLetters = /^[a-z]$/.test(key) ? (secretLetters + key).slice(-4) : "";
            if (secretLetters === "snow") {
              secretLetters = "";
              shakeSnowGlobe();
            } else if (secretLetters === "meow") {
              secretLetters = "";
              showEggNote(String.fromCodePoint(0x1F43E) + " QA cat walked across the keyboard. No bugs, just paws.");
            }
            keyStep = key === sequence[keyStep] ? keyStep + 1 : (key === sequence[0] ? 1 : 0);
            if (keyStep === sequence.length) {
              keyStep = 0;
              showEggNote("Achievement unlocked: +30 tab stamina.");
            }
          });
          applySections();
          applyBackground();
          setOpen(false);
        })();
        </script>
        """;

    private static bool IsLightBuiltInWallpaper(string id) =>
        id is "tahoe-dunes" or "coastal-mist" or "alpine-glow";
    private static string GetBuiltInWallpaperCss(string id) => id switch
    {
        "tahoe-dunes" => "radial-gradient(circle at 18% 25%, #ffd6e0 0%, transparent 45%), radial-gradient(circle at 82% 20%, #fbcfe8 0%, transparent 42%), linear-gradient(155deg, #fde2e4 0%, #e2d1f9 55%, #c5b4e3 100%)",
        "coastal-mist" => "radial-gradient(circle at 22% 30%, #d8f3dc 0%, transparent 48%), radial-gradient(circle at 78% 65%, #bde0fe 0%, transparent 50%), linear-gradient(145deg, #e0f2fe 0%, #dbeafe 50%, #e2e8f0 100%)",
        "alpine-glow" => "radial-gradient(circle at 75% 22%, #fed7aa 0%, transparent 45%), radial-gradient(circle at 20% 75%, #ddd6fe 0%, transparent 50%), linear-gradient(160deg, #ffedd5 0%, #f5d0fe 55%, #c4b5fd 100%)",
        "nordic-slate" => "radial-gradient(circle at 30% 25%, #38bdf8 0%, transparent 45%), radial-gradient(circle at 75% 70%, #818cf8 0%, transparent 48%), linear-gradient(150deg, #1e293b 0%, #334155 55%, #0f172a 100%)",
        "forest-canopy" => "radial-gradient(circle at 25% 30%, #6ee7b7 0%, transparent 45%), radial-gradient(circle at 80% 75%, #2dd4bf 0%, transparent 48%), linear-gradient(150deg, #064e3b 0%, #0f766e 55%, #115e59 100%)",
        "aurora-arc" => "radial-gradient(circle at 70% 25%, #22d3ee 0%, transparent 42%), radial-gradient(circle at 25% 70%, #c084fc 0%, transparent 48%), linear-gradient(155deg, #1e1b4b 0%, #312e81 50%, #0f172a 100%)",
        _ => "linear-gradient(155deg, #fde2e4 0%, #e2d1f9 55%, #c5b4e3 100%)"
    };

    internal async Task SetThemeAsync(ElementTheme theme)
    {
        RootGrid.RequestedTheme = theme;
        ApplyChromePalette(null);
        var actualTheme = RootGrid.ActualTheme;
        AddressLoadProgress.Background = new SolidColorBrush(
            actualTheme == ElementTheme.Dark ? Color.FromArgb(255, 116, 126, 141) : Color.FromArgb(255, 200, 207, 216));
        foreach (var tab in Tabs)
        {
            tab.SetTheme(actualTheme, highContrast: _isHighContrast, brightHorizontal: !_appliedVerticalTabs,
                brightTabTitles: !_appliedVerticalTabs && _brightToolbarInkApplied);
            ApplyWebColorScheme(tab.Engine, theme);
        }

        if (ActiveTab is { } active)
        {
            if (IsStartPageUri(active.Engine.State.Uri))
                await active.Engine.NavigateAsync(StartPageUri);
            else if (!active.Engine.State.IsLoading && active.Engine.State.Uri is { } uri)
                _ = UpdateToolbarTintAsync(active, uri);
        }
    }

    private static void ApplyWebColorScheme(IBrowserTabEngine engine, ElementTheme theme)
    {
        if (engine is Engine.WebView2TabEngine webView)
            webView.SetPreferredColorScheme(theme == ElementTheme.Default ? null : theme == ElementTheme.Dark);
    }

    private async Task InitializeWorkspaceStartupAsync(bool skipSession)
    {
        try
        {
            await InitializeStartupTabsAsync(skipSession);
        }
        finally
        {
            _workspaceReady = Tabs.Count > 0;
            PersistWorkspaceSession();
        }
    }

    private async Task InitializeStartupTabsAsync(bool skipSession)
    {
        if (_initialWorkspaceWindow is { } assigned)
        {
            await RestoreWorkspaceWindowAsync(assigned);
            await UpdateExtensionsButtonVisibilityAsync();
            return;
        }
        if (_initialProfileUri is not null)
        {
            await OpenTabAsync(_initialProfileUri, activate: true);
            await UpdateExtensionsButtonVisibilityAsync();
            return;
        }
        var openingMode = Store.GetSetting("profile_window_behavior");
        var restoreSession = openingMode == "last_session" ||
            (openingMode.Length == 0 && _profileId == BrowserProfile.DefaultId);
        var startup = Store.GetSetting("startup_behavior");
        if (startup == "last_session") restoreSession = true;
        else if (startup is "new_window" or "start_page") restoreSession = false;
        var allowRestore = !skipSession && _trackProfileSession && !Store.SafeMode && Store.RestoreSessionOnLaunch;
        _previousWorkspace = allowRestore ? WorkspaceSessions.Read(Store) : null;
        if (restoreSession && _previousWorkspace is { Windows.Length: > 0 } workspace)
        {
            _previousWorkspace = null;
            var profile = GetCurrentProfile();
            // Register secondary windows before primary saves, so launch never rewrites
            // the disk snapshot with just its first window while the rest are loading.
            foreach (var saved in workspace.Windows.Skip(1))
                new MainWindow(profile, trackSession: false, settings: Store, workspaceWindow: saved).Activate();
            await RestoreWorkspaceWindowAsync(workspace.Windows[0]);
            await UpdateExtensionsButtonVisibilityAsync();
            Activate();
            return;
        }
        if (allowRestore && restoreSession && Store.LoadSession() is { TabUrls.Count: > 0 } session)
        {
            foreach (var raw in session.TabUrls)
            {
                var uri = Uri.TryCreate(raw, UriKind.Absolute, out var u) ? u : StartPageUri;
                await OpenTabAsync(uri, activate: false);
            }
            var idx = Math.Clamp(session.ActiveIndex, 0, Tabs.Count - 1);
            TabStrip.SelectedIndex = idx;
            await UpdateExtensionsButtonVisibilityAsync();
            return;
        }
        await OpenTabAsync(ResolveProfileDestination(openingMode));
        await UpdateExtensionsButtonVisibilityAsync();
    }

    private void UpdateTitleBarInsets()
    {
        if (TitleBarGrid.XamlRoot is null) return;
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized }) return;
        var scale = TitleBarGrid.XamlRoot.RasterizationScale;
        if (scale <= 0) scale = 1.0;

        if (UseSafariWindowButtons)
        {
            LeftPaddingColumn.Width = _sidebarDocked ? new GridLength(SidebarDockInset) : GridLength.Auto;
            RightPaddingColumn.Width = new GridLength(0);
        }
        else
        {
            var leftInset = Math.Max(0, AppWindow.TitleBar.LeftInset);
            var rightInset = Math.Max(0, AppWindow.TitleBar.RightInset);
            LeftPaddingColumn.Width = new GridLength(leftInset / scale);
            RightPaddingColumn.Width = new GridLength(rightInset / scale);
        }

        UpdateDragRegions(scale);
        UpdateCenteredAddressFieldWidth();
    }

    private void UpdateDragRegions(double scale)
    {
        try
        {
            var nonClient = Microsoft.UI.Input.InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
            var rects = new List<Windows.Graphics.RectInt32>();
            AddElementRect(DragRegionLeft, scale, rects);
            AddElementRect(DragRegionRight, scale, rects);
            var address = new List<Windows.Graphics.RectInt32>(1);
            AddElementRect(AddressFieldBorder, scale, address);
            nonClient.SetRegionRects(Microsoft.UI.Input.NonClientRegionKind.Caption,
                address.Count == 0 ? rects.ToArray() :
                    rects.SelectMany(rect => KeepCaptionOutsideAddress(rect, address[0])).ToArray());
            var passthrough = new List<Windows.Graphics.RectInt32>(address);
            AddElementRect(SidebarDockHeader, scale, passthrough);
            nonClient.SetRegionRects(Microsoft.UI.Input.NonClientRegionKind.Passthrough, passthrough.ToArray());
        }

        catch
        {
            // NonClientPointerSource may not be available in all test states.
        }
    }

    internal static IEnumerable<Windows.Graphics.RectInt32> KeepCaptionOutsideAddress(
        Windows.Graphics.RectInt32 caption, Windows.Graphics.RectInt32 address)
    {
        var left = Math.Max(caption.X, address.X);
        var right = Math.Min(caption.X + caption.Width, address.X + address.Width);
        if (left >= right || caption.Y >= address.Y + address.Height || address.Y >= caption.Y + caption.Height)
        {
            yield return caption;
            yield break;
        }
        if (left > caption.X)
            yield return new Windows.Graphics.RectInt32(caption.X, caption.Y, left - caption.X, caption.Height);
        if (right < caption.X + caption.Width)
            yield return new Windows.Graphics.RectInt32(right, caption.Y, caption.X + caption.Width - right, caption.Height);
    }

    private void UpdateCenteredAddressFieldWidth()
    {
        if (TitleBarGrid.Visibility != Visibility.Visible || TitleBarGrid.ActualWidth <= 0 ||
            NavPill.ActualWidth <= 0 || RightActionsPill.ActualWidth <= 0)
            return;

        var width = TitleBarGrid.ActualWidth;
        var center = (width + SidebarDockInset) / 2;
        var left = NavPill.TransformToVisual(TitleBarGrid).TransformPoint(new Windows.Foundation.Point(0, 0)).X
                   + NavPill.ActualWidth + 4;
        var right = RightActionsPill.TransformToVisual(TitleBarGrid).TransformPoint(new Windows.Foundation.Point(0, 0)).X - 4;
        var centeredWidth = 2 * Math.Min(center - left, right - center);
        // Below this width, give the address field its own row rather than
        // squeezing the URL and its actions between the two control groups.
        var compact = centeredWidth < 224;
        var row = compact ? 1 : 0;
        if (Grid.GetRow(AddressFieldBorder) != row) Grid.SetRow(AddressFieldBorder, row);
        var fieldMargin = compact ? new Thickness(8 + SidebarDockInset, 0, 8, 6)
            : new Thickness(4 + SidebarDockInset, 7, 4, 7);
        if (AddressFieldBorder.Margin != fieldMargin) AddressFieldBorder.Margin = fieldMargin;

        var chromeHeight = compact ? 96 : 52;
        if (RootGrid.RowDefinitions[0].Height.Value != chromeHeight)
            RootGrid.RowDefinitions[0].Height = new GridLength(chromeHeight);
        var addressWidth = Math.Min(680, Math.Max(0, compact ? width - SidebarDockInset - 16 : centeredWidth));
        if (Math.Abs(AddressFieldBorder.Width - addressWidth) >= 0.25)
            AddressFieldBorder.Width = addressWidth;
    }

    private static void AddElementRect(FrameworkElement element, double scale, List<Windows.Graphics.RectInt32> rects)
    {
        if (element.Visibility != Visibility.Visible || element.ActualWidth <= 0 || element.ActualHeight <= 0)
            return;
        var transform = element.TransformToVisual(null);
        var pt = transform.TransformPoint(new Windows.Foundation.Point(0, 0));
        rects.Add(new Windows.Graphics.RectInt32(
            (int)Math.Round(pt.X * scale),
            (int)Math.Round(pt.Y * scale),
            (int)Math.Round(element.ActualWidth * scale),
            (int)Math.Round(element.ActualHeight * scale)));
    }

    private void UpdateTabStripVisibility()
    {
        var vis = (Tabs.Count > 1 || (_appliedVerticalTabs && Tabs.Count > 0)) &&
                  (!_isFullScreen || _fullScreenToolbarVisible)
            ? Visibility.Visible
            : Visibility.Collapsed;
        TabStripContainer.Visibility = vis;
        TabStrip.Visibility = vis;
        UpdateVerticalTabViewport(vis);
    }

    internal async Task<BrowserTab> OpenTabAsync(Uri? uri = null, bool activate = true, int? insertAtIndex = null, bool isPinned = false, long? firstPaintRevision = null,
        bool waitForPopupNavigation = false)
    {
        var factory = _registry.Get();
        var options = new TabEngineOptions(
            ProfileId: _profileId,
            Kind: ProfileKind.Persistent,
            UserDataFolder: _dataRoot,
            InitialUri: waitForPopupNavigation ? null : uri ?? StartPageUri);

        var engine = await factory.CreateAsync(options);
        var tab = new BrowserTab(engine) { IsPinned = isPinned, InitialTabAddress = options.InitialUri };
        ApplyTabPalette(tab);
        ApplyWebColorScheme(engine, RootGrid.RequestedTheme);
        engine.WebMessageReceived += (_, message) =>
        {
            if (IsStartPageUri(tab.Engine.State.Uri))
                DispatcherQueue.TryEnqueue(() => _ = HandleStartPageMessageAsync(message, tab));
        };

        if (engine is Engine.WebView2TabEngine wv2)
        {
            wv2.CreatePopupTabAsync = OpenPopupTabAsync;
            wv2.StylePageContextMenu = presenter =>
            {
                if (!ReferenceEquals(ActiveTab, tab)) return;
                presenter.RequestedTheme = AddressMenuTheme;
                ApplyContextGlassTint(presenter, AddressMenuTheme);
            };
            wv2.PagePinchGesture += (_, inward) => RouteWebViewPinch(tab, inward);

            async Task<Engine.WebView2TabEngine?> OpenPopupTabAsync()
            {
                var index = Tabs.IndexOf(tab);
                if (index < 0) return null;
                var popup = await OpenTabAsync(activate: true, insertAtIndex: index + 1, waitForPopupNavigation: true);
                if (popup.Engine is not Engine.WebView2TabEngine target)
                {
                    await CloseTabAsync(popup);
                    return null;
                }
                void CloseOwnedPopup() =>
                    DispatcherQueue.TryEnqueue(() => { if (Tabs.Contains(popup)) _ = CloseTabAsync(popup); });
                target.PopupCloseRequested += CloseOwnedPopup;
                target.CloseFailedPopup = CloseOwnedPopup;
                return target;
            }
            wv2.PagePrimaryClicked += (_, _) => DispatcherQueue.TryEnqueue(() => DismissOnWebpageClick(tab));
            wv2.FullScreenChanged += (_, isFs) => DispatcherQueue.TryEnqueue(() =>
            {
                if (!ReferenceEquals(ActiveTab, tab)) return;
                if (isFs) EnterFullScreen();
                else ExitFullScreen();
            });
        }

        engine.StateChanged += (_, e) => DispatcherQueue.TryEnqueue(() =>
        {
            tab.UpdateFromState(e.State);
            if (tab.OverviewPreviewUri is { } previewUri && e.State.Uri is { } currentUri && currentUri != previewUri)
            {
                tab.OverviewPreviewUri = null;
                tab.PreviewImage = null;
            }
            if (e.State.FaviconUri is not null && e.State.Uri is not null && e.State.Uri.Scheme is "http" or "https")
                _ = Store.CacheFaviconAsync(e.State.Uri.AbsoluteUri, e.State.FaviconUri);
            if (ReferenceEquals(ActiveTab, tab))
                SyncToolbarToTab(tab);
        });

        engine.NavigationStarting += (_, e) => DispatcherQueue.TryEnqueue(() =>
        {
            if (!e.Cancel)
            {
                tab.PendingChromeNavigation = e.Uri;
                tab.AppliedSavedHomeRevision = 0;
                tab.SavedStartPageDocumentRevision++;
            }
            _automaticDraftStates.Remove(tab);
            InvalidatePageFrost(tab);
            if (ReferenceEquals(_startPagePaintTab, tab) && !IsOwnStartPageDocument(e.Uri))
                EndStartPageFirstPaint(_startPagePaintRevision);
            if (ReferenceEquals(ActiveTab, tab))
            {
                CloseReaderView();
                // Immediately place a departing Start Page back in the normal
                // viewport. Do not allow an incoming site's header to paint
                // under the address field while NavigationCompleted is pending.
                if (!e.Cancel) UpdateChromeViewport(IsStartPageUri(e.Uri));
                ResetToolbarTint();
            }
        });

        engine.LoadCompleted += (_, e) => DispatcherQueue.TryEnqueue(() =>
        {
            if (!tab.Engine.State.IsLoading)
            {
                tab.PendingChromeNavigation = null;
                tab.InitialTabAddress = null;
            }
            if (ReferenceEquals(ActiveTab, tab))
            {
                if (e.Success)
                {
                    PrimePageFrost(tab);
                    _ = ApplySavedStartPageUpdateAsync(tab);
                }
                _ = UpdateToolbarTintAsync(tab, e.Uri, e.Success);
            }
            if (e.Success && ReferenceEquals(ActiveTab, tab))
            {
                _ = CheckAutomaticDraftAsync();
                _ = CacheOverviewThumbnailAfterLoadAsync(tab, e.Uri);
            }
            if (e.Success && !_isSelfTest && !IsStartPageUri(e.Uri))
            {
                Store.RecordVisit(e.Title, e.Uri.AbsoluteUri);
                SaveCurrentSession();
            }
        });

        engine.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            DispatcherQueue.TryEnqueue(() =>
            {
                var idx = Tabs.IndexOf(tab);
                _ = OpenTabAsync(e.Uri, activate: e.Disposition != NewWindowDisposition.BackgroundTab, insertAtIndex: idx >= 0 ? idx + 1 : null);
            });
        };

        engine.DownloadRequested += (_, e) => PrepareVaultDownload(e);

        if (engine.Surface is UIElement surface)
        {
            surface.Visibility = Visibility.Collapsed;
            WebViewHost.Children.Insert(0, surface);
        }

        if (insertAtIndex is int idx && idx >= 0 && idx <= Tabs.Count)
            Tabs.Insert(idx, tab);
        else
            Tabs.Add(tab);
        UpdateTabStripVisibility();
        UpdateTabWidths();

        if (firstPaintRevision is long revision && options.InitialUri is { } destination)
            SetStartPageFirstPaintTab(revision, tab, destination);
        if (activate || Tabs.Count == 1)
            TabStrip.SelectedItem = tab;
        else
            engine.SetBackgroundMemoryMode(true);

        SaveCurrentSession();
        return tab;
    }

    private async Task HandleStartPageMessageAsync(string message, BrowserTab tab)
    {
        if (!IsStartPageUri(tab.Engine.State.Uri)) return;

        try
        {
            using var document = JsonDocument.Parse(message);
            var root = document.RootElement;
            if (!root.TryGetProperty("type", out var typeElement)) return;
            var type = typeElement.GetString();
            var changed = false;

            switch (type)
            {
                case "toggleSection":
                    if (root.TryGetProperty("id", out var sectionId) &&
                        root.TryGetProperty("enabled", out var enabled))
                    {
                        StartPageManager.SetSectionEnabled(Store, sectionId.GetString() ?? "", enabled.GetBoolean());
                        changed = true;
                    }
                    break;
                case "reorderSection":
                    if (root.TryGetProperty("id", out var reorderId) &&
                        root.TryGetProperty("index", out var index))
                    {
                        StartPageManager.ReorderSection(Store, reorderId.GetString() ?? "", index.GetInt32());
                        changed = true;
                    }
                    break;
                case "setTextOption":
                    if (IsOwnStartPageDocument(tab.Engine.State.Uri) &&
                        root.TryGetProperty("id", out var textOption) && textOption.ValueKind == JsonValueKind.String &&
                        root.TryGetProperty("enabled", out var textEnabled) &&
                        textEnabled.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    {
                        var key = textOption.GetString() switch
                        {
                            "textShadow" => "startpage_text_shadow",
                            "textBackground" => "startpage_text_background",
                            _ => null
                        };
                        if (key is not null)
                            Store.SetSetting(key, textEnabled.GetBoolean() ? "on" : "off");
                    }
                    break;
                case "toggleBg":
                    if (root.TryGetProperty("enabled", out var backgroundEnabled))
                    {
                        Store.SetSetting("startpage_bg_enabled", backgroundEnabled.GetBoolean() ? "1" : "0");
                        changed = true;
                    }
                    break;
                case "selectBg":
                    if (root.TryGetProperty("id", out var backgroundId))
                    {
                        Store.SetSetting("startpage_bg", backgroundId.GetString() ?? "");
                        Store.SetSetting("startpage_bg_enabled", "1");
                        changed = true;
                    }
                    break;
                case "pickBg":
                    var picker = new FileOpenPicker();
                    picker.FileTypeFilter.Add(".jpg");
                    picker.FileTypeFilter.Add(".jpeg");
                    picker.FileTypeFilter.Add(".png");
                    picker.FileTypeFilter.Add(".bmp");
                    picker.FileTypeFilter.Add(".gif");
                    picker.FileTypeFilter.Add(".webp");
                    WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
                    var file = await picker.PickSingleFileAsync();
                    if (file is not null)
                    {
                        await StartPageManager.AddCustomBackgroundAsync(Store, file.Path, _profileId);
                        changed = true;
                    }
                    break;
                case "dismissStartPageItem":
                    DismissStartPageItem(root, tab);
                    break;
                case "reopenClosed":
                    if (root.TryGetProperty("uri", out var closedUriElement) &&
                        Uri.TryCreate(closedUriElement.GetString(), UriKind.Absolute, out var closedUri))
                    {
                        await ReopenClosedTabAsync(closedUri);
                    }
                    break;
                case "renameBookmark":
                    if (root.TryGetProperty("url", out var bookmarkUrl) &&
                        root.TryGetProperty("title", out var bookmarkTitle))
                    {
                        var existing = Store.Bookmarks.FirstOrDefault(bookmark =>
                            string.Equals(bookmark.Url, bookmarkUrl.GetString(), StringComparison.Ordinal));
                        var cleanTitle = bookmarkTitle.GetString()?.Trim();
                        if (existing is not null && !string.IsNullOrWhiteSpace(cleanTitle))
                        {
                            Store.RenameBookmark(existing, cleanTitle[..Math.Min(cleanTitle.Length, 200)]);
                            BroadcastSavedStartPageUpdate();
                        }
                    }
                    break;
                case "addBookmark":
                    if (root.TryGetProperty("url", out var addUrl) &&
                        root.TryGetProperty("title", out var addTitle) &&
                        Uri.TryCreate(addUrl.GetString(), UriKind.Absolute, out var parsedUrl) &&
                        (parsedUrl.Scheme == "http" || parsedUrl.Scheme == "https"))
                    {
                        var cleanTitle = addTitle.GetString()?.Trim();
                        if (!string.IsNullOrWhiteSpace(cleanTitle))
                            SaveFavorite(parsedUrl, cleanTitle);
                    }
                    break;
                case "removeReadingList":
                    if (ReferenceEquals(tab, ActiveTab) && IsOwnStartPageDocument(tab.Engine.State.Uri) &&
                        root.TryGetProperty("url", out var readingUrl) && readingUrl.ValueKind == JsonValueKind.String &&
                        Uri.TryCreate(readingUrl.GetString(), UriKind.Absolute, out var readingUri) && IsSavableWebsite(readingUri))
                        RemoveSavedReadingListItem(readingUri);
                    break;
                case "removeBookmark":
                    if (root.TryGetProperty("url", out var removeUrl))
                    {
                        var existing = Store.Bookmarks.FirstOrDefault(bookmark =>
                            string.Equals(bookmark.Url, removeUrl.GetString(), StringComparison.Ordinal));
                        if (existing is not null)
                        {
                            Store.RemoveBookmark(existing);
                            BroadcastSavedStartPageUpdate();
                        }
                    }
                    break;
            }

            if (changed)
                await tab.Engine.NavigateAsync(StartPageUri);
        }
        catch (Exception ex)
        {
            Diagnostics.Log("WARN", $"Start page edit failed: {ex.Message}");
        }
    }

    internal async Task CloseTabAsync(BrowserTab tab)
    {
        if (_closingLastTab) return;
        var idx = Tabs.IndexOf(tab);
        if (idx < 0) return;
        var selectedBeforeClose = ActiveTab;
        var closingSelected = ReferenceEquals(selectedBeforeClose, tab);

        if (tab.Engine.State.Uri is { } closedUri && !IsStartPageUri(closedUri))
        {
            var title = tab.Title;
            if (string.IsNullOrWhiteSpace(title) || title == "New Tab")
                title = tab.Engine.State.Title;
            if (string.IsNullOrWhiteSpace(title) || title == "New Tab")
                title = closedUri.Host;
            _closedTabs.Push((closedUri, tab.IsPinned, title, Guid.NewGuid()));
        }

        if (Tabs.Count == 1)
        {
            _closingLastTab = true;
            try { await OpenTabAsync(StartPageUri, activate: true); }
            finally { _closingLastTab = false; }
        }

        if (tab.Engine.Surface is UIElement surface)
            WebViewHost.Children.Remove(surface);

        Tabs.Remove(tab);
        if (!closingSelected && selectedBeforeClose is not null && Tabs.Contains(selectedBeforeClose))
            TabStrip.SelectedItem = selectedBeforeClose;
        else if (Tabs.Count > 0)
            TabStrip.SelectedIndex = Math.Clamp(idx, 0, Tabs.Count - 1);
        UpdateTabStripVisibility();
        UpdateTabWidths();
        var replacement = closingSelected ? ActiveTab : null;
        await tab.Engine.DisposeAsync();

        if (replacement is not null && ReferenceEquals(replacement, ActiveTab) && IsStartPageUri(replacement.Engine.State.Uri))
            await replacement.Engine.NavigateAsync(StartPageUri);

        SaveCurrentSession();
    }

    internal async Task<BrowserTab?> ReopenLastClosedTabAsync()
    {
        if (_closedTabs.Count == 0) return null;
        var (uri, pinned, _, _) = _closedTabs.Pop();
        return await OpenTabAsync(uri, activate: true, isPinned: pinned);
    }

    private async Task<BrowserTab?> ReopenClosedTabAsync(Uri uri)
    {
        var items = _closedTabs.ToArray();
        var matchIndex = Array.FindIndex(items, item => item.Uri == uri);
        if (matchIndex < 0) return null;

        var match = items[matchIndex];
        _closedTabs.Clear();
        foreach (var item in items.Where((_, index) => index != matchIndex).Reverse())
            _closedTabs.Push(item);

        return await OpenTabAsync(match.Uri, activate: true, isPinned: match.IsPinned);
    }

    internal void UpdateTabWidths()
    {
        if (Tabs.Count == 0) return;
        foreach (var tab in Tabs) tab.VerticalTabPresentation = _appliedVerticalTabs;
        UpdateTabDividers();
        if (_appliedVerticalTabs)
        {
            var width = Math.Max(90, (TabStrip.ActualWidth > 32 ? TabStrip.ActualWidth : VerticalTabRailWidth - 12) - 14);
            foreach (var tab in Tabs) tab.TabWidth = width;
            UpdateTabTrack();
            return;
        }
        var available = TabStrip.ActualWidth > 32 ? TabStrip.ActualWidth : 900;
        var pinnedCount = Tabs.Count(t => t.IsPinned);
        var unpinnedCount = Tabs.Count - pinnedCount;
        UpdateTabTrack();
        var remaining = Math.Max(120, available - pinnedCount * 38);
        var unpinnedWidth = unpinnedCount > 0 ? Math.Max(90, (remaining - (unpinnedCount - 1) * 4) / unpinnedCount) : 160;
        foreach (var t in Tabs)
            t.TabWidth = t.IsPinned ? 34 : unpinnedWidth;
    }

    private ScrollViewer? _tabTrackScrollViewer;

    private void BindTabTrackScrolling()
    {
        if (_tabTrackScrollViewer is not null) return;
        _tabTrackScrollViewer = FindTabScrollViewer(TabStrip);
        if (_tabTrackScrollViewer is not null)
            _tabTrackScrollViewer.ViewChanged += (_, _) => UpdateTabTrack();
        UpdateTabTrack();
    }

    private static ScrollViewer? FindTabScrollViewer(DependencyObject element)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
        {
            var child = VisualTreeHelper.GetChild(element, i);
            if (child is ScrollViewer scroll) return scroll;
            if (FindTabScrollViewer(child) is { } nested) return nested;
        }
        return null;
    }

    private void UpdateTabTrack()
    {
        if (_appliedVerticalTabs)
        {
            TabStripTrack.Visibility = Visibility.Collapsed;
            return;
        }
        var pinned = Tabs.Count(tab => tab.IsPinned);
        var offset = _tabTrackScrollViewer?.HorizontalOffset ?? 0;
        var inset = Math.Max(0, pinned * 38 - offset);
        TabStripTrack.Margin = new Thickness(Math.Min(inset, TabStrip.ActualWidth), 0, 0, 0);
        TabStripTrack.Visibility = Tabs.Count > pinned ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void TogglePinTab(BrowserTab tab)
    {
        tab.IsPinned = !tab.IsPinned;
        var oldIdx = Tabs.IndexOf(tab);
        if (oldIdx >= 0)
        {
            var pinnedCount = Tabs.Count(t => t.IsPinned && !ReferenceEquals(t, tab));
            var targetIdx = tab.IsPinned ? pinnedCount : Math.Max(pinnedCount, oldIdx);
            if (targetIdx != oldIdx)
                Tabs.Move(oldIdx, targetIdx);
        }
        UpdateTabStripVisibility();
        UpdateTabWidths();
        SaveCurrentSession();
    }

    internal async Task ToggleMuteTabAsync(BrowserTab tab)
    {
        tab.IsMuted = !tab.IsMuted;
        await tab.Engine.SetMutedAsync(tab.IsMuted);
    }

    private void OnTabStripSizeChanged(object sender, SizeChangedEventArgs e) => UpdateTabWidths();
    private void OnTabStripDragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args)
    {
        // Keep pinned tabs on the left
        var pinned = Tabs.Where(t => t.IsPinned).ToList();
        var unpinned = Tabs.Where(t => !t.IsPinned).ToList();
        for (var i = 0; i < pinned.Count; i++)
        {
            var cur = Tabs.IndexOf(pinned[i]);
            if (cur != i) Tabs.Move(cur, i);
        }
        UpdateTabWidths();
        SaveCurrentSession();
    }

    private void OnTabPillPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: BrowserTab tab }) tab.IsHovered = true;
    }

    private void OnTabPillPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: BrowserTab tab }) tab.IsHovered = false;
    }

    private void OnTabPillPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: BrowserTab tab } el) return;
        if (e.GetCurrentPoint(el).Properties.IsMiddleButtonPressed)
        {
            e.Handled = true;
            PresentTabPointerClose(el, tab, middleButton: true);
            _ = CloseTabAsync(tab);
        }
        else
            PrepareTabPointerSelection(el, tab, e);
    }

    private void OnTabAudioClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: BrowserTab tab }) _ = ToggleMuteTabAsync(tab);
    }

    private void OnTabDuplicateClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: BrowserTab tab } && tab.Engine.State.Uri is { } uri)
        {
            var idx = Tabs.IndexOf(tab);
            _ = OpenTabAsync(uri, activate: true, insertAtIndex: idx >= 0 ? idx + 1 : null);
        }
    }

    private void OnTabPinClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: BrowserTab tab }) TogglePinTab(tab);
    }

    private void OnTabMuteClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: BrowserTab tab }) _ = ToggleMuteTabAsync(tab);
    }

    private void OnTabCloseOthersClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: BrowserTab keep })
        {
            foreach (var t in Tabs.Where(t => !ReferenceEquals(t, keep)).ToList())
                _ = CloseTabAsync(t);
        }
    }

    private void OnTabMoveToNewWindowClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: BrowserTab tab } && tab.Engine.State.Uri is { } uri)
        {
            var win = new MainWindow(GetCurrentProfile(), uri, trackSession: false, settings: Store);
            win.Activate();
            if (Tabs.Count > 1) _ = CloseTabAsync(tab);
        }
    }

    internal void SelectTab(BrowserTab tab) => TabStrip.SelectedItem = tab;

    internal void ReorderTab(int fromIndex, int toIndex)
    {
        if (fromIndex < 0 || fromIndex >= Tabs.Count || toIndex < 0 || toIndex >= Tabs.Count || fromIndex == toIndex)
            return;
        var wasSelected = TabStrip.SelectedIndex == fromIndex;
        Tabs.Move(fromIndex, toIndex);
        if (wasSelected)
            TabStrip.SelectedIndex = toIndex;
        SaveCurrentSession();
    }

    private void SaveCurrentSession()
    {
        if (_isSelfTest) return;
        PersistWorkspaceSession();
        if (!_trackProfileSession || !_workspaceReady || _quittingWorkspace || Store.SafeMode) return;
        var urls = Tabs.Select(t => t.Engine.State.Uri?.AbsoluteUri ?? StartPageUri.AbsoluteUri);
        Store.SaveSession(urls, TabStrip.SelectedIndex);
    }

    private void OnTabSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        DismissTabHoverPreview();
        if (MeridianEggNotice is not null) MeridianEggNotice.IsOpen = false;
        CheckStartPageFirstPaintSelection();
        StopTabPageSwipe();
        var previous = e.RemovedItems.OfType<BrowserTab>().FirstOrDefault();
        CloseReaderView();
        foreach (var tab in Tabs)
        {
            var isSelected = ReferenceEquals(tab, ActiveTab);
            tab.IsSelected = isSelected;
            if (tab.Engine.Surface is UIElement surface)
                surface.Visibility = isSelected ? Visibility.Visible : Visibility.Collapsed;

            tab.Engine.SetBackgroundMemoryMode(!isSelected);
            if (isSelected)
            {
                tab.IsSuspended = false;
                tab.LastActiveUtc = DateTime.UtcNow;
                ResetToolbarTint();
                SyncToolbarToTab(tab);
                if (!tab.Engine.State.IsLoading && tab.Engine.State.Uri is { } uri)
                    _ = UpdateToolbarTintAsync(tab, uri);
            }
        }
        if (ActiveTab is { } savedHome) _ = ApplySavedStartPageUpdateAsync(savedHome);
        PresentTabPointerSelection(previous);
        SaveCurrentSession();
        UpdateTabDividers();
        QueueDefaultAdGuard();
    }

    private void SyncToolbarToTab(BrowserTab tab)
    {
        PrimePageFrost(tab);
        SyncAddressZoomTab(tab);
        var s = tab.Engine.State;
        UpdateChromeForActiveTab(tab);
        BackButton.IsEnabled = s.CanGoBack;
        ForwardButton.IsEnabled = s.CanGoForward;
        if (s.IsLoading)
            StartAddressLoadingAnimation();
        else
            CompleteAddressLoadingAnimation();
        StoreBanner.IsOpen = s.Uri is not null && Meridian.Core.Extensions.ChromeStoreClient.TryParseExtensionId(s.Uri.AbsoluteUri, out _);

        HideToolbarTooltip();
        if (!_isAddressEditing && AddressBar.FocusState == FocusState.Unfocused)
        {
            var isHttps = s.Uri?.Scheme == "https";
            AddressSecurityIcon.Visibility = isHttps ? Visibility.Visible : Visibility.Collapsed;
            if (s.Uri is null || s.Uri.Scheme == "data" || IsStartPageUri(s.Uri))
                AddressBar.Text = string.Empty;
            else
                AddressBar.Text = string.IsNullOrEmpty(s.Uri.Host) ? s.Uri.AbsoluteUri : s.Uri.Host;
            UpdateAddressTextAlignment();
        }
    }

    private void UpdateChromeForActiveTab(BrowserTab tab)
    {
        var state = tab.Engine.State;
        var effective = state.IsLoading ? tab.PendingChromeNavigation ?? state.Uri : state.Uri;
        if (!state.IsLoading) tab.PendingChromeNavigation = null;
        UpdateChromeViewport(IsStartPageUri(effective));
    }

    private void UpdateChromeViewport(bool isStartPage)
    {
        Grid.SetRow(WebViewHost, isStartPage ? 0 : 4);
        Grid.SetRowSpan(WebViewHost, isStartPage ? 5 : 1);
        UpdateStartPageSidebarWallpaper();
        UpdateToolbarBackdropVisibility(isStartPage);
    }

    private void UpdateToolbarBackdropVisibility(bool isStartPage)
    {
        // Start Page draws its actual wallpaper under the native controls.
        // Do not composite acrylic or a sampled image over those pixels.
        var show = !isStartPage && TitleBarGrid.Visibility == Visibility.Visible;
        ToolbarPageBackdrop.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        ToolbarGlassSurface.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ResetToolbarTint()
    {
        _toolbarTintVersion++;
        DiscardOpticalBackdrop();
        ToolbarPageBackdrop.Background = null;
        GlassSurface.SetAdaptiveTint(ToolbarGlassSurface, null);
        ApplyChromePalette(null);
    }

    private async Task UpdateToolbarTintAsync(BrowserTab tab, Uri pageUri, bool success = true)
    {
        if (!ReferenceEquals(ActiveTab, tab) || tab.Engine.State.Uri != pageUri)
            return;
        if (!success || IsStartPageUri(pageUri))
        {
            ResetToolbarTint();
            return;
        }

        var version = ++_toolbarTintVersion;
        bool IsCurrent() => version == _toolbarTintVersion &&
            ReferenceEquals(ActiveTab, tab) && tab.Engine.State.Uri == pageUri;

        try
        {
            // Let WebView2 present the new page/theme before sampling, without sampling on every scroll.
            await Task.Delay(100);
            if (!IsCurrent()) return;

            (Color? Tint, BitmapImage? Preview) sample;
            try { sample = await SamplePageChromeAsync(tab.Engine); }
            catch (Exception ex)
            {
                Diagnostics.Log("WARN", $"Could not sample toolbar tint: {ex.GetType().Name}");
                sample = (null, null);
            }
            if (!IsCurrent()) return;
            ToolbarPageBackdrop.Background = sample.Preview is null
                ? null
                : new ImageBrush
                {
                    ImageSource = sample.Preview,
                    Stretch = Stretch.UniformToFill,
                    AlignmentX = AlignmentX.Center,
                    AlignmentY = AlignmentY.Top
                };
            var tint = sample.Tint;
            if (tint is null)
            {
                const string script = """
                (() => {
                  const rgb = value => {
                    if (!value) return null;
                    const probe = document.createElement('span');
                    probe.style.color = value;
                    if (!probe.style.color) return null;
                    document.documentElement.appendChild(probe);
                    const match = getComputedStyle(probe).color.match(/rgba?\(([^)]+)\)/i);
                    probe.remove();
                    if (!match) return null;
                    const channels = match[1].match(/[\d.]+/g)?.map(Number);
                    if (!channels || channels.length < 3 || channels[3] === 0) return null;
                    return { r: Math.round(channels[0]), g: Math.round(channels[1]), b: Math.round(channels[2]) };
                  };
                  const themeColor = document.querySelector('meta[name="theme-color" i]')?.content;
                  const primary = rgb(themeColor);
                  if (primary) return primary;
                  const backgroundLayer = document.querySelector('#bgLayer');
                  if (backgroundLayer) {
                    const background = rgb(getComputedStyle(backgroundLayer).backgroundColor);
                    if (background) return background;
                  }
                  for (const element of [document.body, document.documentElement]) {
                    const background = rgb(getComputedStyle(element).backgroundColor);
                    if (background) return background;
                  }
                  return null;
                })()
                """;
                var result = await tab.Engine.ExecuteScriptAsync(script);
                if (!IsCurrent()) return;

                using var document = JsonDocument.Parse(result);
                var root = document.RootElement;
                if (root.ValueKind == JsonValueKind.Object &&
                    root.TryGetProperty("r", out var red) && red.TryGetByte(out var r) &&
                    root.TryGetProperty("g", out var green) && green.TryGetByte(out var g) &&
                    root.TryGetProperty("b", out var blue) && blue.TryGetByte(out var b))
                {
                    tint = Color.FromArgb(255, r, g, b);
                }
            }
            if (sample.Preview is null && tint is { } fallback)
                ToolbarPageBackdrop.Background = new SolidColorBrush(KeepChromeReadable(fallback, PickChromeTheme(fallback)));
            GlassSurface.SetAdaptiveTint(ToolbarGlassSurface, tint);
            ApplyChromePalette(tint);
        }
        catch (Exception ex)
        {
            Diagnostics.Log("WARN", $"Could not update toolbar tint: {ex.GetType().Name}");
            if (IsCurrent()) ResetToolbarTint();
        }
    }

    private void ApplyChromePalette(Color? pageColor)
    {
        // Theme only the browser controls, never the page or WebView2 profile.
        var theme = !_isHighContrast && pageColor is { } color ? PickChromeTheme(color) : ElementTheme.Default;
        RefreshBrightToolbarInk(pageColor);
        UpdateTabOverviewPalette();
        var tint = theme == ElementTheme.Default ? null : pageColor;
        SidebarGlass.SetPageTint(SidebarPanel, tint);
        RefreshSidebarGutter(tint);
        RefreshOpticalSidebar();
        if (_chromeTheme == theme && _chromePageTint == tint) return;
        _chromeTheme = theme;
        _chromePageTint = tint;
        TitleBarGrid.RequestedTheme = theme;
        RefreshTabPalette();
    }

    internal Color? SidebarPaneTintForTest => SidebarGlass.ReadPageTint(SidebarPanel);

    private void RefreshTabPalette()
    {
        TabStripContainer.RequestedTheme = _appliedVerticalTabs ? ElementTheme.Default : _chromeTheme;
        foreach (var tab in Tabs) ApplyTabPalette(tab);
    }

    private void ApplyTabPalette(BrowserTab tab)
    {
        var theme = _appliedVerticalTabs ? AddressMenuTheme :
            _chromeTheme == ElementTheme.Default ? CurrentTheme : _chromeTheme;
        tab.SetTheme(theme, _appliedVerticalTabs ? null : _chromePageTint, _isHighContrast,
            brightHorizontal: !_appliedVerticalTabs, brightTabTitles: !_appliedVerticalTabs && _brightToolbarInkApplied);
    }

    private static ElementTheme PickChromeTheme(Color color) =>
        ChromeLuminance(color) >= 0.22 ? ElementTheme.Light : ElementTheme.Dark;

    private static double ChromeLuminance(Color color)
    {
        static double Linear(byte channel)
        {
            var s = channel / 255d;
            return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);
    }

    private static Color KeepChromeReadable(Color color, ElementTheme theme)
    {
        // Preserve page hue where possible, but bound bright and dark patches
        // so every button is readable even over a high-contrast header image.
        var light = theme == ElementTheme.Light;
        const double lightFloor = 0.53, darkCeiling = 0.12;
        var luminance = ChromeLuminance(color);
        return light && luminance < lightFloor ? AdjustChromeLuminance(color, lightFloor) :
            !light && luminance > darkCeiling ? AdjustChromeLuminance(color, darkCeiling) : color;
    }

    private static Color AdjustChromeLuminance(Color color, double target)
    {
        var lighter = ChromeLuminance(color) < target;
        bool Passes(Color c) => lighter ? ChromeLuminance(c) >= target : ChromeLuminance(c) <= target;
        if (Passes(color)) return color;
        byte Mix(byte channel, double amount) =>
            (byte)Math.Round(channel + ((lighter ? 255 : 0) - channel) * amount);
        Color Blend(double amount) => Color.FromArgb(255, Mix(color.R, amount), Mix(color.G, amount), Mix(color.B, amount));
        var low = 0d;
        var high = 1d;
        for (var i = 0; i < 10; i++)
        {
            var mid = (low + high) / 2;
            if (Passes(Blend(mid))) high = mid; else low = mid;
        }
        return Blend(high);
    }

    internal static (Color Selected, Color Unselected) CreatePageTabPalette(Color pageColor, ElementTheme theme)
    {
        var surface = KeepChromeReadable(pageColor, theme);
        var luminance = ChromeLuminance(surface);
        // Separate the active tab by lightness, not an unrelated blue fill.
        var active = theme == ElementTheme.Dark
            ? Math.Min(0.15, (luminance + 0.05) * 1.35 - 0.05)
            : luminance < 0.74
                ? Math.Min(0.98, (luminance + 0.05) * 1.20 - 0.05)
                : Math.Max(0.56, (luminance + 0.05) / 1.20 - 0.05);
        return (AdjustChromeLuminance(surface, active), surface);
    }

    internal static (Color Fill, Color Text, Color Outline)? CreateBrightSelectedTabPalette(
        Color selected, Color? pageColor, ElementTheme theme, bool highContrast, bool brightHorizontal, bool forceBrightTitle = false)
    {
        if (highContrast || !brightHorizontal ||
            (!forceBrightTitle && (pageColor is { } tint ? ChromeLuminance(tint) < 0.70 : theme != ElementTheme.Light)))
            return null;

        // Keep a little of the sampled hue, but do not let white show through
        // the selected fill. The outline carries the selection on pale chrome.
        static byte SoftTint(byte current, byte blue) => (byte)((current * 3 + blue * 2 + 2) / 5);
        var fill = Color.FromArgb(255, SoftTint(selected.R, 212), SoftTint(selected.G, 227), SoftTint(selected.B, 240));
        if (ChromeLuminance(fill) < 0.55) fill = AdjustChromeLuminance(fill, 0.55);
        return (fill, Color.FromArgb(255, 18, 34, 52), Color.FromArgb(255, 56, 81, 107));
    }

    internal static Color PrepareAmbientChromeBand(byte[] row)
    {
        var original = (byte[])row.Clone();
        var width = original.Length / 4;

        byte Median(int start, int count, int channel)
        {
            Span<byte> values = stackalloc byte[count];
            for (var i = 0; i < count; i++)
                values[i] = original[(start + i) * 4 + channel];
            values.Sort();
            return values[count / 2];
        }

        // A site's central search field can fill the middle of the viewport.
        // If both outer bands agree, use the page color surrounding that control.
        var pad = width >= 24 ? 1 : 0;
        var wing = Math.Max(1, width / 5);
        var left = Color.FromArgb(255, Median(pad, wing, 2), Median(pad, wing, 1), Median(pad, wing, 0));
        var rightAt = width - pad - wing;
        var right = Color.FromArgb(255, Median(rightAt, wing, 2), Median(rightAt, wing, 1), Median(rightAt, wing, 0));
        var spread = Math.Max(Math.Abs(left.R - right.R), Math.Max(Math.Abs(left.G - right.G), Math.Abs(left.B - right.B)));
        var count = Math.Max(1, width - pad * 2);
        static byte Average(byte a, byte b) => (byte)((a + b) / 2);
        var tint = spread <= 14
            ? Color.FromArgb(255, Average(left.R, right.R), Average(left.G, right.G), Average(left.B, right.B))
            : Color.FromArgb(255, Median(pad, count, 2), Median(pad, count, 1), Median(pad, count, 0));
        var palette = PickChromeTheme(tint);
        var span = Math.Min(width, 13);

        // Ignore narrow items (including sign-in buttons) and soften only broad
        // shifts. The browser chrome must never echo bright page controls.
        static byte Soften(byte sample, byte baseline) =>
            (byte)(baseline + Math.Clamp((sample - baseline) / 4, -12, 12));

        for (var x = 0; x < width; x++)
        {
            var start = Math.Clamp(x - span / 2, 0, width - span);
            var safe = KeepChromeReadable(Color.FromArgb(255,
                Soften(Median(start, span, 2), tint.R),
                Soften(Median(start, span, 1), tint.G),
                Soften(Median(start, span, 0), tint.B)), palette);
            row[x * 4] = safe.B;
            row[x * 4 + 1] = safe.G;
            row[x * 4 + 2] = safe.R;
        }
        return tint;
    }

    private static async Task<(Color? Tint, BitmapImage? Preview)> SamplePageChromeAsync(IBrowserTabEngine engine)
    {
        var preview = await engine.CapturePreviewAsync();
        if (preview.Length == 0)
            return (null, null);

        using var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync(preview.AsBuffer());
        stream.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(stream);
        if (decoder.PixelWidth == 0 || decoder.PixelHeight == 0)
            return (null, null);

        // WinRT applies Bounds after scaling. Sample one low-resolution row so the
        // chrome shows ambient page color, never a sharp duplicate of page text.
        var width = Math.Min(64u, decoder.PixelWidth);
        var height = Math.Max(1u, (uint)Math.Round(decoder.PixelHeight * (double)width / decoder.PixelWidth));
        var pixels = await decoder.GetPixelDataAsync(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Ignore,
            new BitmapTransform
            {
                ScaledWidth = width,
                ScaledHeight = height,
                Bounds = new BitmapBounds { X = 0, Y = 0, Width = width, Height = 1 }
            },
            ExifOrientationMode.IgnoreExifOrientation,
            ColorManagementMode.DoNotColorManage);
        var data = pixels.DetachPixelData();
        if (data.Length != width * 4) return (null, null);

        var tint = PrepareAmbientChromeBand(data);

        // Expand the row vertically in memory; keep a normal aspect ratio so the
        // ImageBrush fills the toolbar without cropping its horizontal color flow.
        const uint bandHeight = 3;
        var band = new byte[data.Length * bandHeight];
        for (var y = 0; y < bandHeight; y++) data.CopyTo(band, y * data.Length);
        using var bandStream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, bandStream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, width, bandHeight, 96, 96, band);
        await encoder.FlushAsync();
        bandStream.Seek(0);
        var image = new BitmapImage();
        await image.SetSourceAsync(bandStream);
        return (tint, image);
    }

    internal void ShowToolbarTooltip(FrameworkElement target, string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        _tooltipTarget = target;
        ToolbarTooltipText.Text = text;
        var pt = target.TransformToVisual(RootGrid).TransformPoint(new Windows.Foundation.Point(0, target.ActualHeight + 4));
        ToolbarTooltipPopup.HorizontalOffset = pt.X;
        ToolbarTooltipPopup.VerticalOffset = pt.Y;
        ToolbarTooltipPopup.IsOpen = true;
        if (!_tooltipTimer.IsEnabled)
            _tooltipTimer.Start();
    }

    internal void HideToolbarTooltip()
    {
        _tooltipTarget = null;
        ToolbarTooltipPopup.IsOpen = false;
        _tooltipTimer.Stop();
    }

    private void OnToolbarTipEnter(object sender, PointerRoutedEventArgs e)
    {
        if (sender is FrameworkElement el)
        {
            var text = Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(el);
            if (!string.IsNullOrWhiteSpace(text))
                ShowToolbarTooltip(el, text);
        }
    }

    private void OnToolbarTipExit(object sender, PointerRoutedEventArgs e)
    {
        HideToolbarTooltip();
    }

    private SettingsWindow? _settingsWindow;

    internal SettingsWindow OpenSettingsWindow(string? pane = null)
    {
        if (_settingsWindow is null)
        {
            _settingsWindow = new SettingsWindow(this);
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        }
        if (pane is not null)
            _settingsWindow.SelectPane(pane);
        _settingsWindow.Activate();
        return _settingsWindow;
    }

    private void OnSettingsButtonClick(object sender, RoutedEventArgs e) => OpenSettingsWindow();

    private void OnRootGridPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        HideToolbarTooltip();
        var modifiers = ReadBrowserShortcutModifiers();

        if (e.Key == VirtualKey.V && modifiers == VirtualKeyModifiers.Control &&
            FindAddressEditor(AddressBar) is { FocusState: not FocusState.Unfocused } addressEditor &&
            TryStartAddressClipboardPaste(addressEditor))
        {
            e.Handled = true;
            return;
        }

        if (e.Key == VirtualKey.Escape && CloseReaderView(focusSource: true))
        {
            e.Handled = true;
            return;
        }
        if (TryRunBrowserShortcut(e.Key, modifiers, e.KeyStatus.WasKeyDown))
        {
            e.Handled = true;
            return;
        }
        if (modifiers == VirtualKeyModifiers.None && TryHandleSearchSuggestionKey(e.Key))
        {
            e.Handled = true;
            return;
        }
        if (e.Key == VirtualKey.Escape && modifiers == VirtualKeyModifiers.None)
        {
            if (DismissTabOverviewFromEscape())
            {
                e.Handled = true;
                return;
            }
            if (_isFullScreen)
            {
                ExitFullScreen();
                e.Handled = true;
                return;
            }
        }
    }

    private void PollTooltipBounds()
    {
        if (!ToolbarTooltipPopup.IsOpen || _tooltipTarget is null) return;
        if (!GetCursorPos(out var pt)) { HideToolbarTooltip(); return; }
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        if (!ScreenToClient(hwnd, ref pt)) { HideToolbarTooltip(); return; }
        var scale = RootGrid.XamlRoot?.RasterizationScale ?? 1.0;
        var x = pt.X / scale;
        var y = pt.Y / scale;
        var origin = _tooltipTarget.TransformToVisual(RootGrid).TransformPoint(new Windows.Foundation.Point(0, 0));
        if (x < origin.X || y < origin.Y || x > origin.X + _tooltipTarget.ActualWidth || y > origin.Y + _tooltipTarget.ActualHeight)
            HideToolbarTooltip();
    }

    private async Task SuspendIdleTabsAsync()
    {
        var cutoff = DateTime.UtcNow - TimeSpan.FromMinutes(5);
        foreach (var tab in Tabs.ToList())
        {
            if (ReferenceEquals(tab, ActiveTab) || tab.IsSuspended) continue;
            if (tab.LastActiveUtc <= cutoff)
            {
                tab.Engine.SetBackgroundMemoryMode(true);
                if (await tab.Engine.TrySuspendAsync())
                    tab.IsSuspended = true;
            }
        }
    }

    private void DismissOnWebpageClick(BrowserTab tab)
    {
        if (!ReferenceEquals(ActiveTab, tab)) return;
        if (IsSidebarVisible && !_appliedVerticalTabs) SetSidebarOpenWithMotion(false);
        if (IsTabOverviewOpen) SetTabOverviewOpen(false);
    }

    private void OnSidebarToggleClick(object sender, RoutedEventArgs e) => ToggleSidebar();

    internal void ToggleSidebar() => SetSidebarOpenWithMotion(!IsSidebarVisible);

    private void OnSidebarCloseClick(object sender, RoutedEventArgs e) => SetSidebarOpenWithMotion(false);

    private async void OnSidebarStartPageClick(object sender, RoutedEventArgs e)
    {
        if (ActiveTab is not null)
            await ActiveTab.Engine.NavigateAsync(StartPageUri);
        else
            await OpenTabAsync(StartPageUri);
    }

    private void OnSidebarHistoryClick(object sender, RoutedEventArgs e)
    {
        if (_historyPopupOpen) DismissUtilityPopupWithMotion(HistoryFlyout); else HistoryFlyout.ShowAt(SidebarHistoryButton);
    }

    private void OnSidebarDownloadsClick(object sender, RoutedEventArgs e) =>
        ShowDownloadsPopover(fromToolbar: false);

    internal bool DownloadsWorkspaceIsRemovedForTest =>
        RootGrid.FindName("VaultHost") is null &&
        RootGrid.FindName("VaultWindowFrame") is null &&
        RootGrid.FindName("VaultToolbarSearchBox") is null &&
        SidebarDownloadsButton.ContextFlyout is null &&
        ReferenceEquals(Microsoft.UI.Xaml.Controls.Primitives.FlyoutBase.GetAttachedFlyout(DownloadsButton), DownloadsFlyout);
    private void OnCopyUrlClick(object sender, RoutedEventArgs e)
    {
        if (ActiveTab?.Engine.State.Uri is { } uri && uri.Scheme != "data")
        {
            var pkg = new DataPackage();
            pkg.SetText(uri.AbsoluteUri);
            Clipboard.SetContent(pkg);
        }
    }

    private void OnShareCopyLinkClick(object sender, RoutedEventArgs e)
    {
        ShareFlyout.Hide();
        OnCopyUrlClick(sender, e);
    }

    private void OnShareAddBookmarkClick(object sender, RoutedEventArgs e)
    {
        ShareFlyout.Hide();
        if (ActiveTab is { } tab)
            SaveFavorite(GetSavableTabUri(tab), tab.Title);
    }

    private async void OnShareViaWindowsClick(object sender, RoutedEventArgs e)
    {
        ShareFlyout.Hide();
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        try
        {
            _shareDataTransferManager ??= DataTransferManagerInterop.GetForWindow(hwnd);
            _shareDataTransferManager.DataRequested -= OnShareDataRequested;
            _shareDataTransferManager.DataRequested += OnShareDataRequested;
            DataTransferManagerInterop.ShowShareUIForWindow(hwnd);
        }
        catch (Exception ex)
        {
            var dialog = new ContentDialog
            {
                Title = "Unable to Share",
                Content = ex.Message,
                CloseButtonText = "OK",
                XamlRoot = RootGrid.XamlRoot
            };
            await dialog.ShowAsync();
        }
    }

    private void OnShareDataRequested(DataTransferManager sender, DataRequestedEventArgs args)
    {
        var tab = ActiveTab;
        var uri = tab?.Engine.State.Uri;
        if (uri is null || (uri.Scheme != "http" && uri.Scheme != "https"))
        {
            args.Request.FailWithDisplayText("Open a website to share its link.");
            return;
        }

        args.Request.Data.Properties.Title = string.IsNullOrWhiteSpace(tab!.Title) ? uri.Host : tab.Title;
        args.Request.Data.SetWebLink(uri);
        args.Request.Data.SetText(uri.AbsoluteUri);
    }

    internal bool ToggleBookmarkForUri(Uri? uri, string? title)
    {
        if (!IsSavableWebsite(uri)) return false;
        var existing = Store.Bookmarks.FirstOrDefault(b => string.Equals(b.Url, uri!.AbsoluteUri, StringComparison.Ordinal));
        if (existing is null) return SaveFavorite(uri, title);
        Store.RemoveBookmark(existing);
        BroadcastSavedStartPageUpdate();
        return false;
    }


    private void OnTabOverviewSearchChanged(object sender, TextChangedEventArgs e)
    {
        RefreshOverviewTiles();
    }

    private void OnTabOverviewItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is BrowserTab tab)
            ActivateOverviewCard(tab, OverviewModifierDown(VirtualKey.Control), OverviewModifierDown(VirtualKey.Shift));
        else if (ReferenceEquals(e.ClickedItem, OverviewTileTemplateSelector.NewTabMarker) &&
                 !OverviewModifierDown(VirtualKey.Control) && !OverviewModifierDown(VirtualKey.Shift))
            _ = OpenNewTabFromOverviewAsync();
    }

    private void OnTabOverviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape && DismissTabOverviewFromEscape())
        {
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.Enter && TabOverviewGrid.SelectedItem is BrowserTab tab)
        {
            SelectOverviewCard(tab);
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.Enter && ReferenceEquals(TabOverviewGrid.SelectedItem, OverviewTileTemplateSelector.NewTabMarker))
        {
            _ = OpenNewTabFromOverviewAsync();
            e.Handled = true;
        }
    }

    private void OnClearDownloadsClick(object sender, RoutedEventArgs e)
    {
        ToggleClearDownloadsPopup();
    }

    private void UpdateDownloadsIndicator()
    {
        var count = Volatile.Read(ref _activeVaultTransfers);
        var active = count > 0;
        UpdateToolbarCustomizationVisibility();
        var visibility = active ? Visibility.Visible : Visibility.Collapsed;
        // The ring follows the selected transfer snapshot, not just the active count.
        UpdateActiveVaultTransferPresentation();
        SidebarDownloadingBadge.Visibility = visibility;
        SidebarDownloadingCount.Text = count.ToString(System.Globalization.CultureInfo.CurrentCulture);
        DownloadsEmptyText.Text = active ? "Downloading to Vault…" : "No downloads yet.";
        if (_downloadsPopupOpen) RenderDownloadsPopup();
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(SidebarDownloadsButton, active ? $"Downloads, {count} active" : "Downloads");
    }

    private void OnNewTabClick(object sender, RoutedEventArgs e) => _ = OpenProfileNewTabWithMotionAsync(sender as FrameworkElement);
    private void OnCloseTabClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: BrowserTab tab } source)
        {
            PresentTabPointerClose(source, tab);
            _ = CloseTabAsync(tab);
        }
    }

    private void OnBackClick(object sender, RoutedEventArgs e)
    {
        if (!SkipNavigationClickAfterHold(BackButton)) NavigateHistoryWithMotion(ActiveTab, forward: false);
    }

    private void OnForwardClick(object sender, RoutedEventArgs e)
    {
        if (!SkipNavigationClickAfterHold(ForwardButton)) NavigateHistoryWithMotion(ActiveTab, forward: true);
    }
    private void OnAddressRefreshClick(object sender, RoutedEventArgs e) => ReloadCurrentPage();
    private void ReloadCurrentPage() => ActiveTab?.Engine.Reload();

    private static TextBox? FindAddressEditor(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is TextBox editor) return editor;
            if (FindAddressEditor(child) is { } nested) return nested;
        }
        return null;
    }

    private void UpdateAddressTextAlignment()
    {
        var zoomVisible = AddressZoomResetButton.Visibility == Visibility.Visible;
        var trailing = zoomVisible ? AddressZoomResetButton.Width + AddressZoomResetButton.Margin.Right + 3 : 35;
        var leading = zoomVisible && AddressBrowsingContent.ActualWidth > 0
            ? Math.Min(trailing, Math.Max(35, AddressBrowsingContent.ActualWidth - trailing - 56))
            : trailing;
        AddressBar.Margin = new Thickness(_isAddressEditing ? 25 : 0, 0, trailing, 0);
        AddressEditGlyph.Visibility = _isAddressEditing ? Visibility.Visible : Visibility.Collapsed;
        AddressBar.Opacity = _isAddressEditing ? 1 : 0;
        AddressReadout.Visibility = _isAddressEditing ? Visibility.Collapsed : Visibility.Visible;
        AddressReadout.Margin = new Thickness(leading, 0, trailing, 0);
        var empty = string.IsNullOrWhiteSpace(AddressBar.Text);
        AddressReadout.Text = empty ? AddressBar.PlaceholderText : AddressBar.Text;
        AddressReadout.Opacity = empty ? 0.72 : 1;
        if (FindAddressEditor(AddressBar) is not { } editor) return;
        editor.VerticalContentAlignment = VerticalAlignment.Center;
        editor.VerticalAlignment = VerticalAlignment.Center;
        editor.TextAlignment = TextAlignment.Left;
        if (_isHighContrast) editor.ClearValue(TextBox.SelectionHighlightColorProperty);
        else
        {
            var selection = AddressBar.ActualTheme == ElementTheme.Dark
                ? Color.FromArgb(255, 0, 95, 200) : Color.FromArgb(255, 168, 205, 255);
            if (editor.SelectionHighlightColor is not SolidColorBrush old || old.Color != selection)
                editor.SelectionHighlightColor = new SolidColorBrush(selection);
        }
    }

    internal void ExitAddressEditingForTest()
    {
        // The headless test can exercise the same state transition even when
        // Windows will not transfer keyboard focus to a hidden window.
        NewTabButton.Focus(FocusState.Programmatic);
        if (_isAddressEditing) OnAddressBarLostFocus(AddressBar, new RoutedEventArgs());
    }

    internal string AddressTextAlignmentForTest =>
        $"visibility={AddressReadout.Visibility}, vertical={AddressReadout.VerticalAlignment}, textAlign={AddressReadout.TextAlignment}, margins={AddressReadout.Margin.Left:F0}/{AddressReadout.Margin.Right:F0}, length={AddressReadout.Text.Length}";
    internal bool AddressHasRefreshAndGlassForTest =>
        AddressBrowsingContent.Children.OfType<Button>().Where(button => button.Visibility == Visibility.Visible).SingleOrDefault() == AddressRefreshButton &&
        AddressBar.Margin.Right >= AddressRefreshButton.Width &&
        (AddressFieldBorder.Background is LinearGradientBrush address && RightActionsPill.Background is LinearGradientBrush toolbar &&
            address.GradientStops.Count == 3 &&
            address.GradientStops.Select(stop => stop.Color).SequenceEqual(toolbar.GradientStops.Select(stop => stop.Color)) ||
         _isHighContrast && AddressFieldBorder.Background is SolidColorBrush);
    internal bool AddressTextIsCenteredForTest =>
        AddressReadout is { Visibility: Visibility.Visible, VerticalAlignment: VerticalAlignment.Center, TextAlignment: TextAlignment.Center } &&
        Math.Abs(AddressReadout.Margin.Left - AddressReadout.Margin.Right) < 0.5 &&
        !string.IsNullOrWhiteSpace(AddressReadout.Text);

    private bool _holdSuggestionsForSidebar;

    private void CloseAddressSuggestionsForSidebar()
    {
        _holdSuggestionsForSidebar = true;
        AddressBar.IsSuggestionListOpen = false;
        AddressBar.ItemsSource = null;
        AddressBar.IsSuggestionListOpen = false;
    }

    private void OnIntentionalAddressPress(object sender, PointerRoutedEventArgs e)
    {
        if (!_holdSuggestionsForSidebar || !ReferenceEquals(sender, AddressBar)) return;
        _holdSuggestionsForSidebar = false;
        if (!_isAddressEditing || _suppressInitialAddressSuggestions) return;
        RefreshSmartAddressSuggestions(AddressBar);
        RootGrid.DispatcherQueue.TryEnqueue(ObserveOpticalPopup);
    }

    private void FocusAddressFromShortcut()
    {
        if (IsTabOverviewOpen) { TabOverviewSearchBox.Focus(FocusState.Keyboard); return; }
        _holdSuggestionsForSidebar = false;
        AddressBar.Focus(FocusState.Keyboard);
    }

    internal async Task<bool> VerifySidebarDoesNotOpenAddressSuggestionsAsync()
    {
        var wasOpen = IsSidebarVisible;
        var prior = _holdSuggestionsForSidebar;
        try
        {
            SetSidebarOpenWithMotion(false, animate: false);
            AddressBar.ItemsSource = GetAddressSuggestions("=2+2");
            AddressBar.IsSuggestionListOpen = true;
            var popupWasOpen = AddressBar.IsSuggestionListOpen;
            SetSidebarOpenWithMotion(true, animate: false);
            await Task.Delay(150);
            return popupWasOpen && IsSidebarVisible && !AddressBar.IsSuggestionListOpen &&
                AddressBar.ItemsSource is null && _holdSuggestionsForSidebar;
        }
        finally
        {
            SetSidebarOpenWithMotion(wasOpen, animate: false);
            _holdSuggestionsForSidebar = prior;
            AddressBar.IsSuggestionListOpen = false;
        }
    }


    private void OnAddressBarGotFocus(object sender, RoutedEventArgs e)
    {
        if (_isAddressEditing) return;
        _isAddressEditing = true;
        AddressFocusBackground.Visibility = Visibility.Visible;
        ApplyAddressFocusRing();
        AddressSecurityIcon.Visibility = Visibility.Collapsed;
        UpdateAddressTextAlignment();
        if (ActiveTab?.Engine.State.Uri is { } uri && uri.Scheme != "data" && !IsStartPageUri(uri))
            AddressBar.Text = uri.AbsoluteUri;
        FindAddressEditor(AddressBar)?.SelectAll();
        if (_suppressInitialAddressSuggestions || _holdSuggestionsForSidebar)
        {
            AddressBar.ItemsSource = null;
            AddressBar.IsSuggestionListOpen = false;
            return;
        }
        _typedSearchText = AddressBar.Text;
        if (AddressBar.FocusState is FocusState.Keyboard or FocusState.Pointer)
            BeginSearchSuggestions(AddressBar.Text);
        else
            UpdateAddressInlinePreview(null);
        RootGrid.DispatcherQueue.TryEnqueue(ObserveOpticalPopup);
    }

    private void ApplyAddressFocusRing()
    {
        AddressFieldBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 74, 144, 255));
        AddressFieldBorder.BorderThickness = new Thickness(2);
        if (!_isHighContrast) AddressFocusBackground.Background = CreateAddressEditorGlass(AddressMenuTheme == ElementTheme.Dark);
    }

    private void OnAddressBarLostFocus(object sender, RoutedEventArgs e)
    {
        if (_addressEditorMenuOpen) return;
        ++_addressPasteRequest;
        _suppressInitialAddressSuggestions = false;
        _isAddressEditing = false;
        DismissSearchSuggestions(restoreText: false);
        AddressFocusBackground.Visibility = Visibility.Collapsed;
        GlassSurface.UpdateLiquidGlass(AddressFieldBorder, useSoftRim: false);
        UpdateAddressTextAlignment();
        if (ActiveTab is not null)
            SyncToolbarToTab(ActiveTab);
    }

    private long _addressPasteRequest;

    private void OnAddressEditorPaste(object sender, TextControlPasteEventArgs e)
    {
        if (sender is TextBox editor && TryStartAddressClipboardPaste(editor)) e.Handled = true;
    }

    private bool TryStartAddressClipboardPaste(TextBox editor)
    {
        if (editor.IsReadOnly || ReadAddressClipboard() is not { } read) return false;
        _ = PasteIntoAddressAsync(editor, read);
        return true;
    }

    private static Func<Task<string>>? ReadAddressClipboard()
    {
        try
        {
            var data = Clipboard.GetContent();
            if (data.Contains(StandardDataFormats.Text)) return async () => await data.GetTextAsync();
            if (data.Contains(StandardDataFormats.WebLink)) return async () => (await data.GetWebLinkAsync()).AbsoluteUri;
            return null;
        }
        catch (Exception ex) { Diagnostics.Log("Address", $"Clipboard unavailable ({ex.GetType().Name})"); return null; }
    }

    private bool _addressEditorMenuOpen;
    private MenuFlyout? _addressEditorMenu;
    private TextBox? _addressMenuEditor;
    private long _addressMenuPointerRevision;

    private void OnAddressMenuPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        var pointer = e.GetCurrentPoint(RootGrid);
        if (pointer.Properties.PointerUpdateKind == Microsoft.UI.Input.PointerUpdateKind.RightButtonReleased &&
            _addressMenuEditor is { } editor && ShowAddressEditorContextMenu(editor, pointer.Position))
        {
            ++_addressMenuPointerRevision;
            e.Handled = true;
        }
    }

    private void OnAddressMenuRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (_addressMenuEditor is { } editor && ShowAddressEditorContextMenu(editor, e.GetPosition(RootGrid)))
        {
            ++_addressMenuPointerRevision;
            e.Handled = true;
        }
    }

    private void OnAddressEditorContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not TextBox editor || !ReferenceEquals(editor, _addressMenuEditor)) return;
        e.Handled = true;
        // The native event reports the caret. Give the pointer event first choice of the anchor.
        // With Shift+F10 or the Menu key, the caret is still the correct fallback.
        var revision = _addressMenuPointerRevision;
        var caret = new Windows.Foundation.Point(Math.Clamp(e.CursorLeft, 0, editor.ActualWidth),
            Math.Clamp(e.CursorTop, 0, editor.ActualHeight));
        var position = editor.TransformToVisual(RootGrid).TransformPoint(caret);
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (revision == _addressMenuPointerRevision && editor.IsLoaded)
                ShowAddressEditorContextMenu(editor, position);
        });
    }

    private bool ShowAddressEditorContextMenu(TextBox editor, Windows.Foundation.Point rootPosition)
    {
        if (!ReferenceEquals(editor, _addressMenuEditor) || _addressEditorMenu is not { } menu) return false;
        if (!_addressEditorMenuOpen && !menu.IsOpen)
            menu.ShowAt(RootGrid, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions
            {
                Position = rootPosition,
                Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedLeft,
                ShowMode = Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowMode.Standard
            });
        return true;
    }

    private MenuFlyout CreateAddressEditorMenu(TextBox editor, Func<Func<Task<string>>?> clipboard)
    {
        var menu = new MenuFlyout();
        var undo = new MenuFlyoutItem { Text = "Undo" };
        var cut = new MenuFlyoutItem { Text = "Cut" };
        var copy = new MenuFlyoutItem { Text = "Copy" };
        var paste = new MenuFlyoutItem { Text = "Paste" };
        var all = new MenuFlyoutItem { Text = "Select all" };
        menu.Items.Add(undo);
        menu.Items.Add(cut);
        menu.Items.Add(copy);
        menu.Items.Add(paste);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(all);

        BrowserTab? tab = null;
        var original = "";
        var start = 0;
        var count = 0;
        var commandChosen = false;
        menu.Opening += (_, _) =>
        {
            commandChosen = false;
            _addressEditorMenuOpen = true;
            if (!_isAddressEditing) OnAddressBarGotFocus(AddressBar, new RoutedEventArgs());
            tab = ActiveTab;
            original = editor.Text;
            start = editor.SelectionStart;
            count = editor.SelectionLength;
            undo.Visibility = editor.CanUndo && !editor.IsReadOnly ? Visibility.Visible : Visibility.Collapsed;
            cut.IsEnabled = count > 0 && !editor.IsReadOnly;
            copy.IsEnabled = count > 0;
            paste.IsEnabled = !editor.IsReadOnly && clipboard() is not null;
            all.IsEnabled = original.Length > 0;
            DismissSearchSuggestions(restoreText: false);
        };
        menu.Closed += (_, _) =>
        {
            _addressEditorMenuOpen = false;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!commandChosen && !_addressEditorMenuOpen && _isAddressEditing &&
                    editor.FocusState == FocusState.Unfocused && AddressBar.FocusState == FocusState.Unfocused)
                    OnAddressBarLostFocus(AddressBar, new RoutedEventArgs());
            });
        };

        void Run(Func<Task> command)
        {
            commandChosen = true;
            menu.Hide();
            var intendedTab = tab;
            var intendedText = original;
            var intendedStart = start;
            var intendedCount = count;
            DispatcherQueue.TryEnqueue(async () =>
            {
                if (!ReferenceEquals(intendedTab, ActiveTab) || editor.Text != intendedText ||
                    !ReferenceEquals(editor, FindAddressEditor(AddressBar))) return;
                editor.Focus(FocusState.Programmatic);
                editor.Select(intendedStart, intendedCount);
                await command();
            });
        }
        paste.Click += (_, _) =>
        {
            if (clipboard() is { } read) Run(() => PasteIntoAddressAsync(editor, read));
        };
        undo.Click += (_, _) => Run(() =>
        {
            if (editor.CanUndo)
            {
                editor.Undo();
                RefreshSmartAddressSuggestions(AddressBar);
            }
            return Task.CompletedTask;
        });
        copy.Click += (_, _) => Run(() => CopySelected(cutSelection: false));
        cut.Click += (_, _) => Run(() => CopySelected(cutSelection: true));
        all.Click += (_, _) => Run(() => { editor.SelectAll(); return Task.CompletedTask; });
        return menu;

        Task CopySelected(bool cutSelection)
        {
            if (editor.SelectionLength == 0) return Task.CompletedTask;
            try
            {
                var data = new DataPackage();
                data.SetText(editor.SelectedText);
                Clipboard.SetContent(data);
                if (cutSelection)
                {
                    var caret = editor.SelectionStart;
                    AddressBar.Text = editor.Text.Remove(caret, editor.SelectionLength);
                    editor.Select(caret, 0);
                    RefreshSmartAddressSuggestions(AddressBar);
                }
            }
            catch (Exception ex) { Diagnostics.Log("Address", $"Clipboard unavailable ({ex.GetType().Name})"); }
            return Task.CompletedTask;
        }
    }

    private async Task<bool> PasteIntoAddressAsync(TextBox editor, Func<Task<string>> read)
    {
        var request = ++_addressPasteRequest;
        var tab = ActiveTab;
        var original = editor.Text;
        var start = editor.SelectionStart;
        var length = editor.SelectionLength;
        try
        {
            var pasted = await read();
            if (request != _addressPasteRequest || !ReferenceEquals(tab, ActiveTab) ||
                !ReferenceEquals(editor, FindAddressEditor(AddressBar)) || editor.Text != original ||
                (editor.FocusState == FocusState.Unfocused && !_isAddressEditing)) return false;
            var (text, caret) = InsertAddressPaste(original, start, length, pasted);
            _holdSuggestionsForSidebar = false;
            _suppressInitialAddressSuggestions = false;
            if (!_isAddressEditing) OnAddressBarGotFocus(AddressBar, new RoutedEventArgs());
            AddressBar.Text = text;
            editor.Select(caret, 0);
            RefreshSmartAddressSuggestions(AddressBar);
            return true;
        }
        catch (Exception ex) { Diagnostics.Log("Address", $"Paste unavailable ({ex.GetType().Name})"); return false; }
    }

    internal static (string Text, int Caret) InsertAddressPaste(string existing, int start, int length, string pasted)
    {
        // The editor is single line. Preserve URL escapes and punctuation while
        // treating line breaks in copied prose as a boundary, not a navigation.
        var text = string.Join(" ", pasted.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).Trim();
        return text.Length == 0 ? (existing, start) :
            (existing[..start] + text + existing[(start + length)..], start + text.Length);
    }

    internal void InvokeAddressRefreshForTest() => OnAddressRefreshClick(AddressRefreshButton, new RoutedEventArgs());

    private void OnAddressBarTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
        {
            _holdSuggestionsForSidebar = false;
            _suppressInitialAddressSuggestions = false;
            RefreshSmartAddressSuggestions(sender);
            RootGrid.DispatcherQueue.TryEnqueue(ObserveOpticalPopup);
        }
    }

    private void OnAddressBarQuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        if (_addressHeadingPressed) { _addressHeadingPressed = false; return; }
        _ = SubmitSmartAddressAsync(args.QueryText, args.ChosenSuggestion as AddressSuggestion ?? SelectedSearchSuggestion);
    }

    internal async Task<int> FindInPageAsync(string query)
    {
        if (ActiveTab is null || string.IsNullOrEmpty(query))
        {
            FindCountText.Text = "0/0";
            return 0;
        }
        var qJson = JsonSerializer.Serialize(query);
        var script = $"(() => {{ const q = {qJson}; const text = document.body ? document.body.innerText : ''; const re = new RegExp(q.replace(/[.*+?^${{}}()|[\\]\\\\]/g, '\\\\$&'), 'gi'); const m = text.match(re); window.find(q, false, false, true); return m ? m.length : 0; }})()";
        var res = await ActiveTab.Engine.ExecuteScriptAsync(script);
        var count = int.TryParse(res, out var c) ? c : 0;
        FindCountText.Text = count > 0 ? $"1/{count}" : "0/0";
        return count;
    }

    internal async Task FindStepAsync(bool forward)
    {
        if (ActiveTab is null || string.IsNullOrEmpty(FindBox.Text)) return;
        var qJson = JsonSerializer.Serialize(FindBox.Text);
        await ActiveTab.Engine.ExecuteScriptAsync($"window.find({qJson}, false, {(forward ? "false" : "true")}, true)");
    }

    internal async Task ClearFindAsync()
    {
        FindBar.Visibility = Visibility.Collapsed;
        FindCountText.Text = "0/0";
        if (ActiveTab is not null)
            await ActiveTab.Engine.ExecuteScriptAsync("window.getSelection()?.removeAllRanges()");
    }

    private void OnFindTextChanged(object sender, TextChangedEventArgs e) => _ = FindInPageAsync(FindBox.Text);
    private void OnFindNextClick(object sender, RoutedEventArgs e) => _ = FindStepAsync(true);
    private void OnFindPrevClick(object sender, RoutedEventArgs e) => _ = FindStepAsync(false);
    private void OnFindCloseClick(object sender, RoutedEventArgs e) => _ = ClearFindAsync();
    private void OnFindBoxKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape) { _ = ClearFindAsync(); e.Handled = true; }
        else if (e.Key == VirtualKey.Enter) { _ = FindStepAsync(true); e.Handled = true; }
    }

    private void OnAddBookmarkClick(object sender, RoutedEventArgs e) =>
        ToggleBookmarkForUri(ActiveTab?.Engine.State.Uri, ActiveTab?.Title);

    private void OnBookmarkClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: BookmarkEntry b } && ActiveTab is not null && Uri.TryCreate(b.Url, UriKind.Absolute, out var u))
            _ = ActiveTab.Engine.NavigateAsync(u);
    }

    private void OnBookmarkPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: BookmarkEntry b } &&
            e.GetCurrentPoint(null).Properties.IsMiddleButtonPressed &&
            Uri.TryCreate(b.Url, UriKind.Absolute, out var u))
        {
            _ = OpenTabAsync(u, activate: true);
            e.Handled = true;
        }
    }

    private async void OnRenameBookmarkClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: BookmarkEntry b }) return;
        var box = new TextBox { Text = b.Title };
        var dlg = new ContentDialog { Title = "Rename Bookmark", Content = box, PrimaryButtonText = "Save", CloseButtonText = "Cancel", XamlRoot = RootGrid.XamlRoot };
        if (await dlg.ShowAsync() == ContentDialogResult.Primary && !string.IsNullOrWhiteSpace(box.Text))
            Store.RenameBookmark(b, box.Text.Trim());
    }

    private void OnRemoveBookmarkClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: BookmarkEntry b })
            Store.RemoveBookmark(b);
    }

    private void OnHistoryItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is HistoryEntry h && ActiveTab is not null && Uri.TryCreate(h.Url, UriKind.Absolute, out var u))
        {
            _ = ActiveTab.Engine.NavigateAsync(u);
            HistoryFlyout.Hide();
        }
    }

    private void OnOpenDownloadClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: DownloadItem d } && File.Exists(d.FilePath))
            Process.Start(new ProcessStartInfo(d.FilePath) { UseShellExecute = true });
    }

    private void OnShowDownloadFolderClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: DownloadItem d })
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{d.FilePath}\"") { UseShellExecute = true });
    }

    private void OnCancelDownloadClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: DownloadItem d })
        {
            d.CancelAction?.Invoke();
            d.Status = "Cancelled";
        }
    }

    internal async Task<bool> VerifyHoverGlowsForTestAsync()
    {
        var wasVisible = IsSidebarVisible;
        if (!wasVisible) ToggleSidebar();
        try
        {
            NewTabButton.ApplyTemplate();
            SidebarStartPageButton.ApplyTemplate();
            var toolbar = PointerSpot.VerifyForTest(AddressHoverGlow) &&
                PointerSpot.VerifyForTest(ToolbarTabGroupGlow) &&
                PointerSpot.VerifyForTest(NavPillGlow);
            SidebarStartPageButton.Focus(FocusState.Keyboard);
            for (var i = 0; i < 20; i++)
            {
                await Task.Delay(30);
                if (SearchRowDescendants(SidebarStartPageButton).OfType<ContentPresenter>()
                    .Any(face => face.Name == "ContextButtonFace" && face.Background is LinearGradientBrush gradient &&
                        gradient.GradientStops.Select(stop => stop.Color)
                            .SequenceEqual(ContextMenuAppearance.CreateHighlight().GradientStops.Select(stop => stop.Color))))
                    return toolbar;
            }
            return false;
        }
        finally { if (!wasVisible) ToggleSidebar(); }
    }

    internal bool RightToolbarHasNoDividersForTest =>
        RightToolbarItems.Children.Contains(ToolbarTabGroup) &&
        RightToolbarItems.Children.All(item => item is not Border) &&
        ToolbarTabGroupButtons.Children.Count == 2 &&
        ToolbarTabGroupButtons.Children.IndexOf(NewTabButton) == 0 &&
        ToolbarTabGroupButtons.Children.IndexOf(TabOverviewButton) == 1 &&
        SidebarButton.Width == SidebarButton.Height;

    internal bool VerifyPointerWindowHitForTest() => PointerSpot.VerifyWindowHitForTest(RootGrid, AddressFieldBorder);

    internal bool TabDividersMatchSelectionForTest =>
        Tabs.Count >= 4 && !_appliedVerticalTabs &&
        Enumerable.Range(0, Tabs.Count).All(i => (Tabs[i].TabDividerVisibility == Visibility.Visible) ==
            (i + 1 < Tabs.Count && !Tabs[i].IsSelected && !Tabs[i + 1].IsSelected));

    private void UpdateTabDividers()
    {
        for (var i = 0; i < Tabs.Count; i++)
            Tabs[i].ShowsTabDivider = !_appliedVerticalTabs && i + 1 < Tabs.Count &&
                !Tabs[i].IsSelected && !Tabs[i + 1].IsSelected;
    }

    internal void FocusAddressBarForTest()
    {
        AddressBar.Focus(FocusState.Programmatic);
        if (!_isAddressEditing) OnAddressBarGotFocus(AddressBar, new RoutedEventArgs());
    }

    internal bool FocusStartPageAddressForTest()
    {
        AddressBar.Focus(FocusState.Programmatic);
        var isEmpty = string.IsNullOrEmpty(AddressBar.Text);
        BackButton.Focus(FocusState.Programmatic);
        return isEmpty;
    }

    internal void SetAddressLoadingProgressForTest(double progress)
    {
        AddressLoadProgress.Visibility = Visibility.Visible;
        AddressLoadProgress.Opacity = 0.24;
        AddressLoadProgress.Width = Math.Max(0, (AddressFieldBorder.ActualWidth - 2) * Math.Clamp(progress, 0, 1));
    }

    internal async Task FadeAddressLoadingForTestAsync()
    {
        await FadeAddressLoadingAsync();
    }

    private void StartAddressLoadingAnimation()
    {
        var id = ++_addressLoadingAnimationId;
        AddressLoadProgress.Visibility = Visibility.Visible;
        AddressLoadProgress.Opacity = 0.24;
        _ = AnimateAddressLoadingAsync(id);
    }

    private async Task AnimateAddressLoadingAsync(int id)
    {
        var elapsed = 0;
        while (id == _addressLoadingAnimationId)
        {
            var t = Math.Clamp(elapsed / 1200.0, 0, 1);
            var eased = t * t * (3 - 2 * t);
            SetAddressLoadingProgressForTest(0.20 + (0.70 * eased));
            elapsed += 50;
            if (elapsed > 1200) break;
            await Task.Delay(50);
        }
    }

    private void CompleteAddressLoadingAnimation()
    {
        ++_addressLoadingAnimationId;
        if (AddressLoadProgress.Visibility != Visibility.Visible) return;
        SetAddressLoadingProgressForTest(1.0);
        _ = FadeAddressLoadingAsync();
    }

    private async Task FadeAddressLoadingAsync()
    {
        for (var i = 0; i <= 4; i++)
        {
            AddressLoadProgress.Opacity = 0.24 * (1 - i / 4.0);
            await Task.Delay(40);
        }
        AddressLoadProgress.Visibility = Visibility.Collapsed;
        AddressLoadProgress.Width = 0;
        AddressLoadProgress.Opacity = 0.24;
    }

    internal UIElement VisualRootForScreenshot => RootGrid;

    private readonly Dictionary<(VirtualKey Key, VirtualKeyModifiers Modifiers), Action> _browserShortcuts = new();

    private static VirtualKeyModifiers ReadBrowserShortcutModifiers()
    {
        var mods = VirtualKeyModifiers.None;
        if (OverviewModifierDown(VirtualKey.Control)) mods |= VirtualKeyModifiers.Control;
        if (OverviewModifierDown(VirtualKey.Shift)) mods |= VirtualKeyModifiers.Shift;
        if (OverviewModifierDown(VirtualKey.Menu)) mods |= VirtualKeyModifiers.Menu;
        if (OverviewModifierDown(VirtualKey.LeftWindows) || OverviewModifierDown(VirtualKey.RightWindows))
            mods |= VirtualKeyModifiers.Windows;
        return mods;
    }

    private bool TryRunBrowserShortcut(VirtualKey key, VirtualKeyModifiers modifiers, bool repeat)
    {
        if (!_browserShortcuts.TryGetValue((key, modifiers), out var action)) return false;
        if (!repeat) action();
        return true;
    }

    private void RegisterShortcuts()
    {
        AddAccel(VirtualKey.T, VirtualKeyModifiers.Control, () =>
            _ = IsTabOverviewOpen ? OpenNewTabFromOverviewAsync() : OpenProfileNewTabWithMotionAsync());
        AddAccel(VirtualKey.F11, VirtualKeyModifiers.None, ToggleFullScreen);
        AddAccel((VirtualKey)0xBC, VirtualKeyModifiers.Control, () => OpenSettingsWindow()); // VK_OEM_COMMA
        AddAccel(VirtualKey.T, VirtualKeyModifiers.Menu | VirtualKeyModifiers.Shift, ShowToolbarCustomization);
        AddAccel(VirtualKey.N, VirtualKeyModifiers.Control, OpenAnotherProfileWindow);
        AddAccel(VirtualKey.Q, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, QuitAndSaveWindows);
        AddAccel(VirtualKey.T, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, () => _ = ReopenLastClosedTabAsync());
        AddAccel(VirtualKey.W, VirtualKeyModifiers.Control, () =>
        {
            if (ActiveTab is { } tab) _ = IsTabOverviewOpen ? ExecuteOverviewPointerCommandAsync(tab) : CloseTabAsync(tab);
        });
        AddAccel(VirtualKey.L, VirtualKeyModifiers.Control, FocusAddressFromShortcut);
        AddAccel(VirtualKey.R, VirtualKeyModifiers.Control, ReloadCurrentPage);
        AddAccel(VirtualKey.F, VirtualKeyModifiers.Control, () => { FindBar.Visibility = Visibility.Visible; FindBox.Focus(FocusState.Keyboard); });
        AddAccel(VirtualKey.H, VirtualKeyModifiers.Control, () =>
        {
            if (_historyPopupOpen) DismissUtilityPopupWithMotion(HistoryFlyout);
            else HistoryFlyout.ShowAt(SidebarLayoutOpen ? SidebarHistoryButton : NavPill);
        });
        AddAccel(VirtualKey.D, VirtualKeyModifiers.Control, () => SaveFavorite(ActiveTab?.Engine.State.Uri, ActiveTab?.Title));
        AddAccel(VirtualKey.F8, VirtualKeyModifiers.None,
            () => SetTabOverviewOpen(!IsTabOverviewOpen, select: null, surfaceMotion: true));
        AddAccel(OverviewLegacyKey, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift,
            () => SetTabOverviewOpen(!IsTabOverviewOpen, select: null, surfaceMotion: true));
        AddAccel(VirtualKey.Tab, VirtualKeyModifiers.Control, () => CycleTab(1));
        AddAccel(VirtualKey.Tab, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, () => CycleTab(-1));
        AddAccel(VirtualKey.Left, VirtualKeyModifiers.Menu, () => NavigateHistoryWithMotion(ActiveTab, forward: false));
        AddAccel(VirtualKey.Right, VirtualKeyModifiers.Menu, () => NavigateHistoryWithMotion(ActiveTab, forward: true));

        for (var i = 0; i < 9; i++)
        {
            var idx = i;
            AddAccel((VirtualKey)((int)VirtualKey.Number1 + i), VirtualKeyModifiers.Control, () =>
            {
                if (idx < Tabs.Count) TabStrip.SelectedIndex = idx;
            });
        }
    }

    private void AddAccel(VirtualKey key, VirtualKeyModifiers mods, Action action)
    {
        _browserShortcuts.Add((key, mods), action);
        var accel = new KeyboardAccelerator { Key = key, Modifiers = mods };
        accel.Invoked += (_, e) => e.Handled = TryRunBrowserShortcut(key, mods, repeat: false);
        RootGrid.KeyboardAccelerators.Add(accel);
    }

    internal void CycleTab(int delta)
    {
        if (Tabs.Count <= 1 || delta == 0) return;
        var previous = ActiveTab;
        var next = (TabStrip.SelectedIndex + delta + Tabs.Count) % Tabs.Count;
        TabStrip.SelectedIndex = next;
        if (ActiveTab is { } selected && !ReferenceEquals(previous, selected))
            PresentKeyboardPageSwipe(selected, delta);
    }
}

internal sealed partial class BrowserTab : INotifyPropertyChanged
{
    public IBrowserTabEngine Engine { get; }
    public DateTime LastActiveUtc { get; set; } = DateTime.UtcNow;
    public bool IsSuspended { get; set; }
    internal Uri? PendingChromeNavigation { get; set; }
    internal Uri? InitialTabAddress { get; set; }
    internal long AppliedSavedHomeRevision { get; set; }
    internal long SavedStartPageDocumentRevision { get; set; }

    private BitmapImage? _previewImage;
    internal Uri? OverviewPreviewUri { get; set; }
    public Visibility OverviewPreviewPlaceholder => PreviewImage is null ? Visibility.Visible : Visibility.Collapsed;
    public BitmapImage? PreviewImage
    {
        get => _previewImage;
        set { _previewImage = value; Changed(nameof(PreviewImage)); Changed(nameof(OverviewPreviewPlaceholder)); }
    }

    private string _title = "New Tab";
    private bool _isLoading;
    private bool? _loadingForTest;
    private BitmapImage? _favicon;
    private bool _isPinned;
    private bool _isMuted;
    private bool _isAudioPlaying;
    private bool _isHovered;
    private bool _isSelected;
    private double _tabWidth = 160;
    private Brush _selectedBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 210, 218, 230));
    private Brush _unselectedBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 241, 242, 244));
    private Brush _textBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 29, 38, 53));

    public bool IsPinned
    {
        get => _isPinned;
        set
        {
            if (_isPinned != value)
            {
                _isPinned = value;
                Changed(nameof(IsPinned));
                Changed(nameof(TitleVisibility));
                Changed(nameof(PinnedVisibility));
                Changed(nameof(CloseVisibility));
                Changed(nameof(AudioVisibility));
                Changed(nameof(PinMenuText));
            }
        }
    }

    public bool IsMuted
    {
        get => _isMuted;
        set
        {
            if (_isMuted != value)
            {
                _isMuted = value;
                Changed(nameof(IsMuted));
                Changed(nameof(AudioVisibility));
                Changed(nameof(AudioGlyph));
                Changed(nameof(MuteMenuText));
            }
        }
    }

    public bool IsAudioPlaying
    {
        get => _isAudioPlaying;
        set
        {
            if (_isAudioPlaying != value)
            {
                _isAudioPlaying = value;
                Changed(nameof(IsAudioPlaying));
                Changed(nameof(AudioVisibility));
            }
        }
    }

    public bool IsHovered
    {
        get => _isHovered;
        set
        {
            if (_isHovered != value)
            {
                _isHovered = value;
                Changed(nameof(IsHovered));
                Changed(nameof(VerticalHighlightVisibility));
                Changed(nameof(TabStripTextBrush));
                Changed(nameof(CloseVisibility));
            }
        }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected != value)
            {
                _isSelected = value;
                Changed(nameof(IsSelected));
                Changed(nameof(SelectedVisibility));
                Changed(nameof(VerticalHighlightVisibility));
                Changed(nameof(TabStripTextBrush));
            }
        }
    }

    public double TabWidth
    {
        get => _tabWidth;
        set { if (Math.Abs(_tabWidth - value) > 0.1) { _tabWidth = value; Changed(nameof(TabWidth)); } }
    }

    public string PinMenuText => IsPinned ? "Unpin Tab" : "Pin Tab";
    public string MuteMenuText => IsMuted ? "Unmute Tab" : "Mute Tab";
    public string AudioGlyph => IsMuted ? "\uE74F" : "\uE767";
    public Visibility TitleVisibility => IsPinned && !_verticalTabPresentation ? Visibility.Collapsed : Visibility.Visible;
    public Visibility PinnedVisibility => IsPinned ? Visibility.Visible : Visibility.Collapsed;
    public Visibility CloseVisibility => !IsPinned && IsHovered ? Visibility.Visible : Visibility.Collapsed;
    private bool _showsTabDivider;
    internal bool ShowsTabDivider
    {
        set
        {
            if (_showsTabDivider == value) return;
            _showsTabDivider = value;
            Changed(nameof(TabDividerVisibility));
        }
    }
    public Visibility TabDividerVisibility => _showsTabDivider ? Visibility.Visible : Visibility.Collapsed;
    private string _overviewStackLabel = "";
    public string OverviewStackLabel
    {
        get => _overviewStackLabel;
        set
        {
            if (_overviewStackLabel == value) return;
            _overviewStackLabel = value;
            Changed(nameof(OverviewStackLabel));
            Changed(nameof(OverviewStackVisibility));
        }
    }
    public Visibility OverviewStackVisibility => _overviewStackLabel.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    public Visibility SelectedVisibility => IsSelected ? Visibility.Visible : Visibility.Collapsed;
    public Brush SelectedBrush => _selectedBrush;
    public Brush SelectedOutlineBrush { get; private set; } = new SolidColorBrush(Color.FromArgb(255, 111, 117, 126));
    public Brush UnselectedBrush => _unselectedBrush;
    public Brush TextBrush => _textBrush;
    private Brush? _brightTabStripFill;
    private Brush? _brightTabStripText;
    private Brush? _brightTabStripOutline;
    public Brush TabStripSelectedBrush => _brightTabStripFill ?? SelectedBrush;
    public double TabStripSelectedOpacity => _brightTabStripFill is null ? 0.84 : 1;
    public Brush TabStripSelectedOutlineBrush => _brightTabStripOutline ?? SelectedOutlineBrush;
    private Brush? _verticalHighlightInk;
    private Brush? _brightHorizontalTitleInk;
    public Brush TabStripTextBrush => _verticalTabPresentation
        ? VerticalHighlightVisibility == Visibility.Visible ? _verticalHighlightInk ?? TextBrush : TextBrush
        : _brightHorizontalTitleInk ?? (IsSelected ? _brightTabStripText ?? TextBrush : TextBrush);
    public Visibility AudioVisibility => (IsAudioPlaying || IsMuted) && !IsPinned ? Visibility.Visible : Visibility.Collapsed;

    public string Title
    {
        get => _title;
        private set { if (_title != value) { _title = value; Changed(nameof(Title)); } }
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (_isLoading != value)
            {
                _isLoading = value;
                Changed(nameof(IsLoading));
                Changed(nameof(LoadingVisibility));
                Changed(nameof(FaviconVisibility));
                Changed(nameof(TabFaviconPlaceholderVisibility));
            }
        }
    }

    public BitmapImage? Favicon
    {
        get => _favicon;
        private set
        {
            _favicon = value;
            Changed(nameof(Favicon));
            Changed(nameof(FaviconVisibility));
            Changed(nameof(TabFaviconPlaceholderVisibility));
        }
    }

    public Visibility LoadingVisibility => IsLoading ? Visibility.Visible : Visibility.Collapsed;
    public Visibility FaviconVisibility => !IsLoading && Favicon is not null ? Visibility.Visible : Visibility.Collapsed;
    // The fallback must not show through a transparent favicon or overlap the loading ring.
    public Visibility TabFaviconPlaceholderVisibility => !IsLoading && Favicon is null ? Visibility.Visible : Visibility.Collapsed;

    public event PropertyChangedEventHandler? PropertyChanged;

    public BrowserTab(IBrowserTabEngine engine) => Engine = engine;

    internal void SetTheme(ElementTheme theme, Color? pageColor = null, bool highContrast = false,
        bool brightHorizontal = false, bool brightTabTitles = false)
    {
        var dark = theme == ElementTheme.Dark;
        var selected = dark
            ? Windows.UI.Color.FromArgb(255, 70, 82, 100)
            : Windows.UI.Color.FromArgb(255, 194, 214, 242);
        var unselected = dark
            ? Windows.UI.Color.FromArgb(255, 39, 45, 55)
            : Windows.UI.Color.FromArgb(255, 239, 241, 244);
        if (pageColor is { } tint)
            (selected, unselected) = MainWindow.CreatePageTabPalette(tint, theme);
        _selectedBrush = new SolidColorBrush(selected);
        _unselectedBrush = new SolidColorBrush(unselected);
        _textBrush = theme == ElementTheme.Dark
            ? new SolidColorBrush(Windows.UI.Color.FromArgb(255, 243, 245, 248))
            : new SolidColorBrush(Windows.UI.Color.FromArgb(255, 29, 38, 53));
        SelectedOutlineBrush = new SolidColorBrush(highContrast
            ? new Windows.UI.ViewManagement.UISettings().GetColorValue(Windows.UI.ViewManagement.UIColorType.Foreground)
            : dark ? Color.FromArgb(255, 145, 155, 170) : Color.FromArgb(255, 111, 117, 126));
        _verticalHighlightInk = new SolidColorBrush(highContrast
            ? new Windows.UI.ViewManagement.UISettings().UIElementColor(Windows.UI.ViewManagement.UIElementType.HighlightText)
            : Microsoft.UI.Colors.White);
        _brightHorizontalTitleInk = !highContrast && brightHorizontal && brightTabTitles
            ? new SolidColorBrush(MainWindow.BrightBackgroundInk) : null;
        // Preserve a readable selected pill when Home's translucent strip has bright
        // wallpaper under it but the application itself is in Dark mode.
        var bright = MainWindow.CreateBrightSelectedTabPalette(selected, pageColor, theme, highContrast, brightHorizontal,
            forceBrightTitle: _brightHorizontalTitleInk is not null);
        _brightTabStripFill = bright is { } palette ? new SolidColorBrush(palette.Fill) : null;
        _brightTabStripText = bright is { } contrast ? new SolidColorBrush(contrast.Text) : null;
        _brightTabStripOutline = bright is { } edge ? new SolidColorBrush(edge.Outline) : null;
        Changed(nameof(SelectedOutlineBrush));
        Changed(nameof(SelectedBrush));
        Changed(nameof(UnselectedBrush));
        Changed(nameof(TextBrush));
        Changed(nameof(TabStripSelectedBrush));
        Changed(nameof(TabStripSelectedOpacity));
        Changed(nameof(TabStripSelectedOutlineBrush));
        Changed(nameof(TabStripTextBrush));
    }

    public void UpdateFromState(TabState state)
    {
        Title = string.IsNullOrWhiteSpace(state.Title) ? "New Tab" : state.Title;
        IsLoading = _loadingForTest ?? state.IsLoading;
        if (state.FaviconUri is null)
            Favicon = null;
        else if (Favicon?.UriSource != state.FaviconUri)
            Favicon = new BitmapImage(state.FaviconUri);
    }

    internal void SetLoadingForTest(bool loading)
    {
        _loadingForTest = loading;
        IsLoading = loading;
    }

    private void Changed(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
