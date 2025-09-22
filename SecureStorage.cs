using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace TaktisLiteDLP
{
    /// <summary>
    /// Provides secure storage for sensitive data using Windows DPAPI encryption
    /// Data is encrypted and bound to the current machine and user
    /// </summary>
    public static class SecureStorage
    {
        private const string StorageDirectory = "TaktisLiteDLP";
        private const string SecureFileName = "secure_data.dat";
        private const string DataMagicHeader = "TKTDLP_SECURE_V1";

        /// <summary>
        /// Encrypted data container
        /// </summary>
        private class SecureDataContainer
        {
            public string MagicHeader { get; set; } = DataMagicHeader;
            public string MachineId { get; set; } = string.Empty;
            public string EncryptedData { get; set; } = string.Empty;
            public DateTime CreatedUtc { get; set; }
            public DateTime LastAccessUtc { get; set; }
            public string DataType { get; set; } = string.Empty;
        }

        /// <summary>
        /// Serial key data structure for secure storage
        /// </summary>
        public class SecureSerialKeyData
        {
            public string SerialKey { get; set; } = string.Empty;
            public DateTime ValidationDate { get; set; }
            public string MachineId { get; set; } = string.Empty;
            public string UsedBy { get; set; } = string.Empty;
            public string ProductVersion { get; set; } = string.Empty;
            public bool IsLegacyKey { get; set; }
            public string? CustomerEmail { get; set; }
            public string? CompanyName { get; set; }
            public DateTime ExpirationDate { get; set; } = DateTime.MaxValue;
        }

        /// <summary>
        /// Stores serial key data securely using DPAPI encryption
        /// </summary>
        /// <param name="serialKeyData">The serial key data to store</param>
        /// <returns>True if storage was successful</returns>
        public static bool StoreSerialKey(SecureSerialKeyData serialKeyData)
        {
            try
            {
                // Ensure the machine ID is current
                serialKeyData.MachineId = MachineIdentifier.GetMachineId();
                
                return StoreSecureData("SerialKey", serialKeyData);
            }
            catch (Exception ex)
            {
                // Log error but don't expose details
                System.Diagnostics.Debug.WriteLine($"Failed to store serial key: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Retrieves securely stored serial key data
        /// </summary>
        /// <returns>Serial key data if found and valid, null otherwise</returns>
        public static SecureSerialKeyData? RetrieveSerialKey()
        {
            try
            {
                var data = RetrieveSecureData<SecureSerialKeyData>("SerialKey");
                if (data == null)
                    return null;

                // Validate machine ID
                if (!MachineIdentifier.ValidateMachineId(data.MachineId))
                {
                    // Machine ID doesn't match - data may have been copied from another machine
                    DeleteSerialKey(); // Clean up invalid data
                    return null;
                }

                // Check if data has expired
                if (data.ExpirationDate != DateTime.MaxValue && data.ExpirationDate < DateTime.Now)
                {
                    DeleteSerialKey(); // Clean up expired data
                    return null;
                }

                return data;
            }
            catch (Exception ex)
            {
                // Log error but don't expose details
                System.Diagnostics.Debug.WriteLine($"Failed to retrieve serial key: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// Checks if a valid serial key is stored
        /// </summary>
        /// <returns>True if a valid serial key exists</returns>
        public static bool HasValidSerialKey()
        {
            return RetrieveSerialKey() != null;
        }

        /// <summary>
        /// Deletes stored serial key data
        /// </summary>
        /// <returns>True if deletion was successful</returns>
        public static bool DeleteSerialKey()
        {
            return DeleteSecureData("SerialKey");
        }

        /// <summary>
        /// Updates the last access time for stored serial key data
        /// </summary>
        public static void UpdateLastAccess()
        {
            try
            {
                var data = RetrieveSerialKey();
                if (data != null)
                {
                    // Re-store with updated access time
                    StoreSerialKey(data);
                }
            }
            catch
            {
                // Ignore errors during access time updates
            }
        }

        #region Generic Secure Storage Methods

        /// <summary>
        /// Stores any serializable object securely
        /// </summary>
        /// <typeparam name="T">Type of object to store</typeparam>
        /// <param name="key">Storage key</param>
        /// <param name="data">Data to store</param>
        /// <returns>True if storage was successful</returns>
        public static bool StoreSecureData<T>(string key, T data)
        {
            try
            {
                var storagePath = GetStorageFilePath(key);
                EnsureStorageDirectoryExists();

                // Serialize the data
                var jsonData = JsonSerializer.Serialize(data, new JsonSerializerOptions
                {
                    WriteIndented = false,
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase
                });

                // Encrypt using DPAPI (machine and user specific)
                var encryptedBytes = ProtectedData.Protect(
                    Encoding.UTF8.GetBytes(jsonData),
                    GetAdditionalEntropy(),
                    DataProtectionScope.CurrentUser
                );

                // Create container with metadata
                var container = new SecureDataContainer
                {
                    MachineId = MachineIdentifier.GetMachineId(),
                    EncryptedData = Convert.ToBase64String(encryptedBytes),
                    CreatedUtc = DateTime.UtcNow,
                    LastAccessUtc = DateTime.UtcNow,
                    DataType = typeof(T).Name
                };

                // Serialize and save container
                var containerJson = JsonSerializer.Serialize(container, new JsonSerializerOptions
                {
                    WriteIndented = true,
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase
                });

                File.WriteAllText(storagePath, containerJson, Encoding.UTF8);

                // Set file attributes to hide it
                File.SetAttributes(storagePath, FileAttributes.Hidden | FileAttributes.System);

                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Retrieves securely stored data
        /// </summary>
        /// <typeparam name="T">Type of object to retrieve</typeparam>
        /// <param name="key">Storage key</param>
        /// <returns>Retrieved data or null if not found/invalid</returns>
        public static T? RetrieveSecureData<T>(string key) where T : class
        {
            try
            {
                var storagePath = GetStorageFilePath(key);
                if (!File.Exists(storagePath))
                    return null;

                // Read and deserialize container
                var containerJson = File.ReadAllText(storagePath, Encoding.UTF8);
                var container = JsonSerializer.Deserialize<SecureDataContainer>(containerJson, new JsonSerializerOptions
                {
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase
                });

                if (container == null || container.MagicHeader != DataMagicHeader)
                    return null;

                // Validate machine ID
                if (!MachineIdentifier.ValidateMachineId(container.MachineId))
                    return null;

                // Decrypt the data
                var encryptedBytes = Convert.FromBase64String(container.EncryptedData);
                var decryptedBytes = ProtectedData.Unprotect(
                    encryptedBytes,
                    GetAdditionalEntropy(),
                    DataProtectionScope.CurrentUser
                );

                var jsonData = Encoding.UTF8.GetString(decryptedBytes);
                var data = JsonSerializer.Deserialize<T>(jsonData, new JsonSerializerOptions
                {
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase
                });

                // Update last access time
                if (data != null)
                {
                    container.LastAccessUtc = DateTime.UtcNow;
                    var updatedContainerJson = JsonSerializer.Serialize(container, new JsonSerializerOptions
                    {
                        WriteIndented = true,
                        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
                    });
                    File.WriteAllText(storagePath, updatedContainerJson, Encoding.UTF8);
                }

                return data;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Deletes securely stored data
        /// </summary>
        /// <param name="key">Storage key</param>
        /// <returns>True if deletion was successful</returns>
        public static bool DeleteSecureData(string key)
        {
            try
            {
                var storagePath = GetStorageFilePath(key);
                if (File.Exists(storagePath))
                {
                    // Remove hidden/system attributes before deletion
                    File.SetAttributes(storagePath, FileAttributes.Normal);
                    File.Delete(storagePath);
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Checks if secure data exists for a given key
        /// </summary>
        /// <param name="key">Storage key</param>
        /// <returns>True if data exists</returns>
        public static bool HasSecureData(string key)
        {
            try
            {
                var storagePath = GetStorageFilePath(key);
                return File.Exists(storagePath);
            }
            catch
            {
                return false;
            }
        }

        #endregion

        #region Private Helper Methods

        private static string GetStorageDirectory()
        {
            var appDataPath = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(appDataPath, StorageDirectory);
        }

        private static string GetStorageFilePath(string key)
        {
            var safeKey = string.Join("_", key.Split(Path.GetInvalidFileNameChars()));
            return Path.Combine(GetStorageDirectory(), $"{safeKey}_{SecureFileName}");
        }

        private static void EnsureStorageDirectoryExists()
        {
            var directory = GetStorageDirectory();
            if (!Directory.Exists(directory))
            {
                var dirInfo = Directory.CreateDirectory(directory);
                // Hide the directory
                dirInfo.Attributes |= FileAttributes.Hidden;
            }
        }

        private static byte[] GetAdditionalEntropy()
        {
            // Use machine-specific entropy to make encryption machine-bound
            var entropy = $"TaktisLiteDLP_{MachineIdentifier.GetMachineId()}_{Environment.MachineName}";
            return Encoding.UTF8.GetBytes(entropy);
        }

        #endregion

        /// <summary>
        /// Gets information about the secure storage system
        /// </summary>
        /// <returns>Storage information string</returns>
        public static string GetStorageInfo()
        {
            var info = new StringBuilder();
            info.AppendLine($"Storage Directory: {GetStorageDirectory()}");
            info.AppendLine($"Directory Exists: {Directory.Exists(GetStorageDirectory())}");
            info.AppendLine($"Serial Key Stored: {HasValidSerialKey()}");
            
            var serialKeyData = RetrieveSerialKey();
            if (serialKeyData != null)
            {
                info.AppendLine($"Serial Key Validation Date: {serialKeyData.ValidationDate}");
                info.AppendLine($"Machine ID Match: {MachineIdentifier.ValidateMachineId(serialKeyData.MachineId)}");
                info.AppendLine($"Is Legacy Key: {serialKeyData.IsLegacyKey}");
                info.AppendLine($"Used By: {serialKeyData.UsedBy}");
                if (serialKeyData.ExpirationDate != DateTime.MaxValue)
                    info.AppendLine($"Expiration: {serialKeyData.ExpirationDate}");
            }
            
            return info.ToString();
        }

        /// <summary>
        /// Performs cleanup of old or invalid secure storage files
        /// </summary>
        /// <returns>Number of files cleaned up</returns>
        public static int CleanupOldStorage()
        {
            int cleanedCount = 0;
            try
            {
                var storageDir = GetStorageDirectory();
                if (!Directory.Exists(storageDir))
                    return 0;

                var files = Directory.GetFiles(storageDir, $"*_{SecureFileName}");
                var cutoffDate = DateTime.UtcNow.AddDays(-90); // Clean files older than 90 days

                foreach (var file in files)
                {
                    try
                    {
                        var fileInfo = new FileInfo(file);
                        if (fileInfo.CreationTimeUtc < cutoffDate)
                        {
                            // Try to read and validate the file
                            var content = File.ReadAllText(file, Encoding.UTF8);
                            var container = JsonSerializer.Deserialize<SecureDataContainer>(content, new JsonSerializerOptions
                            {
                                PropertyNamingPolicy = JsonNamingPolicy.CamelCase
                            });

                            // If file is invalid or from different machine, delete it
                            if (container == null || 
                                container.MagicHeader != DataMagicHeader ||
                                !MachineIdentifier.ValidateMachineId(container.MachineId))
                            {
                                File.SetAttributes(file, FileAttributes.Normal);
                                File.Delete(file);
                                cleanedCount++;
                            }
                        }
                    }
                    catch
                    {
                        // If we can't read the file, it's probably corrupt - delete it
                        try
                        {
                            File.SetAttributes(file, FileAttributes.Normal);
                            File.Delete(file);
                            cleanedCount++;
                        }
                        catch
                        {
                            // Ignore deletion errors
                        }
                    }
                }
            }
            catch
            {
                // Ignore cleanup errors
            }

            return cleanedCount;
        }
    }
}