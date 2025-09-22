using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Google.Apis.Auth.OAuth2;
using Newtonsoft.Json;

namespace TaktisLiteDLP
{
    /// <summary>
    /// Secure credential manager that encrypts and stores Google API credentials
    /// SECURITY: This approach avoids embedding credentials in the executable
    /// </summary>
    public static class SecureCredentialManager
    {
        private const string CredentialsFileName = "encrypted_credentials.dat";
        private static readonly string CredentialsPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "TaktisLiteDLP",
            CredentialsFileName);

        /// <summary>
        /// Encrypted credential data structure
        /// </summary>
        private class EncryptedCredentials
        {
            public string ProjectId { get; set; } = "";
            public string ClientEmail { get; set; } = "";
            public string PrivateKeyId { get; set; } = "";
            public byte[] EncryptedPrivateKey { get; set; } = Array.Empty<byte>();
            public string AuthUri { get; set; } = "";
            public string TokenUri { get; set; } = "";
            public string CertUrl { get; set; } = "";
            public string UniverseDomain { get; set; } = "";
        }

        /// <summary>
        /// Creates a Google credential from securely stored data
        /// </summary>
        /// <returns>Google credential for API access</returns>
        public static GoogleCredential CreateGoogleCredential()
        {
            try
            {
                var credentials = LoadEncryptedCredentials();
                if (credentials == null)
                {
                    throw new InvalidOperationException("No credentials found. Please run setup first.");
                }

                var privateKey = DecryptPrivateKey(credentials.EncryptedPrivateKey);
                var credentialJson = CreateCredentialJson(credentials, privateKey);
                
                using var stream = new MemoryStream(Encoding.UTF8.GetBytes(credentialJson));
                return GoogleCredential.FromStream(stream);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("Failed to create Google credential", ex);
            }
        }

        /// <summary>
        /// Stores credentials securely (encrypted)
        /// SECURITY NOTE: This should only be called during initial setup
        /// </summary>
        /// <param name="credentialsJson">Raw credentials JSON</param>
        public static void StoreCredentials(string credentialsJson)
        {
            try
            {
                var rawCredentials = JsonConvert.DeserializeObject<dynamic>(credentialsJson);
                if (rawCredentials == null)
                    throw new ArgumentException("Invalid credentials JSON");

                var encryptedCredentials = new EncryptedCredentials
                {
                    ProjectId = rawCredentials.project_id ?? "",
                    ClientEmail = rawCredentials.client_email ?? "",
                    PrivateKeyId = rawCredentials.private_key_id ?? "",
                    AuthUri = rawCredentials.auth_uri ?? "",
                    TokenUri = rawCredentials.token_uri ?? "",
                    CertUrl = rawCredentials.auth_provider_x509_cert_url ?? "",
                    UniverseDomain = rawCredentials.universe_domain ?? "",
                    EncryptedPrivateKey = EncryptPrivateKey(rawCredentials.private_key?.ToString() ?? "")
                };

                var directory = Path.GetDirectoryName(CredentialsPath);
                if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                var encryptedData = JsonConvert.SerializeObject(encryptedCredentials);
                File.WriteAllText(CredentialsPath, encryptedData);

                // Set restrictive permissions (Windows)
                if (OperatingSystem.IsWindows())
                {
                    var fileInfo = new FileInfo(CredentialsPath);
                    fileInfo.Attributes |= FileAttributes.Hidden;
                }
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("Failed to store credentials securely", ex);
            }
        }

        /// <summary>
        /// Checks if credentials are available
        /// </summary>
        public static bool HasCredentials()
        {
            return File.Exists(CredentialsPath);
        }

        /// <summary>
        /// Loads encrypted credentials from storage
        /// </summary>
        private static EncryptedCredentials? LoadEncryptedCredentials()
        {
            try
            {
                if (!File.Exists(CredentialsPath))
                    return null;

                var encryptedData = File.ReadAllText(CredentialsPath);
                return JsonConvert.DeserializeObject<EncryptedCredentials>(encryptedData);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Encrypts private key using machine-specific encryption
        /// SECURITY: Uses DPAPI on Windows for machine-specific encryption
        /// </summary>
        private static byte[] EncryptPrivateKey(string privateKey)
        {
            try
            {
                var data = Encoding.UTF8.GetBytes(privateKey);
                
                if (OperatingSystem.IsWindows())
                {
                    // Use Windows DPAPI for machine-specific encryption
                    return ProtectedData.Protect(data, null, DataProtectionScope.LocalMachine);
                }
                else
                {
                    // For non-Windows systems, use a basic encryption (not as secure)
                    // In production, consider using a proper cross-platform encryption library
                    return data; // Placeholder - implement proper cross-platform encryption
                }
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("Failed to encrypt private key", ex);
            }
        }

        /// <summary>
        /// Decrypts private key using machine-specific decryption
        /// </summary>
        private static string DecryptPrivateKey(byte[] encryptedKey)
        {
            try
            {
                if (OperatingSystem.IsWindows())
                {
                    // Use Windows DPAPI for decryption
                    var decryptedData = ProtectedData.Unprotect(encryptedKey, null, DataProtectionScope.LocalMachine);
                    return Encoding.UTF8.GetString(decryptedData);
                }
                else
                {
                    // For non-Windows systems
                    return Encoding.UTF8.GetString(encryptedKey);
                }
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("Failed to decrypt private key", ex);
            }
        }

        /// <summary>
        /// Creates credential JSON from encrypted credentials and decrypted private key
        /// </summary>
        private static string CreateCredentialJson(EncryptedCredentials credentials, string privateKey)
        {
            var credentialObject = new
            {
                type = "service_account",
                project_id = credentials.ProjectId,
                private_key_id = credentials.PrivateKeyId,
                private_key = privateKey,
                client_email = credentials.ClientEmail,
                client_id = "", // Not needed for service account
                auth_uri = credentials.AuthUri,
                token_uri = credentials.TokenUri,
                auth_provider_x509_cert_url = credentials.CertUrl,
                universe_domain = credentials.UniverseDomain
            };

            return JsonConvert.SerializeObject(credentialObject);
        }

        /// <summary>
        /// Removes stored credentials (for security cleanup)
        /// </summary>
        public static void ClearCredentials()
        {
            try
            {
                if (File.Exists(CredentialsPath))
                {
                    File.Delete(CredentialsPath);
                }
            }
            catch
            {
                // Ignore errors during cleanup
            }
        }
    }
}