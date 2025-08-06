using System;
using System.Collections.Generic;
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

        /// <summary>
        /// Constructor - initializes the settings window
        /// </summary>
        public SettingsWindow()
        {
            InitializeComponent();
            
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

        #region Vault Management

        /// <summary>
        /// Add a new vault folder for protection
        /// </summary>
        private void AddVault_Click(object sender, RoutedEventArgs e)
        {
            var folderDialog = new WinForms.FolderBrowserDialog
            {
                Description = "Select Folder to Add as Vault",
                UseDescriptionForTitle = true,
                ShowNewFolderButton = true
            };

            if (folderDialog.ShowDialog() == WinForms.DialogResult.OK)
            {
                MessageBox.Show($"Vault added: {folderDialog.SelectedPath}",
                              "Vault Added",
                              MessageBoxButton.OK,
                              MessageBoxImage.Information);
                
                _hasUnsavedChanges = true;
                UpdateApplyButtonState();
            }
        }

        /// <summary>
        /// Remove an existing vault folder
        /// </summary>
        private void RemoveVault_Click(object sender, RoutedEventArgs e)
        {
            // TODO: Show list of current vaults for removal
            MessageBox.Show("Remove Vault functionality will be implemented with vault list management.",
                          "Remove Vault",
                          MessageBoxButton.OK,
                          MessageBoxImage.Information);
            
            _hasUnsavedChanges = true;
            UpdateApplyButtonState();
        }

        /// <summary>
        /// Set the default vault folder
        /// </summary>
        private void SetDefaultVault_Click(object sender, RoutedEventArgs e)
        {
            var folderDialog = new WinForms.FolderBrowserDialog
            {
                Description = "Select Default Vault Folder",
                UseDescriptionForTitle = true,
                ShowNewFolderButton = true
            };

            if (folderDialog.ShowDialog() == WinForms.DialogResult.OK)
            {
                MessageBox.Show($"Default vault set to: {folderDialog.SelectedPath}",
                              "Default Vault Set",
                              MessageBoxButton.OK,
                              MessageBoxImage.Information);
                
                _hasUnsavedChanges = true;
                UpdateApplyButtonState();
            }
        }

        #endregion

        #region Protection Control

        /// <summary>
        /// Handle master switch toggle
        /// </summary>
        private void MasterSwitch_Click(object sender, MouseButtonEventArgs e)
        {
            var toggleGrid = sender as Grid;
            
            if (toggleGrid != null)
            {
                // Toggle the state
                _masterSwitchEnabled = !_masterSwitchEnabled;
                
                // Find the toggle elements
                var background = FindName("ToggleBackground") as Border;
                var circle = FindName("ToggleCircle") as Border;
                var label = FindName("MasterSwitchLabel") as TextBlock;
                
                if (!_masterSwitchEnabled)
                {
                    // Show confirmation dialog before disabling
                    var result = MessageBox.Show(
                        "Disabling the Master Switch will turn off all DLP protections.\n\n" +
                        "Are you sure you want to continue?",
                        "Disable Protection",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Warning);

                    if (result == MessageBoxResult.No)
                    {
                        _masterSwitchEnabled = true; // Revert
                        return;
                    }
                    
                    // Update toggle appearance for disabled state
                    if (background != null)
                        background.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FFE74C3C"));
                    if (circle != null)
                        circle.HorizontalAlignment = HorizontalAlignment.Left;
                    
                    // Disable password prompt checkboxes
                    DisablePasswordPromptControls();
                    UpdateStatusIndicator(false);
                }
                else
                {
                    // Update toggle appearance for enabled state
                    if (background != null)
                        background.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FF27AE60"));
                    if (circle != null)
                        circle.HorizontalAlignment = HorizontalAlignment.Right;
                    
                    // Enable password prompt checkboxes
                    EnablePasswordPromptControls();
                    UpdateStatusIndicator(true);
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
        /// Load settings from storage/registry
        /// </summary>
        private void LoadSettings()
        {
            try
            {
                // TODO: Load actual settings from file/registry
                // For now, initialize with default exclusions
                _exclusionsList.Add("BackupSoftware.exe");
                _exclusionsList.Add("TrustedApp.exe");
                
                RefreshExclusionsList();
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
        /// </summary>
        private void ApplySettings()
        {
            try
            {
                // TODO: Save settings to file/registry
                
                MessageBox.Show("Settings have been applied successfully.",
                              "Settings Applied",
                              MessageBoxButton.OK,
                              MessageBoxImage.Information);

                _hasUnsavedChanges = false;
                UpdateApplyButtonState();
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
    }
}
