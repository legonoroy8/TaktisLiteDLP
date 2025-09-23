# PowerShell script to build and package TaktisLiteDLP releases
# Usage: .\scripts\build-release.ps1 -Version "1.0.0"

param(
    [Parameter(Mandatory=$true)]
    [string]$Version,
    
    [Parameter(Mandatory=$false)]
    [string]$Configuration = "Release",
    
    [Parameter(Mandatory=$false)]
    [string]$Runtime = "win-x64"
)

$ErrorActionPreference = "Stop"

# Script configuration
$ProjectFile = "TaktisLiteDLP.csproj"
$PublishDir = "bin\$Configuration\net6.0-windows\$Runtime\publish"
$ReleasesDir = "Releases"
$ReleaseZip = "$ReleasesDir\TaktisLiteDLP-v$Version-$Runtime.zip"

Write-Host ""
Write-Host "============================================" -ForegroundColor Green
Write-Host "  TaktisLiteDLP Release Builder" -ForegroundColor Green
Write-Host "============================================" -ForegroundColor Green
Write-Host "Version: $Version"
Write-Host "Configuration: $Configuration"
Write-Host "Runtime: $Runtime"
Write-Host ""

# Check if project file exists
if (-not (Test-Path $ProjectFile)) {
    Write-Error "Project file '$ProjectFile' not found. Please run this script from the project root directory."
    exit 1
}

# Create releases directory
if (-not (Test-Path $ReleasesDir)) {
    New-Item -ItemType Directory -Path $ReleasesDir -Force | Out-Null
    Write-Host "Created releases directory: $ReleasesDir"
}

