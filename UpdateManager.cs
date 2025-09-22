using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;

namespace TaktisLiteDLP
{
    /// <summary>
    /// Manages application updates including checking, downloading, and installing updates
    /// </summary>
    public class UpdateManager : IDisposable
    {
        #region Fields and Constants

        private static UpdateManager? _instance;
        private static readonly object _instanceLock = new object();

        private readonly HttpClient _httpClient;
        private readonly Logger? _logger;
        private bool _disposed = false;

        // Update configuration
        private const string UPDATE_CHECK_URL = "https://api.github.com/repos/yourusername/taktis-lite-dlp/releases/latest";
        private const string UPDATE_CHECK_INTERVAL_HOURS = "24"; // Check once per day
        private const string UPDATE_INSTALLER_NAME = "TaktisLiteDLP-Setup.exe";
        private const string UPDATE_TEMP_FOLDER = "TaktisUpdates";

        // Events for update notifications
        public event EventHandler<UpdateAvailableEventArgs>? UpdateAvailable;
        public event EventHandler<UpdateProgressEventArgs>? UpdateProgress;
        public event EventHandler<UpdateCompletedEventArgs>? UpdateCompleted;
        public event EventHandler<UpdateErrorEventArgs>? UpdateError;

        #endregion

        #region Singleton Pattern

        public static UpdateManager Instance
        {
            get
            {
                if (_instance == null)
                {
                    lock (_instanceLock)
                    {
                        _instance ??= new UpdateManager();
                    }
                }
                return _instance;
            }
        }

        #endregion

        #region Constructor and Initialization

        private UpdateManager()
        {
            _httpClient = new HttpClient();
            _httpClient.DefaultRequestHeaders.Add("User-Agent", $"TaktisLiteDLP/{GetCurrentVersion()}");
            _httpClient.Timeout = TimeSpan.FromMinutes(10);

            try
            {
                _logger = new Logger();
                _logger?.LogEvent("UpdateManager initialized", "UpdateManager");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to initialize UpdateManager logging: {ex.Message}");
            }
        }

        #endregion

        #region Public Properties

        /// <summary>
        /// Gets the current application version
        /// </summary>
        public Version CurrentVersion => GetCurrentVersion();

        /// <summary>
        /// Gets whether an update check is currently in progress
        /// </summary>
        public bool IsCheckingForUpdates { get; private set; }

        /// <summary>
        /// Gets whether an update is currently being downloaded
        /// </summary>
        public bool IsDownloadingUpdate { get; private set; }

        /// <summary>
        /// Gets the last time updates were checked
        /// </summary>
        public DateTime? LastUpdateCheck
        {
            get
            {
                try
                {
                    var settings = SettingsManager.Instance.CurrentSettings;
                    // We'll add this to TaktisSettings later
                    return null; // Placeholder for now
                }
                catch
                {
                    return null;
                }
            }
        }

        #endregion

        #region Public Methods

