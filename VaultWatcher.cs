using System;
using System.IO;
using System.Threading.Tasks;

namespace TaktisLiteDLP
{
    /// <summary>
    /// Core vault monitoring component that watches file activity inside the vault
    /// Uses FileSystemWatcher for efficient, low-CPU monitoring
    /// Following safety guidelines: runtime monitoring (not NTFS permissions)
    /// </summary>
    public class VaultWatcher : IDisposable
    {
        private FileSystemWatcher? _fileWatcher;
        private string? _vaultPath;
        private bool _isWatching;
        private readonly Logger _logger;
        
        // Events for notifying when vault activity occurs
        public event EventHandler<VaultActivityEventArgs>? VaultActivityDetected;
        
        /// <summary>
        /// Constructor - initializes the vault watcher with logger
        /// </summary>
        public VaultWatcher()
        {
            _logger = new Logger();
            _isWatching = false;
        }
        
        /// <summary>
        /// Start watching a vault folder for file activity
        /// Implements efficient monitoring without NTFS permission changes
        /// </summary>
        /// <param name="vaultPath">Path to the vault folder to monitor</param>
        /// <returns>True if watching started successfully</returns>
        public bool StartWatching(string vaultPath)
        {
            try
            {
                // Validate path exists
                if (!Directory.Exists(vaultPath))
                {
                    _logger.LogEvent($"ERROR: Vault path does not exist: {vaultPath}", "VaultWatcher");
                    return false;
                }
                
                // Stop any existing watcher
                StopWatching();
                
                _vaultPath = vaultPath;
                
                // Create FileSystemWatcher with optimized settings for performance
                _fileWatcher = new FileSystemWatcher(_vaultPath)
                {
                    // Monitor all file operations inside vault
                    NotifyFilter = NotifyFilters.FileName | 
                                 NotifyFilters.DirectoryName | 
                                 NotifyFilters.LastWrite | 
                                 NotifyFilters.CreationTime,
                    
                    // Include subdirectories for complete vault coverage
                    IncludeSubdirectories = true,
                    
                    // Optimize buffer size for performance (avoid missing events)
                    InternalBufferSize = 32768 // 32KB buffer
                };
                
                // Wire up event handlers with async processing to avoid UI blocking
                _fileWatcher.Created += OnFileSystemEvent;
                _fileWatcher.Changed += OnFileSystemEvent;
                _fileWatcher.Deleted += OnFileSystemEvent;
                _fileWatcher.Renamed += OnFileRenamed;
                _fileWatcher.Error += OnWatcherError;
                
                // Start monitoring
                _fileWatcher.EnableRaisingEvents = true;
                _isWatching = true;
                
                _logger.LogEvent($"Vault monitoring started: {_vaultPath}", "VaultWatcher");
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogEvent($"ERROR starting vault watcher: {ex.Message}", "VaultWatcher");
                return false;
            }
        }
        
        /// <summary>
        /// Stop watching the current vault
        /// Clean shutdown to avoid resource leaks
        /// </summary>
        public void StopWatching()
        {
            try
            {
                if (_fileWatcher != null)
                {
                    _fileWatcher.EnableRaisingEvents = false;
                    _fileWatcher.Dispose();
                    _fileWatcher = null;
                }
                
                _isWatching = false;
                
                if (!string.IsNullOrEmpty(_vaultPath))
                {
                    _logger.LogEvent($"Vault monitoring stopped: {_vaultPath}", "VaultWatcher");
                }
            }
            catch (Exception ex)
            {
                _logger.LogEvent($"ERROR stopping vault watcher: {ex.Message}", "VaultWatcher");
            }
        }
        
        /// <summary>
        /// Handle file system events (Created, Changed, Deleted)
        /// Uses async processing to avoid blocking and race conditions
        /// </summary>
        private async void OnFileSystemEvent(object sender, FileSystemEventArgs e)
        {
            try
            {
                // Process event asynchronously to prevent race conditions
                await Task.Run(() => ProcessFileEvent(e));
            }
            catch (Exception ex)
            {
                _logger.LogEvent($"ERROR processing file event: {ex.Message}", "VaultWatcher");
            }
        }
        
