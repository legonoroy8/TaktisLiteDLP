using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Taktis_Lite_DLP;

namespace TaktisLiteDLP
{
    /// <summary>
    /// File system delete detector using FileSystemWatcher
    /// Detects file deletions and provides restoration capabilities using git-like backup
    /// </summary>
    public class FileSystemDeleteDetector : IDisposable
    {
        private readonly string _vaultPath;
        private readonly GitLikeBackupManager _backupManager;
        private readonly Logger _logger;
        private readonly SemaphoreSlim _semaphore = new SemaphoreSlim(1, 1);
        private readonly FileOperationCoordinator _coordinator;
        
        private FileSystemWatcher _fileWatcher;
        private Timer _periodicCommitTimer;
        private bool _isMonitoring = false;
        private bool _disposed = false;

        // Track recent deletions to prevent duplicate processing
        private readonly ConcurrentDictionary<string, DateTime> _recentDeletions = new ConcurrentDictionary<string, DateTime>();
        private readonly ConcurrentQueue<string> _pendingCommitFiles = new ConcurrentQueue<string>();

        // Events
        public event EventHandler<FileDeletionDetectedEventArgs> FileDeletionDetected;
        public event EventHandler<FileRestoredEventArgs> FileRestored;
        public event EventHandler<FileDeleteAttemptEventArgs> FileDeleteAttempted;
        public event EventHandler<BackupEventArgs> BackupCreated;
        public event EventHandler<BackupEventArgs> BackupRestored;

        /// <summary>
        /// Constructor for FileSystemDeleteDetector with coordination
        /// </summary>
        /// <param name="vaultPath">Path to monitor for deletions</param>
        /// <param name="logger">Logger instance</param>
        /// <param name="coordinator">File operation coordinator to prevent dual triggering with move detector</param>
        public FileSystemDeleteDetector(string vaultPath, Logger logger, FileOperationCoordinator coordinator)
        {
            _vaultPath = vaultPath ?? throw new ArgumentNullException(nameof(vaultPath));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));

            // Initialize backup manager
            _backupManager = new GitLikeBackupManager(vaultPath, logger);
            _backupManager.ProgressReported += OnBackupProgress;
            _backupManager.CommitCreated += OnCommitCreated;

