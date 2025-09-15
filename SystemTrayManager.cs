using System;
using System.Drawing;
using System.IO;
using System.Windows;
using System.Windows.Forms;
using TaktisLiteDLP;
using Application = System.Windows.Application;

namespace TaktisLiteDLP
{
    /// <summary>
    /// Manages system tray integration for TaktisLiteDLP application
    /// Provides background operation, tray notifications, and quick access features
    /// </summary>
    public class SystemTrayManager : IDisposable
    {
        #region Fields

        private readonly MainWindow _mainWindow;
        private readonly SettingsManager _settingsManager;
        private readonly Logger? _logger;
        
        private NotifyIcon? _notifyIcon;
        private TrayContextMenu? _contextMenu;
        private TrayNotificationManager? _notificationManager;
        private TrayIconGenerator? _iconGenerator;
        
        private bool _isExiting = false;
        private bool _disposed = false;

        #endregion

        #region Constructor

        /// <summary>
        /// Initializes the system tray manager
        /// </summary>
        /// <param name="mainWindow">Reference to the main application window</param>
        /// <param name="settingsManager">Settings manager instance</param>
        /// <param name="logger">Logger instance for debugging</param>
        public SystemTrayManager(MainWindow mainWindow, SettingsManager settingsManager, Logger? logger = null)
        {
            _mainWindow = mainWindow ?? throw new ArgumentNullException(nameof(mainWindow));
            _settingsManager = settingsManager ?? throw new ArgumentNullException(nameof(settingsManager));
            _logger = logger;

            try
            {
                InitializeSystemTray();
                _logger?.LogEvent("SystemTrayManager initialized successfully", "SystemTrayManager");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error initializing SystemTrayManager: {ex.Message}", "SystemTrayManager", LogLevel.Error);
                throw;
            }
        }

        #endregion

        #region Events

        /// <summary>
        /// Event raised when the user requests to show the main window from tray
        /// </summary>
        public event EventHandler? ShowWindowRequested;

        /// <summary>
        /// Event raised when the user requests to exit the application from tray
        /// </summary>
        public event EventHandler? ExitApplicationRequested;

        #endregion

        #region Public Properties

        /// <summary>
        /// Gets whether the system tray is currently visible
        /// </summary>
        public bool IsTrayVisible => _notifyIcon?.Visible == true;

        /// <summary>
        /// Gets or sets whether the application is in exit mode (true exit vs hide to tray)
        /// </summary>
        public bool IsExiting
        {
            get => _isExiting;
            set => _isExiting = value;
        }

        #endregion

        #region Public Methods

