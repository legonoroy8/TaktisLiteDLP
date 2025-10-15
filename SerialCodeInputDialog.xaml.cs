using System;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;

namespace TaktisLiteDLP
{
    /// <summary>
    /// Interaction logic for SerialCodeInputDialog.xaml
    /// Serial code input dialog for password recovery functionality with integrated validation
    /// </summary>
    public partial class SerialCodeInputDialog : Window
    {
        private readonly SettingsManager? _settingsManager;
        private readonly SerialKeyValidator? _serialKeyValidator;
        private readonly Logger? _logger;
        private bool _isValidating = false;
        
        /// <summary>
        /// Gets the entered serial code
        /// </summary>
        public string EnteredSerialCode => SerialCodeTextBox.Text.Trim();
        
        /// <summary>
        /// Gets whether validation was successful
        /// </summary>
        public bool ValidationSuccessful { get; private set; } = false;

        /// <summary>
        /// Constructor for serial code input dialog
        /// </summary>
        public SerialCodeInputDialog()
        {
            InitializeComponent();
            
            // Focus on serial code input when loaded
            Loaded += (s, e) => SerialCodeTextBox.Focus();
        }
        
        /// <summary>
        /// Constructor with validation dependencies
        /// </summary>
        /// <param name="settingsManager">Settings manager for validation</param>
        /// <param name="logger">Logger for operation tracking</param>
        public SerialCodeInputDialog(SettingsManager settingsManager, Logger? logger = null)
        {
            InitializeComponent();
            
            _settingsManager = settingsManager;
            _logger = logger;
            // Note: We'll use SettingsManager's ValidateSerialCode for local validation
            // and don't need SerialKeyValidator for password recovery scenarios
            _serialKeyValidator = null;
            
            // Focus on serial code input when loaded
            Loaded += (s, e) => SerialCodeTextBox.Focus();
            
            // Check if we already have a stored serial key
            CheckForStoredSerialKey();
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
            DialogResult = false;
            this.Close();
        }

        /// <summary>
        /// Handle cancel button click
        /// </summary>
        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            this.Close();
        }

