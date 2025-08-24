using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using System.Diagnostics;
using Taktis_Lite_DLP;

namespace TaktisLiteDLP
{
    /// <summary>
    /// Arguments for file move interception events
    /// </summary>
    public class FileMoveInterceptionEventArgs : EventArgs
    {
        public string SourcePath { get; set; }
        public string DestinationPath { get; set; }
        public string ProcessName { get; set; }
        public int ProcessId { get; set; }
        public long FileSize { get; set; }
        public bool IsAuthorized { get; set; }
        
        public FileMoveInterceptionEventArgs(string sourcePath, string destinationPath, string processName, 
            int processId, long fileSize)
        {
            SourcePath = sourcePath;
            DestinationPath = destinationPath;
            ProcessName = processName;
            ProcessId = processId;
            FileSize = fileSize;
            IsAuthorized = false;
        }
    }

    /// <summary>
    /// Unified file system operation detector for both moves and deletions
    /// This detects file moves, drag and drop operations, and genuine deletions
    /// Uses intelligent analysis to determine if a missing file was moved or deleted
    /// </summary>
    public class FileSystemMoveDetector : IDisposable
    {
        #region Private Fields

        private readonly string _vaultPath;
        private readonly Logger _logger;
        private readonly GitLikeBackupManager _backupManager;
        private readonly FileOperationCoordinator _coordinator;
        private FileSystemWatcher _vaultWatcher;
        private bool _disposed = false;
        private bool _isMonitoring = false;
        private readonly object _lockObject = new object();
        private readonly SemaphoreSlim _semaphore = new SemaphoreSlim(1, 1);
        
        // Track vault files and their states
        private readonly ConcurrentDictionary<string, FileInfo> _vaultFiles = new ConcurrentDictionary<string, FileInfo>();
        private readonly HashSet<string> _pendingOperations = new HashSet<string>();
        private readonly HashSet<string> _pendingMoveOperations = new HashSet<string>();
        private readonly ConcurrentDictionary<string, DateTime> _recentOperations = new ConcurrentDictionary<string, DateTime>();
        private readonly ConcurrentQueue<string> _pendingCommitFiles = new ConcurrentQueue<string>();
        private Timer _checkTimer;
        private Timer _periodicCommitTimer;

        #endregion

        #region Events

        /// <summary>
        /// Raised when a file move operation from the vault is detected
        /// </summary>
        public event EventHandler<FileMoveInterceptionEventArgs> FileMoveDetected;

        #endregion

        #region Constructor

        /// <summary>
        /// Initialize the file system move detector
        /// </summary>
        /// <param name="vaultPath">Path to the vault directory</param>
        /// <param name="logger">Logger instance</param>
        /// <param name="coordinator">File operation coordinator to prevent dual triggering with delete detector</param>
        public FileSystemMoveDetector(string vaultPath, Logger logger, FileOperationCoordinator coordinator)
        {
            _vaultPath = vaultPath ?? throw new ArgumentNullException(nameof(vaultPath));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
            
            InitializeWatcher();
        }

        #endregion

        #region Initialization

        private void InitializeWatcher()
        {
            try
            {
                if (!Directory.Exists(_vaultPath))
                {
                    _logger?.LogEvent($"Vault path does not exist: {_vaultPath}", "FileSystemMoveDetector", LogLevel.Warning);
                    return;
                }

                _vaultWatcher = new FileSystemWatcher(_vaultPath)
                {
                    IncludeSubdirectories = true,
                    EnableRaisingEvents = false,
                    // Enhanced NotifyFilter to catch NTFS rename operations (FileRenameInformation)
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | 
                                  NotifyFilters.LastWrite | NotifyFilters.Size | 
                                  NotifyFilters.Attributes | NotifyFilters.Security
                };

                // Subscribe to events - enhanced for NTFS rename detection
                _vaultWatcher.Deleted += OnVaultFileDeleted;
                _vaultWatcher.Renamed += OnVaultFileRenamed;
                _vaultWatcher.Created += OnVaultFileCreated;
                _vaultWatcher.Changed += OnVaultFileChanged; // Added to catch NTFS metadata changes

                _logger?.LogEvent("File system move detector initialized", "FileSystemMoveDetector");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error initializing file system watcher: {ex.Message}", "FileSystemMoveDetector", LogLevel.Error);
            }
        }

