using System;
using System.IO;
using System.Windows;

namespace TaktisLiteDLP
{
    /// <summary>
    /// Enhanced authorization dialog providing granular control over process permissions.
    /// Addresses Issue #4 by providing "Allow Once", "Always Allow", and "Deny" options.
    /// </summary>
    public partial class AuthorizationDialog : Window
    {
        #region Public Properties
        
        /// <summary>
        /// Gets the authorization result chosen by the user
        /// </summary>
        public AuthorizationResult Result { get; private set; } = AuthorizationResult.Deny;
        
        /// <summary>
        /// Gets the process path that was authorized/denied
        /// </summary>
        public string ProcessPath { get; private set; } = string.Empty;
        
        /// <summary>
        /// Gets the process ID
        /// </summary>
        public uint ProcessId { get; private set; }
        
        /// <summary>
        /// Gets the activity type being authorized
        /// </summary>
        public string ActivityType { get; private set; } = string.Empty;
        
        #endregion
        
        #region Constructor
        
        public AuthorizationDialog()
        {
            InitializeComponent();
            this.Loaded += AuthorizationDialog_Loaded;
        }
        
        #endregion
        
        #region Public Methods
        
        /// <summary>
        /// Shows the authorization dialog for the specified process and activity
        /// </summary>
        /// <param name="processPath">Path to the process executable</param>
        /// <param name="processId">Process ID</param>
        /// <param name="activityType">Type of activity (clipboard, file access, etc.)</param>
        /// <param name="owner">Parent window</param>
        /// <returns>AuthorizationResult indicating user's choice</returns>
        public static AuthorizationResult ShowAuthorizationDialog(
            string processPath, 
            uint processId, 
            string activityType,
            Window owner = null)
        {
            var dialog = new AuthorizationDialog();
            
            // Set the owner if provided
            if (owner != null)
                dialog.Owner = owner;
                
            // Initialize dialog data
            dialog.SetProcessInfo(processPath, processId, activityType);
            
            // Show dialog and return result
            dialog.ShowDialog();
            return dialog.Result;
        }
        
        /// <summary>
        /// Sets the process information to display in the dialog
        /// </summary>
        /// <param name="processPath">Full path to the process executable</param>
        /// <param name="processId">Process ID</param>
        /// <param name="activityType">Type of activity being performed</param>
        public void SetProcessInfo(string processPath, uint processId, string activityType)
        {
            ProcessPath = processPath ?? string.Empty;
            ProcessId = processId;
            ActivityType = activityType ?? "Unknown Activity";
            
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
                ActivityTypeText.Text = FormatActivityType(activityType);
        }
        
        #endregion
        
        #region Event Handlers
        
        private void AuthorizationDialog_Loaded(object sender, RoutedEventArgs e)
        {
            // Focus on the Allow Once button as the safest default
            AllowOnceButton?.Focus();
        }
        
        /// <summary>
        /// Handles Always Allow button click
        /// </summary>
        private void AlwaysAllowButton_Click(object sender, RoutedEventArgs e)
        {
            // Show confirmation for permanent authorization
            var confirmResult = MessageBox.Show(
                $"This will permanently authorize '{Path.GetFileNameWithoutExtension(ProcessPath)}' " +
                "for all vault operations.\n\n" +
                "The application will no longer prompt you for this process.\n\n" +
                "Are you sure you want to continue?",
                "Permanent Authorization Confirmation",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question,
                MessageBoxResult.No);
                
            if (confirmResult == MessageBoxResult.Yes)
            {
                // Check if password verification is required
                if (SettingsManager.Instance.IsPasswordSet())
                {
                    string operationDescription = $"Permanent authorization for {Path.GetFileNameWithoutExtension(ProcessPath)}";
                    if (!PasswordPromptDialog.PromptForPassword(operationDescription, Path.GetFileNameWithoutExtension(ProcessPath), SettingsManager.Instance, this))
                    {
                        // Password verification failed - treat as Deny
                        Result = AuthorizationResult.Deny;
                        DialogResult = false;
                        Close();
                        return;
                    }
                }
                
                Result = AuthorizationResult.AlwaysAllow;
                
                // Add to permanent authorization list via SettingsManager
                SettingsManager.Instance.AddAuthorizedProcess(ProcessPath);
                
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
                string operationDescription = $"Single operation for {Path.GetFileNameWithoutExtension(ProcessPath)}";
                if (!PasswordPromptDialog.PromptForPassword(operationDescription, Path.GetFileNameWithoutExtension(ProcessPath), SettingsManager.Instance, this))
                {
                    // Password verification failed - treat as Deny
                    Result = AuthorizationResult.Deny;
                    DialogResult = false;
                    Close();
                    return;
                }
            }
            
            Result = AuthorizationResult.AllowOnce;
            DialogResult = true;
            Close();
        }
        