            _logger?.LogEvent("FileSystemDeleteDetector initialized with coordinator", "FileSystemDeleteDetector");
        }

        /// <summary>
        /// Backward-compatible constructor for FileSystemDeleteDetector (creates dummy coordinator)
        /// </summary>
        /// <param name="vaultPath">Path to monitor for deletions</param>
        /// <param name="logger">Logger instance</param>
        public FileSystemDeleteDetector(string vaultPath, Logger logger) 
            : this(vaultPath, logger, new FileOperationCoordinator(logger))
        {
            _logger?.LogEvent("FileSystemDeleteDetector initialized without coordinator - created dummy coordinator", "FileSystemDeleteDetector");
        }

        /// <summary>
        /// Start protection with progress callback
        /// </summary>
        public async Task<bool> StartProtectionAsync(Action<int, string> progressCallback)
        {
            return await StartMonitoringAsync();
        }

        /// <summary>
        /// Stop protection
        /// </summary>
        public void StopProtection()
        {
            StopMonitoring();
        }

        /// <summary>
        /// Start monitoring for file deletions
        /// </summary>
        public async Task<bool> StartMonitoringAsync()
        {
            if (string.IsNullOrEmpty(_vaultPath) || !Directory.Exists(_vaultPath))
            {
                _logger?.LogEvent("Cannot start monitoring - vault path is invalid", "FileSystemDeleteDetector", LogLevel.Warning);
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
                    // Create initial backup commit
                    _logger?.LogEvent("Creating initial backup commit", "FileSystemDeleteDetector");
                    var initialCommit = await _backupManager.CreateCommitAsync("Initial vault backup");
                    
                    if (string.IsNullOrEmpty(initialCommit))
                    {
                        _logger?.LogEvent("Failed to create initial backup commit", "FileSystemDeleteDetector", LogLevel.Error);
                        return false;
                    }

                    // Setup file system watcher
                    InitializeFileWatcher();

                    // Setup periodic commit timer (every 5 minutes for incremental backups)
                    _periodicCommitTimer = new Timer(CreatePeriodicCommit, null, 
                                                   TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5));

                    _isMonitoring = true;
                    _logger?.LogEvent("File deletion monitoring started", "FileSystemDeleteDetector");
                    return true;
                }
                catch (Exception ex)
                {
                    _logger?.LogEvent($"Failed to start monitoring: {ex.Message}", "FileSystemDeleteDetector", LogLevel.Error);
                    return false;
                }
            }
            finally
            {
                _semaphore.Release();
            }
        }

        /// <summary>
        /// Initialize FileSystemWatcher for deletion detection
        /// </summary>
        private void InitializeFileWatcher()
        {
            _fileWatcher = new FileSystemWatcher(_vaultPath)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName,
                EnableRaisingEvents = false
            };

            // Subscribe to deletion events
            _fileWatcher.Deleted += OnFileDeleted;
            _fileWatcher.Renamed += OnFileRenamed;
            _fileWatcher.Error += OnWatcherError;

            _fileWatcher.EnableRaisingEvents = true;
        }

        /// <summary>
        /// Handle file deleted events
        /// </summary>
        private async void OnFileDeleted(object sender, FileSystemEventArgs e)
        {
            await HandleFileDeletionAsync(e.FullPath, "Direct Delete");
        }

        /// <summary>
        /// Handle file renamed events (can indicate moves to Recycle Bin)
        /// </summary>
        private async void OnFileRenamed(object sender, RenamedEventArgs e)
        {
            // Check if file was moved to Recycle Bin or deleted
            if (!File.Exists(e.FullPath) && !Directory.Exists(e.FullPath))
            {
                await HandleFileDeletionAsync(e.OldFullPath, "Rename/Move Delete");
            }
        }

        /// <summary>
        /// Handle file watcher errors
        /// </summary>
        private void OnWatcherError(object sender, ErrorEventArgs e)
        {
            _logger?.LogEvent($"FileSystemWatcher error: {e.GetException()?.Message}", "FileSystemDeleteDetector", LogLevel.Error);
            
            // Try to restart the watcher
            try
            {
                _fileWatcher?.Dispose();
                InitializeFileWatcher();
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Failed to restart FileSystemWatcher: {ex.Message}", "FileSystemDeleteDetector", LogLevel.Error);
            }
        }

        /// <summary>
        /// Handle file deletion detection and authorization with coordination and delay
        /// </summary>
        private async Task HandleFileDeletionAsync(string filePath, string deleteType)
        {
            try
            {
                // Skip if we've already processed this deletion very recently (within 5 seconds)
                // This prevents duplicate events but allows legitimate repeated deletions
                if (_recentDeletions.ContainsKey(filePath))
                {
                    var lastProcessTime = _recentDeletions[filePath];
                    if (DateTime.Now.Subtract(lastProcessTime).TotalSeconds < 5)
                    {
                        _logger?.LogEvent($"Skipping duplicate deletion event for: {filePath} (processed {DateTime.Now.Subtract(lastProcessTime).TotalSeconds:F1}s ago)", "FileSystemDeleteDetector");
                        return;
                    }
                }

                // Wait 1.5 seconds to allow FileSystemMoveDetector to register move operations
                _logger?.LogEvent($"File deletion detected, waiting 1.5s for move coordination: {filePath} (Type: {deleteType})", "FileSystemDeleteDetector");
                await Task.Delay(1500); // 1.5 second delay as requested

                // Check with coordinator if this deletion should be suppressed (it's actually a move)
                if (_coordinator.ShouldSuppressDeleteOperation(filePath))
                {
                    _logger?.LogEvent($"Delete operation suppressed - detected as move: {filePath}", "FileSystemDeleteDetector");
                    return;
                }

                // Update the recent deletion time
                _recentDeletions[filePath] = DateTime.Now;

                // Clean up old entries (older than 30 seconds)
                CleanupRecentDeletions();

                // Register this delete operation with coordinator
                string processName = GetDeletingProcessName();
                _coordinator.RegisterDeleteOperation(filePath, processName);

                _logger?.LogEvent($"Processing file deletion: {filePath} (Type: {deleteType})", "FileSystemDeleteDetector");

                // Fire deletion detected event
                var eventArgs = new FileDeletionDetectedEventArgs
                {
                    FilePath = filePath,
                    ProcessName = processName,
                    DeleteType = deleteType,
                    Timestamp = DateTime.Now
                };

                FileDeletionDetected?.Invoke(this, eventArgs);

                // Also fire the FileDeleteAttempted event for MainWindow compatibility
                var deleteAttemptArgs = new FileDeleteAttemptEventArgs
                {
                    FilePath = filePath,
                    ProcessName = processName,
                    Action = "Delete Blocked",
                    Timestamp = DateTime.Now
                };

                FileDeleteAttempted?.Invoke(this, deleteAttemptArgs);

                // Show authorization dialog on UI thread
                Application.Current?.Dispatcher.Invoke(async () =>
                {
                    var result = UnauthorizedFileDeleteDialog.ShowAuthorizationDialog(
                        filePath, processName, deleteType, Application.Current.MainWindow);

                    if (result == FileDeleteAuthorizationResult.Deny)
                    {
                        // Restore the deleted file
                        await RestoreDeletedFileAsync(filePath);
                        
                        // Remove the file from recent deletions to allow immediate re-detection
                        // if user tries to delete it again after restoration
                        _recentDeletions.TryRemove(filePath, out _);
                        _logger?.LogEvent($"File restored and removed from recent deletions: {filePath}", "FileSystemDeleteDetector");
                    }
                    else
                    {
                        // User authorized the deletion - log it
                        _logger?.LogEvent($"File deletion authorized: {filePath}", "FileSystemDeleteDetector");
                        
                        // Queue for next periodic commit to update backup
                        _pendingCommitFiles.Enqueue(filePath);
                    }
                });
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error handling file deletion {filePath}: {ex.Message}", "FileSystemDeleteDetector", LogLevel.Error);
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
                    _logger?.LogEvent($"File restored from backup: {filePath}", "FileSystemDeleteDetector");
                    
                    FileRestored?.Invoke(this, new FileRestoredEventArgs
                    {
                        FilePath = filePath,
                        RestoreTime = DateTime.Now,
                        Success = true
                    });
                    
                    return true;
                }
                else
                {
                    _logger?.LogEvent($"Failed to restore file from backup: {filePath}", "FileSystemDeleteDetector", LogLevel.Warning);
                    
                    FileRestored?.Invoke(this, new FileRestoredEventArgs
                    {
                        FilePath = filePath,
                        RestoreTime = DateTime.Now,
                        Success = false,
                        Error = "File not found in backup"
                    });
                    
                    return false;
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error restoring file {filePath}: {ex.Message}", "FileSystemDeleteDetector", LogLevel.Error);
                
                FileRestored?.Invoke(this, new FileRestoredEventArgs
                {
                    FilePath = filePath,
                    RestoreTime = DateTime.Now,
                    Success = false,
                    Error = ex.Message
                });
                
                return false;
            }
        }

        /// <summary>
        /// Get the name of the process that deleted the file (simplified implementation)
        /// </summary>
        private string GetDeletingProcessName()
        {
            // In a real implementation, this could use process monitoring or forensics
            // For now, return a generic name
            return "Unknown Process";
        }

        /// <summary>
        /// Clean up old entries from recent deletions tracker
        /// </summary>
        private void CleanupRecentDeletions()
        {
            var cutoffTime = DateTime.Now.AddSeconds(-30);
            var keysToRemove = new List<string>();

            foreach (var kvp in _recentDeletions)
            {
                if (kvp.Value < cutoffTime)
                {
                    keysToRemove.Add(kvp.Key);
                }
            }

            foreach (var key in keysToRemove)
            {
                _recentDeletions.TryRemove(key, out _);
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
                    _logger?.LogEvent("Periodic backup commit created", "FileSystemDeleteDetector");
                    
                    // Clear pending commit files
                    while (_pendingCommitFiles.TryDequeue(out _)) { }
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error creating periodic commit: {ex.Message}", "FileSystemDeleteDetector", LogLevel.Error);
            }
        }

        /// <summary>
        /// Stop monitoring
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
                    _fileWatcher?.Dispose();
                    _periodicCommitTimer?.Dispose();
                    
                    _isMonitoring = false;
                    _logger?.LogEvent("File deletion monitoring stopped", "FileSystemDeleteDetector");
                }
                catch (Exception ex)
                {
                    _logger?.LogEvent($"Error stopping monitoring: {ex.Message}", "FileSystemDeleteDetector", LogLevel.Error);
                }
            }
            finally
            {
                _semaphore.Release();
            }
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
                
                // Update vault path would require recreating the backup manager
                // For now, just log the change
                _logger?.LogEvent($"Vault changed to: {newVaultPath}", "FileSystemDeleteDetector");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error clearing and reinitializing: {ex.Message}", "FileSystemDeleteDetector", LogLevel.Error);
            }
        }

        /// <summary>
        /// Handle backup progress events
        /// </summary>
        private void OnBackupProgress(object sender, BackupProgressEventArgs e)
        {
            // Progress reporting can be forwarded to UI if needed
            _logger?.LogEvent($"Backup progress: {e.ProgressPercentage}% - {e.CurrentOperation}", "FileSystemDeleteDetector");
        }

        /// <summary>
        /// Handle backup commit created events
        /// </summary>
        private void OnCommitCreated(object sender, BackupCommitEventArgs e)
        {
            _logger?.LogEvent($"Backup commit created: {e.CommitId} with {e.FileCount} files", "FileSystemDeleteDetector");
        }

        /// <summary>
        /// Get backup statistics
        /// </summary>
        public BackupStatistics GetBackupStatistics()
        {
            return _backupManager?.GetBackupStatistics() ?? new BackupStatistics();
        }

        /// <summary>
        /// Dispose resources
        /// </summary>
        public void Dispose()
        {
            if (!_disposed)
            {
                StopMonitoring();
                _backupManager?.Dispose();
                _disposed = true;
                _logger?.LogEvent("FileSystemDeleteDetector disposed", "FileSystemDeleteDetector");
            }
        }
    }

    /// <summary>
    /// File deletion detected event arguments
    /// </summary>
    public class FileDeletionDetectedEventArgs : EventArgs
    {
        public string FilePath { get; set; }
        public string ProcessName { get; set; }
        public string DeleteType { get; set; }
        public DateTime Timestamp { get; set; }
    }

    /// <summary>
    /// File restored event arguments
    /// </summary>
    public class FileRestoredEventArgs : EventArgs
    {
        public string FilePath { get; set; }
        public DateTime RestoreTime { get; set; }
        public bool Success { get; set; }
        public string Error { get; set; }
    }

    /// <summary>
    /// File delete attempt event arguments
    /// </summary>
    public class FileDeleteAttemptEventArgs : EventArgs
    {
        public string FilePath { get; set; }
        public string ProcessName { get; set; }
        public string Action { get; set; }
        public DateTime Timestamp { get; set; }
    }

    /// <summary>
    /// Backup event arguments
    /// </summary>
    public class BackupEventArgs : EventArgs
    {
        public string OriginalPath { get; set; }
        public string BackupPath { get; set; }
        public DateTime Timestamp { get; set; }
        public bool Success { get; set; }
        public string Error { get; set; }
    }
}
