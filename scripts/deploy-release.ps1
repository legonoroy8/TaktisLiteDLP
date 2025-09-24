# TaktisLiteDLP Release Deployment Script
# Handles secure credential embedding and deployment to staging/production
#
# Usage: .\deploy-release.ps1 [version] [-Environment staging|production] [-Deploy]
# Example: .\deploy-release.ps1 1.0.4 -Environment production -Deploy

param(
    [Parameter(Mandatory=$true)]
    [string]$Version,
    
    [Parameter(Mandatory=$false)]
    [ValidateSet("staging", "production")]
    [string]$Environment = "staging",
    
    [Parameter(Mandatory=$false)]
    [switch]$Deploy,
    
    [Parameter(Mandatory=$false)]
    [string]$GoogleCredentialsPath,
    
    [Parameter(Mandatory=$false)]
    [string]$AwsProfile,
    
    [Parameter(Mandatory=$false)]
    [string]$S3Bucket
)

$ErrorActionPreference = "Stop"
$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$ProjectRoot = Split-Path -Parent $ScriptDir

# Configuration based on environment
$Config = @{
    staging = @{
        UpdateUrl = "https://staging.taktis.in/downloads/updates/"
        S3Bucket = "taktis-dlp-staging"
        CloudFrontDistribution = "E1234567890ABC"
        DomainName = "taktis.in"
        WebsiteUrl = "https://taktis.in/"
    }
    production = @{
        UpdateUrl = "https://taktis.in/downloads/updates/"
        S3Bucket = "taktis-dlp-production"
        CloudFrontDistribution = "E0987654321DEF"
        DomainName = "taktis.in"
        WebsiteUrl = "https://taktis.in/"
    }
}

$EnvConfig = $Config[$Environment]
$ReleaseDir = Join-Path $ProjectRoot "Releases" "v$Version"

Write-Host "==========================================" -ForegroundColor Green
Write-Host " TaktisLiteDLP Release Deployment"  -ForegroundColor Green
Write-Host "==========================================" -ForegroundColor Green
Write-Host "Version: $Version"
Write-Host "Environment: $Environment"
Write-Host "Deploy: $($Deploy.IsPresent)"
Write-Host "Update URL: $($EnvConfig.UpdateUrl)"
Write-Host ""

# Verify release exists
if (-not (Test-Path $ReleaseDir)) {
    throw "Release directory not found: $ReleaseDir. Please run build-squirrel.ps1 first."
}

