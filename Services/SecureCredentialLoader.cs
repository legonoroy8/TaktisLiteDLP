using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace TaktisLiteDLP.Services
{
    /// <summary>
    /// Handles secure loading and decryption of embedded credentials
    /// Used to decrypt Google API credentials that were encrypted during build process
    /// </summary>
    public class SecureCredentialLoader
    {
        private readonly Logger? _logger;
        private readonly string _environment;

        public SecureCredentialLoader(Logger? logger = null, string environment = "production")
        {
            _logger = logger;
            _environment = environment;
        }

        /// <summary>
        /// Loads and decrypts Google API credentials from embedded encrypted file
        /// </summary>
        /// <returns>Decrypted credential JSON content</returns>
        public string LoadGoogleCredentials()
        {
            try
            {
                // First try to load from encrypted embedded file
                var encryptedContent = LoadEncryptedCredentialsFromEmbedded();
                if (!string.IsNullOrEmpty(encryptedContent))
                {
                    var decrypted = DecryptCredentials(encryptedContent);
                    if (!string.IsNullOrEmpty(decrypted))
                    {
                        _logger?.LogEvent("Google credentials loaded from encrypted embedded resource", "SecureCredentialLoader");
                        return decrypted;
                    }
                }

                // Fallback to development mode - load from local file
                var localCredPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "service-credentials.json");
                if (File.Exists(localCredPath))
                {
                    _logger?.LogEvent("Google credentials loaded from local development file", "SecureCredentialLoader", LogLevel.Warning);
                    return File.ReadAllText(localCredPath);
                }

                // Last resort - try to load from environment variable
                var envCredentials = System.Environment.GetEnvironmentVariable("GOOGLE_APPLICATION_CREDENTIALS_JSON");
                if (!string.IsNullOrEmpty(envCredentials))
                {
                    _logger?.LogEvent("Google credentials loaded from environment variable", "SecureCredentialLoader");
                    return envCredentials;
                }

                throw new InvalidOperationException("No Google API credentials found. Please ensure credentials are properly embedded during build process.");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Failed to load Google credentials: {ex.Message}", "SecureCredentialLoader", LogLevel.Error);
                throw new InvalidOperationException($"Failed to load Google API credentials: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Validates that the loaded credentials are valid JSON and contain required fields
        /// </summary>
        /// <param name="credentialsJson">The credentials JSON to validate</param>
        /// <returns>True if valid, false otherwise</returns>
        public bool ValidateCredentials(string credentialsJson)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(credentialsJson))
                    return false;

                var credObj = JsonSerializer.Deserialize<JsonElement>(credentialsJson);
                
                // Check for required fields in service account credentials
                var hasType = credObj.TryGetProperty("type", out var typeElement) && 
                             typeElement.GetString() == "service_account";
                var hasPrivateKey = credObj.TryGetProperty("private_key", out var _);
                var hasClientEmail = credObj.TryGetProperty("client_email", out var _);
                var hasProjectId = credObj.TryGetProperty("project_id", out var _);

                var isValid = hasType && hasPrivateKey && hasClientEmail && hasProjectId;
                
                if (isValid)
                {
                    _logger?.LogEvent("Google credentials validation passed", "SecureCredentialLoader");
                }
                else
                {
                    _logger?.LogEvent("Google credentials validation failed - missing required fields", "SecureCredentialLoader", LogLevel.Error);
                }

                return isValid;
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Google credentials validation failed: {ex.Message}", "SecureCredentialLoader", LogLevel.Error);
                return false;
            }
        }

        /// <summary>
        /// Creates a temporary credentials file for Google APIs that require file path
        /// </summary>
        /// <param name="credentialsJson">The credentials JSON content</param>
        /// <returns>Path to temporary credentials file</returns>
        public string CreateTemporaryCredentialsFile(string credentialsJson)
        {
            try
            {
                var tempPath = Path.GetTempFileName();
                File.WriteAllText(tempPath, credentialsJson, Encoding.UTF8);
                
                // Set restrictive permissions on the temp file
                var fileInfo = new FileInfo(tempPath);
                fileInfo.Attributes |= FileAttributes.Hidden | FileAttributes.Temporary;
                
                _logger?.LogEvent($"Temporary credentials file created: {tempPath}", "SecureCredentialLoader");
                return tempPath;
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Failed to create temporary credentials file: {ex.Message}", "SecureCredentialLoader", LogLevel.Error);
                throw new InvalidOperationException($"Failed to create temporary credentials file: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Safely deletes a temporary credentials file
        /// </summary>
        /// <param name="filePath">Path to the file to delete</param>
        public void DeleteTemporaryCredentialsFile(string filePath)
        {
            try
            {
                if (File.Exists(filePath))
                {
                    File.Delete(filePath);
                    _logger?.LogEvent($"Temporary credentials file deleted: {filePath}", "SecureCredentialLoader");
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Failed to delete temporary credentials file: {ex.Message}", "SecureCredentialLoader", LogLevel.Warning);
            }
        }

        private string LoadEncryptedCredentialsFromEmbedded()
        {
            try
            {
                // Try to load from embedded encrypted file that would be created during build
                var assembly = System.Reflection.Assembly.GetExecutingAssembly();
                var resourceName = "TaktisLiteDLP.credentials.service-credentials.enc";
                
                using var stream = assembly.GetManifestResourceStream(resourceName);
                if (stream != null)
                {
                    var encryptedBytes = new byte[stream.Length];
                    stream.Read(encryptedBytes, 0, encryptedBytes.Length);
                    return Convert.ToBase64String(encryptedBytes);
                }

                // Also try to load from file system (for deployment scenarios)
                var credentialsDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "credentials");
                var encryptedFile = Path.Combine(credentialsDir, "service-credentials.enc");
                
                if (File.Exists(encryptedFile))
                {
                    var encryptedBytes = File.ReadAllBytes(encryptedFile);
                    return Convert.ToBase64String(encryptedBytes);
                }

                return string.Empty;
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Failed to load encrypted credentials: {ex.Message}", "SecureCredentialLoader", LogLevel.Warning);
                return string.Empty;
            }
        }

        private string DecryptCredentials(string encryptedBase64)
        {
            try
            {
                var encryptedBytes = Convert.FromBase64String(encryptedBase64);
                var entropy = Encoding.UTF8.GetBytes($"TaktisLiteDLP-{_environment}");
                
                var decryptedBytes = ProtectedData.Unprotect(
                    encryptedBytes, 
                    entropy, 
                    DataProtectionScope.LocalMachine
                );
                
                return Encoding.UTF8.GetString(decryptedBytes);
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Failed to decrypt credentials: {ex.Message}", "SecureCredentialLoader", LogLevel.Error);
                throw new InvalidOperationException($"Failed to decrypt credentials. This may indicate a deployment or environment mismatch: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Gets the current environment for credential loading
        /// </summary>
        public string Environment => _environment;

        /// <summary>
        /// Checks if credentials are available and accessible
        /// </summary>
        /// <returns>True if credentials can be loaded and are valid</returns>
        public bool AreCredentialsAvailable()
        {
            try
            {
                var credentials = LoadGoogleCredentials();
                return ValidateCredentials(credentials);
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>
    /// Factory for creating SecureCredentialLoader instances
    /// </summary>
    public static class SecureCredentialLoaderFactory
    {
        /// <summary>
        /// Creates a SecureCredentialLoader with environment detection
        /// </summary>
        /// <param name="logger">Logger instance</param>
        /// <returns>Configured SecureCredentialLoader</returns>
        public static SecureCredentialLoader Create(Logger? logger = null)
        {
            // Detect environment from various sources
            var environment = DetectEnvironment();
            return new SecureCredentialLoader(logger, environment);
        }

        private static string DetectEnvironment()
        {
            // Check environment variable first
            var envVar = Environment.GetEnvironmentVariable("TAKTIS_ENVIRONMENT");
            if (!string.IsNullOrEmpty(envVar))
            {
                return envVar.ToLowerInvariant();
            }

            // Check if we're running in development
            var isDevelopment = Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT") == "Development" ||
                               File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "service-credentials.json"));
            
            if (isDevelopment)
            {
                return "development";
            }

            // Check for staging indicators
            var appName = System.Reflection.Assembly.GetExecutingAssembly().Location;
            if (appName.Contains("staging", StringComparison.OrdinalIgnoreCase))
            {
                return "staging";
            }

            // Default to production
            return "production";
        }
    }
}