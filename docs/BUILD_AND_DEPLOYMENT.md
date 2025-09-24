# TaktisLiteDLP Build and Deployment Pipeline

This document describes the complete build and deployment pipeline for TaktisLiteDLP, including Squirrel.Windows auto-update system, secure credential management, and staging/production deployment processes.

## Table of Contents

- [Overview](#overview)
- [Prerequisites](#prerequisites)
- [Build Scripts](#build-scripts)
- [Deployment Pipeline](#deployment-pipeline)
- [Security & Credentials](#security--credentials)
- [Update System](#update-system)
- [Testing](#testing)
- [Troubleshooting](#troubleshooting)

## Overview

The TaktisLiteDLP build and deployment pipeline provides:

- **Automated Squirrel.Windows packaging** with delta updates
- **Secure credential management** for Google API keys
- **Code signing** for security and trust
- **Multi-environment deployment** (staging/production)
- **CI/CD integration** with GitHub Actions
- **Comprehensive testing** and validation

### Architecture Diagram

```
┌─────────────────┐    ┌─────────────────┐    ┌─────────────────┐
│   Source Code   │───▶│  Build Pipeline  │───▶│  Test Pipeline  │
└─────────────────┘    └─────────────────┘    └─────────────────┘
                              │                        │
                              ▼                        ▼
                       ┌─────────────────┐    ┌─────────────────┐
                       │  Sign & Package │    │   Deployment    │
                       └─────────────────┘    └─────────────────┘
                              │                        │
                              ▼                        ▼
                       ┌─────────────────┐    ┌─────────────────┐
                       │ Squirrel Release│───▶│  Update Server  │
                       └─────────────────┘    └─────────────────┘
                              │                        │
                              ▼                        ▼
                       ┌─────────────────┐    ┌─────────────────┐
                       │ GitHub Release  │    │  User Updates   │
                       └─────────────────┘    └─────────────────┘
```

## Prerequisites

### Development Environment

- **Windows 10/11** (required for Windows-specific builds)
- **.NET 6.0 SDK** or later
- **PowerShell 5.1** or PowerShell Core 7+
- **NuGet CLI** (latest version)
- **Python 3.x** (for local testing server)

### Optional Tools

- **Visual Studio 2022** or **VS Code** for development
- **Git** for version control
- **AWS CLI** for cloud deployment (optional)
- **Code signing certificate** for production releases

### Package Dependencies

The build system will automatically install:
- `Squirrel.Windows` CLI tool
- Required NuGet packages
- Google APIs client libraries

## Build Scripts

### 1. build-squirrel.ps1

Main build script that creates Squirrel.Windows packages with delta updates.

**Usage:**
```powershell
.\scripts\build-squirrel.ps1 1.0.4 [-Sign] [-Staging] [-CertificatePath <path>] [-CertificatePassword <password>]
```

**Parameters:**
- `Version` (required): Release version (e.g., 1.0.4)
- `Sign` (optional): Enable code signing
- `Staging` (optional): Build for staging environment
- `CertificatePath` (optional): Path to code signing certificate
- `CertificatePassword` (optional): Certificate password

**Outputs:**
- `Releases/v{version}/Setup.exe` - Main installer
- `Releases/v{version}/RELEASES` - Squirrel release manifest
- `Releases/v{version}/*.nupkg` - Update packages
- `Releases/v{version}/checksums.txt` - File verification hashes

### 2. deploy-release.ps1

Deployment script for staging and production environments.

**Usage:**
```powershell
.\scripts\deploy-release.ps1 1.0.4 [-Environment staging|production] [-Deploy] [-GoogleCredentialsPath <path>]
```

**Parameters:**
- `Version` (required): Version to deploy
- `Environment` (optional): Target environment (default: staging)
- `Deploy` (optional): Actually deploy to cloud infrastructure
- `GoogleCredentialsPath` (optional): Path to Google API credentials

**Features:**
- Secure credential embedding with DPAPI encryption
- Website structure generation with proper MIME types
- AWS S3 deployment with CloudFront invalidation
- Deployment verification scripts

### 3. test-update-pipeline.ps1

Comprehensive testing script for the entire update pipeline.

**Usage:**
```powershell
.\scripts\test-update-pipeline.ps1 [-Version 1.0.5] [-Environment local|staging|production] [-Cleanup]
```

**Tests:**
1. Build pipeline validation
2. Deployment infrastructure
3. Update check mechanism
4. Delta update capability
5. Installation process
6. Rollback functionality

## Deployment Pipeline

### Environments

#### Local Development
- **Purpose**: Local testing and development
- **URL**: `http://localhost:8080/updates/`
- **Credentials**: Development files or environment variables
- **Deployment**: Local HTTP server for testing

#### Staging
- **Purpose**: Pre-production testing
- **URL**: `https://staging-updates.taktis.com/downloads/updates/`
- **Credentials**: Encrypted staging credentials
- **Deployment**: AWS S3 + CloudFront (staging buckets)

#### Production
- **Purpose**: Live user updates
- **URL**: `https://updates.taktis.com/downloads/updates/`
- **Credentials**: Encrypted production credentials  
- **Deployment**: AWS S3 + CloudFront (production buckets)

### Deployment Process

1. **Build Phase**
   ```powershell
   .\scripts\build-squirrel.ps1 1.0.4 -Sign
   ```

2. **Test Phase**
   ```powershell
   .\scripts\test-update-pipeline.ps1 -Version 1.0.4 -Environment local
   ```

3. **Staging Deployment**
   ```powershell
   .\scripts\deploy-release.ps1 1.0.4 -Environment staging -Deploy
   ```

4. **Staging Validation**
   ```powershell
   .\scripts\test-update-pipeline.ps1 -Version 1.0.4 -Environment staging
   ```

5. **Production Deployment**
   ```powershell
   .\scripts\deploy-release.ps1 1.0.4 -Environment production -Deploy
   ```

## Security & Credentials

### Secure Credential Management

The pipeline uses `SecureCredentialLoader` for encrypted credential handling:

```csharp
// Runtime credential loading
var credentialLoader = SecureCredentialLoaderFactory.Create(logger);
var credentials = credentialLoader.LoadGoogleCredentials();
```

### Build-Time Encryption

During build, credentials are encrypted using DPAPI:

```powershell
# Encrypt credentials for deployment environment
$encryptedBytes = [System.Security.Cryptography.ProtectedData]::Protect(
    [System.Text.Encoding]::UTF8.GetBytes($credContent),
    [System.Text.Encoding]::UTF8.GetBytes("TaktisLiteDLP-$Environment"),
    [System.Security.Cryptography.DataProtectionScope]::LocalMachine
)
```

### Code Signing

Production releases should be code signed for security:

1. **Obtain a code signing certificate** from a trusted CA
2. **Store certificate securely** (not in source control)
3. **Use signing in build process**:
   ```powershell
   .\scripts\build-squirrel.ps1 1.0.4 -Sign -CertificatePath "cert.p12" -CertificatePassword "password"
   ```

### Credential Sources (Priority Order)

1. **Encrypted embedded resource** (production)
2. **Encrypted file system** (deployment)
3. **Local development file** (service-credentials.json)
4. **Environment variable** (GOOGLE_APPLICATION_CREDENTIALS_JSON)

## Update System

### Squirrel.Windows Integration

The application uses Squirrel.Windows for automatic updates:

```csharp
// Update check in application
var updateManager = UpdateManager.Instance;
var updateInfo = await updateManager.CheckForUpdatesAsync();
if (updateInfo != null)
{
    // Notify user and download update
    await updateManager.DownloadAndInstallUpdateAsync(updateInfo);
}
```

### Delta Updates

Squirrel automatically generates delta updates when building on top of previous releases:

- **First release**: Full package (~60MB)
- **Subsequent releases**: Delta packages (~1-5MB)
- **Automatic rollback**: If update fails, rolls back to previous version

### Update URLs

- **GitHub Releases**: `https://api.github.com/repos/legonoroy8/TaktisLiteDLP/releases/latest`
- **Staging Server**: `https://staging-updates.taktis.com/downloads/updates/`
- **Production Server**: `https://updates.taktis.com/downloads/updates/`

### MIME Types Configuration

The deployment script configures proper MIME types:

- `.nupkg` → `application/octet-stream`
- `.exe` → `application/octet-stream`
- `RELEASES` → `text/plain`

## Testing

### Automated Testing

Run the full test suite:
```powershell
.\scripts\test-update-pipeline.ps1 -Version 1.0.4 -Environment local -Cleanup
```

### Manual Testing Checklist

- [ ] Build completes without errors
- [ ] All required files are generated
- [ ] Code signing (if enabled) is successful
- [ ] Update server URLs are accessible
- [ ] RELEASES file contains correct version
- [ ] Setup.exe installs correctly
- [ ] Application can check for updates
- [ ] Delta updates work correctly
- [ ] Rollback functions properly

### Verification Scripts

Each deployment includes a verification script:
```powershell
# Auto-generated in release directory
.\Releases\v1.0.4\verify-deployment.ps1
```

## CI/CD Integration

### GitHub Actions

The pipeline includes a comprehensive GitHub Actions workflow:

**File**: `.github/workflows/squirrel-release.yml`

**Triggers**:
- Git tags (v*.*.*)
- Manual workflow dispatch

**Features**:
- Automated building with Squirrel.Windows
- Optional code signing
- Multi-environment deployment
- Artifact storage
- GitHub release creation
- Deployment verification

**Usage**:
1. Go to GitHub Actions tab
2. Select "Squirrel Build and Release"  
3. Click "Run workflow"
4. Fill in parameters:
   - Version: 1.0.4
   - Environment: production
   - Enable signing: true
   - Deploy updates: true

### Required Secrets

Configure these in GitHub repository settings:

- `GOOGLE_CREDENTIALS`: Base64-encoded service account JSON
- `CERT_PATH`: Path to code signing certificate (if using)
- `CERT_PASSWORD`: Certificate password (if using)
- `AWS_ACCESS_KEY_ID`: AWS access key (for deployment)
- `AWS_SECRET_ACCESS_KEY`: AWS secret key (for deployment)

## Troubleshooting

### Common Build Issues

**Error: "NuGet package not found"**
```
Solution: Ensure NuGet CLI is installed and updated
> nuget update -self
```

**Error: "Squirrel command not found"**
```
Solution: Install Squirrel.Windows CLI globally
> dotnet tool install --global Squirrel.Windows
```

**Error: "Code signing failed"**
```
Solution: Check certificate path and password
- Verify certificate file exists
- Ensure password is correct
- Check certificate has not expired
```

### Deployment Issues

**Error: "RELEASES file not accessible"**
```
Solution: Check server configuration
- Verify MIME types are configured
- Check file permissions
- Ensure HTTPS is properly configured
```

**Error: "Credentials not found"**
```
Solution: Check credential configuration
- Verify Google credentials are properly embedded
- Check environment variables
- Validate credential file format
```

### Update Issues

**Error: "Update check fails"**
```
Solution: Debug update mechanism
- Check network connectivity
- Verify update URL is accessible
- Validate RELEASES file format
- Check application permissions
```

**Error: "Delta update fails"**
```
Solution: Fallback to full update
- Check if previous version exists
- Verify delta package integrity
- Clear update cache and retry
```

### Debug Mode

Enable verbose logging in scripts:
```powershell
$VerbosePreference = "Continue"
.\scripts\build-squirrel.ps1 1.0.4 -Verbose
```

### Log Locations

- **Build logs**: Console output and build directory
- **Application logs**: `%APPDATA%\TaktisLiteDLP\logs\`
- **Squirrel logs**: `%LOCALAPPDATA%\TaktisLiteDLP\SquirrelSetup.log`
- **Update logs**: Application logger with "UpdateManager" category

## Best Practices

### Version Management
- Use semantic versioning (major.minor.patch)
- Tag releases in git with `v` prefix (v1.0.4)
- Update version in project file consistently

### Security
- Never commit credentials to source control
- Use encrypted credential storage for all environments
- Sign all production releases
- Use HTTPS for all update URLs
- Validate downloaded updates

### Testing
- Test in staging before production
- Verify delta updates work correctly
- Test rollback scenarios
- Monitor update server metrics

### Deployment
- Use staged rollouts for major versions
- Monitor error rates after releases
- Keep multiple versions available for rollback
- Document all changes in release notes

## Support

For issues with the build and deployment pipeline:

1. **Check the logs** for specific error messages
2. **Run the test pipeline** to identify issues
3. **Verify prerequisites** are properly installed
4. **Check GitHub Issues** for known problems
5. **Contact the development team** if issues persist

---

*This documentation is maintained alongside the build system. Please update when making changes to the pipeline.*