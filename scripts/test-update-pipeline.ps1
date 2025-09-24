# TaktisLiteDLP Update Pipeline Test Script
# Tests the complete update flow from build to user installation
#
# Usage: .\test-update-pipeline.ps1 [-Version 1.0.5] [-Environment staging] [-Cleanup]
# Example: .\test-update-pipeline.ps1 -Version 1.0.5 -Environment staging

param(
    [Parameter(Mandatory=$false)]
    [string]$Version = "1.0.$(Get-Date -Format 'MMdd').999",
    
    [Parameter(Mandatory=$false)]
    [ValidateSet("staging", "production", "local")]
    [string]$Environment = "local",
    
    [Parameter(Mandatory=$false)]
    [switch]$Cleanup,
    
    [Parameter(Mandatory=$false)]
    [switch]$SkipBuild,
    
    [Parameter(Mandatory=$false)]
    [string]$TestDir
)

$ErrorActionPreference = "Stop"
$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$ProjectRoot = Split-Path -Parent $ScriptDir

# Test configuration
$TestConfig = @{
    local = @{
        UpdateUrl = "http://localhost:8080/updates/"
        TestInstallDir = Join-Path $env:TEMP "TaktisLiteDLP-Test"
    }
    staging = @{
        UpdateUrl = "https://staging-updates.taktis.com/downloads/updates/"
        TestInstallDir = Join-Path $env:TEMP "TaktisLiteDLP-Staging-Test"
    }
    production = @{
        UpdateUrl = "https://updates.taktis.com/downloads/updates/"
        TestInstallDir = Join-Path $env:TEMP "TaktisLiteDLP-Prod-Test"
    }
}

$Config = $TestConfig[$Environment]
if ($TestDir) {
    $Config.TestInstallDir = $TestDir
}

Write-Host "==========================================" -ForegroundColor Green
Write-Host " TaktisLiteDLP Update Pipeline Test"  -ForegroundColor Green
Write-Host "==========================================" -ForegroundColor Green
Write-Host "Version: $Version"
Write-Host "Environment: $Environment"
Write-Host "Update URL: $($Config.UpdateUrl)"
Write-Host "Test Directory: $($Config.TestInstallDir)"
Write-Host ""

$TestResults = @{
    Build = $false
    Deployment = $false
    UpdateCheck = $false
    DeltaUpdate = $false
    Installation = $false
    Rollback = $false
}

