# PowerShell script to test Google Sheets API connection
# This will help us isolate the credential/connection issue

Write-Host "=== Google Sheets Connection Test ===" -ForegroundColor Green
Write-Host ""

# Check if service-credentials.json exists
Write-Host "1. Checking credentials file..." -ForegroundColor Yellow
if (Test-Path "service-credentials.json") {
    Write-Host "   ✅ service-credentials.json found" -ForegroundColor Green
    
    # Parse and validate credentials
    try {
        $creds = Get-Content "service-credentials.json" | ConvertFrom-Json
        Write-Host "   ✅ JSON is valid" -ForegroundColor Green
        Write-Host "   📋 Project ID: $($creds.project_id)" -ForegroundColor Cyan
        Write-Host "   📧 Client Email: $($creds.client_email)" -ForegroundColor Cyan
        
        if ($creds.type -eq "service_account") {
            Write-Host "   ✅ Service account type confirmed" -ForegroundColor Green
        } else {
            Write-Host "   ❌ Not a service account credential" -ForegroundColor Red
        }
        
        if ($creds.private_key) {
            Write-Host "   ✅ Private key present" -ForegroundColor Green
        } else {
            Write-Host "   ❌ Private key missing" -ForegroundColor Red
        }
    }
    catch {
        Write-Host "   ❌ Failed to parse JSON: $($_.Exception.Message)" -ForegroundColor Red
    }
} else {
    Write-Host "   ❌ service-credentials.json not found" -ForegroundColor Red
}

Write-Host ""
Write-Host "2. Checking environment variables..." -ForegroundColor Yellow
Write-Host "   🔧 DOTNET_ENVIRONMENT: $env:DOTNET_ENVIRONMENT" -ForegroundColor Cyan
Write-Host "   🔧 GOOGLE_APPLICATION_CREDENTIALS_JSON: $(if($env:GOOGLE_APPLICATION_CREDENTIALS_JSON) {'Set'} else {'Not Set'})" -ForegroundColor Cyan

Write-Host ""
Write-Host "3. Testing Google Sheets API access..." -ForegroundColor Yellow
Write-Host "   📊 Spreadsheet ID: 1AeDlJP71OgJg3vfXMNWuWkGFHAuvRPDncPimSkXJEw0" -ForegroundColor Cyan
Write-Host "   📋 Sheet Name: Sheet1" -ForegroundColor Cyan

# Try to test API access using curl (simple HTTP test)
$spreadsheetId = "1AeDlJP71OgJg3vfXMNWuWkGFHAuvRPDncPimSkXJEw0"
$testUrl = "https://docs.google.com/spreadsheets/d/$spreadsheetId/edit"

Write-Host ""
Write-Host "4. Testing spreadsheet accessibility..." -ForegroundColor Yellow
try {
    $response = Invoke-WebRequest -Uri $testUrl -Method Head -TimeoutSec 10
    Write-Host "   ✅ Spreadsheet is accessible via web" -ForegroundColor Green
} catch {
    Write-Host "   ❌ Spreadsheet not accessible: $($_.Exception.Message)" -ForegroundColor Red
}

Write-Host ""
Write-Host "5. Manual verification steps:" -ForegroundColor Yellow
Write-Host "   📝 Go to: https://docs.google.com/spreadsheets/d/1AeDlJP71OgJg3vfXMNWuWkGFHAuvRPDncPimSkXJEw0" -ForegroundColor Cyan
Write-Host "   📝 Click 'Share' button" -ForegroundColor Cyan
Write-Host "   📝 Add this email with Editor access: taktis-serial-validator@taktis-lite-dlp-serial-keys.iam.gserviceaccount.com" -ForegroundColor Cyan
Write-Host "   📝 Check Google Cloud Console: https://console.cloud.google.com/apis/dashboard?project=taktis-lite-dlp-serial-keys" -ForegroundColor Cyan
Write-Host "   📝 Verify 'Google Sheets API' is enabled" -ForegroundColor Cyan

Write-Host ""
Write-Host "6. Testing with curl (if available)..." -ForegroundColor Yellow

# Check if we can make a simple API call
if (Get-Command curl -ErrorAction SilentlyContinue) {
    Write-Host "   🔍 Attempting API call..." -ForegroundColor Cyan
    
    # This is a basic test - won't work without proper auth, but will show us connectivity
    $apiUrl = "https://sheets.googleapis.com/v4/spreadsheets/$spreadsheetId"
    try {
        $result = curl -s -o nul -w "%{http_code}" $apiUrl
        Write-Host "   📊 API Response Code: $result" -ForegroundColor Cyan
        if ($result -eq "401") {
            Write-Host "   ✅ API accessible (401 = authentication needed, which is expected)" -ForegroundColor Green
        } elseif ($result -eq "403") {
            Write-Host "   ⚠️  API blocked (403 = forbidden, may be API not enabled or no access)" -ForegroundColor Yellow
        } elseif ($result -eq "404") {
            Write-Host "   ❌ Spreadsheet not found (404)" -ForegroundColor Red
        } else {
            Write-Host "   ℹ️  Unexpected response: $result" -ForegroundColor Blue
        }
    } catch {
        Write-Host "   ❌ API call failed: $($_.Exception.Message)" -ForegroundColor Red
    }
} else {
    Write-Host "   ⚠️  curl not available, skipping API test" -ForegroundColor Yellow
}

Write-Host ""
Write-Host "=== Test Complete ===" -ForegroundColor Green
Write-Host "If all checks pass, the issue might be in the application code or runtime environment." -ForegroundColor Cyan