using System;
using System.Windows.Forms;
using TaktisLiteDLP;

namespace TaktisLiteDLP
{
    /// <summary>
    /// Manages balloon notifications for the system tray
    /// Provides user feedback for security events and system status changes
    /// </summary>
    public class TrayNotificationManager : IDisposable
    {
        #region Fields

        private readonly Logger? _logger;
        private NotifyIcon? _notifyIcon;
        private bool _disposed = false;

        #endregion

        #region Constructor

        /// <summary>
        /// Initializes the tray notification manager
        /// </summary>
        /// <param name="logger">Logger instance for debugging</param>
        public TrayNotificationManager(Logger? logger = null)
        {
            _logger = logger;
            
            try
            {
                _logger?.LogEvent("TrayNotificationManager initialized successfully", "TrayNotificationManager");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error initializing TrayNotificationManager: {ex.Message}", "TrayNotificationManager", LogLevel.Error);
                throw;
            }
        }

        #endregion

        #region Public Methods

        /// <summary>
        /// Attaches the notification manager to a NotifyIcon
        /// </summary>
        /// <param name="notifyIcon">NotifyIcon to attach to</param>
        public void AttachToNotifyIcon(NotifyIcon notifyIcon)
        {
            try
            {
                _notifyIcon = notifyIcon ?? throw new ArgumentNullException(nameof(notifyIcon));
                
                // Subscribe to balloon events for logging
                _notifyIcon.BalloonTipShown += OnBalloonTipShown;
                _notifyIcon.BalloonTipClosed += OnBalloonTipClosed;
                _notifyIcon.BalloonTipClicked += OnBalloonTipClicked;

                _logger?.LogEvent("TrayNotificationManager attached to NotifyIcon", "TrayNotificationManager");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error attaching to NotifyIcon: {ex.Message}", "TrayNotificationManager", LogLevel.Error);
                throw;
            }
        }

        /// <summary>
        /// Shows a balloon notification
        /// </summary>
        /// <param name="title">Notification title</param>
        /// <param name="message">Notification message</param>
        /// <param name="type">Type of notification</param>
        /// <param name="timeout">Display timeout in milliseconds</param>
        public void ShowNotification(string title, string message, NotificationType type = NotificationType.Info, int timeout = 3000)
        {
            try
            {
                if (_notifyIcon == null)
                {
                    _logger?.LogEvent("Cannot show notification - NotifyIcon not attached", "TrayNotificationManager", LogLevel.Warning);
                    return;
                }

                if (string.IsNullOrEmpty(title) || string.IsNullOrEmpty(message))
                {
                    _logger?.LogEvent("Cannot show notification - title or message is empty", "TrayNotificationManager", LogLevel.Warning);
                    return;
                }

                // Convert notification type to ToolTipIcon
                var toolTipIcon = ConvertNotificationTypeToToolTipIcon(type);

                // Show the balloon notification
                _notifyIcon.ShowBalloonTip(timeout, title, message, toolTipIcon);

                _logger?.LogEvent($"Balloon notification shown: {title} - {message} (Type: {type})", "TrayNotificationManager");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error showing notification: {ex.Message}", "TrayNotificationManager", LogLevel.Error);
            }
        }

        /// <summary>
        /// Shows a security alert notification
        /// </summary>
        /// <param name="alertTitle">Alert title</param>
        /// <param name="alertMessage">Alert message</param>
        /// <param name="processName">Process name that triggered the alert</param>
        /// <param name="fileName">File name involved in the alert</param>
        public void ShowSecurityAlert(string alertTitle, string alertMessage, string? processName = null, string? fileName = null)
        {
            try
            {
                var enhancedMessage = alertMessage;
                
                if (!string.IsNullOrEmpty(processName))
                {
                    enhancedMessage += $"\nProcess: {processName}";
                }
                
                if (!string.IsNullOrEmpty(fileName))
                {
                    enhancedMessage += $"\nFile: {fileName}";
                }

                ShowNotification(alertTitle, enhancedMessage, NotificationType.Warning, 5000);
                _logger?.LogEvent($"Security alert shown: {alertTitle} - Process: {processName}, File: {fileName}", "TrayNotificationManager");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error showing security alert: {ex.Message}", "TrayNotificationManager", LogLevel.Error);
            }
        }

        /// <summary>
        /// Shows a protection status change notification
        /// </summary>
        /// <param name="isEnabled">Whether protection is now enabled</param>
        /// <param name="vaultPath">Current vault path</param>
        public void ShowProtectionStatusChange(bool isEnabled, string? vaultPath = null)
        {
            try
            {
                var title = isEnabled ? "Protection Enabled" : "Protection Disabled";
                var message = isEnabled 
                    ? "TaktisLiteDLP is now protecting your files" 
                    : "TaktisLiteDLP protection has been disabled";

                if (!string.IsNullOrEmpty(vaultPath))
                {
                    var vaultName = System.IO.Path.GetFileName(vaultPath);
                    message += $"\nVault: {vaultName}";
                }

                var notificationType = isEnabled ? NotificationType.Success : NotificationType.Warning;
                ShowNotification(title, message, notificationType, 4000);

                _logger?.LogEvent($"Protection status notification shown - Enabled: {isEnabled}, Vault: {vaultPath}", "TrayNotificationManager");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error showing protection status notification: {ex.Message}", "TrayNotificationManager", LogLevel.Error);
            }
        }

