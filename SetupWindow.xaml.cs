// SetupWindow.xaml.cs - Code-behind for the initial setup UI
using System;
using System.Collections.Generic;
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

        public SetupWindow()
        {
            InitializeComponent();
            UpdatePageIndicator();
            
            // Ensure proper initial button states
            UpdateCarousel();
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
            // Hide all pages
            Page1.Visibility = Visibility.Collapsed;
            Page2.Visibility = Visibility.Collapsed;
            Page3.Visibility = Visibility.Collapsed;
            Page4.Visibility = Visibility.Collapsed;
            Page5.Visibility = Visibility.Collapsed;
            Page6.Visibility = Visibility.Collapsed;
            Page7.Visibility = Visibility.Collapsed;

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

            // Update button states
            BackButton.IsEnabled = _currentPage > 1;
            NextButton.Content = _currentPage == TotalPages ? "Finish" : "Next →";

            // Logic for page-specific button states
            if (_currentPage == 5)
            {
                // Page 5: Disable Next button until serial code is verified
                NextButton.IsEnabled = false;
                
                // Reset the serial code validation state when entering page 5
                SerialCodeErrorMessage.Visibility = Visibility.Collapsed;
                SerialCodeSuccessMessage.Visibility = Visibility.Collapsed;
            }
            else if (_currentPage == 6)
            {
                // Page 6: Disable Next button until password is created  
                NextButton.IsEnabled = false;
            }
            else if (_currentPage == TotalPages) // Page 7
            {
                // Page 7: Final page - Close button
                NextButton.Content = "Close Setup";
                NextButton.IsEnabled = true;
            }
            else
            {
                // Pages 1-4: Enable Next button
                NextButton.IsEnabled = true;
            }

            UpdatePageIndicator();
        }

        private void UpdatePageIndicator()
        {
            var indicators = new List<Border> { PageIndicator1, PageIndicator2, PageIndicator3, PageIndicator4, PageIndicator5, PageIndicator6, PageIndicator7 };
            for (int i = 0; i < indicators.Count; i++)
            {
                indicators[i].Background = i + 1 == _currentPage ? new SolidColorBrush(Color.FromRgb(74, 158, 158)) : new SolidColorBrush(Color.FromRgb(204, 204, 204));
            }
        }

        #endregion

        #region Page 5: Serial Code Verification

        private void SerialCodeTextBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            var textBox = sender as System.Windows.Controls.TextBox;
            if (textBox == null) return;

            // Get current cursor position
            int cursorPosition = textBox.SelectionStart;
            
            // Remove all non-alphanumeric characters for processing
            string cleanText = System.Text.RegularExpressions.Regex.Replace(textBox.Text.ToUpper(), "[^A-Z0-9]", "");
            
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
        }

        private void VerifySerialCode_Click(object sender, RoutedEventArgs e)
        {
            string serialCode = SerialCodeTextBox.Text;
            var settingsManager = SettingsManager.Instance;

            if (settingsManager.ValidateSerialCode(serialCode))
            {
                // Correct serial code - show success message and enable Next button
                SerialCodeErrorMessage.Visibility = Visibility.Collapsed;
                SerialCodeSuccessMessage.Visibility = Visibility.Visible;
                NextButton.IsEnabled = true;
                
                // Log successful verification
                System.Diagnostics.Debug.WriteLine("Serial code verified successfully");
            }
            else
            {
                // Incorrect serial code - show error and keep Next button disabled
                SerialCodeErrorMessage.Visibility = Visibility.Visible;
                SerialCodeSuccessMessage.Visibility = Visibility.Collapsed;
                NextButton.IsEnabled = false;
            }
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
    }
}

