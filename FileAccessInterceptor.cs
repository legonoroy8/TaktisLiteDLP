using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using TaktisLiteDLP;

namespace Taktis_Lite_DLP
{
    /// <summary>
    /// Monitors file access operations to detect and prevent unauthorized access to vault files.
    /// Uses Windows API hooks to intercept file operations and validate context.
    /// This is the core component for preventing file copying/moving outside the vault.
    /// </summary>
    public class FileAccessInterceptor : IDisposable
    {
        #region Windows API Declarations
        // File access constants
        private const uint GENERIC_READ = 0x80000000;
        private const uint GENERIC_WRITE = 0x40000000;
        private const uint FILE_SHARE_READ = 0x00000001;
        private const uint FILE_SHARE_WRITE = 0x00000002;
        
        // File creation disposition
        private const uint OPEN_EXISTING = 3;
        private const uint CREATE_ALWAYS = 2;
        
        // Process access rights
        private const uint PROCESS_QUERY_INFORMATION = 0x0400;
        private const uint PROCESS_VM_READ = 0x0010;

        // Windows API functions for file monitoring
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateFile(
            string lpFileName,
            uint dwDesiredAccess,
            uint dwShareMode,
            IntPtr lpSecurityAttributes,
            uint dwCreationDisposition,
            uint dwFlagsAndAttributes,
            IntPtr hTemplateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentProcessId();

        [DllImport("kernel32.dll")]
        private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

        [DllImport("psapi.dll")]
        private static extern uint GetModuleFileNameEx(IntPtr hProcess, IntPtr hModule, 
            [Out] StringBuilder lpBaseName, [In] [MarshalAs(UnmanagedType.U4)] int nSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenProcessToken(IntPtr ProcessHandle, uint DesiredAccess, out IntPtr TokenHandle);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetProcessTimes(IntPtr hProcess, out long lpCreationTime, out long lpExitTime, 
            out long lpKernelTime, out long lpUserTime);
        #endregion

        #region Private Fields and Properties
        private string _vaultPath;
        private Logger _logger;
        private SettingsManager _settingsManager;
        private bool _isMonitoring;
        private Timer _monitoringTimer = null!;
        private ConcurrentDictionary<uint, ProcessInfo> _trackedProcesses;
        private HashSet<string> _authorizedProcesses;
        private ConcurrentDictionary<uint, ScreenshotProcessInfo> _flaggedScreenshotProcesses;
        private readonly object _lockObject = new object();
        private bool _disposed = false;
        
        // Reference to MainWindow for coordination between move and delete detectors
        private readonly MainWindow? _mainWindow;

        // Events for file access violations
        public event EventHandler<FileAccessViolationEventArgs>? FileAccessViolationDetected;
        public event EventHandler<FileAccessEventArgs>? VaultFileAccessed;
        
        // Requirement 3: New event for unauthorized protected file copy detection
        public event EventHandler<UnauthorizedFileCopyEventArgs>? UnauthorizedFileCopyDetected;
        
        // Real-time file system move detector for move operations
        private FileSystemMoveDetector? _fileMoveDetector;
        #endregion

        #region Constructor and Initialization
        /// <summary>
        /// Initializes the FileAccessInterceptor with the specified vault path and logger.
        /// </summary>
        /// <param name="vaultPath">Path to the secure vault folder</param>
        /// <param name="logger">Logger instance for recording events</param>
        /// <param name="settingsManager">Settings manager for authorization</param>
        /// <param name="mainWindow">Reference to MainWindow for coordination</param>
        public FileAccessInterceptor(string vaultPath, Logger logger, SettingsManager? settingsManager = null, MainWindow? mainWindow = null)
        {
            _vaultPath = vaultPath ?? throw new ArgumentNullException(nameof(vaultPath));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _settingsManager = settingsManager ?? SettingsManager.Instance;
            _mainWindow = mainWindow; // Store reference for coordination
            
            _trackedProcesses = new ConcurrentDictionary<uint, ProcessInfo>();
            _authorizedProcesses = new HashSet<string>();
            _flaggedScreenshotProcesses = new ConcurrentDictionary<uint, ScreenshotProcessInfo>();

            InitializeMonitoring();
        }

        /// <summary>
        /// Initializes the monitoring system by setting up timers and baseline process tracking.
        /// </summary>
        private void InitializeMonitoring()
        {
            try
            {
                // Create a timer for periodic monitoring of processes accessing vault files
                _monitoringTimer = new Timer(MonitorProcessesCallback, null, Timeout.Infinite, Timeout.Infinite);
                
                // Initialize Windows file system hook for real-time move detection
                InitializeFileSystemHook();
                
                _logger?.LogEvent("FileAccessInterceptor initialized successfully");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error initializing FileAccessInterceptor: {ex.Message}");
                throw;
            }
        }
        
        /// <summary>
        /// Initialize the file system move detector for real-time file operation interception
        /// </summary>
        private void InitializeFileSystemHook()
        {
            try
            {
                _logger?.LogEvent($"[MOVE DETECTION] Initializing file system move detector for vault: {_vaultPath}", "FileAccessInterceptor");
                _fileMoveDetector = new FileSystemMoveDetector(_vaultPath, _logger);
                _fileMoveDetector.FileMoveDetected += OnFileMoveDetected;
                
                _logger?.LogEvent("[MOVE DETECTION] File system move detector initialized successfully", "FileAccessInterceptor");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"[MOVE DETECTION] Error initializing file system move detector: {ex.Message}", "FileAccessInterceptor", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Handle file move detection events from the file system move detector
        /// </summary>
        private void OnFileMoveDetected(object sender, FileMoveInterceptionEventArgs e)
        {
            try
            {
                _logger?.LogEvent($"File move detected: {e.SourcePath} -> {e.DestinationPath} (Authorized: {e.IsAuthorized})", 
                    "FileAccessInterceptor");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error handling file move detection: {ex.Message}", "FileAccessInterceptor", LogLevel.Error);
            }
        }
        #endregion

        #region Public Methods
        /// <summary>
        /// Starts monitoring file access operations in the vault.
        /// Uses periodic process scanning to detect file access patterns.
        /// </summary>
        public async Task StartMonitoringAsync()
        {
            if (_isMonitoring)
                return;

            try
            {
                _isMonitoring = true;
                
                // Start the monitoring timer (check every 5 seconds) - Issue #4: Shorter detection interval
                // TODO Phase 4: Replace with event-driven monitoring for real-time detection
                _monitoringTimer?.Change(TimeSpan.Zero, TimeSpan.FromSeconds(5));
                
                // Get baseline of current processes
                await UpdateProcessBaselineAsync();
                
                // Start file system move detector for real-time move detection
                if (_fileMoveDetector != null)
                {
                    _logger?.LogEvent("[MOVE DETECTION] Starting file system move detector", "FileAccessInterceptor");
                    _fileMoveDetector.StartMonitoring();
                    _logger?.LogEvent("[MOVE DETECTION] File system move detector started successfully", "FileAccessInterceptor");
                }
                else
                {
                    _logger?.LogEvent("[MOVE DETECTION] WARNING: File system move detector is null", "FileAccessInterceptor", LogLevel.Warning);
                }
                
                _logger?.LogEvent("FileAccessInterceptor monitoring started", "FileAccessInterceptor");
            }
            catch (Exception ex)
            {
                _isMonitoring = false;
                _logger?.LogEvent($"Error starting file access monitoring: {ex.Message}", "FileAccessInterceptor", LogLevel.Error);
                throw;
            }
        }

        /// <summary>
        /// Stops monitoring file access operations.
        /// </summary>
        public async Task StopMonitoringAsync()
        {
            if (!_isMonitoring)
                return;

            try
            {
                _isMonitoring = false;
                _monitoringTimer?.Change(Timeout.Infinite, Timeout.Infinite);
                
                // Stop file system move detector
                if (_fileMoveDetector != null)
                {
                    _fileMoveDetector.StopMonitoring();
                }
                
                lock (_lockObject)
                {
                    _trackedProcesses.Clear();
                }
                
                _logger?.LogEvent("FileAccessInterceptor monitoring stopped", "FileAccessInterceptor");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error stopping file access monitoring: {ex.Message}", "FileAccessInterceptor", LogLevel.Error);
            }
        }

        /// <summary>
        /// Adds a process to the authorized list for vault file access.
        /// </summary>
        /// <param name="processPath">Full path to the authorized process executable</param>
        public void AddAuthorizedProcess(string processPath)
        {
            if (!string.IsNullOrEmpty(processPath))
            {
                lock (_lockObject)
                {
                    _authorizedProcesses.Add(processPath.ToLowerInvariant());
                }
            }
        }

        /// <summary>
        /// Removes a process from the authorized list.
        /// </summary>
        /// <param name="processPath">Full path to the process executable</param>
        public void RemoveAuthorizedProcess(string processPath)
        {
            if (!string.IsNullOrEmpty(processPath))
            {
                lock (_lockObject)
                {
                    _authorizedProcesses.Remove(processPath.ToLowerInvariant());
                }
            }
        }

        /// <summary>
        /// Manually checks if a specific file operation should be allowed.
        /// This can be called by other components to validate file operations.
        /// </summary>
        /// <param name="filePath">Path to the file being accessed</param>
        /// <param name="processId">ID of the process attempting access</param>
        /// <param name="accessType">Type of access being attempted</param>
        /// <returns>True if the access should be allowed</returns>
        public async Task<bool> ValidateFileAccessAsync(string filePath, uint processId, FileAccessType accessType)
        {
            try
            {
                // If file is not in vault, allow access
                if (!IsFileInVault(filePath))
                    return true;

                // Get process information
                string processPath = await GetProcessPathAsync(processId);
                if (string.IsNullOrEmpty(processPath))
                {
                    _logger?.LogEvent($"Unable to determine process path for PID {processId}");
                    return false; // Deny if we can't identify the process
                }

                // Check if process is authorized
                bool isAuthorized = IsAuthorizedProcess(processPath);
                
                // Log the access attempt
                _logger?.LogEvent($"File access validation: {processPath} -> {filePath} ({accessType}) - {(isAuthorized ? "ALLOWED" : "DENIED")}");

                // Fire event for UI handling if access is denied
                if (!isAuthorized)
                {
                    FileAccessViolationDetected?.Invoke(this, new FileAccessViolationEventArgs
                    {
                        FilePath = filePath,
                        ProcessPath = processPath,
                        ProcessId = processId,
                        AccessType = accessType,
                        Timestamp = DateTime.Now
                    });
                }
                else
                {
                    // Fire event for allowed vault access (for logging purposes)
                    VaultFileAccessed?.Invoke(this, new FileAccessEventArgs
                    {
                        FilePath = filePath,
                        ProcessPath = processPath,
                        ProcessId = processId,
                        AccessType = accessType,
                        Timestamp = DateTime.Now
                    });
                }

                return isAuthorized;
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error validating file access: {ex.Message}");
                return false; // Deny access on error
            }
        }

        
        /// <summary>
        /// Integrated file copy violation detection with MainWindow authorization lists (Requirements 1, 3 & 4)
        /// This method connects with MainWindow's authorization management for complete integration
        /// </summary>
        /// <param name="mainWindow">Reference to MainWindow for authorization list access</param>
        private async Task CheckForFileCopyViolationsIntegratedAsync(MainWindow? mainWindow)
        {
            try
            {
                if (!Directory.Exists(_vaultPath))
                    return;

                // Get all files currently in the vault
                var vaultFiles = Directory.GetFiles(_vaultPath, "*", SearchOption.AllDirectories)
                    .Select(f => new { Path = f, Name = Path.GetFileName(f), Size = new FileInfo(f).Length })
                    .ToList();

                if (vaultFiles.Count == 0)
                    return; // No vault files to check

                // Get monitored locations (same as original method)
                var monitoredLocations = new List<string>();
                var commonDestinations = new[]
                {
                    Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
                    Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                    Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
                    Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
                    Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "OneDrive"),
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
                };
                
                monitoredLocations.AddRange(commonDestinations.Where(d => !string.IsNullOrEmpty(d) && Directory.Exists(d)));
                
                // Add drive monitoring
                try
                {
                    var drives = DriveInfo.GetDrives()
                        .Where(d => d.IsReady && (d.DriveType == DriveType.Fixed || d.DriveType == DriveType.Removable))
                        .ToList();
                    
                    foreach (var drive in drives)
                    {
                        try
                        {
                            var driveRoot = drive.RootDirectory.FullName;
                            if (!monitoredLocations.Contains(driveRoot))
                                monitoredLocations.Add(driveRoot);
                            
                            var accessibleDirectories = GetAccessibleDirectories(driveRoot, maxDepth: 3);
                            foreach (var dir in accessibleDirectories)
                            {
                                if (!monitoredLocations.Contains(dir) && 
                                    !dir.StartsWith(_vaultPath, StringComparison.OrdinalIgnoreCase))
                                {
                                    monitoredLocations.Add(dir);
                                }
                            }
                        }
                        catch (Exception driveEx)
                        {
                            _logger?.LogEvent($"Error scanning drive {drive.Name}: {driveEx.Message}", "FileAccessInterceptor", LogLevel.Warning);
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger?.LogEvent($"Error in integrated drive enumeration: {ex.Message}", "FileAccessInterceptor", LogLevel.Warning);
                }

                // Check monitored locations for unauthorized copies
                foreach (var location in monitoredLocations.Where(Directory.Exists).Take(50))
                {
                    try
                    {
                        var destinationFiles = Directory.GetFiles(location, "*", SearchOption.TopDirectoryOnly)
                            .Select(f => new { Path = f, Name = Path.GetFileName(f), Size = new FileInfo(f).Length })
                            .ToList();

                        foreach (var vaultFile in vaultFiles)
                        {
                            var potentialCopy = destinationFiles.FirstOrDefault(d => 
                                d.Name.Equals(vaultFile.Name, StringComparison.OrdinalIgnoreCase) && 
                                d.Size == vaultFile.Size);

                            if (potentialCopy != null)
                            {
                                string filePath = potentialCopy.Path;
                                
                                // Requirements 1 & 4: Use MainWindow's authorization management
                                bool isAuthorized = false;
                                bool isPending = false;
                                
                                if (mainWindow != null)
                                {
                                    try
                                    {
                                        // Check authorization using MainWindow's methods
                                        isAuthorized = mainWindow.IsFileCopyAuthorizedPublic(filePath);
                                        isPending = mainWindow.IsFilePendingAuthorizationPublic(filePath);
                                    }
                                    catch (Exception authEx)
                                    {
                                        _logger?.LogEvent($"Error checking authorization for {filePath}: {authEx.Message}", "FileAccessInterceptor", LogLevel.Warning);
                                    }
                                }
                                
                                // Skip if already authorized or pending
                                if (isAuthorized)
                                {
                                    continue; // Silently allow authorized copies
                                }
                                
                                if (isPending)
                                {
                                    continue; // Skip files already pending user decision
                                }
                                
                                // New unauthorized copy detected - add to pending and fire event
                                if (mainWindow != null)
                                {
                                    try
                                    {
                                        mainWindow.AddPendingFileCopyPublic(filePath);
                                    }
                                    catch (Exception pendingEx)
                                    {
                                        _logger?.LogEvent($"Error adding to pending list {filePath}: {pendingEx.Message}", "FileAccessInterceptor", LogLevel.Warning);
                                    }
                                }
                                
                                // Log detection
                                _logger?.LogEvent($"INTEGRATED UNAUTHORIZED COPY DETECTED: {vaultFile.Name} found at {filePath}", "FileAccessInterceptor", LogLevel.Warning);

                                // Get file modification time
                                DateTime lastModified = DateTime.MinValue;
                                try
                                {
                                    lastModified = File.GetLastWriteTime(filePath);
                                }
                                catch
                                {
                                    lastModified = DateTime.Now;
                                }

                                // Fire the unauthorized copy detection event
                                UnauthorizedFileCopyDetected?.Invoke(this, new UnauthorizedFileCopyEventArgs
                                {
                                    FilePath = filePath,
                                    FileName = vaultFile.Name,
                                    FileSize = vaultFile.Size,
                                    LastModified = lastModified,
                                    Timestamp = DateTime.Now
                                });

                                return; // Process one violation at a time for better UX
                            }
                        }
                    }
                    catch
                    {
                        // Skip inaccessible locations
                        continue;
                    }
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error in integrated file copy violation check: {ex.Message}", "FileAccessInterceptor", LogLevel.Error);
            }
        }
        #endregion

        #region Private Methods - Core Logic
        /// <summary>
        /// Timer callback that periodically scans for processes accessing vault files.
        /// This is our main detection mechanism since we're avoiding kernel-level hooks.
        /// </summary>
        /// <param name="state">Timer state (not used)</param>
        private async void MonitorProcessesCallback(object? state)
        {
            if (!_isMonitoring)
                return;

            try
            {
                // Use ConfigureAwait(false) to avoid potential deadlocks
                await ScanForVaultAccessAsync().ConfigureAwait(false);
                
                // Requirements 1, 3 & 4: Integrated file copy violation detection
                // Get reference to MainWindow for authorization lists
                MainWindow? mainWindow = null;
                try
                {
                    // Find the main window to access authorization methods
                    await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                    {
                        mainWindow = System.Windows.Application.Current.MainWindow as MainWindow;
                    });
                }
                catch
                {
                    // If we can't get the MainWindow, use basic checking
                }
                
                // Call the enhanced file copy violation check with authorization integration
                await CheckForFileCopyViolationsIntegratedAsync(mainWindow).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                try
                {
                    _logger?.LogEvent($"Error in process monitoring: {ex.Message}");
                }
                catch
                {
                    // Ignore logging errors to prevent cascading failures
                }
            }
        }

        /// <summary>
        /// Scans all running processes to identify those that might be accessing vault files
        /// and detects screenshot tools for termination.
        /// This method uses heuristics since we can't directly hook file system calls safely.
        /// </summary>
        private async Task ScanForVaultAccessAsync()
        {
            try
            {
                var processes = Process.GetProcesses();
                var suspiciousActivities = new List<ProcessActivity>();
                var screenshotProcesses = new List<Process>();

                foreach (var process in processes)
                {
                    try
                    {
                        if (process.HasExited)
                            continue;

                        // Check for screenshot tools first and add to termination list
                        if (IsScreenshotProcess(process))
                        {
                            screenshotProcesses.Add(process);
                            continue; // Don't dispose yet, we need it for termination
                        }

                        // Check if this process might be accessing vault files
                        var activity = await AnalyzeProcessActivityAsync(process).ConfigureAwait(false);
                        if (activity != null)
                        {
                            suspiciousActivities.Add(activity);
                        }
                    }
                    catch (Exception ex)
                    {
                        // Ignore individual process errors (access denied, etc.)
                        // Log only critical errors to prevent spam
                        if (ex is UnauthorizedAccessException || ex is System.ComponentModel.Win32Exception)
                        {
                            continue; // Expected errors when accessing system processes
                        }
                        try
                        {
                            _logger?.LogEvent($"Unexpected error analyzing process {process?.Id}: {ex.Message}");
                        }
                        catch { }
                    }
                    finally
                    {
                        try
                        {
                            // Only dispose if it's not a screenshot process (we need those for termination)
                            if (!screenshotProcesses.Contains(process))
                            {
                                process?.Dispose();
                            }
                        }
                        catch { }
                    }
                }

                // Handle screenshot processes with authorization dialog
                await HandleScreenshotProcessesAsync(screenshotProcesses).ConfigureAwait(false);

                // Process any suspicious activities found
                await ProcessSuspiciousActivitiesAsync(suspiciousActivities).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error scanning for vault access: {ex.Message}");
            }
        }

        /// <summary>
        /// Analyzes a specific process to determine if it might be accessing vault files.
        /// Uses various heuristics like process name, working directory, and recent file activity.
        /// </summary>
        /// <param name="process">Process to analyze</param>
        /// <returns>ProcessActivity if suspicious activity detected, null otherwise</returns>
        private async Task<ProcessActivity> AnalyzeProcessActivityAsync(Process process)
        {
            try
            {
                uint processId = (uint)process.Id;
                string processPath = process.MainModule?.FileName;

                if (string.IsNullOrEmpty(processPath))
                    return null;

        // Skip our own process, parent processes, and system processes
        if (processId == GetCurrentProcessId() || IsSelfOrParentProcess(processPath) || IsSystemProcess(process))
            return null;

                // Check if process is known to handle files that could access vault content
                bool isFileHandler = IsFileHandlingProcess(processPath);
                bool hasVaultAccess = false;

                if (isFileHandler)
                {
                    // For file handling processes, check if they have any handles to vault files
                    hasVaultAccess = await CheckProcessVaultAccessAsync(process).ConfigureAwait(false);
                }

                // Check if process working directory is in vault
                bool workingDirInVault = IsWorkingDirectoryInVault(process);

                if (hasVaultAccess || workingDirInVault)
                {
                    // Track this process
                    var processInfo = new ProcessInfo
                    {
                        ProcessId = processId,
                        ProcessPath = processPath,
                        StartTime = process.StartTime,
                        LastAccessTime = DateTime.Now
                    };

                    _trackedProcesses.AddOrUpdate(processId, processInfo, (key, existing) =>
                    {
                        existing.LastAccessTime = DateTime.Now;
                        return existing;
                    });

                    return new ProcessActivity
                    {
                        ProcessId = processId,
                        ProcessPath = processPath,
                        ActivityType = hasVaultAccess ? "FileAccess" : "WorkingDirVault",
                        Timestamp = DateTime.Now
                    };
                }

                return null;
            }
            catch (Exception ex)
            {
                try
                {
                    _logger?.LogEvent($"Error analyzing process {process?.Id}: {ex.Message}");
                }
                catch { }
                return null;
            }
        }

        /// <summary>
        /// Checks if a process has any open handles to files in the vault.
        /// This is a simplified implementation - in production, you'd use more sophisticated methods.
        /// </summary>
        /// <param name="process">Process to check</param>
        /// <returns>True if the process appears to be accessing vault files</returns>
        private async Task<bool> CheckProcessVaultAccessAsync(Process process)
        {
            try
            {
                // Phase 2: Heuristic detection - reactive approach with periodic scanning
                // TODO Phase 3: Add real-time file access interception with EasyHook or similar
                // TODO Phase 4: Implement actual file handle enumeration and vault file correlation
                // This is a heuristic approach since we can't easily enumerate file handles
                // In a production system, you might use tools like Process Monitor's API
                // or more advanced techniques

                // Check if the process has recently opened files (by checking file system activity)
                // For now, we'll use a simple heuristic based on process name and behavior

                string processName = Path.GetFileNameWithoutExtension(process.ProcessName).ToLowerInvariant();

                // Phase 2: Basic heuristic detection by process name - intentional false positives for maximum coverage
                // TODO Phase 4: Replace with sophisticated process behavior analysis and file handle enumeration
                // TODO Phase 5: Integrate with app-specific APIs and process tree analysis for reduced false positives
                var fileProcesses = _settingsManager.CurrentSettings.FileProcessesBlacklist;

                if (fileProcesses.Any(p => processName.Contains(p)))
                {
                    // Phase 2: Intentional broad detection - assumes access based on process type
                    // TODO Phase 4: Check actual file handles and memory-mapped files for precise detection
                    // For known file handlers, assume they might be accessing vault content
                    // In a more sophisticated implementation, you'd check their actual file handles
                    return true;
                }

                return false;
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error checking vault access for process {process.Id}: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Processes a list of suspicious activities, determining which ones constitute violations.
        /// </summary>
        /// <param name="activities">List of suspicious process activities</param>
        private async Task ProcessSuspiciousActivitiesAsync(List<ProcessActivity> activities)
        {
            foreach (var activity in activities)
            {
                try
                {
                    bool isAuthorized = IsAuthorizedProcess(activity.ProcessPath);
                    
                    // FIXED Issue #1: Monitor and log all vault file access operations without triggering alerts immediately
                    // Only unauthorized processes attempting risky operations like copying files outside vault should trigger alerts
                    // Normal file opening/reading should be logged for monitoring purposes only
                    
                    if (!isAuthorized && activity.ActivityType == "FileAccess")
                    {
                        // Log for monitoring purposes - don't trigger alert for normal file opening
                        _logger?.LogEvent($"VAULT FILE ACCESS MONITORED: {activity.ProcessPath} accessing vault files (logged for monitoring)", "FileAccessInterceptor");
                        
                        // Fire informational event for logging (not violation alert)
                        VaultFileAccessed?.Invoke(this, new FileAccessEventArgs
                        {
                            FilePath = _vaultPath,
                            ProcessPath = activity.ProcessPath,
                            ProcessId = activity.ProcessId,
                            AccessType = FileAccessType.Read,
                            Timestamp = activity.Timestamp
                        });
                        
                        // Only trigger violation alert if process is attempting to copy files outside vault
                        // This is handled by CheckForFileCopyViolationsIntegratedAsync method
                    }
                    else if (isAuthorized || activity.ActivityType == "WorkingDirVault")
                    {
                        // Authorized access or normal vault operations - just log for monitoring
                        _logger?.LogEvent($"Authorized vault file access: {activity.ProcessPath}", "FileAccessInterceptor");
                        
                        VaultFileAccessed?.Invoke(this, new FileAccessEventArgs
                        {
                            FilePath = _vaultPath,
                            ProcessPath = activity.ProcessPath,
                            ProcessId = activity.ProcessId,
                            AccessType = FileAccessType.Read,
                            Timestamp = activity.Timestamp
                        });
                    }
                    // All file handler operations are now logged for monitoring, alerts only for actual file copying violations
                }
                catch (Exception ex)
                {
                    _logger?.LogEvent($"Error processing suspicious activity: {ex.Message}");
                }
            }
        }

        /// <summary>
        /// Updates the baseline of currently running processes.
        /// This helps identify new processes that start after monitoring begins.
        /// </summary>
        private async Task UpdateProcessBaselineAsync()
        {
            try
            {
                var processes = Process.GetProcesses();
                
                foreach (var process in processes)
                {
                    try
                    {
                        if (!process.HasExited && process.MainModule != null)
                        {
                            uint processId = (uint)process.Id;
                            string processPath = process.MainModule.FileName;

                            var processInfo = new ProcessInfo
                            {
                                ProcessId = processId,
                                ProcessPath = processPath,
                                StartTime = process.StartTime,
                                LastAccessTime = DateTime.Now
                            };

                            _trackedProcesses.TryAdd(processId, processInfo);
                        }
                    }
                    catch
                    {
                        // Ignore errors for individual processes
                        continue;
                    }
                    finally
                    {
                        process.Dispose();
                    }
                }

                _logger?.LogEvent($"Process baseline updated: {_trackedProcesses.Count} processes tracked");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error updating process baseline: {ex.Message}");
            }
        }
        #endregion

        #region Helper Methods
        /// <summary>
        /// Checks if a file path is within the vault directory.
        /// </summary>
        /// <param name="filePath">File path to check</param>
        /// <returns>True if the file is in the vault</returns>
        private bool IsFileInVault(string filePath)
        {
            if (string.IsNullOrEmpty(filePath) || string.IsNullOrEmpty(_vaultPath))
                return false;

            try
            {
                string fullPath = Path.GetFullPath(filePath);
                string fullVaultPath = Path.GetFullPath(_vaultPath);
                
                return fullPath.StartsWith(fullVaultPath, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Checks if a process is authorized to access vault files.
        /// </summary>
        /// <param name="processPath">Full path to the process executable</param>
        /// <returns>True if the process is authorized</returns>
        private bool IsAuthorizedProcess(string processPath)
        {
            if (string.IsNullOrEmpty(processPath))
                return false;

            lock (_lockObject)
            {
                return _authorizedProcesses.Contains(processPath.ToLowerInvariant());
            }
        }

        /// <summary>
        /// Determines if a process is a file handling application.
        /// </summary>
        /// <param name="processPath">Path to the process executable</param>
        /// <returns>True if the process typically handles files</returns>
        private bool IsFileHandlingProcess(string processPath)
        {
            if (string.IsNullOrEmpty(processPath))
                return false;

            string processName = Path.GetFileNameWithoutExtension(processPath).ToLowerInvariant();
            
            // Phase 2: Simple name-based process classification - intentionally broad for detection coverage
            // TODO Phase 4: Replace with process capability analysis, COM interface detection, and behavioral profiling
            // TODO Phase 5: Add application fingerprinting and API usage pattern recognition
            var fileHandlers = _settingsManager.CurrentSettings.FileHandlersMonitoringList;

            return fileHandlers.Any(handler => processName.Contains(handler));
        }

        /// <summary>
        /// Checks if a process is the current application or a parent/development process that should be excluded.
        /// This prevents the application from flagging itself or its development environment.
        /// </summary>
        /// <param name="processPath">Path to the process executable</param>
        /// <returns>True if it's a self or parent process that should be excluded</returns>
        private bool IsSelfOrParentProcess(string processPath)
        {
            try
            {
                if (string.IsNullOrEmpty(processPath))
                    return false;

                // Get the current application's executable path
                string currentAppPath = System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName;
                if (!string.IsNullOrEmpty(currentAppPath) && 
                    string.Equals(processPath, currentAppPath, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                // Check if it's a development environment that might be running this application
                string processName = Path.GetFileNameWithoutExtension(processPath).ToLowerInvariant();
                var developmentProcesses = new[] { "code", "devenv", "visual studio", "vstestconsole" };
                
                if (Array.Exists(developmentProcesses, p => processName.Contains(p)))
                {
                    // Additional check: see if this development process has our application as a child process
                    // This is a heuristic to avoid false exclusions
                    try
                    {
                        var currentProcess = System.Diagnostics.Process.GetCurrentProcess();
                        var allProcesses = System.Diagnostics.Process.GetProcesses();
                        
                        // Check if any process with our name is running (indicating we're in development)
                        bool ourAppIsRunning = Array.Exists(allProcesses, 
                            p => p.ProcessName.Equals(currentProcess.ProcessName, StringComparison.OrdinalIgnoreCase));
                        
                        if (ourAppIsRunning)
                        {
                            _logger?.LogEvent($"Excluding development process from monitoring: {processPath}", "FileAccessInterceptor");
                            return true;
                        }
                    }
                    catch { /* Ignore errors in parent process detection */ }
                }

                return false;
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error in self-exclusion check: {ex.Message}", "FileAccessInterceptor");
                return false;
            }
        }

        /// <summary>
        /// Checks if a process is a system process that should be ignored.
        /// </summary>
        /// <param name="process">Process to check</param>
        /// <returns>True if it's a system process</returns>
        private bool IsSystemProcess(Process process)
        {
            try
            {
                string processName = process.ProcessName.ToLowerInvariant();
                var systemProcesses = new[] 
                {
                    "system", "csrss", "winlogon", "services", "lsass", "svchost",
                    "dwm", "explorer", "conhost", "dllhost", "rundll32"
                };

                return Array.Exists(systemProcesses, p => processName == p);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Checks if a process's working directory is within the vault.
        /// </summary>
        /// <param name="process">Process to check</param>
        /// <returns>True if working directory is in vault</returns>
        private bool IsWorkingDirectoryInVault(Process process)
        {
            try
            {
                string workingDir = process.StartInfo.WorkingDirectory;
                if (string.IsNullOrEmpty(workingDir))
                    return false;

                return workingDir.StartsWith(_vaultPath, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Recursively scans for accessible directories up to a specified depth.
        /// This ensures comprehensive monitoring across all drives and folders.
        /// Issue #2: Enable monitoring of files copied to ANY folder, not just common ones.
        /// </summary>
        /// <param name="rootPath">Root path to start scanning from</param>
        /// <param name="maxDepth">Maximum depth to scan (prevents infinite recursion)</param>
        /// <returns>List of accessible directory paths</returns>
        private List<string> GetAccessibleDirectories(string rootPath, int maxDepth = 2)
        {
            var accessibleDirs = new List<string>();
            
            if (maxDepth <= 0 || string.IsNullOrEmpty(rootPath))
                return accessibleDirs;
                
            try
            {
                if (!Directory.Exists(rootPath))
                    return accessibleDirs;
                    
                // Add the current directory
                accessibleDirs.Add(rootPath);
                
                // Get subdirectories (with error handling for access denied)
                try
                {
                    var subdirs = Directory.GetDirectories(rootPath)
                                          .Take(20) // Limit to prevent performance issues
                                          .ToList();
                                          
                    foreach (var subdir in subdirs)
                    {
                        try
                        {
                            // Skip system/hidden directories that are likely inaccessible
                            var dirInfo = new DirectoryInfo(subdir);
                            if (dirInfo.Attributes.HasFlag(FileAttributes.System) ||
                                dirInfo.Attributes.HasFlag(FileAttributes.Hidden))
                            {
                                continue;
                            }
                            
                            // Skip common system directories that we shouldn't monitor
                            var dirName = Path.GetFileName(subdir).ToLowerInvariant();
                            if (dirName.StartsWith("$") || // System directories like $Recycle.Bin
                                dirName == "system volume information" ||
                                dirName == "recovery" ||
                                dirName.Contains("windows"))
                            {
                                continue;
                            }
                            
                            // Recursively add accessible directories
                            var nestedDirs = GetAccessibleDirectories(subdir, maxDepth - 1);
                            accessibleDirs.AddRange(nestedDirs);
                        }
                        catch
                        {
                            // Skip inaccessible subdirectories
                            continue;
                        }
                    }
                }
                catch
                {
                    // If we can't enumerate subdirectories, just return the root path
                }
            }
            catch
            {
                // If we can't access the root path at all, return empty list
                return new List<string>();
            }
            
            return accessibleDirs;
        }
        
        /// <summary>
        /// Gets the executable path of a process by its ID.
        /// </summary>
        /// <param name="processId">Process ID to query</param>
        /// <returns>Full path to the process executable</returns>
        private async Task<string> GetProcessPathAsync(uint processId)
        {
            IntPtr processHandle = IntPtr.Zero;
            try
            {
                processHandle = OpenProcess(PROCESS_QUERY_INFORMATION | PROCESS_VM_READ, false, processId);
                if (processHandle == IntPtr.Zero)
                    return null;

                var pathBuffer = new StringBuilder(1024);
                uint result = GetModuleFileNameEx(processHandle, IntPtr.Zero, pathBuffer, pathBuffer.Capacity);
                
                return result > 0 ? pathBuffer.ToString() : null;
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error getting process path for PID {processId}: {ex.Message}");
                return null;
            }
            finally
            {
                if (processHandle != IntPtr.Zero)
                    CloseHandle(processHandle);
            }
        }

        /// <summary>
        /// Detects if a process is a screenshot tool based on the blacklist from settings.
        /// </summary>
        /// <param name="process">Process to check</param>
        /// <returns>True if the process is a screenshot tool that should be terminated</returns>
        private bool IsScreenshotProcess(Process process)
        {
            try
            {
                if (process == null || process.HasExited)
                    return false;

                string processName = process.ProcessName.ToLowerInvariant();
                string processPath = string.Empty;
                
                try
                {
                    processPath = process.MainModule?.FileName?.ToLowerInvariant() ?? string.Empty;
                }
                catch
                {
                    // If we can't get the path, just use the process name
                }

                // Get screenshot processes blacklist from settings
                var screenshotBlacklist = _settingsManager?.CurrentSettings?.ScreenshotToolsBlacklist ?? new List<string>();

                // Check if the process name or path matches any blacklisted screenshot tool
                foreach (var blacklistedProcess in screenshotBlacklist)
                {
                    var blacklistedName = blacklistedProcess.ToLowerInvariant();
                    
                    // Check both process name and executable path
                    if (processName.Contains(blacklistedName) || 
                        (!string.IsNullOrEmpty(processPath) && processPath.Contains(blacklistedName)))
                    {
                        _logger?.LogEvent($"Screenshot process detected: {processName} ({processPath})", "FileAccessInterceptor", LogLevel.Warning);
                        return true;
                    }
                }

                return false;
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error checking if process is screenshot tool: {ex.Message}", "FileAccessInterceptor", LogLevel.Error);
                return false;
            }
        }

        /// <summary>
        /// Handles detected screenshot processes using UnauthorizedScreenShotDialog
        /// Prevents multiple dialogs for the same process using tracking mechanism
        /// </summary>
        /// <param name="screenshotProcesses">List of screenshot processes to handle</param>
        private async Task HandleScreenshotProcessesAsync(List<Process> screenshotProcesses)
        {
            if (screenshotProcesses == null || screenshotProcesses.Count == 0)
                return;

            foreach (var process in screenshotProcesses)
            {
                try
                {
                    if (process == null || process.HasExited)
                        continue;

                    uint processId = (uint)process.Id;
                    
                    // Check if screenshots are temporarily authorized globally
                    if (UnauthorizedScreenShotDialog.IsTemporarilyAuthorized())
                    {
                        _logger?.LogEvent($"Screenshot process allowed due to temporary authorization: {process.ProcessName}", "FileAccessInterceptor");
                        continue;
                    }

                    // Check if this specific process is already being handled or has been decided upon
                    if (_flaggedScreenshotProcesses.TryGetValue(processId, out var existingInfo))
                    {
                        // Update last seen time
                        existingInfo.LastSeenTime = DateTime.Now;
                        
                        // If user already made a decision, respect it
                        if (existingInfo.Status == ScreenshotProcessStatus.UserAuthorized)
                        {
                            _logger?.LogEvent($"Screenshot process {process.ProcessName} already authorized by user", "FileAccessInterceptor");
                            continue;
                        }
                        else if (existingInfo.Status == ScreenshotProcessStatus.UserDenied)
                        {
                            // User already denied - terminate if still running
                            _logger?.LogEvent($"Screenshot process {process.ProcessName} already denied by user - attempting termination", "FileAccessInterceptor");
                            await TerminateProcessAsync(process, process.ProcessName, (int)processId, existingInfo.ProcessPath);
                            continue;
                        }
                        else if (existingInfo.Status == ScreenshotProcessStatus.PendingUserDecision)
                        {
                            // Still pending - don't show another dialog
                            _logger?.LogEvent($"Screenshot process {process.ProcessName} already pending user decision - skipping dialog", "FileAccessInterceptor");
                            continue;
                        }
                    }

                    string processName = process.ProcessName;
                    string processPath = string.Empty;
                    
                    try
                    {
                        processPath = process.MainModule?.FileName ?? "Unknown";
                    }
                    catch
                    {
                        processPath = "Access Denied";
                    }

                    // First time seeing this process - add to tracking and mark as pending
                    var screenshotInfo = new ScreenshotProcessInfo
                    {
                        ProcessId = processId,
                        ProcessName = processName,
                        ProcessPath = processPath,
                        FirstDetectedTime = DateTime.Now,
                        LastSeenTime = DateTime.Now,
                        Status = ScreenshotProcessStatus.PendingUserDecision
                    };
                    
                    _flaggedScreenshotProcesses.AddOrUpdate(processId, screenshotInfo, (key, existing) =>
                    {
                        existing.LastSeenTime = DateTime.Now;
                        return existing;
                    });

                    _logger?.LogEvent($"Screenshot software detected (first time): {processName} ({processPath})", "FileAccessInterceptor", LogLevel.Warning);

                    // Show authorization dialog on UI thread
                    ScreenshotAuthorizationResult result = ScreenshotAuthorizationResult.Deny;
                    
                    await Application.Current?.Dispatcher.InvokeAsync(() =>
                    {
                        try
                        {
                            result = UnauthorizedScreenShotDialog.ShowScreenshotDialog(
                                "Screenshot Software", 
                                $"{processName} ({processPath})",
                                _mainWindow);
                        }
                        catch (Exception ex)
                        {
                            _logger?.LogEvent($"Error showing screenshot dialog: {ex.Message}", "FileAccessInterceptor", LogLevel.Error);
                            result = ScreenshotAuthorizationResult.Deny;
                        }
                    });

                    // Update tracking based on user's decision
                    if (_flaggedScreenshotProcesses.TryGetValue(processId, out var trackingInfo))
                    {
                        if (result == ScreenshotAuthorizationResult.TemporarilyAuthorized)
                        {
                            trackingInfo.Status = ScreenshotProcessStatus.UserAuthorized;
                            trackingInfo.AuthorizedUntil = DateTime.Now.AddSeconds(30); // Match authorization duration
                            _logger?.LogEvent($"Screenshot software {processName} - User decision: AUTHORIZED (30 seconds)", "FileAccessInterceptor");
                        }
                        else
                        {
                            trackingInfo.Status = ScreenshotProcessStatus.UserDenied;
                            _logger?.LogEvent($"Screenshot software {processName} - User decision: DENIED - Terminating process", "FileAccessInterceptor");
                            
                            // Terminate the process as user denied access
                            await TerminateProcessAsync(process, processName, (int)processId, processPath);
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger?.LogEvent($"Error handling screenshot process: {ex.Message}", "FileAccessInterceptor", LogLevel.Error);
                }
                finally
                {
                    // Always dispose of the process object
                    try
                    {
                        process?.Dispose();
                    }
                    catch { }
                }
            }
            
            // Clean up expired entries from tracking
            await CleanupExpiredScreenshotProcesses();
        }
        
        /// <summary>
        /// Cleans up expired screenshot process entries from tracking
        /// </summary>
        private async Task CleanupExpiredScreenshotProcesses()
        {
            try
            {
                var expiredProcesses = new List<uint>();
                var now = DateTime.Now;
                
                // Find processes that haven't been seen for more than 2 minutes or have expired authorization
                foreach (var kvp in _flaggedScreenshotProcesses)
                {
                    var processInfo = kvp.Value;
                    
                    // Remove if not seen for 2 minutes (process likely terminated)
                    if (now - processInfo.LastSeenTime > TimeSpan.FromMinutes(2))
                    {
                        expiredProcesses.Add(kvp.Key);
                        continue;
                    }
                    
                    // Remove if authorization has expired
                    if (processInfo.Status == ScreenshotProcessStatus.UserAuthorized &&
                        processInfo.AuthorizedUntil.HasValue &&
                        now > processInfo.AuthorizedUntil.Value)
                    {
                        expiredProcesses.Add(kvp.Key);
                        continue;
                    }
                }
                
                // Remove expired processes from tracking
                foreach (var processId in expiredProcesses)
                {
                    if (_flaggedScreenshotProcesses.TryRemove(processId, out var removedInfo))
                    {
                        _logger?.LogEvent($"Cleaned up expired screenshot process tracking: {removedInfo.ProcessName} (PID: {processId})", "FileAccessInterceptor");
                    }
                }
                
                if (expiredProcesses.Count > 0)
                {
                    _logger?.LogEvent($"Cleaned up {expiredProcesses.Count} expired screenshot process entries", "FileAccessInterceptor");
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error cleaning up expired screenshot processes: {ex.Message}", "FileAccessInterceptor", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Terminates a specific process
        /// </summary>
        private async Task TerminateProcessAsync(Process process, string processName, int processId, string processPath)
        {
            try
            {
                _logger?.LogEvent($"TERMINATING SCREENSHOT PROCESS: {processName} (PID: {processId}) - {processPath}", "FileAccessInterceptor", LogLevel.Warning);

                // First try graceful termination
                if (!process.CloseMainWindow())
                {
                    // If graceful close fails, wait a bit and then force kill
                    await Task.Delay(1000);
                    if (!process.HasExited)
                    {
                        process.Kill();
                        _logger?.LogEvent($"Screenshot process forcibly terminated: {processName} (PID: {processId})", "FileAccessInterceptor", LogLevel.Warning);
                    }
                }
                else
                {
                    _logger?.LogEvent($"Screenshot process gracefully closed: {processName} (PID: {processId})", "FileAccessInterceptor");
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Failed to terminate screenshot process {processName} (PID: {processId}): {ex.Message}", "FileAccessInterceptor", LogLevel.Error);
            }
        }
        #endregion

        #region IDisposable Implementation
        /// <summary>
        /// Releases all resources used by the FileAccessInterceptor.
        /// </summary>
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        /// <summary>
        /// Protected dispose method for proper cleanup.
        /// </summary>
        /// <param name="disposing">True if called from Dispose(), false if from finalizer</param>
        protected virtual void Dispose(bool disposing)
        {
            if (!_disposed)
            {
                if (disposing)
                {
                    // Stop monitoring
                    if (_isMonitoring)
                    {
                        Task.Run(async () => await StopMonitoringAsync()).Wait(1000);
                    }

                    // Dispose managed resources
                    _monitoringTimer?.Dispose();
                    _fileMoveDetector?.Dispose();
                    _trackedProcesses?.Clear();
                    _authorizedProcesses?.Clear();
                }

                _disposed = true;
            }
        }

        /// <summary>
        /// Finalizer to ensure cleanup even if Dispose is not called.
        /// </summary>
        ~FileAccessInterceptor()
        {
            Dispose(false);
        }
        #endregion
    }

    #region Supporting Classes and Enums
    /// <summary>
    /// Types of file access operations.
    /// </summary>
    public enum FileAccessType
    {
        Read,
        Write,
        Copy,
        Move,
        Delete,
        Execute
    }

    /// <summary>
    /// Information about a tracked process.
    /// </summary>
    internal class ProcessInfo
    {
        public uint ProcessId { get; set; }
        public string ProcessPath { get; set; } = null!;
        public DateTime StartTime { get; set; }
        public DateTime LastAccessTime { get; set; }
    }

    /// <summary>
    /// Information about suspicious process activity.
    /// </summary>
    internal class ProcessActivity
    {
        public uint ProcessId { get; set; }
        public string ProcessPath { get; set; } = null!;
        public string ActivityType { get; set; } = null!;
        public DateTime Timestamp { get; set; }
    }

    /// <summary>
    /// Event arguments for file access violation events.
    /// </summary>
    public class FileAccessViolationEventArgs : EventArgs
    {
        public string FilePath { get; set; } = null!;
        public string ProcessPath { get; set; } = null!;
        public uint ProcessId { get; set; }
        public FileAccessType AccessType { get; set; }
        public DateTime Timestamp { get; set; }
    }

    /// <summary>
    /// Event arguments for general file access events.
    /// </summary>
    public class FileAccessEventArgs : EventArgs
    {
        public string FilePath { get; set; } = null!;
        public string ProcessPath { get; set; } = null!;
        public uint ProcessId { get; set; }
        public FileAccessType AccessType { get; set; }
        public DateTime Timestamp { get; set; }
    }
    
    /// <summary>
    /// Event arguments for unauthorized file copy detection events (Requirement 3)
    /// </summary>
    public class UnauthorizedFileCopyEventArgs : EventArgs
    {
        public string FilePath { get; set; } = null!;
        public string FileName { get; set; } = null!;
        public long FileSize { get; set; }
        public DateTime LastModified { get; set; }
        public DateTime Timestamp { get; set; }
    }

    /// <summary>
    /// Information about a flagged screenshot process to prevent multiple dialogs
    /// </summary>
    internal class ScreenshotProcessInfo
    {
        public uint ProcessId { get; set; }
        public string ProcessName { get; set; } = null!;
        public string ProcessPath { get; set; } = null!;
        public DateTime FirstDetectedTime { get; set; }
        public DateTime LastSeenTime { get; set; }
        public ScreenshotProcessStatus Status { get; set; }
        public DateTime? AuthorizedUntil { get; set; }
    }

    /// <summary>
    /// Status of a screenshot process in the tracking system
    /// </summary>
    internal enum ScreenshotProcessStatus
    {
        PendingUserDecision,
        UserAuthorized,
        UserDenied
    }
    #endregion
}
