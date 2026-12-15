# Design Tokens (from realPkg / glass-findings.md)

## Extracted / Known Tokens
- `SidebarSplitViewDividerPosition`: `300` px (from `spec/glass-findings.md`)
- `WindowCornerRadius` (outer): `10` px (`spec/glass-findings.md`)
- `ToolbarButtonCornerRadius` (inner concentric): `6` px (`spec/glass-findings.md`)
- `TabPillCornerRadius`: `8` px (Safari-proportioned pill tab)
- `AddressBarCornerRadius`: `8` px
- `ToolbarHeight`: `42` px
- `TabStripHeight`: `34` px

## NIBArchive Decoder Notes
- Attempted `NIBArchive` decoding on `.nib` files under `realPkg\System\Applications\Safari.app` (`StartPageViewController.nib`, `StartPagePrivacyReport.nib`, `ExtensionsPreferences.nib`, etc.) via `tools\decode_nib.ps1`.
- Exact numeric float values for `cornerRadius`, `blurRadius`, and `NSVisualEffectMaterial` enum constants could not be cleanly extracted from the compiled `NIBArchive` key/value tables; XAML resources use the known values above and `spec/glass-findings.md` defaults.