try {
    # Step 1: Clean previous builds
    Write-Host "Cleaning previous builds..." -ForegroundColor Yellow
    if (Test-Path "bin") { Remove-Item "bin" -Recurse -Force }
    if (Test-Path "obj") { Remove-Item "obj" -Recurse -Force }
    Write-Host "[OK] Clean completed"

    # Step 2: Restore dependencies
    Write-Host "Restoring NuGet packages..." -ForegroundColor Yellow
    dotnet restore $ProjectFile
    if ($LASTEXITCODE -ne 0) { throw "NuGet restore failed" }
    Write-Host "[OK] Packages restored"

    # Step 3: Build the application
    Write-Host "Building application..." -ForegroundColor Yellow
    dotnet build $ProjectFile -c $Configuration -r $Runtime --no-restore
    if ($LASTEXITCODE -ne 0) { throw "Build failed" }
    Write-Host "[OK] Build completed"

    # Step 4: Publish self-contained single file
    Write-Host "Publishing self-contained application..." -ForegroundColor Yellow
    dotnet publish $ProjectFile -c $Configuration -r $Runtime --self-contained true -p:PublishSingleFile=true -p:PublishTrimmed=false --no-build
    if ($LASTEXITCODE -ne 0) { throw "Publish failed" }
    Write-Host "[OK] Publish completed"

    # Step 4a: Build and include StartupStub
    Write-Host "Building StartupStub..." -ForegroundColor Yellow
    $StartupStubProject = "StartupStub\TaktisLiteDLP.StartupStub.csproj"
    if (Test-Path $StartupStubProject) {
        dotnet publish $StartupStubProject -c $Configuration -r $Runtime --self-contained true --output $PublishDir --verbosity minimal
        if ($LASTEXITCODE -ne 0) { throw "StartupStub build failed" }
        Write-Host "[OK] StartupStub built and added to publish directory"
    } else {
        Write-Host "[!] Warning: StartupStub project not found at $StartupStubProject" -ForegroundColor Yellow
    }

    # Step 5: Verify published files
    $PublishedExe = "$PublishDir\TaktisLiteDLP.exe"
    if (-not (Test-Path $PublishedExe)) {
        throw "Published executable not found at: $PublishedExe"
    }
    
    $ExeSize = (Get-Item $PublishedExe).Length
    $ExeSizeMB = [math]::Round($ExeSize / 1MB, 2)
    Write-Host "[OK] Published executable: $PublishedExe ($ExeSizeMB MB)"

    # Step 6: Create release package
    Write-Host "Creating release package..." -ForegroundColor Yellow
    
    # Remove existing zip if it exists
    if (Test-Path $ReleaseZip) {
        Remove-Item $ReleaseZip -Force
    }

    # Create temporary directory for release content
    $TempReleaseDir = "$ReleasesDir\temp-$Version"
    if (Test-Path $TempReleaseDir) { Remove-Item $TempReleaseDir -Recurse -Force }
    New-Item -ItemType Directory -Path $TempReleaseDir -Force | Out-Null

    # Copy main executable
    Copy-Item $PublishedExe "$TempReleaseDir\TaktisLiteDLP.exe"
    
    # Copy StartupStub executable if it exists
    $StartupStubExe = "$PublishDir\TaktisLiteDLP.StartupStub.exe"
    if (Test-Path $StartupStubExe) {
        Copy-Item $StartupStubExe "$TempReleaseDir\TaktisLiteDLP.StartupStub.exe"
        Write-Host "  [+] Added: TaktisLiteDLP.StartupStub.exe"
    } else {
        Write-Host "  [!] Warning: StartupStub not found at $StartupStubExe" -ForegroundColor Yellow
    }
    
    # Copy additional files if they exist
    $AdditionalFiles = @(
        "README.md",
        "LICENSE",
        "CHANGELOG.md"
    )
    
    foreach ($file in $AdditionalFiles) {
        if (Test-Path $file) {
            Copy-Item $file $TempReleaseDir
            Write-Host "  [+] Added: $file"
        }
    }

    # Create release notes
    $ReleaseNotes = @"
# TaktisLiteDLP v$Version

## What's New
- Auto-update capability via GitHub Releases
- Secure credential management with DPAPI encryption
- Google Sheets serial key validation system
- Enhanced security with encrypted local storage

## Installation
1. Download and extract the ZIP file
2. Run TaktisLiteDLP.exe as Administrator
3. Follow the setup wizard
4. The package includes TaktisLiteDLP.StartupStub.exe for startup management

## System Requirements
- Windows 10 or later
- .NET 6.0 Runtime (included in self-contained build)
- Administrator privileges for DLP monitoring

## Security Notes
- All sensitive credentials are encrypted using Windows DPAPI
- Serial key validation uses secure HTTPS connections
- Auto-updates downloaded from secure GitHub Releases

Built on: $(Get-Date -Format "yyyy-MM-dd HH:mm:ss UTC")
Commit: $(try { git rev-parse --short HEAD } catch { "N/A" })
"@

    $ReleaseNotes | Out-File -FilePath "$TempReleaseDir\RELEASE_NOTES.txt" -Encoding UTF8
    Write-Host "  [+] Added: RELEASE_NOTES.txt"

    # Create ZIP package
    Compress-Archive -Path "$TempReleaseDir\*" -DestinationPath $ReleaseZip -Force
    
    # Cleanup temp directory
    Remove-Item $TempReleaseDir -Recurse -Force

    $ZipSize = (Get-Item $ReleaseZip).Length
    $ZipSizeMB = [math]::Round($ZipSize / 1MB, 2)
    Write-Host "[OK] Release package created: $ReleaseZip ($ZipSizeMB MB)"

    # Step 7: Generate checksums
    Write-Host "Generating checksums..." -ForegroundColor Yellow
    $Hash = Get-FileHash $ReleaseZip -Algorithm SHA256
    $ChecksumFile = "$ReleasesDir\TaktisLiteDLP-v$Version-checksums.txt"
    
    $ChecksumContent = @"
# TaktisLiteDLP v$Version - File Checksums
# Generated on: $(Get-Date -Format "yyyy-MM-dd HH:mm:ss UTC")

## SHA256
$(Split-Path $ReleaseZip -Leaf)  $($Hash.Hash)

## Verification
To verify the download integrity, run:
certutil -hashfile "$(Split-Path $ReleaseZip -Leaf)" SHA256

The output should match: $($Hash.Hash)
"@

    $ChecksumContent | Out-File -FilePath $ChecksumFile -Encoding UTF8
    Write-Host "[OK] Checksums saved: $ChecksumFile"

    # Step 8: Summary
    Write-Host ""
    Write-Host "Release build completed successfully!" -ForegroundColor Green
    Write-Host "===========================================" -ForegroundColor Green
    Write-Host "Version: $Version"
    Write-Host "Package: $ReleaseZip ($ZipSizeMB MB)"
    Write-Host "Checksum: $ChecksumFile"
    Write-Host ""
    Write-Host "Next Steps:" -ForegroundColor Cyan
    Write-Host "1. Test the release package locally"
    Write-Host "2. Create a GitHub release at: https://github.com/legonoroy8/TaktisLiteDLP/releases/new"
    Write-Host "3. Upload the ZIP file and checksum file"
    Write-Host "4. Use tag: v$Version"
    Write-Host "5. Copy release notes from RELEASE_NOTES.txt"

} catch {
    Write-Error "Build failed: $_"
    exit 1
}

Write-Host ""
Write-Host "Build process completed!" -ForegroundColor Green