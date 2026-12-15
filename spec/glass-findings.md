# Glass, Material, Vibrancy, and Corner-Radius Findings

Sources searched: `spec\ui-spec.md`, `spec\features.md`, `spec\architecture-v2.md`, and `C:\379\theSafariProject\realPkg\System\Applications\Safari.app` (including `Safari.framework` and `SafariSharedUI.framework` `.nib` archives).

## Findings by Source

1. **`spec\ui-spec.md`**
   - `WindowBackdropVisualEffectView` (line 65): Start Page backdrop visual effect view.
   - `UnifiedFieldBezelView` / `UnifiedFieldAppearance*.car` (line 86): Light, dark, Private Browsing, and high-contrast visual assets for the address bar (`SearchFieldTextured_*`, `TextFieldTextured_*`).
   - `SidebarContainerView` (line 54): Collapsible left sidebar, default divider width `300` px (`SidebarSplitViewDividerPosition`).
   - `UnifiedTabBarCompactLayout` (line 40): Merges Unified Field into active tab pill; optionally tints toolbar/tab bar to match active page theme.

2. **`realPkg\System\...\Base.lproj\*.nib`**
   - `NSVisualEffectView` / `WindowBackdropVisualEffectView` / `NSGlassEffectView` / `cornerRadius` tokens found in:
     - `StartPageViewController.nib`
     - `StartPagePrivacyReport.nib`
     - `StartPageFeatureAvailabilityCollectionViewItem.nib`
     - `StartPageOnboardingCollectionViewItem.nib`
     - `StartPagePasswordBreachWarningCollectionViewItem.nib`
     - `CreateProfilePreferencesViewController.nib`
     - `BrowserDataImportConflictsPanel.nib`
     - `ExtensionsPreferences.nib`
   - Note: `.nib` files are compiled binary `NIBArchive`s; exact numeric float values for `cornerRadius`, `blurRadius`, and `material` enum constants are not plain-text in the binary archive without full `NIBArchive` decoding.

## Windows / WinUI 3 Mapping

- **Mica base**: `MicaBackdrop` on `MainWindow` (`SystemBackdrop`).
- **Toolbar & Sidebar glass**: Reusable `GlassSurface` style/control using `DesktopAcrylicBackdrop` or Composition `AcrylicBrush` / `BackdropBlur` + tint + saturation + 1px top/inner edge highlight + soft drop shadow, adapting to `ActualTheme` (Light/Dark) and Windows High Contrast.
- **Outer-to-button corner curve**: Concentric corner radius from the window/toolbar edge to the traffic-light buttons (e.g., `10px` outer / `6px` button).