        /// <summary>
        /// Shows the system tray icon
        /// </summary>
        public void ShowTrayIcon()
        {
            try
            {
                if (_notifyIcon != null && _settingsManager.CurrentSettings.ShowTrayOnStartup)
                {
                    _notifyIcon.Visible = true;
                    _logger?.LogEvent("System tray icon shown", "SystemTrayManager");
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error showing tray icon: {ex.Message}", "SystemTrayManager", LogLevel.Error);
            }
        }

        /// <summary>
        /// Hides the system tray icon
        /// </summary>
        public void HideTrayIcon()
        {
            try
            {
                if (_notifyIcon != null)
                {
                    _notifyIcon.Visible = false;
                    _logger?.LogEvent("System tray icon hidden", "SystemTrayManager");
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error hiding tray icon: {ex.Message}", "SystemTrayManager", LogLevel.Error);
            }
        }

        /// <summary>
        /// Updates the tray icon to reflect current protection status
        /// </summary>
        /// <param name="isProtected">Whether protection is currently active</param>
        /// <param name="hasActivity">Whether there's recent protection activity</param>
        public void UpdateTrayIcon(bool isProtected, bool hasActivity = false)
        {
            try
            {
                if (_notifyIcon == null || _iconGenerator == null) return;

                var newIcon = _iconGenerator.GenerateIcon(isProtected, hasActivity);
                _notifyIcon.Icon = newIcon;

                // Update tooltip
                var vaultPath = _settingsManager.LastSelectedVaultPath;
                var vaultName = !string.IsNullOrEmpty(vaultPath) ? Path.GetFileName(vaultPath) : "No Vault";
                var statusText = isProtected ? "Protected" : "Not Protected";
                
                _notifyIcon.Text = $"TaktisLiteDLP - {statusText}\nVault: {vaultName}";

                _logger?.LogEvent($"Tray icon updated - Protected: {isProtected}, Activity: {hasActivity}", "SystemTrayManager");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error updating tray icon: {ex.Message}", "SystemTrayManager", LogLevel.Error);
            }
        }

        /// <summary>
        /// Shows a balloon notification in the system tray
        /// </summary>
        /// <param name="title">Notification title</param>
        /// <param name="message">Notification message</param>
        /// <param name="type">Type of notification (info, warning, error)</param>
        /// <param name="timeout">Display timeout in milliseconds</param>
        public void ShowNotification(string title, string message, NotificationType type = NotificationType.Info, int timeout = 3000)
        {
            try
            {
                if (!_settingsManager.CurrentSettings.ShowTrayNotifications)
                {
                    _logger?.LogEvent("Tray notification suppressed by user settings", "SystemTrayManager");
                    return;
                }

                _notificationManager?.ShowNotification(title, message, type, timeout);
                _logger?.LogEvent($"Tray notification shown: {title} - {message}", "SystemTrayManager");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error showing tray notification: {ex.Message}", "SystemTrayManager", LogLevel.Error);
            }
        }

        /// <summary>
        /// Handles window minimize event - hides to tray if enabled
        /// </summary>
        public void OnWindowMinimize()
        {
            try
            {
                if (_settingsManager.CurrentSettings.MinimizeToTray)
                {
                    _mainWindow.Hide();
                    ShowNotification("TaktisLiteDLP", "Application minimized to system tray", NotificationType.Info, 2000);
                    _logger?.LogEvent("Window minimized to system tray", "SystemTrayManager");
                }
                else
                {
                    _mainWindow.WindowState = WindowState.Minimized;
                    _logger?.LogEvent("Window minimized to taskbar", "SystemTrayManager");
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error handling window minimize: {ex.Message}", "SystemTrayManager", LogLevel.Error);
            }
        }

        /// <summary>
        /// Handles window close event - hides to tray or exits based on settings
        /// </summary>
        /// <returns>True if the close should be cancelled (hide to tray), False to proceed with actual close</returns>
        public bool OnWindowClose()
        {
            try
            {
                if (_isExiting || !_settingsManager.CurrentSettings.CloseToTray)
                {
                    _logger?.LogEvent("Window closing - actual exit", "SystemTrayManager");
                    return false; // Proceed with actual close
                }

                // Hide to tray instead of closing
                _mainWindow.Hide();
                ShowNotification("TaktisLiteDLP", "Application continues running in system tray", NotificationType.Info, 2000);
                _logger?.LogEvent("Window close cancelled - hidden to system tray", "SystemTrayManager");
                return true; // Cancel the close
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error handling window close: {ex.Message}", "SystemTrayManager", LogLevel.Error);
                return false;
            }
        }

        /// <summary>
        /// Shows or restores the main window from system tray
        /// </summary>
        public void ShowMainWindow()
        {
            try
            {
                if (_mainWindow.WindowState == WindowState.Minimized)
                {
                    _mainWindow.WindowState = WindowState.Normal;
                }

                _mainWindow.Show();
                _mainWindow.Activate();
                _mainWindow.Topmost = true;  // Bring to front
                _mainWindow.Topmost = false; // Remove always on top
                _mainWindow.Focus();

                _logger?.LogEvent("Main window restored from system tray", "SystemTrayManager");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error showing main window: {ex.Message}", "SystemTrayManager", LogLevel.Error);
            }
        }

        /// <summary>
        /// Initiates application exit (actual termination)
        /// Requires password verification and performs actual cleanup
        /// </summary>
        public void ExitApplication()
        {
            try
            {
                _logger?.LogEvent("Application exit requested from system tray", "SystemTrayManager");
                
                // Check if password verification is required
                if (_settingsManager.IsPasswordSet())
                {
                    // Prompt for password on the main window thread
                    bool passwordVerified = false;
                    
                    _mainWindow.Dispatcher.Invoke(() =>
                    {
                        // Use null owner if main window is hidden to ensure dialog visibility
                        Window? dialogOwner = _mainWindow.IsVisible ? _mainWindow : null;
                        passwordVerified = PasswordPromptDialog.PromptForPassword(
                            "Exit Taktis Lite DLP from system tray", 
                            "System", 
                            _settingsManager, 
                            dialogOwner);
                    });
                    
                    if (!passwordVerified)
                    {
                        _logger?.LogEvent("System tray exit cancelled - password verification failed", "SystemTrayManager");
                        
                        // Treat as minimize to tray instead of exit
                        _mainWindow.Dispatcher.Invoke(() =>
                        {
                            _mainWindow.Hide();
                            ShowTrayIcon();
                            
                            // Show notification that exit was cancelled
                            ShowNotification(
                                "Exit Cancelled", 
                                "Incorrect password. Application remains running in system tray.", 
                                NotificationType.Warning);
                        });
                        
                        return; // Exit early - don't proceed with shutdown
                    }
                }
                
                // Password verified or no password set - proceed with actual exit
                _isExiting = true;
                _logger?.LogEvent("System tray exit confirmed - shutting down application", "SystemTrayManager");
                
                // Hide tray icon before exit
                HideTrayIcon();
                
                // Trigger the ExitApplicationRequested event to notify MainWindow
                ExitApplicationRequested?.Invoke(this, EventArgs.Empty);
                
                // Ensure proper application shutdown
                _mainWindow.Dispatcher.Invoke(() =>
                {
                    try
                    {
                        // If main window is visible or has been shown, close it normally
                        if (_mainWindow.IsVisible || _mainWindow.IsLoaded)
                        {
                            _mainWindow.Close();
                        }
                        else
                        {
                            // If main window was never shown, directly shutdown the application
                            _logger?.LogEvent("Main window never shown - performing direct application shutdown", "SystemTrayManager");
                            Application.Current.Shutdown();
                        }
                    }
                    catch (Exception shutdownEx)
                    {
                        _logger?.LogEvent($"Error during normal shutdown, forcing exit: {shutdownEx.Message}", "SystemTrayManager", LogLevel.Warning);
                        // Force shutdown if normal close fails
                        Application.Current.Shutdown();
                    }
                });
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error during application exit: {ex.Message}", "SystemTrayManager", LogLevel.Error);
                
                // Emergency shutdown if something goes wrong
                try
                {
                    HideTrayIcon();
                    Application.Current.Shutdown();
                }
                catch
                {
                    // Force exit as last resort
                    Environment.Exit(0);
                }
            }
        }

        /// <summary>
        /// Updates the protection status display in the system tray
        /// </summary>
        /// <param name="isProtected">Whether protection is currently active</param>
        /// <param name="hasActivity">Whether there's recent protection activity</param>
        public void UpdateProtectionStatus(bool isProtected, bool hasActivity = false)
        {
            try
            {
                UpdateTrayIcon(isProtected, hasActivity);
                _logger?.LogEvent($"Protection status updated - Protected: {isProtected}, Activity: {hasActivity}", "SystemTrayManager");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error updating protection status: {ex.Message}", "SystemTrayManager", LogLevel.Error);
            }
        }

        /// <summary>
        /// Updates the tray manager with new settings dynamically
        /// </summary>
        /// <param name="newSettings">Updated settings from SettingsManager</param>
        public void UpdateTraySettings(TaktisSettings newSettings)
        {
            try
            {
                _logger?.LogEvent("Updating tray settings dynamically", "SystemTrayManager");
                
                // Update notification behavior
                UpdateNotificationSettings(newSettings.ShowTrayNotifications);
                
                // Note: MinimizeToTray and CloseToTray are handled by MainWindow
                // This method ensures SystemTrayManager stays in sync with current settings
                
                _logger?.LogEvent("Tray settings updated successfully", "SystemTrayManager");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error updating tray settings: {ex.Message}", "SystemTrayManager", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Updates notification settings dynamically
        /// </summary>
        /// <param name="enabled">Whether notifications should be enabled</param>
        public void UpdateNotificationSettings(bool enabled)
        {
            try
            {
                // The notification setting is checked in ShowNotification() method
                // This method is for logging and potential future notification manager updates
                _logger?.LogEvent($"Notification settings updated - enabled: {enabled}", "SystemTrayManager");
                
                // If we want to immediately reflect this change, we can update notification manager
                if (_notificationManager != null && !enabled)
                {
                    // Clear any pending notifications when disabled
                    // This would require additional methods in TrayNotificationManager
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error updating notification settings: {ex.Message}", "SystemTrayManager", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Enables tray integration if currently disabled
        /// </summary>
        public void EnableTrayIntegration()
        {
            try
            {
                if (_notifyIcon == null)
                {
                    _logger?.LogEvent("Enabling tray integration - reinitializing components", "SystemTrayManager");
                    InitializeSystemTray();
                }
                
                ShowTrayIcon();
                _logger?.LogEvent("Tray integration enabled successfully", "SystemTrayManager");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error enabling tray integration: {ex.Message}", "SystemTrayManager", LogLevel.Error);
                throw; // Re-throw so MainWindow can handle the error
            }
        }
        
        /// <summary>
        /// Disables tray integration completely
        /// </summary>
        public void DisableTrayIntegration()
        {
            try
            {
                _logger?.LogEvent("Disabling tray integration", "SystemTrayManager");
                
                HideTrayIcon();
                
                // Dispose of tray components but keep the manager alive
                if (_notifyIcon != null)
                {
                    _notifyIcon.Visible = false;
                    _notifyIcon.MouseClick -= OnTrayIconClick;
                    _notifyIcon.MouseDoubleClick -= OnTrayIconDoubleClick;
                    _notifyIcon.Dispose();
                    _notifyIcon = null;
                }
                
                _contextMenu?.Dispose();
                _contextMenu = null;
                
                _logger?.LogEvent("Tray integration disabled successfully", "SystemTrayManager");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error disabling tray integration: {ex.Message}", "SystemTrayManager", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Reloads the tray configuration based on current settings
        /// </summary>
        public void ReloadConfiguration()
        {
            try
            {
                _logger?.LogEvent("Reloading tray configuration", "SystemTrayManager");
                
                // Update context menu state
                var isProtected = _settingsManager.MasterSwitchEnabled;
                var isWindowVisible = _mainWindow.IsVisible && _mainWindow.WindowState != WindowState.Minimized;
                
                _contextMenu?.UpdateMenuState(isProtected, isWindowVisible);
                
                _logger?.LogEvent("Tray configuration reloaded successfully", "SystemTrayManager");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error reloading tray configuration: {ex.Message}", "SystemTrayManager", LogLevel.Error);
            }
        }

        #endregion

        #region Private Methods

        /// <summary>
        /// Initializes the system tray components
        /// </summary>
        private void InitializeSystemTray()
        {
            try
            {
                // Initialize icon generator
                _iconGenerator = new TrayIconGenerator(_logger);

                // Initialize notification manager
                _notificationManager = new TrayNotificationManager(_logger);

                // Create NotifyIcon
                _notifyIcon = new NotifyIcon();

                // Set initial icon
                UpdateTrayIcon(false);

                // Create context menu
                _contextMenu = new TrayContextMenu(this, _mainWindow, _settingsManager, _logger);
                _notifyIcon.ContextMenuStrip = _contextMenu.ContextMenu;

                // Handle tray icon clicks
                _notifyIcon.MouseClick += OnTrayIconClick;
                _notifyIcon.MouseDoubleClick += OnTrayIconDoubleClick;

                // Connect notification manager to notify icon
                _notificationManager.AttachToNotifyIcon(_notifyIcon);

                _logger?.LogEvent("System tray components initialized", "SystemTrayManager");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error initializing system tray components: {ex.Message}", "SystemTrayManager", LogLevel.Error);
                throw;
            }
        }

        /// <summary>
        /// Handles single click on tray icon
        /// </summary>
        private void OnTrayIconClick(object? sender, MouseEventArgs e)
        {
            try
            {
                if (e.Button == MouseButtons.Left)
                {
                    // Left click shows/hides main window
                    if (_mainWindow.IsVisible && _mainWindow.WindowState != WindowState.Minimized)
                    {
                        _mainWindow.Hide();
                    }
                    else
                    {
                        ShowMainWindow();
                        ShowWindowRequested?.Invoke(this, EventArgs.Empty);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error handling tray icon click: {ex.Message}", "SystemTrayManager", LogLevel.Error);
            }
        }

        /// <summary>
        /// Handles double click on tray icon
        /// </summary>
        private void OnTrayIconDoubleClick(object? sender, MouseEventArgs e)
        {
            try
            {
                if (e.Button == MouseButtons.Left)
                {
                    // Double click always shows main window
                    ShowMainWindow();
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error handling tray icon double click: {ex.Message}", "SystemTrayManager", LogLevel.Error);
            }
        }

        #endregion

        #region IDisposable Implementation

        /// <summary>
        /// Disposes system tray resources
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
                try
                {
                    if (_notifyIcon != null)
                    {
                        _notifyIcon.Visible = false;
                        _notifyIcon.MouseClick -= OnTrayIconClick;
                        _notifyIcon.MouseDoubleClick -= OnTrayIconDoubleClick;
                        _notifyIcon.Dispose();
                        _notifyIcon = null;
                    }

                    _contextMenu?.Dispose();
                    _contextMenu = null;

                    _notificationManager?.Dispose();
                    _notificationManager = null;

                    _iconGenerator?.Dispose();
                    _iconGenerator = null;

                    _logger?.LogEvent("SystemTrayManager disposed", "SystemTrayManager");
                }
                catch (Exception ex)
                {
                    _logger?.LogEvent($"Error disposing SystemTrayManager: {ex.Message}", "SystemTrayManager", LogLevel.Error);
                }

                _disposed = true;
            }
        }

        #endregion
    }

    /// <summary>
    /// Types of notifications for system tray
    /// </summary>
    public enum NotificationType
    {
        Info,
        Warning,
        Error,
        Success
    }
}
