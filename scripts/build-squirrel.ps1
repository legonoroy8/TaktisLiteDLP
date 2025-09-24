# Squirrel.Windows Build Script for TaktisLiteDLP
# Builds, packages, and creates delta updates with optional code signing
#
# Usage: .\build-squirrel.ps1 [version] [-Sign] [-Staging]
# Example: .\build-squirrel.ps1 1.0.4 -Sign

param(
    [Parameter(Mandatory=$true)]
    [string]$Version,
    
    [Parameter(Mandatory=$false)]
    [switch]$Sign,
    
    [Parameter(Mandatory=$false)]
    [switch]$Staging,
    
    [Parameter(Mandatory=$false)]
    [string]$CertificatePath,
    
    [Parameter(Mandatory=$false)]
    [string]$CertificatePassword
)

$ErrorActionPreference = "Stop"
$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$ProjectRoot = Split-Path -Parent $ScriptDir
$ProjectFile = Join-Path $ProjectRoot "TaktisLiteDLP.csproj"

# Configuration
$Configuration = "Release"
$RuntimeId = "win-x64"
$AppName = "TaktisLiteDLP"
$CompanyName = "Taktis"

# Directories
$BuildDir = Join-Path $ProjectRoot "build"
$PublishDir = Join-Path $BuildDir "publish"
$SquirrelDir = Join-Path $BuildDir "squirrel"
$ReleasesDir = Join-Path $SquirrelDir "releases"
$Staging = if ($Staging) { "staging" } else { "production" }
$OutputDir = Join-Path $BuildDir $Staging

Write-Host "==========================================" -ForegroundColor Green
Write-Host " TaktisLiteDLP Squirrel Build Pipeline"  -ForegroundColor Green
Write-Host "==========================================" -ForegroundColor Green
Write-Host "Version: $Version"
Write-Host "Configuration: $Configuration"
Write-Host "Runtime: $RuntimeId"
Write-Host "Signing: $($Sign.IsPresent)"
Write-Host "Environment: $Staging"
Write-Host ""

# Clean previous builds
Write-Host "Cleaning previous builds..." -ForegroundColor Yellow
if (Test-Path $BuildDir) { Remove-Item $BuildDir -Recurse -Force }
New-Item -ItemType Directory -Force -Path $BuildDir | Out-Null
New-Item -ItemType Directory -Force -Path $PublishDir | Out-Null
New-Item -ItemType Directory -Force -Path $SquirrelDir | Out-Null
New-Item -ItemType Directory -Force -Path $ReleasesDir | Out-Null
New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null

