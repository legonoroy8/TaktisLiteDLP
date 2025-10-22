using System;
using System.IO;
using System.Windows;
using System.Windows.Forms;
using TaktisLiteDLP;

namespace TaktisLiteDLP
{
    /// <summary>
    /// Manages the context menu for the system tray icon
    /// Provides quick access to application functions and settings
    /// </summary>
    public class TrayContextMenu : IDisposable
    {
        #region Fields

        private readonly SystemTrayManager _trayManager;
        private readonly MainWindow _mainWindow;
        private readonly SettingsManager _settingsManager;
        private readonly Logger? _logger;

        private ContextMenuStrip? _contextMenu;
        private ToolStripMenuItem? _showHideMenuItem;
        private ToolStripMenuItem? _protectionStatusMenuItem;
        private ToolStripMenuItem? _enableProtectionMenuItem;
        private ToolStripMenuItem? _disableProtectionMenuItem;
        private ToolStripMenuItem? _currentVaultMenuItem;
        private ToolStripMenuItem? _changeVaultMenuItem;
        private ToolStripMenuItem? _settingsMenuItem;
        private ToolStripMenuItem? _viewLogsMenuItem;
        private ToolStripMenuItem? _helpMenuItem;
        private ToolStripMenuItem? _exitMenuItem;

        private bool _disposed = false;

        #endregion

        #region Constructor

        /// <summary>
        /// Initializes the tray context menu
        /// </summary>
        /// <param name="trayManager">System tray manager reference</param>
        /// <param name="mainWindow">Main window reference</param>
        /// <param name="settingsManager">Settings manager instance</param>
        /// <param name="logger">Logger instance</param>
        public TrayContextMenu(SystemTrayManager trayManager, MainWindow mainWindow, SettingsManager settingsManager, Logger? logger = null)
        {
            _trayManager = trayManager ?? throw new ArgumentNullException(nameof(trayManager));
            _mainWindow = mainWindow ?? throw new ArgumentNullException(nameof(mainWindow));
            _settingsManager = settingsManager ?? throw new ArgumentNullException(nameof(settingsManager));
            _logger = logger;

            try
            {
                InitializeContextMenu();
                _logger?.LogEvent("TrayContextMenu initialized successfully", "TrayContextMenu");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error initializing TrayContextMenu: {ex.Message}", "TrayContextMenu", LogLevel.Error);
                throw;
            }
        }

        #endregion

        #region Public Properties

        /// <summary>
        /// Gets the context menu strip
        /// </summary>
        public ContextMenuStrip? ContextMenu => _contextMenu;

        #endregion

        #region Public Methods

        /// <summary>
        /// Updates the context menu to reflect current application state
        /// </summary>
        /// <param name="isProtected">Whether protection is currently enabled</param>
        /// <param name="isWindowVisible">Whether the main window is visible</param>
        public void UpdateMenuState(bool isProtected, bool isWindowVisible)
        {
            try
            {
                if (_contextMenu == null) return;

                // Update show/hide menu item
                if (_showHideMenuItem != null)
                {
                    _showHideMenuItem.Text = isWindowVisible ? "Hide TaktisLiteDLP" : "Show TaktisLiteDLP";
                }

                // Update protection status items
                if (_enableProtectionMenuItem != null && _disableProtectionMenuItem != null)
                {
                    _enableProtectionMenuItem.Checked = isProtected;
                    _enableProtectionMenuItem.Enabled = !isProtected;
                    _disableProtectionMenuItem.Checked = !isProtected;
                    _disableProtectionMenuItem.Enabled = isProtected;
                }

                // Update protection status display
                if (_protectionStatusMenuItem != null)
                {
                    _protectionStatusMenuItem.Text = isProtected ? "✅ Protection Active" : "❌ Protection Disabled";
                }

                // Update vault information
                UpdateVaultMenuItem();

                _logger?.LogEvent($"Context menu updated - Protected: {isProtected}, WindowVisible: {isWindowVisible}", "TrayContextMenu");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error updating menu state: {ex.Message}", "TrayContextMenu", LogLevel.Error);
            }
        }

        #endregion

        #region Private Methods

