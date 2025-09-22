using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace TaktisLiteDLP
{
    /// <summary>
    /// Simple auto-update integration that works with the existing UpdateManager
    /// Provides scheduled update checking and user notification
    /// </summary>
    public class SimpleUpdateChecker : IDisposable
    {
        private readonly Logger? _logger;
        private readonly DispatcherTimer _updateTimer;
        private bool _disposed = false;

        // Update configuration
        private readonly UpdateConfig _config;

        /// <summary>
        /// Configuration for the update checker
        /// </summary>
        public class UpdateConfig
        {
            /// <summary>
            /// Whether to check for updates automatically on startup
            /// </summary>
            public bool CheckOnStartup { get; set; } = true;

            /// <summary>
            /// Interval in minutes between automatic update checks
            /// </summary>
            public int CheckIntervalMinutes { get; set; } = 240; // 4 hours

            /// <summary>
            /// Whether to show update notifications to user
            /// </summary>
            public bool ShowNotifications { get; set; } = true;

            /// <summary>
            /// Whether to prompt user before downloading updates
            /// </summary>
            public bool PromptBeforeDownload { get; set; } = true;
        }

        /// <summary>
        /// Event fired when an update is found
        /// </summary>
        public event EventHandler<SimpleUpdateAvailableEventArgs>? UpdateAvailable;

        /// <summary>
        /// Creates a new SimpleUpdateChecker instance
        /// </summary>
        /// <param name="config">Update configuration</param>
        /// <param name="logger">Optional logger for update events</param>
        public SimpleUpdateChecker(UpdateConfig? config = null, Logger? logger = null)
        {
            _config = config ?? new UpdateConfig();
            _logger = logger;

            // Create timer for periodic update checks
            _updateTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMinutes(_config.CheckIntervalMinutes)
            };
            _updateTimer.Tick += OnUpdateTimerTick;

            _logger?.LogEvent("SimpleUpdateChecker initialized", "SimpleUpdateChecker");
        }

        /// <summary>
        /// Initializes the update checker
        /// </summary>
        /// <returns>True if initialization was successful</returns>
        public async Task<bool> InitializeAsync()
        {
            try
            {
                _logger?.LogEvent("Initializing simple update checker", "SimpleUpdateChecker");

                // Start the periodic update timer
                _updateTimer.Start();

                _logger?.LogEvent("Simple update checker initialized successfully", "SimpleUpdateChecker");
                return true;
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Failed to initialize simple update checker: {ex.Message}", "SimpleUpdateChecker", LogLevel.Error);
                return false;
            }
        }

        /// <summary>
        /// Checks for updates manually
        /// </summary>
        /// <returns>UpdateInfo if updates are available, null otherwise</returns>
        public async Task<UpdateInfo?> CheckForUpdatesAsync()
        {
            try
            {
                _logger?.LogEvent("Checking for updates using UpdateManager", "SimpleUpdateChecker");

                // Use the existing UpdateManager singleton
                var updateManager = UpdateManager.Instance;
                var updateInfo = await updateManager.CheckForUpdatesAsync();

                if (updateInfo != null)
                {
                    _logger?.LogEvent($"Update available: {updateInfo.Version}", "SimpleUpdateChecker");
                    
                    var eventArgs = new SimpleUpdateAvailableEventArgs
                    {
                        UpdateInfo = updateInfo,
                        CurrentVersion = updateManager.CurrentVersion.ToString(),
                        NewVersion = updateInfo.Version.ToString()
                    };

                    UpdateAvailable?.Invoke(this, eventArgs);
                    return updateInfo;
                }
                else
                {
                    _logger?.LogEvent("No updates available", "SimpleUpdateChecker");
                    return null;
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error checking for updates: {ex.Message}", "SimpleUpdateChecker", LogLevel.Error);
                return null;
            }
        }

        /// <summary>
        /// Downloads and installs available updates using the existing UpdateManager
        /// </summary>
        /// <param name="updateInfo">Update information from check</param>
        /// <returns>True if update was successful</returns>
        public async Task<bool> DownloadAndInstallUpdatesAsync(UpdateInfo updateInfo)
        {
            try
            {
                _logger?.LogEvent("Starting update download and installation", "SimpleUpdateChecker");

                // Use the existing UpdateManager for download and installation
                var updateManager = UpdateManager.Instance;
                bool success = await updateManager.DownloadAndInstallUpdateAsync(updateInfo);

                if (success)
                {
                    _logger?.LogEvent("Update completed successfully", "SimpleUpdateChecker");
                }
                else
                {
                    _logger?.LogEvent("Update failed", "SimpleUpdateChecker", LogLevel.Error);
                }

                return success;
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error during update: {ex.Message}", "SimpleUpdateChecker", LogLevel.Error);
                return false;
            }
        }

        /// <summary>
        /// Handles the periodic update timer tick
        /// </summary>
        private async void OnUpdateTimerTick(object? sender, EventArgs e)
        {
            try
            {
                _logger?.LogEvent("Performing scheduled update check", "SimpleUpdateChecker");
                await CheckForUpdatesAsync();
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error during scheduled update check: {ex.Message}", "SimpleUpdateChecker", LogLevel.Error);
            }
        }

        /// <summary>
        /// Disposes the update checker resources
        /// </summary>
        public void Dispose()
        {
            if (!_disposed)
            {
                _updateTimer?.Stop();
                _disposed = true;
                _logger?.LogEvent("SimpleUpdateChecker disposed", "SimpleUpdateChecker");
            }
        }
    }

    /// <summary>
    /// Event arguments for simple update available event
    /// </summary>
    public class SimpleUpdateAvailableEventArgs : EventArgs
    {
        public UpdateInfo? UpdateInfo { get; set; }
        public string CurrentVersion { get; set; } = string.Empty;
        public string NewVersion { get; set; } = string.Empty;
    }
}