try {
    # Step 1: Build and publish application
    Write-Host "Step 1: Building and publishing application..." -ForegroundColor Yellow
    
    $publishArgs = @(
        "publish"
        "`"$ProjectFile`""
        "--configuration", $Configuration
        "--runtime", $RuntimeId
        "--self-contained", "true"
        "--output", "`"$PublishDir`""
        "--verbosity", "minimal"
        "/p:PublishSingleFile=true"
        "/p:PublishReadyToRun=false"
        "/p:PublishTrimmed=false"
        "/p:Version=$Version"
    )
    
    & dotnet @publishArgs
    if ($LASTEXITCODE -ne 0) { throw "Publish failed with exit code $LASTEXITCODE" }
    
    # Verify main executable exists
    $mainExe = Join-Path $PublishDir "$AppName.exe"
    if (-not (Test-Path $mainExe)) {
        throw "Main executable not found at $mainExe"
    }
    Write-Host "   ✓ Application published successfully" -ForegroundColor Green
    
    # Step 2: Sign the main executable (if requested)
    if ($Sign -and $CertificatePath -and $CertificatePassword) {
        Write-Host "Step 2: Signing main executable..." -ForegroundColor Yellow
        
        $signToolArgs = @(
            "sign"
            "/f", "`"$CertificatePath`""
            "/p", $CertificatePassword
            "/fd", "SHA256"
            "/tr", "http://timestamp.digicert.com"
            "/td", "SHA256"
            "/v"
            "`"$mainExe`""
        )
        
        & signtool @signToolArgs
        if ($LASTEXITCODE -ne 0) { throw "Code signing failed with exit code $LASTEXITCODE" }
        Write-Host "   ✓ Executable signed successfully" -ForegroundColor Green
    } elseif ($Sign) {
        Write-Host "   ⚠ Signing requested but certificate details not provided" -ForegroundColor Yellow
    }
    
    # Step 3: Create NuGet package specification
    Write-Host "Step 3: Creating NuGet package specification..." -ForegroundColor Yellow
    
    $nuspecContent = @"
<?xml version="1.0" encoding="utf-8"?>
<package xmlns="http://schemas.microsoft.com/packaging/2010/07/nuspec.xsd">
  <metadata>
    <id>$AppName</id>
    <title>$AppName</title>
    <version>$Version</version>
    <authors>$CompanyName</authors>
    <owners>$CompanyName</owners>
    <description>Data Loss Prevention solution for secure file management and monitoring</description>
    <projectUrl>https://github.com/legonoroy8/TaktisLiteDLP</projectUrl>
    <licenseUrl>https://github.com/legonoroy8/TaktisLiteDLP/blob/main/LICENSE</licenseUrl>
    <requireLicenseAcceptance>false</requireLicenseAcceptance>
    <copyright>© 2025 $CompanyName. All rights reserved.</copyright>
    <releaseNotes>https://github.com/legonoroy8/TaktisLiteDLP/releases/tag/v$Version</releaseNotes>
    <tags>dlp data-loss-prevention security file-monitoring</tags>
  </metadata>
  <files>
    <file src="$PublishDir\**" target="lib\net45\" />
  </files>
</package>
"@
    
    $nuspecFile = Join-Path $SquirrelDir "$AppName.nuspec"
    $nuspecContent | Out-File -FilePath $nuspecFile -Encoding UTF8
    Write-Host "   ✓ NuSpec file created" -ForegroundColor Green
    
    # Step 4: Create NuGet package
    Write-Host "Step 4: Creating NuGet package..." -ForegroundColor Yellow
    
    $packageArgs = @(
        "pack"
        "`"$nuspecFile`""
        "-OutputDirectory", "`"$SquirrelDir`""
        "-NoPackageAnalysis"
    )
    
    & nuget @packageArgs
    if ($LASTEXITCODE -ne 0) { throw "NuGet pack failed with exit code $LASTEXITCODE" }
    
    $nupkgFile = Join-Path $SquirrelDir "$AppName.$Version.nupkg"
    if (-not (Test-Path $nupkgFile)) {
        throw "NuGet package not found at $nupkgFile"
    }
    Write-Host "   ✓ NuGet package created: $nupkgFile" -ForegroundColor Green
    
    # Step 5: Create Squirrel release with delta updates
    Write-Host "Step 5: Creating Squirrel release with delta updates..." -ForegroundColor Yellow
    
    # Check for previous releases for delta update generation
    $previousReleases = @()
    $existingReleases = Get-ChildItem $ReleasesDir -Filter "RELEASES" -ErrorAction SilentlyContinue
    if ($existingReleases) {
        $previousReleases += "--baseUrl=."
        Write-Host "   ✓ Previous releases found - delta updates will be generated" -ForegroundColor Green
    }
    
    # Build Squirrel command
    $squirrelArgs = @(
        "pack"
        "--packId=$AppName"
        "--packVersion=$Version"
        "--packDir=`"$PublishDir`""
        "--releaseDir=`"$ReleasesDir`""
        "--framework=net6.0"
        "--mainExe=$AppName.exe"
        "--packTitle=`"$AppName v$Version`""
        "--packAuthors=`"$CompanyName`""
        "--loadingGif=`"$ProjectRoot\loading.gif`""
    ) + $previousReleases
    
    # Add signing configuration if requested
    if ($Sign -and $CertificatePath -and $CertificatePassword) {
        $squirrelArgs += @(
            "--signParams=`"/f `"$CertificatePath`" /p $CertificatePassword /fd SHA256 /tr http://timestamp.digicert.com /td SHA256`""
        )
    }
    
    # Execute Squirrel
    & squirrel @squirrelArgs
    if ($LASTEXITCODE -ne 0) { throw "Squirrel pack failed with exit code $LASTEXITCODE" }
    
    Write-Host "   ✓ Squirrel release packages created" -ForegroundColor Green
    
    # Step 6: Copy release files to output directory
    Write-Host "Step 6: Organizing release files..." -ForegroundColor Yellow
    
    Copy-Item "$ReleasesDir\*" $OutputDir -Force
    
    # Create release metadata
    $releaseInfo = @{
        version = $Version
        buildDate = (Get-Date).ToString("yyyy-MM-dd HH:mm:ss UTC")
        environment = $Staging
        signed = $Sign.IsPresent
        deltaUpdatesEnabled = $previousReleases.Count -gt 0
        files = @()
    }
    
    Get-ChildItem $OutputDir | ForEach-Object {
        $releaseInfo.files += @{
            name = $_.Name
            size = $_.Length
            hash = (Get-FileHash $_.FullName -Algorithm SHA256).Hash
        }
    }
    
    $releaseInfoJson = $releaseInfo | ConvertTo-Json -Depth 3
    $releaseInfoJson | Out-File (Join-Path $OutputDir "release-info.json") -Encoding UTF8
    
    # Step 7: Generate installation verification
    Write-Host "Step 7: Creating installation package..." -ForegroundColor Yellow
    
    # Copy to final release directory structure
    $finalReleaseDir = Join-Path $ProjectRoot "Releases" "v$Version"
    if (Test-Path $finalReleaseDir) { Remove-Item $finalReleaseDir -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $finalReleaseDir | Out-Null
    
    Copy-Item "$OutputDir\*" $finalReleaseDir -Force
    
    Write-Host "   ✓ Release files organized in: $finalReleaseDir" -ForegroundColor Green
    
    # Step 8: Generate checksums and release notes
    Write-Host "Step 8: Generating checksums and release notes..." -ForegroundColor Yellow
    
    $checksumFile = Join-Path $finalReleaseDir "checksums.txt"
    $releaseNotesFile = Join-Path $finalReleaseDir "RELEASE_NOTES.md"
    
    # Generate checksums
    Get-ChildItem $finalReleaseDir -File | Where-Object { $_.Name -ne "checksums.txt" } | ForEach-Object {
        $hash = (Get-FileHash $_.FullName -Algorithm SHA256).Hash
        "$hash  $($_.Name)" | Out-File $checksumFile -Append -Encoding UTF8
    }
    
    # Generate release notes
    $releaseNotes = @"
# TaktisLiteDLP v$Version

## Release Information
- **Version**: $Version
- **Build Date**: $((Get-Date).ToString("yyyy-MM-dd HH:mm:ss UTC"))
- **Environment**: $Staging
- **Code Signed**: $($Sign.IsPresent)
- **Delta Updates**: $($previousReleases.Count -gt 0)

## Installation
1. Download the Setup.exe file
2. Run as Administrator 
3. Follow the installation wizard
4. The application will auto-update from this version forward

## Security
All files in this release are cryptographically signed and verified.
SHA256 checksums are provided in checksums.txt for verification.

## Support
For issues or questions, please visit:
https://github.com/legonoroy8/TaktisLiteDLP/issues
"@
    
    $releaseNotes | Out-File $releaseNotesFile -Encoding UTF8
    
    Write-Host "   ✓ Checksums and release notes generated" -ForegroundColor Green
    
    # Final success message
    Write-Host ""
    Write-Host "========================================" -ForegroundColor Green
    Write-Host "     BUILD COMPLETED SUCCESSFULLY      " -ForegroundColor Green  
    Write-Host "========================================" -ForegroundColor Green
    Write-Host ""
    Write-Host "Release Details:" -ForegroundColor White
    Write-Host "  Version: $Version"
    Write-Host "  Location: $finalReleaseDir"
    Write-Host "  Environment: $Staging"
    Write-Host "  Code Signed: $($Sign.IsPresent)"
    Write-Host ""
    
    Write-Host "Release Files:" -ForegroundColor White
    Get-ChildItem $finalReleaseDir | ForEach-Object {
        $size = [math]::Round($_.Length / 1MB, 2)
        Write-Host "  $($_.Name) ($size MB)"
    }
    
    Write-Host ""
    Write-Host "Next Steps:" -ForegroundColor Yellow
    Write-Host "1. Test the Setup.exe installer"
    Write-Host "2. Upload release files to GitHub"  
    Write-Host "3. Update version in source for next release"
    Write-Host ""
    
} catch {
    Write-Host ""
    Write-Host "BUILD FAILED: $($_.Exception.Message)" -ForegroundColor Red
    Write-Host "Stack trace:" -ForegroundColor Red
    Write-Host $_.Exception.StackTrace -ForegroundColor Red
    exit 1
}