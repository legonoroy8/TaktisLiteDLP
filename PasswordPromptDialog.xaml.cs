using System;
using System.Windows;
using System.Windows.Input;

namespace TaktisLiteDLP
{
    /// <summary>
    /// Password verification dialog result
    /// </summary>
    public enum PasswordPromptResult
    {
        Cancelled,
        Verified,
        PasswordReset  // User successfully reset password using serial code
    }

    /// <summary>
    /// Interaction logic for PasswordPromptDialog.xaml
    /// Password verification UI following Taktis design styling
    /// </summary>
    public partial class PasswordPromptDialog : Window
    {
        /// <summary>
        /// Result of the password verification dialog
        /// </summary>
        public PasswordPromptResult Result { get; private set; } = PasswordPromptResult.Cancelled;
        
        /// <summary>
        /// The entered password
        /// </summary>
        public string EnteredPassword => PasswordInput.Password;
        
        /// <summary>
        /// Settings manager for password verification
        /// </summary>
        private readonly SettingsManager _settingsManager;

        /// <summary>
        /// Constructor for password prompt dialog
        /// </summary>
        /// <param name="operationDescription">Description of the operation requiring authorization</param>
        /// <param name="processName">Name of the process requesting authorization</param>
        /// <param name="settingsManager">Settings manager instance for password verification</param>
        public PasswordPromptDialog(string operationDescription, string processName, SettingsManager settingsManager)
        {
            InitializeComponent();
            
            _settingsManager = settingsManager ?? throw new ArgumentNullException(nameof(settingsManager));
            
            // Set operation and process information
            OperationInfoText.Text = operationDescription;
            ProcessInfoText.Text = $"Process: {processName}";
            
            // Focus on password input when loaded
            Loaded += (s, e) => PasswordInput.Focus();
        }

        /// <summary>
        /// Static method to show password prompt dialog and verify password
        /// </summary>
        /// <param name="operationDescription">Description of the operation</param>
        /// <param name="processName">Process name</param>
        /// <param name="settingsManager">Settings manager for verification</param>
        /// <param name="owner">Owner window</param>
        /// <returns>True if password was verified successfully</returns>
        public static bool PromptForPassword(string operationDescription, string processName, SettingsManager settingsManager, Window owner = null)
        {
            try
            {
                // Check if password is set in settings
                if (!settingsManager.IsPasswordSet())
                {
                    // No password set - allow operation (this should be handled by calling code)
                    return true;
                }

                var dialog = new PasswordPromptDialog(operationDescription, processName, settingsManager);
                if (owner != null)
                {
                    dialog.Owner = owner;
                }

                dialog.ShowDialog();
                return dialog.Result == PasswordPromptResult.Verified;
            }
            catch (Exception)
            {
                // On any error, deny access for security
                return false;
            }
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
        /// Handle close button click
        /// </summary>
        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            Result = PasswordPromptResult.Cancelled;
            this.Close();
        }

        /// <summary>
        /// Handle cancel button click
        /// </summary>
        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            Result = PasswordPromptResult.Cancelled;
            this.Close();
        }

        /// <summary>
        /// Handle verify button click
        /// </summary>
        private void VerifyButton_Click(object sender, RoutedEventArgs e)
        {
            VerifyPassword();
        }

