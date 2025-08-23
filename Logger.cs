using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace TaktisLiteDLP
{
    /// <summary>
    /// Activity logging system for Taktis Lite DLP
    /// Provides safe, async logging with automatic file management
    /// Following safety guidelines: no NTFS permission changes, clean resource handling
    /// </summary>
    public class Logger : IDisposable
    {
        private readonly string _logDirectory;
        private readonly string _logFilePath;
        private readonly SemaphoreSlim _logSemaphore;
        private readonly object _lockObject = new object();
        private bool _disposed = false;
        
        /// <summary>
        /// Constructor - initializes logging system with safe defaults
        /// </summary>
        public Logger() : this(null)
        {
        }
        
        /// <summary>
        /// Constructor - initializes logging system with custom log file name
        /// </summary>
        /// <param name="customLogFileName">Custom log file name (without path)</param>
        public Logger(string customLogFileName)
        {
            try
            {
                // Create logs directory in user's local AppData (safe location)
                _logDirectory = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "TaktisLiteDLP",
                    "Logs"
                );
                
                // Ensure log directory exists
                if (!Directory.Exists(_logDirectory))
                {
                    Directory.CreateDirectory(_logDirectory);
                }
                
                // Create log file with custom name or default to daily log with timestamp
                string logFileName;
                if (string.IsNullOrEmpty(customLogFileName))
                {
                    logFileName = $"TaktisLiteDLP_{DateTime.Now:yyyy-MM-dd}.log";
                }
                else
                {
                    logFileName = customLogFileName;
                }
                
                _logFilePath = Path.Combine(_logDirectory, logFileName);
                
                // Initialize semaphore for thread-safe logging (max 1 concurrent write)
                _logSemaphore = new SemaphoreSlim(1, 1);
                
                // Log initialization
                LogEventInternal("Logger initialized", "Logger", LogLevel.Info);
            }
            catch (Exception ex)
            {
                // Fallback to temp directory if AppData fails
                _logDirectory = Path.GetTempPath();
                
                string logFileName;
                if (string.IsNullOrEmpty(customLogFileName))
                {
                    logFileName = $"TaktisLiteDLP_Fallback_{DateTime.Now:yyyy-MM-dd}.log";
                }
                else
                {
                    logFileName = $"TaktisLiteDLP_Fallback_{customLogFileName}";
                }
                
                _logFilePath = Path.Combine(_logDirectory, logFileName);
                _logSemaphore = new SemaphoreSlim(1, 1);
                
                LogEventInternal($"Logger fallback initialization: {ex.Message}", "Logger", LogLevel.Warning);
            }
        }
        
        /// <summary>
        /// Log an event with automatic formatting and thread safety
        /// Primary method for logging vault activity
        /// </summary>
        /// <param name="message">The message to log</param>
        /// <param name="component">Component that generated the event</param>
        /// <param name="level">Log level (Info, Warning, Error)</param>
        public void LogEvent(string message, string component = "System", LogLevel level = LogLevel.Info)
        {
            if (_disposed) return;
            
            try
            {
                // Use async logging to avoid blocking UI thread (following guidelines)
                Task.Run(() => LogEventInternal(message, component, level));
            }
            catch (Exception ex)
            {
                // If async fails, try synchronous as fallback (but don't throw)
                try
                {
                    LogEventInternal($"Async log failed, message was: {message} | Error: {ex.Message}", component, LogLevel.Error);
                }
                catch
                {
                    // Silent failure - logging issues shouldn't crash the app
                }
            }
        }
        
        /// <summary>
        /// Internal synchronous logging method with proper locking
        /// Handles actual file writing with safety measures
        /// </summary>
        private void LogEventInternal(string message, string component, LogLevel level)
        {
            if (_disposed) return;
            
            try
            {
                // Wait for semaphore to ensure thread safety
                _logSemaphore.Wait(TimeSpan.FromSeconds(5)); // Timeout to prevent deadlock
                
                try
                {
                    // Format log entry with timestamp and component info
                    var timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff");
                    var logLevel = level.ToString().ToUpper().PadRight(7);
                    var logEntry = $"[{timestamp}] [{logLevel}] [{component}] {message}";
                    
                    // Append to log file with proper encoding
                    File.AppendAllText(_logFilePath, logEntry + Environment.NewLine);
                    
                    // Optional: Implement log rotation to prevent huge files
                    CheckLogRotation();
                }
                finally
                {
                    _logSemaphore.Release();
                }
            }
            catch (Exception ex)
            {
                // Last resort: write to system event log or ignore
                // Don't throw - logging failures shouldn't crash the application
                try
                {
                    var fallbackLog = Path.Combine(Path.GetTempPath(), "TaktisLiteDLP_Error.log");
                    File.AppendAllText(fallbackLog, $"[{DateTime.Now}] LOGGER ERROR: {ex.Message} | Original: {message}{Environment.NewLine}");
                }
                catch
                {
                    // Ultimate fallback - silent failure
                }
            }
        }
        
        /// <summary>
        /// Log vault activity specifically (convenience method)
        /// Used by VaultWatcher for consistent activity logging
        /// </summary>
        /// <param name="activity">Vault activity event args</param>
        public void LogVaultActivity(VaultActivityEventArgs activity)
        {
            if (activity == null) return;
            
            var message = $"VAULT ACTIVITY - {activity.EventType}: {activity.FileName}";
            if (!string.IsNullOrEmpty(activity.OldFileName))
            {
                message += $" (was: {activity.OldFileName})";
            }
            message += $" | Path: {activity.FilePath}";
            
            LogEvent(message, "VaultWatcher", LogLevel.Info);
        }
        
        /// <summary>
        /// Log security events (blocked operations, etc.)
        /// Will be used in later phases for DLP violations
        /// </summary>
        /// <param name="message">Security event description</param>
        /// <param name="severity">Severity level</param>
        public void LogSecurityEvent(string message, string severity = "Medium")
        {
            LogEvent($"SECURITY EVENT [{severity}]: {message}", "Security", LogLevel.Warning);
        }
        
        /// <summary>
        /// Check if log file needs rotation (keep files manageable)
        /// Implements safe log management without breaking existing files
        /// </summary>
        private void CheckLogRotation()
        {
            try
            {
                if (!File.Exists(_logFilePath)) return;
                
                var fileInfo = new FileInfo(_logFilePath);
                
                // Rotate if file is larger than 10MB
                if (fileInfo.Length > 10 * 1024 * 1024)
                {
                    var archiveName = Path.Combine(_logDirectory, 
                        $"TaktisLiteDLP_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}_archived.log");
                    
                    File.Move(_logFilePath, archiveName);
                    
                    // Start fresh log file
                    LogEventInternal($"Log rotated to: {archiveName}", "Logger", LogLevel.Info);
                }
            }
            catch (Exception ex)
            {
                // Log rotation failure shouldn't stop logging
                LogEventInternal($"Log rotation failed: {ex.Message}", "Logger", LogLevel.Warning);
            }
        }
        
        /// <summary>
        /// Get current log file path (for settings/diagnostics)
        /// </summary>
        public string GetLogFilePath() => _logFilePath;
        
        /// <summary>
        /// Get log directory path (for settings/diagnostics)
        /// </summary>
        public string GetLogDirectory() => _logDirectory;
        
        /// <summary>
        /// Export recent logs to specified file
        /// Used by Settings window for log export functionality
        /// </summary>
        /// <param name="exportPath">Path to export logs to</param>
        /// <param name="daysBack">Number of days to include</param>
        /// <returns>True if export successful</returns>
        public async Task<bool> ExportLogs(string exportPath, int daysBack = 7)
        {
            try
            {
                await _logSemaphore.WaitAsync(TimeSpan.FromSeconds(10));
                
                try
                {
                    var cutoffDate = DateTime.Now.AddDays(-daysBack);
                    var exportLines = new System.Collections.Generic.List<string>();
                    
                    // Read current log file
                    if (File.Exists(_logFilePath))
                    {
                        var lines = await File.ReadAllLinesAsync(_logFilePath);
                        foreach (var line in lines)
                        {
                            // Simple date filtering (can be enhanced)
                            if (line.Length > 19 && DateTime.TryParse(line.Substring(1, 19), out DateTime logDate))
                            {
                                if (logDate >= cutoffDate)
                                {
                                    exportLines.Add(line);
                                }
                            }
                        }
                    }
                    
                    // Write export file
                    await File.WriteAllLinesAsync(exportPath, exportLines);
                    
                    LogEvent($"Logs exported to: {exportPath} ({exportLines.Count} entries)", "Logger", LogLevel.Info);
                    return true;
                }
                finally
                {
                    _logSemaphore.Release();
                }
            }
            catch (Exception ex)
            {
                LogEvent($"Log export failed: {ex.Message}", "Logger", LogLevel.Error);
                return false;
            }
        }
        
        /// <summary>
        /// Clear all log files with 30-day retention enforcement
        /// Used by Settings window for log clearing functionality
        /// </summary>
        /// <returns>True if clearing successful</returns>
        public async Task<bool> ClearAllLogs()
        {
            try
            {
                await _logSemaphore.WaitAsync(TimeSpan.FromSeconds(10));
                
                try
                {
                    int deletedFiles = 0;
                    int errors = 0;
                    
                    // Log the clear operation before clearing
                    LogEvent("User initiated log clearing operation", "Logger", LogLevel.Warning);
                    
                    // Get all log files in the log directory
                    if (Directory.Exists(_logDirectory))
                    {
                        var logFiles = Directory.GetFiles(_logDirectory, "*.log", SearchOption.TopDirectoryOnly);
                        
                        foreach (var logFile in logFiles)
                        {
                            try
                            {
                                File.Delete(logFile);
                                deletedFiles++;
                            }
                            catch (Exception ex)
                            {
                                errors++;
                                // Can't log to same file being deleted, so just count errors
                            }
                        }
                    }
                    
                    // Enforce 30-day log file retention policy
                    await EnforceLogRetentionPolicy();
                    
                    // Start fresh with new log entry
                    LogEventInternal($"Log clearing completed: {deletedFiles} files deleted, {errors} errors", "Logger", LogLevel.Warning);
                    
                    return errors == 0;
                }
                finally
                {
                    _logSemaphore.Release();
                }
            }
            catch (Exception ex)
            {
                LogEvent($"Log clearing failed: {ex.Message}", "Logger", LogLevel.Error);
                return false;
            }
        }
        
        /// <summary>
        /// Enforce 30-day log file retention policy by deleting files older than 30 days
        /// Called automatically and can be called manually for cleanup
        /// </summary>
        /// <returns>Task representing the cleanup operation</returns>
        private async Task EnforceLogRetentionPolicy()
        {
            try
            {
                if (!Directory.Exists(_logDirectory)) return;
                
                var retentionCutoff = DateTime.Now.AddDays(-30);
                var logFiles = Directory.GetFiles(_logDirectory, "*.log", SearchOption.TopDirectoryOnly);
                
                int deletedOldFiles = 0;
                
                foreach (var logFile in logFiles)
                {
                    try
                    {
                        var fileInfo = new FileInfo(logFile);
                        
                        // Delete files older than 30 days
                        if (fileInfo.CreationTime < retentionCutoff && fileInfo.LastWriteTime < retentionCutoff)
                        {
                            File.Delete(logFile);
                            deletedOldFiles++;
                        }
                    }
                    catch
                    {
                        // Continue with other files if one fails
                        continue;
                    }
                }
                
                if (deletedOldFiles > 0)
                {
                    LogEventInternal($"Log retention policy enforced: {deletedOldFiles} old log files deleted (>30 days)", "Logger", LogLevel.Info);
                }
            }
            catch (Exception ex)
            {
                LogEventInternal($"Log retention policy enforcement failed: {ex.Message}", "Logger", LogLevel.Warning);
            }
        }
        
        /// <summary>
        /// Clean disposal following cleanup guidelines
        /// Ensures proper resource cleanup and final log entry
        /// </summary>
        public void Dispose()
        {
            if (_disposed) return;
            
            try
            {
                // Final log entry
                LogEventInternal("Logger shutting down", "Logger", LogLevel.Info);
                
                // Clean up resources
                _logSemaphore?.Dispose();
                
                _disposed = true;
            }
            catch
            {
                // Silent cleanup - disposal shouldn't throw
            }
        }
    }
    
    /// <summary>
    /// Log level enumeration for categorizing events
    /// </summary>
    public enum LogLevel
    {
        Info,
        Warning,
        Error
    }
}
