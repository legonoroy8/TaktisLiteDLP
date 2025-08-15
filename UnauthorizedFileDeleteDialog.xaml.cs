using System;
using System.IO;
using System.Windows;

namespace TaktisLiteDLP
{
    /// <summary>
    /// Interaction logic for UnauthorizedFileDeleteDialog.xaml
    /// File deletion authorization dialog with two options: Authorize or Deny
    /// </summary>
    public partial class UnauthorizedFileDeleteDialog : Window
    {
        /// <summary>
        /// The result of the user's decision
        /// </summary>
        public FileDeleteAuthorizationResult DialogResult { get; private set; } = FileDeleteAuthorizationResult.Deny;

        /// <summary>
        /// File information for display
        /// </summary>
        private readonly string _filePath;
        private readonly string _processName;
        private readonly string _deleteType;

        /// <summary>
        /// Constructor for file deletion authorization dialog
        /// </summary>
        /// <param name="filePath">Path of the file being deleted</param>
        /// <param name="processName">Name of the process attempting deletion</param>
        /// <param name="deleteType">Type of deletion (e.g., "Recycle Bin", "Permanent Delete")</param>
        public UnauthorizedFileDeleteDialog(string filePath, string processName, string deleteType)
        {
            InitializeComponent();
            
            _filePath = filePath ?? "Unknown";
            _processName = processName ?? "Unknown Process";
            _deleteType = deleteType ?? "Unknown";
            
            InitializeDialog();
        }

        /// <summary>
        /// Initialize the dialog with file information
        /// </summary>
        private void InitializeDialog()
        {
            try
            {
                // Set file name
                FileNameText.Text = Path.GetFileName(_filePath);
                
                // Set file path
                FilePathText.Text = _filePath;
                
                // Set file size
                if (File.Exists(_filePath))
                {
                    var fileInfo = new FileInfo(_filePath);
                    FileSizeText.Text = FormatFileSize(fileInfo.Length);
                }
                else
                {
                    FileSizeText.Text = "File not found";
                }
                
                // Set process name
                ProcessNameText.Text = _processName;
                
                // Set delete type
                DeleteTypeText.Text = _deleteType;
            }
            catch (Exception ex)
            {
                // Handle any errors in initialization
                FileNameText.Text = Path.GetFileName(_filePath) ?? "Unknown";
                FilePathText.Text = _filePath;
                FileSizeText.Text = "Unknown";
                ProcessNameText.Text = _processName;
                DeleteTypeText.Text = _deleteType;
            }
        }

        /// <summary>
        /// Format file size for display
        /// </summary>
        /// <param name="bytes">Size in bytes</param>
        /// <returns>Formatted size string</returns>
        private string FormatFileSize(long bytes)
        {
            if (bytes >= 1073741824) // GB
                return $"{bytes / 1073741824.0:F2} GB";
            else if (bytes >= 1048576) // MB
                return $"{bytes / 1048576.0:F2} MB";
            else if (bytes >= 1024) // KB
                return $"{bytes / 1024.0:F2} KB";
            else
                return $"{bytes} bytes";
        }

        /// <summary>
        /// Handle Authorize button click
        /// Shows password prompt dialog if password is set
        /// </summary>
        private void AuthorizeButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var settingsManager = SettingsManager.Instance;
                
                // Check if password verification is required
                if (settingsManager.IsPasswordSet())
                {
                    string operationDescription = $"Authorize deletion of file: {Path.GetFileName(_filePath)}";
                    if (PasswordPromptDialog.PromptForPassword(operationDescription, _processName, settingsManager, this))
                    {
                        // Password verification succeeded
                        DialogResult = FileDeleteAuthorizationResult.Authorize;
                        this.Close();
                    }
                    else
                    {
                        // Password verification failed - treat as deny
                        DialogResult = FileDeleteAuthorizationResult.Deny;
                        this.Close();
                    }
                }
                else
                {
                    // No password set - allow authorization
                    DialogResult = FileDeleteAuthorizationResult.Authorize;
                    this.Close();
                }
            }
            catch (Exception ex)
            {
                // Handle any errors during authorization
                MessageBox.Show($"Error during authorization: {ex.Message}", 
                              "Authorization Error", 
                              MessageBoxButton.OK, 
                              MessageBoxImage.Error);
                
                // Default to deny on error for security
                DialogResult = FileDeleteAuthorizationResult.Deny;
                this.Close();
            }
        }

        /// <summary>
        /// Handle Deny button click
        /// </summary>
        private void DenyButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = FileDeleteAuthorizationResult.Deny;
            this.Close();
        }

        /// <summary>
        /// Static method to show the file deletion authorization dialog
        /// </summary>
        /// <param name="filePath">Path of the file being deleted</param>
        /// <param name="processName">Name of the process attempting deletion</param>
        /// <param name="deleteType">Type of deletion</param>
        /// <param name="owner">Owner window</param>
        /// <returns>Authorization result</returns>
        public static FileDeleteAuthorizationResult ShowAuthorizationDialog(
            string filePath, 
            string processName, 
            string deleteType, 
            Window owner = null)
        {
            try
            {
                var dialog = new UnauthorizedFileDeleteDialog(filePath, processName, deleteType);
                
                if (owner != null)
                {
                    dialog.Owner = owner;
                }
                
                dialog.ShowDialog();
                return dialog.DialogResult;
            }
            catch (Exception)
            {
                // Return deny on any error for security
                return FileDeleteAuthorizationResult.Deny;
            }
        }

        /// <summary>
        /// Handle window loaded event
        /// </summary>
        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            // Center the dialog on screen or owner
            if (Owner != null)
            {
                WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            else
            {
                WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }
        }

        /// <summary>
        /// Handle Escape key to close dialog with Deny result
        /// </summary>
        protected override void OnKeyDown(System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Escape)
            {
                DialogResult = FileDeleteAuthorizationResult.Deny;
                this.Close();
                e.Handled = true;
            }
            
            base.OnKeyDown(e);
        }
    }

    /// <summary>
    /// Result of file deletion authorization dialog
    /// </summary>
    public enum FileDeleteAuthorizationResult
    {
        /// <summary>
        /// User authorized the deletion (with password if required)
        /// </summary>
        Authorize,
        
        /// <summary>
        /// User denied the deletion
        /// </summary>
        Deny
    }
}
