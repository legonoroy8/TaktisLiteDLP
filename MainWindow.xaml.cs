using System;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;
using System.Windows.Shapes;
using Microsoft.Win32;
using WinForms = System.Windows.Forms;
using Taktis_Lite_DLP;
using System.Collections.Generic;
using System.IO;
using System.Diagnostics;
using System.Security.Principal;
using System.Threading;

namespace TaktisLiteDLP
{
    /// <summary>
    /// Interaction logic for MainWindow.xaml
    /// This class handles the main UI logic and user interactions
    /// </summary>
    public partial class MainWindow : Window
    {
        // Private field to store the selected vault path
        private string? _selectedVaultPath;
        
        // Phase 1: Core vault monitoring components
        private VaultWatcher? _vaultWatcher;
        private Logger? _logger;
        private int _vaultActivityCount = 0;
        
        // Phase 2: Clipboard and File Access monitoring components
        private ClipboardWatcher? _clipboardWatcher;
        private FileAccessInterceptor? _fileAccessInterceptor;
        private int _clipboardViolationCount = 0;
        private int _fileAccessViolationCount = 0;
        
        // Unified File Operation Detection (replaces separate delete and move detectors)
        private FileSystemOperationDetector? _fileOperationDetector;
        private VaultConfiguringProgressDialog? _progressDialog;
        private GitLikeBackupManager? _gitBackupManager;
        
        // Vault configuration tracking
        private string? _lastConfiguredVaultPath;
        private bool _vaultConfigurationCompleted = false;
        
        // Legacy coordination code (kept for FileAccessInterceptor compatibility)
        private readonly HashSet<string> _recentMoveOperations = new HashSet<string>();
        private readonly object _moveDeleteCoordinationLock = new object();
        
        // Settings integration
        private SettingsManager _settingsManager;
        
        // Temporary authorization for "Allow Once" operations
        private HashSet<string> _temporaryAuthorizations = new HashSet<string>();
        
        // UI state tracking
        private bool _masterToggleEnabled = false;
        
        // File copy tracking for deletion (Issue #2 requirement)
        private Dictionary<string, string> _pendingFileDeletions = new Dictionary<string, string>();
        
        // Dialog tracking to prevent multiple dialogs for same process (Issue #2)
        private HashSet<string> _activeAuthorizationDialogs = new HashSet<string>();
        
        // Authorization result tracking for different types (Issues #3-5)
        private Dictionary<string, AuthorizationResult> _processAuthorizations = new Dictionary<string, AuthorizationResult>();
        private Dictionary<string, DateTime> _allowOnceTimestamps = new Dictionary<string, DateTime>();
        
        // Requirement 1: List of authorized file copy paths (cleared monthly on 1st date)
        private readonly HashSet<string> _authorizedFileCopy = new HashSet<string>();
        private DateTime _lastMonthlyCleanup = DateTime.Now;
        
        // Requirement 4: List of pending unauthorized file copies awaiting user decision
        private readonly HashSet<string> _pendingAuthorizedFileCopy = new HashSet<string>();
        
        // Upload dialog monitoring (Phase 3: File Upload Prevention)
        private UploadDialogMonitor? _uploadDialogMonitor;
        
        // Drag and drop detection (Phase 3: Drag Operation Prevention)
        private ProtectedFolderDragDetector? _dragDetector;
        
        // System Tray Management
        private SystemTrayManager? _systemTrayManager;
        private bool _isExitingFromTray = false;
        
        // Bluetooth and USB Registry Blocking (Phase 4: Device Transfer Prevention)
        private BluetoothAndUSBRegistryManager? _bluetoothUsbRegistryManager;
        
        // Auto-update system
        private SimpleUpdateChecker? _updateChecker;
        
        // Sidekick watchdog process management
        private System.Diagnostics.Process? _sidekickProc;
        private System.Timers.Timer? _sidekickMonitor;

