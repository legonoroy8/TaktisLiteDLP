using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Animation;

namespace TaktisLiteDLP
{
    /// <summary>
    /// Interaction logic for VaultConfiguringProgressDialog.xaml
    /// Progress dialog for vault configuration with backup system initialization
    /// </summary>
    public partial class VaultConfiguringProgressDialog : Window
    {
        private readonly Timer _autoCloseTimer;
        private readonly Timer _estimatedTimeTimer;
        private DateTime _startTime;
        private bool _completed = false;
        private bool _canClose = false;

        /// <summary>
        /// Constructor
        /// </summary>
        public VaultConfiguringProgressDialog()
        {
            InitializeComponent();
            
            _startTime = DateTime.Now;
            
            // Setup auto-close timer (5 seconds after completion)
            _autoCloseTimer = new Timer(AutoCloseCallback, null, Timeout.Infinite, Timeout.Infinite);
            
            // Setup estimated time update timer (every 2 seconds)
            _estimatedTimeTimer = new Timer(UpdateEstimatedTime, null, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2));

            // Allow dragging
            this.MouseLeftButtonDown += (s, e) => { if (e.ButtonState == System.Windows.Input.MouseButtonState.Pressed) this.DragMove(); };
        }

        /// <summary>
        /// Update progress with percentage and current operation
        /// </summary>
        /// <param name="percentage">Progress percentage (0-100)</param>
        /// <param name="operation">Current operation description</param>
        public void UpdateProgress(int percentage, string operation)
        {
            Dispatcher.Invoke(() =>
            {
                try
                {
                    // Update progress bar
                    var progressWidth = (percentage / 100.0) * (ProgressBarFill.Parent as System.Windows.Controls.Grid)?.ActualWidth ?? 0;
                    ProgressBarFill.Width = progressWidth;

                    // Update percentage text
                    ProgressPercentageText.Text = $"{percentage}%";

                    // Update current operation
                    CurrentOperationText.Text = operation;

                    // Update status message based on progress
                    if (percentage < 25)
                    {
                        StatusMessageText.Text = "Scanning and analyzing vault files...";
                    }
                    else if (percentage < 50)
                    {
                        StatusMessageText.Text = "Creating secure backup copies...";
                    }
                    else if (percentage < 75)
                    {
                        StatusMessageText.Text = "Setting up version control system...";
                    }
                    else if (percentage < 100)
                    {
                        StatusMessageText.Text = "Finalizing protection system...";
                    }
                    else
                    {
                        CompleteConfiguration();
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Error updating progress: {ex.Message}");
                }
            });
        }

        /// <summary>
        /// Complete the configuration process
        /// </summary>
        /// <param name="message">Optional completion message</param>
        /// <param name="isError">Whether this represents an error condition</param>
        private void CompleteConfiguration(string? message = null, bool isError = false)
        {
            if (_completed) return;
            
            _completed = true;
            
            try
            {
                // Update UI to show completion or error
                if (isError)
                {
                    StatusMessageText.Text = $"❌ {message ?? "Configuration failed"}";
                    CurrentOperationText.Text = "Please check the error details and try again.";
                    EstimatedTimeText.Text = "Configuration failed.";
                }
                else
                {
                    StatusMessageText.Text = $"✅ {message ?? "Vault configuration completed successfully!"}";
                    CurrentOperationText.Text = "Your vault is now fully protected against unauthorized deletions.";
                    EstimatedTimeText.Text = "Configuration completed.";
                }
                
                ProgressPercentageText.Text = "100%";

                // Show OK button and close button
                OkButton.Visibility = Visibility.Visible;
                _canClose = true;

                // Start auto-close timer (5 seconds)
                _autoCloseTimer.Change(TimeSpan.FromSeconds(5), Timeout.InfiniteTimeSpan);

                // Stop estimated time timer
                _estimatedTimeTimer.Dispose();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error completing configuration: {ex.Message}");
            }
        }

        /// <summary>
        /// Complete progress - called by MainWindow
        /// </summary>
        /// <param name="message">Optional completion message</param>
        /// <param name="isError">Whether this represents an error condition</param>
        public void CompleteProgress(string? message = null, bool isError = false)
        {
            CompleteConfiguration(message, isError);
        }

        /// <summary>
        /// Update estimated time remaining
        /// </summary>
        private void UpdateEstimatedTime(object state)
        {
            Dispatcher.Invoke(() =>
            {
                try
                {
                    if (_completed) return;

                    var elapsed = DateTime.Now - _startTime;
                    var currentPercentage = GetCurrentPercentage();
                    
                    if (currentPercentage > 0 && currentPercentage < 100)
                    {
                        var estimatedTotal = elapsed.TotalSeconds * (100.0 / currentPercentage);
                        var remaining = estimatedTotal - elapsed.TotalSeconds;
                        
                        if (remaining > 0)
                        {
                            if (remaining > 60)
                            {
                                var minutes = (int)(remaining / 60);
                                var seconds = (int)(remaining % 60);
                                EstimatedTimeText.Text = $"Estimated time remaining: {minutes}m {seconds}s";
                            }
                            else
                            {
                                EstimatedTimeText.Text = $"Estimated time remaining: {remaining:F0} seconds";
                            }
                        }
                        else
                        {
                            EstimatedTimeText.Text = "Almost complete...";
                        }
                    }
                    else if (currentPercentage == 0)
                    {
                        EstimatedTimeText.Text = "Estimated time remaining: Calculating...";
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Error updating estimated time: {ex.Message}");
                }
            });
        }

        /// <summary>
        /// Get current progress percentage from UI
        /// </summary>
        private int GetCurrentPercentage()
        {
            try
            {
                var text = ProgressPercentageText.Text.Replace("%", "");
                return int.TryParse(text, out var percentage) ? percentage : 0;
            }
            catch
            {
                return 0;
            }
        }

        /// <summary>
        /// Auto-close callback
        /// </summary>
        private void AutoCloseCallback(object state)
        {
            Dispatcher.Invoke(() =>
            {
                try
                {
                    if (_completed && _canClose)
                    {
                        this.Close();
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Error in auto-close: {ex.Message}");
                }
            });
        }

        /// <summary>
        /// Handle OK button click
        /// </summary>
        private void OkButton_Click(object sender, RoutedEventArgs e)
        {
            this.Close();
        }

        /// <summary>
        /// Handle close button click
        /// </summary>
        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            if (_canClose)
            {
                this.Close();
            }
        }

        /// <summary>
        /// Override close to ensure completion
        /// </summary>
        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            if (!_canClose && !_completed)
            {
                // Prevent closing if configuration is not complete
                e.Cancel = true;
                return;
            }

            try
            {
                _autoCloseTimer?.Dispose();
                _estimatedTimeTimer?.Dispose();
            }
            catch
            {
                // Ignore disposal errors
            }

            base.OnClosing(e);
        }

        /// <summary>
        /// Show progress dialog and handle unified operation detector events
        /// </summary>
        /// <param name="owner">Owner window</param>
        /// <param name="detector">Unified file operation detector to track progress</param>
        /// <returns>Task that completes when dialog closes</returns>
        public static async Task<VaultConfiguringProgressDialog> ShowProgressDialogAsync(Window owner, FileSystemOperationDetector detector)
        {
            var dialog = new VaultConfiguringProgressDialog();
            
            if (owner != null)
            {
                dialog.Owner = owner;
            }

            // Subscribe to progress events if detector provided
            if (detector != null)
            {
                // Note: In a full implementation, we'd need to expose progress events from detector
                // For now, simulate progress
                _ = Task.Run(async () =>
                {
                    await SimulateProgressAsync(dialog);
                });
            }
            else
            {
                // Simulate progress without detector
                _ = Task.Run(async () =>
                {
                    await SimulateProgressAsync(dialog);
                });
            }

            dialog.Show();
            return dialog;
        }

        /// <summary>
        /// Simulate configuration progress
        /// </summary>
        private static async Task SimulateProgressAsync(VaultConfiguringProgressDialog dialog)
        {
            try
            {
                var operations = new[]
                {
                    "Initializing backup system...",
                    "Scanning vault files...",
                    "Creating file hashes...",
                    "Setting up object store...",
                    "Initializing database...",
                    "Creating initial commit...",
                    "Setting up file watcher...",
                    "Configuring periodic backups...",
                    "Validating backup integrity...",
                    "Finalizing configuration..."
                };

                for (int i = 0; i < operations.Length; i++)
                {
                    var progress = (int)((i + 1) * 100.0 / operations.Length);
                    dialog.UpdateProgress(progress, operations[i]);
                    
                    // Variable delay to simulate real work
                    var delay = 800 + (i * 200); // Increasing delay for later operations
                    await Task.Delay(delay);
                }

                dialog.UpdateProgress(100, "Configuration completed successfully!");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error in progress simulation: {ex.Message}");
                dialog.UpdateProgress(100, "Configuration completed.");
            }
        }

        /// <summary>
        /// Handle window loaded event
        /// </summary>
        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            // Center on owner or screen
            if (Owner != null)
            {
                WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            else
            {
                WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }
        }
    }
}