        /// <summary>
        /// Shows a vault change notification
        /// </summary>
        /// <param name="newVaultPath">New vault path</param>
        /// <param name="oldVaultPath">Previous vault path (optional)</param>
        public void ShowVaultChangeNotification(string newVaultPath, string? oldVaultPath = null)
        {
            try
            {
                var newVaultName = System.IO.Path.GetFileName(newVaultPath);
                var message = $"Vault changed to: {newVaultName}";

                if (!string.IsNullOrEmpty(oldVaultPath))
                {
                    var oldVaultName = System.IO.Path.GetFileName(oldVaultPath);
                    message += $"\nPrevious: {oldVaultName}";
                }

                ShowNotification("Vault Changed", message, NotificationType.Info, 3000);
                _logger?.LogEvent($"Vault change notification shown - New: {newVaultPath}, Old: {oldVaultPath}", "TrayNotificationManager");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error showing vault change notification: {ex.Message}", "TrayNotificationManager", LogLevel.Error);
            }
        }

        /// <summary>
        /// Shows an application startup notification
        /// </summary>
        /// <param name="isProtected">Whether protection started automatically</param>
        /// <param name="startedMinimized">Whether application started minimized to tray</param>
        public void ShowStartupNotification(bool isProtected, bool startedMinimized = false)
        {
            try
            {
                var title = "TaktisLiteDLP Started";
                var message = startedMinimized 
                    ? "Application started in system tray" 
                    : "Application started successfully";

                if (isProtected)
                {
                    message += "\nProtection is active";
                }
                else
                {
                    message += "\nProtection is disabled";
                }

                var notificationType = isProtected ? NotificationType.Success : NotificationType.Info;
                ShowNotification(title, message, notificationType, 3000);

                _logger?.LogEvent($"Startup notification shown - Protected: {isProtected}, StartedMinimized: {startedMinimized}", "TrayNotificationManager");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error showing startup notification: {ex.Message}", "TrayNotificationManager", LogLevel.Error);
            }
        }

        /// <summary>
        /// Shows an error notification
        /// </summary>
        /// <param name="errorTitle">Error title</param>
        /// <param name="errorMessage">Error message</param>
        /// <param name="includeContactInfo">Whether to include support contact information</param>
        public void ShowErrorNotification(string errorTitle, string errorMessage, bool includeContactInfo = false)
        {
            try
            {
                var message = errorMessage;
                
                if (includeContactInfo)
                {
                    message += "\n\nPlease check logs or contact support if the problem persists.";
                }

                ShowNotification(errorTitle, message, NotificationType.Error, 6000);
                _logger?.LogEvent($"Error notification shown: {errorTitle} - {errorMessage}", "TrayNotificationManager");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error showing error notification: {ex.Message}", "TrayNotificationManager", LogLevel.Error);
            }
        }

        #endregion

        #region Private Methods

        /// <summary>
        /// Converts NotificationType to ToolTipIcon
        /// </summary>
        /// <param name="type">Notification type</param>
        /// <returns>Corresponding ToolTipIcon</returns>
        private static ToolTipIcon ConvertNotificationTypeToToolTipIcon(NotificationType type)
        {
            return type switch
            {
                NotificationType.Info => ToolTipIcon.Info,
                NotificationType.Warning => ToolTipIcon.Warning,
                NotificationType.Error => ToolTipIcon.Error,
                NotificationType.Success => ToolTipIcon.Info, // Use Info icon for success
                _ => ToolTipIcon.None
            };
        }

        #endregion

        #region Event Handlers

        /// <summary>
        /// Called when balloon tip is shown
        /// </summary>
        private void OnBalloonTipShown(object? sender, EventArgs e)
        {
            try
            {
                _logger?.LogEvent("Balloon tip shown", "TrayNotificationManager");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error in balloon tip shown handler: {ex.Message}", "TrayNotificationManager", LogLevel.Error);
            }
        }

        /// <summary>
        /// Called when balloon tip is closed
        /// </summary>
        private void OnBalloonTipClosed(object? sender, EventArgs e)
        {
            try
            {
                _logger?.LogEvent("Balloon tip closed", "TrayNotificationManager");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error in balloon tip closed handler: {ex.Message}", "TrayNotificationManager", LogLevel.Error);
            }
        }

        /// <summary>
        /// Called when balloon tip is clicked
        /// </summary>
        private void OnBalloonTipClicked(object? sender, EventArgs e)
        {
            try
            {
                _logger?.LogEvent("Balloon tip clicked", "TrayNotificationManager");
                // Could potentially show main window or perform other actions when notification is clicked
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error in balloon tip clicked handler: {ex.Message}", "TrayNotificationManager", LogLevel.Error);
            }
        }

        #endregion

        #region IDisposable Implementation

        /// <summary>
        /// Disposes the notification manager resources
        /// </summary>
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        /// <summary>
        /// Protected dispose method
        /// </summary>
        protected virtual void Dispose(bool disposing)
        {
            if (!_disposed && disposing)
            {
                try
                {
                    if (_notifyIcon != null)
                    {
                        _notifyIcon.BalloonTipShown -= OnBalloonTipShown;
                        _notifyIcon.BalloonTipClosed -= OnBalloonTipClosed;
                        _notifyIcon.BalloonTipClicked -= OnBalloonTipClicked;
                        _notifyIcon = null;
                    }

                    _logger?.LogEvent("TrayNotificationManager disposed", "TrayNotificationManager");
                }
                catch (Exception ex)
                {
                    _logger?.LogEvent($"Error disposing TrayNotificationManager: {ex.Message}", "TrayNotificationManager", LogLevel.Error);
                }

                _disposed = true;
            }
        }

        #endregion
    }
}