        #endregion

        #region Public Methods

        /// <summary>
        /// Start monitoring for file moves
        /// </summary>
        public void StartMonitoring()
        {
            try
            {
                lock (_lockObject)
                {
                    if (_isMonitoring)
                        return;

                    // Build initial file inventory
                    RefreshVaultInventory();

                    // Start file system watcher
                    if (_vaultWatcher != null)
                    {
                        _vaultWatcher.EnableRaisingEvents = true;
                    }

                    // Start periodic check for missing files (moved files)
                    _checkTimer = new Timer(CheckForMissingFiles, null, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2));

                    _isMonitoring = true;
                    _logger?.LogEvent("File system move detection started", "FileSystemMoveDetector");
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error starting file system move detection: {ex.Message}", "FileSystemMoveDetector", LogLevel.Error);
            }
        }

        /// <summary>
        /// Stop monitoring for file moves
        /// </summary>
        public void StopMonitoring()
        {
            try
            {
                lock (_lockObject)
                {
                    if (!_isMonitoring)
                        return;

                    // Stop file system watcher
                    if (_vaultWatcher != null)
                    {
                        _vaultWatcher.EnableRaisingEvents = false;
                    }

                    // Stop timer
                    _checkTimer?.Change(Timeout.Infinite, Timeout.Infinite);
                    _checkTimer?.Dispose();
                    _checkTimer = null;

                    _isMonitoring = false;
                    _logger?.LogEvent("File system move detection stopped", "FileSystemMoveDetector");
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error stopping file system move detection: {ex.Message}", "FileSystemMoveDetector", LogLevel.Error);
            }
        }

        /// <summary>
        /// Debug method to manually trigger a check for missing files
        /// </summary>
        public void DebugCheckForMissingFiles()
        {
            try
            {
                _logger?.LogEvent("[DEBUG] Manual trigger for checking missing files", "FileSystemMoveDetector");
                CheckForMissingFiles(null);
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"[DEBUG] Error in manual missing files check: {ex.Message}", "FileSystemMoveDetector", LogLevel.Error);
            }
        }

        /// <summary>
        /// Debug method to manually check if a specific file was moved
        /// </summary>
        public async Task DebugCheckSpecificFileAsync(string filePath)
        {
            try
            {
                _logger?.LogEvent($"[DEBUG] Manual check for moved file: {filePath}", "FileSystemMoveDetector");
                await CheckIfFileMovedAsync(filePath);
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"[DEBUG] Error in manual file move check: {ex.Message}", "FileSystemMoveDetector", LogLevel.Error);
            }
        }

        #endregion

        #region Event Handlers

        private void OnVaultFileDeleted(object sender, FileSystemEventArgs e)
        {
            try
            {
                _logger?.LogEvent($"[MOVE DETECTION] Vault file deleted: {e.FullPath}", "FileSystemMoveDetector");
                
                // Register potential move operation with coordinator immediately to suppress delete detection
                _coordinator.RegisterMoveOperation(e.FullPath, "Potential Move", "FileSystemMoveDetector");
                
                // DON'T remove from tracking immediately - keep it for move validation!
                // Store the file info before it's removed for later validation
                _vaultFiles.TryGetValue(e.FullPath, out var fileInfo);
                
                // Check if this might be a move operation - start immediately
                _logger?.LogEvent($"[MOVE DETECTION] Starting check for moved file: {e.FullPath}", "FileSystemMoveDetector");
                _ = Task.Run(async () => 
                {
                    try
                    {
                        await CheckIfFileMovedAsync(e.FullPath, fileInfo);
                    }
                    catch (Exception ex)
                    {
                        _logger?.LogEvent($"[MOVE DETECTION] Error in async move check: {ex.Message}", "FileSystemMoveDetector", LogLevel.Error);
                    }
                });
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error handling vault file deletion: {ex.Message}", "FileSystemMoveDetector", LogLevel.Error);
            }
        }