        /// <summary>
        /// Handles Deny button click
        /// </summary>
        private void DenyButton_Click(object sender, RoutedEventArgs e)
        {
            Result = AuthorizationResult.Deny;
            DialogResult = false;
            Close();
        }
        
        /// <summary>
        /// Handles Save as Authorized Process button click
        /// </summary>
        private void SaveAuthorizedButton_Click(object sender, RoutedEventArgs e)
        {
            // Show confirmation for saving as authorized process
            var confirmResult = MessageBox.Show(
                $"This will trust '{Path.GetFileNameWithoutExtension(ProcessPath)}' permanently:\n\n" +
                "• Add to authorized process list (no more prompts)\n" +
                "• Add to monitoring blacklists (smarter detection)\n" +
                "• Allow all future vault operations\n\n" +
                "This is the recommended option for legitimate applications.\n\n" +
                "Are you sure you want to continue?",
                "Save as Authorized Process",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question,
                MessageBoxResult.Yes);
                
            if (confirmResult == MessageBoxResult.Yes)
            {
                // Check if password verification is required
                if (SettingsManager.Instance.IsPasswordSet())
                {
                    string operationDescription = $"Save {Path.GetFileNameWithoutExtension(ProcessPath)} as permanently authorized";
                    if (!PasswordPromptDialog.PromptForPassword(operationDescription, Path.GetFileNameWithoutExtension(ProcessPath), SettingsManager.Instance, this))
                    {
                        // Password verification failed - treat as Deny
                        Result = AuthorizationResult.Deny;
                        DialogResult = false;
                        Close();
                        return;
                    }
                }
                
                Result = AuthorizationResult.SaveAsAuthorized;
                
                // Determine violation type from activity type for intelligent list management
                string violationType = ActivityType?.ToLowerInvariant() switch
                {
                    var activity when activity.Contains("clipboard") => "clipboard",
                    var activity when activity.Contains("file") => "file",
                    _ => "all" // Default to adding to all lists
                };
                
                // Save process as authorized via SettingsManager with intelligent list management
                SettingsManager.Instance.SaveProcessAsAuthorized(ProcessPath, violationType);
                
                DialogResult = true;
                Close();
            }
        }
        
        #endregion
        
        #region Private Helper Methods
        
        /// <summary>
        /// Formats the activity type for display
        /// </summary>
        /// <param name="activityType">Raw activity type</param>
        /// <returns>Formatted activity description</returns>
        private string FormatActivityType(string activityType)
        {
            return activityType?.ToLowerInvariant() switch
            {
                "clipboard" => "Vault Data Copy Operation",
                "fileaccess" => "Vault File Access Operation", 
                "workingdirvault" => "Working in Vault Directory",
                "copy" => "File Copy Operation",
                "move" => "File Move Operation", 
                "delete" => "File Delete Operation",
                "print" => "Print Operation",
                "upload" => "File Upload Operation",
                var activity when activity.Contains("text copy") => "Text Copy Operation",
                var activity when activity.Contains("file copy") => "File Copy Operation", 
                var activity when activity.Contains("image copy") => "Image Copy Operation",
                var activity when activity.Contains("data copy") => "Data Copy Operation",
                _ => $"{activityType}"
            };
        }
        
        #endregion
    }
    
    #region Enums
    
    /// <summary>
    /// Represents the user's authorization decision
    /// </summary>
    public enum AuthorizationResult
    {
        /// <summary>
        /// Deny the operation and continue monitoring
        /// </summary>
        Deny = 0,
        
        /// <summary>
        /// Allow this specific operation only
        /// </summary>
        AllowOnce = 1,
        
        /// <summary>
        /// Permanently authorize this process for all operations
        /// </summary>
        AlwaysAllow = 2,
        
        /// <summary>
        /// Save process as authorized and add to monitoring lists
        /// </summary>
        SaveAsAuthorized = 3
    }
    
    #endregion
}
