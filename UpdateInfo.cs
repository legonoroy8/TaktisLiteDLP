using System;

namespace TaktisLiteDLP
{
    /// <summary>
    /// Contains information about an available update
    /// </summary>
    public class UpdateInfo
    {
        /// <summary>
        /// Gets or sets the version number of the update
        /// </summary>
        public Version Version { get; set; } = new Version("1.0.0.0");

        /// <summary>
        /// Gets or sets the display title for the update
        /// </summary>
        public string Title { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the release notes or changelog for the update
        /// </summary>
        public string ReleaseNotes { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the download URL for the update installer
        /// </summary>
        public string DownloadUrl { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the date when this update was released
        /// </summary>
        public DateTime ReleasedDate { get; set; } = DateTime.Now;

        /// <summary>
        /// Gets or sets whether this is a security update (should be installed immediately)
        /// </summary>
        public bool IsSecurityUpdate { get; set; } = false;

        /// <summary>
        /// Gets or sets whether this update is mandatory (user cannot skip)
        /// </summary>
        public bool IsMandatory { get; set; } = false;

        /// <summary>
        /// Gets or sets the file size of the update in bytes (optional)
        /// </summary>
        public long? FileSizeBytes { get; set; }

        /// <summary>
        /// Gets or sets additional metadata about the update
        /// </summary>
        public UpdateMetadata Metadata { get; set; } = new UpdateMetadata();

        /// <summary>
        /// Gets the formatted file size string for display
        /// </summary>
        public string FileSizeFormatted
        {
            get
            {
                if (!FileSizeBytes.HasValue)
                    return "Unknown size";

                var bytes = FileSizeBytes.Value;
                string[] sizes = { "B", "KB", "MB", "GB" };
                double len = bytes;
                int order = 0;
                
                while (len >= 1024 && order < sizes.Length - 1)
                {
                    order++;
                    len = len / 1024;
                }

                return $"{len:0.##} {sizes[order]}";
            }
        }

        /// <summary>
        /// Gets a summary description of the update for display purposes
        /// </summary>
        public string Summary
        {
            get
            {
                var summary = $"Version {Version}";
                
                if (IsSecurityUpdate)
                    summary += " (Security Update)";
                
                if (IsMandatory)
                    summary += " (Required)";

                return summary;
            }
        }

        /// <summary>
        /// Gets whether this update should be automatically applied
        /// </summary>
        public bool ShouldAutoInstall => IsSecurityUpdate && IsMandatory;

        public override string ToString()
        {
            return $"{Title} - Version {Version}";
        }
    }

    /// <summary>
    /// Contains additional metadata about an update
    /// </summary>
    public class UpdateMetadata
    {
        /// <summary>
        /// Gets or sets the minimum version required to apply this update
        /// </summary>
        public Version? MinimumVersionRequired { get; set; }

        /// <summary>
        /// Gets or sets whether a restart is required after installation
        /// </summary>
        public bool RequiresRestart { get; set; } = true;

        /// <summary>
        /// Gets or sets the installer type (e.g., "msi", "exe", "zip")
        /// </summary>
        public string InstallerType { get; set; } = "exe";

        /// <summary>
        /// Gets or sets additional installation arguments
        /// </summary>
        public string? InstallationArguments { get; set; }

        /// <summary>
        /// Gets or sets the SHA-256 hash of the installer file for verification
        /// </summary>
        public string? InstallerHash { get; set; }

        /// <summary>
        /// Gets or sets tags associated with this update
        /// </summary>
        public string[] Tags { get; set; } = Array.Empty<string>();

        /// <summary>
        /// Gets or sets the target operating systems for this update
        /// </summary>
        public string[] SupportedPlatforms { get; set; } = { "Windows" };

        /// <summary>
        /// Gets or sets additional custom properties
        /// </summary>
        public System.Collections.Generic.Dictionary<string, object> CustomProperties { get; set; } 
            = new System.Collections.Generic.Dictionary<string, object>();
    }

    /// <summary>
    /// Represents the status of an update operation
    /// </summary>
    public enum UpdateStatus
    {
        /// <summary>
        /// No update operation is in progress
        /// </summary>
        Idle,

        /// <summary>
        /// Checking for available updates
        /// </summary>
        CheckingForUpdates,

        /// <summary>
        /// An update is available but not yet downloaded
        /// </summary>
        UpdateAvailable,

        /// <summary>
        /// Downloading the update
        /// </summary>
        Downloading,

        /// <summary>
        /// Installing the update
        /// </summary>
        Installing,

        /// <summary>
        /// Update completed successfully
        /// </summary>
        Completed,

        /// <summary>
        /// Update operation failed
        /// </summary>
        Failed,

        /// <summary>
        /// Update was cancelled by the user
        /// </summary>
        Cancelled
    }

    /// <summary>
    /// Configuration settings for the update system
    /// </summary>
    public class UpdateConfiguration
    {
        /// <summary>
        /// Gets or sets whether automatic update checking is enabled
        /// </summary>
        public bool AutoCheckEnabled { get; set; } = true;

        /// <summary>
        /// Gets or sets the interval between automatic update checks (in hours)
        /// </summary>
        public int CheckIntervalHours { get; set; } = 24;

        /// <summary>
        /// Gets or sets whether to automatically download available updates
        /// </summary>
        public bool AutoDownloadEnabled { get; set; } = false;

        /// <summary>
        /// Gets or sets whether to automatically install downloaded updates
        /// </summary>
        public bool AutoInstallEnabled { get; set; } = false;

        /// <summary>
        /// Gets or sets whether to include beta/pre-release versions
        /// </summary>
        public bool IncludeBetaVersions { get; set; } = false;

        /// <summary>
        /// Gets or sets whether to show notifications for available updates
        /// </summary>
        public bool ShowUpdateNotifications { get; set; } = true;

        /// <summary>
        /// Gets or sets the update server URL
        /// </summary>
        public string UpdateServerUrl { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets whether to verify installer signatures
        /// </summary>
        public bool VerifySignatures { get; set; } = true;

        /// <summary>
        /// Gets or sets the maximum number of retry attempts for failed downloads
        /// </summary>
        public int MaxRetryAttempts { get; set; } = 3;

        /// <summary>
        /// Gets or sets the timeout for network operations (in seconds)
        /// </summary>
        public int NetworkTimeoutSeconds { get; set; } = 300;
    }
}