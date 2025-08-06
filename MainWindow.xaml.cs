using System;
using System.Text;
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

        /// <summary>
        /// Constructor - initializes the main window
        /// </summary>
        public MainWindow()
        {
            InitializeComponent();
            
            // Phase 1: Initialize core components
            _logger = new Logger();
            _logger.LogEvent("Taktis Lite DLP started", "MainWindow");
            
            // Set initial state
            UpdateProtectionStatus(false);
            
            // Ensure window is centered on screen
            this.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            
            // Register cleanup event
            this.Closing += Window_Closing;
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
                // Store the selected path
                _selectedVaultPath = folderDialog.SelectedPath;
                
                // Update UI to show vault is now protected
                UpdateProtectionStatus(true);
                
                // Phase 1: Start vault monitoring
                StartVaultWatcher(_selectedVaultPath);
                
                // Show confirmation message
                MessageBox.Show($"Vault selected: {_selectedVaultPath}\n\nVault monitoring is now active.", 
                              "Vault Protected", 
                              MessageBoxButton.OK, 
                              MessageBoxImage.Information);
            }
        }

        /// <summary>
        /// Event handler for Settings button click
        /// Opens the comprehensive settings window
        /// </summary>
        /// <param name="sender">The button that was clicked</param>
        /// <param name="e">Event arguments</param>
        private void OpenSettings_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // Create and show the settings window
                var settingsWindow = new SettingsWindow();
                settingsWindow.Owner = this; // Set as child window
                settingsWindow.ShowDialog(); // Show as modal dialog
            }
            catch (Exception ex)
            {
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
        }
        
        /// <summary>
        /// Minimizes the window
        /// </summary>
        private void MinimizeWindow_Click(object sender, RoutedEventArgs e)
        {
            this.WindowState = WindowState.Minimized;
        }
        
        /// <summary>
        /// Closes the application
        /// </summary>
        private void CloseWindow_Click(object sender, RoutedEventArgs e)
        {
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

        /// <summary>
        /// Gets the currently selected vault path
        /// </summary>
        /// <returns>The path to the selected vault, or null if none selected</returns>
        public string? GetSelectedVaultPath()
        {
            return _selectedVaultPath;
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
        }
        
        #endregion
        
        /// <summary>
        /// Window closing event handler
        /// Performs cleanup before the window closes following safety guidelines
        /// </summary>
        /// <param name="sender">The window being closed</param>
        /// <param name="e">Cancel event arguments</param>
        private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            try
            {
                _logger?.LogEvent("Application shutting down", "MainWindow");
                
                // Phase 1 cleanup: Stop vault monitoring
                StopVaultWatcher();
                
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
