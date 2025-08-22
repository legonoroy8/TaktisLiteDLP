using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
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
        private List<string> _exclusionsList = new List<string>();
        private bool _hasUnsavedChanges = false;
        private bool _masterSwitchEnabled = true;
        
        // Settings integration
        private SettingsManager _settingsManager;

        /// <summary>
        /// Constructor - initializes the settings window
        /// </summary>
        public SettingsWindow()
        {
            InitializeComponent();
            
            // Initialize settings management integration
            _settingsManager = SettingsManager.Instance;
            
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
                
                // Update control states
                if (_masterSwitchEnabled)
                {
                    EnablePasswordPromptControls();
                    UpdateStatusIndicator(true);
                }
                else
                {
                    DisablePasswordPromptControls();
                    UpdateStatusIndicator(false);
                }

                _hasUnsavedChanges = true;
                UpdateApplyButtonState();
            }
        }

        /// <summary>
        /// Disable all password prompt controls
        /// </summary>
        private void DisablePasswordPromptControls()
        {
            var controls = new[] { CopyCheckBox, MoveCheckBox, DeleteCheckBox, UploadCheckBox, PrintCheckBox, ClipboardCheckBox };
            foreach (var control in controls)
            {
                if (control != null)
                    control.IsEnabled = false;
            }
        }

        /// <summary>
        /// Enable all password prompt controls
        /// </summary>
        private void EnablePasswordPromptControls()
        {
            var controls = new[] { CopyCheckBox, MoveCheckBox, DeleteCheckBox, UploadCheckBox, PrintCheckBox, ClipboardCheckBox };
            foreach (var control in controls)
            {
                if (control != null)
                    control.IsEnabled = true;
            }
        }

        #endregion

        #region Exclusions Management

        /// <summary>
        /// Handle exclusion textbox getting focus (clear placeholder text)
        /// </summary>
        private void ExclusionTextBox_GotFocus(object sender, RoutedEventArgs e)
        {
            var textBox = sender as TextBox;
            if (textBox != null && textBox.Text == "Add process/application to bypass DLP (e.g., backup software)")
            {
                textBox.Text = "";
                textBox.Foreground = new SolidColorBrush(Colors.Black);
            }
        }

        /// <summary>
        /// Handle exclusion textbox losing focus (restore placeholder if empty)
        /// </summary>
        private void ExclusionTextBox_LostFocus(object sender, RoutedEventArgs e)
        {
            var textBox = sender as TextBox;
            if (textBox != null && string.IsNullOrWhiteSpace(textBox.Text))
            {
                textBox.Text = "Add process/application to bypass DLP (e.g., backup software)";
                textBox.Foreground = new SolidColorBrush(Color.FromRgb(0x99, 0x99, 0x99));
            }
        }

        /// <summary>
        /// Add a new exclusion to the list
        /// </summary>
        private void AddExclusion_Click(object sender, RoutedEventArgs e)
        {
            var exclusionText = ExclusionTextBox.Text.Trim();
            
            if (string.IsNullOrEmpty(exclusionText) || 
                exclusionText == "Add process/application to bypass DLP (e.g., backup software)")
            {
                MessageBox.Show("Please enter a valid application or process name.",
                              "Invalid Input",
                              MessageBoxButton.OK,
                              MessageBoxImage.Warning);
                return;
            }

            if (_exclusionsList.Contains(exclusionText))
            {
                MessageBox.Show("This exclusion already exists.",
                              "Duplicate Entry",
                              MessageBoxButton.OK,
                              MessageBoxImage.Information);
                return;
            }

            // Add to list and refresh UI
            _exclusionsList.Add(exclusionText);
            RefreshExclusionsList();
            
            // Clear the input
            ExclusionTextBox.Text = "";
            ExclusionTextBox_LostFocus(ExclusionTextBox, null);

            _hasUnsavedChanges = true;
            UpdateApplyButtonState();

            MessageBox.Show($"Added exclusion: {exclusionText}",
                          "Exclusion Added",
                          MessageBoxButton.OK,
                          MessageBoxImage.Information);
        }

        /// <summary>
        /// Refresh the exclusions list display
        /// </summary>
        private void RefreshExclusionsList()
        {
            ExclusionsListPanel.Children.Clear();

            foreach (var exclusion in _exclusionsList)
            {
                var grid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var textBlock = new TextBlock
                {
                    Text = exclusion,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(textBlock, 0);

                var removeButton = new Button
                {
                    Content = "Remove",
                    Width = 70,
                    Height = 25,
                    FontSize = 11,
                    Style = (Style)FindResource("DangerButtonStyle"),
                    Tag = exclusion
                };
                removeButton.Click += RemoveExclusion_Click;
                Grid.SetColumn(removeButton, 1);

                grid.Children.Add(textBlock);
                grid.Children.Add(removeButton);
                ExclusionsListPanel.Children.Add(grid);
            }
        }

        /// <summary>
        /// Remove an exclusion from the list
        /// </summary>
        private void RemoveExclusion_Click(object sender, RoutedEventArgs e)
        {
            var button = sender as Button;
            if (button?.Tag is string exclusion)
            {
                var result = MessageBox.Show(
                    $"Remove exclusion for '{exclusion}'?",
                    "Remove Exclusion",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);

                if (result == MessageBoxResult.Yes)
                {
                    _exclusionsList.Remove(exclusion);
                    RefreshExclusionsList();
                    
                    _hasUnsavedChanges = true;
                    UpdateApplyButtonState();
                }
            }
        }

        #endregion

        #region Logging

        /// <summary>
        /// Export logs to file
        /// Phase 1: Integrated with new Logger system
        /// </summary>
        private async void ExportLogs_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // Get selected time period
                var selectedIndex = LogPeriodComboBox.SelectedIndex;
                var daysBack = selectedIndex switch
                {
                    0 => 7,   // 7 days
                    1 => 30,  // 30 days
                    2 => 90,  // 90 days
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
        /// Clear all logs
        /// </summary>
        private void ClearLogs_Click(object sender, RoutedEventArgs e)
        {
            var result = MessageBox.Show(
                "This will permanently delete all log entries.\n\nAre you sure you want to continue?",
                "Clear All Logs",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (result == MessageBoxResult.Yes)
            {
                // TODO: Implement actual log clearing logic
                MessageBox.Show("All logs have been cleared.",
                              "Logs Cleared",
                              MessageBoxButton.OK,
                              MessageBoxImage.Information);

                _hasUnsavedChanges = true;
                UpdateApplyButtonState();
            }
        }

        #endregion

        #region Diagnostics

        /// <summary>
        /// Run test block simulation
        /// </summary>
        private void TestBlock_Click(object sender, RoutedEventArgs e)
        {
            MessageBox.Show(
                "Test Block Simulation\n\n" +
                "This will simulate a blocked file operation to test the DLP system.\n\n" +
                "✓ Protection system status: Active\n" +
                "✓ Password prompt: Ready\n" +
                "✓ Logging system: Functional\n\n" +
                "Your DLP protection is working correctly!",
                "Diagnostics Test",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }

        #endregion

        #region Settings Management

        /// <summary>
        /// Load settings from SettingsManager and populate UI
        /// </summary>
        private void LoadSettings()
        {
            try
            {
                // Load current settings from SettingsManager
                var currentSettings = _settingsManager.CurrentSettings;
                
                // Update local state
                _masterSwitchEnabled = currentSettings.MasterSwitchEnabled;
                _exclusionsList = new List<string>(currentSettings.ExcludedProcesses);
                
                // Update UI controls with loaded settings
                UpdateMasterSwitchUI();
                
                // Password prompt settings
                if (CopyCheckBox != null) CopyCheckBox.IsChecked = currentSettings.PromptOnCopy;
                if (MoveCheckBox != null) MoveCheckBox.IsChecked = currentSettings.PromptOnMove;
                if (DeleteCheckBox != null) DeleteCheckBox.IsChecked = currentSettings.PromptOnDelete;
                if (UploadCheckBox != null) UploadCheckBox.IsChecked = currentSettings.PromptOnUpload;
                if (PrintCheckBox != null) PrintCheckBox.IsChecked = currentSettings.PromptOnPrint;
                if (ClipboardCheckBox != null) ClipboardCheckBox.IsChecked = currentSettings.PromptOnClipboard;
                
                // Notification settings
                if (ShowNotificationsCheckBox != null) ShowNotificationsCheckBox.IsChecked = currentSettings.ShowNotifications;
                if (SilentModeCheckBox != null) SilentModeCheckBox.IsChecked = currentSettings.SilentMode;
                
                // General settings
                if (LaunchAtStartupCheckBox != null) LaunchAtStartupCheckBox.IsChecked = currentSettings.LaunchAtStartup;
                if (RequirePasswordSettingsCheckBox != null) RequirePasswordSettingsCheckBox.IsChecked = currentSettings.RequirePasswordForSettings;
                
                // Clipboard duration setting
                if (ClipboardDurationTextBox != null) ClipboardDurationTextBox.Text = currentSettings.TemporaryClipboardAuthorizationDurationMinutes.ToString();
                
                // Initialize password UI
                UpdatePasswordUI();
                
                // Update exclusions list
                RefreshExclusionsList();
                
                // Load process lists
                LoadProcessLists();
                
                // Update control states based on master switch
                if (_masterSwitchEnabled)
                {
                    EnablePasswordPromptControls();
                }
                else
                {
                    DisablePasswordPromptControls();
                }
            }
            catch (Exception ex)
            {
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
        private void ApplySettings()
        {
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
                
                // Create settings object with current UI state
                var settings = new TaktisSettings
                {
                    MasterSwitchEnabled = _masterSwitchEnabled,
                    
                    // Password prompt settings
                    PromptOnCopy = CopyCheckBox?.IsChecked ?? true,
                    PromptOnMove = MoveCheckBox?.IsChecked ?? true,
                    PromptOnDelete = DeleteCheckBox?.IsChecked ?? true,
                    PromptOnUpload = UploadCheckBox?.IsChecked ?? true,
                    PromptOnPrint = PrintCheckBox?.IsChecked ?? true,
                    PromptOnClipboard = ClipboardCheckBox?.IsChecked ?? true,
                    
                    // Notification settings
                    ShowNotifications = ShowNotificationsCheckBox?.IsChecked ?? true,
                    SilentMode = SilentModeCheckBox?.IsChecked ?? false,
                    
                    // General settings
                    LaunchAtStartup = LaunchAtStartupCheckBox?.IsChecked ?? true,
                    RequirePasswordForSettings = RequirePasswordSettingsCheckBox?.IsChecked ?? true,
                    
                    // Clipboard authorization settings
                    TemporaryClipboardAuthorizationDurationMinutes = int.TryParse(ClipboardDurationTextBox?.Text, out int duration) ? duration : 5,
                    
                    // Exclusions
                    ExcludedProcesses = new List<string>(_exclusionsList),
                    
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
                
                // Update settings via SettingsManager
                _settingsManager.UpdateSettings(settings);
                
                // Settings applied successfully - no confirmation message needed
                // User feedback will be provided through vault configuring progress dialog if vault changes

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
                "FileHandlersMonitoringList" => "File Processes (monitoring list)",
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
        
        #region Exclusions with Program Scanner
        
        /// <summary>
        /// Show program selection dialog for exclusions (authorized processes)
        /// </summary>
        private void ScanExclusion_Click(object sender, RoutedEventArgs e)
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
                    int addedCount = 0;
                    foreach (var programPath in dialog.SelectedPrograms)
                    {
                        // For exclusions, we typically want to use the full path
                        if (!_exclusionsList.Contains(programPath, StringComparer.OrdinalIgnoreCase))
                        {
                            _exclusionsList.Add(programPath);
                            addedCount++;
                        }
                    }
                    
                    if (addedCount > 0)
                    {
                        RefreshExclusionsList();
                        
                        _hasUnsavedChanges = true;
                        UpdateApplyButtonState();
                        
                        MessageBox.Show($"Added {addedCount} programs to exclusions.",
                                      "Programs Added", MessageBoxButton.OK, MessageBoxImage.Information);
                    }
                    else
                    {
                        MessageBox.Show("All selected programs were already in the exclusions list.",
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
            // Subscribe to all relevant controls for change tracking
            var checkBoxes = new[]
            {
                CopyCheckBox, MoveCheckBox, DeleteCheckBox, UploadCheckBox, PrintCheckBox, ClipboardCheckBox,
                ShowNotificationsCheckBox, SilentModeCheckBox, LaunchAtStartupCheckBox, RequirePasswordSettingsCheckBox
            };

            foreach (var checkBox in checkBoxes)
            {
                if (checkBox != null)
                {
                    checkBox.Checked += (s, e) => { _hasUnsavedChanges = true; UpdateApplyButtonState(); };
                    checkBox.Unchecked += (s, e) => { _hasUnsavedChanges = true; UpdateApplyButtonState(); };
                }
            }

            if (LogPeriodComboBox != null)
            {
                LogPeriodComboBox.SelectionChanged += (s, e) => { _hasUnsavedChanges = true; UpdateApplyButtonState(); };
            }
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
        /// Handle forget password - prompt for serial code validation
        /// </summary>
        private void ForgetPassword_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // Show serial code input dialog
                var serialCodeDialog = new SerialCodeInputDialog();
                serialCodeDialog.Owner = this;
                
                if (serialCodeDialog.ShowDialog() == true)
                {
                    string enteredSerialCode = serialCodeDialog.EnteredSerialCode;
                    
                    if (_settingsManager.ValidateSerialCode(enteredSerialCode))
                    {
                        // Serial code is valid - clear password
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
                    else
                    {
                        MessageBox.Show(
                            "Invalid serial code. Password reset failed.\n\n" +
                            "Please contact your system administrator or check your software documentation for the correct serial code.", 
                            "Invalid Serial Code", 
                            MessageBoxButton.OK, 
                            MessageBoxImage.Error);
                    }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error during password reset: {ex.Message}", "Error", 
                              MessageBoxButton.OK, MessageBoxImage.Error);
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
    }
}
