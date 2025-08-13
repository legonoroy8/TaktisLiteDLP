using System;
using System.IO;
using System.Windows;
using System.Windows.Input;

namespace TaktisLiteDLP
{
    /// <summary>
    /// Result of the unauthorized file move dialog
    /// </summary>
    public enum UnauthorizedFileMoveResult
    {
        Deny,
        Authorize
    }

    /// <summary>
    /// Interaction logic for UnauthorizedFileMoveDialog.xaml
    /// Dialog for handling unauthorized file move operations
    /// </summary>
    public partial class UnauthorizedFileMoveDialog : Window
    {
        /// <summary>
        /// Result of the dialog interaction
        /// </summary>
        public UnauthorizedFileMoveResult Result { get; private set; } = UnauthorizedFileMoveResult.Deny;

        /// <summary>
        /// Source file path being moved
        /// </summary>
        public string SourceFilePath { get; private set; }

        /// <summary>
        /// Destination path where file is being moved
        /// </summary>
        public string DestinationPath { get; private set; }

        /// <summary>
        /// Process responsible for the move operation
        /// </summary>
        public string ProcessName { get; private set; }

        /// <summary>
        /// File size in bytes
        /// </summary>
        public long FileSize { get; private set; }

        /// <summary>
        /// Constructor for UnauthorizedFileMoveDialog
        /// </summary>
        /// <param name="sourceFilePath">Source file path</param>
        /// <param name="destinationPath">Destination path</param>
        /// <param name="processName">Process name</param>
        /// <param name="fileSize">File size in bytes</param>
        public UnauthorizedFileMoveDialog(string sourceFilePath, string destinationPath, string processName, long fileSize)
        {
            InitializeComponent();
            
            SourceFilePath = sourceFilePath;
            DestinationPath = destinationPath;
            ProcessName = processName;
            FileSize = fileSize;

            // Set the dialog information
            SourceFileText.Text = sourceFilePath;
            DestinationText.Text = destinationPath;
            ProcessNameText.Text = processName;
            FileSizeText.Text = FormatFileSize(fileSize);

            // Focus on Deny button by default for security
            Loaded += (s, e) => DenyButton.Focus();
        }

        /// <summary>
        /// Static method to show the unauthorized file move dialog
        /// </summary>
        /// <param name="sourceFilePath">Source file path</param>
        /// <param name="destinationPath">Destination path</param>
        /// <param name="processName">Process name</param>
        /// <param name="fileSize">File size in bytes</param>
        /// <param name="owner">Owner window</param>
        /// <returns>Dialog result</returns>
        public static UnauthorizedFileMoveResult ShowDialog(string sourceFilePath, string destinationPath, 
            string processName, long fileSize, Window owner = null)
        {
            var dialog = new UnauthorizedFileMoveDialog(sourceFilePath, destinationPath, processName, fileSize);
            
            if (owner != null)
            {
                dialog.Owner = owner;
            }

            dialog.ShowDialog();
            return dialog.Result;
        }

        /// <summary>
        /// Handle window dragging
        /// </summary>
        private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed)
                this.DragMove();
        }

        /// <summary>
        /// Handle Authorize button click
        /// </summary>
        private void AuthorizeButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // Check if password is required and verify it
                if (SettingsManager.Instance.CurrentSettings != null && !string.IsNullOrEmpty(SettingsManager.Instance.CurrentSettings.PasswordHash))
                {
                    // Password is set, prompt for verification
                    bool passwordVerified = PasswordPromptDialog.PromptForPassword(
                        $"Authorize file move operation from vault",
                        ProcessName,
                        SettingsManager.Instance,
                        this);

                    if (!passwordVerified)
                    {
                        // Password verification failed or cancelled
                        Result = UnauthorizedFileMoveResult.Deny;
                        this.Close();
                        return;
                    }
                }

                // Password verified or no password set, authorize the operation
                Result = UnauthorizedFileMoveResult.Authorize;
                this.Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error during authorization: {ex.Message}", "Authorization Error", 
                    MessageBoxButton.OK, MessageBoxImage.Error);
                Result = UnauthorizedFileMoveResult.Deny;
                this.Close();
            }
        }

        /// <summary>
        /// Handle Deny button click
        /// </summary>
        private void DenyButton_Click(object sender, RoutedEventArgs e)
        {
            Result = UnauthorizedFileMoveResult.Deny;
            this.Close();
        }

        /// <summary>
        /// Handle key down events
        /// </summary>
        private void Window_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                Result = UnauthorizedFileMoveResult.Deny;
                this.Close();
            }
        }

        /// <summary>
        /// Format file size to human readable string
        /// </summary>
        /// <param name="bytes">File size in bytes</param>
        /// <returns>Formatted file size string</returns>
        private string FormatFileSize(long bytes)
        {
            string[] sizes = { "B", "KB", "MB", "GB", "TB" };
            double len = bytes;
            int order = 0;
            while (len >= 1024 && order < sizes.Length - 1)
            {
                order++;
                len = len / 1024;
            }
            return $"{len:0.##} {sizes[order]}";
        }
    }
}