        /// <summary>
        /// Initializes the context menu structure
        /// </summary>
        private void InitializeContextMenu()
        {
            _contextMenu = new ContextMenuStrip();
            _contextMenu.Opening += OnContextMenuOpening;

            // Show/Hide TaktisLiteDLP
            _showHideMenuItem = new ToolStripMenuItem("Show TaktisLiteDLP", null, OnShowHideClick);
            _contextMenu.Items.Add(_showHideMenuItem);

            // Separator
            _contextMenu.Items.Add(new ToolStripSeparator());

            // Protection Status (non-clickable display)
            _protectionStatusMenuItem = new ToolStripMenuItem("Protection Status")
            {
                Enabled = false,
                Font = new System.Drawing.Font(_contextMenu.Font, System.Drawing.FontStyle.Bold)
            };
            _contextMenu.Items.Add(_protectionStatusMenuItem);

            // Enable Protection
            _enableProtectionMenuItem = new ToolStripMenuItem("Enable Protection", null, OnEnableProtectionClick);
            _contextMenu.Items.Add(_enableProtectionMenuItem);

            // Disable Protection
            _disableProtectionMenuItem = new ToolStripMenuItem("Disable Protection", null, OnDisableProtectionClick);
            _contextMenu.Items.Add(_disableProtectionMenuItem);

            // Separator
            _contextMenu.Items.Add(new ToolStripSeparator());

            // Vault Management section
            var vaultManagementHeader = new ToolStripMenuItem("Vault Management") 
            { 
                Enabled = false,
                Font = new System.Drawing.Font(_contextMenu.Font, System.Drawing.FontStyle.Bold)
            };
            _contextMenu.Items.Add(vaultManagementHeader);

            // Current Vault (display only)
            _currentVaultMenuItem = new ToolStripMenuItem("Current Vault: Loading...")
            {
                Enabled = false
            };
            _contextMenu.Items.Add(_currentVaultMenuItem);

            // Change Vault Folder
            _changeVaultMenuItem = new ToolStripMenuItem("Change Vault Folder", null, OnChangeVaultClick);
            _contextMenu.Items.Add(_changeVaultMenuItem);

            // Separator
            _contextMenu.Items.Add(new ToolStripSeparator());

            // Quick Actions section
            var quickActionsHeader = new ToolStripMenuItem("Quick Actions")
            {
                Enabled = false,
                Font = new System.Drawing.Font(_contextMenu.Font, System.Drawing.FontStyle.Bold)
            };
            _contextMenu.Items.Add(quickActionsHeader);

            // Settings
            _settingsMenuItem = new ToolStripMenuItem("Settings", null, OnSettingsClick);
            _contextMenu.Items.Add(_settingsMenuItem);

            // View Logs
            _viewLogsMenuItem = new ToolStripMenuItem("View Logs", null, OnViewLogsClick);
            _contextMenu.Items.Add(_viewLogsMenuItem);

            // Help & Support
            _helpMenuItem = new ToolStripMenuItem("Help & Support", null, OnHelpClick);
            _contextMenu.Items.Add(_helpMenuItem);

            // Separator
            _contextMenu.Items.Add(new ToolStripSeparator());

            // Exit TaktisLiteDLP
            _exitMenuItem = new ToolStripMenuItem("Exit TaktisLiteDLP", null, OnExitClick)
            {
                Font = new System.Drawing.Font(_contextMenu.Font, System.Drawing.FontStyle.Bold)
            };
            _contextMenu.Items.Add(_exitMenuItem);

            _logger?.LogEvent("Context menu structure initialized", "TrayContextMenu");
        }