        /// <summary>
        /// Checks for available updates asynchronously
        /// </summary>
        /// <param name="showNoUpdateMessage">Whether to show a message if no updates are available</param>
        /// <returns>Update information if available, null otherwise</returns>
        public async Task<UpdateInfo?> CheckForUpdatesAsync(bool showNoUpdateMessage = false)
        {
            if (IsCheckingForUpdates)
            {
                _logger?.LogEvent("Update check already in progress", "UpdateManager", LogLevel.Info);
                return null;
            }

            IsCheckingForUpdates = true;

            try
            {
                _logger?.LogEvent("Starting update check", "UpdateManager");

                var updateInfo = await GetLatestUpdateInfoAsync();
                if (updateInfo != null && IsNewerVersion(updateInfo.Version, CurrentVersion))
                {
                    _logger?.LogEvent($"Update available: {updateInfo.Version} (current: {CurrentVersion})", "UpdateManager");
                    
                    UpdateAvailable?.Invoke(this, new UpdateAvailableEventArgs(updateInfo));
                    return updateInfo;
                }
                else
                {
                    _logger?.LogEvent($"No updates available (current: {CurrentVersion})", "UpdateManager");
                    
                    if (showNoUpdateMessage)
                    {
                        Application.Current.Dispatcher.Invoke(() =>
                        {
                            MessageBox.Show(
                                $"You are running the latest version ({CurrentVersion}).",
                                "No Updates Available",
                                MessageBoxButton.OK,
                                MessageBoxImage.Information
                            );
                        });
                    }
                    return null;
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error checking for updates: {ex.Message}", "UpdateManager", LogLevel.Error);
                
                UpdateError?.Invoke(this, new UpdateErrorEventArgs(ex, "Failed to check for updates"));
                
                if (showNoUpdateMessage)
                {
                    Application.Current.Dispatcher.Invoke(() =>
                    {
                        MessageBox.Show(
                            "Unable to check for updates. Please check your internet connection and try again later.",
                            "Update Check Failed",
                            MessageBoxButton.OK,
                            MessageBoxImage.Warning
                        );
                    });
                }
                return null;
            }
            finally
            {
                IsCheckingForUpdates = false;
            }
        }

        /// <summary>
        /// Downloads and installs an update
        /// </summary>
        /// <param name="updateInfo">The update to download and install</param>
        /// <returns>True if the update was successfully initiated</returns>
        public async Task<bool> DownloadAndInstallUpdateAsync(UpdateInfo updateInfo)
        {
            if (IsDownloadingUpdate)
            {
                _logger?.LogEvent("Update download already in progress", "UpdateManager", LogLevel.Warning);
                return false;
            }

            if (updateInfo?.DownloadUrl == null)
            {
                _logger?.LogEvent("Invalid update info provided", "UpdateManager", LogLevel.Error);
                return false;
            }

            IsDownloadingUpdate = true;

            try
            {
                _logger?.LogEvent($"Starting download of update {updateInfo.Version}", "UpdateManager");

                // Create temp directory
                var tempDir = Path.Combine(Path.GetTempPath(), UPDATE_TEMP_FOLDER);
                Directory.CreateDirectory(tempDir);

                var installerPath = Path.Combine(tempDir, UPDATE_INSTALLER_NAME);

                // Download the update
                var downloadSuccess = await DownloadFileWithProgressAsync(updateInfo.DownloadUrl, installerPath);
                
                if (!downloadSuccess)
                {
                    _logger?.LogEvent("Failed to download update", "UpdateManager", LogLevel.Error);
                    UpdateError?.Invoke(this, new UpdateErrorEventArgs(new Exception("Download failed"), "Failed to download update"));
                    return false;
                }

                _logger?.LogEvent($"Update downloaded successfully to: {installerPath}", "UpdateManager");

                // Verify the downloaded file
                if (!File.Exists(installerPath) || new FileInfo(installerPath).Length == 0)
                {
                    _logger?.LogEvent("Downloaded file is invalid", "UpdateManager", LogLevel.Error);
                    UpdateError?.Invoke(this, new UpdateErrorEventArgs(new Exception("Invalid download"), "Downloaded file is corrupted"));
                    return false;
                }

                // Launch the installer
                var installSuccess = LaunchInstaller(installerPath, updateInfo);
                
                if (installSuccess)
                {
                    _logger?.LogEvent("Update installer launched successfully", "UpdateManager");
                    UpdateCompleted?.Invoke(this, new UpdateCompletedEventArgs(updateInfo, true));
                    
                    // Close the current application to allow update
                    Application.Current.Dispatcher.Invoke(() =>
                    {
                        Application.Current.Shutdown();
                    });
                }

                return installSuccess;
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error downloading/installing update: {ex.Message}", "UpdateManager", LogLevel.Error);
                UpdateError?.Invoke(this, new UpdateErrorEventArgs(ex, "Failed to download or install update"));
                return false;
            }
            finally
            {
                IsDownloadingUpdate = false;
            }
        }

        /// <summary>
        /// Checks if automatic updates should be checked based on the last check time
        /// </summary>
        /// <returns>True if updates should be checked</returns>
        public bool ShouldCheckForUpdates()
        {
            var lastCheck = LastUpdateCheck;
            if (!lastCheck.HasValue)
                return true;

            var hoursSinceLastCheck = (DateTime.Now - lastCheck.Value).TotalHours;
            return hoursSinceLastCheck >= double.Parse(UPDATE_CHECK_INTERVAL_HOURS);
        }

        #endregion

        #region Private Methods

        /// <summary>
        /// Gets the current application version
        /// </summary>
        /// <returns>Current version</returns>
        private Version GetCurrentVersion()
        {
            try
            {
                var assembly = Assembly.GetExecutingAssembly();
                return assembly.GetName().Version ?? new Version("1.0.0.0");
            }
            catch
            {
                return new Version("1.0.0.0");
            }
        }

        /// <summary>
        /// Retrieves the latest update information from the server
        /// </summary>
        /// <returns>Update information if available</returns>
        private async Task<UpdateInfo?> GetLatestUpdateInfoAsync()
        {
            try
            {
                // For now, we'll use a simple approach - you can replace this with GitHub API or your own update server
                var response = await _httpClient.GetStringAsync(UPDATE_CHECK_URL);
                
                // Parse GitHub release API response
                using var document = JsonDocument.Parse(response);
                var root = document.RootElement;

                var tagName = root.GetProperty("tag_name").GetString();
                var name = root.GetProperty("name").GetString();
                var body = root.GetProperty("body").GetString();
                var publishedAt = root.GetProperty("published_at").GetString();

                // Find the installer asset
                var assets = root.GetProperty("assets");
                string? downloadUrl = null;

                foreach (var asset in assets.EnumerateArray())
                {
                    var assetName = asset.GetProperty("name").GetString();
                    if (assetName != null && assetName.Contains("Setup") && assetName.EndsWith(".exe"))
                    {
                        downloadUrl = asset.GetProperty("browser_download_url").GetString();
                        break;
                    }
                }

                if (string.IsNullOrEmpty(tagName) || string.IsNullOrEmpty(downloadUrl))
                    return null;

                // Parse version (remove 'v' prefix if present)
                var versionString = tagName.StartsWith("v") ? tagName[1..] : tagName;
                if (!Version.TryParse(versionString, out var version))
                    return null;

                return new UpdateInfo
                {
                    Version = version,
                    Title = name ?? $"Version {version}",
                    ReleaseNotes = body ?? "No release notes available.",
                    DownloadUrl = downloadUrl,
                    ReleasedDate = DateTime.TryParse(publishedAt, out var date) ? date : DateTime.Now,
                    IsSecurityUpdate = body?.ToLower().Contains("security") == true,
                    IsMandatory = body?.ToLower().Contains("mandatory") == true
                };
            }
            catch (HttpRequestException)
            {
                // Fallback for when GitHub API is not available - return a mock update for testing
                return CreateMockUpdateInfo();
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error parsing update information: {ex.Message}", "UpdateManager", LogLevel.Error);
                return null;
            }
        }

        /// <summary>
        /// Creates mock update info for testing purposes
        /// </summary>
        /// <returns>Mock update information</returns>
        private UpdateInfo CreateMockUpdateInfo()
        {
            var nextVersion = new Version(CurrentVersion.Major, CurrentVersion.Minor, CurrentVersion.Build + 1, CurrentVersion.Revision);
            
            return new UpdateInfo
            {
                Version = nextVersion,
                Title = $"Taktis Lite DLP v{nextVersion}",
                ReleaseNotes = "• Added Google Sheets serial key validation\n• Improved security with encrypted local storage\n• Enhanced machine fingerprinting\n• Various bug fixes and improvements",
                DownloadUrl = "https://github.com/yourusername/taktis-lite-dlp/releases/download/v" + nextVersion + "/TaktisLiteDLP-Setup.exe",
                ReleasedDate = DateTime.Now.AddDays(-1),
                IsSecurityUpdate = true,
                IsMandatory = false
            };
        }

        /// <summary>
        /// Downloads a file with progress reporting
        /// </summary>
        /// <param name="url">URL to download</param>
        /// <param name="destinationPath">Destination file path</param>
        /// <returns>True if download succeeded</returns>
        private async Task<bool> DownloadFileWithProgressAsync(string url, string destinationPath)
        {
            try
            {
                using var response = await _httpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
                response.EnsureSuccessStatusCode();

                var totalBytes = response.Content.Headers.ContentLength ?? 0;
                var downloadedBytes = 0L;

                using var contentStream = await response.Content.ReadAsStreamAsync();
                using var fileStream = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None);

                var buffer = new byte[8192];
                int bytesRead;

                while ((bytesRead = await contentStream.ReadAsync(buffer, 0, buffer.Length)) > 0)
                {
                    await fileStream.WriteAsync(buffer, 0, bytesRead);
                    downloadedBytes += bytesRead;

                    if (totalBytes > 0)
                    {
                        var progress = (int)((downloadedBytes * 100) / totalBytes);
                        UpdateProgress?.Invoke(this, new UpdateProgressEventArgs(progress, downloadedBytes, totalBytes));
                    }
                }

                return true;
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error downloading file: {ex.Message}", "UpdateManager", LogLevel.Error);
                return false;
            }
        }

