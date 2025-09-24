using System;
using System.IO;
using System.Text.Json;

namespace TaktisLiteDLP.Services
{
    /// <summary>
    /// Manages the staged rollout phases for TaktisLiteDLP
    /// Phase 1: Auto-update infrastructure with existing hardcoded keys
    /// Phase 2: Google Sheets serial key system with hybrid support
    /// </summary>
    public class ReleasePhaseManager
    {
        private readonly Logger? _logger;
        private ReleasePhaseConfig? _config;
        private readonly string _configPath;

        public ReleasePhaseManager(Logger? logger = null)
        {
            _logger = logger;
            _configPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "release-phase-config.json");
            LoadConfiguration();
        }

        /// <summary>
        /// Current release phase configuration
        /// </summary>
        public ReleasePhaseConfig CurrentPhase => _config ?? new ReleasePhaseConfig();

        /// <summary>
        /// Google Sheets validation is always enabled (mandatory)
        /// </summary>
        public bool UseGoogleSheetsValidation => true;

        /// <summary>
        /// Legacy hardcoded keys are only used for emergency fallback
        /// </summary>
        public bool UseHardcodedKeys => CurrentPhase.EnableEmergencyFallback;

        /// <summary>
        /// Checks if emergency fallback mode is active
        /// </summary>
        public bool IsEmergencyFallback => UseHardcodedKeys;

        /// <summary>
        /// Gets the appropriate update notification message for current phase
        /// </summary>
        public string GetUpdateNotificationMessage()
        {
            return CurrentPhase.Phase switch
            {
                ReleasePhase.Phase1 => "New version available with enhanced auto-update capability and Google Sheets serial key validation for improved security.",
                ReleasePhase.Phase2 => "New version available with enhanced security and customer support features. All serial keys are now validated through our secure Google Sheets system.",
                ReleasePhase.Phase3 => "New version available with optimized Google Sheets integration and improved performance.",
                _ => "New version of Taktis Lite DLP is available with Google Sheets validation and security updates."
            };
        }

        /// <summary>
        /// Gets support instructions for current phase
        /// </summary>
        public string GetSupportInstructions()
        {
            return CurrentPhase.Phase switch
            {
                ReleasePhase.Phase1 => $"All serial keys are validated through our secure Google Sheets system. For support, contact {CurrentPhase.SupportEmail} or visit {CurrentPhase.WebsiteUrl}",
                ReleasePhase.Phase2 => $"Serial key validation is managed through our Google Sheets system for enhanced security. Contact {CurrentPhase.SupportEmail} for assistance.",
                ReleasePhase.Phase3 => $"Full Google Sheets integration active for optimal security and support. Contact {CurrentPhase.SupportEmail} for help.",
                _ => $"Google Sheets validation active. For support, please contact {CurrentPhase.SupportEmail}"
            };
        }

        /// <summary>
        /// Reports usage metrics for rollout monitoring
        /// </summary>
        public void ReportUsageMetric(string metricType, string value)
        {
            try
            {
                var metric = new UsageMetric
                {
                    Timestamp = DateTime.UtcNow,
                    Phase = CurrentPhase.Phase.ToString(),
                    MetricType = metricType,
                    Value = value,
                    Version = CurrentPhase.Version,
                    UserId = GetAnonymousUserId()
                };

                // Log metric for monitoring
                _logger?.LogEvent($"Usage metric: {metricType}={value}, Phase={CurrentPhase.Phase}", "ReleasePhaseManager");

                // TODO: Send to analytics service if configured
                SendToAnalytics(metric);
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Failed to report usage metric: {ex.Message}", "ReleasePhaseManager", LogLevel.Warning);
            }
        }

