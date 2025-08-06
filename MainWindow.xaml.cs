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

        /// <summary>
        /// Constructor - initializes the main window
        /// </summary>
        public MainWindow()
        {
            InitializeComponent();
            
            // Set initial state
            UpdateProtectionStatus(false);
            
            // Ensure window is centered on screen
            this.WindowStartupLocation = WindowStartupLocation.CenterScreen;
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
                
                // Show confirmation message
                MessageBox.Show($"Vault selected: {_selectedVaultPath}", 
                              "Vault Selected", 
                              MessageBoxButton.OK, 
                              MessageBoxImage.Information);
                
                // TODO: Initialize VaultWatcher here in Phase 1
                // StartVaultWatcher(_selectedVaultPath);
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
        /// Gets the currently selected vault path
        /// </summary>
        /// <returns>The path to the selected vault, or null if none selected</returns>
        public string? GetSelectedVaultPath()
        {
            return _selectedVaultPath;
        }

        /// <summary>
        /// Window closing event handler
        /// Performs cleanup before the window closes
        /// </summary>
        /// <param name="sender">The window being closed</param>
        /// <param name="e">Cancel event arguments</param>
        private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            // TODO: Add cleanup code here
            // For example: stop vault watcher, dispose resources, etc.
        }
    }
}
