# Meridian Settings Reference

| Key | Default | Reader |
| --- | --- | --- |
| `startup_behavior` | `start_page` | `SettingsWindow.BuildGeneralPane` / `MainWindow.InitializeStartupTabsAsync` |
| `new_tab_behavior` | `start_page` | `SettingsWindow.BuildGeneralPane` |
| `homepage` | `https://www.google.com` | `SettingsWindow.BuildGeneralPane` |
| `downloads_path` | `%USERPROFILE%\Downloads` | `SettingsWindow.BuildGeneralPane` |
| `theme` | `system` | `SettingsWindow.BuildAppearancePane` / `MainWindow.SetThemeAsync` |
| `glass_intensity` | `medium` | `SettingsWindow.BuildAppearancePane` / `GlassSurface` |
| `window_buttons` | `safari` | `MainWindow.UseSafariWindowButtons` / `SettingsWindow.BuildAppearancePane` |
| `animations_mode` | `system` | `SettingsWindow.BuildAppearancePane` |
| `tab_creation_policy` | `automatically` | `SettingsWindow.BuildTabsPane` |
| `ctrl_click_makes_tabs` | `1` | `SettingsWindow.BuildTabsPane` |
| `tab_width_mode` | `equal` | `SettingsWindow.BuildTabsPane` |
| `search_engine` | `google` | `SettingsWindow.BuildSearchPane` |
| `search_custom_url` | `https://www.google.com/search?q={query}` | `SettingsWindow.BuildSearchPane` |
| `search_suggestions` | `1` | `SettingsWindow.BuildSearchPane` |
| `tracking_prevention` | `balanced` | `SettingsWindow.BuildPrivacyPane` |
| `cookie_policy` | `block_third_party` | `SettingsWindow.BuildPrivacyPane` |
| `site_settings` | `""` | `SettingsWindow.BuildWebsitesPane` |
| `show_full_url` | `0` | `SettingsWindow.BuildAdvancedPane` |
| `developer_tools` | `0` | `SettingsWindow.BuildAdvancedPane` |
| `startpage_sections` | `favorites:1,...` | `StartPageManager.GetSections` |
| `startpage_bg_enabled` | `0` | `MainWindow.BuildStartPageHtml` |
| `startpage_bg` | `tahoe-dunes` | `MainWindow.BuildStartPageHtml` |
| `startpage_custom_bgs` | `""` | `StartPageManager.GetCustomBackgrounds` |

## Default browser and local files

Open **Meridian → Settings → General → Make Meridian default…**. In Windows Default apps, choose Meridian as the default browser and select any supported file types you want it to open by default, such as **.pdf**, **.html**, and **.htm**. The installer also registers **.xhtml**, **.xht**, and **.shtml**. Changing the browser default may not change your existing PDF app. Meridian never changes those selections for you.
