using System;
using System.IO;
using System.Windows;

namespace TaktisLiteDLP
{
    /// <summary>
    /// Dialog for authorizing file upload attempts from browsers.
    /// Provides Authorize and Deny options with password verification integration.
    /// </summary>
    public partial class UnauthorizedFileUploadDialog : Window
    {
        #region Public Properties
        
        /// <summary>
        /// Gets the authorization result chosen by the user
        /// </summary>
        public UploadAuthorizationResult Result { get; private set; } = UploadAuthorizationResult.Deny;
        
        /// <summary>
        /// Gets the browser name that attempted the upload
        /// </summary>
        public string BrowserName { get; private set; } = string.Empty;
        
        #endregion
        
        #region Constructor
        
        public UnauthorizedFileUploadDialog()
        {
            InitializeComponent();
            this.Loaded += UnauthorizedFileUploadDialog_Loaded;
        }
        
        #endregion
        
        #region Public Methods
        
        /// <summary>
        /// Shows the file upload authorization dialog for the specified browser
        /// </summary>
        /// <param name="browserName">Name of the browser attempting the upload</param>
        /// <param name="owner">Parent window</param>
        /// <returns>UploadAuthorizationResult indicating user's choice</returns>
        public static UploadAuthorizationResult ShowUploadAuthorizationDialog(
            string browserName, 
            Window owner = null)
        {
            var dialog = new UnauthorizedFileUploadDialog();
            
            // Set the owner if provided
            if (owner != null)
                dialog.Owner = owner;
                
            // Initialize dialog data
            dialog.SetBrowserInfo(browserName);
            
            // Show dialog and return result
            dialog.ShowDialog();
            return dialog.Result;
        }
        
        /// <summary>
        /// Sets the browser information to display in the dialog
        /// </summary>
        /// <param name="browserName">Name of the browser attempting upload</param>
        public void SetBrowserInfo(string browserName)
        {
            BrowserName = browserName ?? "Unknown Browser";
            
            // Update UI elements
            if (BrowserNameText != null)
            {
                BrowserNameText.Text = FormatBrowserName(BrowserName);
            }
        }
        
        #endregion
        
        #region Event Handlers
        
        private void UnauthorizedFileUploadDialog_Loaded(object sender, RoutedEventArgs e)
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
                string operationDescription = $"File upload authorization for {FormatBrowserName(BrowserName)}";
                if (!PasswordPromptDialog.PromptForPassword(operationDescription, FormatBrowserName(BrowserName), SettingsManager.Instance, this))
                {
                    // Password verification failed - treat as Deny
                    Result = UploadAuthorizationResult.Deny;
                    DialogResult = false;
                    Close();
                    return;
                }
            }
            
            // Password verification successful - authorize the upload
            Result = UploadAuthorizationResult.Authorize;
            DialogResult = true;
            
            // Show success message to user
            MessageBox.Show(
                "Upload authorized successfully!\n\n" +
                "You may now retry your upload attempt. Uploads from this browser will be allowed for the next 20 seconds.",
                "Upload Authorization Granted",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
                
            Close();
        }
        
        /// <summary>
        /// Handles Deny button click
        /// </summary>
        private void DenyButton_Click(object sender, RoutedEventArgs e)
        {
            Result = UploadAuthorizationResult.Deny;
            DialogResult = false;
            Close();
        }
        
        #endregion
        
        #region Private Helper Methods
        
        /// <summary>
        /// Formats the browser name for display
        /// </summary>
        /// <param name="browserName">Raw browser name</param>
        /// <returns>Formatted browser display name</returns>
        private string FormatBrowserName(string browserName)
        {
            if (string.IsNullOrEmpty(browserName))
                return "Unknown Browser";
                
            return browserName.ToLowerInvariant() switch
            {
                "chrome" => "Google Chrome",
                "msedge" => "Microsoft Edge",
                "firefox" => "Mozilla Firefox",
                "opera" => "Opera Browser",
                "safari" => "Safari Browser",
                var name when name.Contains("chrome") => "Chromium-based Browser",
                var name when name.Contains("edge") => "Microsoft Edge",
                var name when name.Contains("firefox") => "Mozilla Firefox",
                _ => browserName
            };
        }
        
        #endregion
    }
    
    #region Enums
    
    /// <summary>
    /// Represents the user's file upload authorization decision
    /// </summary>
    public enum UploadAuthorizationResult
    {
        /// <summary>
        /// Deny the upload and continue monitoring
        /// </summary>
        Deny = 0,
        
        /// <summary>
        /// Authorize this upload attempt (requires password verification)
        /// </summary>
        Authorize = 1
    }
    
    #endregion
}