        /// <summary>
        /// Constructor - initializes the main window
        /// </summary>
        public MainWindow()
        {
            try
            {
                InitializeComponent();
                
                // Phase 1: Initialize core components
                _logger = new Logger();
                _logger.LogEvent("Taktis Lite DLP started", "MainWindow");
                
                // Initialize settings management
                _settingsManager = SettingsManager.Instance;
                _settingsManager.SettingsChanged += OnSettingsChanged;
                
                // Set initial state based on settings
                bool masterEnabled = _settingsManager.MasterSwitchEnabled;
                _masterToggleEnabled = masterEnabled; // Sync internal state
                
                // Automatically restore last selected vault if available
                RestoreLastSelectedVault();
                
                // Update protection status after vault restoration
                UpdateProtectionStatus(masterEnabled && !string.IsNullOrEmpty(_selectedVaultPath));
                
                // Update toggle UI to match settings state
                UpdateToggleUI(masterEnabled);
                
                // Ensure window is centered on screen
                this.WindowStartupLocation = WindowStartupLocation.CenterScreen;
                
                // Initialize system tray functionality
                InitializeSystemTray();
                
                // Initialize auto-update system
                InitializeUpdateChecker();
                
                // Handle initial window state based on startup settings
                HandleStartupWindowState();
                
                // Validate tray settings integration for debugging
                ValidateTraySettingsIntegration();
                
                // Clear any old clean shutdown sentinel and start sidekick watchdog
                try
                {
                    var sent = GetSentinelPath();
                    if (File.Exists(sent))
                    {
                        File.Delete(sent);
                        _logger?.LogEvent("Cleared old shutdown sentinel", "MainWindow");
                    }
                    StartSidekick();
                }
                catch (Exception sidekickEx)
                {
                    _logger?.LogEvent($"Non-critical error with sidekick: {sidekickEx.Message}", "MainWindow", LogLevel.Warning);
                }
                
                // Register cleanup and window state events
                this.Closing += Window_Closing;
                this.StateChanged += Window_StateChanged;
            }
            catch (Exception ex)
            {
                // Log initialization error and show user-friendly message
                _logger?.LogEvent($"MainWindow initialization error: {ex.Message}", "MainWindow", LogLevel.Error);
                
                MessageBox.Show(
                    $"An error occurred while initializing the application:\n\n{ex.Message}\n\n" +
                    "Please restart the application or contact support if the problem persists.",
                    "Initialization Error",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                
                // Close this window to prevent further issues
                Close();
            }
        }

        #region System Tray Integration
        
        /// <summary>
        /// Initializes the system tray functionality based on user settings
        /// </summary>
        private void InitializeSystemTray()
        {
            try
            {
                if (_settingsManager.ShowTrayOnStartup)
                {
                    // Initialize system tray manager
                    _systemTrayManager = new SystemTrayManager(this, _settingsManager, _logger);
                    
                    // Subscribe to tray events
                    _systemTrayManager.ShowWindowRequested += OnTrayShowWindowRequested;
                    _systemTrayManager.ExitApplicationRequested += OnTrayExitApplicationRequested;
                    
                    // Set up protection status monitoring for tray icon updates
                    _systemTrayManager.UpdateProtectionStatus(_masterToggleEnabled && !string.IsNullOrEmpty(_selectedVaultPath));
                    
                    _logger?.LogEvent("System tray initialized successfully", "MainWindow");
                }
                else
                {
                    _logger?.LogEvent("System tray disabled in settings - not initializing", "MainWindow");
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error initializing system tray: {ex.Message}", "MainWindow", LogLevel.Error);
                // Continue without tray functionality - it's not critical
            }
        }
        
        /// <summary>
        /// Handles the startup window state based on user settings
        /// Ensures proper window initialization for both visible and tray-only startup modes
        /// </summary>
        private void HandleStartupWindowState()
        {
            try
            {
                if (_settingsManager.StartMinimizedToTray && _systemTrayManager != null)
                {
                    // For tray startup: Initialize window properties but keep it hidden
                    // This ensures the window is fully loaded and all components work properly
                    this.WindowState = WindowState.Normal; // Set normal state first
                    this.ShowInTaskbar = false; // Hide from taskbar
                    
                    // Ensure window is positioned properly (but hidden)
                    this.Left = -32000; // Position off-screen
                    this.Top = -32000;
                    
                    // Actually show the window briefly to ensure it's fully initialized
                    this.Show();
                    
                    // Immediately hide it and show tray icon
                    this.Hide();
                    this.ShowInTaskbar = false;
                    _systemTrayManager.ShowTrayIcon();
                    
                    _logger?.LogEvent("Application started minimized to system tray (window initialized but hidden)", "MainWindow");
                    
                    // Show startup notification if notifications are enabled
                    if (_settingsManager.ShowTrayNotifications)
                    {
                        _systemTrayManager.ShowNotification(
                            "Taktis Lite DLP Started", 
                            "Application is running in the background. Click the tray icon to access.", 
                            NotificationType.Info);
                    }
                }
                else
                {
                    // Show window normally
                    this.ShowInTaskbar = true;
                    this.Show();
                    this.WindowState = WindowState.Normal;
                    _logger?.LogEvent("Application started with window visible", "MainWindow");
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error handling startup window state: {ex.Message}", "MainWindow", LogLevel.Error);
                // Fallback to normal window display
                this.ShowInTaskbar = true;
                this.Show();
                this.WindowState = WindowState.Normal;
            }
        }
        
        /// <summary>
        /// Handles window state changes for tray integration
        /// </summary>
        private void Window_StateChanged(object? sender, EventArgs e)
        {
            try
            {
                if (this.WindowState == WindowState.Minimized && _settingsManager.MinimizeToTray)
                {
                    // Hide to system tray when minimized
                    this.Hide();
                    this.ShowInTaskbar = false;
                    _systemTrayManager?.ShowTrayIcon();
                    
                    _logger?.LogEvent("Window minimized to system tray", "MainWindow");
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error handling window state change: {ex.Message}", "MainWindow", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Handles show window requests from the system tray
        /// </summary>
        private void OnTrayShowWindowRequested(object? sender, EventArgs e)
        {
            try
            {
                // Restore window properties for normal display
                this.ShowInTaskbar = true;
                this.Left = (SystemParameters.PrimaryScreenWidth - this.Width) / 2; // Center horizontally
                this.Top = (SystemParameters.PrimaryScreenHeight - this.Height) / 2; // Center vertically
                
                // Show and activate the window
                this.Show();
                this.WindowState = WindowState.Normal;
                this.Activate();
                this.Focus();
                
                _logger?.LogEvent("Window restored from system tray", "MainWindow");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error showing window from tray: {ex.Message}", "MainWindow", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Handles exit application requests from the system tray
        /// </summary>
        private void OnTrayExitApplicationRequested(object? sender, EventArgs e)
        {
            try
            {
                _logger?.LogEvent("Application exit requested from system tray", "MainWindow");
                
                // Bypass the CloseToTray setting when explicitly exiting from tray
                _isExitingFromTray = true;
                this.Close();
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error handling tray exit request: {ex.Message}", "MainWindow", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Updates the system tray protection status display
        /// </summary>
        private void UpdateSystemTrayStatus(bool isProtected)
        {
            try
            {
                _systemTrayManager?.UpdateProtectionStatus(isProtected);
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error updating system tray status: {ex.Message}", "MainWindow", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Shows a system tray notification if enabled
        /// </summary>
        private void ShowTrayNotification(string title, string message, NotificationType type)
        {
            try
            {
                if (_settingsManager.ShowTrayNotifications && _systemTrayManager != null)
                {
                    _systemTrayManager.ShowNotification(title, message, type);
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error showing tray notification: {ex.Message}", "MainWindow", LogLevel.Error);
            }
        }
        
        #endregion

        #region Auto-Update System
        
        /// <summary>
        /// Initializes the auto-update checker system
        /// </summary>
        private void InitializeUpdateChecker()
        {
            try
            {
                _logger?.LogEvent("Initializing auto-update system", "MainWindow");
                
                // Create update configuration
                var updateConfig = new SimpleUpdateChecker.UpdateConfig
                {
                    CheckOnStartup = true,
                    PromptBeforeDownload = true, // Let user decide
                    ShowNotifications = true,
                    CheckIntervalMinutes = 240 // Check every 4 hours
                };
                
                // Initialize update checker
                _updateChecker = new SimpleUpdateChecker(updateConfig, _logger);
                
                // Subscribe to update events
                _updateChecker.UpdateAvailable += OnUpdateAvailable;
                
                // Start the update checker asynchronously
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await _updateChecker.InitializeAsync();
                        
                        // Check for updates on startup if not in autorun mode
                        bool isAutorun = Application.Current.Properties["IsAutorun"] as bool? ?? false;
                        if (!isAutorun)
                        {
                            await Task.Delay(5000); // Wait 5 seconds after startup
                            await _updateChecker.CheckForUpdatesAsync();
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger?.LogEvent($"Error during update check initialization: {ex.Message}", "MainWindow", LogLevel.Error);
                    }
                });
                
                _logger?.LogEvent("Auto-update system initialized successfully", "MainWindow");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error initializing update system: {ex.Message}", "MainWindow", LogLevel.Error);
                // Continue without update functionality - it's not critical
            }
        }
        
        /// <summary>
        /// Handles update available notification
        /// </summary>
        private void OnUpdateAvailable(object? sender, SimpleUpdateAvailableEventArgs e)
        {
            try
            {
                _logger?.LogEvent($"Update available: {e.NewVersion}", "MainWindow");
                
                // Show notification through system tray if available
                if (_systemTrayManager != null && _settingsManager.ShowTrayNotifications)
                {
                    _systemTrayManager.ShowNotification(
                        "Update Available",
                        $"Version {e.NewVersion} is available. Click to update.",
                        NotificationType.Info);
                }
                
                // Show update dialog to user
                Application.Current.Dispatcher.Invoke(() =>
                {
                    var result = MessageBox.Show(
                        $"A new version of Taktis Lite DLP is available!\n\n" +
                        $"Current Version: {e.CurrentVersion}\n" +
                        $"New Version: {e.NewVersion}\n\n" +
                        "Would you like to download and install the update now?",
                        "Update Available",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Question);
                    
                    if (result == MessageBoxResult.Yes && e.UpdateInfo != null)
                    {
                        _ = Task.Run(async () => await _updateChecker?.DownloadAndInstallUpdatesAsync(e.UpdateInfo));
                    }
                });
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error handling update available event: {ex.Message}", "MainWindow", LogLevel.Error);
            }
        }
        #endregion
        
        #region Sidekick Watchdog Management
        
        /// <summary>
        /// Gets the path to the clean shutdown sentinel file
        /// </summary>
        private string GetSentinelPath()
        {
            return System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "TLDLP", "clean_shutdown.flag");
        }
        
        /// <summary>
        /// Gets the name of the exit event for coordinating shutdown
        /// </summary>
        private string GetExitEventName()
        {
            string sid = WindowsIdentity.GetCurrent()?.User?.Value ?? "UNKNOWN";
            return $@"Local\TLDLP_EXIT_{sid}";
        }
        
        /// <summary>
        /// Starts the sidekick watchdog process
        /// </summary>
        private void StartSidekick()
        {
            try
            {
                var exe = System.IO.Path.Combine(AppContext.BaseDirectory, "TLDLP.sidekick.exe");
                if (!File.Exists(exe))
                {
                    _logger?.LogEvent("Sidekick executable not found - watchdog disabled", "MainWindow", LogLevel.Warning);
                    return;
                }
                
                // Check if sidekick is already running
                if (Process.GetProcessesByName("TLDLP.sidekick").Length > 0)
                {
                    _logger?.LogEvent("Sidekick already running - skipping launch", "MainWindow");
                    return;
                }
                
                // Phase 1 Step 2: Launch sidekick directly without shell (faster, fewer security checks)
                var psi = new ProcessStartInfo
                {
                    FileName = exe,
                    UseShellExecute = false,  // Changed from true - direct process launch
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden,
                    WorkingDirectory = System.IO.Path.GetDirectoryName(exe),  // Add explicit working directory
                    Arguments = $"--main-path \"{System.IO.Path.Combine(AppContext.BaseDirectory, "TaktisLiteDLP.exe")}\" --main-name TaktisLiteDLP"
                };
                
                _sidekickProc = Process.Start(psi);
                _logger?.LogEvent("Sidekick watchdog started successfully", "MainWindow");
                
                // Monitor sidekick and restart if it crashes or is terminated
                _sidekickMonitor = new System.Timers.Timer(5000);
                _sidekickMonitor.Elapsed += (s, e) =>
                {
                    try
                    {
                        // Check if the current process reference is still valid and running
                        bool needsRestart = false;
                        
                        if (_sidekickProc == null)
                        {
                            needsRestart = true;
                        }
                        else
                        {
                            try
                            {
                                // Accessing HasExited can throw if process was disposed or is invalid
                                if (_sidekickProc.HasExited)
                                {
                                    needsRestart = true;
                                    _logger?.LogEvent("Sidekick process exited - will restart", "MainWindow", LogLevel.Warning);
                                }
                            }
                            catch (InvalidOperationException)
                            {
                                // Process reference is no longer valid (disposed or never started)
                                needsRestart = true;
                                _logger?.LogEvent("Sidekick process reference invalid - will restart", "MainWindow", LogLevel.Warning);
                            }
                        }
                        
                        if (needsRestart)
                        {
                            // Dispose old process reference if it exists
                            if (_sidekickProc != null)
                            {
                                try { _sidekickProc.Dispose(); } catch { /* Ignore disposal errors */ }
                            }
                            
                            // Start new sidekick instance and store the new process reference
                            _logger?.LogEvent("Restarting sidekick watchdog", "MainWindow", LogLevel.Warning);
                            _sidekickProc = Process.Start(psi);
                            _logger?.LogEvent("Sidekick watchdog restarted successfully", "MainWindow");
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger?.LogEvent($"Error in sidekick monitor: {ex.Message}", "MainWindow", LogLevel.Error);
                    }
                };
                _sidekickMonitor.Start();
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Failed to start sidekick watchdog: {ex.Message}", "MainWindow", LogLevel.Warning);
            }
        }
        
        /// <summary>
        /// Stops the sidekick watchdog process
        /// </summary>
        private void StopSidekick()
        {
            try
            {
                // Stop the monitor timer
                _sidekickMonitor?.Stop();
                _sidekickMonitor?.Dispose();
                _sidekickMonitor = null;
                
                // Only signal and write sentinel if a sidekick was actually running this session.
                // This prevents telling a surviving sidekick (from a prior restart attempt) to
                // exit when the main app crashed before it ever started its own sidekick instance.
                bool sidekickWasRunning;
                try
                {
                    sidekickWasRunning = _sidekickProc != null ||
                        Process.GetProcessesByName("TLDLP.sidekick")
                               .Any(p => { try { return !p.HasExited; } catch { return false; } finally { p.Dispose(); } });
                }
                catch (Exception ex)
                {
                    _logger?.LogEvent($"Could not enumerate sidekick processes: {ex.Message}", "MainWindow", LogLevel.Warning);
                    sidekickWasRunning = _sidekickProc != null;
                }

                if (sidekickWasRunning)
                {
                    // Signal sidekick to stop via exit event
                    var exitEventName = GetExitEventName();
                    try
                    {
                        using (var evt = EventWaitHandle.OpenExisting(exitEventName))
                        {
                            evt.Set();
                        }
                    }
                    catch (Exception evtEx)
                    {
                        _logger?.LogEvent($"Error signaling exit event: {evtEx.Message}", "MainWindow", LogLevel.Warning);
                    }

                    // Create clean shutdown sentinel file
                    var sent = GetSentinelPath();
                    try
                    {
                        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(sent)!);
                        File.WriteAllText(sent, DateTime.UtcNow.ToString("o"));
                    }
                    catch (Exception fileEx)
                    {
                        _logger?.LogEvent($"Error creating sentinel file: {fileEx.Message}", "MainWindow", LogLevel.Warning);
                    }
                }
                else
                {
                    _logger?.LogEvent("No sidekick was running this session — skipping exit signal and sentinel write", "MainWindow");
                }
                
                // Dispose process reference
                if (_sidekickProc != null)
                {
                    _sidekickProc.Dispose();
                    _sidekickProc = null;
                }
                
                _logger?.LogEvent("Sidekick watchdog stopped successfully", "MainWindow");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error stopping sidekick: {ex.Message}", "MainWindow", LogLevel.Warning);
            }
        }
        
        #endregion

        /// <summary>
        /// Restores the last selected vault path from settings if available
        /// Called during initialization to automatically resume monitoring
        /// </summary>
        private void RestoreLastSelectedVault()
        {
            try
            {
                string? lastVaultPath = _settingsManager.LastSelectedVaultPath;
                _logger?.LogEvent($"[VAULT_RESTORE] Starting vault restoration. LastSelectedVaultPath from settings: '{lastVaultPath}'", "MainWindow");
                _logger?.LogEvent($"[VAULT_RESTORE] Master switch enabled: {_masterToggleEnabled}", "MainWindow");
                
                if (!string.IsNullOrEmpty(lastVaultPath) && Directory.Exists(lastVaultPath))
                {
                    _logger?.LogEvent($"[VAULT_RESTORE] Vault path is valid and directory exists. Restoring: {lastVaultPath}", "MainWindow");
                    
                    // Set the vault path
                    _selectedVaultPath = lastVaultPath;
                    _logger?.LogEvent($"[VAULT_RESTORE] _selectedVaultPath set to: {_selectedVaultPath}", "MainWindow");
                    
                    // Only start monitoring if master switch is enabled
                    if (_masterToggleEnabled)
                    {
                        _logger?.LogEvent($"[VAULT_RESTORE] Master switch is enabled - starting monitoring components", "MainWindow");
                        
                        // Update UI to show vault is protected
                        UpdateProtectionStatus(true);
                        _logger?.LogEvent($"[VAULT_RESTORE] Protection status updated to true", "MainWindow");
                        
                        // Start all monitoring components
                        _logger?.LogEvent($"[VAULT_RESTORE] Starting VaultWatcher for: {_selectedVaultPath}", "MainWindow");
                        StartVaultWatcher(_selectedVaultPath);
                        StartPhase2Monitoring(_selectedVaultPath);
                        
                        // Start file deletion protection only if not already configured for this vault
                        bool needsVaultConfiguration = !_vaultConfigurationCompleted || 
                                                      !string.Equals(_lastConfiguredVaultPath, _selectedVaultPath, StringComparison.OrdinalIgnoreCase);
                        
                        if (needsVaultConfiguration)
                        {
                            _ = Task.Run(async () => await StartFileDeletionProtectionAsync(_selectedVaultPath));
                        }
                        else
                        {
                            // Start deletion protection without progress dialog if already configured
                            StartUnifiedDetectorWithoutDialog(_selectedVaultPath);
                        }
                        
                        _logger?.LogEvent($"Vault monitoring automatically resumed for: {lastVaultPath}", "MainWindow");
                    }
                    else
                    {
                        // Vault path is set but monitoring is disabled due to master switch
                        UpdateProtectionStatus(false);
                        _logger?.LogEvent($"Vault path restored but monitoring disabled (master switch off): {lastVaultPath}", "MainWindow");
                    }
                }
                else if (!string.IsNullOrEmpty(lastVaultPath))
                {
                    // Last vault path exists in settings but directory is no longer accessible
                    _logger?.LogEvent($"Last selected vault path no longer exists: {lastVaultPath}", "MainWindow", LogLevel.Warning);
                    
                    // Clear the invalid path from settings
                    _settingsManager.LastSelectedVaultPath = null;
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error restoring last selected vault: {ex.Message}", "MainWindow", LogLevel.Error);
            }
        }

        /// <summary>
        /// Event handler for Select Vault button click
        /// Opens a folder browser dialog to let user select vault directory
        /// </summary>
        /// <param name="sender">The button that was clicked</param>
        /// <param name="e">Event arguments</param>
        private void SelectVault_Click(object sender, RoutedEventArgs e)
        {
            // Create a folder browser dialog
            var folderDialog = new WinForms.FolderBrowserDialog
            {
                Description = "Select Vault Folder",
                UseDescriptionForTitle = true,
                ShowNewFolderButton = true
            };

            // Show the dialog and check if user selected a folder
            if (folderDialog.ShowDialog() == WinForms.DialogResult.OK)
            {
                string newVaultPath = folderDialog.SelectedPath;
                
                // Check if this is a different vault path
                bool vaultPathChanged = !string.Equals(_selectedVaultPath, newVaultPath, StringComparison.OrdinalIgnoreCase);
                
                // Store the selected path
                _selectedVaultPath = newVaultPath;
                
                // Save the vault path to settings for persistence across application restarts
                _logger?.LogEvent($"[VAULT_SAVE] About to save vault path to settings: '{newVaultPath}'", "MainWindow");
                _logger?.LogEvent($"[VAULT_SAVE] Current DefaultVaultPath before save: '{_settingsManager.CurrentSettings.DefaultVaultPath}'", "MainWindow");
                
                _settingsManager.LastSelectedVaultPath = newVaultPath;
                
                _logger?.LogEvent($"[VAULT_SAVE] Vault path saved to settings: '{newVaultPath}'", "MainWindow");
                _logger?.LogEvent($"[VAULT_SAVE] Current DefaultVaultPath after save: '{_settingsManager.CurrentSettings.DefaultVaultPath}'", "MainWindow");
                
                // Update UI to show vault is now protected
                UpdateProtectionStatus(true);
                
                // Phase 1: Start vault monitoring
                StartVaultWatcher(_selectedVaultPath);
                
                // Phase 2: Start clipboard and file access monitoring  
                StartPhase2Monitoring(_selectedVaultPath);
                
                // Only start file deletion protection with progress dialog if vault path changed or never configured
                if (vaultPathChanged || !_vaultConfigurationCompleted || !string.Equals(_lastConfiguredVaultPath, newVaultPath, StringComparison.OrdinalIgnoreCase))
                {
                    // Start file deletion protection with progress dialog
                    _ = Task.Run(async () => await StartFileDeletionProtectionAsync(_selectedVaultPath));
                }
                
                // Vault selection completed - no confirmation message needed
                // User feedback will be provided through vault configuring progress dialog
            }
        }

        /// <summary>
        /// Event handler for Settings button click
        /// Opens the comprehensive settings window with password protection if enabled
        /// </summary>
        /// <param name="sender">The button that was clicked</param>
        /// <param name="e">Event arguments</param>
        private void OpenSettings_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // Check if password is required to open settings
                if (_settingsManager.CurrentSettings.RequirePasswordForSettings && _settingsManager.IsPasswordSet())
                {
                    string operationDescription = "Open Taktis Lite DLP Settings";
                    if (!PasswordPromptDialog.PromptForPassword(operationDescription, "Settings", _settingsManager, this))
                    {
                        // Password verification failed - do not open settings
                        _logger?.LogEvent("Settings access denied - password verification failed", "MainWindow");
                        return;
                    }
                }
                
                // Create and show the settings window
                var settingsWindow = new SettingsWindow(_logger);
                settingsWindow.Owner = this; // Set as child window
                settingsWindow.ShowDialog(); // Show as modal dialog
                
                _logger?.LogEvent("Settings window opened successfully", "MainWindow");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error opening Settings window: {ex.Message}", "MainWindow", LogLevel.Error);
                MessageBox.Show($"Error opening Settings window: {ex.Message}", 
                              "Settings Error", 
                              MessageBoxButton.OK, 
                              MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// Event handler for Help button click
        /// Opens the comprehensive help and support window
        /// </summary>
        /// <param name="sender">The button that was clicked</param>
        /// <param name="e">Event arguments</param>
        private void OpenHelp_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // Create and show the help window
                var helpWindow = new HelpWindow();
                helpWindow.Owner = this; // Set as child window
                helpWindow.ShowDialog(); // Show as modal dialog
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error opening Help window: {ex.Message}", 
                              "Help Error", 
                              MessageBoxButton.OK, 
                              MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// Event handler for the global protection toggle switch
        /// Requirement #1: Integrate with settings master switch
        /// </summary>
        /// <param name="sender">The toggle switch grid</param>
        /// <param name="e">Mouse event arguments</param>
        private void MasterToggle_Click(object sender, MouseButtonEventArgs e)
        {
            try
            {
                bool intendedState = !_masterToggleEnabled;

                // If turning off protection, require password
                if (!intendedState && _settingsManager.IsPasswordSet())
                {
                    string operationDescription = "Turn off Taktis Lite DLP global protection";
                    if (!PasswordPromptDialog.PromptForPassword(operationDescription, "System", _settingsManager, this))
                    {
                        // Password verification failed - do not change the state
                        _logger?.LogEvent("Global protection toggle-off cancelled - password verification failed", "MainWindow");
                        return;
                    }
                }
                
                // Toggle the state
                _masterToggleEnabled = intendedState;
                
                // Update the settings manager (this will trigger the event handler)
                _settingsManager.MasterSwitchEnabled = _masterToggleEnabled;
                
                // Update the toggle UI
                UpdateToggleUI(_masterToggleEnabled);
                
                _logger?.LogEvent($"Global protection toggle changed to: {_masterToggleEnabled}", "MainWindow");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error handling master toggle click: {ex.Message}", "MainWindow", LogLevel.Error);
                MessageBox.Show($"Error changing protection state: {ex.Message}", "Toggle Error", 
                              MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        
        /// <summary>
        /// Updates the toggle switch UI to reflect current state
        /// Modern animated toggle with smooth transitions
        /// </summary>
        /// <param name="enabled">Whether protection is enabled</param>
        private void UpdateToggleUI(bool enabled)
        {
            try
            {
                var toggleBackground = (Border)FindName("MasterToggleBackground");
                var toggleTransform = (TranslateTransform)FindName("MasterToggleTransform");
                var toggleStatusText = (TextBlock)FindName("ToggleStatusText");
                
                if (toggleBackground != null && toggleTransform != null && toggleStatusText != null)
                {
                    if (enabled)
                    {
                        // Enabled state: Green background, circle moves right
                        toggleBackground.Background = new SolidColorBrush(Color.FromRgb(0x4C, 0xAF, 0x50));
                        toggleTransform.X = 32; // Move circle to the right
                        toggleStatusText.Text = "Protection is active";
                    }
                    else
                    {
                        // Disabled state: Gray background, circle at left
                        toggleBackground.Background = new SolidColorBrush(Color.FromRgb(0xCC, 0xCC, 0xCC));
                        toggleTransform.X = 0; // Circle at left position
                        toggleStatusText.Text = "Turn on vault protection";
                    }
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error updating toggle UI: {ex.Message}", "MainWindow", LogLevel.Error);
            }
        }

        /// <summary>
        /// Updates the protection status display in the UI with modern styling
        /// </summary>
        /// <param name="isProtected">Whether the vault is currently protected</param>
        private void UpdateProtectionStatus(bool isProtected)
        {
            var statusBorder = (Border)FindName("StatusBorder");
            var statusIcon = (TextBlock)FindName("StatusIcon");
            
            if (isProtected)
            {
                // Update status to show protection is active with green theme
                ProtectionStatus.Text = "Status: Fully Protected";
                ProtectionStatus.Foreground = new SolidColorBrush(Color.FromRgb(0x00, 0x99, 0x00));
                statusIcon.Text = "✅";
                
                // Update status border to green gradient
                var greenGradient = new LinearGradientBrush();
                greenGradient.StartPoint = new Point(0, 0);
                greenGradient.EndPoint = new Point(1, 0);
                greenGradient.GradientStops.Add(new GradientStop(Color.FromRgb(0xF0, 0xFF, 0xF0), 0));
                greenGradient.GradientStops.Add(new GradientStop(Color.FromRgb(0xE8, 0xFF, 0xE8), 1));
                statusBorder.Background = greenGradient;
                
                // Update button content with new icon and text
                var buttonContent = new StackPanel { Orientation = Orientation.Horizontal };
                buttonContent.Children.Add(new TextBlock { Text = "🔄", FontSize = 20, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });
                buttonContent.Children.Add(new TextBlock { Text = "Change Vault Folder", VerticalAlignment = VerticalAlignment.Center });
                SelectVaultButton.Content = buttonContent;
            }
            else
            {
                // Update status to show no protection with red theme
                ProtectionStatus.Text = "Status: Not Protected";
                ProtectionStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xD6, 0x30, 0x31));
                statusIcon.Text = "⚠️";
                
                // Update status border to red gradient (default)
                var redGradient = new LinearGradientBrush();
                redGradient.StartPoint = new Point(0, 0);
                redGradient.EndPoint = new Point(1, 0);
                redGradient.GradientStops.Add(new GradientStop(Color.FromRgb(0xFF, 0xF0, 0xF0), 0));
                redGradient.GradientStops.Add(new GradientStop(Color.FromRgb(0xFF, 0xE8, 0xE8), 1));
                statusBorder.Background = redGradient;
                
                // Update button content with lock icon
                var buttonContent = new StackPanel { Orientation = Orientation.Horizontal };
                buttonContent.Children.Add(new TextBlock { Text = "🔒", FontSize = 20, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });
                buttonContent.Children.Add(new TextBlock { Text = "Select Vault Folder", VerticalAlignment = VerticalAlignment.Center });
                SelectVaultButton.Content = buttonContent;
            }
            
            // Update system tray status as well
            UpdateSystemTrayStatus(isProtected);
        }
        
        /// <summary>
        /// Minimizes the window - behavior depends on tray settings
        /// </summary>
        private void MinimizeWindow_Click(object sender, RoutedEventArgs e)
        {
            if (_settingsManager.MinimizeToTray)
            {
                // Hide window to system tray
                this.Hide();
                this.ShowInTaskbar = false;
                _systemTrayManager?.ShowTrayIcon();
                
                _logger?.LogEvent("Window minimized to system tray", "MainWindow");
            }
            else
            {
                // Traditional minimize to taskbar
                this.WindowState = WindowState.Minimized;
                this.ShowInTaskbar = true;
                _logger?.LogEvent("Window minimized to taskbar", "MainWindow");
            }
        }
        
        /// <summary>
        /// Closes the application - behavior depends on tray settings
        /// </summary>
        private void CloseWindow_Click(object sender, RoutedEventArgs e)
        {
            if (_settingsManager.CloseToTray)
            {
                // Hide window to system tray instead of closing
                this.Hide();
                this.ShowInTaskbar = false;
                _systemTrayManager?.ShowTrayIcon();
                
                _logger?.LogEvent("Window closed to system tray", "MainWindow");
            }
            else
            {
                // Actually close the application
                this.Close();
            }
        }
        
        /// <summary>
        /// Reset setup completion status to simulate first-time installation
        /// This temporary button allows testing setup window workflow
        /// Performs proper cleanup like Window_Closing to restore registry and stop all monitoring
        /// </summary>
        private async void ResetSetup_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // Show confirmation dialog
                var result = MessageBox.Show(
                    "This will reset all settings and passwords. The application will exit and when restarted, will show the setup window.\n\nContinue?",
                    "Reset Setup Confirmation",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);
                
                if (result == MessageBoxResult.Yes)
                {
                    _logger?.LogEvent("Setup reset initiated - performing full cleanup like application shutdown", "MainWindow", LogLevel.Warning);
                    
                    // Perform complete cleanup like Window_Closing method
                    await PerformCompleteCleanup();
                    
                    // Reset settings after cleanup
                    _settingsManager?.ResetAllSettings();
                    
                    // Clear vault backup data
                    _gitBackupManager?.ClearBackupAsync();
                    
                    // Log the reset
                    _logger?.LogEvent("Setup status reset by user - application will restart in first-time mode", "MainWindow", LogLevel.Warning);
                    
                    // Show message and close
                    MessageBox.Show("Setup has been reset. All monitoring has been stopped and registry settings restored. Please restart the application.", "Setup Reset Complete", 
                                  MessageBoxButton.OK, MessageBoxImage.Information);
                    
                    // Close application
                    Application.Current.Shutdown();
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error resetting setup: {ex.Message}", "MainWindow", LogLevel.Error);
                MessageBox.Show($"Error resetting setup: {ex.Message}", "Reset Error", 
                              MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        
        /// <summary>
        /// Handles update now button click event from banner
        /// </summary>
        private async void UpdateNow_Click(object sender, RoutedEventArgs e)
        {
            // Hide the update banner
            UpdateNotificationBanner.Visibility = Visibility.Collapsed;
            
            // Show progress banner 
            UpdateProgressBanner.Visibility = Visibility.Visible;
            UpdateProgressText.Text = "Preparing update...";
            UpdateProgressBar.Value = 0;
            UpdateProgressDetails.Text = "0% - Initializing";
            UpdateProgressPercentage.Text = "0%";
            
            // Simulate update process
            await Task.Run(async () =>
            {
                for (int i = 0; i <= 100; i += 10)
                {
                    await Task.Delay(500);
                    
                    Dispatcher.Invoke(() =>
                    {
                        UpdateProgressBar.Value = i;
                        UpdateProgressPercentage.Text = $"{i}%";
                        
                        string message = i switch
                        {
                            <= 20 => "Downloading update...",
                            <= 60 => "Installing update...",
                            <= 90 => "Finalizing installation...",
                            _ => "Update complete!"
                        };
                        
                        UpdateProgressText.Text = message;
                        UpdateProgressDetails.Text = $"{i}% - {message}";
                    });
                }
            });
            
            // Hide progress banner after completion
            await Task.Delay(1000);
            UpdateProgressBanner.Visibility = Visibility.Collapsed;
            
            // Show completion message
            MessageBox.Show("Update completed successfully! Please restart the application.", 
                          "Update Complete", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        
        /// <summary>
        /// Handles close banner button click event
        /// </summary>
        private void CloseBanner_Click(object sender, RoutedEventArgs e)
        {
            UpdateNotificationBanner.Visibility = Visibility.Collapsed;
        }
        
        /// <summary>
        /// Handles check for updates button click event
        /// </summary>
        private async void CheckForUpdates_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // Disable the button and show loading state
                CheckForUpdatesButton.IsEnabled = false;
                CheckForUpdatesButton.Content = "🔄 Checking...";

                // Get current version from SettingsManager
                string currentVersion = SettingsManager.Instance.ProductVersion;
                
                // Check for updates using UpdateManager
                var updateInfo = await UpdateManager.Instance.CheckForUpdatesAsync();

                if (updateInfo != null)
                {
                    string message = $"Update Available!\n\nCurrent Version: {currentVersion}\nLatest Version: {updateInfo.Version}\n\nWould you like to download the update now?";
                    
                    var result = System.Windows.MessageBox.Show(
                        message,
                        "Update Available",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Information
                    );

                    if (result == MessageBoxResult.Yes)
                    {
                        // Open the download URL in the default browser
                        if (!string.IsNullOrEmpty(updateInfo.DownloadUrl))
                        {
                            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                            {
                                FileName = updateInfo.DownloadUrl,
                                UseShellExecute = true
                            });
                        }
                        else
                        {
                            System.Windows.MessageBox.Show(
                                "Unable to open download page. Please visit the official website.",
                                "Download Error",
                                MessageBoxButton.OK,
                                MessageBoxImage.Warning
                            );
                        }
                    }
                }
                else
                {
                    System.Windows.MessageBox.Show(
                        $"You are running the latest version ({currentVersion}).",
                        "No Updates Available",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information
                    );
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error checking for updates: {ex.Message}", "MainWindow", LogLevel.Error);
                
                System.Windows.MessageBox.Show(
                    $"Error checking for updates: {ex.Message}",
                    "Update Check Failed",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error
                );
            }
            finally
            {
                // Re-enable the button and restore original text
                CheckForUpdatesButton.IsEnabled = true;
                CheckForUpdatesButton.Content = "🔄 Check Updates";
            }
        }
        
        /// <summary>
        /// Handles the update source hyperlink click event
        /// </summary>
        private void UpdateSource_Click(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
        {
            try
            {
                // Open the GitHub releases page in the default browser
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = e.Uri.AbsoluteUri,
                    UseShellExecute = true
                });
                
                _logger?.LogEvent($"User accessed update transparency link: {e.Uri}", "MainWindow");
                e.Handled = true;
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error opening update source link: {ex.Message}", "MainWindow", LogLevel.Error);
                
                MessageBox.Show(
                    "Unable to open the update source link. Please visit GitHub manually: https://github.com/legonoroy8/TaktisLiteDLP/releases",
                    "Link Error",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }
        
        /// <summary>
        /// Performs complete cleanup including registry restoration and monitoring shutdown
        /// Extracted from Window_Closing for reuse in ResetSetup_Click and App.xaml.cs OnExit
        /// </summary>
        public async Task PerformCompleteCleanup()
        {
            try
            {
                _logger?.LogEvent("Starting complete cleanup - stopping all monitoring and restoring registry", "MainWindow");
                
                // Phase 1 cleanup: Stop vault monitoring
                StopVaultWatcher();
                
                // Phase 2 cleanup: Stop clipboard and file access monitoring
                await StopPhase2Monitoring();
                
                // Stop file deletion protection
                StopFileDeletionProtection();
                
                // Clear temporary authorizations
                _temporaryAuthorizations.Clear();
                
                // Cleanup system tray
                if (_systemTrayManager != null)
                {
                    try
                    {
                        _systemTrayManager.ShowWindowRequested -= OnTrayShowWindowRequested;
                        _systemTrayManager.ExitApplicationRequested -= OnTrayExitApplicationRequested;
                        _systemTrayManager.Dispose();
                        _systemTrayManager = null;
                        _logger?.LogEvent("System tray manager disposed during cleanup", "MainWindow");
                    }
                    catch (Exception trayEx)
                    {
                        _logger?.LogEvent($"Error disposing system tray during cleanup: {trayEx.Message}", "MainWindow", LogLevel.Warning);
                    }
                }
                
                // Unsubscribe from settings events to prevent memory leaks
                try
                {
                    if (_settingsManager != null)
                    {
                        _settingsManager.SettingsChanged -= OnSettingsChanged;
                        _logger?.LogEvent("Settings events unsubscribed during cleanup", "MainWindow");
                    }
                }
                catch (Exception settingsEx)
                {
                    _logger?.LogEvent($"Error unsubscribing from settings events: {settingsEx.Message}", "MainWindow", LogLevel.Warning);
                }
                
                // Dispose logger last since other components might need it for cleanup logging
                try
                {
                    if (_logger != null)
                    {
                        _logger.LogEvent("Complete cleanup finished successfully - disposing logger", "MainWindow");
                        _logger.Dispose();
                        _logger = null;
                    }
                }
                catch (Exception loggerEx)
                {
                    // Can't log this since logger is being disposed, but capture for debugging if needed
                    System.Diagnostics.Debug.WriteLine($"Error disposing logger during cleanup: {loggerEx.Message}");
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error during complete cleanup: {ex.Message}", "MainWindow", LogLevel.Error);
                throw;
            }
        }
        
        /// <summary>
        /// Handle window dragging when mouse is pressed
        /// </summary>
        private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed)
                this.DragMove();
        }

        /// <summary>
        /// Gets the currently selected vault path
        /// </summary>
        /// <returns>The path to the selected vault, or null if none selected</returns>
        public string? GetSelectedVaultPath()
        {
            return _selectedVaultPath;
        }
        
        /// <summary>
        /// Public method for FileAccessInterceptor to check if a file copy is authorized (Requirements 1 & 4)
        /// </summary>
        /// <param name="filePath">File path to check</param>
        /// <returns>True if the file copy is authorized</returns>
        public bool IsFileCopyAuthorizedPublic(string filePath)
        {
            return IsFileCopyAuthorized(filePath);
        }
        
        /// <summary>
        /// Public method for FileAccessInterceptor to check if a file is pending authorization (Requirement 4)
        /// </summary>
        /// <param name="filePath">File path to check</param>
        /// <returns>True if the file is already pending authorization</returns>
        public bool IsFilePendingAuthorizationPublic(string filePath)
        {
            return IsFilePendingAuthorization(filePath);
        }
        
        /// <summary>
        /// Public method for FileAccessInterceptor to add a file to the pending list (Requirement 4)
        /// </summary>
        /// <param name="filePath">Complete path of the file awaiting user decision</param>
        public void AddPendingFileCopyPublic(string filePath)
        {
            AddPendingFileCopy(filePath);
        }
        
        /// <summary>
        /// Marks a file operation as being handled to prevent double flagging
        /// This prevents both move and delete detectors from showing dialogs for the same operation
        /// </summary>
        /// <param name="filePath">File path of the operation</param>
        /// <param name="operationType">Type of operation (move, delete, copy)</param>
        /// <returns>True if this is the first time this operation was registered, false if already being handled</returns>
        public bool RegisterFileOperation(string filePath, string operationType)
        {
            lock (_moveDeleteCoordinationLock)
            {
                string operationKey = $"{filePath}_{operationType}";
                
                if (_recentMoveOperations.Contains(operationKey))
                {
                    _logger?.LogEvent($"[COORDINATION] File operation already being handled: {operationKey}", "MainWindow");
                    return false; // Already being handled
                }
                
                _recentMoveOperations.Add(operationKey);
                _logger?.LogEvent($"[COORDINATION] Registered file operation: {operationKey}", "MainWindow");
                
                // Clean up old operations after 30 seconds to prevent memory buildup
                Task.Delay(TimeSpan.FromSeconds(30)).ContinueWith(_ =>
                {
                    lock (_moveDeleteCoordinationLock)
                    {
                        _recentMoveOperations.Remove(operationKey);
                        _logger?.LogEvent($"[COORDINATION] Cleaned up file operation: {operationKey}", "MainWindow");
                    }
                });
                
                return true; // First time registering this operation
            }
        }
        
        /// <summary>
        /// Checks if a file operation is currently being handled by another detector
        /// </summary>
        /// <param name="filePath">File path to check</param>
        /// <param name="operationType">Type of operation to check</param>
        /// <returns>True if operation is already being handled</returns>
        public bool IsFileOperationBeingHandled(string filePath, string operationType)
        {
            lock (_moveDeleteCoordinationLock)
            {
                string operationKey = $"{filePath}_{operationType}";
                return _recentMoveOperations.Contains(operationKey);
            }
        }

        #region Phase 1: VaultWatcher Integration
        
        /// <summary>
        /// Start vault monitoring for the specified path
        /// Core Phase 1 functionality with safe implementation
        /// </summary>
        /// <param name="vaultPath">Path to monitor</param>
        private void StartVaultWatcher(string vaultPath)
        {
            try
            {
                // Stop any existing watcher first
                StopVaultWatcher();
                
                // Create new vault watcher
                _vaultWatcher = new VaultWatcher();
                
                // Subscribe to vault activity events
                _vaultWatcher.VaultActivityDetected += OnVaultActivity;
                
                // Start monitoring
                if (_vaultWatcher.StartWatching(vaultPath))
                {
                    _logger?.LogEvent($"Vault monitoring started successfully for: {vaultPath}", "MainWindow");
                    
                    // Update UI to show active monitoring
                    UpdateProtectionStatusWithActivity(true, "Monitoring Active");
                }
                else
                {
                    _logger?.LogEvent($"Failed to start vault monitoring for: {vaultPath}", "MainWindow", LogLevel.Error);
                    MessageBox.Show("Failed to start vault monitoring. Check if the folder exists and is accessible.",
                                  "Monitoring Error", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Exception starting vault watcher: {ex.Message}", "MainWindow", LogLevel.Error);
                MessageBox.Show($"Error starting vault monitoring: {ex.Message}",
                              "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        
        /// <summary>
        /// Stop vault monitoring and clean up resources
        /// Following cleanup guidelines for safe resource management
        /// </summary>
        private void StopVaultWatcher()
        {
            try
            {
                if (_vaultWatcher != null)
                {
                    // Unsubscribe from events
                    _vaultWatcher.VaultActivityDetected -= OnVaultActivity;
                    
                    // Stop and dispose
                    _vaultWatcher.Dispose();
                    _vaultWatcher = null;
                    
                    _logger?.LogEvent("Vault monitoring stopped", "MainWindow");
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error stopping vault watcher: {ex.Message}", "MainWindow", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Handle vault activity events from the watcher
        /// Phase 1: Simple detection and logging
        /// </summary>
        /// <param name="sender">VaultWatcher that detected the activity</param>
        /// <param name="e">Activity event details</param>
        private void OnVaultActivity(object? sender, VaultActivityEventArgs e)
        {
            try
            {
                // Update activity counter
                _vaultActivityCount++;
                
                // Log the activity (Phase 1 requirement)
                _logger?.LogVaultActivity(e);
                
                // Update UI on main thread (avoid cross-thread operations)
                Dispatcher.Invoke(() =>
                {
                    UpdateProtectionStatusWithActivity(true, $"Activity: {e.EventType} - {e.FileName}");
                });
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error handling vault activity: {ex.Message}", "MainWindow", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Update protection status with activity information
        /// Enhanced version that shows recent activity
        /// </summary>
        /// <param name="isProtected">Whether vault is protected</param>
        /// <param name="activityText">Recent activity description</param>
        private void UpdateProtectionStatusWithActivity(bool isProtected, string activityText = "")
        {
            // Update base protection status
            UpdateProtectionStatus(isProtected);
            
            // Add activity info if provided
            if (!string.IsNullOrEmpty(activityText) && isProtected)
            {
                ProtectionStatus.Text = $"Status: Protected ({_vaultActivityCount} events)";
                ProtectionStatus.ToolTip = $"Last activity: {activityText}";
            }
            
            // Also update system tray with activity information
            _systemTrayManager?.UpdateProtectionStatus(isProtected);
        }
        
        #endregion
        
        #region Phase 2: Clipboard and File Access Integration
        
        /// <summary>
        /// Start Phase 2 monitoring: Clipboard and File Access interception
        /// Implements safe user-mode monitoring avoiding risky system hooks
        /// </summary>
        /// <param name="vaultPath">Vault path to protect</param>
        private async void StartPhase2Monitoring(string vaultPath)
        {
            try
            {
                // Stop any existing Phase 2 components first
                await StopPhase2Monitoring();
                
                // Initialize clipboard monitoring (avoid interference with other apps)
                StartClipboardWatcher(vaultPath);
                
                // Initialize file access monitoring (heuristic approach for safety)
                StartFileAccessInterceptor(vaultPath);
                
                // Phase 3: Initialize file upload prevention monitoring
                StartUploadDialogMonitor();
                
                // Phase 3: Initialize drag and drop detection monitoring
                StartDragDetector();
                
                // Note: Bluetooth and USB registry blocking is now only applied when settings are saved
                // This improves UX by avoiding immediate registry changes on app startup
                
                _logger?.LogEvent("Phase 2 monitoring started successfully", "MainWindow");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error starting Phase 2 monitoring: {ex.Message}", "MainWindow", LogLevel.Error);
                MessageBox.Show($"Warning: Some protection features may not be fully active.\n\nError: {ex.Message}",
                              "Protection Warning", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        
        /// <summary>
        /// Start clipboard monitoring with safe implementation
        /// Follows 'What to Keep an Eye On' - ensure no interference with other apps
        /// </summary>
        /// <param name="vaultPath">Vault path to monitor</param>
        private void StartClipboardWatcher(string vaultPath)
        {
            try
            {
                _clipboardWatcher = new ClipboardWatcher(vaultPath, _logger, _settingsManager);
                
                // Subscribe to clipboard violation events
                _clipboardWatcher.ClipboardViolationDetected += OnClipboardViolation;
                
                // Start monitoring - using async to avoid blocking UI
                Task.Run(async () =>
                {
                    try
                    {
                        await _clipboardWatcher.StartMonitoringAsync().ConfigureAwait(false);
                        
                        // Log success on main thread
                        Dispatcher.Invoke(() =>
                        {
                            _logger?.LogEvent("Clipboard monitoring started", "MainWindow");
                        });
                    }
                    catch (Exception ex)
                    {
                        // Handle async exceptions safely
                        Dispatcher.Invoke(() =>
                        {
                            _logger?.LogEvent($"Async clipboard start error: {ex.Message}", "MainWindow", LogLevel.Error);
                        });
                    }
                });
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error initializing clipboard watcher: {ex.Message}", "MainWindow", LogLevel.Error);
                throw;
            }
        }
        
        /// <summary>
        /// Start file access interception with heuristic approach
        /// Safe user-mode implementation avoiding kernel hooks
        /// </summary>
        /// <param name="vaultPath">Vault path to protect</param>
        private void StartFileAccessInterceptor(string vaultPath)
        {
            try
            {
                // Pass 'this' reference to enable coordination between move and delete detectors
                _fileAccessInterceptor = new FileAccessInterceptor(vaultPath, _logger, _settingsManager, this);
                
                // Subscribe to file access violation events
                _fileAccessInterceptor.FileAccessViolationDetected += OnFileAccessViolation;
                _fileAccessInterceptor.VaultFileAccessed += OnFileAccessAuthorized;
                
                // Requirement 3: Subscribe to unauthorized file copy detection event
                _fileAccessInterceptor.UnauthorizedFileCopyDetected += OnUnauthorizedFileCopyDetected;
                
                // Start monitoring with optimized interval to prevent performance issues - using async
                Task.Run(async () =>
                {
                    try
                    {
                        await _fileAccessInterceptor.StartMonitoringAsync().ConfigureAwait(false);
                        
                        // Log success on main thread
                        Dispatcher.Invoke(() =>
                        {
                            _logger?.LogEvent("File access interception started", "MainWindow");
                        });
                    }
                    catch (Exception ex)
                    {
                        // Handle async exceptions safely
                        Dispatcher.Invoke(() =>
                        {
                            _logger?.LogEvent($"Async file access start error: {ex.Message}", "MainWindow", LogLevel.Error);
                        });
                    }
                });
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error starting file access interceptor: {ex.Message}", "MainWindow", LogLevel.Error);
                throw;
            }
        }
        
        /// <summary>
        /// Start file upload prevention monitoring
        /// Phase 3: Prevents unauthorized file uploads via browser native file picker dialogs
        /// </summary>
        private void StartUploadDialogMonitor()
        {
            try
            {
                // Create logger function for upload dialog monitor
                Action<string, string, LogLevel> logger = (message, source, level) =>
                {
                    _logger?.LogEvent(message, source, level);
                };
                
                _uploadDialogMonitor = new UploadDialogMonitor(logger, this.Dispatcher);
                _uploadDialogMonitor.StartMonitoring();
                
                _logger?.LogEvent("Upload dialog monitoring started successfully", "MainWindow");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error starting upload dialog monitor: {ex.Message}", "MainWindow", LogLevel.Error);
                // Don't throw - this is an optional feature
            }
        }
        
        /// <summary>
        /// Start drag and drop detection monitoring
        /// Phase 3: Prevents unauthorized drag operations from protected folders
        /// Supports both legacy single-folder mode and enhanced multi-folder detection
        /// </summary>
        private void StartDragDetector()
        {
            try
            {
                // Check if backup manager is available from file operation detector
                GitLikeBackupManager? backupManager = null;
                if (_fileOperationDetector?.BackupManager != null)
                {
                    backupManager = _fileOperationDetector.BackupManager;
                    _logger?.LogEvent("Using backup manager for multi-folder drag detection", "MainWindow");
                }
                
                // Initialize drag detector with main logger
                _dragDetector = new ProtectedFolderDragDetector(this, _logger, backupManager);
                
                var modeDescription = backupManager != null ? "multi-folder detection" : "legacy single-folder mode";
                _logger?.LogEvent($"Drag and drop detection started successfully with {modeDescription}", "MainWindow");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error starting drag detector: {ex.Message}", "MainWindow", LogLevel.Error);
                // Don't throw - this is an optional feature
            }
        }
        
        /// <summary>
        /// Stop upload dialog monitoring safely
        /// </summary>
        private void StopUploadDialogMonitor()
        {
            try
            {
                if (_uploadDialogMonitor != null)
                {
                    _uploadDialogMonitor.StopMonitoring();
                    _uploadDialogMonitor.Dispose();
                    _uploadDialogMonitor = null;
                    
                    _logger?.LogEvent("Upload dialog monitoring stopped", "MainWindow");
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error stopping upload dialog monitor: {ex.Message}", "MainWindow", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Stop drag and drop detection monitoring safely
        /// </summary>
        private void StopDragDetector()
        {
            try
            {
                if (_dragDetector != null)
                {
                    _dragDetector.Dispose();
                    _dragDetector = null;
                    
                    _logger?.LogEvent("Drag and drop detection stopped", "MainWindow");
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error stopping drag detector: {ex.Message}", "MainWindow", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Start Bluetooth and USB registry blocking (Phase 4: Device Transfer Prevention)
        /// Blocks file transfers via Bluetooth and removable USB devices
        /// </summary>
        private async Task StartBluetoothUsbBlockingAsync()
        {
            try
            {
                _bluetoothUsbRegistryManager = new BluetoothAndUSBRegistryManager(_logger);
                await _bluetoothUsbRegistryManager.EnableBlockingAsync();
                
                _logger?.LogEvent("Bluetooth and USB registry blocking enabled successfully", "MainWindow");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error enabling Bluetooth/USB registry blocking: {ex.Message}", "MainWindow", LogLevel.Error);
                // Don't throw - this is an optional security feature
            }
        }
        
        /// <summary>
        /// Stop Bluetooth and USB registry blocking safely
        /// Restores original registry settings to allow device transfers
        /// </summary>
        private async Task StopBluetoothUsbBlockingAsync()
        {
            try
            {
                if (_bluetoothUsbRegistryManager != null)
                {
                    await _bluetoothUsbRegistryManager.DisableBlockingAsync();
                    _bluetoothUsbRegistryManager.Dispose();
                    _bluetoothUsbRegistryManager = null;
                    
                    _logger?.LogEvent("Bluetooth and USB registry blocking disabled successfully", "MainWindow");
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error disabling Bluetooth/USB registry blocking: {ex.Message}", "MainWindow", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Stop all Phase 2 monitoring and clean up resources
        /// Following cleanup guidelines for safe shutdown
        /// </summary>
        private async Task StopPhase2Monitoring()
        {
            // Stop clipboard monitoring
            StopClipboardWatcher();
            
            // Stop file access monitoring
            StopFileAccessInterceptor();
            
            // Stop upload dialog monitoring
            StopUploadDialogMonitor();
            
            // Stop drag and drop detection monitoring
            StopDragDetector();
            
            // Stop Bluetooth and USB registry blocking
            await StopBluetoothUsbBlockingAsync();
            
            _logger?.LogEvent("Phase 2 monitoring stopped", "MainWindow");
        }
        
        /// <summary>
        /// Stop clipboard monitoring safely
        /// </summary>
        private void StopClipboardWatcher()
        {
            try
            {
                if (_clipboardWatcher != null)
                {
                    // Unsubscribe from events to prevent memory leaks
                    _clipboardWatcher.ClipboardViolationDetected -= OnClipboardViolation;
                    
                    // Dispose safely
                    _clipboardWatcher.Dispose();
                    _clipboardWatcher = null;
                    
                    _logger?.LogEvent("Clipboard monitoring stopped", "MainWindow");
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error stopping clipboard watcher: {ex.Message}", "MainWindow", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Stop file access monitoring safely
        /// </summary>
        private void StopFileAccessInterceptor()
        {
            try
            {
                if (_fileAccessInterceptor != null)
                {
                    // Unsubscribe from events
                    _fileAccessInterceptor.FileAccessViolationDetected -= OnFileAccessViolation;
                    _fileAccessInterceptor.VaultFileAccessed -= OnFileAccessAuthorized;
                    _fileAccessInterceptor.UnauthorizedFileCopyDetected -= OnUnauthorizedFileCopyDetected;
                    
                    // Dispose safely
                    _fileAccessInterceptor.Dispose();
                    _fileAccessInterceptor = null;
                    
                    _logger?.LogEvent("File access interception stopped", "MainWindow");
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error stopping file access interceptor: {ex.Message}", "MainWindow", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Handle clipboard violation events
        /// Phase 2: Alert user about unauthorized clipboard access
        /// Simplified to show alert message only without clipboard clearing or authorization dialog
        /// </summary>
        /// <param name="sender">ClipboardWatcher that detected the violation</param>
        /// <param name="e">Violation event details</param>
        private void OnClipboardViolation(object? sender, ClipboardViolationEventArgs e)
        {
            try
            {
                // Check if this process has temporary authorization
                string processKey = $"{e.SourceProcess}_{e.ProcessId}";
                if (_temporaryAuthorizations.Contains(processKey))
                {
                    _logger?.LogEvent($"Clipboard access allowed (temporary): {e.SourceProcess} (PID: {e.ProcessId})", "ClipboardWatcher", LogLevel.Info);
                    return; // Allow the operation silently
                }
                
                // Check if process is permanently authorized
                if (_settingsManager.IsProcessAuthorized(e.SourceProcess))
                {
                    _logger?.LogEvent($"Clipboard access allowed (authorized): {e.SourceProcess} (PID: {e.ProcessId})", "ClipboardWatcher", LogLevel.Info);
                    return; // Allow the operation silently
                }
                
                // Update violation counter
                _clipboardViolationCount++;
                
                // Log the violation with file information
                string fileInfo = !string.IsNullOrEmpty(e.AccessedFilePath) ? $"File: {e.AccessedFilePath}" : "File: Unknown";
                _logger?.LogEvent($"Clipboard violation detected: Process '{e.SourceProcess}' (PID: {e.ProcessId}) attempted to copy from vault. {fileInfo}. Operation: {e.OperationType}", "ClipboardWatcher", LogLevel.Warning);
                
                // Update UI on main thread (prevent cross-thread issues) - TELEMETRY ONLY
                Dispatcher.Invoke(() =>
                {
                    // Log telemetry only - no UI alert (handled by ClipboardWatcher internally)
                    string sourcePath = !string.IsNullOrEmpty(e.AccessedFilePath) ? e.AccessedFilePath : "Unknown file";
                    _logger?.LogEvent($"Clipboard violation telemetry: Copy on protected data detected. Path: {sourcePath}", "MainWindow");
                    
                    // Update protection status
                    UpdateProtectionStatusWithActivity(true, $"Clipboard: {System.IO.Path.GetFileNameWithoutExtension(e.SourceProcess)}");
                });
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error handling clipboard violation: {ex.Message}", "MainWindow", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Handle file access violation events
        /// Phase 2: Alert user about unauthorized file access attempts
        /// Enhanced with new authorization dialog and temporary permissions
        /// Issue #2 Enhancement: Delete pasted files when user denies or closes alert
        /// </summary>
        /// <param name="sender">FileAccessInterceptor that detected the violation</param>
        /// <param name="e">Violation event details</param>
        private void OnFileAccessViolation(object? sender, FileAccessViolationEventArgs e)
        {
            try
            {
                // Check if this process has temporary authorization
                string processKey = $"{e.ProcessPath}_{e.ProcessId}";
                if (_temporaryAuthorizations.Contains(processKey))
                {
                    _logger?.LogEvent($"File access allowed (temporary): {e.ProcessPath} (PID: {e.ProcessId})", "FileAccessInterceptor", LogLevel.Info);
                    return; // Allow the operation silently
                }
                
                // Check if process is permanently authorized
                if (_settingsManager.IsProcessAuthorized(e.ProcessPath))
                {
                    _logger?.LogEvent($"File access allowed (authorized): {e.ProcessPath} (PID: {e.ProcessId})", "FileAccessInterceptor", LogLevel.Info);
                    return; // Allow the operation silently
                }
                
                // Update violation counter
                _fileAccessViolationCount++;
                
                // Log the violation
                _logger?.LogEvent($"File access violation: Process '{e.ProcessPath}' (PID: {e.ProcessId}) accessing {e.FilePath}", "FileAccessInterceptor", LogLevel.Warning);
                
                // Check if this is a file copy violation (copied file outside vault)
                bool isFileCopyViolation = e.AccessType == FileAccessType.Copy && !IsFileInVault(e.FilePath);
                
                // Store file path for potential deletion if it's a copy violation
                if (isFileCopyViolation)
                {
                    _pendingFileDeletions[e.FilePath] = $"Copy violation: {e.ProcessPath}";
                    _logger?.LogEvent($"File copy violation detected - file marked for potential deletion: {e.FilePath}", "MainWindow", LogLevel.Warning);
                }
                
                // Update UI on main thread
                Dispatcher.Invoke(() =>
                {
                    // Show enhanced authorization dialog
                    var result = AuthorizationDialog.ShowAuthorizationDialog(
                        e.ProcessPath, 
                        e.ProcessId, 
                        isFileCopyViolation ? "filecopy" : "fileaccess",
                        this);
                    
                    // Handle authorization result
                    switch (result)
                    {
                        case AuthorizationResult.AlwaysAllow:
                            // Already handled by the dialog (adds to settings)
                            _fileAccessInterceptor?.AddAuthorizedProcess(e.ProcessPath);
                            _logger?.LogEvent($"Process '{e.ProcessPath}' permanently authorized for file access", "MainWindow");
                            
                            // Remove from pending deletions since access was allowed
                            if (isFileCopyViolation)
                            {
                                _pendingFileDeletions.Remove(e.FilePath);
                            }
                            break;
                            
                        case AuthorizationResult.AllowOnce:
                            // Add temporary authorization
                            _temporaryAuthorizations.Add(processKey);
                            _logger?.LogEvent($"Process '{e.ProcessPath}' temporarily authorized for file access", "MainWindow");
                            
                            // Remove from pending deletions since access was allowed
                            if (isFileCopyViolation)
                            {
                                _pendingFileDeletions.Remove(e.FilePath);
                            }
                            
                            // Remove temporary authorization after 10 seconds
                            Task.Delay(TimeSpan.FromSeconds(10)).ContinueWith(_ =>
                            {
                                _temporaryAuthorizations.Remove(processKey);
                                _logger?.LogEvent($"Temporary file access authorization expired for {e.ProcessPath}", "MainWindow");
                            });
                            break;
                            
                        case AuthorizationResult.SaveAsAuthorized:
                            // Already handled by the dialog (adds to settings and monitoring lists)
                            // Also update file access interceptor's authorized processes
                            _fileAccessInterceptor?.AddAuthorizedProcess(e.ProcessPath);
                            _logger?.LogEvent($"Process '{e.ProcessPath}' saved as authorized for file operations", "MainWindow");
                            
                            // Remove from pending deletions since access was authorized
                            if (isFileCopyViolation)
                            {
                                _pendingFileDeletions.Remove(e.FilePath);
                            }
                            break;
                            
                        case AuthorizationResult.Deny:
                        default:
                            _logger?.LogEvent($"File access denied for '{e.ProcessPath}' by user", "MainWindow");
                            
                            // Clear clipboard to prevent pasting protected data
                            ClearClipboard();
                            _logger?.LogEvent($"Clipboard cleared - denied file access to '{e.ProcessPath}'", "MainWindow");
                            
                            // Issue #2 Enhancement: Delete the copied file if user denied access
                            if (isFileCopyViolation)
                            {
                                Task.Run(() => DeleteUnauthorizedFile(e.FilePath, e.ProcessPath));
                            }
                            break;
                    }
                    
                    // Update status
                    UpdateProtectionStatusWithActivity(true, $"File access: {System.IO.Path.GetFileNameWithoutExtension(e.ProcessPath)}");
                });
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error handling file access violation: {ex.Message}", "MainWindow", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Handle authorized file access events (for logging purposes)
        /// </summary>
        /// <param name="sender">FileAccessInterceptor</param>
        /// <param name="e">Access event details</param>
        private void OnFileAccessAuthorized(object? sender, FileAccessEventArgs e)
        {
            try
            {
                // Just log authorized access (don't alert user)
                _logger?.LogEvent($"Authorized file access: {e.ProcessPath} accessing {System.IO.Path.GetFileName(e.FilePath)}", "FileAccessInterceptor", LogLevel.Info);
                
                // Update status silently
                Dispatcher.Invoke(() =>
                {
                    UpdateProtectionStatusWithActivity(true, $"Authorized access: {System.IO.Path.GetFileNameWithoutExtension(e.ProcessPath)}");
                });
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error logging authorized file access: {ex.Message}", "MainWindow", LogLevel.Error);
            }
        }
        
        #endregion
        
        #region Settings Integration
        
        /// <summary>
        /// Handles settings changes from the SettingsManager
        /// This addresses Issue #6 by making the master switch actually functional
        /// </summary>
        /// <param name="sender">SettingsManager instance</param>
        /// <param name="e">Settings change event arguments</param>
        private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
        {
            try
            {
                _logger?.LogEvent($"Settings changed: {e.SettingName} = {e.NewValue}", "MainWindow");
                
                // Handle different setting changes
                switch (e.SettingName)
                {
                    case "MasterSwitchEnabled":
                        HandleMasterSwitchChange((bool)e.NewValue);
                        break;
                        
                    case "ProcessAuthorized":
                        // Sync authorization with monitoring components
                        var processPath = e.NewValue?.ToString();
                        if (!string.IsNullOrEmpty(processPath))
                        {
                            _clipboardWatcher?.AddAuthorizedProcess(processPath);
                            _fileAccessInterceptor?.AddAuthorizedProcess(processPath);
                        }
                        break;
                        
                    case "ProcessDeauthorized":
                        // Remove authorization from monitoring components
                        var removedProcessPath = e.OldValue?.ToString();
                        if (!string.IsNullOrEmpty(removedProcessPath))
                        {
                            _clipboardWatcher?.RemoveAuthorizedProcess(removedProcessPath);
                            _fileAccessInterceptor?.RemoveAuthorizedProcess(removedProcessPath);
                        }
                        break;
                        
                    // System Tray Settings Handlers
                    case "ShowTrayOnStartup":
                        HandleTrayIntegrationChange((bool)e.NewValue);
                        break;
                        
                    case "MinimizeToTray":
                        HandleTrayBehaviorChange("MinimizeToTray", (bool)e.NewValue);
                        break;
                        
                    case "CloseToTray":
                        HandleTrayBehaviorChange("CloseToTray", (bool)e.NewValue);
                        break;
                        
                    case "ShowTrayNotifications":
                        HandleTrayNotificationChange((bool)e.NewValue);
                        break;
                        
                    case "StartMinimizedToTray":
                        HandleStartMinimizedToTrayChange((bool)e.NewValue);
                        break;
                        
                    case "BulkUpdate":
                        // Handle bulk settings updates
                        var newSettings = e.NewValue as TaktisSettings;
                        if (newSettings != null)
                        {
                            HandleMasterSwitchChange(newSettings.MasterSwitchEnabled);
                            SyncAuthorizedProcesses(newSettings.AuthorizedProcesses);
                            HandleBulkTraySettingsUpdate(newSettings);
                        }
                        break;
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error handling settings change: {ex.Message}", "MainWindow", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Handles master switch state changes by starting/stopping monitoring
        /// This is the core fix for Issue #6 - Master Switch Not Working
        /// </summary>
        /// <param name="enabled">Whether the master switch is enabled</param>
        private void HandleMasterSwitchChange(bool enabled)
        {
            Dispatcher.Invoke(async () =>
            {
                // Update internal toggle state to match settings
                _masterToggleEnabled = enabled;
                
                // Update the toggle UI to reflect the new state
                UpdateToggleUI(enabled);
                
                if (enabled)
                {
                    // Start monitoring if we have a selected vault
                    if (!string.IsNullOrEmpty(_selectedVaultPath))
                    {
                        _logger?.LogEvent("Master switch enabled - starting monitoring", "MainWindow");
                        
                        // Check if monitoring components are already active to prevent redundant starts
                        bool vaultWatcherActive = _vaultWatcher != null;
                        bool phase2MonitoringActive = _clipboardWatcher != null || _fileAccessInterceptor != null;
                        bool operationProtectionActive = _fileOperationDetector != null;
                        
                        if (!vaultWatcherActive)
                        {
                            StartVaultWatcher(_selectedVaultPath);
                        }
                        
                        if (!phase2MonitoringActive)
                        {
                            StartPhase2Monitoring(_selectedVaultPath);
                        }
                        
                        // Only start file operation protection if it's not already active AND vault needs configuration
                        if (!operationProtectionActive)
                        {
                            // Check if vault configuration is needed
                            bool needsVaultConfiguration = !_vaultConfigurationCompleted || 
                                                          !string.Equals(_lastConfiguredVaultPath, _selectedVaultPath, StringComparison.OrdinalIgnoreCase);
                            
                            if (needsVaultConfiguration)
                            {
                                _ = Task.Run(async () => await StartFileDeletionProtectionAsync(_selectedVaultPath));
                            }
                            else
                            {
                                // Start without progress dialog if already configured
                                StartUnifiedDetectorWithoutDialog(_selectedVaultPath);
                            }
                        }
                        
                        UpdateProtectionStatus(true);
                    }
                    else
                    {
                        // Master switch is enabled but no vault selected
                        UpdateProtectionStatus(false);
                        
                        MessageBox.Show(
                            "Protection enabled but no vault selected.\n\n" +
                            "Please select a vault folder to activate monitoring.",
                            "No Vault Selected",
                            MessageBoxButton.OK,
                            MessageBoxImage.Information);
                    }
                }
                else
                {
                    // Stop all monitoring
                    _logger?.LogEvent("Master switch disabled - stopping all monitoring", "MainWindow");
                    
                    StopVaultWatcher();
                    await StopPhase2Monitoring();
                    StopFileDeletionProtection();
                    
                    UpdateProtectionStatus(false);
                    
                    // Clear temporary authorizations when disabled
                    _temporaryAuthorizations.Clear();
                }
            });
        }
        
        #region Tray Settings Handlers
        
        /// <summary>
        /// Handles ShowTrayOnStartup setting changes - enables/disables tray integration
        /// </summary>
        /// <param name="enabled">Whether tray integration should be enabled</param>
        private void HandleTrayIntegrationChange(bool enabled)
        {
            try
            {
                _logger?.LogEvent($"Handling tray integration change - enabled: {enabled}", "MainWindow");
                
                if (enabled)
                {
                    if (_systemTrayManager == null)
                    {
                        // Initialize tray manager if it doesn't exist
                        _systemTrayManager = new SystemTrayManager(this, _settingsManager, _logger);
                        
                        // Subscribe to tray events
                        _systemTrayManager.ShowWindowRequested += OnTrayShowWindowRequested;
                        _systemTrayManager.ExitApplicationRequested += OnTrayExitApplicationRequested;
                        
                        _logger?.LogEvent("System tray manager created and initialized", "MainWindow");
                    }
                    else
                    {
                        // Re-enable existing tray manager
                        _systemTrayManager.EnableTrayIntegration();
                    }
                    
                    // Update protection status in tray
                    _systemTrayManager.UpdateProtectionStatus(_masterToggleEnabled && !string.IsNullOrEmpty(_selectedVaultPath));
                }
                else
                {
                    // Disable tray integration
                    if (_systemTrayManager != null)
                    {
                        _systemTrayManager.DisableTrayIntegration();
                        _logger?.LogEvent("System tray integration disabled", "MainWindow");
                    }
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error handling tray integration change: {ex.Message}", "MainWindow", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Handles tray behavior setting changes (MinimizeToTray, CloseToTray)
        /// </summary>
        /// <param name="settingName">Name of the setting that changed</param>
        /// <param name="enabled">New value for the setting</param>
        private void HandleTrayBehaviorChange(string settingName, bool enabled)
        {
            try
            {
                _logger?.LogEvent($"Handling tray behavior change - {settingName}: {enabled}", "MainWindow");
                
                // Update the tray manager with current settings
                if (_systemTrayManager != null)
                {
                    _systemTrayManager.UpdateTraySettings(_settingsManager.CurrentSettings);
                    _systemTrayManager.ReloadConfiguration();
                }
                
                // Log specific behavior changes
                switch (settingName)
                {
                    case "MinimizeToTray":
                        _logger?.LogEvent($"Minimize to tray behavior updated: {enabled}", "MainWindow");
                        break;
                    case "CloseToTray":
                        _logger?.LogEvent($"Close to tray behavior updated: {enabled}", "MainWindow");
                        break;
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error handling tray behavior change: {ex.Message}", "MainWindow", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Handles tray notification setting changes
        /// </summary>
        /// <param name="enabled">Whether tray notifications should be enabled</param>
        private void HandleTrayNotificationChange(bool enabled)
        {
            try
            {
                _logger?.LogEvent($"Handling tray notification change - enabled: {enabled}", "MainWindow");
                
                if (_systemTrayManager != null)
                {
                    _systemTrayManager.UpdateNotificationSettings(enabled);
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error handling tray notification change: {ex.Message}", "MainWindow", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Handles StartMinimizedToTray setting changes
        /// This setting takes effect on next application start
        /// </summary>
        /// <param name="enabled">Whether application should start minimized to tray</param>
        private void HandleStartMinimizedToTrayChange(bool enabled)
        {
            try
            {
                _logger?.LogEvent($"StartMinimizedToTray setting changed to: {enabled} (effective on next startup)", "MainWindow");
                
                // This setting only affects the next application startup
                // The current session behavior doesn't change
                // We could optionally show a user notification about this
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error handling StartMinimizedToTray change: {ex.Message}", "MainWindow", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Handles bulk tray settings updates from BulkUpdate events
        /// </summary>
        /// <param name="newSettings">The new settings containing tray configurations</param>
        private void HandleBulkTraySettingsUpdate(TaktisSettings newSettings)
        {
            try
            {
                _logger?.LogEvent("Handling bulk tray settings update", "MainWindow");
                
                // Handle ShowTrayOnStartup
                if (newSettings.ShowTrayOnStartup != (_systemTrayManager != null))
                {
                    HandleTrayIntegrationChange(newSettings.ShowTrayOnStartup);
                }
                
                // Update tray manager with new settings if it exists
                if (_systemTrayManager != null && newSettings.ShowTrayOnStartup)
                {
                    _systemTrayManager.UpdateTraySettings(newSettings);
                    _systemTrayManager.ReloadConfiguration();
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error handling bulk tray settings update: {ex.Message}", "MainWindow", LogLevel.Error);
            }
        }
        
        #endregion
        
        /// <summary>
        /// Validates the current tray settings integration for debugging purposes
        /// </summary>
        private void ValidateTraySettingsIntegration()
        {
            try
            {
                var currentSettings = _settingsManager.CurrentSettings;
                
                _logger?.LogEvent("=== Tray Settings Integration Status ===", "MainWindow");
                _logger?.LogEvent($"ShowTrayOnStartup: {currentSettings.ShowTrayOnStartup}", "MainWindow");
                _logger?.LogEvent($"StartMinimizedToTray: {currentSettings.StartMinimizedToTray}", "MainWindow");
                _logger?.LogEvent($"MinimizeToTray: {currentSettings.MinimizeToTray}", "MainWindow");
                _logger?.LogEvent($"CloseToTray: {currentSettings.CloseToTray}", "MainWindow");
                _logger?.LogEvent($"ShowTrayNotifications: {currentSettings.ShowTrayNotifications}", "MainWindow");
                _logger?.LogEvent($"SystemTrayManager exists: {_systemTrayManager != null}", "MainWindow");
                
                if (_systemTrayManager != null)
                {
                    _logger?.LogEvent($"Tray icon visible: {_systemTrayManager.IsTrayVisible}", "MainWindow");
                }
                
                _logger?.LogEvent("=== End Tray Settings Status ===", "MainWindow");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error validating tray settings integration: {ex.Message}", "MainWindow", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Syncs authorized processes with monitoring components
        /// </summary>
        /// <param name="authorizedProcesses">List of authorized process paths</param>
        private void SyncAuthorizedProcesses(List<string> authorizedProcesses)
        {
            try
            {
                // Clear existing authorizations in monitoring components
                // Note: This is a simple sync - in production you might want more sophisticated logic
                
                foreach (var processPath in authorizedProcesses)
                {
                    _clipboardWatcher?.AddAuthorizedProcess(processPath);
                    _fileAccessInterceptor?.AddAuthorizedProcess(processPath);
                }
                
                _logger?.LogEvent($"Synchronized {authorizedProcesses.Count} authorized processes with monitoring components", "MainWindow");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error synchronizing authorized processes: {ex.Message}", "MainWindow", LogLevel.Error);
            }
        }
        
        #endregion
        
        #region Unified File Operation Detection Methods
        
        /// <summary>
        /// Starts the unified file operation detector without showing progress dialog
        /// Used when vault is already configured and no progress dialog is needed
        /// </summary>
        /// <param name="vaultPath">Vault path to protect</param>
        private async void StartUnifiedDetectorWithoutDialog(string vaultPath)
        {
            try
            {
                _logger?.LogEvent($"Starting unified file operation detector without dialog for vault: {vaultPath}", "MainWindow");
                
                // Initialize the unified file system operation detector
                _fileOperationDetector = new FileSystemOperationDetector(vaultPath, _logger);
                
                // Subscribe to unified operation events
                _fileOperationDetector.MoveOperationDetected += OnMoveOperationDetected;
                _fileOperationDetector.DeleteOperationDetected += OnDeleteOperationDetected;
                _fileOperationDetector.BackupCreated += OnBackupCreated;
                _fileOperationDetector.BackupRestored += OnBackupRestored;
                _fileOperationDetector.FileRestored += OnFileRestored;
                
                // Start monitoring without progress dialog
                bool success = await _fileOperationDetector.StartMonitoringAsync(null);
                
                if (success)
                {
                    _logger?.LogEvent("Unified file operation detector started successfully (no dialog)", "MainWindow");
                    
                    // IMPORTANT: Inject the backup manager from FileSystemOperationDetector into ClipboardWatcher and DragDetector
                    // This ensures both components use the same GitLikeBackupManager instance that has the populated protected files list
                    if (_clipboardWatcher != null && _fileOperationDetector != null)
                    {
                        _clipboardWatcher.SetBackupManager(_fileOperationDetector.BackupManager);
                        _logger?.LogEvent("GitLikeBackupManager injected into ClipboardWatcher for filename-based protection (no dialog)", "MainWindow");
                    }
                    
                    // Upgrade drag detector to multi-folder mode if it exists
                    if (_dragDetector != null && _fileOperationDetector != null)
                    {
                        // Dispose old drag detector and create new one with backup manager
                        _dragDetector.Dispose();
                        _dragDetector = new ProtectedFolderDragDetector(this, _logger, _fileOperationDetector.BackupManager);
                        _logger?.LogEvent("ProtectedFolderDragDetector upgraded to multi-folder mode (no dialog)", "MainWindow");
                    }
                }
                else
                {
                    _logger?.LogEvent("Failed to start unified file operation detector (no dialog)", "MainWindow", LogLevel.Error);
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error starting unified detector without dialog: {ex.Message}", "MainWindow", LogLevel.Error);
            }
        }
        
        #endregion
        
        #region File Deletion Protection Integration
        
        /// <summary>
        /// Starts unified file operation protection with progress dialog feedback
        /// This initializes the backup system, deletion and move monitoring
        /// </summary>
        /// <param name="vaultPath">Path of the vault to protect</param>
        private async Task StartFileDeletionProtectionAsync(string vaultPath)
        {
            try
            {
                // Show progress dialog on UI thread
                await Dispatcher.InvokeAsync(() =>
                {
                    _progressDialog = new VaultConfiguringProgressDialog();
                    _progressDialog.Owner = this;
                    _progressDialog.Show();
                });
                
                _logger?.LogEvent($"Starting unified file operation protection for vault: {vaultPath}", "MainWindow");
                
                // Initialize the unified file system operation detector
                _fileOperationDetector = new FileSystemOperationDetector(vaultPath, _logger);
                
                // Subscribe to unified operation events
                _fileOperationDetector.MoveOperationDetected += OnMoveOperationDetected;
                _fileOperationDetector.DeleteOperationDetected += OnDeleteOperationDetected;
                _fileOperationDetector.BackupCreated += OnBackupCreated;
                _fileOperationDetector.BackupRestored += OnBackupRestored;
                _fileOperationDetector.FileRestored += OnFileRestored;
                
                // Start monitoring with progress updates
                bool success = await _fileOperationDetector.StartMonitoringAsync((progress, message) =>
                {
                    // Update progress dialog on UI thread
                    Dispatcher.InvokeAsync(() =>
                    {
                        _progressDialog?.UpdateProgress(progress, message);
                    });
                });
                
                if (success)
                {
                    _logger?.LogEvent("Unified file operation protection started successfully", "MainWindow");
                    
                    // Mark vault as configured
                    _lastConfiguredVaultPath = vaultPath;
                    _vaultConfigurationCompleted = true;
                    
                    // IMPORTANT: Inject the backup manager from FileSystemOperationDetector into ClipboardWatcher and DragDetector
                    // This ensures both components use the same GitLikeBackupManager instance that has the populated protected files list
                    if (_clipboardWatcher != null && _fileOperationDetector != null)
                    {
                        _clipboardWatcher.SetBackupManager(_fileOperationDetector.BackupManager);
                        _logger?.LogEvent("GitLikeBackupManager injected into ClipboardWatcher for filename-based protection", "MainWindow");
                    }
                    
                    // Upgrade drag detector to multi-folder mode if it exists
                    if (_dragDetector != null && _fileOperationDetector != null)
                    {
                        // Dispose old drag detector and create new one with backup manager
                        _dragDetector.Dispose();
                        _dragDetector = new ProtectedFolderDragDetector(this, _logger, _fileOperationDetector.BackupManager);
                        _logger?.LogEvent("ProtectedFolderDragDetector upgraded to multi-folder mode", "MainWindow");
                    }
                    
                    // Complete the progress dialog
                    await Dispatcher.InvokeAsync(() =>
                    {
                        _progressDialog?.CompleteProgress("Vault configuration completed successfully!");
                    });
                }
                else
                {
                    _logger?.LogEvent("Failed to start unified file operation protection", "MainWindow", LogLevel.Error);
                    
                    // Show error in progress dialog
                    await Dispatcher.InvokeAsync(() =>
                    {
                        _progressDialog?.CompleteProgress("Error: Failed to configure vault protection", true);
                    });
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Exception starting unified file operation protection: {ex.Message}", "MainWindow", LogLevel.Error);
                
                // Show error in progress dialog
                await Dispatcher.InvokeAsync(() =>
                {
                    _progressDialog?.CompleteProgress($"Configuration error: {ex.Message}", true);
                });
            }
        }
        
        /// <summary>
        /// Stops unified file operation protection and cleans up resources
        /// </summary>
        private void StopFileDeletionProtection()
        {
            try
            {
                // Stop unified file operation detector
                if (_fileOperationDetector != null)
                {
                    // Clear backup manager from ClipboardWatcher before disposing FileSystemOperationDetector
                    if (_clipboardWatcher != null)
                    {
                        _clipboardWatcher.SetBackupManager(null);
                        _logger?.LogEvent("GitLikeBackupManager cleared from ClipboardWatcher", "MainWindow");
                    }
                    
                    // Unsubscribe from events
                    _fileOperationDetector.MoveOperationDetected -= OnMoveOperationDetected;
                    _fileOperationDetector.DeleteOperationDetected -= OnDeleteOperationDetected;
                    _fileOperationDetector.BackupCreated -= OnBackupCreated;
                    _fileOperationDetector.BackupRestored -= OnBackupRestored;
                    _fileOperationDetector.FileRestored -= OnFileRestored;
                    
                    // Stop and dispose
                    _fileOperationDetector.StopMonitoring();
                    _fileOperationDetector.Dispose();
                    _fileOperationDetector = null;
                    
                    _logger?.LogEvent("Unified file operation protection stopped", "MainWindow");
                }
                
                // Close progress dialog if still open
                _progressDialog?.Close();
                _progressDialog = null;
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error stopping unified file operation protection: {ex.Message}", "MainWindow", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Handle file deletion attempt events
        /// </summary>
        /// <param name="sender">FileSystemOperationDetector</param>
        /// <param name="e">Deletion event details</param>
        private void OnFileDeleteAttempted(object? sender, FileDeleteAttemptEventArgs e)
        {
            try
            {
                _logger?.LogEvent($"File deletion attempt detected: {e.FilePath} by {e.ProcessName} (Action: {e.Action})", "MainWindow", LogLevel.Warning);
                
                // Update UI on main thread
                Dispatcher.Invoke(() =>
                {
                    UpdateProtectionStatusWithActivity(true, $"Delete blocked: {System.IO.Path.GetFileName(e.FilePath)}");
                });
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error handling file deletion attempt: {ex.Message}", "MainWindow", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Handle backup creation events
        /// </summary>
        /// <param name="sender">FileSystemOperationDetector</param>
        /// <param name="e">Backup event details</param>
        private void OnBackupCreated(object? sender, BackupEventArgs e)
        {
            try
            {
                _logger?.LogEvent($"Backup created for {e.OriginalPath}: {e.BackupPath}", "MainWindow");
                
                // Update UI silently for backup operations
                Dispatcher.Invoke(() =>
                {
                    UpdateProtectionStatusWithActivity(true, $"Backup: {System.IO.Path.GetFileName(e.OriginalPath)}");
                });
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error handling backup creation: {ex.Message}", "MainWindow", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Handle backup restoration events
        /// </summary>
        /// <param name="sender">FileSystemOperationDetector</param>
        /// <param name="e">Backup event details</param>
        private void OnBackupRestored(object? sender, BackupEventArgs e)
        {
            try
            {
                _logger?.LogEvent($"File restored from backup: {e.OriginalPath} from {e.BackupPath}", "MainWindow");
                
                // Update UI to show restoration
                Dispatcher.Invoke(() =>
                {
                    UpdateProtectionStatusWithActivity(true, $"Restored: {System.IO.Path.GetFileName(e.OriginalPath)}");
                });
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error handling backup restoration: {ex.Message}", "MainWindow", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Handle unified move operation detection events
        /// </summary>
        /// <param name="sender">FileSystemOperationDetector</param>
        /// <param name="e">Move operation event details</param>
        private void OnMoveOperationDetected(object? sender, FileOperationEventArgs e)
        {
            try
            {
                _logger?.LogEvent($"Move operation detected: {e.SourcePath} -> {e.DestinationPath} by {e.ProcessName} (Authorized: {e.IsAuthorized})", "MainWindow", LogLevel.Warning);
                
                // Update UI on main thread
                Dispatcher.Invoke(() =>
                {
                    string fileName = System.IO.Path.GetFileName(e.SourcePath);
                    string activityText = e.IsAuthorized ? $"Move allowed: {fileName}" : $"Move blocked: {fileName}";
                    UpdateProtectionStatusWithActivity(true, activityText);
                });
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error handling move operation detection: {ex.Message}", "MainWindow", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Handle unified delete operation detection events
        /// </summary>
        /// <param name="sender">FileSystemOperationDetector</param>
        /// <param name="e">Delete operation event details</param>
        private void OnDeleteOperationDetected(object? sender, FileOperationEventArgs e)
        {
            try
            {
                _logger?.LogEvent($"Delete operation detected: {e.SourcePath} by {e.ProcessName} (Authorized: {e.IsAuthorized})", "MainWindow", LogLevel.Warning);
                
                // Update UI on main thread
                Dispatcher.Invoke(() =>
                {
                    string fileName = System.IO.Path.GetFileName(e.SourcePath);
                    string activityText = e.IsAuthorized ? $"Delete allowed: {fileName}" : $"Delete blocked: {fileName}";
                    UpdateProtectionStatusWithActivity(true, activityText);
                });
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error handling delete operation detection: {ex.Message}", "MainWindow", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Handle file restoration events
        /// </summary>
        /// <param name="sender">FileSystemOperationDetector</param>
        /// <param name="e">File restoration event details</param>
        private void OnFileRestored(object? sender, FileRestorationEventArgs e)
        {
            try
            {
                _logger?.LogEvent($"File restored: {e.FilePath} (Reason: {e.RestoreReason})", "MainWindow");
                
                // Update UI to show restoration
                Dispatcher.Invoke(() =>
                {
                    UpdateProtectionStatusWithActivity(true, $"File restored: {System.IO.Path.GetFileName(e.FilePath)}");
                });
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error handling file restoration: {ex.Message}", "MainWindow", LogLevel.Error);
            }
        }
        
        #endregion
        
        #region Helper Methods - File Management
        
        /// <summary>
        /// Checks if a file path is within the vault directory
        /// </summary>
        /// <param name="filePath">File path to check</param>
        /// <returns>True if the file is in the vault</returns>
        private bool IsFileInVault(string filePath)
        {
            if (string.IsNullOrEmpty(filePath) || string.IsNullOrEmpty(_selectedVaultPath))
                return false;

            try
            {
                string fullPath = System.IO.Path.GetFullPath(filePath);
                string fullVaultPath = System.IO.Path.GetFullPath(_selectedVaultPath);
                
                return fullPath.StartsWith(fullVaultPath, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }
        
        /// <summary>
        /// Deletes an unauthorized file that was copied from the vault
        /// Issue #2 Enhancement: Delete pasted files when user denies access
        /// </summary>
        /// <param name="filePath">Path of the file to delete</param>
        /// <param name="sourceProcess">Process that created the unauthorized copy</param>
        private void DeleteUnauthorizedFile(string filePath, string sourceProcess)
        {
            try
            {
                // Verify the file exists and is not in the vault (safety check)
                if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
                {
                    _logger?.LogEvent($"File deletion skipped - file does not exist: {filePath}", "MainWindow", LogLevel.Warning);
                    return;
                }
                
                // Double-check that the file is not within the vault (prevent accidental vault file deletion)
                if (IsFileInVault(filePath))
                {
                    _logger?.LogEvent($"File deletion BLOCKED - attempted to delete vault file: {filePath}", "MainWindow", LogLevel.Error);
                    return;
                }
                
                // Get file info for logging
                var fileInfo = new FileInfo(filePath);
                string fileName = System.IO.Path.GetFileName(filePath);
                long fileSize = fileInfo.Length;
                
                // Attempt to delete the unauthorized copy
                File.Delete(filePath);
                
                // Remove from pending deletions
                _pendingFileDeletions.Remove(filePath);
                
                // Log successful deletion
                _logger?.LogEvent($"UNAUTHORIZED FILE DELETED: '{fileName}' ({fileSize} bytes) copied by {sourceProcess} - Access denied by user", "MainWindow", LogLevel.Warning);
                
                // Update UI on main thread
                Dispatcher.Invoke(() =>
                {
                    // Optional: Show notification that file was deleted
                    // For now, just log it - you could add a toast notification here
                    _logger?.LogEvent($"Vault protection active: Deleted unauthorized copy of '{fileName}'", "MainWindow");
                });
            }
            catch (UnauthorizedAccessException)
            {
                _logger?.LogEvent($"File deletion failed - access denied: {filePath} (file may be in use or protected)", "MainWindow", LogLevel.Warning);
            }
            catch (IOException ex)
            {
                _logger?.LogEvent($"File deletion failed - I/O error: {filePath} - {ex.Message}", "MainWindow", LogLevel.Warning);
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"File deletion failed - unexpected error: {filePath} - {ex.Message}", "MainWindow", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Clears the clipboard to prevent pasting protected data
        /// Used when user denies clipboard access to vault content
        /// </summary>
        private void ClearClipboard()
        {
            try
            {
                // Clear the clipboard on the UI thread
                Dispatcher.Invoke(() =>
                {
                    try
                    {
                        Clipboard.Clear();
                        _logger?.LogEvent("Clipboard successfully cleared", "MainWindow");
                    }
                    catch (Exception ex)
                    {
                        _logger?.LogEvent($"Failed to clear clipboard: {ex.Message}", "MainWindow", LogLevel.Warning);
                        
                        // Try alternative method: set clipboard to empty text
                        try
                        {
                            Clipboard.SetText(string.Empty);
                            _logger?.LogEvent("Clipboard cleared using alternative method (empty text)", "MainWindow");
                        }
                        catch (Exception altEx)
                        {
                            _logger?.LogEvent($"Alternative clipboard clear also failed: {altEx.Message}", "MainWindow", LogLevel.Error);
                        }
                    }
                });
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error in ClearClipboard method: {ex.Message}", "MainWindow", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Monitors clipboard for paste operation and clears it after first use
        /// This implements proper "Allow Once" behavior for clipboard operations
        /// </summary>
        /// <param name="processKey">Process key for temporary authorization</param>
        /// <param name="processName">Process name for logging</param>
        private async void MonitorClipboardForPasteOperation(string processKey, string processName)
        {
            try
            {
                string currentClipboardContent = null;
                
                // Get the current clipboard content to monitor for changes
                await Dispatcher.InvokeAsync(() =>
                {
                    try
                    {
                        if (Clipboard.ContainsText())
                        {
                            currentClipboardContent = Clipboard.GetText();
                        }
                    }
                    catch
                    {
                        // Ignore clipboard access errors
                    }
                });
                
                _logger?.LogEvent($"Started monitoring clipboard for paste operation (Allow Once) for {processName}", "MainWindow");
                
                // Monitor for a reasonable time period (10 seconds)
                var timeout = DateTime.Now.AddSeconds(10);
                var checkInterval = TimeSpan.FromSeconds(1);
                
                while (DateTime.Now < timeout && _temporaryAuthorizations.Contains(processKey))
                {
                    await Task.Delay(checkInterval);
                    
                    // Check if clipboard content has changed (indicating a paste operation occurred)
                    bool clipboardChanged = false;
                    await Dispatcher.InvokeAsync(() =>
                    {
                        try
                        {
                            string newContent = null;
                            if (Clipboard.ContainsText())
                            {
                                newContent = Clipboard.GetText();
                            }
                            
                            // If clipboard content changed or is now empty, assume paste occurred
                            clipboardChanged = (currentClipboardContent != newContent) ||
                                             (!Clipboard.ContainsData(System.Windows.DataFormats.Text) && !string.IsNullOrEmpty(currentClipboardContent));
                        }
                        catch
                        {
                            // Treat clipboard access errors as potential paste operation
                            clipboardChanged = true;
                        }
                    });
                    
                    if (clipboardChanged)
                    {
                        // Clipboard changed - paste operation detected
                        _logger?.LogEvent($"Paste operation detected for {processName} - clearing authorization and clipboard", "MainWindow");
                        
                        // Remove temporary authorization
                        _temporaryAuthorizations.Remove(processKey);
                        
                        // Clear clipboard to prevent further pasting
                        ClearClipboard();
                        
                        _logger?.LogEvent($"Allow Once completed for {processName} - clipboard cleared after paste operation", "MainWindow");
                        return;
                    }
                }
                
                // If we reach here, either timeout occurred or authorization was removed elsewhere
                if (_temporaryAuthorizations.Contains(processKey))
                {
                    _temporaryAuthorizations.Remove(processKey);
                    _logger?.LogEvent($"Allow Once timeout reached for {processName} - removing authorization", "MainWindow");
                    
                    // Clear clipboard as a safety measure
                    ClearClipboard();
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error monitoring clipboard for paste operation: {ex.Message}", "MainWindow", LogLevel.Error);
                
                // Clean up on error
                _temporaryAuthorizations.Remove(processKey);
                ClearClipboard();
            }
        }
        
        #endregion
        
        #region Authorized File Copy Management (Requirements 1 & 4)
        
        /// <summary>
        /// Lightweight check for monthly cleanup - only performs cleanup if it's the 1st of a new month
        /// This approach is foolproof and works regardless of application shutdowns
        /// </summary>
        private void CheckMonthlyCleanupIfNeeded()
        {
            try
            {
                DateTime now = DateTime.Now;
                
                // Only perform cleanup if:
                // 1. It's the 1st day of the month, AND
                // 2. We haven't cleaned up this month yet
                if (now.Day == 1 && 
                    (now.Month != _lastMonthlyCleanup.Month || now.Year != _lastMonthlyCleanup.Year))
                {
                    PerformMonthlyCleanup();
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error during monthly cleanup check: {ex.Message}", "MainWindow", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Performs the actual monthly cleanup of the authorized file copy list
        /// Clears the list and updates the last cleanup timestamp
        /// </summary>
        private void PerformMonthlyCleanup()
        {
            try
            {
                // Clear the authorized file copy list
                int clearedCount = _authorizedFileCopy.Count;
                _authorizedFileCopy.Clear();
                
                // Update the last cleanup date
                _lastMonthlyCleanup = DateTime.Now;
                
                _logger?.LogEvent($"Monthly cleanup performed: Cleared {clearedCount} authorized file copy paths. Users should tidy up any unauthorized protected file copies.", "MainWindow");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error during monthly cleanup: {ex.Message}", "MainWindow", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Adds a file path to the authorized file copy list (Requirement 1)
        /// </summary>
        /// <param name="filePath">Complete path of the authorized file copy</param>
        private void AddAuthorizedFileCopy(string filePath)
        {
            try
            {
                if (string.IsNullOrEmpty(filePath))
                    return;
                
                // Add the file path to the authorized list
                _authorizedFileCopy.Add(filePath);
                
                _logger?.LogEvent($"File copy authorized: {filePath} (Total authorized: {_authorizedFileCopy.Count})", "MainWindow");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error adding authorized file copy: {ex.Message}", "MainWindow", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Checks if a file copy is already authorized (Requirement 1)
        /// Performs lightweight monthly cleanup check if needed
        /// </summary>
        /// <param name="filePath">File path to check</param>
        /// <returns>True if the file copy is authorized</returns>
        private bool IsFileCopyAuthorized(string filePath)
        {
            try
            {
                if (string.IsNullOrEmpty(filePath))
                    return false;
                
                // Lightweight monthly cleanup check (only when needed)
                CheckMonthlyCleanupIfNeeded();
                
                return _authorizedFileCopy.Contains(filePath);
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error checking authorized file copy: {ex.Message}", "MainWindow", LogLevel.Error);
                return false;
            }
        }
        
        /// <summary>
        /// Checks if a file is already pending authorization (Requirement 4)
        /// </summary>
        /// <param name="filePath">File path to check</param>
        /// <returns>True if the file is already pending authorization</returns>
        private bool IsFilePendingAuthorization(string filePath)
        {
            return !string.IsNullOrEmpty(filePath) && _pendingAuthorizedFileCopy.Contains(filePath);
        }
        
        /// <summary>
        /// Adds a file path to the pending authorized file copy list (Requirement 4)
        /// </summary>
        /// <param name="filePath">Complete path of the file awaiting user decision</param>
        private void AddPendingFileCopy(string filePath)
        {
            try
            {
                if (string.IsNullOrEmpty(filePath))
                    return;
                
                _pendingAuthorizedFileCopy.Add(filePath);
                
                _logger?.LogEvent($"File copy pending authorization: {filePath}", "MainWindow");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error adding pending file copy: {ex.Message}", "MainWindow", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Removes a file path from the pending authorized file copy list (Requirement 4)
        /// Called when user makes a decision (delete or ignore)
        /// </summary>
        /// <param name="filePath">Complete path of the file to remove from pending</param>
        private void RemovePendingFileCopy(string filePath)
        {
            try
            {
                if (string.IsNullOrEmpty(filePath))
                    return;
                
                _pendingAuthorizedFileCopy.Remove(filePath);
                
                _logger?.LogEvent($"File copy removed from pending: {filePath}", "MainWindow");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error removing pending file copy: {ex.Message}", "MainWindow", LogLevel.Error);
            }
        }
        
        
        /// <summary>
        /// Handle unauthorized file copy detection events (Requirements 2 & 3)
        /// Shows the new UnauthorizedProtectedFileCopyDialog and handles user decision
        /// </summary>
        /// <param name="sender">FileAccessInterceptor that detected the copy</param>
        /// <param name="e">Unauthorized file copy event details</param>
        private void OnUnauthorizedFileCopyDetected(object? sender, UnauthorizedFileCopyEventArgs e)
        {
            try
            {
                // Update UI on main thread
                Dispatcher.Invoke(() =>
                {
                    try
                    {
                        // Log the unauthorized file copy detection
                        _logger?.LogEvent($"Unauthorized protected file copy detected: {e.FilePath} (Size: {e.FileSize} bytes, Modified: {e.LastModified})", "MainWindow", LogLevel.Warning);
                        
                        // Show the new unauthorized file copy dialog (Requirement 2)
                        var result = UnauthorizedProtectedFileCopyDialog.ShowDialog(
                            e.FilePath,
                            this);
                        
                        // Handle user decision (Requirement 2)
                        switch (result)
                        {
                            case UnauthorizedFileCopyResult.Delete:
                                // User chose to delete the file
                                Task.Run(() => DeleteUnauthorizedFile(e.FilePath, "Unauthorized copy"));
                                _logger?.LogEvent($"User chose to DELETE unauthorized file copy: {e.FilePath}", "MainWindow");
                                
                                // Clear clipboard to prevent pasting protected data
                                ClearClipboard();
                                _logger?.LogEvent("Clipboard cleared after denying unauthorized file copy", "MainWindow");
                                break;
                                
                            case UnauthorizedFileCopyResult.Ignore:
                                // User chose to authorize the file copy (Requirement 1)
                                AddAuthorizedFileCopy(e.FilePath);
                                _logger?.LogEvent($"User chose to AUTHORIZE file copy: {e.FilePath}", "MainWindow");
                                break;
                                
                            default:
                                // Should not reach here, but handle as delete for security
                                Task.Run(() => DeleteUnauthorizedFile(e.FilePath, "Unauthorized copy - default action"));
                                _logger?.LogEvent($"Unknown dialog result - DELETING unauthorized file copy for security: {e.FilePath}", "MainWindow", LogLevel.Warning);
                                break;
                        }
                        
                        // Remove from pending list since user has made a decision (Requirement 4)
                        RemovePendingFileCopy(e.FilePath);
                        
                        // Update activity status
                        UpdateProtectionStatusWithActivity(true, $"File copy: {System.IO.Path.GetFileName(e.FilePath)}");
                    }
                    catch (Exception dialogEx)
                    {
                        _logger?.LogEvent($"Error showing unauthorized file copy dialog: {dialogEx.Message}", "MainWindow", LogLevel.Error);
                        
                        // Fallback: Delete the file for security if dialog fails
                        Task.Run(() => DeleteUnauthorizedFile(e.FilePath, "Dialog error fallback"));
                        RemovePendingFileCopy(e.FilePath);
                    }
                });
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error handling unauthorized file copy detection: {ex.Message}", "MainWindow", LogLevel.Error);
                
                // Safety fallback: Remove from pending list
                try
                {
                    RemovePendingFileCopy(e.FilePath);
                }
                catch
                {
                    // Ignore cleanup errors
                }
            }
        }
        
        #endregion
        
        /// <summary>
        /// Window closing event handler
        /// Performs cleanup before the window closes following safety guidelines
        /// Handles CloseToTray behavior when enabled
        /// </summary>
        /// <param name="sender">The window being closed</param>
        /// <param name="e">Cancel event arguments</param>
        private async void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            try
            {
                // Check if this is a close-to-tray scenario (not an explicit exit from tray)
                if (!_isExitingFromTray && _settingsManager.CloseToTray && _systemTrayManager != null)
                {
                    // Cancel the close and hide to system tray instead
                    e.Cancel = true;
                    this.Hide();
                    _systemTrayManager.ShowTrayIcon();
                    
                    _logger?.LogEvent("Window closed to system tray (CloseToTray enabled)", "MainWindow");
                    
                    // Show notification if enabled
                    if (_settingsManager.ShowTrayNotifications)
                    {
                        _systemTrayManager.ShowNotification(
                            "Taktis Lite DLP",
                            "Application minimized to system tray. Protection services remain active.",
                            NotificationType.Info);
                    }
                    
                    return; // Exit early - don't perform shutdown cleanup
                }
                
                // Check if password verification is required for actual application exit
                // Skip password prompt if exiting from tray (password already verified in SystemTrayManager)
                if (_settingsManager.IsPasswordSet() && !_isExitingFromTray)
                {
                    string operationDescription = "Close Taktis Lite DLP application";
                    if (!PasswordPromptDialog.PromptForPassword(operationDescription, "System", _settingsManager, this))
                    {
                        // Password verification failed - cancel the close operation
                        e.Cancel = true;
                        _logger?.LogEvent("Application exit cancelled - password verification failed (from window)", "MainWindow");
                        return;
                    }
                }
                
                _logger?.LogEvent($"Application shutting down ({(_isExitingFromTray ? "from system tray" : "from main window")})", "MainWindow");
                
                // Unsubscribe from settings events
                _settingsManager.SettingsChanged -= OnSettingsChanged;
                
                // Phase 1 cleanup: Stop vault monitoring
                StopVaultWatcher();
                
                // Phase 2 cleanup: Stop clipboard and file access monitoring
                await StopPhase2Monitoring();
                
                // Stop file deletion protection
                StopFileDeletionProtection();
                
                // Stop sidekick watchdog
                StopSidekick();
                
                // Clear temporary authorizations
                _temporaryAuthorizations.Clear();
                
                // Cleanup system tray
                if (_systemTrayManager != null)
                {
                    try
                    {
                        // Disable tray integration before disposing to ensure clean shutdown
                        _systemTrayManager.DisableTrayIntegration();
                        
                        // Unsubscribe from events
                        _systemTrayManager.ShowWindowRequested -= OnTrayShowWindowRequested;
                        _systemTrayManager.ExitApplicationRequested -= OnTrayExitApplicationRequested;
                        
                        // Dispose the manager
                        _systemTrayManager.Dispose();
                        _systemTrayManager = null;
                        
                        _logger?.LogEvent("System tray manager cleaned up and disposed", "MainWindow");
                    }
                    catch (Exception trayEx)
                    {
                        _logger?.LogEvent($"Error disposing system tray: {trayEx.Message}", "MainWindow", LogLevel.Error);
                        System.Diagnostics.Debug.WriteLine($"Error disposing system tray: {trayEx.Message}");
                    }
                }
                
                // Dispose logger last
                _logger?.Dispose();
                _logger = null;
            }
            catch (Exception ex)
            {
                // Silent cleanup - don't prevent shutdown
                System.Diagnostics.Debug.WriteLine($"Cleanup error: {ex.Message}");
            }
        }
    }
}