        /// <summary>
        /// Handle Enter key press in password input
        /// </summary>
        private void PasswordInput_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                VerifyPassword();
            }
            else if (e.Key == Key.Escape)
            {
                Result = PasswordPromptResult.Cancelled;
                this.Close();
            }
        }

        /// <summary>
        /// Verify the entered password
        /// </summary>
        private void VerifyPassword()
        {
            try
            {
                // Hide any previous status messages
                StatusMessage.Visibility = Visibility.Collapsed;

                string enteredPassword = PasswordInput.Password;

                // Check if password is empty
                if (string.IsNullOrEmpty(enteredPassword))
                {
                    ShowFeedbackWithOKButton("Please enter your password.", System.Windows.Media.Color.FromRgb(0xF3, 0x9C, 0x12)); // Orange
                    return;
                }

                // Verify password against stored hash
                if (_settingsManager.ValidatePassword(enteredPassword))
                {
                    // Password is correct
                    Result = PasswordPromptResult.Verified;
                    ShowFeedbackWithOKButton("Authorization granted!", System.Windows.Media.Color.FromRgb(0x27, 0xAE, 0x60)); // Green
                }
                else
                {
                    // Wrong password
                    Result = PasswordPromptResult.Cancelled;
                    ShowFeedbackWithOKButton("Wrong password! Access denied.", System.Windows.Media.Color.FromRgb(0xE7, 0x4C, 0x3C)); // Red
                }
            }
            catch (Exception ex)
            {
                // On any error, deny access for security
                Result = PasswordPromptResult.Cancelled;
                ShowFeedbackWithOKButton($"Error verifying password: {ex.Message}", System.Windows.Media.Color.FromRgb(0xE7, 0x4C, 0x3C)); // Red
            }
        }

        /// <summary>
        /// Show status message to user
        /// </summary>
        /// <param name="message">Message to display</param>
        /// <param name="isError">True if this is an error message (red), false for success (green)</param>
        private void ShowStatusMessage(string message, bool isError)
        {
            StatusMessage.Text = message;
            StatusMessage.Foreground = new System.Windows.Media.SolidColorBrush(
                isError ? System.Windows.Media.Color.FromRgb(0xE7, 0x4C, 0x3C) : // Red for errors
                         System.Windows.Media.Color.FromRgb(0x27, 0xAE, 0x60));   // Green for success
            StatusMessage.Visibility = Visibility.Visible;
        }

        /// <summary>
        /// Show feedback message with OK button for user acknowledgment
        /// </summary>
        /// <param name="message">Feedback message to display</param>
        /// <param name="messageColor">Color of the message</param>
        private void ShowFeedbackWithOKButton(string message, System.Windows.Media.Color messageColor)
        {
            // Hide input controls
            PasswordLabel.Visibility = Visibility.Collapsed;
            PasswordInput.Visibility = Visibility.Collapsed;
            VerifyButton.Visibility = Visibility.Collapsed;
            CancelButton.Visibility = Visibility.Collapsed;
            ForgotPasswordButton.Visibility = Visibility.Collapsed; // Hide forgot password button during feedback
            
            // Show feedback message and OK button
            StatusMessage.Text = message;
            StatusMessage.Foreground = new System.Windows.Media.SolidColorBrush(messageColor);
            StatusMessage.Visibility = Visibility.Visible;
            FeedbackOKButton.Visibility = Visibility.Visible;
            
            // Focus on OK button
            FeedbackOKButton.Focus();
        }

        /// <summary>
        /// Handle OK button click in feedback mode
        /// </summary>
        private void FeedbackOKButton_Click(object sender, RoutedEventArgs e)
        {
            // Close dialog with the already set result
            this.Close();
        }

        /// <summary>
        /// Handle forgot password button click - launches serial code validation for password reset
        /// </summary>
        private void ForgotPasswordButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // Confirm the user wants to proceed with password reset
                var confirmResult = MessageBox.Show(
                    "To reset your password, you will need to enter your software serial code.\n\n" +
                    "This will clear your current password, and you can set a new one afterwards.\n\n" +
                    "Do you want to continue?",
                    "Reset Password Confirmation",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);

                if (confirmResult != MessageBoxResult.Yes)
                {
                    return; // User cancelled
                }

                // Create and show the serial code input dialog
                var logger = new Logger();
                var serialCodeDialog = new SerialCodeInputDialog(_settingsManager, logger);
                serialCodeDialog.Owner = this;

                bool? dialogResult = serialCodeDialog.ShowDialog();

                // Check if validation was successful
                if (dialogResult == true && serialCodeDialog.ValidationSuccessful)
                {
                    // Serial code validated successfully - clear the password
                    _settingsManager.ClearPassword();
                    
                    // Set result to indicate password was reset
                    Result = PasswordPromptResult.PasswordReset;
                    
                    // Show success message
                    MessageBox.Show(
                        "Password has been successfully reset using your serial code.\n\n" +
                        "You can now set a new password in the Settings if desired.",
                        "Password Reset Successful",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);

                    // Close the password prompt dialog
                    this.Close();
                }
                else if (dialogResult == true && !serialCodeDialog.ValidationSuccessful)
                {
                    // Dialog was closed but validation failed
                    MessageBox.Show(
                        "Serial code validation failed. Your password was not reset.\n\n" +
                        "Please verify your serial code and try again, or contact support for assistance.",
                        "Password Reset Failed",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    
                    // Keep the password prompt dialog open
                }
                // If dialogResult is false/null, user cancelled - just return to password prompt
            }
            catch (Exception ex)
            {
                // Log error and show user-friendly message
                System.Diagnostics.Debug.WriteLine($"Error during password reset: {ex.Message}");
                
                MessageBox.Show(
                    "An error occurred while attempting to reset your password.\n\n" +
                    "Please try again or contact support if the problem persists.",
                    "Password Reset Error",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }
    }
}
