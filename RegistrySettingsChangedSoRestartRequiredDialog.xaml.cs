using System;
using System.Windows;
using System.Windows.Input;

namespace TaktisLiteDLP
{
    /// <summary>
    /// Interaction logic for RegistrySettingsChangedSoRestartRequiredDialog.xaml
    /// Dialog that informs users about registry changes requiring a system restart
    /// </summary>
    public partial class RegistrySettingsChangedSoRestartRequiredDialog : Window
    {
        /// <summary>
        /// Constructor - initializes the restart required dialog
        /// </summary>
        public RegistrySettingsChangedSoRestartRequiredDialog()
        {
            InitializeComponent();
            
            // Ensure window is centered on screen
            this.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        #region Window Controls

        /// <summary>
        /// Handle window dragging when mouse is pressed on window
        /// </summary>
        private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed)
                this.DragMove();
        }

        /// <summary>
        /// Closes the dialog window
        /// </summary>
        private void CloseWindow_Click(object sender, RoutedEventArgs e)
        {
            this.DialogResult = true;
            this.Close();
        }

        /// <summary>
        /// Handles OK button click - closes the dialog
        /// </summary>
        private void OkButton_Click(object sender, RoutedEventArgs e)
        {
            this.DialogResult = true;
            this.Close();
        }

        #endregion
    }
}