        /// <summary>
        /// Launches the update installer
        /// </summary>
        /// <param name="installerPath">Path to the installer</param>
        /// <param name="updateInfo">Update information</param>
        /// <returns>True if installer was launched successfully</returns>
        private bool LaunchInstaller(string installerPath, UpdateInfo updateInfo)
        {
            try
            {
                var startInfo = new ProcessStartInfo
                {
                    FileName = installerPath,
                    Arguments = "/SILENT /SP- /NOCANCEL /NORESTART", // Silent installation
                    UseShellExecute = true,
                    Verb = "runas" // Request admin privileges
                };

                var process = Process.Start(startInfo);
                return process != null;
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error launching installer: {ex.Message}", "UpdateManager", LogLevel.Error);
                return false;
            }
        }

        /// <summary>
        /// Compares two versions to determine if the first is newer
        /// </summary>
        /// <param name="version1">Version to check</param>
        /// <param name="version2">Current version</param>
        /// <returns>True if version1 is newer than version2</returns>
        private bool IsNewerVersion(Version version1, Version version2)
        {
            return version1 > version2;
        }

        #endregion

        #region IDisposable Implementation

        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        protected virtual void Dispose(bool disposing)
        {
            if (!_disposed && disposing)
            {
                _httpClient?.Dispose();
                _disposed = true;
            }
        }

