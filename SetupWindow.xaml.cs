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
        private const int TotalPages = 6;

        public SetupWindow()
        {
            InitializeComponent();
            UpdatePageIndicator();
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
                // Do not allow advancing past page 5 without serial code verification
                if (_currentPage == 5)
                {
                    VerifySerialCode_Click(sender, e); 
                    return; // Stop here, verification will handle navigation
                }

                _currentPage++;
                UpdateCarousel();
            }
            else
            {
                // Final page action (e.g., finish setup)
                CreatePassword_Click(sender, e); 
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

            // Show the current page
            switch (_currentPage)
            {
                case 1: Page1.Visibility = Visibility.Visible; break;
                case 2: Page2.Visibility = Visibility.Visible; break;
                case 3: Page3.Visibility = Visibility.Visible; break;
                case 4: Page4.Visibility = Visibility.Visible; break;
                case 5: Page5.Visibility = Visibility.Visible; break;
                case 6: Page6.Visibility = Visibility.Visible; break;
            }

            // Update button states
            BackButton.IsEnabled = _currentPage > 1;
            NextButton.Content = _currentPage == TotalPages ? "Finish" : "Next →";

            // Logic for the final page transition
            if (_currentPage == TotalPages)
            {
                NextButton.IsEnabled = false; // Disable until password is created
            }

            UpdatePageIndicator();
        }

        private void UpdatePageIndicator()
        {
            var indicators = new List<Border> { PageIndicator1, PageIndicator2, PageIndicator3, PageIndicator4, PageIndicator5, PageIndicator6 };
            for (int i = 0; i < indicators.Count; i++)
            {
                indicators[i].Background = i + 1 == _currentPage ? new SolidColorBrush(Color.FromRgb(74, 158, 158)) : new SolidColorBrush(Color.FromRgb(204, 204, 204));
            }
        }

        #endregion

        #region Page 5: Serial Code Verification

        private void VerifySerialCode_Click(object sender, RoutedEventArgs e)
        {
            string serialCode = SerialCodeTextBox.Text;
            var settingsManager = SettingsManager.Instance;

            if (settingsManager.ValidateSerialCode(serialCode))
            {
                // Correct serial code, proceed to page 6
                SerialCodeErrorMessage.Visibility = Visibility.Collapsed;
                _currentPage = 6;
                UpdateCarousel();
            }
            else
            {
                // Incorrect serial code, show error
                SerialCodeErrorMessage.Visibility = Visibility.Visible;
            }
        }

        #endregion

        #region Page 6: Password Creation

        private void CreatePassword_Click(object sender, RoutedEventArgs e)
        {
            string newPassword = NewPasswordBox.Password;
            string confirmPassword = ConfirmPasswordBox.Password;

            if (string.IsNullOrWhiteSpace(newPassword) || newPassword != confirmPassword)
            {
                PasswordErrorMessage.Visibility = Visibility.Visible;
                PasswordSuccessMessage.Visibility = Visibility.Collapsed;
                return;
            }

            var settingsManager = SettingsManager.Instance;
            bool success = settingsManager.SetPassword(newPassword);

            if (success)
            {
                PasswordErrorMessage.Visibility = Visibility.Collapsed;
                PasswordSuccessMessage.Visibility = Visibility.Visible;
                CreatePasswordButton.IsEnabled = false;
                NewPasswordBox.IsEnabled = false;
                ConfirmPasswordBox.IsEnabled = false;

                // Optionally, automatically close the window after a delay
                var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
                timer.Tick += (s, args) => 
                {
                    timer.Stop();
                    this.DialogResult = true; // Indicate success
                    this.Close();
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

        #endregion
    }
}

