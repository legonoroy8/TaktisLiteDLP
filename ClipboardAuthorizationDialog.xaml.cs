using System;
using System.IO;
using System.Windows;

namespace TaktisLiteDLP
{
    /// <summary>
    /// Clipboard-specific authorization dialog providing granular control over clipboard access permissions.
    /// Specialized dialog for clipboard operations with clipboard-specific messaging and options.
    /// </summary>
    public partial class ClipboardAuthorizationDialog : Window
    {
        #region Public Properties
        
        /// <summary>
        /// Gets the clipboard authorization result chosen by the user
        /// </summary>
        public ClipboardAuthorizationResult Result { get; private set; } = ClipboardAuthorizationResult.Deny;
        
        /// <summary>
        /// Gets the process path that was authorized/denied
        /// </summary>
        public string ProcessPath { get; private set; } = string.Empty;
        
        /// <summary>
        /// Gets the process ID
        /// </summary>
        public uint ProcessId { get; private set; }
        
        /// <summary>
        /// Gets the clipboard operation type being authorized
        /// </summary>
        public string OperationType { get; private set; } = string.Empty;
        
        #endregion
        
        #region Constructor
        
        public ClipboardAuthorizationDialog()
        {
            InitializeComponent();
            this.Loaded += ClipboardAuthorizationDialog_Loaded;
        }
        
        #endregion
        
        #region Public Methods
        
        /// <summary>
        /// Shows the clipboard authorization dialog for the specified process and operation
        /// </summary>
        /// <param name="processPath">Path to the process executable</param>
        /// <param name="processId">Process ID</param>
        /// <param name="operationType">Type of clipboard operation (copy, paste, etc.)</param>
        /// <param name="owner">Parent window</param>
        /// <returns>ClipboardAuthorizationResult indicating user's choice</returns>
        public static ClipboardAuthorizationResult ShowClipboardAuthorizationDialog(
            string processPath, 
            uint processId, 
            string operationType,
            Window owner = null)
        {
            var dialog = new ClipboardAuthorizationDialog();
            
            // Set the owner if provided
            if (owner != null)
                dialog.Owner = owner;
                
            // Initialize dialog data
            dialog.SetProcessInfo(processPath, processId, operationType);
            
            // Show dialog and return result
            dialog.ShowDialog();
            return dialog.Result;
        }
        
        /// <summary>
        /// Sets the process information to display in the dialog
        /// </summary>
        /// <param name="processPath">Full path to the process executable</param>
        /// <param name="processId">Process ID</param>
        /// <param name="operationType">Type of clipboard operation being performed</param>
        public void SetProcessInfo(string processPath, uint processId, string operationType)
        {
            ProcessPath = processPath ?? string.Empty;
            ProcessId = processId;
            OperationType = operationType ?? "Unknown Clipboard Operation";
            
            // Update UI elements
            if (ProcessNameText != null)
            {
                string displayName = !string.IsNullOrEmpty(processPath) 
                    ? Path.GetFileNameWithoutExtension(processPath)
                    : "Unknown Process";
                ProcessNameText.Text = displayName;
            }
            
            if (ProcessIdText != null)
                ProcessIdText.Text = processId.ToString();
                
            if (ActivityTypeText != null)
                ActivityTypeText.Text = FormatClipboardOperationType(operationType);
        }
        
        #endregion
        
        #region Event Handlers
        
        private void ClipboardAuthorizationDialog_Loaded(object sender, RoutedEventArgs e)
        {
            // Focus on the Allow Once button as the safest default for clipboard operations
            AllowOnceButton?.Focus();
        }
        
