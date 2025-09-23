@echo off
REM Batch script to build and package TaktisLiteDLP releases
REM Usage: scripts\publish-release.bat 1.0.0

if "%~1"=="" (
    echo Error: Version parameter is required
    echo Usage: %0 ^<version^>
    echo Example: %0 1.0.0
    exit /b 1
)

set VERSION=%1
set CONFIGURATION=Release
set RUNTIME=win-x64
set PROJECT_FILE=TaktisLiteDLP.csproj
set RELEASES_DIR=Releases
set RELEASE_ZIP=%RELEASES_DIR%\TaktisLiteDLP-v%VERSION%-%RUNTIME%.zip

echo.
echo ==========================================
echo  TaktisLiteDLP Release Builder (Batch)
echo ==========================================
echo Version: %VERSION%
echo Configuration: %CONFIGURATION%
echo Runtime: %RUNTIME%
echo.

REM Check if project file exists
if not exist "%PROJECT_FILE%" (
    echo Error: Project file '%PROJECT_FILE%' not found.
    echo Please run this script from the project root directory.
    exit /b 1
)

REM Create releases directory
if not exist "%RELEASES_DIR%" (
    mkdir "%RELEASES_DIR%"
    echo Created releases directory: %RELEASES_DIR%
)

echo Cleaning previous builds...
if exist "bin" rmdir /s /q "bin"
if exist "obj" rmdir /s /q "obj"
echo Clean completed

echo.
echo Restoring NuGet packages...
dotnet restore %PROJECT_FILE%
if errorlevel 1 (
    echo ERROR: NuGet restore failed
    exit /b 1
)
echo Packages restored

echo.
echo Building application...
dotnet build %PROJECT_FILE% -c %CONFIGURATION% -r %RUNTIME% --no-restore
if errorlevel 1 (
    echo ERROR: Build failed
    exit /b 1
)
echo Build completed

echo.
echo Publishing self-contained application...
dotnet publish %PROJECT_FILE% -c %CONFIGURATION% -r %RUNTIME% --self-contained true -p:PublishSingleFile=true -p:PublishTrimmed=false --no-build
if errorlevel 1 (
    echo ERROR: Publish failed
    exit /b 1
)
echo Publish completed

echo.
echo Creating release package...

REM Remove existing zip if it exists
if exist "%RELEASE_ZIP%" del "%RELEASE_ZIP%"

REM Create temporary directory
set TEMP_DIR=%RELEASES_DIR%\temp-%VERSION%
if exist "%TEMP_DIR%" rmdir /s /q "%TEMP_DIR%"
mkdir "%TEMP_DIR%"

REM Copy executable
copy "bin\%CONFIGURATION%\net6.0-windows\%RUNTIME%\publish\TaktisLiteDLP.exe" "%TEMP_DIR%\TaktisLiteDLP.exe"

REM Copy additional files if they exist
if exist "README.md" (
    copy "README.md" "%TEMP_DIR%\"
    echo   Added: README.md
)
if exist "LICENSE" (
    copy "LICENSE" "%TEMP_DIR%\"
    echo   Added: LICENSE
)
if exist "CHANGELOG.md" (
    copy "CHANGELOG.md" "%TEMP_DIR%\"
    echo   Added: CHANGELOG.md
)

REM Create release notes
(
echo # TaktisLiteDLP v%VERSION%
echo.
echo ## What's New
echo - Auto-update capability via GitHub Releases
echo - Secure credential management with DPAPI encryption
echo - Google Sheets serial key validation system
echo - Enhanced security with encrypted local storage
echo.
echo ## Installation
echo 1. Download and extract the ZIP file
echo 2. Run TaktisLiteDLP.exe as Administrator
echo 3. Follow the setup wizard
echo.
echo ## System Requirements
echo - Windows 10 or later
echo - .NET 6.0 Runtime ^(included in self-contained build^)
echo - Administrator privileges for DLP monitoring
echo.
echo ## Security Notes
echo - All sensitive credentials are encrypted using Windows DPAPI
echo - Serial key validation uses secure HTTPS connections
echo - Auto-updates downloaded from secure GitHub Releases
echo.
echo Built on: %DATE% %TIME%
) > "%TEMP_DIR%\RELEASE_NOTES.txt"
echo   Added: RELEASE_NOTES.txt

REM Create ZIP using PowerShell (since Windows doesn't have built-in zip in batch)
powershell -command "Compress-Archive -Path '%TEMP_DIR%\*' -DestinationPath '%RELEASE_ZIP%' -Force"
if errorlevel 1 (
    echo ERROR: Failed to create ZIP package
    exit /b 1
)

REM Cleanup temp directory
rmdir /s /q "%TEMP_DIR%"

echo Release package created: %RELEASE_ZIP%

echo.
echo ========================================
echo  Release build completed successfully!
echo ========================================
echo Version: %VERSION%
echo Package: %RELEASE_ZIP%
echo.
echo Next Steps:
echo 1. Test the release package locally
echo 2. Create a GitHub release at: https://github.com/legonoroy8/TaktisLiteDLP/releases/new
echo 3. Upload the ZIP file
echo 4. Use tag: v%VERSION%
echo 5. Copy release notes from the generated RELEASE_NOTES.txt
echo.
echo Build process completed!

pause