        /// <summary>
        /// Loads configuration from file or creates default
        /// </summary>
        private void LoadConfiguration()
        {
            try
            {
                if (File.Exists(_configPath))
                {
                    var json = File.ReadAllText(_configPath);
                    _config = JsonSerializer.Deserialize<ReleasePhaseConfig>(json);
                    _logger?.LogEvent($"Loaded release phase config: Phase {_config?.Phase}", "ReleasePhaseManager");
                }
                else
                {
                    _config = CreateDefaultConfig();
                    SaveConfiguration();
                    _logger?.LogEvent("Created default release phase configuration", "ReleasePhaseManager");
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Failed to load release phase config: {ex.Message}", "ReleasePhaseManager", LogLevel.Warning);
                _config = CreateDefaultConfig();
            }
        }

        /// <summary>
        /// Creates default configuration for Phase 1 with Google Sheets validation
        /// </summary>
        private ReleasePhaseConfig CreateDefaultConfig()
        {
            return new ReleasePhaseConfig
            {
                Phase = ReleasePhase.Phase1,
                Version = "1.0.4",
                EnableGoogleSheets = true,
                EnableEmergencyFallback = false, // Only for emergencies
                SupportEmail = "support@taktis.in",
                WebsiteUrl = "https://taktis.in/",
                CompanyName = "Taktis AI Agency",
                UpdatedAt = DateTime.UtcNow,
                MonitoringEnabled = true
            };
        }

        /// <summary>
        /// Saves current configuration to file
        /// </summary>
        private void SaveConfiguration()
        {
            try
            {
                if (_config != null)
                {
                    var json = JsonSerializer.Serialize(_config, new JsonSerializerOptions { WriteIndented = true });
                    File.WriteAllText(_configPath, json);
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Failed to save release phase config: {ex.Message}", "ReleasePhaseManager", LogLevel.Warning);
            }
        }

        /// <summary>
        /// Gets an anonymous user ID for metrics (machine-based)
        /// </summary>
        private string GetAnonymousUserId()
        {
            try
            {
                // Use machine name + installation path hash for anonymous ID
                var machineInfo = Environment.MachineName + AppDomain.CurrentDomain.BaseDirectory;
                var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(machineInfo));
                return Convert.ToHexString(hash)[..16].ToLower();
            }
            catch
            {
                return "unknown";
            }
        }

        /// <summary>
        /// Sends metrics to analytics service (stub implementation)
        /// </summary>
        private void SendToAnalytics(UsageMetric metric)
        {
            // TODO: Implement actual analytics service integration
            // For now, just log the metric
            _logger?.LogEvent($"Analytics: {JsonSerializer.Serialize(metric)}", "Analytics");
        }
    }

    /// <summary>
    /// Release phase enumeration
    /// </summary>
    public enum ReleasePhase
    {
        Phase1 = 1, // Auto-update infrastructure with Google Sheets validation
        Phase2 = 2, // Enhanced Google Sheets features and monitoring
        Phase3 = 3  // Optimized Google Sheets integration and performance
    }

    /// <summary>
    /// Release phase configuration
    /// </summary>
    public class ReleasePhaseConfig
    {
        public ReleasePhase Phase { get; set; } = ReleasePhase.Phase1;
        public string Version { get; set; } = "1.0.4";
        public bool EnableGoogleSheets { get; set; } = true; // Always enabled
        public bool EnableEmergencyFallback { get; set; } = false; // Only for emergencies
        public string SupportEmail { get; set; } = "support@taktis.in";
        public string WebsiteUrl { get; set; } = "https://taktis.in/";
        public string CompanyName { get; set; } = "Taktis AI Agency";
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
        public bool MonitoringEnabled { get; set; } = true;
    }

    /// <summary>
    /// Usage metric for rollout monitoring
    /// </summary>
    public class UsageMetric
    {
        public DateTime Timestamp { get; set; }
        public string Phase { get; set; } = "";
        public string MetricType { get; set; } = "";
        public string Value { get; set; } = "";
        public string Version { get; set; } = "";
        public string UserId { get; set; } = "";
    }

    /// <summary>
    /// Factory for creating ReleasePhaseManager instances
    /// </summary>
    public static class ReleasePhaseManagerFactory
    {
        private static ReleasePhaseManager? _instance;
        private static readonly object _lock = new object();

        /// <summary>
        /// Gets the singleton instance of ReleasePhaseManager
        /// </summary>
        public static ReleasePhaseManager Instance
        {
            get
            {
                if (_instance == null)
                {
                    lock (_lock)
                    {
                        _instance ??= new ReleasePhaseManager();
                    }
                }
                return _instance;
            }
        }

        /// <summary>
        /// Creates a new ReleasePhaseManager with logger
        /// </summary>
        public static ReleasePhaseManager Create(Logger? logger = null)
        {
            return new ReleasePhaseManager(logger);
        }
    }
}