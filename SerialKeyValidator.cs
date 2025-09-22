using System;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace TaktisLiteDLP
{
    /// <summary>
    /// Comprehensive serial key validation service that handles:
    /// - Google Sheets validation for new keys
    /// - Backward compatibility with existing hardcoded keys
    /// - Format normalization and validation
    /// - Usage tracking and marking
    /// </summary>
    public class SerialKeyValidator : IDisposable
    {
        private readonly ISerialKeyRepository _repository;
        private readonly Logger? _logger;
        private bool _disposed = false;

        // Hardcoded keys for backward compatibility during transition period
        private readonly string[] _legacyKeys = new[]
        {
            "00000-00000-00000-00000-00000", // Default master key from SettingsManager
            // Add any other existing hardcoded keys here for backward compatibility
        };

        /// <summary>
        /// Configuration for the serial key validator
        /// </summary>
        public class SerialKeyValidatorConfig
        {
            /// <summary>
            /// Whether to enable backward compatibility with hardcoded keys
            /// </summary>
            public bool EnableLegacyKeySupport { get; set; } = true;

            /// <summary>
            /// Whether to mark keys as used after successful validation
            /// </summary>
            public bool MarkKeysAsUsed { get; set; } = true;

            /// <summary>
            /// Machine identifier to use when marking keys as used
            /// </summary>
            public string MachineId { get; set; } = Environment.MachineName;

            /// <summary>
            /// Whether to require strict format validation
            /// </summary>
            public bool StrictFormatValidation { get; set; } = true;
        }

        private readonly SerialKeyValidatorConfig _config;

        /// <summary>
        /// Creates a new SerialKeyValidator instance
        /// </summary>
        /// <param name="repository">Repository for Google Sheets access</param>
        /// <param name="config">Configuration options</param>
        /// <param name="logger">Optional logger for validation events</param>
        public SerialKeyValidator(ISerialKeyRepository repository, SerialKeyValidatorConfig? config = null, Logger? logger = null)
        {
            _repository = repository ?? throw new ArgumentNullException(nameof(repository));
            _config = config ?? new SerialKeyValidatorConfig();
            _logger = logger;
        }

        /// <summary>
        /// Validates a serial key through the complete validation pipeline
        /// </summary>
        /// <param name="userInput">Serial key as entered by user (with or without dashes)</param>
        /// <param name="customerEmail">Optional customer email for tracking</param>
        /// <param name="companyName">Optional company name for tracking</param>
        /// <returns>ValidationResult with detailed status and messages</returns>
        public async Task<ValidationResult> ValidateSerialKeyAsync(string userInput, string? customerEmail = null, string? companyName = null)
        {
            try
            {
                _logger?.LogEvent($"Starting serial key validation for input: {MaskSerialKey(userInput)}", "SerialKeyValidator");

                // Step 1: Input validation and normalization
                var normalizeResult = NormalizeSerialKey(userInput);
                if (!normalizeResult.IsValid)
                {
                    _logger?.LogEvent($"Serial key format validation failed: {normalizeResult.Message}", "SerialKeyValidator", LogLevel.Warning);
                    return normalizeResult;
                }

                string normalizedKey = normalizeResult.SerialKey;
                _logger?.LogEvent($"Normalized serial key: {MaskSerialKey(normalizedKey)}", "SerialKeyValidator");

                // Step 2: Check legacy keys first (for backward compatibility)
                if (_config.EnableLegacyKeySupport)
                {
                    var legacyResult = await ValidateLegacyKeyAsync(userInput);
                    if (legacyResult.IsValid)
                    {
                        _logger?.LogEvent($"Serial key validated successfully using legacy validation", "SerialKeyValidator");
                        return legacyResult;
                    }
                }

                // Step 3: Google Sheets validation
                var sheetsResult = await ValidateWithGoogleSheetsAsync(normalizedKey, customerEmail, companyName);
                
                _logger?.LogEvent($"Serial key validation completed with status: {sheetsResult.Status}", "SerialKeyValidator");
                return sheetsResult;
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error during serial key validation: {ex.Message}", "SerialKeyValidator", LogLevel.Error);
                return ValidationResult.Error(userInput, ex, "An unexpected error occurred during validation");
            }
        }

        /// <summary>
        /// Normalizes and validates the format of a serial key
        /// </summary>
        /// <param name="userInput">Raw user input</param>
        /// <returns>ValidationResult with normalized key or error</returns>
        public ValidationResult NormalizeSerialKey(string userInput)
        {
            if (string.IsNullOrWhiteSpace(userInput))
            {
                return ValidationResult.Failure(userInput, ValidationStatus.InvalidFormat, "Serial key cannot be empty");
            }

            // Remove whitespace and convert to uppercase
            string cleanInput = userInput.Trim().ToUpperInvariant();

            // Remove all non-alphanumeric characters (including dashes)
            string strippedKey = Regex.Replace(cleanInput, "[^A-Z0-9]", "");

            // Validate length
            if (strippedKey.Length != 25)
            {
                return ValidationResult.Failure(userInput, ValidationStatus.InvalidFormat, 
                    $"Serial key must be exactly 25 characters long (found {strippedKey.Length})");
            }

            // Validate character set (only letters and numbers)
            if (!Regex.IsMatch(strippedKey, "^[A-Z0-9]{25}$"))
            {
                return ValidationResult.Failure(userInput, ValidationStatus.InvalidFormat, 
                    "Serial key must contain only letters and numbers");
            }

            // Additional format validation if enabled
            if (_config.StrictFormatValidation)
            {
                // Check for obviously invalid patterns (all same character, etc.)
                if (Regex.IsMatch(strippedKey, @"^(.)\1{24}$"))
                {
                    return ValidationResult.Failure(userInput, ValidationStatus.InvalidFormat, 
                        "Serial key cannot contain all identical characters");
                }
            }

            // Create a normalized record for validation
            var record = new SerialKeyRecord(strippedKey, "Unknown", 0);
            
            return ValidationResult.Success(strippedKey, record, "Serial key format is valid");
        }

        /// <summary>
        /// Validates against legacy hardcoded keys for backward compatibility
        /// </summary>
        /// <param name="userInput">User input (may include dashes)</param>
        /// <returns>ValidationResult indicating if it's a valid legacy key</returns>
        private async Task<ValidationResult> ValidateLegacyKeyAsync(string userInput)
        {
            if (!_config.EnableLegacyKeySupport)
            {
                return ValidationResult.Failure(userInput, ValidationStatus.NotFound, "Legacy key support is disabled");
            }

            string normalizedInput = userInput.Trim().ToUpperInvariant();
            
            foreach (string legacyKey in _legacyKeys)
            {
                // Check both with and without dashes
                string legacyKeyNoDashes = Regex.Replace(legacyKey, "[^A-Z0-9]", "");
                string inputNoDashes = Regex.Replace(normalizedInput, "[^A-Z0-9]", "");
                
                if (normalizedInput == legacyKey || inputNoDashes == legacyKeyNoDashes)
                {
                    _logger?.LogEvent($"Serial key matched legacy key: {MaskSerialKey(legacyKey)}", "SerialKeyValidator");
                    
                    // Create a record for the legacy key
                    var record = new SerialKeyRecord
                    {
                        SerialKey = legacyKeyNoDashes,
                        Status = "Valid",
                        ActivatedDate = DateTime.UtcNow,
                        MachineId = _config.MachineId,
                        Notes = "Legacy key validation"
                    };
                    
                    return ValidationResult.Success(userInput, record, "Valid legacy serial key");
                }
            }

            return ValidationResult.Failure(userInput, ValidationStatus.NotFound, "Not a recognized legacy key");
        }

        /// <summary>
        /// Validates serial key against Google Sheets database
        /// </summary>
        /// <param name="normalizedKey">Normalized serial key (no dashes)</param>
        /// <param name="customerEmail">Optional customer email</param>
        /// <param name="companyName">Optional company name</param>
        /// <returns>ValidationResult from Google Sheets validation</returns>
        private async Task<ValidationResult> ValidateWithGoogleSheetsAsync(string normalizedKey, string? customerEmail, string? companyName)
        {
            try
            {
                // First, validate the key using the repository
                var validationResult = await _repository.ValidateSerialKeyAsync(normalizedKey);
                
                if (!validationResult.IsSuccess)
                {
                    _logger?.LogEvent($"Google Sheets validation failed: {validationResult.Message}", "SerialKeyValidator", LogLevel.Warning);
                    return validationResult;
                }

                if (!validationResult.IsValid)
                {
                    return validationResult; // Key exists but is not valid (used, revoked, etc.)
                }

                // Key is valid - mark it as used if configured to do so
                if (_config.MarkKeysAsUsed && validationResult.IsValid)
                {
                    var notes = $"Validated on {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}";
                    if (!string.IsNullOrEmpty(customerEmail))
                        notes += $" | Email: {customerEmail}";
                    if (!string.IsNullOrEmpty(companyName))
                        notes += $" | Company: {companyName}";

                    bool updateSuccess = await _repository.MarkSerialKeyAsUsedAsync(normalizedKey, _config.MachineId, notes);
                    
                    if (updateSuccess)
                    {
                        _logger?.LogEvent($"Serial key marked as used successfully", "SerialKeyValidator");
                        
                        // Update the record in the result to reflect the new status
                        if (validationResult.Record != null)
                        {
                            validationResult.Record.Status = "Used";
                            validationResult.Record.ActivatedDate = DateTime.UtcNow;
                            validationResult.Record.MachineId = _config.MachineId;
                            validationResult.Record.Notes = notes;
                            if (!string.IsNullOrEmpty(customerEmail))
                                validationResult.Record.CustomerEmail = customerEmail;
                            if (!string.IsNullOrEmpty(companyName))
                                validationResult.Record.CompanyName = companyName;
                        }
                        
                        return ValidationResult.Success(normalizedKey, validationResult.Record, 
                            "Serial key validated successfully and marked as used");
                    }
                    else
                    {
                        _logger?.LogEvent($"Failed to mark serial key as used", "SerialKeyValidator", LogLevel.Warning);
                        return ValidationResult.Failure(normalizedKey, ValidationStatus.Error, 
                            "Serial key is valid but could not be marked as used. Please try again.");
                    }
                }

                return validationResult;
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error during Google Sheets validation: {ex.Message}", "SerialKeyValidator", LogLevel.Error);
                return ValidationResult.Error(normalizedKey, ex, "Error occurred while validating with Google Sheets");
            }
        }

        /// <summary>
        /// Tests the connection to the Google Sheets backend
        /// </summary>
        /// <returns>True if connection is successful</returns>
        public async Task<bool> TestConnectionAsync()
        {
            try
            {
                return await _repository.TestConnectionAsync();
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Connection test failed: {ex.Message}", "SerialKeyValidator", LogLevel.Error);
                return false;
            }
        }

        /// <summary>
        /// Checks if a serial key format is valid without performing full validation
        /// </summary>
        /// <param name="userInput">User input to check</param>
        /// <returns>True if format is valid</returns>
        public bool IsValidFormat(string userInput)
        {
            var result = NormalizeSerialKey(userInput);
            return result.IsValid;
        }

        /// <summary>
        /// Formats a serial key with dashes for display purposes
        /// </summary>
        /// <param name="serialKey">Serial key without dashes</param>
        /// <returns>Formatted serial key with dashes</returns>
        public static string FormatSerialKeyForDisplay(string serialKey)
        {
            if (string.IsNullOrEmpty(serialKey) || serialKey.Length != 25)
                return serialKey;

            return $"{serialKey.Substring(0, 5)}-{serialKey.Substring(5, 5)}-{serialKey.Substring(10, 5)}-{serialKey.Substring(15, 5)}-{serialKey.Substring(20, 5)}";
        }

        /// <summary>
        /// Masks a serial key for logging purposes
        /// </summary>
        /// <param name="serialKey">Serial key to mask</param>
        /// <returns>Masked serial key showing only first and last 2 characters</returns>
        private static string MaskSerialKey(string serialKey)
        {
            if (string.IsNullOrEmpty(serialKey) || serialKey.Length < 4)
                return "****";

            return $"{serialKey.Substring(0, 2)}***{serialKey.Substring(serialKey.Length - 2)}";
        }

        #region IDisposable

        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        protected virtual void Dispose(bool disposing)
        {
            if (!_disposed && disposing)
            {
                _repository?.Dispose();
                _disposed = true;
            }
        }

        #endregion
    }
}