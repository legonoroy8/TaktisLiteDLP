# Restore BTUSB Registry to 0
# This script checks for the three registry keys used by BluetoothAndUSBRegistryManager
# and sets their Deny_Write/DisableFsquirt values to 0 if they exist
# Auto-elevates to Administrator privileges if needed

# Check if running as administrator
$isAdmin = ([Security.Principal.WindowsPrincipal] [Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole] "Administrator")

if (-not $isAdmin) {
    Write-Host "Administrator privileges required. Attempting to restart as Administrator..." -ForegroundColor Yellow
    
    try {
        # Get the script path
        $scriptPath = $MyInvocation.MyCommand.Path
        
        # Restart the script with elevated privileges
        Start-Process PowerShell -ArgumentList "-ExecutionPolicy Bypass -File `"$scriptPath`"" -Verb RunAs -Wait
        
        # Exit the current non-elevated session
        exit 0
    }
    catch {
        Write-Host "ERROR: Failed to elevate privileges: $($_.Exception.Message)" -ForegroundColor Red
        Write-Host "Please right-click on PowerShell and select 'Run as Administrator', then run this script again." -ForegroundColor Yellow
        Read-Host "Press Enter to exit"
        exit 1
    }
}

Write-Host "Restore BTUSB Registry to 0 - Running with Administrator privileges" -ForegroundColor Green

# Define the three registry targets from BluetoothAndUSBRegistryManager.cs
$targets = @(
    @{ 
        Path = 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\RemovableStorageDevices\{53f5630d-b6bf-11d0-94f2-00a0c91efb8b}'
        Name = 'Deny_Write'
        Description = 'Removable Disks Write Access'
    },
    @{ 
        Path = 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\RemovableStorageDevices\{6AC27878-A6FA-4155-BA85-F98F491D4F33}'
        Name = 'Deny_Write'
        Description = 'WPD Devices Write Access'
    },
    @{ 
        Path = 'HKLM:\SYSTEM\CurrentControlSet\Services\BthPort\Parameters'
        Name = 'DisableFsquirt'
        Description = 'Bluetooth File Transfer'
    }
)

Write-Host ""
Write-Host "Checking and updating registry values..." -ForegroundColor Cyan

$updatedCount = 0
$errorCount = 0

foreach ($target in $targets) {
    Write-Host "`nProcessing: $($target.Description)" -ForegroundColor White
    Write-Host "  Registry Path: $($target.Path)" -ForegroundColor Gray
    Write-Host "  Value Name: $($target.Name)" -ForegroundColor Gray
    
    try {
        # Check if registry key exists
        if (Test-Path -Path $target.Path) {
            Write-Host "  ✓ Registry key exists" -ForegroundColor Green
            
            # Try to get the current value
            $property = Get-ItemProperty -Path $target.Path -Name $target.Name -ErrorAction SilentlyContinue
            
            if ($property) {
                $currentValue = $property.($target.Name)
                Write-Host "  Current value: $currentValue" -ForegroundColor Gray
                
                if ($currentValue -ne 0) {
                    # Set value to 0
                    Set-ItemProperty -Path $target.Path -Name $target.Name -Value 0 -Type DWord
                    Write-Host "  ✓ Successfully updated from $currentValue to 0" -ForegroundColor Green
                    $updatedCount++
                } else {
                    Write-Host "  - Already set to 0 (no change needed)" -ForegroundColor Cyan
                }
            } else {
                Write-Host "  - Registry value '$($target.Name)' not found (no action needed)" -ForegroundColor Yellow
            }
        } else {
            Write-Host "  - Registry key not found (no action needed)" -ForegroundColor Yellow
        }
    }
    catch {
        Write-Host "  ✗ Error: $($_.Exception.Message)" -ForegroundColor Red
        $errorCount++
    }
}

Write-Host ""
Write-Host "=== SUMMARY ===" -ForegroundColor Cyan
Write-Host "Registry values updated: $updatedCount" -ForegroundColor Green
Write-Host "Errors encountered: $errorCount" -ForegroundColor $(if ($errorCount -gt 0) { "Red" } else { "Green" })

if ($updatedCount -gt 0) {
    Write-Host ""
    Write-Host "SUCCESS: Registry values have been restored to 0." -ForegroundColor Green
    Write-Host "Bluetooth and USB write restrictions have been removed." -ForegroundColor Green
} elseif ($errorCount -eq 0) {
    Write-Host ""
    Write-Host "INFO: All registry values were already set correctly." -ForegroundColor Cyan
} else {
    Write-Host ""
    Write-Host "WARNING: Some operations failed. Check the errors above." -ForegroundColor Yellow
}

Write-Host ""
Read-Host "Press Enter to exit"