        /// <summary>
        /// Updates the vault menu item with current vault information
        /// </summary>
        private void UpdateVaultMenuItem()
        {
            try
            {
                if (_currentVaultMenuItem == null) return;

                var vaultPath = _settingsManager.LastSelectedVaultPath;
                if (!string.IsNullOrEmpty(vaultPath))
                {
                    var vaultName = Path.GetFileName(vaultPath);
                    var displayPath = vaultPath.Length > 50 ? "..." + vaultPath.Substring(vaultPath.Length - 47) : vaultPath;
                    _currentVaultMenuItem.Text = $"Current: {vaultName}";
                    _currentVaultMenuItem.ToolTipText = vaultPath;
                }
                else
                {
                    _currentVaultMenuItem.Text = "Current: No Vault Selected";
                    _currentVaultMenuItem.ToolTipText = "No vault folder has been selected";
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error updating vault menu item: {ex.Message}", "TrayContextMenu", LogLevel.Error);
                if (_currentVaultMenuItem != null)
                {
                    _currentVaultMenuItem.Text = "Current: Error Loading Vault";
                }
            }
        }

        #endregion

        #region Event Handlers

        /// <summary>
        /// Called when context menu is opening - updates current state
        /// </summary>
        private void OnContextMenuOpening(object? sender, System.ComponentModel.CancelEventArgs e)
        {
            try
            {
                var isProtected = _settingsManager.MasterSwitchEnabled;
                var isWindowVisible = _mainWindow.IsVisible && _mainWindow.WindowState != WindowState.Minimized;
                
                UpdateMenuState(isProtected, isWindowVisible);
                _logger?.LogEvent("Context menu opening - state updated", "TrayContextMenu");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error updating menu on opening: {ex.Message}", "TrayContextMenu", LogLevel.Error);
            }
        }

        /// <summary>
        /// Handles show/hide main window click
        /// </summary>
        private void OnShowHideClick(object? sender, EventArgs e)
        {
            try
            {
                if (_mainWindow.IsVisible && _mainWindow.WindowState != WindowState.Minimized)
                {
                    _mainWindow.Hide();
                    _logger?.LogEvent("Main window hidden via tray menu", "TrayContextMenu");
                }
                else
                {
                    _trayManager.ShowMainWindow();
                    _logger?.LogEvent("Main window shown via tray menu", "TrayContextMenu");
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error in show/hide click: {ex.Message}", "TrayContextMenu", LogLevel.Error);
            }
        }

        /// <summary>
        /// Handles enable protection click
        /// </summary>
        private void OnEnableProtectionClick(object? sender, EventArgs e)
        {
            try
            {
                _settingsManager.MasterSwitchEnabled = true;
                _trayManager.ShowNotification("Protection Enabled", "TaktisLiteDLP protection is now active", NotificationType.Success);
                _logger?.LogEvent("Protection enabled via tray menu", "TrayContextMenu");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error enabling protection: {ex.Message}", "TrayContextMenu", LogLevel.Error);
                _trayManager.ShowNotification("Error", "Failed to enable protection", NotificationType.Error);
            }
        }

        /// <summary>
        /// Handles disable protection click
        /// </summary>
        private void OnDisableProtectionClick(object? sender, EventArgs e)
        {
            try
            {
                _settingsManager.MasterSwitchEnabled = false;
                _trayManager.ShowNotification("Protection Disabled", "TaktisLiteDLP protection has been turned off", NotificationType.Warning);
                _logger?.LogEvent("Protection disabled via tray menu", "TrayContextMenu");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error disabling protection: {ex.Message}", "TrayContextMenu", LogLevel.Error);
                _trayManager.ShowNotification("Error", "Failed to disable protection", NotificationType.Error);
            }
        }

        /// <summary>
        /// Handles change vault click
        /// </summary>
        private void OnChangeVaultClick(object? sender, EventArgs e)
        {
            try
            {
                _trayManager.ShowMainWindow();
                // The main window's SelectVault_Click method will handle the actual folder selection
                _logger?.LogEvent("Change vault requested via tray menu - showing main window", "TrayContextMenu");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error in change vault click: {ex.Message}", "TrayContextMenu", LogLevel.Error);
            }
        }

        /// <summary>
        /// Handles settings click
        /// </summary>
        private void OnSettingsClick(object? sender, EventArgs e)
        {
            try
            {
                // Show main window first, then open settings
                _trayManager.ShowMainWindow();
                
                // Simulate settings button click on main window with password protection
                System.Windows.Application.Current.Dispatcher.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        // Check if password is required to open settings (same as MainWindow.OpenSettings_Click)
                        if (_settingsManager.CurrentSettings.RequirePasswordForSettings && _settingsManager.IsPasswordSet())
                        {
                            string operationDescription = "Open Taktis Lite DLP Settings";
                            if (!PasswordPromptDialog.PromptForPassword(operationDescription, "Settings", _settingsManager, _mainWindow))
                            {
                                // Password verification failed - do not open settings
                                _logger?.LogEvent("Settings access denied from tray - password verification failed", "TrayContextMenu");
                                return;
                            }
                        }
                        
                        // Password verified or not required - open settings window
                        var settingsWindow = new SettingsWindow(_logger);
                        settingsWindow.Owner = _mainWindow;
                        settingsWindow.ShowDialog();
                        
                        _logger?.LogEvent("Settings opened successfully via tray menu", "TrayContextMenu");
                    }
                    catch (Exception ex)
                    {
                        _logger?.LogEvent($"Error opening settings from tray: {ex.Message}", "TrayContextMenu", LogLevel.Error);
                    }
                }));
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error in settings click: {ex.Message}", "TrayContextMenu", LogLevel.Error);
            }
        }

        /// <summary>
        /// Handles view logs click
        /// </summary>
        private void OnViewLogsClick(object? sender, EventArgs e)
        {
            try
            {
                // Open logs directory in file explorer
                var logsPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "TaktisLiteDLP", "Logs");

                if (Directory.Exists(logsPath))
                {
                    System.Diagnostics.Process.Start("explorer.exe", logsPath);
                    _logger?.LogEvent("Logs directory opened via tray menu", "TrayContextMenu");
                }
                else
                {
                    _trayManager.ShowNotification("Logs Not Found", "No log files have been created yet", NotificationType.Info);
                    _logger?.LogEvent("Logs directory not found", "TrayContextMenu", LogLevel.Warning);
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error opening logs: {ex.Message}", "TrayContextMenu", LogLevel.Error);
                _trayManager.ShowNotification("Error", "Failed to open logs directory", NotificationType.Error);
            }
        }

        /// <summary>
        /// Handles help click
        /// </summary>
        private void OnHelpClick(object? sender, EventArgs e)
        {
            try
            {
                // Show main window and open help
                _trayManager.ShowMainWindow();
                
                System.Windows.Application.Current.Dispatcher.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        var helpWindow = new HelpWindow();
                        helpWindow.Owner = _mainWindow;
                        helpWindow.ShowDialog();
                    }
                    catch (Exception ex)
                    {
                        _logger?.LogEvent($"Error opening help from tray: {ex.Message}", "TrayContextMenu", LogLevel.Error);
                    }
                }));
                
                _logger?.LogEvent("Help opened via tray menu", "TrayContextMenu");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error in help click: {ex.Message}", "TrayContextMenu", LogLevel.Error);
            }
        }

        /// <summary>
        /// Handles exit application click
        /// </summary>
        private void OnExitClick(object? sender, EventArgs e)
        {
            try
            {
                // Show confirmation dialog
                var result = System.Windows.MessageBox.Show(
                    "Are you sure you want to exit TaktisLiteDLP?\n\nThis will stop all protection services.",
                    "Confirm Exit",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question,
                    MessageBoxResult.No);

                if (result == MessageBoxResult.Yes)
                {
                    _trayManager.ExitApplication();
                    _logger?.LogEvent("Application exit confirmed via tray menu", "TrayContextMenu");
                }
                else
                {
                    _logger?.LogEvent("Application exit cancelled via tray menu", "TrayContextMenu");
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error in exit click: {ex.Message}", "TrayContextMenu", LogLevel.Error);
            }
        }

        #endregion

        #region IDisposable Implementation

        /// <summary>
        /// Disposes the context menu resources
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
                    if (_contextMenu != null)
                    {
                        _contextMenu.Opening -= OnContextMenuOpening;
                        _contextMenu.Dispose();
                        _contextMenu = null;
                    }

                    _logger?.LogEvent("TrayContextMenu disposed", "TrayContextMenu");
                }
                catch (Exception ex)
                {
                    _logger?.LogEvent($"Error disposing TrayContextMenu: {ex.Message}", "TrayContextMenu", LogLevel.Error);
                }

                _disposed = true;
            }
        }

        #endregion
    }
}
