# M0 Results

- Project: `Meridian.Shell` (unpackaged WinUI 3, `net8.0-windows10.0.19041.0`, `WindowsPackageType=None`, `EnableCoreMrtTooling=false`, `Microsoft.WindowsAppSDK` 1.6.250108002).
- Engine: `WebView2TabEngine : IBrowserTabEngine` and `WebView2EngineFactory : IEngineFactory` in `Meridian.Shell/Engine/WebView2TabEngine.cs`.
- Title bar: `ExtendsContentIntoTitleBar = true`, `SetTitleBar(DragRegion)`, `AppWindow.TitleBar` `LeftInset`/`RightInset` scaled by `XamlRoot.RasterizationScale`.
- Tabs: 10 `WebView2TabEngine` instances hosted in `WebViewHost` with `Visibility` toggling for instant switching.
- Build: `dotnet build Meridian.Shell\Meridian.Shell.csproj --no-restore -p:Platform=x64` -> Succeeded (0 warnings, 0 errors).
- Runtime checks (drag, Snap Layouts, 100/150/200% DPI caption buttons, per-tab memory): Pending interactive GUI run on Windows desktop.
- Self-contained build (`WindowsAppSDKSelfContained=true`, `EnableCoreMrtTooling=false`): `dotnet build -c Debug` succeeded (0 warnings, 0 errors).
- Launch check: `Meridian.Shell.exe` exited with `0xC000027B` (`XamlParseException`: `ms-appx:///Microsoft.UI.Xaml/Themes/themeresources.xaml` not found).
- Cause: `dotnet build` lacks VS `AppxPackage` tasks for `MrtCore.PriGen.targets` PRI merging; needs MSBuild/VS or `Microsoft.UI.Xaml.pri` merge.
