# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Build Commands

```powershell
# Debug build
dotnet build TaktisLiteDLP.csproj

# Release build (also publishes sidekick + startup stub as side effects)
dotnet build TaktisLiteDLP.csproj --configuration Release

# Package for distribution (Squirrel.Windows)
.\scripts\build-squirrel.ps1 <version>           # e.g. 1.0.4
.\scripts\build-squirrel.ps1 <version> -Sign     # with code signing

# Deploy
.\scripts\deploy-release.ps1 <version> -Environment staging -Deploy
.\scripts\deploy-release.ps1 <version> -Environment production -Deploy

# Test update pipeline locally
.\scripts\test-update-pipeline.ps1 -Version <version> -Environment local -Cleanup
```

Kill running processes before rebuilding to avoid "file in use" errors:
```powershell
Stop-Process -Name TaktisLiteDLP, TLDLP.sidekick -Force -ErrorAction SilentlyContinue
```

## Three-Process Architecture

The app runs as three cooperating executables:

1. **`TaktisLiteDLP.StartupStub.exe`** — Registered in Windows Startup Apps. Does not run the DLP. Only checks that the Task Scheduler task (`TaktisLiteDLP_AutoStart`) exists and alerts the user if it's missing.

2. **`TaktisLiteDLP.exe`** — Main WPF app. Requires admin (declared in `app.manifest`). Launched at logon via Windows Task Scheduler (not directly via startup). Self-contained .NET 6.0 win-x64 binary.

3. **`TLDLP.sidekick.exe`** — Watchdog process launched by the main app. Polls every 3 seconds; restarts `TaktisLiteDLP.exe` if it dies unexpectedly. Uses a `clean_shutdown.flag` sentinel at `%LOCALAPPDATA%\TLDLP\` to distinguish crash vs. clean exit. Runs at `AboveNormal` priority with Windows power throttling disabled to prevent OS suspension.

The sidekick uses a named mutex (`Local\TLDLP_SIDEKICK_{SID}`) and a named event (`Local\TLDLP_EXIT_{SID}`) scoped to the current user SID to prevent duplicate instances and coordinate shutdown.

## Monitoring Components (MainWindow.xaml.cs fields)

| Component | Class | Detects |
|-----------|-------|---------|
| Vault file activity | `VaultWatcher` | FileSystemWatcher on vault folder |
| Clipboard | `ClipboardWatcher` | Clipboard reads/writes |
| File open/access | `FileAccessInterceptor` | File access by external processes |
| Delete + move | `FileSystemOperationDetector` | Unified replace for the older separate `FileSystemDeleteDetector` / `FileSystemMoveDetector` |
| Drag-drop | `ProtectedFolderDragDetector` | Drag operations out of vault |
| Upload dialogs | `UploadDialogMonitor` | OS file-picker dialogs triggered by browsers/apps |

`MainWindow.xaml.cs` wires all these together and handles the authorization dialog flows (Allow Once, Allow Always, Deny).

## COM Adapters and UIA

**`ComAdapters/`** — Per-application resolvers that use COM automation to get the currently active document path from Office apps, Acrobat, Photoshop, LibreOffice, OneNote, and Visual Studio. All implement `IActiveDocPathResolver` and are registered in `ComAdapterRegistry`.

**`Uia/UiaPathScraper.cs`** — UI Automation fallback for apps that don't support COM. Scrapes window title / dialog text to infer file paths.

These are used by `FileAccessInterceptor` to determine what file an app is trying to access when a vault operation is intercepted.

## Serial Key Validation

Flow: `SerialKeyValidator` → `ISerialKeyRepository` → `GoogleSheetsSerialKeyRepository` (primary) with fallback to hardcoded legacy keys (emergency only, controlled by `ReleasePhaseManager.UseHardcodedKeys`).

Google Sheets API credentials (`service-credentials.json`) are embedded as a resource. At runtime `SecureCredentialLoader` (`Services/`) tries sources in priority order:
1. DPAPI-encrypted embedded resource (production)
2. DPAPI-encrypted file on disk (deployment)
3. `service-credentials.json` next to the exe (local dev)
4. `GOOGLE_APPLICATION_CREDENTIALS_JSON` env var

**`service-credentials.json` must never be committed.** It is already in `.gitignore`.

## Settings and Persistence

- **App settings**: `SettingsManager` singleton → `%APPDATA%\TaktisLiteDLP\settings.json`
- **Release phase config**: `ReleasePhaseManager` → `release-phase-config.json` next to the exe
- **App logs**: `%APPDATA%\TaktisLiteDLP\Logs\`
- **Sidekick watchdog log**: `%LOCALAPPDATA%\TLDLP\watchdog.log`
- **Squirrel update log**: `%LOCALAPPDATA%\TaktisLiteDLP\SquirrelSetup.log`

## Auto-Update System

`SimpleUpdateChecker` polls `https://api.github.com/repos/legonoroy8/TaktisLiteDLP/releases/latest`. `UpdateManager` handles download and install via Squirrel.Windows delta packages. Squirrel build produces `Setup.exe` + `.nupkg` delta files in `Releases/v{version}/`.

## Key Constraints

- **Admin required at runtime** — `app.manifest` declares `requireAdministrator`. The Task Scheduler task must be configured to run elevated.
- **Windows-only** — WPF + WinForms hybrid, win-x64 self-contained. Do not introduce cross-platform abstractions.
- **Sidekick must be self-contained** — It must run without any installed .NET runtime. Its `.csproj` sets `SelfContained=true` and `PublishSingleFile=true`.
- **No NTFS permission changes** — Monitoring uses `FileSystemWatcher` and hooks, not ACL modifications on the vault.
