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
    /// Arguments for file operation events (unified for MainWindow compatibility)
    /// </summary>
    public class FileOperationEventArgs : EventArgs
    {
        public string SourcePath { get; set; }
        public string DestinationPath { get; set; }
        public string ProcessName { get; set; }
        public int ProcessId { get; set; }
        public long FileSize { get; set; }
        public bool IsAuthorized { get; set; }
        
        public FileOperationEventArgs(string sourcePath, string destinationPath, string processName, 
            int processId, long fileSize)
        {
            SourcePath = sourcePath;
            DestinationPath = destinationPath;
            ProcessName = processName;
            ProcessId = processId;
            FileSize = fileSize;
            IsAuthorized = false;
        }
        
        // Constructor for delete operations (no destination)
        public FileOperationEventArgs(string sourcePath, string processName, int processId)
        {
            SourcePath = sourcePath;
            DestinationPath = string.Empty;
            ProcessName = processName;
            ProcessId = processId;
            FileSize = 0;
            IsAuthorized = false;
        }
    }

    /// <summary>
    /// File restoration event arguments (for MainWindow compatibility)
    /// </summary>
    public class FileRestorationEventArgs : EventArgs
    {
        public string FilePath { get; set; }
        public string RestoreReason { get; set; }
        public DateTime RestoreTime { get; set; }
        public bool Success { get; set; }
        public string Error { get; set; }
    }

    /// <summary>
    /// Unified file system operation detector for both moves and deletions
    /// This detects file moves, drag and drop operations, and genuine deletions
    /// Uses intelligent analysis to determine if a missing file was moved or deleted
    /// </summary>
    public class FileSystemOperationDetector : IDisposable
    {
        #region Private Fields

        private readonly string _vaultPath;
        private readonly Logger _logger;
        private readonly GitLikeBackupManager _backupManager;
        private FileSystemWatcher _vaultWatcher;
        private bool _disposed = false;
        private bool _isMonitoring = false;
        private readonly object _lockObject = new object();
        private readonly SemaphoreSlim _semaphore = new SemaphoreSlim(1, 1);
        
        // Track vault files and their states
        private readonly ConcurrentDictionary<string, FileInfo> _vaultFiles = new ConcurrentDictionary<string, FileInfo>();
        private readonly HashSet<string> _pendingOperations = new HashSet<string>();
        private readonly ConcurrentDictionary<string, DateTime> _recentOperations = new ConcurrentDictionary<string, DateTime>();
        private readonly ConcurrentQueue<string> _pendingCommitFiles = new ConcurrentQueue<string>();
        private Timer _checkTimer;
        private Timer _periodicCommitTimer;
        
        // Real-time backup system
        private readonly HashSet<string> _pendingBackupFiles = new HashSet<string>();
        private readonly object _pendingBackupLock = new object();
        private Timer _backupCommitTimer;
        private readonly TimeSpan _backupWindow = TimeSpan.FromSeconds(5); // 5-second batching window

        #endregion

        #region Events

        /// <summary>
        /// Raised when a file move operation from the vault is detected (MainWindow compatible)
        /// </summary>
        public event EventHandler<FileOperationEventArgs> MoveOperationDetected;

        /// <summary>
        /// Raised when a file deletion is detected (MainWindow compatible)
        /// </summary>
        public event EventHandler<FileOperationEventArgs> DeleteOperationDetected;

        /// <summary>
        /// Raised when a file is restored (MainWindow compatible)
        /// </summary>
        public event EventHandler<FileRestorationEventArgs> FileRestored;

        /// <summary>
        /// Raised when a file delete attempt occurs
        /// </summary>
        public event EventHandler<FileDeleteAttemptEventArgs> FileDeleteAttempted;

        /// <summary>
        /// Raised when a backup is created
        /// </summary>
        public event EventHandler<BackupEventArgs> BackupCreated;

        /// <summary>
        /// Raised when a backup is restored
        /// </summary>
        public event EventHandler<BackupEventArgs> BackupRestored;

        #endregion

        #region Constructor

        /// <summary>
        /// Initialize the unified file system operation detector
        /// </summary>
        /// <param name="vaultPath">Path to the vault directory</param>
        /// <param name="logger">Logger instance</param>
        public FileSystemOperationDetector(string vaultPath, Logger logger)
        {
            _vaultPath = vaultPath ?? throw new ArgumentNullException(nameof(vaultPath));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            
            // Initialize backup manager
            _backupManager = new GitLikeBackupManager(vaultPath, logger);
            _backupManager.ProgressReported += OnBackupProgress;
            _backupManager.CommitCreated += OnCommitCreated;
            
            InitializeWatcher();
            InitializeBackupTimer();
        }

        #endregion

        #region Initialization

        private void InitializeWatcher()
        {
            try
            {
                if (!Directory.Exists(_vaultPath))
                {
                    _logger?.LogEvent($"Vault path does not exist: {_vaultPath}", "FileSystemOperationDetector", LogLevel.Warning);
                    return;
                }

                _vaultWatcher = new FileSystemWatcher(_vaultPath)
                {
                    IncludeSubdirectories = true,
                    EnableRaisingEvents = false,
                    // Enhanced NotifyFilter to catch more file operations
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | 
                                  NotifyFilters.LastWrite | NotifyFilters.Size | 
                                  NotifyFilters.Attributes | NotifyFilters.Security
                };

                // Subscribe to events
                _vaultWatcher.Deleted += OnVaultFileDeleted;
                _vaultWatcher.Renamed += OnVaultFileRenamed;
                _vaultWatcher.Created += OnVaultFileCreated;
                _vaultWatcher.Changed += OnVaultFileChanged; // Add file change detection for backup

                _logger?.LogEvent("Unified file system operation detector initialized", "FileSystemOperationDetector");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error initializing file system watcher: {ex.Message}", "FileSystemOperationDetector", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Initialize backup commit timer for real-time backup commits
        /// </summary>
        private void InitializeBackupTimer()
        {
            try
            {
                _backupCommitTimer = new Timer(OnBackupCommitTimer, null, Timeout.Infinite, Timeout.Infinite);
                _logger?.LogEvent("Backup commit timer initialized", "FileSystemOperationDetector");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error initializing backup timer: {ex.Message}", "FileSystemOperationDetector", LogLevel.Error);
            }
        }

        #endregion

        #region Public Properties
        
        /// <summary>
        /// Gets the GitLikeBackupManager instance used by this detector
        /// This allows other components to share the same backup manager instance
        /// </summary>
        public GitLikeBackupManager BackupManager => _backupManager;
        
        #endregion

        #region Public Methods

        /// <summary>
        /// Start monitoring for file operations
        /// </summary>
        public async Task<bool> StartMonitoringAsync()
        {
            return await StartMonitoringAsync(null);
        }
        
        /// <summary>
        /// Start monitoring for file operations with progress callback
        /// </summary>
        /// <param name="progressCallback">Optional progress callback for reporting backup initialization progress</param>
        public async Task<bool> StartMonitoringAsync(Action<int, string> progressCallback)
        {
            if (string.IsNullOrEmpty(_vaultPath) || !Directory.Exists(_vaultPath))
            {
                _logger?.LogEvent("Cannot start monitoring - vault path is invalid", "FileSystemOperationDetector", LogLevel.Warning);
                return false;
            }

            await _semaphore.WaitAsync();
            try
            {
                if (_isMonitoring)
                {
                    return true;
                }

                try
                {
                    // Report progress: Starting backup initialization
                    progressCallback?.Invoke(10, "Initializing backup system...");
                    
                    // Create initial backup commit
                    _logger?.LogEvent("Creating initial backup commit", "FileSystemOperationDetector");
                    var initialCommit = await _backupManager.CreateCommitAsync("Initial vault backup");
                    
                    if (string.IsNullOrEmpty(initialCommit))
                    {
                        _logger?.LogEvent("Failed to create initial backup commit", "FileSystemOperationDetector", LogLevel.Error);
                        return false;
                    }

                    // Report progress: Backup created
                    progressCallback?.Invoke(50, "Backup system initialized");

                    lock (_lockObject)
                    {
                        // Report progress: Building file inventory
                        progressCallback?.Invoke(70, "Building file inventory...");
                        
                        // Build initial file inventory
                        RefreshVaultInventory();

                        // Report progress: Starting watchers
                        progressCallback?.Invoke(90, "Starting file system monitoring...");

                        // Start file system watcher
                        if (_vaultWatcher != null)
                        {
                            _vaultWatcher.EnableRaisingEvents = true;
                        }

                        // Start periodic check for missing files (faster detection)
                        _checkTimer = new Timer(CheckForMissingFiles, null, TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(1));
                        
                        // Start periodic commit timer (every 5 minutes for incremental backups)
                        _periodicCommitTimer = new Timer(CreatePeriodicCommit, null, 
                                                       TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5));

                        _isMonitoring = true;
                    }

                    // Report progress: Complete
                    progressCallback?.Invoke(100, "File system operation monitoring started successfully");
                    
                    _logger?.LogEvent("File system operation monitoring started", "FileSystemOperationDetector");
                    return true;
                }
                catch (Exception ex)
                {
                    _logger?.LogEvent($"Failed to start monitoring: {ex.Message}", "FileSystemOperationDetector", LogLevel.Error);
                    progressCallback?.Invoke(0, $"Error: {ex.Message}");
                    return false;
                }
            }
            finally
            {
                _semaphore.Release();
            }
        }

        /// <summary>
        /// Stop monitoring for file operations
        /// </summary>
        public void StopMonitoring()
        {
            _semaphore.Wait();
            try
            {
                if (!_isMonitoring)
                {
                    return;
                }

                try
                {
                    lock (_lockObject)
                    {
                        // Stop file system watcher
                        if (_vaultWatcher != null)
                        {
                            _vaultWatcher.EnableRaisingEvents = false;
                        }

                        // Stop timers
                        _checkTimer?.Change(Timeout.Infinite, Timeout.Infinite);
                        _checkTimer?.Dispose();
                        _checkTimer = null;

                        _periodicCommitTimer?.Change(Timeout.Infinite, Timeout.Infinite);
                        _periodicCommitTimer?.Dispose();
                        _periodicCommitTimer = null;
                        
                        _backupCommitTimer?.Change(Timeout.Infinite, Timeout.Infinite);
                        _backupCommitTimer?.Dispose();
                        _backupCommitTimer = null;

                        _isMonitoring = false;
                    }
                    
                    _logger?.LogEvent("File system operation monitoring stopped", "FileSystemOperationDetector");
                }
                catch (Exception ex)
                {
                    _logger?.LogEvent($"Error stopping monitoring: {ex.Message}", "FileSystemOperationDetector", LogLevel.Error);
                }
            }
            finally
            {
                _semaphore.Release();
            }
        }

        /// <summary>
        /// Start protection with progress callback (compatibility method)
        /// </summary>
        public async Task<bool> StartProtectionAsync(Action<int, string> progressCallback)
        {
            return await StartMonitoringAsync();
        }

        /// <summary>
        /// Stop protection (compatibility method)
        /// </summary>
        public void StopProtection()
        {
            StopMonitoring();
        }

        /// <summary>
        /// Get backup statistics
        /// </summary>
        public BackupStatistics GetBackupStatistics()
        {
            return _backupManager?.GetBackupStatistics() ?? new BackupStatistics();
        }

        /// <summary>
        /// Clear backup data and reinitialize (used when vault changes)
        /// </summary>
        public async Task ClearAndReinitializeAsync(string newVaultPath)
        {
            try
            {
                StopMonitoring();
                
                await _backupManager.ClearBackupAsync();
                
                _logger?.LogEvent($"Vault changed to: {newVaultPath}", "FileSystemOperationDetector");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error clearing and reinitializing: {ex.Message}", "FileSystemOperationDetector", LogLevel.Error);
            }
        }

        #endregion

        #region Event Handlers

        private void OnVaultFileDeleted(object sender, FileSystemEventArgs e)
        {
            try
            {
                _logger?.LogEvent($"[OPERATION DETECTION] Vault file deleted: {e.FullPath}", "FileSystemOperationDetector");
                
                // Store the file info before it's removed for later validation
                _vaultFiles.TryGetValue(e.FullPath, out var fileInfo);
                
                // Check if this is a move or delete operation
                _logger?.LogEvent($"[OPERATION DETECTION] Starting analysis for: {e.FullPath}", "FileSystemOperationDetector");
                _ = Task.Run(async () => 
                {
                    try
                    {
                        await AnalyzeFileOperationAsync(e.FullPath, fileInfo);
                    }
                    catch (Exception ex)
                    {
                        _logger?.LogEvent($"[OPERATION DETECTION] Error in async operation analysis: {ex.Message}", "FileSystemOperationDetector", LogLevel.Error);
                    }
                });
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error handling vault file deletion: {ex.Message}", "FileSystemOperationDetector", LogLevel.Error);
            }
        }

        private void OnVaultFileRenamed(object sender, RenamedEventArgs e)
        {
            try
            {
                _logger?.LogEvent($"Vault file renamed: {e.OldFullPath} -> {e.FullPath}", "FileSystemOperationDetector");
                
                // Update our tracking
                if (_vaultFiles.TryRemove(e.OldFullPath, out var oldFileInfo))
                {
                    if (File.Exists(e.FullPath))
                    {
                        _vaultFiles.TryAdd(e.FullPath, new FileInfo(e.FullPath));
                        
                        // Trigger backup for renamed files
                        TriggerBackupForFile(e.FullPath, "Renamed");
                    }
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error handling vault file rename: {ex.Message}", "FileSystemOperationDetector", LogLevel.Error);
            }
        }

        private void OnVaultFileCreated(object sender, FileSystemEventArgs e)
        {
            try
            {
                if (File.Exists(e.FullPath))
                {
                    _vaultFiles.TryAdd(e.FullPath, new FileInfo(e.FullPath));
                    _logger?.LogEvent($"Vault file created: {e.FullPath}", "FileSystemOperationDetector");
                    
                    // Trigger backup for newly created files
                    TriggerBackupForFile(e.FullPath, "Created");
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error handling vault file creation: {ex.Message}", "FileSystemOperationDetector", LogLevel.Error);
            }
        }
        
        private void OnVaultFileChanged(object sender, FileSystemEventArgs e)
        {
            try
            {
                if (File.Exists(e.FullPath))
                {
                    // Update vault files tracking
                    _vaultFiles.AddOrUpdate(e.FullPath, new FileInfo(e.FullPath), (key, oldValue) => new FileInfo(e.FullPath));
                    _logger?.LogEvent($"Vault file changed: {e.FullPath}", "FileSystemOperationDetector");
                    
                    // Trigger backup for modified files
                    TriggerBackupForFile(e.FullPath, "Changed");
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error handling vault file change: {ex.Message}", "FileSystemOperationDetector", LogLevel.Error);
            }
        }

        /// <summary>
        /// Handle backup progress events
        /// </summary>
        private void OnBackupProgress(object sender, BackupProgressEventArgs e)
        {
            _logger?.LogEvent($"Backup progress: {e.ProgressPercentage}% - {e.CurrentOperation}", "FileSystemOperationDetector");
        }

        /// <summary>
        /// Handle backup commit created events
        /// </summary>
        private void OnCommitCreated(object sender, BackupCommitEventArgs e)
        {
            _logger?.LogEvent($"Backup commit created: {e.CommitId} with {e.FileCount} files", "FileSystemOperationDetector");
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
                        _logger?.LogEvent($"Error adding file to inventory {file}: {ex.Message}", "FileSystemOperationDetector", LogLevel.Warning);
                    }
                }

                _logger?.LogEvent($"Vault inventory refreshed: {_vaultFiles.Count} files", "FileSystemOperationDetector");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error refreshing vault inventory: {ex.Message}", "FileSystemOperationDetector", LogLevel.Error);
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

                // Process missing files - determine if they were moved or deleted
                foreach (var missingFile in missingFiles)
                {
                    _ = Task.Run(() => AnalyzeFileOperationAsync(missingFile));
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error checking for missing files: {ex.Message}", "FileSystemOperationDetector", LogLevel.Error);
            }
        }

        /// <summary>
        /// Analyze whether a file operation is a move or delete
        /// </summary>
        private async Task AnalyzeFileOperationAsync(string originalPath, FileInfo originalFileInfo = null)
        {
            try
            {
                // Prevent duplicate processing
                lock (_lockObject)
                {
                    if (_pendingOperations.Contains(originalPath))
                        return;
                    _pendingOperations.Add(originalPath);
                }

                try
                {
                    // REMOVED: No longer skip repeated operations to ensure every attempt is detected
                    // Each delete/move attempt should be treated as a fresh attempt that needs authorization
                    _logger?.LogEvent($"[OPERATION ANALYSIS] Processing operation for: {originalPath}", "FileSystemOperationDetector");

                    // Give some time for move operations to complete (reduced for faster detection)
                    await Task.Delay(800);

                    // Search for the file to determine if it was moved
                    var fileName = Path.GetFileName(originalPath);
                    var originalFileSize = originalFileInfo?.Length ?? 0L;
                    
                    _logger?.LogEvent($"[OPERATION ANALYSIS] Analyzing operation for: {fileName} (Original size: {originalFileSize} bytes)", "FileSystemOperationDetector");
                    
                    // First check common locations quickly
                    var searchLocations = GetSearchLocations();
                    string foundPath = null;
                    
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
                                
                                if (IsLikelyMovedFile(originalFileInfo, fileInfo, fileName))
                                {
                                    foundPath = potentialPath;
                                    break;
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            _logger?.LogEvent($"Error checking location {location}: {ex.Message}", "FileSystemOperationDetector", LogLevel.Warning);
                        }
                    }

                    // If not found in common locations, do a more thorough search
                    if (string.IsNullOrEmpty(foundPath))
                    {
                        _logger?.LogEvent($"[OPERATION ANALYSIS] Performing recursive search for: {fileName}", "FileSystemOperationDetector");
                        foundPath = await PerformRecursiveSearchAsync(fileName, originalFileInfo);
                    }

                    // Update recent operations
                    _recentOperations[originalPath] = DateTime.Now;

                    // Clean up old entries (older than 30 seconds)
                    CleanupRecentOperations();

                    if (!string.IsNullOrEmpty(foundPath))
                    {
                        // File was moved
                        _logger?.LogEvent($"[OPERATION ANALYSIS] MOVE DETECTED: {originalPath} -> {foundPath}", "FileSystemOperationDetector");
                        await HandleFileMoveDetectionAsync(originalPath, foundPath, new FileInfo(foundPath).Length);
                    }
                    else
                    {
                        // File was deleted
                        _logger?.LogEvent($"[OPERATION ANALYSIS] DELETE DETECTED: {originalPath}", "FileSystemOperationDetector");
                        await HandleFileDeletionAsync(originalPath);
                    }
                }
                finally
                {
                    lock (_lockObject)
                    {
                        _pendingOperations.Remove(originalPath);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error analyzing file operation {originalPath}: {ex.Message}", "FileSystemOperationDetector", LogLevel.Error);
            }
        }

        /// <summary>
        /// Handle a detected file move
        /// </summary>
        private async Task HandleFileMoveDetectionAsync(string sourcePath, string destinationPath, long fileSize)
        {
            try
            {
                var processName = GetCurrentProcessName();
                var eventArgs = new FileOperationEventArgs(sourcePath, destinationPath, processName, 0, fileSize);

                // Show move authorization dialog on UI thread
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
                                
                                // Remove from recent operations to allow immediate re-detection
                                _recentOperations.TryRemove(sourcePath, out _);
                                _logger?.LogEvent($"File restored and removed from recent operations: {sourcePath}", "FileSystemOperationDetector");
                            }

                            // Raise the event (MainWindow compatible)
                            MoveOperationDetected?.Invoke(this, eventArgs);

                            _logger?.LogEvent($"File move {(eventArgs.IsAuthorized ? "authorized" : "denied")}: {sourcePath} -> {destinationPath}", 
                                "FileSystemOperationDetector");
                        }
                        catch (Exception ex)
                        {
                            _logger?.LogEvent($"Error showing move authorization dialog: {ex.Message}", "FileSystemOperationDetector", LogLevel.Error);
                        }
                    });
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error handling file move detection: {ex.Message}", "FileSystemOperationDetector", LogLevel.Error);
            }
        }

        /// <summary>
        /// Handle a detected file deletion
        /// </summary>
        private async Task HandleFileDeletionAsync(string filePath)
        {
            try
            {
                var processName = GetCurrentProcessName();

                // Fire unified delete operation event (MainWindow compatible)
                var eventArgs = new FileOperationEventArgs(filePath, processName, 0);

                DeleteOperationDetected?.Invoke(this, eventArgs);

                // Also fire the FileDeleteAttempted event for MainWindow compatibility
                var deleteAttemptArgs = new FileDeleteAttemptEventArgs
                {
                    FilePath = filePath,
                    ProcessName = processName,
                    Action = "Delete Blocked",
                    Timestamp = DateTime.Now
                };

                FileDeleteAttempted?.Invoke(this, deleteAttemptArgs);

                // Show delete authorization dialog on UI thread
                if (Application.Current != null)
                {
                    await Application.Current.Dispatcher.InvokeAsync(async () =>
                    {
                        var result = UnauthorizedFileDeleteDialog.ShowAuthorizationDialog(
                            filePath, processName, "File Deletion", Application.Current.MainWindow);

                        if (result == FileDeleteAuthorizationResult.Deny)
                        {
                            // Restore the deleted file
                            await RestoreDeletedFileAsync(filePath);
                            
                            // Remove from recent operations to allow immediate re-detection
                            _recentOperations.TryRemove(filePath, out _);
                            _logger?.LogEvent($"File restored and removed from recent operations: {filePath}", "FileSystemOperationDetector");
                        }
                        else
                        {
                            // User authorized the deletion - log it
                            _logger?.LogEvent($"File deletion authorized: {filePath}", "FileSystemOperationDetector");
                            
                            // Queue for next periodic commit to update backup
                            _pendingCommitFiles.Enqueue(filePath);
                        }
                    });
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error handling file deletion {filePath}: {ex.Message}", "FileSystemOperationDetector", LogLevel.Error);
            }
        }

        /// <summary>
        /// Restore a deleted file from backup
        /// </summary>
        private async Task<bool> RestoreDeletedFileAsync(string filePath)
        {
            try
            {
                var restored = await _backupManager.RestoreFileAsync(filePath, filePath);
                
                if (restored)
                {
                    _logger?.LogEvent($"File restored from backup: {filePath}", "FileSystemOperationDetector");
                    
                    FileRestored?.Invoke(this, new FileRestorationEventArgs
                    {
                        FilePath = filePath,
                        RestoreTime = DateTime.Now,
                        Success = true,
                        RestoreReason = "File deletion blocked by user"
                    });
                    
                    return true;
                }
                else
                {
                    _logger?.LogEvent($"Failed to restore file from backup: {filePath}", "FileSystemOperationDetector", LogLevel.Warning);
                    
                    FileRestored?.Invoke(this, new FileRestorationEventArgs
                    {
                        FilePath = filePath,
                        RestoreTime = DateTime.Now,
                        Success = false,
                        Error = "File not found in backup",
                        RestoreReason = "File deletion blocked by user"
                    });
                    
                    return false;
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error restoring file {filePath}: {ex.Message}", "FileSystemOperationDetector", LogLevel.Error);
                
                FileRestored?.Invoke(this, new FileRestorationEventArgs
                {
                    FilePath = filePath,
                    RestoreTime = DateTime.Now,
                    Success = false,
                    Error = ex.Message,
                    RestoreReason = "File deletion blocked by user"
                });
                
                return false;
            }
        }

        /// <summary>
        /// Get common search locations for moved files
        /// </summary>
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

                // Add drive roots and their top-level directories
                var drives = DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed);
                foreach (var drive in drives)
                {
                    var driveRoot = drive.RootDirectory.FullName;
                    locations.Add(driveRoot);
                    
                    try
                    {
                        var topLevelDirs = Directory.GetDirectories(driveRoot)
                            .Where(dir => !IsSystemDirectory(dir))
                            .Take(20)
                            .ToList();
                            
                        locations.AddRange(topLevelDirs);
                    }
                    catch (Exception ex)
                    {
                        _logger?.LogEvent($"Error scanning drive {driveRoot}: {ex.Message}", "FileSystemOperationDetector", LogLevel.Warning);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error getting search locations: {ex.Message}", "FileSystemOperationDetector", LogLevel.Warning);
            }

            return locations.Where(l => !string.IsNullOrEmpty(l) && Directory.Exists(l) && !l.StartsWith(_vaultPath, StringComparison.OrdinalIgnoreCase)).Distinct().ToList();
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
                _logger?.LogEvent($"Error in recursive search: {ex.Message}", "FileSystemOperationDetector", LogLevel.Warning);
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
                    if (IsLikelyMovedFile(originalFileInfo, fileInfo, fileName))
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
                _logger?.LogEvent($"Error searching directory {directoryPath}: {ex.Message}", "FileSystemOperationDetector", LogLevel.Warning);
                return string.Empty;
            }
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
        private bool IsLikelyMovedFile(FileInfo originalFileInfo, FileInfo foundFileInfo, string fileName)
        {
            try
            {
                // Basic checks
                var timeSinceCreated = DateTime.Now - foundFileInfo.CreationTime;
                var timeSinceModified = DateTime.Now - foundFileInfo.LastWriteTime;
                var timeSinceAccessed = DateTime.Now - foundFileInfo.LastAccessTime;
                
                var recentTimeThreshold = TimeSpan.FromMinutes(5);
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
                        _logger?.LogEvent($"[OPERATION ANALYSIS] Strong match: {fileName} - Size: {foundFileInfo.Length} bytes, Recent: {hasRecentTimestamp}", "FileSystemOperationDetector");
                        return true;
                    }
                    
                    // For size mismatch but recent timestamp, still possible
                    if (!sizeMatches && hasRecentTimestamp)
                    {
                        _logger?.LogEvent($"[OPERATION ANALYSIS] Weak match: {fileName} - Size mismatch (Original: {originalFileInfo.Length}, Found: {foundFileInfo.Length}) but recent timestamp", "FileSystemOperationDetector");
                        return true;
                    }
                    
                    return false;
                }
                else
                {
                    // Fallback to timestamp-only validation when original file info is not available
                    return hasRecentTimestamp;
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error validating moved file {fileName}: {ex.Message}", "FileSystemOperationDetector", LogLevel.Warning);
                return false;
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
                    
                    _logger?.LogEvent($"File restored to vault: {originalPath}", "FileSystemOperationDetector");
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error restoring file {originalPath}: {ex.Message}", "FileSystemOperationDetector", LogLevel.Error);
            }
        }

        private string GetCurrentProcessName()
        {
            try
            {
                // Try to get Explorer process as it's usually responsible for file operations
                var processes = Process.GetProcessesByName("explorer");
                if (processes.Length > 0)
                {
                    return processes[0].ProcessName;
                }
            }
            catch { }

            return "Unknown Process";
        }

        private void CleanupRecentOperations()
        {
            var cutoffTime = DateTime.Now.AddSeconds(-30);
            var keysToRemove = new List<string>();

            foreach (var kvp in _recentOperations)
            {
                if (kvp.Value < cutoffTime)
                {
                    keysToRemove.Add(kvp.Key);
                }
            }

            foreach (var key in keysToRemove)
            {
                _recentOperations.TryRemove(key, out _);
            }
        }

        /// <summary>
        /// Create periodic backup commits for incremental backups
        /// </summary>
        private async void CreatePeriodicCommit(object state)
        {
            try
            {
                if (!_isMonitoring || !Directory.Exists(_vaultPath))
                {
                    return;
                }

                // Create incremental commit
                var commitId = await _backupManager.CreateCommitAsync("Periodic incremental backup");
                
                if (!string.IsNullOrEmpty(commitId))
                {
                    _logger?.LogEvent("Periodic backup commit created", "FileSystemOperationDetector");
                    
                    // Clear pending commit files
                    while (_pendingCommitFiles.TryDequeue(out _)) { }
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error creating periodic commit: {ex.Message}", "FileSystemOperationDetector", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Trigger backup for a specific file event
        /// </summary>
        private void TriggerBackupForFile(string filePath, string eventType)
        {
            try
            {
                // Skip temporary files and system files
                var fileName = Path.GetFileName(filePath);
                if (IsTemporaryOrSystemFile(fileName))
                    return;
                
                _logger?.LogEvent($"File {eventType.ToLower()} detected for backup: {fileName}", "FileSystemOperationDetector");
                
                lock (_pendingBackupLock)
                {
                    _pendingBackupFiles.Add(filePath);
                }
                
                // Start or restart the backup timer
                _backupCommitTimer?.Change((int)_backupWindow.TotalMilliseconds, Timeout.Infinite);
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error triggering backup for file {filePath}: {ex.Message}", "FileSystemOperationDetector", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Handle backup commit timer event
        /// </summary>
        private async void OnBackupCommitTimer(object state)
        {
            var pendingFiles = new List<string>();
            
            lock (_pendingBackupLock)
            {
                if (_pendingBackupFiles.Count > 0)
                {
                    pendingFiles.AddRange(_pendingBackupFiles);
                    _pendingBackupFiles.Clear();
                }
            }
            
            if (pendingFiles.Count > 0)
            {
                try
                {
                    var fileNames = string.Join(", ", pendingFiles.Select(Path.GetFileName).Take(3));
                    if (pendingFiles.Count > 3)
                        fileNames += $" and {pendingFiles.Count - 3} more";
                        
                    var message = $"Auto-backup: {fileNames}";
                    var commitId = await _backupManager.CreateCommitAsync(message);
                    
                    if (!string.IsNullOrEmpty(commitId))
                    {
                        _logger?.LogEvent($"Real-time backup commit created: {commitId} for {pendingFiles.Count} files", "FileSystemOperationDetector");
                    }
                }
                catch (Exception ex)
                {
                    _logger?.LogEvent($"Error creating real-time backup commit: {ex.Message}", "FileSystemOperationDetector", LogLevel.Error);
                }
            }
        }
        
        /// <summary>
        /// Check if a file is a temporary or system file that should be ignored
        /// </summary>
        private static bool IsTemporaryOrSystemFile(string fileName)
        {
            if (string.IsNullOrEmpty(fileName))
                return true;
                
            fileName = fileName.ToLowerInvariant();
            
            // Filter common temporary and system files
            return fileName.StartsWith("~") ||
                   fileName.StartsWith(".tmp") ||
                   fileName.EndsWith(".tmp") ||
                   fileName.EndsWith(".temp") ||
                   fileName.StartsWith("thumbs.db") ||
                   fileName.StartsWith("desktop.ini") ||
                   fileName.Contains("~lock") ||
                   fileName.EndsWith(".crdownload") || // Chrome downloads
                   fileName.EndsWith(".part");         // Partial downloads
        }

        #endregion

        #region IDisposable Implementation

        public void Dispose()
        {
            if (!_disposed)
            {
                StopMonitoring();
                _backupManager?.Dispose();
                _vaultWatcher?.Dispose();
                _disposed = true;
                _logger?.LogEvent("FileSystemOperationDetector disposed", "FileSystemOperationDetector");
            }
        }

        #endregion
    }
}