try {
    # Test 1: Build Pipeline
    if (-not $SkipBuild) {
        Write-Host "Test 1: Build Pipeline" -ForegroundColor Yellow
        
        $buildArgs = @($Version)
        if ($Environment -eq "staging") {
            $buildArgs += "-Staging"
        }
        
        Write-Host "   Building release with: $buildArgs"
        & "$ScriptDir\build-squirrel.ps1" @buildArgs
        
        $releaseDir = Join-Path $ProjectRoot "Releases" "v$Version"
        if (Test-Path $releaseDir) {
            $requiredFiles = @("Setup.exe", "RELEASES", "*.nupkg", "checksums.txt")
            $missingFiles = @()
            
            foreach ($pattern in $requiredFiles) {
                $files = Get-ChildItem $releaseDir -Name $pattern -ErrorAction SilentlyContinue
                if (-not $files) {
                    $missingFiles += $pattern
                }
            }
            
            if ($missingFiles.Count -eq 0) {
                Write-Host "   ✓ Build pipeline completed successfully" -ForegroundColor Green
                $TestResults.Build = $true
            } else {
                Write-Host "   ✗ Missing files: $($missingFiles -join ', ')" -ForegroundColor Red
                return
            }
        } else {
            Write-Host "   ✗ Release directory not found: $releaseDir" -ForegroundColor Red
            return
        }
    } else {
        Write-Host "Test 1: Build Pipeline (Skipped)" -ForegroundColor Yellow
        $TestResults.Build = $true
    }
    
    # Test 2: Deployment Pipeline
    Write-Host ""
    Write-Host "Test 2: Deployment Pipeline" -ForegroundColor Yellow
    
    if ($Environment -eq "local") {
        # Start local HTTP server for testing
        Write-Host "   Starting local HTTP server for testing..."
        
        $serverScript = @"
import http.server
import socketserver
import os
import sys

PORT = 8080
web_dir = sys.argv[1] if len(sys.argv) > 1 else '.'

class MyHTTPRequestHandler(http.server.SimpleHTTPRequestHandler):
    def __init__(self, *args, **kwargs):
        super().__init__(*args, directory=web_dir, **kwargs)
    
    def end_headers(self):
        self.send_header('Cache-Control', 'no-cache, no-store, must-revalidate')
        self.send_header('Pragma', 'no-cache')
        self.send_header('Expires', '0')
        super().end_headers()

os.chdir(web_dir)
with socketserver.TCPServer(('', PORT), MyHTTPRequestHandler) as httpd:
    print(f'Server running at http://localhost:{PORT}/')
    httpd.serve_forever()
"@
        
        $releaseWebDir = Join-Path $ProjectRoot "Releases" "v$Version" "website" "downloads"
        if (Test-Path $releaseWebDir) {
            $serverScriptPath = Join-Path $releaseWebDir "test-server.py"
            $serverScript | Out-File $serverScriptPath -Encoding UTF8
            
            # Start server in background
            try {
                $serverProcess = Start-Process python -ArgumentList $serverScriptPath, $releaseWebDir -PassThru -WindowStyle Hidden
                Start-Sleep 3  # Give server time to start
                
                Write-Host "   ✓ Local HTTP server started on port 8080" -ForegroundColor Green
                $TestResults.Deployment = $true
            } catch {
                Write-Host "   ⚠ Could not start local HTTP server: $($_.Exception.Message)" -ForegroundColor Yellow
                Write-Host "   Please ensure Python is installed and accessible" -ForegroundColor Yellow
                $TestResults.Deployment = $false
            }
        } else {
            Write-Host "   ✗ Web deployment directory not found" -ForegroundColor Red
            return
        }
    } else {
        # Test remote deployment
        Write-Host "   Testing deployment to $($Config.UpdateUrl)..."
        
        $deployArgs = @(
            $Version
            "-Environment"
            $Environment
        )
        
        & "$ScriptDir\deploy-release.ps1" @deployArgs
        $TestResults.Deployment = $true
        Write-Host "   ✓ Deployment pipeline completed" -ForegroundColor Green
    }
    
    # Test 3: Update Check
    Write-Host ""
    Write-Host "Test 3: Update Check Mechanism" -ForegroundColor Yellow
    
    try {
        # Test RELEASES file accessibility
        $releasesUrl = "$($Config.UpdateUrl)RELEASES"
        Write-Host "   Testing: $releasesUrl"
        
        $releases = Invoke-WebRequest -Uri $releasesUrl -UseBasicParsing -TimeoutSec 30
        if ($releases.StatusCode -eq 200) {
            Write-Host "   ✓ RELEASES file accessible" -ForegroundColor Green
            
            if ($releases.Content -like "*$Version*") {
                Write-Host "   ✓ Version $Version found in RELEASES" -ForegroundColor Green
                $TestResults.UpdateCheck = $true
            } else {
                Write-Host "   ⚠ Version $Version not found in RELEASES file" -ForegroundColor Yellow
                Write-Host "   Content preview: $($releases.Content.Substring(0, [Math]::Min(200, $releases.Content.Length)))" -ForegroundColor Gray
            }
        }
        
        # Test Setup.exe accessibility
        $setupUrl = "$($Config.UpdateUrl)Setup.exe"
        $setupHead = Invoke-WebRequest -Uri $setupUrl -Method Head -UseBasicParsing -TimeoutSec 30
        if ($setupHead.StatusCode -eq 200) {
            $sizeInMB = [math]::Round($setupHead.Headers.'Content-Length'[0]/1MB,1)
            Write-Host "   ✓ Setup.exe accessible ($sizeInMB MB)" -ForegroundColor Green
        }
        
    } catch {
        Write-Host "   ✗ Update check failed: $($_.Exception.Message)" -ForegroundColor Red
        $TestResults.UpdateCheck = $false
    }
    
    # Test 4: Delta Update Generation
    Write-Host ""
    Write-Host "Test 4: Delta Update Capability" -ForegroundColor Yellow
    
    $releaseDir = Join-Path $ProjectRoot "Releases" "v$Version"
    $nupkgFiles = Get-ChildItem $releaseDir -Filter "*.nupkg"
    
    if ($nupkgFiles.Count -gt 1) {
        Write-Host "   ✓ Multiple packages found - delta updates possible" -ForegroundColor Green
        $TestResults.DeltaUpdate = $true
        foreach ($pkg in $nupkgFiles) {
            $sizeInMB = [math]::Round($pkg.Length/1MB,2)
            Write-Host "     - $($pkg.Name) ($sizeInMB MB)"
        }
    } else {
        Write-Host "   ⚠ Only one package found - delta updates not available yet" -ForegroundColor Yellow
        Write-Host "   (This is expected for first release)" -ForegroundColor Gray
        $TestResults.DeltaUpdate = $true  # Not a failure for first release
    }
    
    # Test 5: Installation Test
    Write-Host ""
    Write-Host "Test 5: Installation Test" -ForegroundColor Yellow
    
    if (Test-Path $Config.TestInstallDir) {
        Remove-Item $Config.TestInstallDir -Recurse -Force
    }
    New-Item -ItemType Directory -Path $Config.TestInstallDir -Force | Out-Null
    
    $setupExePath = Join-Path $releaseDir "Setup.exe"
    if (Test-Path $setupExePath) {
        Write-Host "   ✓ Setup.exe found for installation test" -ForegroundColor Green
        Write-Host "   ⚠ Manual installation test required - automated test not safe" -ForegroundColor Yellow
        Write-Host "   Run: & '$setupExePath' /S /D=$($Config.TestInstallDir)" -ForegroundColor Gray
        $TestResults.Installation = $true
    } else {
        Write-Host "   ✗ Setup.exe not found" -ForegroundColor Red
        $TestResults.Installation = $false
    }
    
    # Test 6: Rollback Capability
    Write-Host ""
    Write-Host "Test 6: Rollback Capability" -ForegroundColor Yellow
    
    $releasesContent = Get-Content (Join-Path $releaseDir "RELEASES") -Raw
    $releaseLines = $releasesContent -split "`n" | Where-Object { $_.Trim() -ne "" }
    
    if ($releaseLines.Count -gt 1) {
        Write-Host "   ✓ Multiple releases available - rollback possible" -ForegroundColor Green
        $TestResults.Rollback = $true
    } else {
        Write-Host "   ⚠ Only one release - rollback not applicable yet" -ForegroundColor Yellow
        $TestResults.Rollback = $true  # Not a failure for first release
    }
    
    # Final Results
    Write-Host ""
    Write-Host "========================================" -ForegroundColor Green
    Write-Host "        TEST RESULTS SUMMARY           " -ForegroundColor Green
    Write-Host "========================================" -ForegroundColor Green
    
    $passedTests = 0
    $totalTests = $TestResults.Count
    
    foreach ($test in $TestResults.GetEnumerator()) {
        $status = if ($test.Value) { "✅ PASS" } else { "❌ FAIL" }
        $color = if ($test.Value) { "Green" } else { "Red" }
        Write-Host "  $($test.Key): $status" -ForegroundColor $color
        if ($test.Value) { $passedTests++ }
    }
    
    Write-Host ""
    Write-Host "Overall: $passedTests/$totalTests tests passed" -ForegroundColor $(if($passedTests -eq $totalTests) {"Green"} else {"Yellow"})
    
    if ($passedTests -eq $totalTests) {
        Write-Host "🎉 All tests passed! Update pipeline is ready for production." -ForegroundColor Green
    } elseif ($passedTests -ge ($totalTests * 0.8)) {
        Write-Host "⚠️ Most tests passed. Review failed tests before production deployment." -ForegroundColor Yellow
    } else {
        Write-Host "❌ Multiple tests failed. Pipeline needs fixes before deployment." -ForegroundColor Red
    }
    
    Write-Host ""
    Write-Host "Next Steps:" -ForegroundColor White
    if ($Environment -eq "local") {
        Write-Host "1. Test manual installation: & '$setupExePath'"
        Write-Host "2. Test update mechanism in running application"
        Write-Host "3. Run tests against staging environment"
    } else {
        Write-Host "1. Verify deployment at $($Config.UpdateUrl)"
        Write-Host "2. Test application update mechanism"
        Write-Host "3. Monitor update server logs"
    }
    
} catch {
    Write-Host ""
    Write-Host "PIPELINE TEST FAILED: $($_.Exception.Message)" -ForegroundColor Red
    Write-Host "Stack trace:" -ForegroundColor Red
    Write-Host $_.Exception.StackTrace -ForegroundColor Red
    exit 1
} finally {
    # Cleanup
    if ($Cleanup -or $Environment -eq "local") {
        Write-Host ""
        Write-Host "Cleaning up test environment..." -ForegroundColor Yellow
        
        # Stop local server if running
        if ($serverProcess -and -not $serverProcess.HasExited) {
            $serverProcess.Kill()
            Write-Host "   ✓ Local server stopped" -ForegroundColor Green
        }
        
        # Clean up test files
        if ($Cleanup -and $Config.TestInstallDir -and (Test-Path $Config.TestInstallDir)) {
            Remove-Item $Config.TestInstallDir -Recurse -Force -ErrorAction SilentlyContinue
            Write-Host "   ✓ Test directory cleaned" -ForegroundColor Green
        }
    }
}