using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using TaktisLiteDLP;

namespace TaktisLiteDLP
{
    /// <summary>
    /// Utility class for scanning and discovering installed programs
    /// Used by Settings UI to present executable selection options
    /// Addresses user request for automatic program discovery
    /// </summary>
    public static class ProgramScanner
    {
        /// <summary>
        /// Represents a discovered program/executable
        /// </summary>
        public class ProgramInfo
        {
            public string Name { get; set; } = string.Empty;
            public string Path { get; set; } = string.Empty;
            public string Description { get; set; } = string.Empty;
            public string Version { get; set; } = string.Empty;
            public string Publisher { get; set; } = string.Empty;
            public bool IsSelected { get; set; } = false;
        }

        /// <summary>
        /// Standard directories to scan for executables
        /// </summary>
        private static readonly string[] StandardScanDirectories = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "SysWOW64"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "Local"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "Roaming")
        };

        /// <summary>
        /// Excluded directories to skip during scanning (performance optimization)
        /// </summary>
        private static readonly string[] ExcludedDirectories = new[]
        {
            "Windows\\WinSxS", "Windows\\Installer", "Windows\\System32\\DriverStore",
            "Windows\\System32\\catroot", "AppData\\Local\\Microsoft\\WindowsApps",
            "$Recycle.Bin", "System Volume Information"
        };

        /// <summary>
        /// Known program executables with user-friendly names
        /// </summary>
        private static readonly Dictionary<string, string> KnownPrograms = new()
        {
            // Text Editors
            {"notepad.exe", "Notepad"},
            {"notepad++.exe", "Notepad++"},
            {"wordpad.exe", "WordPad"},
            {"code.exe", "Visual Studio Code"},
            {"devenv.exe", "Visual Studio"},
            {"sublime_text.exe", "Sublime Text"},
            {"atom.exe", "Atom Editor"},
            
            // Office Applications
            {"winword.exe", "Microsoft Word"},
            {"excel.exe", "Microsoft Excel"},
            {"powerpnt.exe", "Microsoft PowerPoint"},
            {"msaccess.exe", "Microsoft Access"},
            {"onenote.exe", "Microsoft OneNote"},
            {"outlook.exe", "Microsoft Outlook"},
            
            // LibreOffice
            {"soffice.bin", "LibreOffice"},
            {"swriter.exe", "LibreOffice Writer"},
            {"scalc.exe", "LibreOffice Calc"},
            {"simpress.exe", "LibreOffice Impress"},
            {"sbase.exe", "LibreOffice Base"},
            {"sdraw.exe", "LibreOffice Draw"},
            {"smath.exe", "LibreOffice Math"},
            
            // PDF Viewers
            {"acrord32.exe", "Adobe Acrobat Reader"},
            {"acrobat.exe", "Adobe Acrobat"},
            {"sumatra.exe", "SumatraPDF"},
            {"foxitreader.exe", "Foxit Reader"},
            {"pdfxcview.exe", "PDF-XChange Viewer"},
            
            // File Managers
            {"explorer.exe", "Windows Explorer"},
            {"totalcmd.exe", "Total Commander"},
            {"freecommander.exe", "FreeCommander"},
            {"winrar.exe", "WinRAR"},
            {"7zfm.exe", "7-Zip File Manager"},
            
            // Web Browsers
            {"chrome.exe", "Google Chrome"},
            {"firefox.exe", "Mozilla Firefox"},
            {"msedge.exe", "Microsoft Edge"},
            {"iexplore.exe", "Internet Explorer"},
            {"opera.exe", "Opera"},
            
            // Media Players
            {"vlc.exe", "VLC Media Player"},
            {"wmplayer.exe", "Windows Media Player"},
            {"spotify.exe", "Spotify"},
            
            // Image Editors
            {"photoshop.exe", "Adobe Photoshop"},
            {"gimp.exe", "GIMP"},
            {"paint.exe", "Microsoft Paint"},
            {"mspaint.exe", "Microsoft Paint"},
            
            // Development Tools
            {"cmd.exe", "Command Prompt"},
            {"powershell.exe", "PowerShell"},
            {"git.exe", "Git"},
            {"python.exe", "Python"},
            {"java.exe", "Java"},
            {"javaw.exe", "Java"}
        };

        /// <summary>
        /// Browser executable names for normalization checks
        /// Single source of truth for browser detection
        /// </summary>
        public static readonly HashSet<string> BrowserExeNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "chrome.exe", "firefox.exe", "msedge.exe", "iexplore.exe", "opera.exe"
        };

        /// <summary>
        /// Scans for installed programs asynchronously
        /// Implementation balances performance vs comprehensiveness
        /// </summary>
        /// <param name="progress">Progress callback for UI updates</param>
        /// <param name="maxResults">Maximum number of results to return (performance limit)</param>
        /// <returns>List of discovered programs</returns>
        public static async Task<List<ProgramInfo>> ScanForProgramsAsync(
            IProgress<ScanProgress>? progress = null, 
            int maxResults = 500)
        {
            var discoveredPrograms = new List<ProgramInfo>();
            var processedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int scannedCount = 0;
            int totalDirectories = StandardScanDirectories.Where(Directory.Exists).Count();
            int currentDirectory = 0;

            try
            {
                foreach (var baseDirectory in StandardScanDirectories)
                {
                    if (!Directory.Exists(baseDirectory))
                        continue;

                    currentDirectory++;
                    progress?.Report(new ScanProgress 
                    { 
                        CurrentDirectory = baseDirectory,
                        Progress = (double)currentDirectory / totalDirectories,
                        FoundPrograms = discoveredPrograms.Count
                    });

                    scannedCount = await ScanDirectoryAsync(
                        baseDirectory, 
                        discoveredPrograms, 
                        processedPaths, 
                        scannedCount, 
                        maxResults);

                    // Break early if we've found enough programs
                    if (discoveredPrograms.Count >= maxResults)
                        break;

                    // Yield control periodically to prevent UI blocking
                    if (scannedCount % 50 == 0)
                        await Task.Yield();
                }

                // Sort results by name for better UX
                discoveredPrograms.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));

                progress?.Report(new ScanProgress 
                { 
                    CurrentDirectory = "Complete",
                    Progress = 1.0,
                    FoundPrograms = discoveredPrograms.Count,
                    IsComplete = true
                });

                return discoveredPrograms.Take(maxResults).ToList();
            }
            catch (Exception ex)
            {
                // Log error but return partial results
                Debug.WriteLine($"Error during program scan: {ex.Message}");
                return discoveredPrograms;
            }
        }

        /// <summary>
        /// Scans a single directory for executable files
        /// Uses shallow scanning for performance
        /// </summary>
        private static async Task<int> ScanDirectoryAsync(
            string directory, 
            List<ProgramInfo> results, 
            HashSet<string> processedPaths, 
            int scannedCount, 
            int maxResults)
        {
            try
            {
                // Skip excluded directories
                if (ExcludedDirectories.Any(excluded => 
                    directory.Contains(excluded, StringComparison.OrdinalIgnoreCase)))
                    return scannedCount;

                // Get executable files directly in this directory
                var exeFiles = Directory.EnumerateFiles(directory, "*.exe", SearchOption.TopDirectoryOnly)
                    .Where(file => !processedPaths.Contains(file))
                    .Take(20); // Limit per directory for performance

                foreach (var exeFile in exeFiles)
                {
                    if (results.Count >= maxResults)
                        break;

                    try
                    {
                        var programInfo = await CreateProgramInfoAsync(exeFile);
                        if (programInfo != null && !processedPaths.Contains(exeFile))
                        {
                            results.Add(programInfo);
                            processedPaths.Add(exeFile);
                            scannedCount++;
                        }
                    }
                    catch
                    {
                        // Skip files we can't process
                        continue;
                    }

                    // Periodic yielding for responsiveness
                    if (scannedCount % 10 == 0)
                        await Task.Yield();
                }

                // Scan one level of subdirectories for major programs
                if (directory.Contains("Program Files", StringComparison.OrdinalIgnoreCase))
                {
                    var subDirs = Directory.EnumerateDirectories(directory)
                        .Take(10); // Limit subdirectory scanning

                    foreach (var subDir in subDirs)
                    {
                        if (results.Count >= maxResults)
                            break;

                        scannedCount = await ScanDirectoryAsync(subDir, results, processedPaths, scannedCount, maxResults);
                    }
                }
            }
            catch (UnauthorizedAccessException)
            {
                // Skip directories we can't access
            }
            catch (DirectoryNotFoundException)
            {
                // Skip non-existent directories
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error scanning directory {directory}: {ex.Message}");
            }
            
            return scannedCount;
        }

        /// <summary>
        /// Creates program info from an executable file
        /// </summary>
        private static async Task<ProgramInfo?> CreateProgramInfoAsync(string exePath)
        {
            try
            {
                var fileName = Path.GetFileName(exePath).ToLowerInvariant();
                var fileNameWithoutExt = Path.GetFileNameWithoutExtension(exePath);
                
                // Filter out system/utility executables that users typically don't need to authorize
                if (IsSystemOrUtilityExecutable(fileName))
                    return null;

                // Get file information
                var fileInfo = new FileInfo(exePath);
                if (fileInfo.Length == 0 || fileInfo.Length > 500_000_000) // Skip 0-byte or huge files
                    return null;

                var programInfo = new ProgramInfo
                {
                    Path = exePath,
                    Name = KnownPrograms.ContainsKey(fileName) ? 
                           KnownPrograms[fileName] : 
                           FormatProgramName(fileNameWithoutExt)
                };

                // Try to get version info (may be slow, so limit this)
                try
                {
                    var versionInfo = FileVersionInfo.GetVersionInfo(exePath);
                    programInfo.Description = !string.IsNullOrWhiteSpace(versionInfo.FileDescription) ? 
                                            versionInfo.FileDescription : programInfo.Name;
                    programInfo.Version = versionInfo.FileVersion ?? "Unknown";
                    programInfo.Publisher = versionInfo.CompanyName ?? "Unknown";
                }
                catch
                {
                    // Use defaults if version info fails
                    programInfo.Description = programInfo.Name;
                    programInfo.Version = "Unknown";
                    programInfo.Publisher = "Unknown";
                }

                return programInfo;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Filters out system and utility executables that users typically don't need
        /// </summary>
        private static bool IsSystemOrUtilityExecutable(string fileName)
        {
            var systemPrefixes = new[] { "api-", "conhost", "dllhost", "dwm", "lsass", 
                                       "msdtc", "rundll", "svchost", "taskmgr", "winlogon",
                                       "csrss", "smss", "wininit", "services", "spoolsv" };
            
            var systemSuffixes = new[] { "host.exe", "srv.exe", "svc.exe" };
            
            return systemPrefixes.Any(prefix => fileName.StartsWith(prefix)) ||
                   systemSuffixes.Any(suffix => fileName.EndsWith(suffix)) ||
                   fileName.Contains("microsoft.") ||
                   fileName.Contains("windows.") ||
                   fileName.Length <= 3; // Very short names are usually system utilities
        }

        /// <summary>
        /// Formats a program name for display
        /// </summary>
        private static string FormatProgramName(string fileName)
        {
            // Convert camelCase and underscores to readable format
            var result = fileName.Replace('_', ' ')
                                .Replace('-', ' ')
                                .Replace('.', ' ');
            
            // Capitalize first letter of each word
            return System.Globalization.CultureInfo.CurrentCulture.TextInfo
                   .ToTitleCase(result.ToLower());
        }

        /// <summary>
        /// Gets commonly used programs quickly (for initial UI population)
        /// </summary>
        public static async Task<List<ProgramInfo>> GetCommonProgramsAsync()
        {
            var commonPrograms = new List<ProgramInfo>();
            
            await Task.Run(() =>
            {
                foreach (var knownProgram in KnownPrograms)
                {
                    // Try to find the executable in common locations
                    var searchPaths = new[]
                    {
                        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "*", knownProgram.Key),
                        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "*", knownProgram.Key),
                        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), knownProgram.Key)
                    };

                    foreach (var searchPath in searchPaths)
                    {
                        try
                        {
                            var matches = Directory.GetFiles(Path.GetDirectoryName(searchPath)!, 
                                                           Path.GetFileName(searchPath), 
                                                           SearchOption.AllDirectories);
                            
                            if (matches.Any())
                            {
                                commonPrograms.Add(new ProgramInfo
                                {
                                    Name = knownProgram.Value,
                                    Path = matches.First(),
                                    Description = knownProgram.Value,
                                    Version = "Detected",
                                    Publisher = "Various"
                                });
                                break; // Found it, move to next program
                            }
                        }
                        catch
                        {
                            // Continue searching
                        }
                    }
                }
            });

            return commonPrograms.OrderBy(p => p.Name).ToList();
        }
    }

    /// <summary>
    /// Progress information for program scanning
    /// </summary>
    public class ScanProgress
    {
        public string CurrentDirectory { get; set; } = string.Empty;
        public double Progress { get; set; }
        public int FoundPrograms { get; set; }
        public bool IsComplete { get; set; }
    }
}