        /// <summary>
        /// Handles Allow Temporarily button click
        /// </summary>
        private void AllowTemporarilyButton_Click(object sender, RoutedEventArgs e)
        {
            var duration = SettingsManager.Instance.CurrentSettings.TemporaryClipboardAuthorizationDurationMinutes;
            
            var confirmResult = MessageBox.Show(
                $"This will allow '{Path.GetFileNameWithoutExtension(ProcessPath)}' " +
                $"to freely copy content from all protected files for {duration} minutes.\n\n" +
                "During this time, the process can copy any vault content without further prompts.\n\n" +
                "Continue?",
                "Temporary Clipboard Authorization",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question,
                MessageBoxResult.Yes);
                
            if (confirmResult == MessageBoxResult.Yes)
            {
                // Check if password verification is required
                if (SettingsManager.Instance.IsPasswordSet())
                {
                    string operationDescription = $"Temporary clipboard authorization for {Path.GetFileNameWithoutExtension(ProcessPath)} ({duration} minutes)";
                    if (!PasswordPromptDialog.PromptForPassword(operationDescription, Path.GetFileNameWithoutExtension(ProcessPath), SettingsManager.Instance, this))
                    {
                        // Password verification failed - treat as Deny
                        Result = ClipboardAuthorizationResult.Deny;
                        DialogResult = false;
                        Close();
                        return;
                    }
                }
                
                Result = ClipboardAuthorizationResult.AllowTemporarily;
                DialogResult = true;
                Close();
            }
        }
        
        /// <summary>
        /// Handles Allow Once button click
        /// </summary>
        private void AllowOnceButton_Click(object sender, RoutedEventArgs e)
        {
            // Check if password verification is required
            if (SettingsManager.Instance.IsPasswordSet())
            {
                string operationDescription = $"Single clipboard operation for {Path.GetFileNameWithoutExtension(ProcessPath)}";
                if (!PasswordPromptDialog.PromptForPassword(operationDescription, Path.GetFileNameWithoutExtension(ProcessPath), SettingsManager.Instance, this))
                {
                    // Password verification failed - treat as Deny
                    Result = ClipboardAuthorizationResult.Deny;
                    DialogResult = false;
                    Close();
                    return;
                }
            }
            
            Result = ClipboardAuthorizationResult.AllowOnce;
            DialogResult = true;
            Close();
        }
        
        /// <summary>
        /// Handles Deny button click
        /// </summary>
        private void DenyButton_Click(object sender, RoutedEventArgs e)
        {
            Result = ClipboardAuthorizationResult.Deny;
            DialogResult = false;
            Close();
        }
        
        
        #endregion
        
        #region Private Helper Methods
        
        /// <summary>
        /// Formats the clipboard operation type for display
        /// </summary>
        /// <param name="operationType">Raw operation type</param>
        /// <returns>Formatted clipboard operation description</returns>
        private string FormatClipboardOperationType(string operationType)
        {
            return operationType?.ToLowerInvariant() switch
            {
                "clipboard" => "Clipboard Access Operation",
                "clipboardcopy" => "Clipboard Copy Operation", 
                "clipboardpaste" => "Clipboard Paste Operation",
                "textcopy" => "Text Copy to Clipboard",
                "filecopy" => "File Copy to Clipboard", 
                "imagecopy" => "Image Copy to Clipboard",
                "datacopy" => "Data Copy to Clipboard",
                "clipboardread" => "Clipboard Read Operation",
                "clipboardwrite" => "Clipboard Write Operation",
                var operation when operation.Contains("text copy") => "Text Copy to Clipboard",
                var operation when operation.Contains("file copy") => "File Copy to Clipboard", 
                var operation when operation.Contains("image copy") => "Image Copy to Clipboard",
                var operation when operation.Contains("data copy") => "Data Copy to Clipboard",
                var operation when operation.Contains("clipboard") => "Clipboard Access Operation",
                _ => $"Clipboard {operationType}"
            };
        }
        
        #endregion
    }
    
    #region Enums
    
    /// <summary>
    /// Represents the user's clipboard authorization decision
    /// </summary>
    public enum ClipboardAuthorizationResult
    {
        /// <summary>
        /// Deny the clipboard operation and clear clipboard immediately
        /// </summary>
        Deny = 0,
        
        /// <summary>
        /// Allow this specific clipboard operation only (clear after one paste)
        /// </summary>
        AllowOnce = 1,
        
        /// <summary>
        /// Allow temporary clipboard access for the configured duration
        /// </summary>
        AllowTemporarily = 2
    }
    
    #endregion
}
