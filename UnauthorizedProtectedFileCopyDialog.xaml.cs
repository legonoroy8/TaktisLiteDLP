using System;
using System.IO;
using System.Windows;

namespace TaktisLiteDLP
{
    /// <summary>
    /// Result options for the unauthorized protected file copy dialog
    /// </summary>
    public enum UnauthorizedFileCopyResult
    {
        Delete,
        Ignore
    }

    /// <summary>
    /// Interaction logic for UnauthorizedProtectedFileCopyDialog.xaml
    /// Dialog for handling unauthorized copies of protected files found outside the vault
    /// </summary>
    public partial class UnauthorizedProtectedFileCopyDialog : Window
    {
        private string _filePath;
        private UnauthorizedFileCopyResult _result = UnauthorizedFileCopyResult.Delete; // Default to delete for security

        /// <summary>
        /// Private constructor - use ShowDialog static method
        /// </summary>
        /// <param name="filePath">Path to the unauthorized file copy</param>
        private UnauthorizedProtectedFileCopyDialog(string filePath)
        {
            InitializeComponent();
            _filePath = filePath;
            InitializeDialog();
        }

        /// <summary>
        /// Shows the unauthorized protected file copy dialog
        /// </summary>
        /// <param name="filePath">Complete path to the unauthorized file copy</param>
        /// <param name="owner">Owner window for modal display</param>
        /// <returns>User's decision (Delete or Ignore)</returns>
        public static UnauthorizedFileCopyResult ShowDialog(string filePath, Window? owner = null)
        {
            var dialog = new UnauthorizedProtectedFileCopyDialog(filePath);
            
            if (owner != null)
            {
                dialog.Owner = owner;
            }
            
            dialog.ShowDialog();
            return dialog._result;
        }

        /// <summary>
        /// Initializes the dialog with file information
        /// </summary>
        private void InitializeDialog()
        {
            try
            {
                // Set window title with file name for clarity
                string fileName = Path.GetFileName(_filePath) ?? "Unknown File";
                this.Title = $"Unauthorized File Copy: {fileName}";
                
                // Set file path with proper truncation if too long
                FilePathText.Text = TruncateFilePath(_filePath, 80);
                FilePathText.ToolTip = _filePath; // Full path in tooltip

                // Get and display file information
                if (File.Exists(_filePath))
                {
                    var fileInfo = new FileInfo(_filePath);
                    
                    // Format file size
                    string sizeText = FormatFileSize(fileInfo.Length);
                    FileSizeText.Text = sizeText;
                    
                    // Format modification date
                    FileModifiedText.Text = fileInfo.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss");
                }
                else
                {
                    FileSizeText.Text = "Unknown";
                    FileModifiedText.Text = "File not found";
                    
                    // Show warning if file doesn't exist
                    MessageBox.Show(
                        $"Warning: The file no longer exists at the specified location:\n\n{_filePath}\n\n" +
                        "The file may have been moved or deleted since detection.",
                        "File Not Found",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }

                // Focus on the Delete button by default (safer option)
                DeleteButton.Focus();
            }
            catch (Exception ex)
            {
                FileSizeText.Text = "Error reading file info";
                FileModifiedText.Text = ex.Message;
                
                // Log error but don't crash dialog
                System.Diagnostics.Debug.WriteLine($"Error initializing UnauthorizedProtectedFileCopyDialog: {ex.Message}");
            }
        }

        /// <summary>
        /// Formats file size in human-readable format
        /// </summary>
        /// <param name="bytes">File size in bytes</param>
        /// <returns>Formatted size string</returns>
        private string FormatFileSize(long bytes)
        {
            string[] suffixes = { "B", "KB", "MB", "GB", "TB" };
            int counter = 0;
            double number = bytes;
            
            while (Math.Round(number / 1024) >= 1)
            {
                number = number / 1024;
                counter++;
            }
            
            return string.Format("{0:n1} {1}", number, suffixes[counter]);
        }

        /// <summary>
        /// Truncates file path for display while keeping it readable
        /// </summary>
        /// <param name="filePath">Full file path</param>
        /// <param name="maxLength">Maximum display length</param>
        /// <returns>Truncated path with ellipsis if needed</returns>
        private string TruncateFilePath(string filePath, int maxLength)
        {
            if (string.IsNullOrEmpty(filePath) || filePath.Length <= maxLength)
                return filePath;

            try
            {
                // Try to keep the filename and show partial path
                string fileName = Path.GetFileName(filePath);
                string directory = Path.GetDirectoryName(filePath) ?? string.Empty;
                
                // If filename alone is too long, truncate it
                if (fileName.Length > maxLength - 10)
                {
                    return "..." + fileName.Substring(fileName.Length - (maxLength - 6));
                }
                
                // Calculate space available for directory
                int availableSpace = maxLength - fileName.Length - 4; // 4 for "...\\"
                
                if (directory.Length <= availableSpace)
                {
                    return filePath; // Full path fits
                }
                
                // Truncate directory part
                string truncatedDir = "..." + directory.Substring(directory.Length - availableSpace);
                return Path.Combine(truncatedDir, fileName);
            }
            catch
            {
                // Fallback to simple truncation
                return filePath.Length > maxLength ? "..." + filePath.Substring(filePath.Length - (maxLength - 3)) : filePath;
            }
        }

        /// <summary>
        /// Handle Delete button click
        /// User chooses to delete the unauthorized file copy
        /// </summary>
        /// <param name="sender">Delete button</param>
        /// <param name="e">Event arguments</param>
        private void DeleteButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // Show confirmation dialog for destructive action
                var confirmResult = MessageBox.Show(
                    $"Are you sure you want to delete this file?\n\n{_filePath}\n\nThis action cannot be undone.",
                    "Confirm File Deletion",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning,
                    MessageBoxResult.No); // Default to No for safety
                
                if (confirmResult == MessageBoxResult.Yes)
                {
                    _result = UnauthorizedFileCopyResult.Delete;
                    this.DialogResult = true;
                    this.Close();
                }
                // If No, stay on dialog - don't close
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    $"Error processing delete request: {ex.Message}",
                    "Error",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// Handle Ignore button click
        /// User chooses to ignore (authorize) the file copy at this location
        /// </summary>
        /// <param name="sender">Ignore button</param>
        /// <param name="e">Event arguments</param>
        private void IgnoreButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // Show confirmation dialog for authorization
                var confirmResult = MessageBox.Show(
                    $"Authorize this file copy location?\n\n{_filePath}\n\n" +
                    "This will allow this specific file to remain outside the vault without future alerts.",
                    "Confirm File Authorization",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question,
                    MessageBoxResult.Yes); // Default to Yes since user clicked ignore
                
                if (confirmResult == MessageBoxResult.Yes)
                {
                    _result = UnauthorizedFileCopyResult.Ignore;
                    this.DialogResult = true;
                    this.Close();
                }
                // If No, stay on dialog - don't close
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    $"Error processing authorization request: {ex.Message}",
                    "Error",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// Handle window closing - default to delete for security
        /// </summary>
        /// <param name="e">Cancel event arguments</param>
        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            // If dialog is being closed without explicit user action, default to delete
            if (this.DialogResult != true)
            {
                _result = UnauthorizedFileCopyResult.Delete;
            }
            
            base.OnClosing(e);
        }
    }
}