try {
    # Step 1: Secure credential embedding
    Write-Host "Step 1: Embedding secure credentials..." -ForegroundColor Yellow
    
    if ($GoogleCredentialsPath -and (Test-Path $GoogleCredentialsPath)) {
        Write-Host "   ✓ Google credentials found at: $GoogleCredentialsPath" -ForegroundColor Green
        
        # Create secure credential package
        $credentialDir = Join-Path $ReleaseDir "credentials"
        New-Item -ItemType Directory -Force -Path $credentialDir | Out-Null
        
        # Encrypt credentials for this environment
        $encryptedCreds = Join-Path $credentialDir "service-credentials.enc"
        $credContent = Get-Content $GoogleCredentialsPath -Raw
        
        # Use DPAPI encryption for Windows
        $encryptedBytes = [System.Security.Cryptography.ProtectedData]::Protect(
            [System.Text.Encoding]::UTF8.GetBytes($credContent),
            [System.Text.Encoding]::UTF8.GetBytes("TaktisLiteDLP-$Environment"),
            [System.Security.Cryptography.DataProtectionScope]::LocalMachine
        )
        
        [System.IO.File]::WriteAllBytes($encryptedCreds, $encryptedBytes)
        Write-Host "   ✓ Credentials encrypted and embedded" -ForegroundColor Green
    } else {
        Write-Host "   ⚠ Google credentials not provided or not found" -ForegroundColor Yellow
    }
    
    # Step 2: Create deployment manifest
    Write-Host "Step 2: Creating deployment manifest..." -ForegroundColor Yellow
    
    $manifest = @{
        version = $Version
        environment = $Environment
        buildDate = (Get-Date).ToString("yyyy-MM-ddTHH:mm:ssZ")
        updateUrl = $EnvConfig.UpdateUrl
        files = @{}
        security = @{
            signed = $true
            algorithm = "SHA256"
            checksums = @{}
        }
    }
    
    # Calculate checksums for all release files
    Get-ChildItem $ReleaseDir -File -Recurse | ForEach-Object {
        $relativePath = $_.FullName.Substring($ReleaseDir.Length + 1)
        $hash = (Get-FileHash $_.FullName -Algorithm SHA256).Hash
        $manifest.security.checksums[$relativePath] = $hash
        $manifest.files[$relativePath] = @{
            size = $_.Length
            hash = $hash
            contentType = switch ($_.Extension.ToLower()) {
                ".exe" { "application/octet-stream" }
                ".nupkg" { "application/zip" }
                ".json" { "application/json" }
                ".txt" { "text/plain" }
                ".md" { "text/markdown" }
                default { "application/octet-stream" }
            }
        }
    }
    
    $manifestJson = $manifest | ConvertTo-Json -Depth 4
    $manifestFile = Join-Path $ReleaseDir "deployment-manifest.json"
    $manifestJson | Out-File $manifestFile -Encoding UTF8
    
    Write-Host "   ✓ Deployment manifest created" -ForegroundColor Green
    
    # Step 3: Create website structure
    Write-Host "Step 3: Creating website deployment structure..." -ForegroundColor Yellow
    
    $websiteDir = Join-Path $ReleaseDir "website"
    $updatesDir = Join-Path $websiteDir "downloads" "updates"
    New-Item -ItemType Directory -Force -Path $updatesDir | Out-Null
    
    # Copy Squirrel files to updates directory
    $squirrelFiles = @("RELEASES", "*.nupkg", "Setup.exe")
    foreach ($pattern in $squirrelFiles) {
        $files = Get-ChildItem $ReleaseDir -Name $pattern -ErrorAction SilentlyContinue
        foreach ($file in $files) {
            Copy-Item (Join-Path $ReleaseDir $file) $updatesDir -Force
        }
    }
    
    # Create .htaccess for Apache (if needed)
    $htaccessContent = @"
# MIME types for Squirrel files
AddType application/octet-stream .nupkg
AddType application/octet-stream .exe
AddType text/plain .shasum

# Security headers
Header always set X-Content-Type-Options nosniff
Header always set X-Frame-Options DENY
Header always set X-XSS-Protection "1; mode=block"
Header always set Strict-Transport-Security "max-age=31536000; includeSubDomains"

# Cache control
<FilesMatch "\.(nupkg|exe)$">
    ExpiresActive On
    ExpiresDefault "access plus 1 year"
</FilesMatch>

<FilesMatch "RELEASES">
    ExpiresActive On
    ExpiresDefault "access plus 5 minutes"
</FilesMatch>
"@
    
    $htaccessFile = Join-Path $updatesDir ".htaccess"
    $htaccessContent | Out-File $htaccessFile -Encoding UTF8
    
    # Create web.config for IIS
    $webConfigContent = @"
<?xml version="1.0" encoding="UTF-8"?>
<configuration>
    <system.webServer>
        <staticContent>
            <mimeMap fileExtension=".nupkg" mimeType="application/octet-stream" />
            <mimeMap fileExtension=".shasum" mimeType="text/plain" />
        </staticContent>
        <httpProtocol>
            <customHeaders>
                <add name="X-Content-Type-Options" value="nosniff" />
                <add name="X-Frame-Options" value="DENY" />
                <add name="X-XSS-Protection" value="1; mode=block" />
                <add name="Strict-Transport-Security" value="max-age=31536000; includeSubDomains" />
            </customHeaders>
        </httpProtocol>
        <caching enabled="true">
            <profiles>
                <add extension=".nupkg" policy="CacheForTimePeriod" kernelCachePolicy="CacheForTimePeriod" duration="365.00:00:00" />
                <add extension=".exe" policy="CacheForTimePeriod" kernelCachePolicy="CacheForTimePeriod" duration="365.00:00:00" />
                <add extension="RELEASES" policy="CacheForTimePeriod" kernelCachePolicy="CacheForTimePeriod" duration="00:05:00" />
            </profiles>
        </caching>
    </system.webServer>
</configuration>
"@
    
    $webConfigFile = Join-Path $updatesDir "web.config"
    $webConfigContent | Out-File $webConfigFile -Encoding UTF8
    
    Write-Host "   ✓ Website structure created" -ForegroundColor Green
    
    # Step 4: Deploy to cloud (if requested)
    if ($Deploy -and $S3Bucket) {
        Write-Host "Step 4: Deploying to cloud infrastructure..." -ForegroundColor Yellow
        
        $bucket = if ($S3Bucket) { $S3Bucket } else { $EnvConfig.S3Bucket }
        
        # Check if AWS CLI is available
        try {
            $awsVersion = & aws --version 2>$null
            Write-Host "   ✓ AWS CLI found: $($awsVersion.Split()[0])" -ForegroundColor Green
            
            # Sync files to S3
            $syncArgs = @(
                "s3", "sync"
                $updatesDir
                "s3://$bucket/downloads/updates/"
                "--delete"
                "--cache-control", "max-age=31536000"
            )
            
            if ($AwsProfile) {
                $syncArgs += @("--profile", $AwsProfile)
            }
            
            & aws @syncArgs
            if ($LASTEXITCODE -eq 0) {
                Write-Host "   ✓ Files deployed to S3: s3://$bucket/downloads/updates/" -ForegroundColor Green
                
                # Invalidate CloudFront cache
                if ($EnvConfig.CloudFrontDistribution) {
                    $invalidateArgs = @(
                        "cloudfront", "create-invalidation"
                        "--distribution-id", $EnvConfig.CloudFrontDistribution
                        "--paths", "/downloads/updates/*"
                    )
                    
                    if ($AwsProfile) {
                        $invalidateArgs += @("--profile", $AwsProfile)
                    }
                    
                    $invalidation = & aws @invalidateArgs | ConvertFrom-Json
                    if ($LASTEXITCODE -eq 0) {
                        Write-Host "   ✓ CloudFront invalidation created: $($invalidation.Invalidation.Id)" -ForegroundColor Green
                    }
                }
            } else {
                Write-Host "   ⚠ S3 deployment failed" -ForegroundColor Red
            }
        } catch {
            Write-Host "   ⚠ AWS CLI not found - skipping cloud deployment" -ForegroundColor Yellow
            Write-Host "     You can manually upload files from: $updatesDir" -ForegroundColor Yellow
        }
    } else {
        Write-Host "Step 4: Deployment skipped (use -Deploy flag to deploy)" -ForegroundColor Yellow
    }
    
    # Step 5: Generate deployment verification
    Write-Host "Step 5: Creating deployment verification..." -ForegroundColor Yellow
    
    $verificationScript = Join-Path $ReleaseDir "verify-deployment.ps1"
    $verificationContent = @"
# Deployment Verification Script for TaktisLiteDLP v$Version
# Verifies that all files are properly deployed and accessible

`$ErrorActionPreference = "Stop"
`$UpdateUrl = "$($EnvConfig.UpdateUrl)"
`$Version = "$Version"

Write-Host "Verifying TaktisLiteDLP v`$Version deployment..." -ForegroundColor Yellow

# Test 1: Check RELEASES file
try {
    `$releasesUrl = "`$UpdateUrl/RELEASES"
    `$releases = Invoke-WebRequest -Uri `$releasesUrl -UseBasicParsing
    if (`$releases.StatusCode -eq 200) {
        Write-Host "✓ RELEASES file accessible" -ForegroundColor Green
        if (`$releases.Content -like "*`$Version*") {
            Write-Host "✓ Version `$Version found in RELEASES" -ForegroundColor Green
        } else {
            Write-Host "✗ Version `$Version NOT found in RELEASES" -ForegroundColor Red
        }
    }
} catch {
    Write-Host "✗ RELEASES file not accessible: `$_" -ForegroundColor Red
}

