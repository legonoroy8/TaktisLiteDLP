using System;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Input;

namespace TaktisLiteDLP
{
    /// <summary>
    /// Interaction logic for SerialCodeInputDialog.xaml
    /// Serial code input dialog for password recovery functionality
    /// </summary>
    public partial class SerialCodeInputDialog : Window
    {
        /// <summary>
        /// Gets the entered serial code
        /// </summary>
        public string EnteredSerialCode => SerialCodeTextBox.Text.Trim();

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
        /// Handle verify button click
        /// </summary>
        private void VerifyButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = true;
            this.Close();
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
    }
}