        /// <summary>
        /// Handle verify button click - now with async validation
        /// </summary>
        private async void VerifyButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isValidating)
                return;
                
            await PerformValidationAsync();
        }

        /// <summary>
        /// Handle Enter key press in serial code input
        /// </summary>
        private void SerialCodeTextBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && VerifyButton.IsEnabled)
            {
                VerifyButton_Click(sender, e);
            }
            else if (e.Key == Key.Escape)
            {
                CancelButton_Click(sender, e);
            }
        }

        /// <summary>
        /// Handle text changed in serial code input to format and validate
        /// </summary>
        private void SerialCodeTextBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            var textBox = sender as System.Windows.Controls.TextBox;
            if (textBox == null) return;

            // Get current cursor position
            int cursorPosition = textBox.SelectionStart;
            
            // Remove all non-alphanumeric characters for processing
            string cleanText = Regex.Replace(textBox.Text.ToUpper(), "[^A-Z0-9]", "");
            
            // Format the text with dashes every 5 characters
            string formattedText = "";
            for (int i = 0; i < cleanText.Length && i < 25; i++)
            {
                if (i > 0 && i % 5 == 0)
                {
                    formattedText += "-";
                }
                formattedText += cleanText[i];
            }

            // Update textbox without triggering this event again
            textBox.TextChanged -= SerialCodeTextBox_TextChanged;
            textBox.Text = formattedText;
            textBox.TextChanged += SerialCodeTextBox_TextChanged;

            // Restore cursor position, accounting for added dashes
            int dashesBeforeCursor = (cursorPosition / 6) + ((cursorPosition % 6 == 0 && cursorPosition > 0) ? -1 : 0);
            int newCursorPosition = Math.Min(cursorPosition + dashesBeforeCursor, formattedText.Length);
            textBox.SelectionStart = newCursorPosition;

            // Enable/disable verify button based on serial code completeness
            bool isComplete = IsSerialCodeComplete(formattedText);
            VerifyButton.IsEnabled = isComplete;
            
            // Visual feedback for textbox border
            if (formattedText.Length > 0)
            {
                if (isComplete)
                {
                    textBox.BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x27, 0xAE, 0x60)); // Green
                }
                else
                {
                    textBox.BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xF3, 0x9C, 0x12)); // Orange
                }
            }
            else
            {
                textBox.BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xAB, 0xAD, 0xB3)); // Default gray
            }
        }

        /// <summary>
        /// Check if the serial code is complete (25 characters in XXXXX-XXXXX-XXXXX-XXXXX-XXXXX format)
        /// </summary>
        /// <param name="serialCode">Serial code to check</param>
        /// <returns>True if complete</returns>
        private bool IsSerialCodeComplete(string serialCode)
        {
            // Check if it matches the expected format: XXXXX-XXXXX-XXXXX-XXXXX-XXXXX
            var pattern = @"^[A-Z0-9]{5}-[A-Z0-9]{5}-[A-Z0-9]{5}-[A-Z0-9]{5}-[A-Z0-9]{5}$";
            return Regex.IsMatch(serialCode, pattern);
        }
        
        /// <summary>
        /// Check if we have a stored serial key (V2) and offer to use it
        /// </summary>
        private void CheckForStoredSerialKey()
        {
            try
            {
                if (_settingsManager?.HasValidSerialKey() == true)
                {
                    // Get masked key for display
                    var maskedKey = _settingsManager.GetMaskedStoredSerialKey();
                    var keyDisplay = !string.IsNullOrEmpty(maskedKey) ? $"\n\nStored key: {maskedKey}" : "";
                    
                    var result = MessageBox.Show(
                        "A validated serial key is already stored on this system." + keyDisplay + "\n\n" +
                        "Would you like to use the stored key for password recovery?\n\n" +
                        "Click 'Yes' to use stored key, or 'No' to enter a different serial code.",
                        "Stored Serial Key Available",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Question);
                        
                    if (result == MessageBoxResult.Yes)
                    {
                        UseStoredSerialKey();
                    }
                }
                else
                {
                    // V2 file not found - force re-setup
                    _logger?.LogEvent("No V2 serial key found - forcing re-setup", "SerialCodeInputDialog", LogLevel.Warning);
                    ForceResetupFlow();
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error checking for stored serial key: {ex.Message}", "SerialCodeInputDialog", LogLevel.Error);
                // Continue with normal flow if there's an error
            }
        }
        
        /// <summary>
        /// Force re-setup flow when V2 file is not found
        /// </summary>
        private void ForceResetupFlow()
        {
            try
            {
                // Delete setup completion flag to force setup window on next launch
                var setupFlagFile = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "TaktisLiteDLP", "setup_completed.flag");
                    
                if (System.IO.File.Exists(setupFlagFile))
                {
                    System.IO.File.Delete(setupFlagFile);
                    _logger?.LogEvent("Setup completion flag deleted", "SerialCodeInputDialog");
                }
                
                // Show message to user
                MessageBox.Show(
                    "Local serial key storage not found or is invalid.\n\n" +
                    "The application will now close and you'll need to complete the setup process again.\n\n" +
                    "If you continue to experience issues, please contact support.",
                    "Setup Required",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                    
                // Close this dialog and shut down the application
                DialogResult = false;
                this.Close();
                
                // Shut down the application
                Application.Current.Shutdown();
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error during force re-setup: {ex.Message}", "SerialCodeInputDialog", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Use the stored serial key for validation and password recovery
        /// </summary>
        private void UseStoredSerialKey()
        {
            try
            {
                // Retrieve the actual stored serial key
                var storedSerialKey = _settingsManager?.GetStoredSerialKey();
                
                if (string.IsNullOrWhiteSpace(storedSerialKey))
                {
                    _logger?.LogEvent("Failed to retrieve stored serial key - key is null or empty", "SerialCodeInputDialog", LogLevel.Error);
                    MessageBox.Show(
                        "Unable to retrieve the stored serial key.\n\n" +
                        "The key may be corrupted or inaccessible. Please enter your serial code manually.",
                        "Error Retrieving Stored Key",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    return;
                }
                
                // Validate the retrieved key to ensure it's still valid
                bool isValid = _settingsManager?.ValidateSerialCode(storedSerialKey) ?? false;
                
                if (isValid)
                {
                    // Success - the stored key is valid, use it for password recovery
                    ValidationSuccessful = true;
                    DialogResult = true;
                    _logger?.LogEvent($"Password recovery successful using stored serial key (first 5 chars: {storedSerialKey.Substring(0, Math.Min(5, storedSerialKey.Length))})", "SerialCodeInputDialog");
                    this.Close();
                }
                else
                {
                    _logger?.LogEvent("Stored serial key validation failed", "SerialCodeInputDialog", LogLevel.Warning);
                    MessageBox.Show(
                        "The stored serial key is no longer valid.\n\n" +
                        "This may indicate the key has expired or been corrupted. Please enter your serial code manually.",
                        "Invalid Stored Key",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error using stored serial key: {ex.Message}", "SerialCodeInputDialog", LogLevel.Error);
                MessageBox.Show(
                    "An error occurred while accessing the stored serial key.\n\n" +
                    "Please enter your serial code manually.\n\n" +
                    $"Error details: {ex.Message}",
                    "Error",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }
        
        /// <summary>
        /// Perform async validation of the entered serial code
        /// </summary>
        private async Task PerformValidationAsync()
        {
            if (_isValidating)
                return;
                
            try
            {
                _isValidating = true;
                VerifyButton.IsEnabled = false;
                VerifyButton.Content = "Validating...";
                
                string serialCode = EnteredSerialCode;
                
                if (string.IsNullOrWhiteSpace(serialCode))
                {
                    MessageBox.Show("Please enter a serial code.", "Serial Code Required", 
                                  MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                
                // For password recovery, we primarily use local validation
                // since the user has already used this system and the key should be stored locally
                ValidateLocally(serialCode);
            }
            finally
            {
                _isValidating = false;
                VerifyButton.IsEnabled = IsSerialCodeComplete(EnteredSerialCode);
                VerifyButton.Content = "Reset Password";
            }
        }
        
        /// <summary>
        /// Validate serial code locally using SettingsManager
        /// </summary>
        /// <param name="serialCode">Serial code to validate</param>
        private void ValidateLocally(string serialCode)
        {
            try
            {
                bool isValid = _settingsManager?.ValidateSerialCode(serialCode) ?? false;
                
                if (isValid)
                {
                    ValidationSuccessful = true;
                    DialogResult = true;
                    _logger?.LogEvent("Serial code validated locally for password recovery", "SerialCodeInputDialog");
                    this.Close();
                }
                else
                {
                    // Check if there's no stored serial key at all
                    if (_settingsManager?.HasValidSerialKey() == false)
                    {
                        MessageBox.Show(
                            "No validated serial code found on this system.\n\n" +
                            "Please run the setup process first to validate and store your serial code.\n\n" +
                            "If you have already completed setup, please contact support.",
                            "Setup Required",
                            MessageBoxButton.OK,
                            MessageBoxImage.Warning);
                    }
                    else
                    {
                        MessageBox.Show(
                            "The entered serial code does not match the one stored on this system.\n\n" +
                            "Please enter the same serial code that was used during setup.\n\n" +
                            "If you need assistance, please contact support.",
                            "Invalid Serial Code",
                            MessageBoxButton.OK,
                            MessageBoxImage.Error);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error during local validation: {ex.Message}", "SerialCodeInputDialog", LogLevel.Error);
                MessageBox.Show(
                    "Error validating serial code. Please try again or contact support.\n\n" +
                    $"Technical details: {ex.GetType().Name}",
                    "Validation Error",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }
    }
}
