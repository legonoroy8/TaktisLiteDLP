using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace TaktisLiteDLP
{
    /// <summary>
    /// Provides secure storage for sensitive data using Windows DPAPI encryption
    /// V1: DPAPI CurrentUser + dynamic entropy (MachineId) — legacy
    /// V2: DPAPI LocalMachine + no entropy — preferred (stable across users)
    /// </summary>
    public static class SecureStorage
    {
        private const string StorageDirectory = "TaktisLiteDLP";
        private const string SecureFileName = "secure_data.dat"; // V1 legacy file name
        private const string DataMagicHeader = "TKTDLP_SECURE_V1"; // legacy header

        // V2 constants
        private const string DataMagicHeaderV2 = "TKTDLP_SECURE_V2";
        private const string CryptoVersionV2 = "DPAPI_LM_V2";
        private const string SecureFileNameV2 = "SerialKey_v2.dpapi";

        /// <summary>
        /// Encrypted data container (V1 and V2)
        /// </summary>
        private class SecureDataContainer
        {
            public string MagicHeader { get; set; } = DataMagicHeader;
            public string MachineId { get; set; } = string.Empty;
            public string EncryptedData { get; set; } = string.Empty;
            public DateTime CreatedUtc { get; set; }
            public DateTime LastAccessUtc { get; set; }
            public string DataType { get; set; } = string.Empty;
            public string? CryptoVersion { get; set; } // V2: DPAPI_LM_V2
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
            // Legacy entry point (kept for backward source compatibility) — redirect to V2
            return StoreSerialKeyV2(serialKeyData);
        }

        /// <summary>
        /// Stores serial key data securely using DPAPI LocalMachine (V2)
        /// </summary>
        public static bool StoreSerialKeyV2(SecureSerialKeyData serialKeyData)
        {
            try
            {
                // Ensure the machine ID is current (stored as metadata only)
                serialKeyData.MachineId = MachineIdentifier.GetMachineId();
                
                return StoreSecureDataV2("SerialKey", serialKeyData);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[SecureStorage V2] Failed to store serial key: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Retrieves securely stored serial key data
        /// </summary>
        /// <returns>Serial key data if found and valid, null otherwise</returns>
        public static SecureSerialKeyData? RetrieveSerialKey()
        {
            // Legacy entry point — now returns V2 only
            return RetrieveSerialKeyV2();
        }

        /// <summary>
        /// Retrieves securely stored serial key data (V2 only)
        /// </summary>
        public static SecureSerialKeyData? RetrieveSerialKeyV2()
        {
            try
            {
                System.Diagnostics.Debug.WriteLine($"[SecureStorage V2] Starting RetrieveSerialKeyV2()");
                var data = RetrieveSecureDataV2<SecureSerialKeyData>("SerialKey");
                if (data == null)
                {
                    System.Diagnostics.Debug.WriteLine($"[SecureStorage] RetrieveSecureData returned null - no data found");
                    return null;
                }
                
                System.Diagnostics.Debug.WriteLine($"[SecureStorage] Data retrieved, validating machine ID");
                System.Diagnostics.Debug.WriteLine($"[SecureStorage] Stored Machine ID: {data.MachineId}");
                
                var currentMachineId = MachineIdentifier.GetMachineId();
                System.Diagnostics.Debug.WriteLine($"[SecureStorage V2] Current Machine ID: {currentMachineId}");

                // For V2, do not block on mismatch — just log for telemetry; device binding is from DPAPI-LM
                if (!MachineIdentifier.ValidateMachineId(data.MachineId))
                {
                    System.Diagnostics.Debug.WriteLine($"[SecureStorage V2] Machine ID mismatch (stored={data.MachineId}, current={currentMachineId})");
                }
                
                System.Diagnostics.Debug.WriteLine($"[SecureStorage V2] Machine ID check completed");

                // Check if data has expired
                if (data.ExpirationDate != DateTime.MaxValue && data.ExpirationDate < DateTime.Now)
                {
                    System.Diagnostics.Debug.WriteLine($"[SecureStorage] Serial key EXPIRED ({data.ExpirationDate}) - deleting expired data");
                    DeleteSerialKey(); // Clean up expired data
                    return null;
                }
                
                System.Diagnostics.Debug.WriteLine($"[SecureStorage] Serial key validation successful - returning data");
                return data;
            }
            catch (Exception ex)
            {
                // Enhanced error logging
                System.Diagnostics.Debug.WriteLine($"[SecureStorage] Exception in RetrieveSerialKey: {ex.Message}");
                System.Diagnostics.Debug.WriteLine($"[SecureStorage] Exception stack trace: {ex.StackTrace}");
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
            // Redirect to V2
            return DeleteSecureDataV2("SerialKey");
        }

        /// <summary>
        /// Updates the last access time for stored serial key data
        /// </summary>
        public static void UpdateLastAccess()
        {
            try
            {
                var data = RetrieveSerialKeyV2();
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
            // Legacy V1 writer (kept for reference). Not used by new flows.
            try
            {
                var storagePath = GetStorageFilePath_V1(key);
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
        /// V2 writer: DPAPI LocalMachine, no entropy, new file and header
        /// </summary>
        public static bool StoreSecureDataV2<T>(string key, T data)
        {
            try
            {
                var storagePath = GetStorageFilePath_V2(key);
                EnsureStorageDirectoryExists();

                // Serialize the data (payload)
                var jsonData = JsonSerializer.Serialize(data, new JsonSerializerOptions
                {
                    WriteIndented = false,
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase
                });

                // Encrypt using DPAPI LocalMachine without entropy
                var encryptedBytes = ProtectedData.Protect(
                    Encoding.UTF8.GetBytes(jsonData),
                    null,
                    DataProtectionScope.LocalMachine
                );

                // Create container with metadata
                var container = new SecureDataContainer
                {
                    MagicHeader = DataMagicHeaderV2,
                    CryptoVersion = CryptoVersionV2,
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

                // Atomic write: write to temp then move
                var tmp = storagePath + ".tmp";
                File.WriteAllText(tmp, containerJson, Encoding.UTF8);
                if (File.Exists(storagePath)) File.SetAttributes(storagePath, FileAttributes.Normal);
                if (File.Exists(storagePath)) File.Delete(storagePath);
                File.Move(tmp, storagePath);

                File.SetAttributes(storagePath, FileAttributes.Hidden | FileAttributes.System);
                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[SecureStorage V2] StoreSecureDataV2 error: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// V2 reader: DPAPI LocalMachine, no entropy
        /// </summary>
        public static T? RetrieveSecureDataV2<T>(string key) where T : class
        {
            try
            {
                System.Diagnostics.Debug.WriteLine($"[SecureStorage V2] RetrieveSecureDataV2<{typeof(T).Name}>('{key}')");
                
                var storagePath = GetStorageFilePath_V2(key);
                System.Diagnostics.Debug.WriteLine($"[SecureStorage V2] Storage path: {storagePath}");
                
                if (!File.Exists(storagePath))
                {
                    System.Diagnostics.Debug.WriteLine($"[SecureStorage V2] File does not exist at: {storagePath}");
                    return null;
                }
                
                System.Diagnostics.Debug.WriteLine($"[SecureStorage V2] File exists, reading container JSON");

                // Read and deserialize container
                var containerJson = File.ReadAllText(storagePath, Encoding.UTF8);
                var container = JsonSerializer.Deserialize<SecureDataContainer>(containerJson, new JsonSerializerOptions
                {
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase
                });

                if (container == null || container.MagicHeader != DataMagicHeaderV2)
                {
                    System.Diagnostics.Debug.WriteLine($"[SecureStorage V2] Invalid container or magic header mismatch");
                    return null;
                }
                
                System.Diagnostics.Debug.WriteLine($"[SecureStorage V2] Container valid, attempting DPAPI LocalMachine decryption");

                // Decrypt the data using LocalMachine scope, no entropy
                var encryptedBytes = Convert.FromBase64String(container.EncryptedData);
                var decryptedBytes = ProtectedData.Unprotect(
                    encryptedBytes,
                    null,
                    DataProtectionScope.LocalMachine
                );
                
                System.Diagnostics.Debug.WriteLine($"[SecureStorage V2] DPAPI decryption successful, deserializing JSON");

                var jsonData = Encoding.UTF8.GetString(decryptedBytes);
                var data = JsonSerializer.Deserialize<T>(jsonData, new JsonSerializerOptions
                {
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase
                });
                
                if (data != null)
                {
                    System.Diagnostics.Debug.WriteLine($"[SecureStorage V2] Data deserialization successful");
                }
                else
                {
                    System.Diagnostics.Debug.WriteLine($"[SecureStorage V2] Data deserialization returned null");
                }

                return data;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[SecureStorage V2] Exception in RetrieveSecureDataV2<{typeof(T).Name}>: {ex.Message}");
                System.Diagnostics.Debug.WriteLine($"[SecureStorage V2] Exception type: {ex.GetType().Name}");
                return null;
            }
        }

        /// <summary>
        /// Retrieves securely stored data (V1 legacy)
        /// </summary>
        /// <typeparam name="T">Type of object to retrieve</typeparam>
        /// <param name="key">Storage key</param>
        /// <returns>Retrieved data or null if not found/invalid</returns>
        public static T? RetrieveSecureData<T>(string key) where T : class
        {
            // Legacy V1 reader
            try
            {
                System.Diagnostics.Debug.WriteLine($"[SecureStorage] RetrieveSecureData<{typeof(T).Name}>('{key}')");
                
                var storagePath = GetStorageFilePath_V1(key);
                System.Diagnostics.Debug.WriteLine($"[SecureStorage] Storage path: {storagePath}");
                
                if (!File.Exists(storagePath))
                {
                    System.Diagnostics.Debug.WriteLine($"[SecureStorage] File does not exist at: {storagePath}");
                    return null;
                }
                
                System.Diagnostics.Debug.WriteLine($"[SecureStorage] File exists, reading container JSON");

                // Read and deserialize container
                var containerJson = File.ReadAllText(storagePath, Encoding.UTF8);
                var container = JsonSerializer.Deserialize<SecureDataContainer>(containerJson, new JsonSerializerOptions
                {
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase
                });

                if (container == null || container.MagicHeader != DataMagicHeader)
                {
                    System.Diagnostics.Debug.WriteLine($"[SecureStorage] Invalid container or magic header");
                    return null;
                }
                
                System.Diagnostics.Debug.WriteLine($"[SecureStorage] Container valid, checking machine ID");
                System.Diagnostics.Debug.WriteLine($"[SecureStorage] Container Machine ID: {container.MachineId}");

                // Validate machine ID
                if (!MachineIdentifier.ValidateMachineId(container.MachineId))
                {
                    System.Diagnostics.Debug.WriteLine($"[SecureStorage] Machine ID validation failed in container");
                    return null;
                }
                
                System.Diagnostics.Debug.WriteLine($"[SecureStorage] Machine ID valid, attempting DPAPI decryption");

                // Decrypt the data (V1)
                var encryptedBytes = Convert.FromBase64String(container.EncryptedData);
                var decryptedBytes = ProtectedData.Unprotect(
                    encryptedBytes,
                    GetAdditionalEntropy(),
                    DataProtectionScope.CurrentUser
                );
                
                System.Diagnostics.Debug.WriteLine($"[SecureStorage] DPAPI decryption successful, deserializing JSON");

                var jsonData = Encoding.UTF8.GetString(decryptedBytes);
                var data = JsonSerializer.Deserialize<T>(jsonData, new JsonSerializerOptions
                {
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase
                });
                
                if (data != null)
                {
                    System.Diagnostics.Debug.WriteLine($"[SecureStorage] Data deserialization successful");
                    
                    // Update last access time
                    container.LastAccessUtc = DateTime.UtcNow;
                    var updatedContainerJson = JsonSerializer.Serialize(container, new JsonSerializerOptions
                    {
                        WriteIndented = true,
                        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
                    });
                    File.WriteAllText(storagePath, updatedContainerJson, Encoding.UTF8);
                }
                else
                {
                    System.Diagnostics.Debug.WriteLine($"[SecureStorage] Data deserialization returned null");
                }

                return data;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[SecureStorage] Exception in RetrieveSecureData<{typeof(T).Name}>: {ex.Message}");
                System.Diagnostics.Debug.WriteLine($"[SecureStorage] Exception stack trace: {ex.StackTrace}");
                return null;
            }
        }

        /// <summary>
        /// Deletes securely stored data (V1 legacy)
        /// </summary>
        public static bool DeleteSecureData(string key)
        {
            try
            {
                var storagePath = GetStorageFilePath_V1(key);
                if (File.Exists(storagePath))
                {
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
        /// Deletes V2 data
        /// </summary>
        public static bool DeleteSecureDataV2(string key)
        {
            try
            {
                var storagePath = GetStorageFilePath_V2(key);
                if (File.Exists(storagePath))
                {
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
                var storagePath = GetStorageFilePath_V1(key);
                return File.Exists(storagePath);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// V2 existence check
        /// </summary>
        public static bool HasSecureDataV2(string key)
        {
            try
            {
                var storagePath = GetStorageFilePath_V2(key);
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

        private static string GetStorageFilePath_V1(string key)
        {
            var safeKey = string.Join("_", key.Split(Path.GetInvalidFileNameChars()));
            return Path.Combine(GetStorageDirectory(), $"{safeKey}_{SecureFileName}");
        }

        private static string GetStorageFilePath_V2(string key)
        {
            // V2 uses a single file name regardless of key to avoid legacy collisions
            return Path.Combine(GetStorageDirectory(), SecureFileNameV2);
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
            // Legacy V1 entropy (kept for potential tooling use). Not used by V2.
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
            info.AppendLine($"Serial Key Stored (V2): {HasValidSerialKey()}");
            
            var serialKeyData = RetrieveSerialKeyV2();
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

                var files = Directory.GetFiles(storageDir, $"*_{SecureFileName}"); // legacy V1 files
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