# TaktisLiteDLP
> Mirror: `CLAUDE.md` ↔ `AGENTS.md` byte-identical. Edit both, same session, same commit.

Windows-only DLP desktop app · .NET 6 WPF + WinForms hybrid · win-x64 self-contained · Squirrel.Windows packaging + GitHub-releases auto-update.
Deep dives: `docs/ARCHITECTURE.md` (monitoring components, COM/UIA adapters, persistence paths), `docs/BUILD_AND_DEPLOYMENT.md` (Squirrel + deploy runbook), `docs/archive/` (Phase-1 resilience history, 2025-10).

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

Monitoring component table + COM/UIA path resolution detail: `docs/ARCHITECTURE.md`.

## Serial Key Validation

Flow: `SerialKeyValidator` → `ISerialKeyRepository` → `GoogleSheetsSerialKeyRepository` (primary) with fallback to hardcoded legacy keys (emergency only, controlled by `ReleasePhaseManager.UseHardcodedKeys`).

Google Sheets API credentials (`service-credentials.json`) are embedded as a resource. At runtime `SecureCredentialLoader` (`Services/`) tries sources in priority order:
1. DPAPI-encrypted embedded resource (production)
2. DPAPI-encrypted file on disk (deployment)
3. `service-credentials.json` next to the exe (local dev)
4. `GOOGLE_APPLICATION_CREDENTIALS_JSON` env var

**`service-credentials.json` must never be committed.** It is already in `.gitignore`.

## Auto-Update System

`SimpleUpdateChecker` polls `https://api.github.com/repos/legonoroy8/TaktisLiteDLP/releases/latest`. `UpdateManager` handles download and install via Squirrel.Windows delta packages. Squirrel build produces `Setup.exe` + `.nupkg` delta files in `Releases/v{version}/`.

## Key Constraints

- **Admin required at runtime** — `app.manifest` declares `requireAdministrator`. The Task Scheduler task must be configured to run elevated.
- **Windows-only** — WPF + WinForms hybrid, win-x64 self-contained. Do not introduce cross-platform abstractions.
- **Sidekick must be self-contained** — It must run without any installed .NET runtime. Its `.csproj` sets `SelfContained=true` and `PublishSingleFile=true`.
- **No NTFS permission changes** — Monitoring uses `FileSystemWatcher` and hooks, not ACL modifications on the vault.

## Git

- Branch `main` (renamed from `master` 2026-10-14). `backup` branch on origin = manual pull after successful dev (global rule) — never push it from a pass.
- Pathspec-only commits (P-42); msg caveman ultra; push to origin (GitHub `legonoroy8/TaktisLiteDLP`) only on Roy OK per push.
- Settings/persistence paths, logs locations: `docs/ARCHITECTURE.md` §Persistence.
