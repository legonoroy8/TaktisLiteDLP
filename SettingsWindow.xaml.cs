using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Xml.Linq;
using Microsoft.Win32;
using WinForms = System.Windows.Forms;

namespace TaktisLiteDLP
{
    /// <summary>
    /// Interaction logic for SettingsWindow.xaml
    /// Comprehensive settings management for Taktis Lite DLP
    /// </summary>
    public partial class SettingsWindow : Window
    {
        // Private fields to store settings state
        private bool _hasUnsavedChanges = false;
        private bool _masterSwitchEnabled = true;
        
        // Settings integration
        private SettingsManager _settingsManager;
        private Logger? _logger;
        private bool _isLoadingSettings = false; // Flag to prevent startup task creation during initial load
        
        // Startup task management
        private const string StartupTaskName = "TaktisLiteDLP_AutoStart";
        private const string StartupRunValueName = "Taktis Lite DLP (Managed by Task Scheduler)";
        private const string StartupStubExeName = "TaktisLiteDLP.StartupStub.exe";

        /// <summary>
        /// Constructor - initializes the settings window
        /// </summary>
        /// <param name="logger">Optional logger for registry operations</param>
        public SettingsWindow(Logger? logger = null)
        {
            InitializeComponent();
            
            // Initialize settings management integration
            _settingsManager = SettingsManager.Instance;
            _logger = logger;
            _logger?.LogEvent($"[DEBUG] SettingsWindow constructor - setting flags", "SettingsWindow");
            
            
            // Initialize settings with default values
            LoadSettings();
            
            // Set initial state
            UpdateStatusIndicator();
        }

        #region Window Controls

        /// <summary>
        /// Minimizes the settings window
        /// </summary>
        private void MinimizeWindow_Click(object sender, RoutedEventArgs e)
        {
            this.WindowState = WindowState.Minimized;
        }

        /// <summary>
        /// Closes the settings window
        /// </summary>
        private void CloseWindow_Click(object sender, RoutedEventArgs e)
        {
            if (_hasUnsavedChanges)
            {
                var result = MessageBox.Show(
                    "You have unsaved changes. Do you want to apply them before closing?",
                    "Unsaved Changes",
                    MessageBoxButton.YesNoCancel,
                    MessageBoxImage.Question);

                if (result == MessageBoxResult.Yes)
                {
                    ApplySettings();
                }
                else if (result == MessageBoxResult.Cancel)
                {
                    return; // Don't close
                }
            }

            this.Close();
        }