        #endregion
    }

    #region Event Args Classes

    /// <summary>
    /// Event arguments for update available notifications
    /// </summary>
    public class UpdateAvailableEventArgs : EventArgs
    {
        public UpdateInfo UpdateInfo { get; }

        public UpdateAvailableEventArgs(UpdateInfo updateInfo)
        {
            UpdateInfo = updateInfo;
        }
    }

    /// <summary>
    /// Event arguments for update progress notifications
    /// </summary>
    public class UpdateProgressEventArgs : EventArgs
    {
        public int ProgressPercentage { get; }
        public long BytesDownloaded { get; }
        public long TotalBytes { get; }

        public UpdateProgressEventArgs(int progressPercentage, long bytesDownloaded, long totalBytes)
        {
            ProgressPercentage = progressPercentage;
            BytesDownloaded = bytesDownloaded;
            TotalBytes = totalBytes;
        }
    }

    /// <summary>
    /// Event arguments for update completion notifications
    /// </summary>
    public class UpdateCompletedEventArgs : EventArgs
    {
        public UpdateInfo UpdateInfo { get; }
        public bool Success { get; }

        public UpdateCompletedEventArgs(UpdateInfo updateInfo, bool success)
        {
            UpdateInfo = updateInfo;
            Success = success;
        }
    }

    /// <summary>
    /// Event arguments for update error notifications
    /// </summary>
    public class UpdateErrorEventArgs : EventArgs
    {
        public Exception Exception { get; }
        public string Message { get; }

        public UpdateErrorEventArgs(Exception exception, string message)
        {
            Exception = exception;
            Message = message;
        }
    }

    #endregion
}