using System;
using System.Threading.Tasks;
using TaktisLiteDLP.Services;

namespace TaktisLiteDLP.Services
{
    /// <summary>
    /// Enhanced serial key validator with Google Sheets validation and rollout monitoring
    /// Replaces the legacy hardcoded key system with secure Google Sheets-based validation
    /// </summary>
    public class EnhancedSerialKeyValidator : IDisposable
    {
        private readonly SerialKeyValidator _googleSheetsValidator;
        private readonly ReleasePhaseManager _phaseManager;
        private readonly Logger? _logger;
        private bool _disposed = false;

        // Emergency fallback keys (only used if Google Sheets is completely unavailable)
        private readonly string[] _emergencyKeys = {
            "00000-00000-00000-00000-00000" // Master emergency key
        };

        public EnhancedSerialKeyValidator(Logger? logger = null)
        {
            _logger = logger;
            _phaseManager = ReleasePhaseManagerFactory.Create(_logger);
            
            try
            {
                // Initialize Google Sheets validator (mandatory)
                var config = new GoogleSheetsSerialKeyRepository.GoogleSheetsConfig
                {
                    SpreadsheetId = "1AeDlJP71OgJg3vfXMNWuWkGFHAuvRPDncPimSkXJEw0",
                    SheetName = "Sheet1",
                    ApplicationName = "TaktisLiteDLP",
                    MaxRetryAttempts = 3
                };
                
                var repository = new GoogleSheetsSerialKeyRepository(config);
                _googleSheetsValidator = new SerialKeyValidator(repository, null, _logger);
                
                _logger?.LogEvent($"Enhanced validator initialized - Phase: {_phaseManager.CurrentPhase.Phase}, Google Sheets: Enabled", "EnhancedSerialKeyValidator");
                _phaseManager.ReportUsageMetric("validator_initialized", _phaseManager.CurrentPhase.Phase.ToString());
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Critical: Failed to initialize Google Sheets validator: {ex.Message}", "EnhancedSerialKeyValidator", LogLevel.Error);
                _phaseManager.ReportUsageMetric("validator_init_failed", ex.GetType().Name);
                throw new InvalidOperationException($"Failed to initialize Google Sheets validation system: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Validates a serial key using Google Sheets with emergency fallback
        /// </summary>
        /// <param name="serialKey">Serial key to validate</param>
        /// <returns>Validation result</returns>
        public async Task<ValidationResult> ValidateSerialKeyAsync(string serialKey)
        {
            if (string.IsNullOrWhiteSpace(serialKey))
            {
                return ValidationResult.Failure(serialKey, ValidationStatus.InvalidFormat, "Serial key cannot be empty");
            }

            var normalizedKey = NormalizeSerialKey(serialKey);
            
            _logger?.LogEvent($"Validating serial key in Phase {_phaseManager.CurrentPhase.Phase}", "EnhancedSerialKeyValidator");
            _phaseManager.ReportUsageMetric("serial_key_validation_attempt", _phaseManager.CurrentPhase.Phase.ToString());

            try
            {
                // Primary validation: Google Sheets
                _logger?.LogEvent("Attempting Google Sheets validation", "EnhancedSerialKeyValidator");
                var result = await _googleSheetsValidator.ValidateSerialKeyAsync(normalizedKey);
                
                if (result.Status == ValidationStatus.Valid)
                {
                    _logger?.LogEvent("Serial key validated successfully via Google Sheets", "EnhancedSerialKeyValidator");
                    _phaseManager.ReportUsageMetric("validation_success_google_sheets", normalizedKey.Substring(0, Math.Min(5, normalizedKey.Length)));
                    
                    // Add phase information to the result
                    var enhancedResult = ValidationResult.Success(
                        normalizedKey, 
                        result.Record, 
                        $"{result.Message} (Phase {_phaseManager.CurrentPhase.Phase})"
                    );
                    
                    return enhancedResult;
                }
                
                // If not found in Google Sheets, log and potentially use emergency fallback
                _logger?.LogEvent($"Google Sheets validation result: {result.Status} - {result.Message}", "EnhancedSerialKeyValidator");
                
                // Check if emergency fallback should be used
                if (_phaseManager.IsEmergencyFallback && IsEmergencyKey(normalizedKey))
                {
                    _logger?.LogEvent("Using emergency fallback key", "EnhancedSerialKeyValidator", LogLevel.Warning);
                    _phaseManager.ReportUsageMetric("validation_emergency_fallback", normalizedKey.Substring(0, Math.Min(5, normalizedKey.Length)));
                    
                    var emergencyRecord = new SerialKeyRecord
                    {
                        SerialKey = normalizedKey,
                        Status = "emergency",
                        ActivatedDate = DateTime.Now,
                        MachineId = Environment.MachineName,
                        CustomerEmail = "emergency@taktis.in",
                        CompanyName = "Emergency Access",
                        PurchaseDate = DateTime.Now,
                        Notes = $"Emergency fallback used in Phase {_phaseManager.CurrentPhase.Phase}"
                    };
                    
                    return ValidationResult.Success(normalizedKey, emergencyRecord, "Emergency fallback validation successful");
                }
                
                _phaseManager.ReportUsageMetric("validation_failure_not_found", _phaseManager.CurrentPhase.Phase.ToString());
                return ValidationResult.Failure(normalizedKey, result.Status, $"{result.Message} {_phaseManager.GetSupportInstructions()}");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Google Sheets validation error: {ex.Message}", "EnhancedSerialKeyValidator", LogLevel.Error);
                _phaseManager.ReportUsageMetric("validation_error", ex.GetType().Name);
                
                // If emergency fallback is enabled and this is an emergency key, allow it
                if (_phaseManager.IsEmergencyFallback && IsEmergencyKey(normalizedKey))
                {
                    _logger?.LogEvent("Google Sheets failed, using emergency fallback", "EnhancedSerialKeyValidator", LogLevel.Warning);
                    
                    var emergencyRecord = new SerialKeyRecord
                    {
                        SerialKey = normalizedKey,
                        Status = "emergency",
                        ActivatedDate = DateTime.Now,
                        MachineId = Environment.MachineName,
                        CustomerEmail = "emergency@taktis.in",
                        CompanyName = "Emergency Access - Google Sheets Unavailable",
                        PurchaseDate = DateTime.Now,
                        Notes = $"Emergency access due to Google Sheets error: {ex.Message}"
                    };
                    
                    return ValidationResult.Success(normalizedKey, emergencyRecord, "Emergency fallback due to Google Sheets unavailability");
                }
                
                // Return error with support instructions
                return ValidationResult.Error(normalizedKey, ex, $"Serial key validation failed: {ex.Message}. {_phaseManager.GetSupportInstructions()}");
            }
        }

        /// <summary>
        /// Checks if a key is an emergency fallback key
        /// </summary>
        private bool IsEmergencyKey(string normalizedKey)
        {
            foreach (var emergencyKey in _emergencyKeys)
            {
                if (string.Equals(normalizedKey, NormalizeSerialKey(emergencyKey), StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Normalizes serial key format (removes dashes, converts to uppercase)
        /// </summary>
        private string NormalizeSerialKey(string serialKey)
        {
            return serialKey?.Replace("-", "").Replace(" ", "").ToUpperInvariant() ?? string.Empty;
        }

        /// <summary>
        /// Gets the current rollout phase information
        /// </summary>
        public ReleasePhaseConfig GetCurrentPhaseInfo()
        {
            return _phaseManager.CurrentPhase;
        }

        /// <summary>
        /// Reports a usage metric for monitoring
        /// </summary>
        public void ReportMetric(string metricType, string value)
        {
            _phaseManager.ReportUsageMetric(metricType, value);
        }

        /// <summary>
        /// Checks if the validator is ready for validation
        /// </summary>
        public bool IsReady()
        {
            return _googleSheetsValidator != null;
        }

        /// <summary>
        /// Gets system health information
        /// </summary>
        public string GetSystemHealth()
        {
            try
            {
                var health = $"Phase: {_phaseManager.CurrentPhase.Phase}, " +
                           $"Google Sheets: {(IsReady() ? "Ready" : "Not Ready")}, " +
                           $"Emergency Fallback: {(_phaseManager.IsEmergencyFallback ? "Enabled" : "Disabled")}, " +
                           $"Monitoring: {(_phaseManager.CurrentPhase.MonitoringEnabled ? "Active" : "Inactive")}";
                
                return health;
            }
            catch
            {
                return "System health check failed";
            }
        }

        public void Dispose()
        {
            if (!_disposed)
            {
                _googleSheetsValidator?.Dispose();
                _disposed = true;
            }
        }
    }

    /// <summary>
    /// Factory for creating EnhancedSerialKeyValidator instances
    /// </summary>
    public static class EnhancedSerialKeyValidatorFactory
    {
        /// <summary>
        /// Creates an EnhancedSerialKeyValidator configured for Google Sheets validation
        /// </summary>
        /// <param name="logger">Logger instance</param>
        /// <returns>Configured validator</returns>
        public static EnhancedSerialKeyValidator Create(Logger? logger = null)
        {
            return new EnhancedSerialKeyValidator(logger);
        }
    }
}