        /// <summary>
        /// Handle window dragging when mouse is pressed
        /// </summary>
        private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed)
                this.DragMove();
        }

        #endregion


        #region Protection Control

        /// <summary>
        /// Handle master switch toggle
        /// Enhanced to integrate with SettingsManager - fixes Issue #6
        /// </summary>
        private void MasterSwitch_Click(object sender, MouseButtonEventArgs e)
        {
            var toggleGrid = sender as Grid;
            
            if (toggleGrid != null)
            {
                // Toggle the state
                bool newState = !_masterSwitchEnabled;
                
                if (!newState)
                {
                    // Show confirmation dialog before disabling
                    var result = MessageBox.Show(
                        "Disabling the Master Switch will turn off all DLP protections.\n\n" +
                        "This will stop all monitoring including:\n" +
                        "• Vault folder monitoring\n" +
                        "• Clipboard protection\n" +
                        "• File access interception\n\n" +
                        "Are you sure you want to continue?",
                        "Disable Protection",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Warning);

                    if (result == MessageBoxResult.No)
                    {
                        return; // Don't change state
                    }
                }
                
                // Update local state
                _masterSwitchEnabled = newState;
                
                // Update SettingsManager (this will trigger events to MainWindow)
                _settingsManager.MasterSwitchEnabled = newState;
                
                // Update UI elements
                UpdateMasterSwitchUI();
                
                // Update status indicator based on master switch
                UpdateStatusIndicator(_masterSwitchEnabled);

                _hasUnsavedChanges = true;
                UpdateApplyButtonState();
            }
        }


        #endregion


        #region Logging

        /// <summary>
        /// Export logs to file with password protection
        /// Enhanced with password verification and updated dropdown options
        /// </summary>
        private async void ExportLogs_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // Check if password verification is required for log operations
                if (_settingsManager.IsPasswordSet())
                {
                    string operationDescription = "Export Taktis Lite DLP logs";
                    if (!PasswordPromptDialog.PromptForPassword(operationDescription, "Logging", _settingsManager, this))
                    {
                        // Password verification failed - do not export logs
                        return;
                    }
                }
                
                // Get selected time period
                var selectedIndex = LogPeriodComboBox.SelectedIndex;
                var daysBack = selectedIndex switch
                {
                    0 => 1,   // 1 day
                    1 => 3,   // 3 days
                    2 => 7,   // 7 days
                    3 => 14,  // 14 days
                    4 => 30,  // 30 days
                    _ => 7
                };
                
                var saveDialog = new SaveFileDialog
                {
                    Title = "Export Logs",
                    Filter = "Log Files (*.log)|*.log|Text Files (*.txt)|*.txt|All Files (*.*)|*.*",
                    DefaultExt = "log",
                    FileName = $"TaktisLiteDLP_Export_{DateTime.Now:yyyy-MM-dd}.log"
                };

                if (saveDialog.ShowDialog() == true)
                {
                    // Create temporary logger to export existing logs
                    using var tempLogger = new Logger();
                    
                    // Export logs
                    var success = await tempLogger.ExportLogs(saveDialog.FileName, daysBack);
                    
                    if (success)
                    {
                        MessageBox.Show($"Logs exported successfully to:\n{saveDialog.FileName}\n\nTime period: Last {daysBack} days",
                                      "Export Complete",
                                      MessageBoxButton.OK,
                                      MessageBoxImage.Information);
                    }
                    else
                    {
                        MessageBox.Show("Failed to export logs. Check if the destination is writable and logs exist.",
                                      "Export Failed",
                                      MessageBoxButton.OK,
                                      MessageBoxImage.Error);
                    }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error exporting logs: {ex.Message}",
                              "Export Error",
                              MessageBoxButton.OK,
                              MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// Clear all logs with password protection
        /// Enhanced with password verification and actual log management
        /// </summary>
        private async void ClearLogs_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // Check if password verification is required for log operations
                if (_settingsManager.IsPasswordSet())
                {
                    string operationDescription = "Clear all Taktis Lite DLP logs";
                    if (!PasswordPromptDialog.PromptForPassword(operationDescription, "Logging", _settingsManager, this))
                    {
                        // Password verification failed - do not clear logs
                        return;
                    }
                }
                
                var result = MessageBox.Show(
                    "This will permanently delete all log entries.\n\nAre you sure you want to continue?",
                    "Clear All Logs",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);

                if (result == MessageBoxResult.Yes)
                {
                    // Create temporary logger to clear existing logs
                    using var tempLogger = new Logger();
                    
                    // Clear all log files
                    var success = await tempLogger.ClearAllLogs();
                    
                    if (success)
                    {
                        MessageBox.Show("All logs have been cleared successfully.",
                                      "Logs Cleared",
                                      MessageBoxButton.OK,
                                      MessageBoxImage.Information);
                    }
                    else
                    {
                        MessageBox.Show("Failed to clear some log files. Check if they are in use by another process.",
                                      "Clear Failed",
                                      MessageBoxButton.OK,
                                      MessageBoxImage.Warning);
                    }

                    _hasUnsavedChanges = true;
                    UpdateApplyButtonState();
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error clearing logs: {ex.Message}",
                              "Clear Error",
                              MessageBoxButton.OK,
                              MessageBoxImage.Error);
            }
        }

        #endregion


        #region Settings Management

        /// <summary>
        /// Load settings from SettingsManager and populate UI
        /// </summary>
        private void LoadSettings()
        {
            _logger?.LogEvent($"[DEBUG] LoadSettings starting", "SettingsWindow");
            try
            {
                _isLoadingSettings = true; // Prevent startup task creation during load
                
                // No need to unsubscribe since we're not doing startup task operations during initialization
                
                // Load current settings from SettingsManager
                var currentSettings = _settingsManager.CurrentSettings;
                
                // Update local state
                _masterSwitchEnabled = currentSettings.MasterSwitchEnabled;
                
                // Update UI controls with loaded settings
                UpdateMasterSwitchUI();
                
                // Notification settings removed - using system tray notifications instead
                
                // General settings - Use setting value instead of checking task existence during load
                // This prevents automatic task creation on first run
                if (LaunchAtStartupCheckBox != null) LaunchAtStartupCheckBox.IsChecked = currentSettings.LaunchAtStartup;
                if (RequirePasswordSettingsCheckBox != null) RequirePasswordSettingsCheckBox.IsChecked = currentSettings.RequirePasswordForSettings;
                
                // Device Transfer Prevention settings
                if (UsbTransferPreventionCheckBox != null) UsbTransferPreventionCheckBox.IsChecked = currentSettings.UsbTransferPrevention;
                if (BluetoothTransferPreventionCheckBox != null) BluetoothTransferPreventionCheckBox.IsChecked = currentSettings.BluetoothTransferPrevention;
                
                // System tray settings
                if (ShowTrayOnStartupCheckBox != null) ShowTrayOnStartupCheckBox.IsChecked = currentSettings.ShowTrayOnStartup;
                if (StartMinimizedToTrayCheckBox != null) StartMinimizedToTrayCheckBox.IsChecked = currentSettings.StartMinimizedToTray;
                if (MinimizeToTrayCheckBox != null) MinimizeToTrayCheckBox.IsChecked = currentSettings.MinimizeToTray;
                if (CloseToTrayCheckBox != null) CloseToTrayCheckBox.IsChecked = currentSettings.CloseToTray;
                if (ShowTrayNotificationsCheckBox != null) ShowTrayNotificationsCheckBox.IsChecked = currentSettings.ShowTrayNotifications;
                
                // Update tray panel visibility based on tray enabled state
                UpdateTrayPanelVisibility(currentSettings.ShowTrayOnStartup);
                
                // Clipboard duration setting
                if (ClipboardDurationTextBox != null) ClipboardDurationTextBox.Text = currentSettings.TemporaryClipboardAuthorizationDurationMinutes.ToString();
                
                // Initialize password UI
                UpdatePasswordUI();
                
                // Load process lists
                LoadProcessLists();
                
                // Update status indicator based on master switch
                UpdateStatusIndicator(_masterSwitchEnabled);
                
                // Event handlers are subscribed in SubscribeToChangeEvents
                
                _isLoadingSettings = false; // Re-enable startup task creation
            }
            catch (Exception ex)
            {
                _isLoadingSettings = false; // Ensure flag is cleared even on error
                
                // Event handlers are subscribed in SubscribeToChangeEvents
                MessageBox.Show($"Error loading settings: {ex.Message}",
                              "Settings Error",
                              MessageBoxButton.OK,
                              MessageBoxImage.Warning);
            }
        }

        /// <summary>
        /// Apply all settings changes
        /// </summary>
        private void Apply_Click(object sender, RoutedEventArgs e)
        {
            ApplySettings();
        }

        /// <summary>
        /// Apply settings and save to storage
        /// Enhanced to work with SettingsManager - fixes Issue #5
        /// </summary>
        private async void ApplySettings()
        {
            _logger?.LogEvent($"[DEBUG] ApplySettings called", "SettingsWindow");
            try
            {
                // Check if password verification is required for settings changes
                if (_settingsManager.IsPasswordSet())
                {
                    string operationDescription = "Apply settings changes to Taktis Lite DLP";
                    if (!PasswordPromptDialog.PromptForPassword(operationDescription, "Settings", _settingsManager, this))
                    {
                        // Password verification failed - do not apply settings
                        MessageBox.Show("Settings changes cancelled due to password verification failure.",
                                      "Password Required",
                                      MessageBoxButton.OK,
                                      MessageBoxImage.Warning);
                        return;
                    }
                }
                
                // Check if device transfer prevention settings have changed
                var currentSettings = _settingsManager.CurrentSettings;
                bool usbChanged = (UsbTransferPreventionCheckBox?.IsChecked ?? true) != currentSettings.UsbTransferPrevention;
                bool bluetoothChanged = (BluetoothTransferPreventionCheckBox?.IsChecked ?? true) != currentSettings.BluetoothTransferPrevention;
                
                // Create settings object with current UI state
                var settings = new TaktisSettings
                {
                    MasterSwitchEnabled = _masterSwitchEnabled,
                    
                    // General settings
                    LaunchAtStartup = LaunchAtStartupCheckBox?.IsChecked ?? true,
                    RequirePasswordForSettings = RequirePasswordSettingsCheckBox?.IsChecked ?? true,
                    
                    // Clipboard authorization settings
                    TemporaryClipboardAuthorizationDurationMinutes = int.TryParse(ClipboardDurationTextBox?.Text, out int duration) ? duration : 5,
                    
                    // Device Transfer Prevention settings
                    UsbTransferPrevention = UsbTransferPreventionCheckBox?.IsChecked ?? true,
                    BluetoothTransferPrevention = BluetoothTransferPreventionCheckBox?.IsChecked ?? true,
                    
                    // System tray settings
                    ShowTrayOnStartup = ShowTrayOnStartupCheckBox?.IsChecked ?? true,
                    StartMinimizedToTray = StartMinimizedToTrayCheckBox?.IsChecked ?? false,
                    MinimizeToTray = MinimizeToTrayCheckBox?.IsChecked ?? true,
                    CloseToTray = CloseToTrayCheckBox?.IsChecked ?? true,
                    ShowTrayNotifications = ShowTrayNotificationsCheckBox?.IsChecked ?? true,
                    
                    // Keep existing values for other settings
                    AuthorizedProcesses = _settingsManager.CurrentSettings.AuthorizedProcesses,
                    VaultFolders = _settingsManager.CurrentSettings.VaultFolders,
                    DefaultVaultPath = _settingsManager.CurrentSettings.DefaultVaultPath,
                    LogRetentionDays = _settingsManager.CurrentSettings.LogRetentionDays,
                    PasswordHash = _settingsManager.CurrentSettings.PasswordHash,
                    PasswordSalt = _settingsManager.CurrentSettings.PasswordSalt,
                    IsPasswordSet = _settingsManager.CurrentSettings.IsPasswordSet,
                    FileProcessesBlacklist = _settingsManager.CurrentSettings.FileProcessesBlacklist,
                    FileHandlersMonitoringList = _settingsManager.CurrentSettings.FileHandlersMonitoringList,
                    ClipboardVaultProcessesBlacklist = _settingsManager.CurrentSettings.ClipboardVaultProcessesBlacklist
                };
                
                // Apply startup task changes (only when explicitly saving settings)
                try
                {
                    bool enableStartup = LaunchAtStartupCheckBox?.IsChecked ?? false;
                    bool currentStartupState = IsStartupTaskEnabled();
                    
                    if (enableStartup != currentStartupState)
                    {
                        _logger?.LogEvent($"[DEBUG] Applying startup task change: enable={enableStartup}", "SettingsWindow");
                        
                        if (enableStartup)
                        {
                            EnableLaunchAtStartup();
                        }
                        else
                        {
                            DisableLaunchAtStartup();
                        }
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Error managing startup task: {ex.Message}\n\n" +
                                  "Other settings have been saved successfully.",
                                  "Startup Task Error",
                                  MessageBoxButton.OK,
                                  MessageBoxImage.Warning);
                    _logger?.LogEvent($"Failed to manage startup task: {ex.Message}", "SettingsWindow", LogLevel.Error);
                }
                
                // Update settings via SettingsManager
                _settingsManager.UpdateSettings(settings);
                
                // Apply registry changes if device transfer prevention settings have changed
                if (usbChanged || bluetoothChanged)
                {
                    await ApplyRegistryChangesAsync(settings.UsbTransferPrevention, settings.BluetoothTransferPrevention);
                    
                    try
                    {
                        // Show restart required dialog
                        var restartDialog = new RegistrySettingsChangedSoRestartRequiredDialog();
                        restartDialog.Owner = this;
                        restartDialog.ShowDialog();
                    }
                    catch (Exception ex)
                    {
                        // If dialog fails, still inform user via message box
                        MessageBox.Show(
                            "Changes have been made to device transfer prevention settings.\n\n" +
                            "Please restart your computer to fully apply the registry changes.",
                            "Restart Required",
                            MessageBoxButton.OK,
                            MessageBoxImage.Warning);
                    }
                }
                
                _hasUnsavedChanges = false;
                UpdateApplyButtonState();
                
                // Close the settings window after successful save
                this.Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error applying settings: {ex.Message}",
                              "Settings Error",
                              MessageBoxButton.OK,
                              MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// Cancel changes and close
        /// </summary>
        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            if (_hasUnsavedChanges)
            {
                var result = MessageBox.Show(
                    "You have unsaved changes. Are you sure you want to cancel?",
                    "Unsaved Changes",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);

                if (result == MessageBoxResult.No)
                {
                    return;
                }
            }

            this.Close();
        }

        /// <summary>
        /// Apply registry changes for USB and Bluetooth transfer prevention
        /// Only called when settings are successfully saved with password verification
        /// </summary>
        /// <param name="usbPrevention">Enable USB transfer prevention</param>
        /// <param name="bluetoothPrevention">Enable Bluetooth transfer prevention</param>
        private async Task ApplyRegistryChangesAsync(bool usbPrevention, bool bluetoothPrevention)
        {
            try
            {
                // Create registry manager instance
                using var registryManager = new BluetoothAndUSBRegistryManager(_logger);
                
                // Apply the appropriate registry settings based on the checkboxes
                if (usbPrevention || bluetoothPrevention)
                {
                    // Enable blocking for selected features
                    bool success = await registryManager.EnableBlockingAsync();
                    if (success)
                    {
                        _logger?.LogEvent($"Registry blocking enabled - USB: {usbPrevention}, Bluetooth: {bluetoothPrevention}", "SettingsWindow");
                    }
                    else
                    {
                        _logger?.LogEvent("Failed to enable registry blocking", "SettingsWindow", LogLevel.Error);
                        MessageBox.Show(
                            "Failed to apply registry changes for device transfer prevention.\n\n" +
                            "Please ensure the application is running with administrator privileges.",
                            "Registry Update Failed",
                            MessageBoxButton.OK,
                            MessageBoxImage.Warning);
                    }
                }
                else
                {
                    // Disable all blocking
                    bool success = await registryManager.DisableBlockingAsync();
                    if (success)
                    {
                        _logger?.LogEvent("Registry blocking disabled for both USB and Bluetooth", "SettingsWindow");
                    }
                    else
                    {
                        _logger?.LogEvent("Failed to disable registry blocking", "SettingsWindow", LogLevel.Error);
                        MessageBox.Show(
                            "Failed to restore original registry settings for device transfers.\n\n" +
                            "Please ensure the application is running with administrator privileges.",
                            "Registry Restore Failed",
                            MessageBoxButton.OK,
                            MessageBoxImage.Warning);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Exception applying registry changes: {ex.Message}", "SettingsWindow", LogLevel.Error);
                MessageBox.Show(
                    $"Error applying registry changes: {ex.Message}\n\n" +
                    "Device transfer prevention settings may not be fully applied.",
                    "Registry Error",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        #endregion

        #region UI Update Methods

        /// <summary>
        /// Update the status indicator based on protection state
        /// </summary>
        private void UpdateStatusIndicator(bool? isProtected = null)
        {
            bool protectionActive = isProtected ?? _masterSwitchEnabled;

            if (StatusText != null)
            {
                if (protectionActive)
                {
                    StatusText.Text = "Protection Active";
                    StatusText.Foreground = new SolidColorBrush(Color.FromRgb(0x27, 0xAE, 0x60));
                }
                else
                {
                    StatusText.Text = "Protection Disabled";
                    StatusText.Foreground = new SolidColorBrush(Color.FromRgb(0xE7, 0x4C, 0x3C));
                }
            }
        }

        /// <summary>
        /// Update apply button state based on changes
        /// </summary>
        private void UpdateApplyButtonState()
        {
            if (ApplyButton != null)
            {
                ApplyButton.IsEnabled = _hasUnsavedChanges;
            }
        }
        
        /// <summary>
        /// Updates the master switch UI elements to reflect current state
        /// </summary>
        private void UpdateMasterSwitchUI()
        {
            // Find the toggle elements
            var background = FindName("ToggleBackground") as Border;
            var circle = FindName("ToggleCircle") as Border;
            
            if (background != null && circle != null)
            {
                if (_masterSwitchEnabled)
                {
                    // Update toggle appearance for enabled state
                    background.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FF27AE60"));
                    circle.HorizontalAlignment = HorizontalAlignment.Right;
                }
                else
                {
                    // Update toggle appearance for disabled state
                    background.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FFE74C3C"));
                    circle.HorizontalAlignment = HorizontalAlignment.Left;
                }
            }
        }

        #endregion

        #region Process Management
        
        /// <summary>
        /// Handle process textbox focus events (shared by all process text boxes)
        /// </summary>
        private void ProcessTextBox_GotFocus(object sender, RoutedEventArgs e)
        {
            var textBox = sender as TextBox;
            if (textBox?.Text == "Add process name..." || textBox?.Text == "Add screenshot tool name...")
            {
                textBox.Text = "";
                textBox.Foreground = new SolidColorBrush(Colors.Black);
            }
        }
        
        private void ProcessTextBox_LostFocus(object sender, RoutedEventArgs e)
        {
            var textBox = sender as TextBox;
            if (string.IsNullOrWhiteSpace(textBox?.Text))
            {
                // Set appropriate placeholder text based on textbox name
                string placeholderText = textBox?.Name == "ScreenshotProcessBlacklistTextBox" 
                    ? "Add screenshot tool name..." 
                    : "Add process name...";
                textBox.Text = placeholderText;
                textBox.Foreground = new SolidColorBrush(Color.FromRgb(0x99, 0x99, 0x99));
            }
        }
        
        #region File Process Blacklist Management
        
        private void AddFileProcessBlacklist_Click(object sender, RoutedEventArgs e)
        {
            AddProcessToList(FileProcessBlacklistTextBox, "FileProcessesBlacklist", FileProcessBlacklistPanel);
        }
        
        private void ScanFileProcessBlacklist_Click(object sender, RoutedEventArgs e)
        {
            ShowProgramSelectionDialog("FileProcessesBlacklist", FileProcessBlacklistPanel);
        }
        
        #endregion
        
        #region File Handler Monitoring List Management
        
        private void AddFileHandlerMonitoring_Click(object sender, RoutedEventArgs e)
        {
            AddProcessToList(FileHandlerMonitoringTextBox, "FileHandlersMonitoringList", FileHandlerMonitoringPanel);
        }
        
        private void ScanFileHandlerMonitoring_Click(object sender, RoutedEventArgs e)
        {
            ShowProgramSelectionDialog("FileHandlersMonitoringList", FileHandlerMonitoringPanel);
        }
        
        #endregion
        
        #region Clipboard Process Blacklist Management
        
        private void AddClipboardProcessBlacklist_Click(object sender, RoutedEventArgs e)
        {
            AddProcessToList(ClipboardProcessBlacklistTextBox, "ClipboardVaultProcessesBlacklist", ClipboardProcessBlacklistPanel);
        }
        
        private void ScanClipboardProcessBlacklist_Click(object sender, RoutedEventArgs e)
        {
            ShowProgramSelectionDialog("ClipboardVaultProcessesBlacklist", ClipboardProcessBlacklistPanel);
        }
        
        #endregion
        
        #region Screenshot Process Blacklist Management
        
        private void AddScreenshotProcessBlacklist_Click(object sender, RoutedEventArgs e)
        {
            AddProcessToList(ScreenshotProcessBlacklistTextBox, "ScreenshotToolsBlacklist", ScreenshotProcessBlacklistPanel);
        }
        
        private void ScanScreenshotProcessBlacklist_Click(object sender, RoutedEventArgs e)
        {
            ShowProgramSelectionDialog("ScreenshotToolsBlacklist", ScreenshotProcessBlacklistPanel);
        }
        
        #endregion
        
        #region Process Management Helper Methods
        
        /// <summary>
        /// Add a process to the specified list
        /// </summary>
        private void AddProcessToList(TextBox textBox, string listType, StackPanel panel)
        {
            var processName = textBox.Text.Trim();
            
            if (string.IsNullOrEmpty(processName) || processName == "Add process name..." || processName == "Add screenshot tool name...")
            {
                MessageBox.Show("Please enter a valid process name.", "Invalid Input", 
                              MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            
            // Get the current list from settings
            var currentSettings = _settingsManager.CurrentSettings;
            List<string> targetList = listType switch
            {
                "FileProcessesBlacklist" => currentSettings.FileProcessesBlacklist,
                "FileHandlersMonitoringList" => currentSettings.FileHandlersMonitoringList,
                "ClipboardVaultProcessesBlacklist" => currentSettings.ClipboardVaultProcessesBlacklist,
                "ScreenshotToolsBlacklist" => currentSettings.ScreenshotToolsBlacklist,
                _ => new List<string>()
            };
            
            if (targetList.Contains(processName, StringComparer.OrdinalIgnoreCase))
            {
                MessageBox.Show("This process already exists in the list.", "Duplicate Entry",
                              MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            
            // Add to list
            targetList.Add(processName);
            
            // Update settings
            UpdateProcessListInSettings(listType, targetList);
            
            // Refresh UI
            RefreshProcessList(listType, panel, targetList);
            
            // Clear input
            textBox.Text = "";
            ProcessTextBox_LostFocus(textBox, null);
            
            _hasUnsavedChanges = true;
            UpdateApplyButtonState();
        }
        
        /// <summary>
        /// Show program selection dialog for the specified list type
        /// </summary>
        private void ShowProgramSelectionDialog(string listType, StackPanel panel)
        {
            try
            {
                var dialog = new ProgramSelectionDialog
                {
                    Owner = this
                };
                
                dialog.ShowDialog();
                
                if (dialog.DialogResult && dialog.SelectedPrograms.Any())
                {
                    // Get current list
                    var currentSettings = _settingsManager.CurrentSettings;
                    List<string> targetList = listType switch
                    {
                        "FileProcessesBlacklist" => currentSettings.FileProcessesBlacklist,
                        "FileHandlersMonitoringList" => currentSettings.FileHandlersMonitoringList,
                        "ClipboardVaultProcessesBlacklist" => currentSettings.ClipboardVaultProcessesBlacklist,
                        "ScreenshotToolsBlacklist" => currentSettings.ScreenshotToolsBlacklist,
                        _ => new List<string>()
                    };
                    
                    // Add selected programs (extract process names from full paths)
                    int addedCount = 0;
                    foreach (var programPath in dialog.SelectedPrograms)
                    {
                        var processName = System.IO.Path.GetFileNameWithoutExtension(programPath).ToLowerInvariant();
                        if (!targetList.Contains(processName, StringComparer.OrdinalIgnoreCase))
                        {
                            targetList.Add(processName);
                            addedCount++;
                        }
                    }
                    
                    if (addedCount > 0)
                    {
                        // Update settings
                        UpdateProcessListInSettings(listType, targetList);
                        
                        // Refresh UI
                        RefreshProcessList(listType, panel, targetList);
                        
                        _hasUnsavedChanges = true;
                        UpdateApplyButtonState();
                        
                        MessageBox.Show($"Added {addedCount} programs to the {GetListDisplayName(listType)}.",
                                      "Programs Added", MessageBoxButton.OK, MessageBoxImage.Information);
                    }
                    else
                    {
                        MessageBox.Show("All selected programs were already in the list.",
                                      "No Changes", MessageBoxButton.OK, MessageBoxImage.Information);
                    }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error opening program selection dialog: {ex.Message}",
                              "Dialog Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        
        /// <summary>
        /// Update the specified process list in settings
        /// </summary>
        private void UpdateProcessListInSettings(string listType, List<string> newList)
        {
            var settings = _settingsManager.CurrentSettings;
            
            switch (listType)
            {
                case "FileProcessesBlacklist":
                    settings.FileProcessesBlacklist = new List<string>(newList);
                    break;
                case "FileHandlersMonitoringList":
                    settings.FileHandlersMonitoringList = new List<string>(newList);
                    break;
                case "ClipboardVaultProcessesBlacklist":
                    settings.ClipboardVaultProcessesBlacklist = new List<string>(newList);
                    break;
                case "ScreenshotToolsBlacklist":
                    settings.ScreenshotToolsBlacklist = new List<string>(newList);
                    break;
            }
        }
        
        /// <summary>
        /// Refresh the UI display for a process list
        /// </summary>
        private void RefreshProcessList(string listType, StackPanel panel, List<string> processes)
        {
            panel.Children.Clear();
            
            foreach (var process in processes.OrderBy(p => p))
            {
                var grid = new Grid { Margin = new Thickness(0, 0, 0, 5) };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                
                var textBlock = new TextBlock
                {
                    Text = process,
                    VerticalAlignment = VerticalAlignment.Center,
                    FontSize = 12
                };
                Grid.SetColumn(textBlock, 0);
                
                var removeButton = new Button
                {
                    Content = "Remove",
                    Width = 60,
                    Height = 22,
                    FontSize = 10,
                    Style = (Style)FindResource("DangerButtonStyle"),
                    Tag = new { ListType = listType, Process = process, Panel = panel }
                };
                removeButton.Click += RemoveProcess_Click;
                Grid.SetColumn(removeButton, 1);
                
                grid.Children.Add(textBlock);
                grid.Children.Add(removeButton);
                panel.Children.Add(grid);
            }
        }
        
        /// <summary>
        /// Remove a process from a list
        /// </summary>
        private void RemoveProcess_Click(object sender, RoutedEventArgs e)
        {
            var button = sender as Button;
            if (button?.Tag is object tag)
            {
                var tagType = tag.GetType();
                var listType = tagType.GetProperty("ListType")?.GetValue(tag)?.ToString();
                var process = tagType.GetProperty("Process")?.GetValue(tag)?.ToString();
                var panel = tagType.GetProperty("Panel")?.GetValue(tag) as StackPanel;
                
                if (listType != null && process != null && panel != null)
                {
                    var result = MessageBox.Show($"Remove '{process}' from {GetListDisplayName(listType)}?",
                                                "Remove Process", MessageBoxButton.YesNo, MessageBoxImage.Question);
                    
                    if (result == MessageBoxResult.Yes)
                    {
                        // Get current list and remove item
                        var currentSettings = _settingsManager.CurrentSettings;
                        List<string> targetList = listType switch
                        {
                            "FileProcessesBlacklist" => currentSettings.FileProcessesBlacklist,
                            "FileHandlersMonitoringList" => currentSettings.FileHandlersMonitoringList,
                            "ClipboardVaultProcessesBlacklist" => currentSettings.ClipboardVaultProcessesBlacklist,
                            "ScreenshotToolsBlacklist" => currentSettings.ScreenshotToolsBlacklist,
                            _ => new List<string>()
                        };
                        
                        targetList.RemoveAll(p => p.Equals(process, StringComparison.OrdinalIgnoreCase));
                        
                        // Update settings
                        UpdateProcessListInSettings(listType, targetList);
                        
                        // Refresh UI
                        RefreshProcessList(listType, panel, targetList);
                        
                        _hasUnsavedChanges = true;
                        UpdateApplyButtonState();
                    }
                }
            }
        }
        
        /// <summary>
        /// Get display name for list type
        /// </summary>
        private string GetListDisplayName(string listType)
        {
            return listType switch
            {
                "FileProcessesBlacklist" => "File Processes (blacklist)",
                "FileHandlersMonitoringList" => "File Processes (monitoring blacklist)",
                "ClipboardVaultProcessesBlacklist" => "Clipboard Vault Processes (blacklist)",
                "ScreenshotToolsBlacklist" => "Screenshot Tools (blacklist)",
                _ => "Process List"
            };
        }
        
        /// <summary>
        /// Load process lists from settings and populate UI panels
        /// </summary>
        private void LoadProcessLists()
        {
            try
            {
                var settings = _settingsManager.CurrentSettings;
                
                RefreshProcessList("FileProcessesBlacklist", FileProcessBlacklistPanel, settings.FileProcessesBlacklist);
                RefreshProcessList("FileHandlersMonitoringList", FileHandlerMonitoringPanel, settings.FileHandlersMonitoringList);
                RefreshProcessList("ClipboardVaultProcessesBlacklist", ClipboardProcessBlacklistPanel, settings.ClipboardVaultProcessesBlacklist);
                RefreshProcessList("ScreenshotToolsBlacklist", ScreenshotProcessBlacklistPanel, settings.ScreenshotToolsBlacklist);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error loading process lists: {ex.Message}", "Load Error",
                              MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        
        #endregion
        
        
        #endregion

        #region Event Handlers for Change Tracking

        /// <summary>
        /// Track changes in checkboxes and other controls
        /// </summary>
        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            // Subscribe to change events for all relevant controls
            SubscribeToChangeEvents();
        }

        /// <summary>
        /// Subscribe to change events for tracking unsaved changes
        /// </summary>
        private void SubscribeToChangeEvents()
        {
            _isLoadingSettings = true; // Prevent startup task creation during event subscription
            // Subscribe to general settings checkboxes for change tracking
            var generalCheckBoxes = new[]
            {
                RequirePasswordSettingsCheckBox,
                UsbTransferPreventionCheckBox, BluetoothTransferPreventionCheckBox
            };

            foreach (var checkBox in generalCheckBoxes)
            {
                if (checkBox != null)
                {
                    checkBox.Checked += (s, e) => { _hasUnsavedChanges = true; UpdateApplyButtonState(); };
                    checkBox.Unchecked += (s, e) => { _hasUnsavedChanges = true; UpdateApplyButtonState(); };
                }
            }
            
            // Subscribe to system tray checkboxes with special handling
            var trayCheckBoxes = new[]
            {
                StartMinimizedToTrayCheckBox, MinimizeToTrayCheckBox, 
                CloseToTrayCheckBox, ShowTrayNotificationsCheckBox
            };

            foreach (var checkBox in trayCheckBoxes)
            {
                if (checkBox != null)
                {
                    checkBox.Checked += TrayOption_Changed;
                    checkBox.Unchecked += TrayOption_Changed;
                }
            }
            
            // Subscribe to the main tray checkbox with special handling for panel visibility
            if (ShowTrayOnStartupCheckBox != null)
            {
                ShowTrayOnStartupCheckBox.Checked += TrayOption_Changed;
                ShowTrayOnStartupCheckBox.Unchecked += TrayOption_Changed;
            }
            
            // Subscribe to Launch at Startup with special handling for immediate registry update
            if (LaunchAtStartupCheckBox != null)
            {
                LaunchAtStartupCheckBox.Checked += LaunchAtStartupCheckBox_Changed;
                LaunchAtStartupCheckBox.Unchecked += LaunchAtStartupCheckBox_Changed;
            }

            if (LogPeriodComboBox != null)
            {
                LogPeriodComboBox.SelectionChanged += (s, e) => { _hasUnsavedChanges = true; UpdateApplyButtonState(); };
            }
            
            _isLoadingSettings = false; // Re-enable startup task creation after event subscription
            
        }

        #endregion
        
        #region Password Management Event Handlers
        
        /// <summary>
        /// Handle setting a new password
        /// </summary>
        private void SetPassword_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var password = NewPasswordBox?.Password;
                var confirmPassword = ConfirmPasswordBox?.Password;
                
                if (string.IsNullOrEmpty(password))
                {
                    MessageBox.Show("Password cannot be empty.", "Invalid Password", 
                                  MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                
                if (password != confirmPassword)
                {
                    MessageBox.Show("Passwords do not match. Please try again.", "Password Mismatch", 
                                  MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                
                if (password.Length < 4)
                {
                    MessageBox.Show("Password must be at least 4 characters long.", "Password Too Short", 
                                  MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                
                if (_settingsManager.SetPassword(password))
                {
                    MessageBox.Show("Password set successfully.", "Success", 
                                  MessageBoxButton.OK, MessageBoxImage.Information);
                    
                    // Clear password boxes
                    NewPasswordBox.Password = string.Empty;
                    ConfirmPasswordBox.Password = string.Empty;
                    
                    // Update UI to show password management panels
                    UpdatePasswordUI();
                    
                    _hasUnsavedChanges = true;
                    UpdateApplyButtonState();
                }
                else
                {
                    MessageBox.Show("Failed to set password. Please try again.", "Error", 
                                  MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error setting password: {ex.Message}", "Error", 
                              MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        
        /// <summary>
        /// Handle changing an existing password
        /// </summary>
        private void ChangePassword_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var currentPassword = CurrentPasswordBox?.Password;
                var newPassword = ChangeNewPasswordBox?.Password;
                var confirmPassword = ChangeConfirmPasswordBox?.Password;
                
                if (string.IsNullOrEmpty(currentPassword))
                {
                    MessageBox.Show("Please enter your current password.", "Current Password Required", 
                                  MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                
                if (string.IsNullOrEmpty(newPassword))
                {
                    MessageBox.Show("New password cannot be empty.", "Invalid Password", 
                                  MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                
                if (newPassword != confirmPassword)
                {
                    MessageBox.Show("New passwords do not match. Please try again.", "Password Mismatch", 
                                  MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                
                if (newPassword.Length < 4)
                {
                    MessageBox.Show("New password must be at least 4 characters long.", "Password Too Short", 
                                  MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                
                if (_settingsManager.ChangePassword(currentPassword, newPassword))
                {
                    MessageBox.Show("Password changed successfully.", "Success", 
                                  MessageBoxButton.OK, MessageBoxImage.Information);
                    
                    // Clear password boxes
                    CurrentPasswordBox.Password = string.Empty;
                    ChangeNewPasswordBox.Password = string.Empty;
                    ChangeConfirmPasswordBox.Password = string.Empty;
                    
                    _hasUnsavedChanges = true;
                    UpdateApplyButtonState();
                }
                else
                {
                    MessageBox.Show("Failed to change password. Please verify your current password and try again.", "Error", 
                                  MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error changing password: {ex.Message}", "Error", 
                              MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        
        /// <summary>
        /// Handle forget password - prompt for serial code validation with new system
        /// </summary>
        private void ForgetPassword_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // Show serial code input dialog with new validation system
                var serialCodeDialog = new SerialCodeInputDialog(_settingsManager, _logger);
                serialCodeDialog.Owner = this;
                
                if (serialCodeDialog.ShowDialog() == true && serialCodeDialog.ValidationSuccessful)
                {
                    // Validation was successful (either online or offline) - clear password
                    _settingsManager.ClearPassword();
                    UpdatePasswordUI();
                    
                    MessageBox.Show(
                        "Password has been successfully reset using the serial code.\n\n" +
                        "You can now set a new password if desired.", 
                        "Password Reset Successful", 
                        MessageBoxButton.OK, 
                        MessageBoxImage.Information);
                    
                    _hasUnsavedChanges = true;
                    UpdateApplyButtonState();
                }
                else if (serialCodeDialog.ShowDialog() == true && !serialCodeDialog.ValidationSuccessful)
                {
                    // Dialog was closed but validation failed
                    MessageBox.Show(
                        "Serial code validation failed. Password was not reset.\n\n" +
                        "Please verify your serial code and try again.", 
                        "Password Reset Failed", 
                        MessageBoxButton.OK, 
                        MessageBoxImage.Warning);
                }
                // If dialog was cancelled (ShowDialog() == false), do nothing
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error during password reset: {ex.Message}", "Error", 
                              MessageBoxButton.OK, MessageBoxImage.Error);
                _logger?.LogEvent($"Error in password reset: {ex.Message}", "SettingsWindow", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Update password management UI based on current password state
        /// </summary>
        private void UpdatePasswordUI()
        {
            try
            {
                bool isPasswordSet = _settingsManager.IsPasswordSet();
                
                if (PasswordStatusText != null)
                {
                    PasswordStatusText.Text = isPasswordSet ? "Password is set" : "No password set";
                }
                
                if (SetPasswordPanel != null)
                {
                    SetPasswordPanel.Visibility = isPasswordSet ? Visibility.Collapsed : Visibility.Visible;
                }
                
                if (ChangePasswordPanel != null)
                {
                    ChangePasswordPanel.Visibility = isPasswordSet ? Visibility.Visible : Visibility.Collapsed;
                }
                
                if (ForgetPasswordPanel != null)
                {
                    ForgetPasswordPanel.Visibility = isPasswordSet ? Visibility.Visible : Visibility.Collapsed;
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error updating password UI: {ex.Message}", "UI Error", 
                              MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        
        /// <summary>
        /// Handle Enter key press in password boxes to automatically submit the form
        /// </summary>
        private void PasswordBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                var passwordBox = sender as PasswordBox;
                if (passwordBox == null) return;
                
                // Handle based on which password box triggered the event
                if (passwordBox == NewPasswordBox || passwordBox == ConfirmPasswordBox)
                {
                    SetPassword_Click(null, null);
                }
                else if (passwordBox == CurrentPasswordBox || 
                         passwordBox == ChangeNewPasswordBox || 
                         passwordBox == ChangeConfirmPasswordBox)
                {
                    ChangePassword_Click(null, null);
                }
            }
        }
        
        #endregion
        
        #region Device Transfer Prevention Event Handlers
        
        /// <summary>
        /// Handle device transfer prevention option changes
        /// </summary>
        private void DeviceTransferOption_Changed(object sender, RoutedEventArgs e)
        {
            try
            {
                var checkBox = sender as CheckBox;
                if (checkBox != null)
                {
                    _hasUnsavedChanges = true;
                    UpdateApplyButtonState();
                    
                    // Log the change for debugging
                    string settingName = checkBox.Name?.Replace("CheckBox", "") ?? "Unknown";
                    bool isChecked = checkBox.IsChecked ?? false;
                    
                    // Note: We don't show the restart dialog immediately here
                    // It will be shown when settings are applied
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error handling device transfer option change: {ex.Message}", "Error",
                              MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        
        #endregion
        
        #region System Tray Event Handlers
        
        /// <summary>
        /// Handle system tray option changes to update panel visibility
        /// </summary>
        private void TrayOption_Changed(object sender, RoutedEventArgs e)
        {
            try
            {
                var checkBox = sender as CheckBox;
                if (checkBox?.Name == "ShowTrayOnStartupCheckBox")
                {
                    // Update tray panel visibility based on main tray checkbox
                    bool trayEnabled = checkBox.IsChecked ?? false;
                    UpdateTrayPanelVisibility(trayEnabled);
                    
                    _hasUnsavedChanges = true;
                    UpdateApplyButtonState();
                    
                    _logger?.LogEvent($"System tray main option changed - enabled: {trayEnabled}", "SettingsWindow");
                }
                else
                {
                    // Handle other tray-related checkboxes
                    _hasUnsavedChanges = true;
                    UpdateApplyButtonState();
                    
                    string settingName = checkBox?.Name ?? "Unknown";
                    bool isChecked = checkBox?.IsChecked ?? false;
                    _logger?.LogEvent($"Tray option changed - {settingName}: {isChecked}", "SettingsWindow");
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error handling tray option change: {ex.Message}", "SettingsWindow", LogLevel.Error);
                MessageBox.Show($"Error handling tray option change: {ex.Message}", "Error",
                              MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        
        /// <summary>
        /// Update visibility of tray behavior panels based on tray enabled state
        /// </summary>
        private void UpdateTrayPanelVisibility(bool trayEnabled)
        {
            try
            {
                var trayBehaviorPanel = FindName("TrayBehaviorPanel") as Border;
                var trayNotificationPanel = FindName("TrayNotificationPanel") as Border;
                
                if (trayBehaviorPanel != null)
                {
                    trayBehaviorPanel.Visibility = trayEnabled ? Visibility.Visible : Visibility.Collapsed;
                }
                
                if (trayNotificationPanel != null)
                {
                    trayNotificationPanel.Visibility = trayEnabled ? Visibility.Visible : Visibility.Collapsed;
                }
                
                // If tray is disabled, automatically disable all child tray options
                // This ensures logical consistency in the UI
                if (!trayEnabled)
                {
                    if (StartMinimizedToTrayCheckBox != null) StartMinimizedToTrayCheckBox.IsChecked = false;
                    if (MinimizeToTrayCheckBox != null) MinimizeToTrayCheckBox.IsChecked = false;
                    if (CloseToTrayCheckBox != null) CloseToTrayCheckBox.IsChecked = false;
                    if (ShowTrayNotificationsCheckBox != null) ShowTrayNotificationsCheckBox.IsChecked = false;
                    
                    _logger?.LogEvent("System tray disabled - all child tray options automatically disabled", "SettingsWindow");
                }
                else
                {
                    _logger?.LogEvent("System tray enabled - tray behavior panels now visible", "SettingsWindow");
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error updating tray panel visibility: {ex.Message}", "SettingsWindow", LogLevel.Error);
                MessageBox.Show($"Error updating tray panel visibility: {ex.Message}", "Error",
                              MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        
        #endregion
        
        #region Scheduled Task and StartupApproved Management
        
        /// <summary>
        /// Create or update elevated startup task for reliable admin startup
        /// Uses XML-based task creation to properly handle working directory and avoid command parsing issues
        /// </summary>
        /// <param name="exePath">Path to executable</param>
        /// <param name="arguments">Optional command line arguments</param>
        /// <returns>True if task created successfully</returns>
        private bool CreateOrUpdateElevatedStartupTask(string exePath, string arguments = "")
        {
            _logger?.LogEvent($"[DEBUG] CreateOrUpdateElevatedStartupTask called with exePath: {exePath}", "SettingsWindow");
            try
            {
                string workDir = Path.GetDirectoryName(exePath) ?? AppContext.BaseDirectory;
        
                // Create XML task definition with proper working directory support
                string xml = $@"<?xml version=""1.0"" encoding=""UTF-16""?>
<Task version=""1.4"" xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task"">
  <RegistrationInfo>
    <Description>Taktis Lite DLP — Launch at user logon</Description>
  </RegistrationInfo>
  <Triggers>
    <LogonTrigger>
      <Enabled>true</Enabled>
    </LogonTrigger>
  </Triggers>
  <Principals>
    <Principal id=""Author"">
      <LogonType>InteractiveToken</LogonType>
      <RunLevel>HighestAvailable</RunLevel>
    </Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <AllowHardTerminate>true</AllowHardTerminate>
    <StartWhenAvailable>true</StartWhenAvailable>
    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
    <Hidden>false</Hidden>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <Priority>7</Priority>
  </Settings>
  <Actions Context=""Author"">
    <Exec>
      <Command>{System.Security.SecurityElement.Escape(exePath)}</Command>
      <Arguments>{System.Security.SecurityElement.Escape(arguments ?? string.Empty)}</Arguments>
      <WorkingDirectory>{System.Security.SecurityElement.Escape(workDir)}</WorkingDirectory>
    </Exec>
  </Actions>
</Task>";
        
                string xmlPath = Path.Combine(Path.GetTempPath(), $"{StartupTaskName}.xml");
                File.WriteAllText(xmlPath, xml, System.Text.Encoding.Unicode); // schtasks expects UTF-16
        
                var psi = new ProcessStartInfo
                {
                    FileName = "schtasks.exe",
                    Arguments = $"/Create /F /TN \"{StartupTaskName}\" /XML \"{xmlPath}\"",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
        
                using var p = Process.Start(psi);
                string stdout = p?.StandardOutput.ReadToEnd() ?? "";
                string stderr = p?.StandardError.ReadToEnd() ?? "";
                p?.WaitForExit();
        
                // Clean up temporary XML file
                try { File.Delete(xmlPath); } catch { /* ignore cleanup errors */ }
        
                bool success = p?.ExitCode == 0;
                if (!success)
                {
                    _logger?.LogEvent($"Task create (XML) failed (exit={p?.ExitCode}). Out: {stdout} Err: {stderr}", "SettingsWindow", LogLevel.Error);
                    return false;
                }
        
                _logger?.LogEvent($"Startup task created/updated via XML: {StartupTaskName}", "SettingsWindow");
        
                // Optional quick self-test to catch issues immediately
                try
                {
                    var run = new ProcessStartInfo
                    {
                        FileName = "schtasks.exe",
                        Arguments = $"/Run /TN \"{StartupTaskName}\"",
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        CreateNoWindow = true
                    };
                    using var rp = Process.Start(run);
                    rp?.WaitForExit(5000);
                }
                catch { /* ignore self-test errors */ }
        
                return true;
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Exception creating task (XML): {ex.Message}", "SettingsWindow", LogLevel.Error);
                return false;
            }
        }
        
        /// <summary>
        /// Delete the elevated startup task
        /// </summary>
        private void DeleteElevatedStartupTask()
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "schtasks.exe",
                    Arguments = $"/Delete /F /TN \"{StartupTaskName}\"",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                
                using var p = Process.Start(psi);
                p?.WaitForExit();
                
                if (p?.ExitCode == 0)
                {
                    _logger?.LogEvent($"Elevated startup task deleted successfully: {StartupTaskName}", "SettingsWindow");
                }
                else
                {
                    // Task might not exist, which is fine
                    _logger?.LogEvent($"Startup task deletion completed (task may not have existed): {StartupTaskName}", "SettingsWindow");
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Exception deleting startup task: {ex.Message}", "SettingsWindow", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Check if the elevated startup task exists and is properly configured
        /// Uses XML parsing for robust, locale-independent detection
        /// </summary>
        /// <returns>True if task exists and is enabled with logon trigger</returns>
        private bool IsElevatedStartupTaskEnabled()
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "schtasks.exe",
                    Arguments = $"/Query /TN \"{StartupTaskName}\" /XML",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };

                using var p = Process.Start(psi);
                string xml = p?.StandardOutput.ReadToEnd() ?? "";
                string err = p?.StandardError.ReadToEnd() ?? "";
                p?.WaitForExit();

                if (p?.ExitCode != 0 || string.IsNullOrWhiteSpace(xml))
                {
                    _logger?.LogEvent($"Task XML query failed or task not found. Exit={p?.ExitCode}. Err={err}", "SettingsWindow");
                    return false; // No task = not enabled
                }

                var doc = XDocument.Parse(xml);
                var ns = (XNamespace)"http://schemas.microsoft.com/windows/2004/02/mit/task";

                // Task Settings.Enabled (defaults to true if missing)
                bool settingsEnabled = doc.Root?
                    .Element(ns + "Settings")?
                    .Element(ns + "Enabled")?.Value?.Equals("true", StringComparison.OrdinalIgnoreCase) ?? true;

                // At least one LogonTrigger present…
                var logonTriggers = doc.Descendants(ns + "LogonTrigger").ToList();
                bool hasLogonTrigger = logonTriggers.Any();

                // …and that LogonTrigger is enabled (its own <Enabled> defaults to true if missing)
                bool anyLogonEnabled = logonTriggers.Any(t =>
                {
                    var e = t.Element(ns + "Enabled")?.Value;
                    return !string.Equals(e, "false", StringComparison.OrdinalIgnoreCase);
                });

                bool result = settingsEnabled && hasLogonTrigger && anyLogonEnabled;

                _logger?.LogEvent(
                    $"Task '{StartupTaskName}' status (XML): settingsEnabled={settingsEnabled}, " +
                    $"hasLogonTrigger={hasLogonTrigger}, anyLogonEnabled={anyLogonEnabled}, result={result}",
                    "SettingsWindow");

                return result;
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Exception reading task XML: {ex.Message}", "SettingsWindow", LogLevel.Error);
                return false;
            }
        }
        
        /// <summary>
        /// Force StartupApproved registry entry to enabled state (0x02)
        /// Prevents Windows from silently disabling startup programs
        /// </summary>
        /// <param name="valueName">Name of the startup registry value</param>
        private void SetStartupApprovedEnabled(string valueName)
        {
            try
            {
                const string approvedKeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
                using var key = Registry.CurrentUser.CreateSubKey(approvedKeyPath, writable: true);
                if (key == null) return;
                
                // 0x02 = enabled. The remaining bytes can be zeros; Windows fills timestamps later.
                var enabled = new byte[] { 0x02, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 };
                key.SetValue(valueName, enabled, RegistryValueKind.Binary);
                
                _logger?.LogEvent($"StartupApproved set to enabled for: {valueName}", "SettingsWindow");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error setting StartupApproved for {valueName}: {ex.Message}", "SettingsWindow", LogLevel.Warning);
            }
        }
        
        /// <summary>
        /// Returns install directory of current executable
        /// </summary>
        private string GetInstallDir()
        {
            string exe = GetExecutablePath();
            return Path.GetDirectoryName(exe) ?? AppContext.BaseDirectory;
        }
        
        /// <summary>
        /// Write/remove the HKCU\Run "appearance" entry that points to the non-admin stub
        /// </summary>
        private void WriteStartupStubRunEntry()
        {
            try
            {
                string stubPath = Path.Combine(GetInstallDir(), StartupStubExeName);
                if (!File.Exists(stubPath))
                {
                    _logger?.LogEvent($"Startup stub not found at: {stubPath}. Startup Apps entry will not be written.", "SettingsWindow", LogLevel.Warning);
                    return;
                }
        
                using var runKey = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", writable: true);
                if (runKey == null) return;
        
                // Keep it quiet; it should do nothing visible when the task exists.
                runKey.SetValue(StartupRunValueName, $"\"{stubPath}\" --quiet");
                _logger?.LogEvent($"Startup Apps stub entry created: {StartupRunValueName} -> {stubPath}", "SettingsWindow");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Failed to write Startup Apps stub entry: {ex.Message}", "SettingsWindow", LogLevel.Warning);
            }
        }
        
        /// <summary>
        /// Remove the startup stub registry entry
        /// </summary>
        private void RemoveStartupStubRunEntry()
        {
            try
            {
                using var runKey = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", writable: true);
                runKey?.DeleteValue(StartupRunValueName, false);
                _logger?.LogEvent($"Startup Apps stub entry removed: {StartupRunValueName}", "SettingsWindow");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Failed to remove Startup Apps stub entry: {ex.Message}", "SettingsWindow", LogLevel.Warning);
            }
        }
        
        /// <summary>
        /// Check if the current process is running with elevated (administrator) privileges
        /// </summary>
        /// <returns>True if running as administrator</returns>
        private bool IsProcessElevated()
        {
            try
            {
                var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
                var principal = new System.Security.Principal.WindowsPrincipal(identity);
                return principal.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
            }
            catch
            {
                return false;
            }
        }
        
        /// <summary>
        /// Check if the startup task is currently enabled
        /// </summary>
        /// <returns>True if startup task exists and is enabled</returns>
        private bool IsStartupTaskEnabled()
        {
            try
            {
                return IsElevatedStartupTaskEnabled();
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error checking startup task state: {ex.Message}", "SettingsWindow", LogLevel.Warning);
                return false;
            }
        }
        
        #endregion
        
        #region Launch at Startup Management
        
        /// <summary>
        /// Handle launch at startup checkbox change
        /// </summary>
        private void LaunchAtStartupCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            try
            {
                _logger?.LogEvent($"[DEBUG] LaunchAtStartupCheckBox_Changed called. _isLoadingSettings={_isLoadingSettings}", "SettingsWindow");
                
                // Skip during settings loading
                if (_isLoadingSettings) 
                {
                    _logger?.LogEvent($"[DEBUG] Skipping during settings load", "SettingsWindow");
                    return;
                }
                
                // Only mark as changed - actual startup task management will happen during Apply Settings
                _hasUnsavedChanges = true;
                UpdateApplyButtonState();
                
                _logger?.LogEvent($"[DEBUG] Launch at startup checkbox changed - will apply on settings save", "SettingsWindow");
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error handling launch at startup change: {ex.Message}", "Error",
                              MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        
        /// <summary>
        /// Enable launch at Windows startup
        /// Creates both scheduled task (for real autostart) and stub entry (for Startup Apps visibility)
        /// </summary>
        private void EnableLaunchAtStartup()
        {
            _logger?.LogEvent($"[DEBUG] EnableLaunchAtStartup called", "SettingsWindow");
            try
            {
                string exePath = GetExecutablePath();
                if (string.IsNullOrWhiteSpace(exePath))
                    throw new InvalidOperationException("Cannot determine executable path.");
        
                if (!CreateOrUpdateElevatedStartupTask(exePath, "--autorun"))
                {
                    MessageBox.Show("Failed to create the Windows scheduled task. See logs for details.",
                                    "Startup Task Error", MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }
        
                // Optional: cosmetic Startup Apps entry (stub)
                WriteStartupStubRunEntry();
                SetStartupApprovedEnabled(StartupRunValueName);
        
                _logger?.LogEvent("Autostart ENABLED (XML task + optional StartupApps stub).", "SettingsWindow");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"EnableLaunchAtStartup error: {ex.Message}", "SettingsWindow", LogLevel.Error);
                MessageBox.Show($"Failed to enable launch at startup: {ex.Message}", "Startup Error",
                              MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        
        /// <summary>
        /// Disable launch at Windows startup
        /// Removes both scheduled task and stub registry entry
        /// </summary>
        private void DisableLaunchAtStartup()
        {
            try
            {
                DeleteElevatedStartupTask();
                RemoveStartupStubRunEntry(); // if you created it
                _logger?.LogEvent("Autostart DISABLED (task deleted + optional stub removed).", "SettingsWindow");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"DisableLaunchAtStartup error: {ex.Message}", "SettingsWindow", LogLevel.Error);
                MessageBox.Show($"Failed to disable launch at startup: {ex.Message}", "Startup Error",
                              MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        
        /// <summary>
        /// Disable registry-based launch at startup (used for cleanup)
        /// Removes both canonical and any legacy entries
        /// </summary>
        private void DisableLaunchAtStartupRegistry()
        {
            try
            {
                using (RegistryKey runKey = Registry.CurrentUser.OpenSubKey("SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Run", true))
                {
                    if (runKey != null)
                    {
                        // Remove canonical entry
                        const string canonicalValueName = "TaktisLiteDLP";
                        try
                        {
                            runKey.DeleteValue(canonicalValueName, false);
                            _logger?.LogEvent($"Startup entry removed: {canonicalValueName}", "SettingsWindow");
                        }
                        catch
                        {
                            // Value doesn't exist, ignore
                        }
                        
                        // Remove any legacy entries (for backward compatibility)
                        try
                        {
                            runKey.DeleteValue("Taktis Lite DLP", false);
                            _logger?.LogEvent("Legacy startup entry removed: Taktis Lite DLP", "SettingsWindow");
                        }
                        catch
                        {
                            // Value doesn't exist, ignore
                        }
                        
                        // Clean up any remaining .dll entries
                        CleanupLegacyStartupEntries(runKey);
                        
                        _logger?.LogEvent("Launch at startup disabled - All registry entries removed", "SettingsWindow");
                    }
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Failed to disable launch at startup: {ex.Message}", "SettingsWindow", LogLevel.Error);
                MessageBox.Show($"Failed to disable launch at startup: {ex.Message}", "Startup Error",
                              MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        
        /// <summary>
        /// Check if launch at startup is currently enabled
        /// Reports based on the task; stub is cosmetic
        /// </summary>
        private bool IsLaunchAtStartupEnabled()
        {
            return IsElevatedStartupTaskEnabled();
        }
        
        /// <summary>
        /// Get the executable path, handling single-file applications correctly
        /// </summary>
        private string GetExecutablePath()
        {
            try
            {
                // For single-file applications, use Process.GetCurrentProcess().MainModule.FileName first
                // This returns the actual .exe path instead of the .dll path
                using (var process = System.Diagnostics.Process.GetCurrentProcess())
                {
                    string processPath = process.MainModule?.FileName;
                    if (!string.IsNullOrEmpty(processPath) && processPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    {
                        _logger?.LogEvent($"Executable path determined via process: {processPath}", "SettingsWindow");
                        return processPath;
                    }
                }
                
                // Try Assembly.Location as fallback (works for normal deployments)
                string assemblyLocation = System.Reflection.Assembly.GetExecutingAssembly().Location;
                if (!string.IsNullOrEmpty(assemblyLocation) && assemblyLocation.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    _logger?.LogEvent($"Executable path determined via assembly: {assemblyLocation}", "SettingsWindow");
                    return assemblyLocation;
                }
                
                // Final fallback: use AppContext.BaseDirectory + process name
                string baseDir = System.AppContext.BaseDirectory;
                string processName = System.Diagnostics.Process.GetCurrentProcess().ProcessName;
                string fallbackPath = System.IO.Path.Combine(baseDir, processName + ".exe");
                
                if (System.IO.File.Exists(fallbackPath))
                {
                    _logger?.LogEvent($"Executable path determined via fallback: {fallbackPath}", "SettingsWindow");
                    return fallbackPath;
                }
                
                throw new InvalidOperationException("Unable to determine executable path using any method");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error determining executable path: {ex.Message}", "SettingsWindow", LogLevel.Error);
                throw;
            }
        }
        
        /// <summary>
        /// Clean up legacy .dll startup entries from previous versions
        /// </summary>
        /// <param name="runKey">Open registry key for CurrentVersion\Run</param>
        private void CleanupLegacyStartupEntries(RegistryKey runKey)
        {
            try
            {
                var valuesToRemove = new List<string>();
                
                // Find all values that point to TaktisLiteDLP.dll
                foreach (string valueName in runKey.GetValueNames())
                {
                    try
                    {
                        object value = runKey.GetValue(valueName);
                        if (value is string stringValue && 
                            stringValue.ToLower().Contains("taktislitedlp.dll"))
                        {
                            valuesToRemove.Add(valueName);
                            _logger?.LogEvent($"Found legacy .dll startup entry to remove: {valueName} = {stringValue}", "SettingsWindow");
                        }
                    }
                    catch
                    {
                        // Skip values we can't read
                    }
                }
                
                // Remove the legacy entries
                foreach (string valueName in valuesToRemove)
                {
                    try
                    {
                        runKey.DeleteValue(valueName, false);
                        _logger?.LogEvent($"Removed legacy .dll startup entry: {valueName}", "SettingsWindow");
                    }
                    catch (Exception ex)
                    {
                        _logger?.LogEvent($"Failed to remove legacy startup entry {valueName}: {ex.Message}", "SettingsWindow", LogLevel.Warning);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error during legacy startup entries cleanup: {ex.Message}", "SettingsWindow", LogLevel.Warning);
            }
        }
        
        /// <summary>
        /// Ensure the startup entry is approved by Windows (removes disabled StartupApproved entries)
        /// </summary>
        /// <param name="valueName">Name of the startup registry value</param>
        private void EnsureStartupApproved(string valueName)
        {
            try
            {
                const string approvedKeyPath = "SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Explorer\\StartupApproved\\Run";
                
                using (RegistryKey approvedKey = Registry.CurrentUser.OpenSubKey(approvedKeyPath, true))
                {
                    if (approvedKey != null)
                    {
                        try
                        {
                            object approvedValue = approvedKey.GetValue(valueName);
                            if (approvedValue is byte[] bytes && bytes.Length > 0)
                            {
                                byte firstByte = bytes[0];
                                if (firstByte == 0x03) // 0x03 = disabled
                                {
                                    _logger?.LogEvent($"Found disabled StartupApproved entry for {valueName}, removing to allow startup", "SettingsWindow");
                                    approvedKey.DeleteValue(valueName, false);
                                    _logger?.LogEvent($"Removed disabled StartupApproved entry: {valueName}", "SettingsWindow");
                                }
                                else if (firstByte == 0x02) // 0x02 = enabled
                                {
                                    _logger?.LogEvent($"StartupApproved entry for {valueName} is already enabled", "SettingsWindow");
                                }
                                else
                                {
                                    _logger?.LogEvent($"Unknown StartupApproved state for {valueName} (0x{firstByte:X}), removing to be safe", "SettingsWindow");
                                    approvedKey.DeleteValue(valueName, false);
                                }
                            }
                        }
                        catch
                        {
                            // StartupApproved entry doesn't exist, which is fine
                            _logger?.LogEvent($"No StartupApproved entry found for {valueName} - Windows will allow startup by default", "SettingsWindow");
                        }
                    }
                }
                
                // Also clean up any old StartupApproved entries with legacy names
                CleanupLegacyStartupApprovedEntries();
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error ensuring StartupApproved for {valueName}: {ex.Message}", "SettingsWindow", LogLevel.Warning);
                // Don't throw - this is not critical for functionality
            }
        }
        
        /// <summary>
        /// Clean up legacy StartupApproved entries that might prevent startup
        /// </summary>
        private void CleanupLegacyStartupApprovedEntries()
        {
            try
            {
                const string approvedKeyPath = "SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Explorer\\StartupApproved\\Run";
                string[] legacyNames = { "Taktis Lite DLP" }; // Add other legacy names if needed
                
                using (RegistryKey approvedKey = Registry.CurrentUser.OpenSubKey(approvedKeyPath, true))
                {
                    if (approvedKey != null)
                    {
                        foreach (string legacyName in legacyNames)
                        {
                            try
                            {
                                object approvedValue = approvedKey.GetValue(legacyName);
                                if (approvedValue != null)
                                {
                                    _logger?.LogEvent($"Removing legacy StartupApproved entry: {legacyName}", "SettingsWindow");
                                    approvedKey.DeleteValue(legacyName, false);
                                }
                            }
                            catch
                            {
                                // Entry doesn't exist, ignore
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error cleaning up legacy StartupApproved entries: {ex.Message}", "SettingsWindow", LogLevel.Warning);
            }
        }
        
        #endregion
    }
}
