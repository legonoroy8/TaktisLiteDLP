using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace TaktisLiteDLP
{
    /// <summary>
    /// Dialog for handling unauthorized screenshot attempts
    /// Provides options to deny or temporarily authorize screenshot activities
    /// </summary>
    public partial class UnauthorizedScreenShotDialog : Window
    {
        #region Public Properties
        
        /// <summary>
        /// Gets the authorization result chosen by the user
        /// </summary>
        public ScreenshotAuthorizationResult Result { get; private set; } = ScreenshotAuthorizationResult.Deny;
        
        /// <summary>
        /// Gets the detection type (PrintScreen key, Screenshot software, etc.)
        /// </summary>
        public string DetectionType { get; private set; } = string.Empty;
        
        /// <summary>
        /// Gets the process/source that triggered the screenshot detection
        /// </summary>
        public string ProcessSource { get; private set; } = string.Empty;
        
        #endregion
        
        #region Static Fields for Authorization Management
        
        // Static timer for managing temporary authorization
        private static Timer _authorizationTimer;
        private static bool _isTemporarilyAuthorized = false;
        private static readonly object _authorizationLock = new object();
        
        #endregion
        
        #region Constructor
        
        public UnauthorizedScreenShotDialog()
        {
            InitializeComponent();
            this.Loaded += UnauthorizedScreenShotDialog_Loaded;
        }
        
        #endregion
        
        #region Public Static Methods
        
        /// <summary>
        /// Shows the unauthorized screenshot dialog
        /// </summary>
        /// <param name="detectionType">Type of detection (PrintScreen, Screenshot Software, etc.)</param>
        /// <param name="processSource">Process or source that triggered detection</param>
        /// <param name="owner">Parent window</param>
        /// <returns>ScreenshotAuthorizationResult indicating user's choice</returns>
        public static ScreenshotAuthorizationResult ShowScreenshotDialog(
            string detectionType, 
            string processSource,
            Window owner = null)
        {
            // Check if already temporarily authorized
            lock (_authorizationLock)
            {
                if (_isTemporarilyAuthorized)
                {
                    return ScreenshotAuthorizationResult.TemporarilyAuthorized;
                }
            }
            
            var dialog = new UnauthorizedScreenShotDialog();
            
            // Set the owner if provided
            if (owner != null)
                dialog.Owner = owner;
                
            // Initialize dialog data
            dialog.SetDetectionInfo(detectionType, processSource);
            
            // Show dialog and return result
            dialog.ShowDialog();
            return dialog.Result;
        }
        
        /// <summary>
        /// Checks if screenshots are currently temporarily authorized
        /// </summary>
        /// <returns>True if screenshots are temporarily allowed</returns>
        public static bool IsTemporarilyAuthorized()
        {
            lock (_authorizationLock)
            {
                return _isTemporarilyAuthorized;
            }
        }
        
        /// <summary>
        /// Immediately revokes any temporary authorization
        /// </summary>
        public static void RevokeTemporaryAuthorization()
        {
            lock (_authorizationLock)
            {
                _isTemporarilyAuthorized = false;
                _authorizationTimer?.Dispose();
                _authorizationTimer = null;
            }
        }
        
        #endregion
        
        #region Public Methods
        
        /// <summary>
        /// Sets the detection information to display in the dialog
        /// </summary>
        /// <param name="detectionType">Type of detection</param>
        /// <param name="processSource">Process or source that triggered detection</param>
        public void SetDetectionInfo(string detectionType, string processSource)
        {
            DetectionType = detectionType ?? "Unknown Detection";
            ProcessSource = processSource ?? "Unknown Source";
            
            // Update UI elements
            if (DetectionTypeText != null)
                DetectionTypeText.Text = DetectionType;
                
            if (ProcessSourceText != null)
                ProcessSourceText.Text = ProcessSource;
        }
        
        #endregion
        
        #region Event Handlers
        
        private void UnauthorizedScreenShotDialog_Loaded(object sender, RoutedEventArgs e)
        {
            // Focus on the Deny button as the safer default
            DenyButton?.Focus();
        }
        
        /// <summary>
        /// Handles Deny button click - maintains screenshot blocking
        /// </summary>
        private void DenyButton_Click(object sender, RoutedEventArgs e)
        {
            Result = ScreenshotAuthorizationResult.Deny;
            DialogResult = false;
            Close();
        }
        
        /// <summary>
        /// Handles Authorize button click - requires password and grants temporary access
        /// </summary>
        private void AuthorizeButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // Check if password verification is required
                if (SettingsManager.Instance.IsPasswordSet())
                {
                    string operationDescription = "Temporary screenshot authorization (30 seconds)";
                    if (!PasswordPromptDialog.PromptForPassword(operationDescription, "Screenshot Access", SettingsManager.Instance, this))
                    {
                        // Password verification failed - treat as Deny
                        Result = ScreenshotAuthorizationResult.Deny;
                        DialogResult = false;
                        Close();
                        return;
                    }
                }
                
                // Grant temporary authorization
                GrantTemporaryAuthorization();
                
                Result = ScreenshotAuthorizationResult.TemporarilyAuthorized;
                DialogResult = true;
                Close();
                
                // Show confirmation message
                ShowTemporaryAuthorizationAlert();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error during authorization: {ex.Message}", 
                              "Authorization Error", 
                              MessageBoxButton.OK, 
                              MessageBoxImage.Error);
                              
                // Default to deny on error
                Result = ScreenshotAuthorizationResult.Deny;
                DialogResult = false;
                Close();
            }
        }
        
        #endregion
        
        #region Private Methods
        
        /// <summary>
        /// Grants temporary screenshot authorization for 30 seconds
        /// </summary>
        private void GrantTemporaryAuthorization()
        {
            lock (_authorizationLock)
            {
                // Dispose existing timer if any
                _authorizationTimer?.Dispose();
                
                // Set authorization flag
                _isTemporarilyAuthorized = true;
                
                // Create timer to revoke authorization after 30 seconds
                _authorizationTimer = new Timer(RevokeAuthorizationCallback, null, TimeSpan.FromSeconds(30), Timeout.InfiniteTimeSpan);
            }
        }
        
        /// <summary>
        /// Timer callback to revoke temporary authorization
        /// </summary>
        private static void RevokeAuthorizationCallback(object state)
        {
            lock (_authorizationLock)
            {
                _isTemporarilyAuthorized = false;
                _authorizationTimer?.Dispose();
                _authorizationTimer = null;
            }
            
            // Show alert on UI thread that authorization has expired
            Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    MessageBox.Show(
                        "Screenshot authorization has expired.\n\nScreenshot blocking has been re-enabled.",
                        "Authorization Expired",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }
                catch
                {
                    // Ignore any errors during UI update
                }
            }));
        }
        
        /// <summary>
        /// Shows alert confirming temporary authorization
        /// </summary>
        private void ShowTemporaryAuthorizationAlert()
        {
            try
            {
                MessageBox.Show(
                    "Screenshot access has been temporarily authorized for 30 seconds.\n\n" +
                    "You can now take screenshots or use screenshot tools freely during this period.\n\n" +
                    "After 30 seconds, screenshot blocking will be automatically re-enabled.",
                    "Screenshot Access Authorized",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                // Log the error but don't throw - authorization is still granted
                System.Diagnostics.Debug.WriteLine($"Error showing authorization alert: {ex.Message}");
            }
        }
        
        #endregion
    }
    
    /// <summary>
    /// Result of screenshot authorization dialog
    /// </summary>
    public enum ScreenshotAuthorizationResult
    {
        /// <summary>
        /// User chose to deny screenshot access
        /// </summary>
        Deny,
        
        /// <summary>
        /// User authorized temporary screenshot access
        /// </summary>
        TemporarilyAuthorized
    }
}
