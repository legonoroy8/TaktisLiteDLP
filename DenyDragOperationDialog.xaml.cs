using System;
using System.Windows;

namespace TaktisLiteDLP
{
    /// <summary>
    /// Dialog for authorizing drag and drop operations from protected folders.
    /// Provides Authorize and Deny options with password verification integration.
    /// </summary>
    public partial class DenyDragOperationDialog : Window
    {
        #region Public Properties
        
        /// <summary>
        /// Gets the authorization result chosen by the user
        /// </summary>
        public DragAuthorizationResult Result { get; private set; } = DragAuthorizationResult.Deny;
        
        /// <summary>
        /// Gets the source path that attempted the drag operation
        /// </summary>
        public string SourcePath { get; private set; } = string.Empty;
        
        #endregion
        
        #region Constructor
        
        public DenyDragOperationDialog()
        {
            InitializeComponent();
            this.Loaded += DenyDragOperationDialog_Loaded;
        }
        
        #endregion
        
        #region Public Methods
        
        /// <summary>
        /// Shows the drag operation authorization dialog for the specified source path
        /// </summary>
        /// <param name="sourcePath">Path where the drag operation was initiated from</param>
        /// <param name="owner">Parent window</param>
        /// <returns>DragAuthorizationResult indicating user's choice</returns>
        public static DragAuthorizationResult ShowDragAuthorizationDialog(
            string sourcePath, 
            Window owner = null)
        {
            var dialog = new DenyDragOperationDialog();
            
            // Set the owner if provided
            if (owner != null)
                dialog.Owner = owner;
                
            // Initialize dialog data
            dialog.SetSourceInfo(sourcePath);
            
            // Show dialog and return result
            dialog.ShowDialog();
            return dialog.Result;
        }
        
        /// <summary>
        /// Sets the source path information to display in the dialog
        /// </summary>
        /// <param name="sourcePath">Path where drag operation originated</param>
        public void SetSourceInfo(string sourcePath)
        {
            SourcePath = sourcePath ?? "Unknown Path";
            
            // Update UI elements
            if (SourcePathText != null)
            {
                SourcePathText.Text = SourcePath;
            }
        }
        
        #endregion
        
        #region Event Handlers
        
        private void DenyDragOperationDialog_Loaded(object sender, RoutedEventArgs e)
        {
            // Focus on the Deny button as the safer default
            DenyButton?.Focus();
        }
        
        /// <summary>
        /// Handles Authorize button click - requires password verification
        /// </summary>
        private void AuthorizeButton_Click(object sender, RoutedEventArgs e)
        {
            // Check if password verification is required
            if (SettingsManager.Instance.IsPasswordSet())
            {
                string operationDescription = $"Drag operation authorization from protected folder";
                if (!PasswordPromptDialog.PromptForPassword(operationDescription, "Drag Operation", SettingsManager.Instance, this))
                {
                    // Password verification failed - treat as Deny
                    Result = DragAuthorizationResult.Deny;
                    DialogResult = false;
                    Close();
                    return;
                }
            }
            
            // Password verification successful - authorize the drag operation
            Result = DragAuthorizationResult.Authorize;
            DialogResult = true;
            
            // Show success message to user
            MessageBox.Show(
                "Drag operation authorized successfully!\n\n" +
                "You may now retry your drag and drop operation. Drag operations will be allowed for the next 20 seconds.",
                "Drag Operation Authorization Granted",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
                
            Close();
        }
        
        /// <summary>
        /// Handles Deny button click
        /// </summary>
        private void DenyButton_Click(object sender, RoutedEventArgs e)
        {
            Result = DragAuthorizationResult.Deny;
            DialogResult = false;
            Close();
        }
        
        #endregion
    }
    
    #region Enums
    
    /// <summary>
    /// Represents the user's drag operation authorization decision
    /// </summary>
    public enum DragAuthorizationResult
    {
        /// <summary>
        /// Deny the drag operation and continue monitoring
        /// </summary>
        Deny = 0,
        
        /// <summary>
        /// Authorize this drag operation (requires password verification)
        /// </summary>
        Authorize = 1
    }
    
    #endregion
}
