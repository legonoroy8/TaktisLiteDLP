using System;
using System.Diagnostics;
using System.Windows;

namespace TaktisLiteDLP
{
    /// <summary>
    /// Interaction logic for HelpWindow.xaml
    /// Comprehensive help and support information for Taktis Lite DLP
    /// </summary>
    public partial class HelpWindow : Window
    {
        /// <summary>
        /// Constructor - initializes the help window
        /// </summary>
        public HelpWindow()
        {
            InitializeComponent();
        }

        #region Window Controls

        /// <summary>
        /// Minimizes the help window
        /// </summary>
        private void MinimizeWindow_Click(object sender, RoutedEventArgs e)
        {
            this.WindowState = WindowState.Minimized;
        }

        /// <summary>
        /// Closes the help window
        /// </summary>
        private void CloseWindow_Click(object sender, RoutedEventArgs e)
        {
            this.Close();
        }

        #endregion

        #region Support Actions

        /// <summary>
        /// Open email client for support
        /// </summary>
        private void EmailSupport_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var emailSubject = "Taktis Lite DLP - Support Request";
                var emailBody = "Please describe your issue or question:\n\n" +
                               "System Information:\n" +
                               $"- Application: Taktis Lite DLP v1.0\n" +
                               $"- OS: {Environment.OSVersion}\n" +
                               $"- Date: {DateTime.Now:yyyy-MM-dd HH:mm:ss}\n\n";

                var mailto = $"mailto:support@taktis.com?subject={Uri.EscapeDataString(emailSubject)}&body={Uri.EscapeDataString(emailBody)}";
                
                Process.Start(new ProcessStartInfo(mailto) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    $"Unable to open email client. Please send your support request manually to: support@taktis.com\n\n" +
                    $"Error: {ex.Message}",
                    "Email Support",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
        }

        /// <summary>
        /// Open support website in default browser
        /// </summary>
        private void WebsiteSupport_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var supportUrl = "https://www.taktis.com/support";
                Process.Start(new ProcessStartInfo(supportUrl) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    $"Unable to open web browser. Please visit our support website manually at:\n\n" +
                    "https://www.taktis.com/support\n\n" +
                    $"Error: {ex.Message}",
                    "Website Support",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
        }

        /// <summary>
        /// Show contact support information
        /// </summary>
        private void ContactSupport_Click(object sender, RoutedEventArgs e)
        {
            var contactInfo = "Taktis Support Contact Information\n\n" +
                             "📧 Email: support@taktis.com\n" +
                             "📞 Phone: 1-800-TAKTIS (1-800-825-8471)\n" +
                             "🌐 Website: https://www.taktis.com/support\n" +
                             "💬 Live Chat: Available on our website\n\n" +
                             "Support Hours:\n" +
                             "Monday - Friday: 8:00 AM - 6:00 PM (EST)\n" +
                             "Saturday: 9:00 AM - 2:00 PM (EST)\n" +
                             "Sunday: Closed\n\n" +
                             "Emergency Support: Available 24/7 for critical issues";

            MessageBox.Show(contactInfo,
                          "Contact Support",
                          MessageBoxButton.OK,
                          MessageBoxImage.Information);
        }

        /// <summary>
        /// Open documentation in default browser
        /// </summary>
        private void Documentation_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var docUrl = "https://docs.taktis.com/lite-dlp";
                Process.Start(new ProcessStartInfo(docUrl) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    $"Unable to open web browser. Please visit our documentation manually at:\n\n" +
                    "https://docs.taktis.com/lite-dlp\n\n" +
                    "Available Documentation:\n" +
                    "• Quick Start Guide\n" +
                    "• Configuration Manual\n" +
                    "• Troubleshooting Guide\n" +
                    "• API Reference\n" +
                    "• Best Practices\n\n" +
                    $"Error: {ex.Message}",
                    "Documentation",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
        }

        #endregion

        #region Helper Methods

        /// <summary>
        /// Show additional help information
        /// </summary>
        public void ShowSection(string sectionName)
        {
            // TODO: Implement navigation to specific help sections
            // This could be used to jump to specific help topics when called from other windows
        }

        /// <summary>
        /// Get system information for support requests
        /// </summary>
        private string GetSystemInfo()
        {
            return $"Taktis Lite DLP v1.0\n" +
                   $"Operating System: {Environment.OSVersion}\n" +
                   $".NET Version: {Environment.Version}\n" +
                   $"Machine Name: {Environment.MachineName}\n" +
                   $"User: {Environment.UserName}\n" +
                   $"Working Directory: {Environment.CurrentDirectory}\n" +
                   $"Date/Time: {DateTime.Now:yyyy-MM-dd HH:mm:ss}";
        }

        #endregion
    }
}
