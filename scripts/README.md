# TaktisLiteDLP Build and Release Scripts

This directory contains scripts to automate building and packaging releases for TaktisLiteDLP.

## Scripts

### 1. `publish-release.ps1` (PowerShell)
Advanced PowerShell script with full feature set including checksums and validation.

**Usage:**
```powershell
.\scripts\publish-release.ps1 -Version "1.0.0"
```

**Optional parameters:**
- `-Configuration` (default: "Release")
- `-Runtime` (default: "win-x64") 
- `-SkipTests` (skip test execution)
- `-CreateRelease` (attempt to create GitHub release via CLI)

**Features:**
- Clean build from scratch
- NuGet package restoration
- Self-contained single-file publishing
- ZIP packaging with release notes
- SHA256 checksum generation
- File size reporting
- Error handling with detailed messages

### 2. `publish-release.bat` (Batch)
Simple batch script for users who prefer traditional Windows batch files.

**Usage:**
```cmd
scripts\publish-release.bat 1.0.0
```

**Features:**
- Clean build process
- Self-contained publishing
- ZIP packaging
- Basic release notes generation
- Simple error handling

## Build Process

Both scripts perform these steps:

1. **Clean**: Remove previous build artifacts (`bin/`, `obj/`)
2. **Restore**: Download NuGet dependencies
3. **Build**: Compile the application in Release mode
4. **Publish**: Create self-contained single-file executable
5. **Package**: Bundle executable with documentation into ZIP
6. **Document**: Generate release notes and checksums (PowerShell only)

## Output

### Directory Structure
```
Releases/
├── TaktisLiteDLP-v1.0.0-win-x64.zip     # Release package
├── TaktisLiteDLP-v1.0.0-checksums.txt   # SHA256 hashes (PowerShell only)
└── temp-1.0.0/                          # Temporary directory (cleaned up)
```

### Release Package Contents
```
TaktisLiteDLP-v1.0.0-win-x64.zip
├── TaktisLiteDLP.exe          # Self-contained executable (~70-150MB)
├── RELEASE_NOTES.txt          # Version-specific release notes
├── README.md                  # Project documentation (if exists)
├── LICENSE                    # License file (if exists)
└── CHANGELOG.md               # Change history (if exists)
```

## System Requirements

### Build Environment
- **Windows 10/11** or Windows Server 2019+
- **.NET 6.0 SDK** installed and in PATH
- **PowerShell 5.1+** (for .ps1 script) or **Command Prompt** (for .bat script)
- **Git** installed and in PATH (for commit info)

### Runtime Environment (End Users)
- **Windows 10 1809+** or Windows Server 2019+
- **Administrator privileges** (for DLP monitoring)
- **No additional dependencies** (self-contained build)

## Security Notes

### Build Security
- Scripts validate project file existence before building
- Clean builds prevent contamination from previous builds
- Output files are generated in isolated `Releases/` directory
- Checksums allow integrity verification

### Runtime Security
- Self-contained builds eliminate dependency attacks
- Executable signing should be added for production releases
- Release packages should be distributed over HTTPS only

## Usage Examples

### Development Build
```powershell
# Quick build for testing
.\scripts\publish-release.ps1 -Version "1.0.0-dev"
```

### Production Release
```powershell
# Full production build with checksums
.\scripts\publish-release.ps1 -Version "1.0.0"

# Test the package locally first
.\Releases\temp-1.0.0\TaktisLiteDLP.exe

# Upload to GitHub releases manually or via CLI
```

### Batch Script Usage
```cmd
REM Simple production build
scripts\publish-release.bat 1.2.0

REM Test the output
start Releases\TaktisLiteDLP-v1.2.0-win-x64.zip
```

## GitHub Release Integration

### Manual Upload Process
1. Run build script to generate release package
2. Go to: https://github.com/legonoroy8/TaktisLiteDLP/releases/new
3. Create new tag: `v1.0.0`
4. Upload the ZIP file and checksum file (if generated)
5. Copy release notes from `RELEASE_NOTES.txt`
6. Mark as pre-release if needed
7. Publish release

### Automatic Updates
Once published, the TaktisLiteDLP application will:
- Check for updates from GitHub Releases API
- Download and verify release packages
- Install updates automatically or with user permission

## Troubleshooting

### Common Issues

**"Project file not found"**
- Ensure you're running the script from the project root directory
- Verify `TaktisLiteDLP.csproj` exists in current directory

**"dotnet command not found"**
- Install .NET 6.0 SDK
- Ensure `dotnet` is in your system PATH

**"Build failed"**
- Check for compilation errors in your source code
- Ensure all NuGet packages can be restored
- Verify internet connectivity for package downloads

**"ZIP creation failed"**
- Ensure sufficient disk space in `Releases/` directory
- Check file permissions
- Verify PowerShell execution policy allows Compress-Archive

**Large executable size**
- Self-contained builds include the entire .NET runtime (~50-100MB)
- This is expected for simplified deployment
- Framework-dependent builds would be smaller but require .NET installation

### Debug Options

For PowerShell script debugging:
```powershell
# Enable detailed output
$VerbosePreference = "Continue"
.\scripts\publish-release.ps1 -Version "1.0.0" -Verbose
```

For batch script debugging:
```cmd
REM Add echo statements to see progress
echo on
scripts\publish-release.bat 1.0.0
```

## Version Management

### Semantic Versioning
Use semantic versioning: `MAJOR.MINOR.PATCH[-PRERELEASE]`

Examples:
- `1.0.0` - Initial release
- `1.1.0` - New features, backward compatible
- `1.0.1` - Bug fixes only
- `2.0.0` - Breaking changes
- `1.2.0-beta` - Pre-release version

### Git Integration
Build scripts automatically include:
- Build timestamp
- Git commit SHA (short)
- Branch information (in release notes)

Ensure your repository is clean and committed before building releases.