        /// <summary>
        /// Handle file rename events separately for better tracking
        /// </summary>
        private async void OnFileRenamed(object sender, RenamedEventArgs e)
        {
            try
            {
                await Task.Run(() => ProcessRenameEvent(e));
            }
            catch (Exception ex)
            {
                _logger.LogEvent($"ERROR processing rename event: {ex.Message}", "VaultWatcher");
            }
        }
        
        /// <summary>
        /// Process individual file system events
        /// Core detection logic for Phase 1
        /// </summary>
        private void ProcessFileEvent(FileSystemEventArgs e)
        {
            try
            {
                // Skip temporary files and system files to reduce noise
                if (IsSystemOrTempFile(e.Name))
                    return;
                
                // Create activity record
                var activity = new VaultActivityEventArgs
                {
                    EventType = e.ChangeType.ToString(),
                    FilePath = e.FullPath,
                    FileName = e.Name ?? "Unknown",
                    Timestamp = DateTime.Now,
                    IsInternalOperation = true // Phase 1: All operations inside vault are allowed
                };
                
                // Log the activity
                _logger.LogEvent($"File {activity.EventType}: {activity.FileName}", "VaultWatcher");
                
                // Notify subscribers (UI can update status)
                VaultActivityDetected?.Invoke(this, activity);
            }
            catch (Exception ex)
            {
                _logger.LogEvent($"ERROR in ProcessFileEvent: {ex.Message}", "VaultWatcher");
            }
        }
        
        /// <summary>
        /// Process file rename events with old and new name tracking
        /// </summary>
        private void ProcessRenameEvent(RenamedEventArgs e)
        {
            try
            {
                if (IsSystemOrTempFile(e.Name))
                    return;
                
                var activity = new VaultActivityEventArgs
                {
                    EventType = "Renamed",
                    FilePath = e.FullPath,
                    FileName = e.Name ?? "Unknown",
                    OldFileName = e.OldName ?? "Unknown",
                    Timestamp = DateTime.Now,
                    IsInternalOperation = true
                };
                
                _logger.LogEvent($"File Renamed: {activity.OldFileName} -> {activity.FileName}", "VaultWatcher");
                VaultActivityDetected?.Invoke(this, activity);
            }
            catch (Exception ex)
            {
                _logger.LogEvent($"ERROR in ProcessRenameEvent: {ex.Message}", "VaultWatcher");
            }
        }
        
        /// <summary>
        /// Handle FileSystemWatcher errors gracefully
        /// Implements automatic recovery to maintain stability
        /// </summary>
        private void OnWatcherError(object sender, ErrorEventArgs e)
        {
            _logger.LogEvent($"FileSystemWatcher error: {e.GetException().Message}", "VaultWatcher");
            
            // Attempt to restart watcher after error (following stability guidelines)
            if (!string.IsNullOrEmpty(_vaultPath))
            {
                Task.Run(async () =>
                {
                    await Task.Delay(1000); // Wait 1 second before restart
                    StartWatching(_vaultPath);
                });
            }
        }
        
        /// <summary>
        /// Filter out system and temporary files to reduce noise and improve performance
        /// Helps maintain low CPU usage as specified in Phase 1 testing requirements
        /// </summary>
        private static bool IsSystemOrTempFile(string? fileName)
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
                   fileName.Contains("~lock");
        }
        
        /// <summary>
        /// Get current monitoring status
        /// </summary>
        public bool IsWatching => _isWatching;
        
        /// <summary>
        /// Get current vault path being monitored
        /// </summary>
        public string? CurrentVaultPath => _vaultPath;
        
        /// <summary>
        /// Clean disposal following cleanup guidelines
        /// Ensures all resources are properly released
        /// </summary>
        public void Dispose()
        {
            StopWatching();
            _logger?.Dispose();
        }
    }
    
    /// <summary>
    /// Event arguments for vault activity notifications
    /// Contains all relevant information about detected file operations
    /// </summary>
    public class VaultActivityEventArgs : EventArgs
    {
        public string EventType { get; set; } = "";
        public string FilePath { get; set; } = "";
        public string FileName { get; set; } = "";
        public string? OldFileName { get; set; }
        public DateTime Timestamp { get; set; }
        public bool IsInternalOperation { get; set; } = true;
    }
}
