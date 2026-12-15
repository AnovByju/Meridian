# Chrome Web Store Extension Install Results

- **Build**: `dotnet build Meridian.Shell.csproj -c Debug -p:Platform=x64 --no-restore` — **0 warnings, 0 errors**.
- **Core Selftest**: `dotnet run --project Meridian.Core.Selftest --no-restore` — **PASS** (14/14).
- **Shell Selftest (`--selftest`)**: **PASS** (exit code 0).
- **Implemented**:
  - `ChromeStoreClient` (`Meridian.Core/Extensions/ChromeStoreClient.cs`): parses 32-char `[a-p]{32}` IDs and `chromewebstore.google.com/detail/...` URLs, builds update2 CRX3 URLs with `prodversion`, and verifies CRX3 magic/version/protobuf public key -> derived extension ID match.
  - `StoreBanner` (`InfoBar` in `MainWindow.xaml`): appears on `chromewebstore.google.com/detail/...` pages with `"Add to Meridian"` action.
  - `InstallFromStoreAsync` (`MainWindow.Extensions.cs`): downloads CRX3 from configurable `store_base_url`, rejects ID mismatches and MV2/unserved packages with clear messages, unpacks via `ExtensionUnpacker`, prompts permission confirmation with broad-host warning, installs via `IExtensionService.InstallFromFolderAsync`, and persists `ext_source_<id>`.
- **Not verified without internet**: Live download from `clients2.google.com/service/update2/crx` and real-world MV3 extension install from the live Chrome Web Store.
