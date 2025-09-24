// SetupWindow.xaml.cs - Code-behind for the initial setup UI
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace TaktisLiteDLP
{
    public partial class SetupWindow : Window
    {
        private int _currentPage = 1;
        private const int TotalPages = 7;
        
        // Validation service components
        private SerialKeyValidator? _validator;
        private ISerialKeyRepository? _repository;
        private Logger? _logger;
        
        // Track validation state
        private bool _isValidating = false;
        private string _lastValidatedKey = string.Empty;
        private bool _isInitializingServices = false;
        private TaskCompletionSource<bool>? _initializationComplete;

        public SetupWindow()
        {
            try
            {
                InitializeComponent();
                
                // Delay UI updates until after constructor completes to avoid null reference
                Loaded += (s, e) => 
                {
                    try
                    {
                        UpdatePageIndicator();
                        UpdateCarousel();
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show($"Error in Loaded event: {ex.Message}\n\nStack Trace:\n{ex.StackTrace}", 
                                      "Setup Window Error", MessageBoxButton.OK, MessageBoxImage.Error);
                    }
                };
                
                // Initialize validation services with better error handling
                try
                {
                    InitializeValidationServices();
                }
                catch (Exception ex)
                {
                    // Log but don't throw - validation services are optional
                    System.Diagnostics.Debug.WriteLine($"Failed to initialize validation services: {ex.Message}");
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error in SetupWindow constructor: {ex.Message}\n\nStack Trace:\n{ex.StackTrace}", 
                              "Setup Window Constructor Error", MessageBoxButton.OK, MessageBoxImage.Error);
                throw;
            }
        }
        
        /// <summary>
        /// Sets up secure credentials if they don't exist
        /// SECURITY: Stores credentials securely using DPAPI encryption
        /// </summary>
        private async Task SetupSecureCredentialsAsync()
        {
            try
            {
                // Check if credentials are already set up
                if (SecureCredentialManager.HasCredentials())
                {
                    _logger?.LogEvent("Credentials already exist, skipping setup", "SetupWindow");
                    return;
                }
                
                // Load credentials from embedded resource and store securely
                try
                {
                    var assembly = System.Reflection.Assembly.GetExecutingAssembly();
                    var resourceName = "TaktisLiteDLP.service-credentials.json";
                    
                    using var stream = assembly.GetManifestResourceStream(resourceName);
                    if (stream != null)
                    {
                        using var reader = new System.IO.StreamReader(stream);
                        var credentialsJson = await reader.ReadToEndAsync();
                        SecureCredentialManager.StoreCredentials(credentialsJson);
                        _logger?.LogEvent("Credentials loaded from embedded resource and stored securely", "SetupWindow");
                    }
                    else
                    {
                        _logger?.LogEvent("Embedded credentials resource not found - Google Sheets integration will not be available", "SetupWindow", LogLevel.Warning);
                    }
                }
                catch (Exception ex)
                {
                    _logger?.LogEvent($"Failed to load credentials from embedded resource: {ex.Message}", "SetupWindow", LogLevel.Error);
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error setting up secure credentials: {ex.Message}", "SetupWindow", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Initializes the validation services for serial key validation
        /// </summary>
        private void InitializeValidationServices()
        {
            _isInitializingServices = true;
            _initializationComplete = new TaskCompletionSource<bool>();
            
            // Run initialization on a background thread to avoid blocking constructor
            Task.Run(async () =>
            {
                try
                {
                    // Initialize logger
                    _logger = new Logger();
                    
                    // Set up secure credentials first
                    await SetupSecureCredentialsAsync();
                    
                    // Create repository configuration
                    var repoConfig = new GoogleSheetsSerialKeyRepository.GoogleSheetsConfig
                    {
                        SpreadsheetId = "1AeDlJP71OgJg3vfXMNWuWkGFHAuvRPDncPimSkXJEw0", // Your Google Sheets ID
                        SheetName = "Sheet1",
                        ApplicationName = "TaktisLiteDLP",
                        MaxRetryAttempts = 3
                    };
                    
                    // Initialize repository
                    _repository = new GoogleSheetsSerialKeyRepository(repoConfig);
                    
                    // Create validator configuration
                    var validatorConfig = new SerialKeyValidator.SerialKeyValidatorConfig
                    {
                        EnableLegacyKeySupport = true,
                        MarkKeysAsUsed = true,
                        MachineId = MachineIdentifier.GetMachineId(),
                        StrictFormatValidation = true
                    };
                    
                    // Initialize validator
                    _validator = new SerialKeyValidator(_repository, validatorConfig, _logger);
                    
                    _logger.LogEvent("Validation services initialized successfully", "SetupWindow");
                    
                    _isInitializingServices = false;
                    _initializationComplete.SetResult(true);
                }
                catch (Exception ex)
                {
                    _logger?.LogEvent($"Failed to initialize validation services: {ex.Message}", "SetupWindow", LogLevel.Error);
                    // Continue without validation services - will fall back to legacy validation
                    _isInitializingServices = false;
                    _initializationComplete.SetResult(false);
                }
            });
        }

        #region Window Chrome Methods

        private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                DragMove();
            }
        }

        private void MinimizeWindow_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState.Minimized;
        }

        private void CloseWindow_Click(object sender, RoutedEventArgs e)
        {
            // Potentially show a confirmation here before closing abruptly
            Close();
        }

        #endregion

        #region Carousel Navigation

        private void NextButton_Click(object sender, RoutedEventArgs e)
        {
            if (_currentPage < TotalPages)
            {
                _currentPage++;
                UpdateCarousel();
            }
            else if (_currentPage == 6)
            {
                // Page 6: Create password, then move to Page 7
                CreatePassword_Click(sender, e); 
            }
            else
            {
                // Page 7: Final action - finish setup
                FinishSetup();
            }
        }

        private void BackButton_Click(object sender, RoutedEventArgs e)
        {
            if (_currentPage > 1)
            {
                _currentPage--;
                UpdateCarousel();
            }
        }

        private void UpdateCarousel()
        {
            // Hide all pages with null checks
            if (Page1 != null) Page1.Visibility = Visibility.Collapsed;
            if (Page2 != null) Page2.Visibility = Visibility.Collapsed;
            if (Page3 != null) Page3.Visibility = Visibility.Collapsed;
            if (Page4 != null) Page4.Visibility = Visibility.Collapsed;
            if (Page5 != null) Page5.Visibility = Visibility.Collapsed;
            if (Page6 != null) Page6.Visibility = Visibility.Collapsed;
            if (Page7 != null) Page7.Visibility = Visibility.Collapsed;

            // Show the current page
            switch (_currentPage)
            {
                case 1: Page1.Visibility = Visibility.Visible; break;
                case 2: Page2.Visibility = Visibility.Visible; break;
                case 3: Page3.Visibility = Visibility.Visible; break;
                case 4: Page4.Visibility = Visibility.Visible; break;
                case 5: Page5.Visibility = Visibility.Visible; break;
                case 6: Page6.Visibility = Visibility.Visible; break;
                case 7: Page7.Visibility = Visibility.Visible; break;
            }

            // Update button states with null checks
            if (BackButton != null) BackButton.IsEnabled = _currentPage > 1;
            if (NextButton != null) NextButton.Content = _currentPage == TotalPages ? "Finish" : "Next →";

            // Logic for page-specific button states
            if (_currentPage == 5)
            {
                // Page 5: Disable Next button until serial code is verified
                if (NextButton != null) NextButton.IsEnabled = false;
                
                // Reset the serial code validation state when entering page 5
                if (SerialCodeErrorMessage != null) SerialCodeErrorMessage.Visibility = Visibility.Collapsed;
                if (SerialCodeSuccessMessage != null) SerialCodeSuccessMessage.Visibility = Visibility.Collapsed;
            }
            else if (_currentPage == 6)
            {
                // Page 6: Disable Next button until password is created  
                if (NextButton != null) NextButton.IsEnabled = false;
            }
            else if (_currentPage == TotalPages) // Page 7
            {
                // Page 7: Final page - Close button
                if (NextButton != null)
                {
                    NextButton.Content = "Close Setup";
                    NextButton.IsEnabled = true;
                }
            }
            else
            {
                // Pages 1-4: Enable Next button
                if (NextButton != null) NextButton.IsEnabled = true;
            }

            UpdatePageIndicator();
        }

        private void UpdatePageIndicator()
        {
            // Add null checks to prevent NullReferenceException during initialization
            var indicators = new List<Border?> { PageIndicator1, PageIndicator2, PageIndicator3, PageIndicator4, PageIndicator5, PageIndicator6, PageIndicator7 };
            for (int i = 0; i < indicators.Count; i++)
            {
                if (indicators[i] != null)
                {
                    indicators[i]!.Background = i + 1 == _currentPage ? new SolidColorBrush(Color.FromRgb(74, 158, 158)) : new SolidColorBrush(Color.FromRgb(204, 204, 204));
                }
            }
        }

        #endregion

        #region Page 5: Serial Code Verification

        private void SerialCodeTextBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            var textBox = sender as System.Windows.Controls.TextBox;
            if (textBox == null) return;
            
            // Skip processing during initialization when window is not loaded yet
            if (!IsLoaded) return;

            // Get current cursor position
            int cursorPosition = textBox.SelectionStart;
            
            // Remove all non-alphanumeric characters for processing
            string cleanText = System.Text.RegularExpressions.Regex.Replace(textBox.Text.ToUpper(), "[^A-Z0-9]", "");
            
            // Format the text with dashes every 5 characters (always display with dashes)
            string formattedText = SerialKeyValidator.FormatSerialKeyForDisplay(cleanText.PadRight(25, 'X').Substring(0, 25));
            
            // If user has entered actual content, don't show the X placeholders
            if (cleanText.Length > 0)
            {
                string partialFormatted = "";
                for (int i = 0; i < cleanText.Length && i < 25; i++)
                {
                    if (i > 0 && i % 5 == 0)
                    {
                        partialFormatted += "-";
                    }
                    partialFormatted += cleanText[i];
                }
                formattedText = partialFormatted;
            }
            else
            {
                // Show placeholder format when empty
                formattedText = "XXXXX-XXXXX-XXXXX-XXXXX-XXXXX";
            }

            // Update textbox without triggering this event again
            textBox.TextChanged -= SerialCodeTextBox_TextChanged;
            textBox.Text = formattedText;
            textBox.TextChanged += SerialCodeTextBox_TextChanged;

            // Restore cursor position, accounting for added dashes
            int dashesBeforeCursor = 0;
            if (cleanText.Length > 0)
            {
                int effectiveCursor = Math.Min(cursorPosition, formattedText.Length);
                dashesBeforeCursor = formattedText.Take(effectiveCursor).Count(c => c == '-');
            }
            int newCursorPosition = Math.Min(cursorPosition + dashesBeforeCursor, formattedText.Length);
            textBox.SelectionStart = newCursorPosition;
            
            // Clear previous validation messages when user types
            HideAllValidationMessages();
        }

        private async void VerifySerialCode_Click(object sender, RoutedEventArgs e)
        {
            await ValidateSerialCodeAsync();
        }

        /// <summary>
        /// Validates the serial code using the new validation service
        /// </summary>
        private async Task ValidateSerialCodeAsync()
        {
            if (_isValidating) return; // Prevent multiple simultaneous validations
            
            try
            {
                _isValidating = true;
                // Extract clean text the same way the TextChanged handler does
                string rawUserInput = SerialCodeTextBox.Text;
                string userInput = System.Text.RegularExpressions.Regex.Replace(rawUserInput.ToUpper(), "[^A-Z0-9]", "");
                _lastValidatedKey = userInput;
                
                // Show loading state
                ShowValidationProgress("Validating serial code...");
                VerifySerialCodeButton.IsEnabled = false;
                
                ValidationResult result;
                
                // Wait for services to initialize if they're still initializing
                if (_isInitializingServices && _initializationComplete != null)
                {
                    ShowValidationProgress("Initializing validation services...");
                    await _initializationComplete.Task;
                }
                
                _logger?.LogEvent($"Starting validation process. Validator available: {_validator != null}, Repository type: {_repository?.GetType().Name ?? "null"}", "SetupWindow");
                
                // Try new validation service first, fall back to legacy if needed
                if (_validator != null)
                {
                    _logger?.LogEvent($"Using new validation service for serial key validation", "SetupWindow");
                    result = await _validator.ValidateSerialKeyAsync(userInput);
                }
                else
                {
                    _logger?.LogEvent($"Falling back to legacy validation service", "SetupWindow");
                    result = await ValidateWithLegacyServiceAsync(userInput);
                }
                
                // Handle validation result
                await HandleValidationResult(result);
            }
            catch (HttpRequestException httpEx)
            {
                _logger?.LogEvent($"Network error during validation: {httpEx.Message}", "SetupWindow", LogLevel.Warning);
                ShowNetworkError();
            }
            catch (TaskCanceledException timeoutEx)
            {
                _logger?.LogEvent($"Validation timeout: {timeoutEx.Message}", "SetupWindow", LogLevel.Warning);
                ShowNetworkError("Request timed out. Please check your internet connection and try again.");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error during validation: {ex.Message}", "SetupWindow", LogLevel.Error);
                ShowValidationError($"An unexpected error occurred: {ex.Message}");
            }
            finally
            {
                _isValidating = false;
                HideValidationProgress();
                VerifySerialCodeButton.IsEnabled = true;
            }
        }

        /// <summary>
        /// Legacy validation fallback for when the new service is unavailable
        /// </summary>
        private async Task<ValidationResult> ValidateWithLegacyServiceAsync(string userInput)
        {
            return await Task.Run(() =>
            {
                var settingsManager = SettingsManager.Instance;
                // userInput should already be clean (no dashes), but ensure consistency
                bool isValid = settingsManager.ValidateSerialCode(userInput);
                
                if (isValid)
                {
                    var record = new SerialKeyRecord(userInput, "Valid", 0);
                    return ValidationResult.Success(userInput, record, "Serial key validated using legacy service");
                }
                else
                {
                    return ValidationResult.Failure(userInput, ValidationStatus.NotFound, "Invalid serial key");
                }
            });
        }
        
        /// <summary>
        /// Handles the result of serial key validation
        /// </summary>
        private async Task HandleValidationResult(ValidationResult result)
        {
            if (result.IsValid)
            {
                // Success - store the key securely and enable Next button
                try
                {
                    var settingsManager = SettingsManager.Instance;
                    await settingsManager.StoreValidatedSerialKeyAsync(result.SerialKey, result.Record);
                    
                    ShowValidationSuccess("✅ Serial code validated successfully!");
                    NextButton.IsEnabled = true;
                    
                    _logger?.LogEvent("Serial code validation successful", "SetupWindow");
                }
                catch (Exception ex)
                {
                    _logger?.LogEvent($"Error storing validated serial key: {ex.Message}", "SetupWindow", LogLevel.Error);
                    ShowValidationError("Serial key is valid but could not be stored. Please try again.");
                }
            }
            else
            {
                // Failure - show appropriate error message
                string errorMessage = GetUserFriendlyErrorMessage(result);
                ShowValidationError(errorMessage);
                NextButton.IsEnabled = false;
                
                _logger?.LogEvent($"Serial code validation failed: {result.Message}", "SetupWindow", LogLevel.Warning);
            }
        }
        
        /// <summary>
        /// Gets a user-friendly error message based on validation result
        /// </summary>
        private string GetUserFriendlyErrorMessage(ValidationResult result)
        {
            return result.Status switch
            {
                ValidationStatus.InvalidFormat => "❌ Invalid serial key format. Please enter a 25-character code.",
                ValidationStatus.NotFound => "❌ Serial key not found. Please check your code and try again.",
                ValidationStatus.Used => $"❌ This serial key has already been used. {result.Message}",
                ValidationStatus.Revoked => "❌ This serial key has been revoked and cannot be used.",
                ValidationStatus.Expired => "❌ This serial key has expired and cannot be used.",
                ValidationStatus.Error => $"❌ Validation error: {result.Message}",
                _ => "❌ Invalid serial key. Please check your code and try again."
            };
        }
        
        /// <summary>
        /// Shows validation progress with loading spinner
        /// </summary>
        private void ShowValidationProgress(string message)
        {
            HideAllValidationMessages();
            ValidationStatusText.Text = message;
            ValidationProgressPanel.Visibility = Visibility.Visible;
        }
        
        /// <summary>
        /// Hides validation progress
        /// </summary>
        private void HideValidationProgress()
        {
            ValidationProgressPanel.Visibility = Visibility.Collapsed;
        }
        
        /// <summary>
        /// Shows validation success message
        /// </summary>
        private void ShowValidationSuccess(string message)
        {
            HideAllValidationMessages();
            SerialCodeSuccessMessage.Text = message;
            SerialCodeSuccessMessage.Visibility = Visibility.Visible;
        }
        
        /// <summary>
        /// Shows validation error message
        /// </summary>
        private void ShowValidationError(string message)
        {
            HideAllValidationMessages();
            SerialCodeErrorMessage.Text = message;
            SerialCodeErrorMessage.Visibility = Visibility.Visible;
        }
        
        /// <summary>
        /// Shows network error with retry option
        /// </summary>
        private void ShowNetworkError(string? customMessage = null)
        {
            HideAllValidationMessages();
            if (!string.IsNullOrEmpty(customMessage))
            {
                var textBlock = NetworkErrorPanel.Children.OfType<TextBlock>().FirstOrDefault();
                if (textBlock != null)
                {
                    textBlock.Text = $"🌐 {customMessage}";
                }
            }
            NetworkErrorPanel.Visibility = Visibility.Visible;
        }
        
        /// <summary>
        /// Hides all validation messages
        /// </summary>
        private void HideAllValidationMessages()
        {
            // Add null checks to prevent errors during initialization
            if (ValidationProgressPanel != null) ValidationProgressPanel.Visibility = Visibility.Collapsed;
            if (SerialCodeErrorMessage != null) SerialCodeErrorMessage.Visibility = Visibility.Collapsed;
            if (SerialCodeSuccessMessage != null) SerialCodeSuccessMessage.Visibility = Visibility.Collapsed;
            if (NetworkErrorPanel != null) NetworkErrorPanel.Visibility = Visibility.Collapsed;
        }
        
        /// <summary>
        /// Handles retry validation button click
        /// </summary>
        private async void RetryValidation_Click(object sender, RoutedEventArgs e)
        {
            await ValidateSerialCodeAsync();
        }
        
        /// <summary>
        /// Handle mouse left button down on SerialCodeTextBox to select all text
        /// </summary>
        private void SerialCodeTextBox_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            try
            {
                if (sender is TextBox textBox)
                {
                    textBox.SelectAll();
                    textBox.Focus();
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error selecting text in SerialCodeTextBox: {ex.Message}");
            }
        }
        
        #endregion

        #region Page 6: Password Creation

        private void CreatePassword_Click(object sender, RoutedEventArgs e)
        {
            var settingsManager = SettingsManager.Instance;
            
            // If password is already set and Finish button was clicked, finish setup
            if (settingsManager.IsPasswordSet() && NextButton.IsEnabled)
            {
                FinishSetup();
                return;
            }

            // Otherwise, create the password
            string newPassword = NewPasswordBox.Password;
            string confirmPassword = ConfirmPasswordBox.Password;

            if (string.IsNullOrWhiteSpace(newPassword) || newPassword != confirmPassword)
            {
                PasswordErrorMessage.Visibility = Visibility.Visible;
                PasswordSuccessMessage.Visibility = Visibility.Collapsed;
                return;
            }

            bool success = settingsManager.SetPassword(newPassword);

            if (success)
            {
                PasswordErrorMessage.Visibility = Visibility.Collapsed;
                PasswordSuccessMessage.Visibility = Visibility.Visible;
                CreatePasswordButton.IsEnabled = false;
                NewPasswordBox.IsEnabled = false;
                ConfirmPasswordBox.IsEnabled = false;

                // Enable the Next button to continue to Page 7
                NextButton.IsEnabled = true;

                // Update button text to indicate next step
                var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
                timer.Tick += (s, args) => 
                {
                    timer.Stop();
                    NextButton.Content = "Next →";
                };
                timer.Start();
            }
            else
            {
                PasswordErrorMessage.Text = "❌ An error occurred while setting the password.";
                PasswordErrorMessage.Visibility = Visibility.Visible;
                PasswordSuccessMessage.Visibility = Visibility.Collapsed;
            }
        }

        private void FinishSetup()
        {
            try
            {
                // Launch the MainWindow
                var mainWindow = new MainWindow();
                mainWindow.Show();
                
                // Mark setup as successful
                this.DialogResult = true;
                
                // Close the setup window
                this.Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error launching main application: {ex.Message}", 
                              "Launch Error", 
                              MessageBoxButton.OK, 
                              MessageBoxImage.Error);
                
                // Still mark as successful since setup completed
                this.DialogResult = true;
                this.Close();
            }
        }

        #endregion
        
        #region Cleanup and Disposal
        
        /// <summary>
        /// Handles window closing to clean up resources
        /// </summary>
        protected override void OnClosed(EventArgs e)
        {
            try
            {
                // Dispose of validation services
                _validator?.Dispose();
                _repository?.Dispose();
                _logger?.Dispose();
                
                _logger?.LogEvent("SetupWindow closed and resources disposed", "SetupWindow");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error during SetupWindow cleanup: {ex.Message}");
            }
            finally
            {
                base.OnClosed(e);
            }
        }
        
        #endregion
    }
}