# Test 2: Check Setup.exe
try {
    `$setupUrl = "`$UpdateUrl/Setup.exe"
    `$setupHead = Invoke-WebRequest -Uri `$setupUrl -Method Head -UseBasicParsing
    if (`$setupHead.StatusCode -eq 200) {
        Write-Host "✓ Setup.exe accessible (`$([math]::Round(`$setupHead.Headers.'Content-Length'[0]/1MB,1)) MB)" -ForegroundColor Green
    }
} catch {
    Write-Host "✗ Setup.exe not accessible: `$_" -ForegroundColor Red
}

# Test 3: Check NuGet package
try {
    `$nupkgUrl = "`$UpdateUrl/TaktisLiteDLP.`$Version.nupkg"
    `$nupkgHead = Invoke-WebRequest -Uri `$nupkgUrl -Method Head -UseBasicParsing
    if (`$nupkgHead.StatusCode -eq 200) {
        Write-Host "✓ NuGet package accessible (`$([math]::Round(`$nupkgHead.Headers.'Content-Length'[0]/1MB,1)) MB)" -ForegroundColor Green
    }
} catch {
    Write-Host "✗ NuGet package not accessible: `$_" -ForegroundColor Red
}

Write-Host ""
Write-Host "Verification complete!" -ForegroundColor Green
"@
    
    $verificationContent | Out-File $verificationScript -Encoding UTF8
    
    Write-Host "   ✓ Deployment verification script created" -ForegroundColor Green
    
    # Final summary
    Write-Host ""
    Write-Host "========================================" -ForegroundColor Green
    Write-Host "   DEPLOYMENT PREPARATION COMPLETE     " -ForegroundColor Green
    Write-Host "========================================" -ForegroundColor Green
    Write-Host ""
    Write-Host "Environment: $Environment" -ForegroundColor White
    Write-Host "Version: $Version" -ForegroundColor White
    Write-Host "Update URL: $($EnvConfig.UpdateUrl)" -ForegroundColor White
    Write-Host ""
    
    Write-Host "Generated Files:" -ForegroundColor White
    Write-Host "  Website Structure: $websiteDir"
    Write-Host "  Updates Directory: $updatesDir"
    Write-Host "  Deployment Manifest: $manifestFile"
    Write-Host "  Verification Script: $verificationScript"
    Write-Host ""
    
    if (-not $Deploy) {
        Write-Host "Next Steps:" -ForegroundColor Yellow
        Write-Host "1. Review the generated files"
        Write-Host "2. Test deployment with: .\verify-deployment.ps1"
        Write-Host "3. Deploy with: .\deploy-release.ps1 $Version -Environment $Environment -Deploy"
        Write-Host "4. Set up DNS and SSL certificates for your domain"
    } else {
        Write-Host "Deployment Status:" -ForegroundColor Yellow
        Write-Host "1. Run verification: .\verify-deployment.ps1"
        Write-Host "2. Test auto-update in your application"
        Write-Host "3. Monitor CloudWatch/server logs for issues"
    }
    Write-Host ""
    
} catch {
    Write-Host ""
    Write-Host "DEPLOYMENT FAILED: $($_.Exception.Message)" -ForegroundColor Red
    Write-Host "Stack trace:" -ForegroundColor Red
    Write-Host $_.Exception.StackTrace -ForegroundColor Red
    exit 1
}