# Architecture deep-dive — TaktisLiteDLP
> Detail tier for CLAUDE.md. Monitoring + adapter + persistence sections moved verbatim 2026-10-14.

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

## Settings and Persistence

- **App settings**: `SettingsManager` singleton → `%APPDATA%\TaktisLiteDLP\settings.json`
- **Release phase config**: `ReleasePhaseManager` → `release-phase-config.json` next to the exe
- **App logs**: `%APPDATA%\TaktisLiteDLP\Logs\`
- **Sidekick watchdog log**: `%LOCALAPPDATA%\TLDLP\watchdog.log`
- **Squirrel update log**: `%LOCALAPPDATA%\TaktisLiteDLP\SquirrelSetup.log`