        private void OnVaultFileRenamed(object sender, RenamedEventArgs e)
        {
            try
            {
                _logger?.LogEvent($"Vault file renamed: {e.OldFullPath} -> {e.FullPath}", "FileSystemMoveDetector");
                
                // Update our tracking
                if (_vaultFiles.TryRemove(e.OldFullPath, out var oldFileInfo))
                {
                    if (File.Exists(e.FullPath))
                    {
                        _vaultFiles.TryAdd(e.FullPath, new FileInfo(e.FullPath));
                    }
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error handling vault file rename: {ex.Message}", "FileSystemMoveDetector", LogLevel.Error);
            }
        }

        private void OnVaultFileCreated(object sender, FileSystemEventArgs e)
        {
            try
            {
                if (File.Exists(e.FullPath))
                {
                    _vaultFiles.TryAdd(e.FullPath, new FileInfo(e.FullPath));
                    _logger?.LogEvent($"Vault file created: {e.FullPath}", "FileSystemMoveDetector");
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error handling vault file creation: {ex.Message}", "FileSystemMoveDetector", LogLevel.Error);
            }
        }

        /// <summary>
        /// Handle NTFS file system changes that might indicate rename operations
        /// This catches NTFS FileRenameInformation operations used for same-volume moves
        /// </summary>
        private void OnVaultFileChanged(object sender, FileSystemEventArgs e)
        {
            try
            {
                _logger?.LogEvent($"[NTFS DETECTION] Vault file changed: {e.FullPath}", "FileSystemMoveDetector");
                
                // Check if file still exists - if not, it might be a rename/move operation
                if (!File.Exists(e.FullPath))
                {
                    _logger?.LogEvent($"[NTFS DETECTION] File no longer exists after change event, treating as potential move: {e.FullPath}", "FileSystemMoveDetector");
                    
                    // Register potential move operation with coordinator immediately to suppress delete detection
                    _coordinator.RegisterMoveOperation(e.FullPath, "NTFS Potential Move", "FileSystemMoveDetector");
                    
                    // Store the file info before it's removed for later validation
                    _vaultFiles.TryGetValue(e.FullPath, out var fileInfo);
                    
                    // Check if this might be a move operation
                    _ = Task.Run(async () => 
                    {
                        try
                        {
                            await CheckIfFileMovedAsync(e.FullPath, fileInfo);
                        }
                        catch (Exception ex)
                        {
                            _logger?.LogEvent($"[NTFS DETECTION] Error in async move check: {ex.Message}", "FileSystemMoveDetector", LogLevel.Error);
                        }
                    });
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error handling vault file change: {ex.Message}", "FileSystemMoveDetector", LogLevel.Error);
            }
        }

        #endregion

        #region Private Methods

        private void RefreshVaultInventory()
        {
            try
            {
                _vaultFiles.Clear();
                
                if (!Directory.Exists(_vaultPath))
                    return;

                var files = Directory.GetFiles(_vaultPath, "*", SearchOption.AllDirectories);
                foreach (var file in files)
                {
                    try
                    {
                        _vaultFiles.TryAdd(file, new FileInfo(file));
                    }
                    catch (Exception ex)
                    {
                        _logger?.LogEvent($"Error adding file to inventory {file}: {ex.Message}", "FileSystemMoveDetector", LogLevel.Warning);
                    }
                }

                _logger?.LogEvent($"Vault inventory refreshed: {_vaultFiles.Count} files", "FileSystemMoveDetector");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error refreshing vault inventory: {ex.Message}", "FileSystemMoveDetector", LogLevel.Error);
            }
        }

        private void CheckForMissingFiles(object state)
        {
            try
            {
                if (!_isMonitoring)
                    return;

                var missingFiles = new List<string>();

                // Check which tracked files no longer exist
                foreach (var kvp in _vaultFiles.ToList())
                {
                    if (!File.Exists(kvp.Key))
                    {
                        missingFiles.Add(kvp.Key);
                        _vaultFiles.TryRemove(kvp.Key, out _);
                    }
                }

                // Process missing files - they might have been moved
                foreach (var missingFile in missingFiles)
                {
                    _ = Task.Run(() => CheckIfFileMovedAsync(missingFile));
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error checking for missing files: {ex.Message}", "FileSystemMoveDetector", LogLevel.Error);
            }
        }

        private async Task CheckIfFileMovedAsync(string originalPath, FileInfo originalFileInfo = null)
        {
            try
            {
                // Prevent duplicate processing
                lock (_lockObject)
                {
                    if (_pendingMoveOperations.Contains(originalPath))
                        return;
                    _pendingMoveOperations.Add(originalPath);
                }

                try
                {
                    // Increased delay to allow for move operations to complete
                    await Task.Delay(1000);

                    // Check if file exists elsewhere (common move destinations)
                    var fileName = Path.GetFileName(originalPath);
                    var originalFileSize = originalFileInfo?.Length ?? 0L;
                    
                    _logger?.LogEvent($"[MOVE DETECTION] Searching for moved file: {fileName} (Original size: {originalFileSize} bytes)", "FileSystemMoveDetector");
                    
                    var searchLocations = GetEnhancedSearchLocations();
                    
                    // First check exact locations (direct paths)
                    foreach (var location in searchLocations)
                    {
                        try
                        {
                            if (!Directory.Exists(location))
                                continue;

                            var potentialPath = Path.Combine(location, fileName);
                            if (File.Exists(potentialPath))
                            {
                                var fileInfo = new FileInfo(potentialPath);
                                
                                // Enhanced validation using original file info
                                bool isLikelyMatch = IsLikelyMovedFile(originalFileInfo, fileInfo, fileName, originalPath, potentialPath);
                                
                                if (isLikelyMatch)
                                {
                                    _logger?.LogEvent($"[MOVE DETECTION] CONFIRMED file move detected: {originalPath} -> {potentialPath}", "FileSystemMoveDetector");
                                    
                                    // Fire the move detection event
                                    await HandleFileMoveDetectionAsync(originalPath, potentialPath, fileInfo.Length);
                                    
                                    // Remove from tracking after successful detection
                                    _vaultFiles.TryRemove(originalPath, out _);
                                    return;
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            _logger?.LogEvent($"Error checking location {location}: {ex.Message}", "FileSystemMoveDetector", LogLevel.Warning);
                        }
                    }
                    
                    // If not found in direct paths, do a more comprehensive recursive search
                    _logger?.LogEvent($"[MOVE DETECTION] File not found in common locations, performing recursive search for: {fileName}", "FileSystemMoveDetector");
                    var foundPath = await PerformRecursiveSearchAsync(fileName, originalFileInfo);
                    
                    if (!string.IsNullOrEmpty(foundPath))
                    {
                        _logger?.LogEvent($"[MOVE DETECTION] CONFIRMED file move detected via recursive search: {originalPath} -> {foundPath}", "FileSystemMoveDetector");
                        
                        var foundFileInfo = new FileInfo(foundPath);
                        // Fire the move detection event
                        await HandleFileMoveDetectionAsync(originalPath, foundPath, foundFileInfo.Length);
                        
                        // Remove from tracking after successful detection
                        _vaultFiles.TryRemove(originalPath, out _);
                        return;
                    }
                    
                    // If no match found, remove from tracking
                    _logger?.LogEvent($"[MOVE DETECTION] No matching moved file found for: {originalPath}", "FileSystemMoveDetector");
                    _vaultFiles.TryRemove(originalPath, out _);
                }
                finally
                {
                    lock (_lockObject)
                    {
                        _pendingMoveOperations.Remove(originalPath);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error checking if file moved {originalPath}: {ex.Message}", "FileSystemMoveDetector", LogLevel.Error);
            }
        }

        /// <summary>
        /// Enhanced search locations including subfolders for better move detection
        /// </summary>
        private List<string> GetEnhancedSearchLocations()
        {
            var locations = new List<string>();

            try
            {
                // Common user locations
                locations.Add(Environment.GetFolderPath(Environment.SpecialFolder.Desktop));
                locations.Add(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
                locations.Add(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures));
                locations.Add(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos));
                locations.Add(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic));
                locations.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"));
                locations.Add(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

                // Enhanced: Add drive roots AND their subfolders
                var drives = DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed);
                foreach (var drive in drives)
                {
                    var driveRoot = drive.RootDirectory.FullName;
                    locations.Add(driveRoot);
                    
                    try
                    {
                        // Add top-level subfolders of each drive (like D:\Folder1, D:\Folder2, etc.)
                        var topLevelDirs = Directory.GetDirectories(driveRoot)
                            .Where(dir => !IsSystemDirectory(dir))
                            .Take(50) // Limit to prevent performance issues
                            .ToList();
                            
                        foreach (var dir in topLevelDirs)
                        {
                            locations.Add(dir);
                            
                            try
                            {
                                // Add one level of subdirectories for thorough scanning
                                var subDirs = Directory.GetDirectories(dir)
                                    .Where(subDir => !IsSystemDirectory(subDir))
                                    .Take(20) // Limit subdirectories per folder
                                    .ToList();
                                    
                                locations.AddRange(subDirs);
                            }
                            catch
                            {
                                // Skip inaccessible subdirectories
                                continue;
                            }
                        }
                    }
                    catch (Exception driveEx)
                    {
                        _logger?.LogEvent($"Error scanning drive {driveRoot}: {driveEx.Message}", "FileSystemMoveDetector", LogLevel.Warning);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error getting enhanced search locations: {ex.Message}", "FileSystemMoveDetector", LogLevel.Warning);
            }

            var validLocations = locations.Where(l => !string.IsNullOrEmpty(l) && Directory.Exists(l) && !l.StartsWith(_vaultPath, StringComparison.OrdinalIgnoreCase)).Distinct().ToList();
            _logger?.LogEvent($"[MOVE DETECTION] Scanning {validLocations.Count} locations for moved files", "FileSystemMoveDetector");
            
            return validLocations;
        }
        
        /// <summary>
        /// Check if a directory is a system directory that should be skipped
        /// </summary>
        private bool IsSystemDirectory(string path)
        {
            try
            {
                var dirName = Path.GetFileName(path).ToLowerInvariant();
                var systemDirs = new[] { "windows", "program files", "program files (x86)", "programdata", 
                                       "system volume information", "$recycle.bin", "recovery", "perflogs", 
                                       "intel", "amd", "nvidia", "temp", "tmp" };
                                       
                return systemDirs.Any(sysDir => dirName.Contains(sysDir)) || 
                       dirName.StartsWith("$") ||
                       dirName.StartsWith(".");
            }
            catch
            {
                return true; // If we can't check, assume it's a system directory
            }
        }
        
        /// <summary>
        /// Enhanced file validation using original file information
        /// </summary>
        private bool IsLikelyMovedFile(FileInfo originalFileInfo, FileInfo foundFileInfo, string fileName, string originalPath, string foundPath)
        {
            try
            {
                // Basic checks
                var timeSinceCreated = DateTime.Now - foundFileInfo.CreationTime;
                var timeSinceModified = DateTime.Now - foundFileInfo.LastWriteTime;
                var timeSinceAccessed = DateTime.Now - foundFileInfo.LastAccessTime;
                
                var recentTimeThreshold = TimeSpan.FromMinutes(5); // Increased threshold
                bool hasRecentTimestamp = timeSinceCreated < recentTimeThreshold || 
                                        timeSinceModified < recentTimeThreshold ||
                                        timeSinceAccessed < recentTimeThreshold;
                
                if (originalFileInfo != null)
                {
                    // Enhanced validation with original file info
                    bool sizeMatches = foundFileInfo.Length == originalFileInfo.Length;
                    
                    // For exact matches (same size + recent timestamp), we're confident
                    if (sizeMatches && hasRecentTimestamp)
                    {
                        _logger?.LogEvent($"[MOVE DETECTION] Strong match: {fileName} - Size: {foundFileInfo.Length} bytes, Recent: {hasRecentTimestamp}", "FileSystemMoveDetector");
                        return true;
                    }
                    
                    // For size mismatch but recent timestamp, still possible but log warning
                    if (!sizeMatches && hasRecentTimestamp)
                    {
                        _logger?.LogEvent($"[MOVE DETECTION] Weak match: {fileName} - Size mismatch (Original: {originalFileInfo.Length}, Found: {foundFileInfo.Length}) but recent timestamp", "FileSystemMoveDetector");
                        return true; // Still consider it a match
                    }
                    
                    _logger?.LogEvent($"[MOVE DETECTION] No match: {fileName} - Size: Original={originalFileInfo.Length}, Found={foundFileInfo.Length}, TimeSince: C={timeSinceCreated.TotalMinutes:F1}m, M={timeSinceModified.TotalMinutes:F1}m, A={timeSinceAccessed.TotalMinutes:F1}m", "FileSystemMoveDetector");
                    return false;
                }
                else
                {
                    // Fallback to timestamp-only validation when original file info is not available
                    if (hasRecentTimestamp)
                    {
                        _logger?.LogEvent($"[MOVE DETECTION] Timestamp-only match: {fileName} - Recent activity detected", "FileSystemMoveDetector");
                        return true;
                    }
                    
                    _logger?.LogEvent($"[MOVE DETECTION] No timestamp match: {fileName} - TimeSince: C={timeSinceCreated.TotalMinutes:F1}m, M={timeSinceModified.TotalMinutes:F1}m, A={timeSinceAccessed.TotalMinutes:F1}m", "FileSystemMoveDetector");
                    return false;
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error validating moved file {fileName}: {ex.Message}", "FileSystemMoveDetector", LogLevel.Warning);
                return false;
            }
        }
        
        private List<string> GetSearchLocations()
        {
            var locations = new List<string>();

            try
            {
                // Common user locations
                locations.Add(Environment.GetFolderPath(Environment.SpecialFolder.Desktop));
                locations.Add(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
                locations.Add(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures));
                locations.Add(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos));
                locations.Add(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic));
                locations.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"));
                locations.Add(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

                // Add drive roots
                var drives = DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed);
                foreach (var drive in drives)
                {
                    locations.Add(drive.RootDirectory.FullName);
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error getting search locations: {ex.Message}", "FileSystemMoveDetector", LogLevel.Warning);
            }

            return locations.Where(l => !string.IsNullOrEmpty(l) && Directory.Exists(l)).ToList();
        }
        
        /// <summary>
        /// Perform a recursive search for the moved file in key locations
        /// </summary>
        private async Task<string> PerformRecursiveSearchAsync(string fileName, FileInfo originalFileInfo)
        {
            try
            {
                // Search key user directories recursively (with depth limits)
                var keySearchPaths = new[] 
                {
                    Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
                    Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")
                };
                
                foreach (var searchPath in keySearchPaths)
                {
                    if (!Directory.Exists(searchPath))
                        continue;
                        
                    var foundFile = await SearchDirectoryRecursivelyAsync(searchPath, fileName, originalFileInfo, maxDepth: 3);
                    if (!string.IsNullOrEmpty(foundFile))
                    {
                        return foundFile;
                    }
                }
                
                return string.Empty;
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error in recursive search: {ex.Message}", "FileSystemMoveDetector", LogLevel.Warning);
                return string.Empty;
            }
        }
        
        /// <summary>
        /// Search a directory recursively for a file with the given name
        /// </summary>
        private async Task<string> SearchDirectoryRecursivelyAsync(string directoryPath, string fileName, FileInfo originalFileInfo, int maxDepth, int currentDepth = 0)
        {
            try
            {
                if (currentDepth > maxDepth)
                    return string.Empty;
                    
                // Check current directory
                var potentialPath = Path.Combine(directoryPath, fileName);
                if (File.Exists(potentialPath))
                {
                    var fileInfo = new FileInfo(potentialPath);
                    if (IsLikelyMovedFile(originalFileInfo, fileInfo, fileName, string.Empty, potentialPath))
                    {
                        return potentialPath;
                    }
                }
                
                // Search subdirectories
                var subdirectories = Directory.GetDirectories(directoryPath)
                    .Where(dir => !IsSystemDirectory(dir))
                    .Take(10); // Limit to prevent performance issues
                    
                foreach (var subdir in subdirectories)
                {
                    try
                    {
                        var found = await SearchDirectoryRecursivelyAsync(subdir, fileName, originalFileInfo, maxDepth, currentDepth + 1);
                        if (!string.IsNullOrEmpty(found))
                        {
                            return found;
                        }
                    }
                    catch
                    {
                        // Skip inaccessible directories
                        continue;
                    }
                }
                
                return string.Empty;
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error searching directory {directoryPath}: {ex.Message}", "FileSystemMoveDetector", LogLevel.Warning);
                return string.Empty;
            }
        }

        private async Task HandleFileMoveDetectionAsync(string sourcePath, string destinationPath, long fileSize)
        {
            try
            {
                // Get current process information (this will be the Explorer process for drag/drop)
                var currentProcess = Process.GetCurrentProcess();
                string processName = "explorer"; // Drag and drop is usually handled by explorer

                // Try to find the actual process responsible
                try
                {
                    var processes = Process.GetProcessesByName("explorer");
                    if (processes.Length > 0)
                    {
                        currentProcess = processes[0];
                        processName = currentProcess.ProcessName;
                    }
                }
                catch { }

                var eventArgs = new FileMoveInterceptionEventArgs(sourcePath, destinationPath, processName, currentProcess.Id, fileSize);

                // Show authorization dialog on UI thread
                if (Application.Current != null)
                {
                    await Application.Current.Dispatcher.InvokeAsync(() =>
                    {
                        try
                        {
                            var result = UnauthorizedFileMoveDialog.ShowDialog(
                                sourcePath, 
                                destinationPath, 
                                processName, 
                                fileSize,
                                Application.Current.MainWindow);

                            eventArgs.IsAuthorized = result == UnauthorizedFileMoveResult.Authorize;

                            // Handle the user's decision
                            if (result == UnauthorizedFileMoveResult.Deny)
                            {
                                // Try to restore the file to the vault
                                TryRestoreFile(sourcePath, destinationPath);
                            }

                            // Raise the event
                            FileMoveDetected?.Invoke(this, eventArgs);

                            _logger?.LogEvent($"File move {(eventArgs.IsAuthorized ? "authorized" : "denied")}: {sourcePath} -> {destinationPath}", 
                                "FileSystemMoveDetector");
                        }
                        catch (Exception ex)
                        {
                            _logger?.LogEvent($"Error showing move authorization dialog: {ex.Message}", "FileSystemMoveDetector", LogLevel.Error);
                        }
                    });
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error handling file move detection: {ex.Message}", "FileSystemMoveDetector", LogLevel.Error);
            }
        }

        private void TryRestoreFile(string originalPath, string currentPath)
        {
            try
            {
                if (File.Exists(currentPath) && !File.Exists(originalPath))
                {
                    // Ensure the original directory exists
                    var originalDir = Path.GetDirectoryName(originalPath);
                    if (!Directory.Exists(originalDir))
                    {
                        Directory.CreateDirectory(originalDir);
                    }

                    // Move the file back
                    File.Move(currentPath, originalPath);
                    
                    // Re-add to our tracking
                    _vaultFiles.TryAdd(originalPath, new FileInfo(originalPath));
                    
                    _logger?.LogEvent($"File restored to vault: {originalPath}", "FileSystemMoveDetector");
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error restoring file {originalPath}: {ex.Message}", "FileSystemMoveDetector", LogLevel.Error);
            }
        }

        #endregion

        #region IDisposable Implementation

        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        protected virtual void Dispose(bool disposing)
        {
            if (!_disposed)
            {
                if (disposing)
                {
                    StopMonitoring();
                    _vaultWatcher?.Dispose();
                    _checkTimer?.Dispose();
                    _vaultFiles.Clear();
                    
                    lock (_lockObject)
                    {
                        _pendingMoveOperations.Clear();
                    }
                }
                _disposed = true;
            }
        }

        #endregion
    }
}
