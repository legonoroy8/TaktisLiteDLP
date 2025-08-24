using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace TaktisLiteDLP
{
    /// <summary>
    /// Coordinates file operations between different detectors to prevent duplicate processing
    /// Specifically prevents move operations from triggering both delete and move detection
    /// </summary>
    public class FileOperationCoordinator : IDisposable
    {
        #region Private Fields

        private readonly ConcurrentDictionary<string, PendingOperation> _pendingOperations;
        private readonly Timer _cleanupTimer;
        private readonly object _lockObject = new object();
        private bool _disposed = false;
        private readonly Logger _logger;

        #endregion

        #region Constructor

        /// <summary>
        /// Initialize the file operation coordinator
        /// </summary>
        /// <param name="logger">Logger instance for debugging</param>
        public FileOperationCoordinator(Logger logger)
        {
            _logger = logger;
            _pendingOperations = new ConcurrentDictionary<string, PendingOperation>();
            
            // Cleanup timer runs every 10 seconds to remove old operations
            _cleanupTimer = new Timer(CleanupExpiredOperations, null, 
                                    TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10));
                                    
            _logger?.LogEvent("FileOperationCoordinator initialized", "FileOperationCoordinator");
        }

        #endregion

        #region Public Methods

        /// <summary>
        /// Register a potential move operation to suppress delete detection
        /// Called by FileSystemMoveDetector when it detects a move
        /// </summary>
        /// <param name="filePath">Full path of the file being moved</param>
        /// <param name="operationType">Type of operation (Move, Copy, etc.)</param>
        /// <param name="sourceProcess">Process performing the operation</param>
        public void RegisterMoveOperation(string filePath, string operationType, string sourceProcess = "Unknown")
        {
            if (string.IsNullOrEmpty(filePath))
                return;

            lock (_lockObject)
            {
                var normalizedPath = Path.GetFullPath(filePath).ToLowerInvariant();
                var operation = new PendingOperation
                {
                    FilePath = normalizedPath,
                    OperationType = operationType,
                    ProcessName = sourceProcess,
                    RegistrationTime = DateTime.Now,
                    Status = OperationStatus.MoveDetected
                };

                _pendingOperations.AddOrUpdate(normalizedPath, operation, (key, existing) => operation);
                
                _logger?.LogEvent($"[COORDINATOR] Move operation registered: {filePath} by {sourceProcess}", 
                                "FileOperationCoordinator");
            }
        }

        /// <summary>
        /// Check if a file deletion should be suppressed because it's actually a move operation
        /// Called by FileSystemDeleteDetector before processing a deletion
        /// </summary>
        /// <param name="filePath">Full path of the file being deleted</param>
        /// <returns>True if deletion should be suppressed (it's a move), False if it's a real deletion</returns>
        public bool ShouldSuppressDeleteOperation(string filePath)
        {
            if (string.IsNullOrEmpty(filePath))
                return false;

            lock (_lockObject)
            {
                var normalizedPath = Path.GetFullPath(filePath).ToLowerInvariant();
                
                if (_pendingOperations.TryGetValue(normalizedPath, out var operation))
                {
                    // Check if the operation is recent enough to be considered a move
                    var timeSinceRegistration = DateTime.Now - operation.RegistrationTime;
                    
                    if (timeSinceRegistration.TotalSeconds <= 8.0) // 8 second window for moves
                    {
                        _logger?.LogEvent($"[COORDINATOR] Suppressing delete operation for {filePath} - detected as move", 
                                        "FileOperationCoordinator");
                        
                        // Update status to indicate delete was suppressed
                        operation.Status = OperationStatus.DeleteSuppressed;
                        operation.SuppressionTime = DateTime.Now;
                        
                        return true;
                    }
                    else
                    {
                        _logger?.LogEvent($"[COORDINATOR] Move operation expired ({timeSinceRegistration.TotalSeconds:F1}s), allowing delete for {filePath}", 
                                        "FileOperationCoordinator");
                        
                        // Remove expired operation
                        _pendingOperations.TryRemove(normalizedPath, out _);
                    }
                }
                
                return false;
            }
        }

        /// <summary>
        /// Register a deletion operation that is being processed
        /// Called by FileSystemDeleteDetector when processing a deletion
        /// </summary>
        /// <param name="filePath">Full path of the file being deleted</param>
        /// <param name="processName">Process performing the deletion</param>
        public void RegisterDeleteOperation(string filePath, string processName = "Unknown")
        {
            if (string.IsNullOrEmpty(filePath))
                return;

            lock (_lockObject)
            {
                var normalizedPath = Path.GetFullPath(filePath).ToLowerInvariant();
                var operation = new PendingOperation
                {
                    FilePath = normalizedPath,
                    OperationType = "Delete",
                    ProcessName = processName,
                    RegistrationTime = DateTime.Now,
                    Status = OperationStatus.DeleteProcessing
                };

                _pendingOperations.AddOrUpdate(normalizedPath, operation, (key, existing) => 
                {
                    // Update existing operation to delete processing
                    existing.Status = OperationStatus.DeleteProcessing;
                    existing.SuppressionTime = DateTime.Now;
                    return existing;
                });
                
                _logger?.LogEvent($"[COORDINATOR] Delete operation registered: {filePath} by {processName}", 
                                "FileOperationCoordinator");
            }
        }

        /// <summary>
        /// Get debug information about current pending operations
        /// </summary>
        /// <returns>String containing debug information</returns>
        public string GetDebugInfo()
        {
            lock (_lockObject)
            {
                var info = $"FileOperationCoordinator Status:\n";
                info += $"Pending Operations: {_pendingOperations.Count}\n";
                
                foreach (var kvp in _pendingOperations)
                {
                    var op = kvp.Value;
                    var age = DateTime.Now - op.RegistrationTime;
                    info += $"  {Path.GetFileName(op.FilePath)}: {op.OperationType} ({op.Status}) - {age.TotalSeconds:F1}s ago by {op.ProcessName}\n";
                }
                
                return info;
            }
        }

        #endregion

        #region Private Methods

        /// <summary>
        /// Clean up expired operations from the tracking dictionary
        /// </summary>
        private void CleanupExpiredOperations(object state)
        {
            try
            {
                lock (_lockObject)
                {
                    var expiredKeys = new List<string>();
                    var cutoffTime = DateTime.Now.AddSeconds(-30); // Remove operations older than 30 seconds

                    foreach (var kvp in _pendingOperations)
                    {
                        var operation = kvp.Value;
                        var relevantTime = operation.SuppressionTime ?? operation.RegistrationTime;
                        
                        if (relevantTime < cutoffTime)
                        {
                            expiredKeys.Add(kvp.Key);
                        }
                    }

                    foreach (var key in expiredKeys)
                    {
                        if (_pendingOperations.TryRemove(key, out var removed))
                        {
                            _logger?.LogEvent($"[COORDINATOR] Cleaned up expired operation: {removed.FilePath} ({removed.OperationType})", 
                                            "FileOperationCoordinator");
                        }
                    }

                    if (expiredKeys.Count > 0)
                    {
                        _logger?.LogEvent($"[COORDINATOR] Cleaned up {expiredKeys.Count} expired operations", 
                                        "FileOperationCoordinator");
                    }
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"[COORDINATOR] Error during cleanup: {ex.Message}", 
                                "FileOperationCoordinator", LogLevel.Error);
            }
        }

        #endregion

        #region IDisposable Implementation

        /// <summary>
        /// Dispose of resources
        /// </summary>
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        /// <summary>
        /// Protected dispose method
        /// </summary>
        protected virtual void Dispose(bool disposing)
        {
            if (!_disposed && disposing)
            {
                _cleanupTimer?.Dispose();
                _pendingOperations?.Clear();
                
                _logger?.LogEvent("FileOperationCoordinator disposed", "FileOperationCoordinator");
                _disposed = true;
            }
        }

        #endregion
    }

    #region Supporting Classes

    /// <summary>
    /// Represents a pending file operation
    /// </summary>
    internal class PendingOperation
    {
        public string FilePath { get; set; } = string.Empty;
        public string OperationType { get; set; } = string.Empty;
        public string ProcessName { get; set; } = string.Empty;
        public DateTime RegistrationTime { get; set; }
        public DateTime? SuppressionTime { get; set; }
        public OperationStatus Status { get; set; }
    }

    /// <summary>
    /// Status of a file operation
    /// </summary>
    internal enum OperationStatus
    {
        MoveDetected,
        DeleteSuppressed,
        DeleteProcessing,
        Completed
    }

    #endregion
}
