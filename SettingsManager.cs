
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using TaktisLiteDLP;

namespace TaktisLiteDLP
{
    /// <summary>
    /// Centralized settings management system that handles configuration persistence,
    /// synchronization between UI and monitoring components, and settings validation.
    /// Addresses Issues #5 and #6 by providing proper settings integration.
    /// </summary>
    public class SettingsManager : IDisposable
    {
        #region Constants and Fields
        
        private static readonly string SettingsFilePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "TaktisLiteDLP", "settings.json");
            
        private static readonly string LogsDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "TaktisLiteDLP", "Logs");
            
        private TaktisSettings _currentSettings;
        private Logger? _logger;
        private readonly object _lockObject = new object();
        
        // Events for settings changes
        public event EventHandler<SettingsChangedEventArgs>? SettingsChanged;
        
        #endregion
        
        #region Singleton Pattern
        
        private static SettingsManager? _instance;
        private static readonly object _instanceLock = new object();
        
        public static SettingsManager Instance
        {
            get
            {
                if (_instance == null)
                {
                    lock (_instanceLock)
                    {
                        _instance ??= new SettingsManager();
                    }
                }
                return _instance;
            }
        }
        
        #endregion
        
        #region Constructor and Initialization
        
        private SettingsManager()
        {
            _currentSettings = new TaktisSettings();
            InitializeLogging();
            LoadSettings();
            
            // Perform startup migration check
            PerformStartupMigration();
        }
        
        private void InitializeLogging()
        {
            try
            {
                _logger = new Logger();
                _logger.LogEvent("SettingsManager initialized", "SettingsManager");
            }
            catch (Exception ex)
            {
                // Failed to initialize logging - continue without it
                System.Diagnostics.Debug.WriteLine($"Failed to initialize SettingsManager logging: {ex.Message}");
            }
        }
        
        /// <summary>
        /// Performs migration tasks on startup for existing installations
        /// </summary>
        private void PerformStartupMigration()
        {
            try
            {
                // Check if we need to migrate from legacy serial key storage
                if (!SecureStorage.HasValidSerialKey())
                {
                    // Check if user has been using the legacy master serial code
                    // We can't directly detect this, but we can prepare for it
                    _logger?.LogEvent("No secure serial key found - legacy migration will occur on first validation", "SettingsManager");
                }
                
                // Clean up any old or invalid secure storage files
                try
                {
                    int cleanedFiles = SecureStorage.CleanupOldStorage();
                    if (cleanedFiles > 0)
                    {
                        _logger?.LogEvent($"Cleaned up {cleanedFiles} old secure storage files", "SettingsManager");
                    }
                }
                catch (Exception ex)
                {
                    _logger?.LogEvent($"Error during storage cleanup: {ex.Message}", "SettingsManager", LogLevel.Warning);
                }
                
                // Validate machine ID consistency
                var machineId = MachineIdentifier.GetMachineId();
                var shortId = MachineIdentifier.GetShortMachineId();
                _logger?.LogEvent($"Machine ID initialized: {shortId}***", "SettingsManager");
                
                _logger?.LogEvent("Startup migration check completed", "SettingsManager");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error during startup migration: {ex.Message}", "SettingsManager", LogLevel.Error);
            }
        }
        
        #endregion
        
        #region Public Properties
        
        /// <summary>
        /// Gets the current settings (read-only copy)
        /// </summary>
        public TaktisSettings CurrentSettings
        {
            get
            {
                lock (_lockObject)
                {
                    return _currentSettings.Clone();
                }
            }
        }
        
        /// <summary>
        /// Gets or sets the master switch state (enables/disables all protection)
        /// </summary>
        public bool MasterSwitchEnabled
        {
            get
            {
                lock (_lockObject)
                {
                    return _currentSettings.MasterSwitchEnabled;
                }
            }
            set
            {
                lock (_lockObject)
                {
                    if (_currentSettings.MasterSwitchEnabled != value)
                    {
                        var oldValue = _currentSettings.MasterSwitchEnabled;
                        _currentSettings.MasterSwitchEnabled = value;
                        
                        _logger?.LogEvent($"Master switch changed from {oldValue} to {value}", "SettingsManager");
                        
                        // Notify listeners of the change
                        SettingsChanged?.Invoke(this, new SettingsChangedEventArgs
                        {
                            SettingName = "MasterSwitchEnabled",
                            OldValue = oldValue,
                            NewValue = value,
                            RequiresRestart = false
                        });
                        
                        // Auto-save critical setting
                        SaveSettings();
                    }
                }
            }
        }
        
        /// <summary>
        /// Gets or sets the last selected vault path (remembers user's choice)
        /// </summary>
        public string LastSelectedVaultPath
        {
            get
            {
                lock (_lockObject)
                {
                    return _currentSettings.DefaultVaultPath ?? string.Empty;
                }
            }
            set
            {
                lock (_lockObject)
                {
                    if (_currentSettings.DefaultVaultPath != value)
                    {
                        var oldValue = _currentSettings.DefaultVaultPath;
                        _currentSettings.DefaultVaultPath = value ?? string.Empty;
                        
                        _logger?.LogEvent($"Last selected vault path updated: {value}", "SettingsManager");
                        
                        // Notify listeners of the change
                        SettingsChanged?.Invoke(this, new SettingsChangedEventArgs
                        {
                            SettingName = "LastSelectedVaultPath",
                            OldValue = oldValue,
                            NewValue = value,
                            RequiresRestart = false
                        });
                        
                        // Auto-save this setting
                        SaveSettings();
                    }
                }
            }
        }
        
        /// <summary>
        /// Gets or sets whether the application should minimize to system tray
        /// </summary>
        public bool MinimizeToTray
        {
            get
            {
                lock (_lockObject)
                {
                    return _currentSettings.MinimizeToTray;
                }
            }
            set
            {
                lock (_lockObject)
                {
                    if (_currentSettings.MinimizeToTray != value)
                    {
                        var oldValue = _currentSettings.MinimizeToTray;
                        _currentSettings.MinimizeToTray = value;
                        
                        _logger?.LogEvent($"MinimizeToTray changed from {oldValue} to {value}", "SettingsManager");
                        
                        SettingsChanged?.Invoke(this, new SettingsChangedEventArgs
                        {
                            SettingName = "MinimizeToTray",
                            OldValue = oldValue,
                            NewValue = value,
                            RequiresRestart = false
                        });
                        
                        SaveSettings();
                    }
                }
            }
        }
        
        /// <summary>
        /// Gets or sets whether the application should show tray notifications
        /// </summary>
        public bool ShowTrayNotifications
        {
            get
            {
                lock (_lockObject)
                {
                    return _currentSettings.ShowTrayNotifications;
                }
            }
            set
            {
                lock (_lockObject)
                {
                    if (_currentSettings.ShowTrayNotifications != value)
                    {
                        var oldValue = _currentSettings.ShowTrayNotifications;
                        _currentSettings.ShowTrayNotifications = value;
                        
                        _logger?.LogEvent($"ShowTrayNotifications changed from {oldValue} to {value}", "SettingsManager");
                        
                        SettingsChanged?.Invoke(this, new SettingsChangedEventArgs
                        {
                            SettingName = "ShowTrayNotifications",
                            OldValue = oldValue,
                            NewValue = value,
                            RequiresRestart = false
                        });
                        
                        SaveSettings();
                    }
                }
            }
        }
        
        /// <summary>
        /// Gets or sets whether the application should close to tray instead of exiting
        /// </summary>
        public bool CloseToTray
        {
            get
            {
                lock (_lockObject)
                {
                    return _currentSettings.CloseToTray;
                }
            }
            set
            {
                lock (_lockObject)
                {
                    if (_currentSettings.CloseToTray != value)
                    {
                        var oldValue = _currentSettings.CloseToTray;
                        _currentSettings.CloseToTray = value;
                        
                        _logger?.LogEvent($"CloseToTray changed from {oldValue} to {value}", "SettingsManager");
                        
                        SettingsChanged?.Invoke(this, new SettingsChangedEventArgs
                        {
                            SettingName = "CloseToTray",
                            OldValue = oldValue,
                            NewValue = value,
                            RequiresRestart = false
                        });
                        
                        SaveSettings();
                    }
                }
            }
        }
        
        /// <summary>
        /// Gets or sets whether the application should start minimized to tray
        /// </summary>
        public bool StartMinimizedToTray
        {
            get
            {
                lock (_lockObject)
                {
                    return _currentSettings.StartMinimizedToTray;
                }
            }
            set
            {
                lock (_lockObject)
                {
                    if (_currentSettings.StartMinimizedToTray != value)
                    {
                        var oldValue = _currentSettings.StartMinimizedToTray;
                        _currentSettings.StartMinimizedToTray = value;
                        
                        _logger?.LogEvent($"StartMinimizedToTray changed from {oldValue} to {value}", "SettingsManager");
                        
                        SettingsChanged?.Invoke(this, new SettingsChangedEventArgs
                        {
                            SettingName = "StartMinimizedToTray",
                            OldValue = oldValue,
                            NewValue = value,
                            RequiresRestart = true
                        });
                        
                        SaveSettings();
                    }
                }
            }
        }
        
        /// <summary>
        /// Gets or sets whether the tray icon should be visible on startup
        /// </summary>
        public bool ShowTrayOnStartup
        {
            get
            {
                lock (_lockObject)
                {
                    return _currentSettings.ShowTrayOnStartup;
                }
            }
            set
            {
                lock (_lockObject)
                {
                    if (_currentSettings.ShowTrayOnStartup != value)
                    {
                        var oldValue = _currentSettings.ShowTrayOnStartup;
                        _currentSettings.ShowTrayOnStartup = value;
                        
                        _logger?.LogEvent($"ShowTrayOnStartup changed from {oldValue} to {value}", "SettingsManager");
                        
                        SettingsChanged?.Invoke(this, new SettingsChangedEventArgs
                        {
                            SettingName = "ShowTrayOnStartup",
                            OldValue = oldValue,
                            NewValue = value,
                            RequiresRestart = false
                        });
                        
                        SaveSettings();
                    }
                }
            }
        }
        
        /// <summary>
        /// Gets or sets whether USB transfer prevention is enabled
        /// </summary>
        public bool UsbTransferPrevention
        {
            get
            {
                lock (_lockObject)
                {
                    return _currentSettings.UsbTransferPrevention;
                }
            }
            set
            {
                lock (_lockObject)
                {
                    if (_currentSettings.UsbTransferPrevention != value)
                    {
                        var oldValue = _currentSettings.UsbTransferPrevention;
                        _currentSettings.UsbTransferPrevention = value;
                        
                        _logger?.LogEvent($"UsbTransferPrevention changed from {oldValue} to {value}", "SettingsManager");
                        
                        SettingsChanged?.Invoke(this, new SettingsChangedEventArgs
                        {
                            SettingName = "UsbTransferPrevention",
                            OldValue = oldValue,
                            NewValue = value,
                            RequiresRestart = true
                        });
                        
                        SaveSettings();
                    }
                }
            }
        }
        
        /// <summary>
        /// Gets the current product version
        /// </summary>
        public string ProductVersion
        {
            get
            {
                try
                {
                    var assembly = System.Reflection.Assembly.GetExecutingAssembly();
                    var version = assembly.GetName().Version;
                    return version?.ToString() ?? "1.0.0.0";
                }
                catch
                {
                    return "1.0.0.0";
                }
            }
        }
        
        /// <summary>
        /// Gets or sets whether to enable screenshot prevention
        /// </summary>
        public bool BluetoothTransferPrevention
        {
            get
            {
                lock (_lockObject)
                {
                    return _currentSettings.BluetoothTransferPrevention;
                }
            }
            set
            {
                lock (_lockObject)
                {
                    if (_currentSettings.BluetoothTransferPrevention != value)
                    {
                        var oldValue = _currentSettings.BluetoothTransferPrevention;
                        _currentSettings.BluetoothTransferPrevention = value;
                        
                        _logger?.LogEvent($"BluetoothTransferPrevention changed from {oldValue} to {value}", "SettingsManager");
                        
                        SettingsChanged?.Invoke(this, new SettingsChangedEventArgs
                        {
                            SettingName = "BluetoothTransferPrevention",
                            OldValue = oldValue,
                            NewValue = value,
                            RequiresRestart = true
                        });
                        
                        SaveSettings();
                    }
                }
            }
        }
        
        #endregion
        
        #region Public Methods - Settings Management
        
        /// <summary>
        /// Updates multiple settings at once and notifies listeners
        /// </summary>
        /// <param name="newSettings">New settings to apply</param>
        public void UpdateSettings(TaktisSettings newSettings)
        {
            lock (_lockObject)
            {
                var oldSettings = _currentSettings.Clone();
                _currentSettings = newSettings.Clone();
                
                _logger?.LogEvent("Settings updated via UpdateSettings()", "SettingsManager");
                
                // Notify of bulk change
                SettingsChanged?.Invoke(this, new SettingsChangedEventArgs
                {
                    SettingName = "BulkUpdate",
                    OldValue = oldSettings,
                    NewValue = _currentSettings.Clone(),
                    RequiresRestart = false
                });
                
                SaveSettings();
            }
        }
        
        /// <summary>
        /// Adds a vault folder to the protected list
        /// </summary>
        /// <param name="vaultPath">Path to add as vault</param>
        public void AddVault(string vaultPath)
        {
            if (string.IsNullOrWhiteSpace(vaultPath))
                return;
                
            lock (_lockObject)
            {
                if (!_currentSettings.VaultFolders.Contains(vaultPath))
                {
                    _currentSettings.VaultFolders.Add(vaultPath);
                    _logger?.LogEvent($"Vault added: {vaultPath}", "SettingsManager");
                    
                    SettingsChanged?.Invoke(this, new SettingsChangedEventArgs
                    {
                        SettingName = "VaultAdded",
                        NewValue = vaultPath
                    });
                    
                    SaveSettings();
                }
            }
        }
        
        /// <summary>
        /// Removes a vault folder from the protected list
        /// </summary>
        /// <param name="vaultPath">Path to remove</param>
        public void RemoveVault(string vaultPath)
        {
            if (string.IsNullOrWhiteSpace(vaultPath))
                return;
                
            lock (_lockObject)
            {
                if (_currentSettings.VaultFolders.Remove(vaultPath))
                {
                    _logger?.LogEvent($"Vault removed: {vaultPath}", "SettingsManager");
                    
                    SettingsChanged?.Invoke(this, new SettingsChangedEventArgs
                    {
                        SettingName = "VaultRemoved",
                        OldValue = vaultPath
                    });
                    
                    SaveSettings();
                }
            }
        }
        
        /// <summary>
        /// Adds a process to the authorized list
        /// </summary>
        /// <param name="processPath">Process executable path or name</param>
        public void AddAuthorizedProcess(string processPath)
        {
            if (string.IsNullOrWhiteSpace(processPath))
                return;
                
            lock (_lockObject)
            {
                if (!_currentSettings.AuthorizedProcesses.Contains(processPath.ToLowerInvariant()))
                {
                    _currentSettings.AuthorizedProcesses.Add(processPath.ToLowerInvariant());
                    _logger?.LogEvent($"Process authorized: {processPath}", "SettingsManager");
                    
                    SettingsChanged?.Invoke(this, new SettingsChangedEventArgs
                    {
                        SettingName = "ProcessAuthorized",
                        NewValue = processPath
                    });
                    
                    SaveSettings();
                }
            }
        }
        
        /// <summary>
        /// Removes a process from the authorized list
        /// </summary>
        /// <param name="processPath">Process executable path or name</param>
        public void RemoveAuthorizedProcess(string processPath)
        {
            if (string.IsNullOrWhiteSpace(processPath))
                return;
                
            lock (_lockObject)
            {
                if (_currentSettings.AuthorizedProcesses.Remove(processPath.ToLowerInvariant()))
                {
                    _logger?.LogEvent($"Process authorization removed: {processPath}", "SettingsManager");
                    
                    SettingsChanged?.Invoke(this, new SettingsChangedEventArgs
                    {
                        SettingName = "ProcessDeauthorized",
                        OldValue = processPath
                    });
                    
                    SaveSettings();
                }
            }
        }
        
        /// <summary>
        /// Checks if a process is in the authorized list
        /// </summary>
        /// <param name="processPath">Process executable path or name</param>
        /// <returns>True if the process is authorized</returns>
        public bool IsProcessAuthorized(string processPath)
        {
            if (string.IsNullOrWhiteSpace(processPath))
                return false;
                
            lock (_lockObject)
            {
                return _currentSettings.AuthorizedProcesses.Contains(processPath.ToLowerInvariant()) ||
                       _currentSettings.AuthorizedProcesses.Contains(Path.GetFileNameWithoutExtension(processPath).ToLowerInvariant());
            }
        }
        
        /// <summary>
        /// Saves a process as authorized in both the authorized list and monitoring lists
        /// This is used when user clicks "Save as Authorized Process" in violation alerts
        /// </summary>
        /// <param name="processPath">Process executable path or name</param>
        /// <param name="violationType">Type of violation (file access or clipboard)</param>
        public void SaveProcessAsAuthorized(string processPath, string violationType = "all")
        {
            if (string.IsNullOrWhiteSpace(processPath))
                return;
                
            lock (_lockObject)
            {
                var processName = Path.GetFileNameWithoutExtension(processPath).ToLowerInvariant();
                bool changesMode = false;
                
                // Add to authorized processes
                if (!_currentSettings.AuthorizedProcesses.Contains(processPath.ToLowerInvariant()))
                {
                    _currentSettings.AuthorizedProcesses.Add(processPath.ToLowerInvariant());
                    changesMode = true;
                }
                
                // Add to appropriate monitoring lists based on violation type
                if (violationType == "all" || violationType == "file")
                {
                    // Add to file-related monitoring lists if not already present
                    if (!_currentSettings.FileProcessesBlacklist.Contains(processName))
                    {
                        _currentSettings.FileProcessesBlacklist.Add(processName);
                        changesMode = true;
                    }
                    
                    if (!_currentSettings.FileHandlersMonitoringList.Contains(processName))
                    {
                        _currentSettings.FileHandlersMonitoringList.Add(processName);
                        changesMode = true;
                    }
                }
                
                if (violationType == "all" || violationType == "clipboard")
                {
                    // Add to clipboard monitoring list if not already present
                    if (!_currentSettings.ClipboardVaultProcessesBlacklist.Contains(processName))
                    {
                        _currentSettings.ClipboardVaultProcessesBlacklist.Add(processName);
                        changesMode = true;
                    }
                }
                
                if (changesMode)
                {
                    _logger?.LogEvent($"Process saved as authorized: {processPath} (type: {violationType})", "SettingsManager");
                    
                    SettingsChanged?.Invoke(this, new SettingsChangedEventArgs
                    {
                        SettingName = "ProcessSavedAsAuthorized",
                        NewValue = new { ProcessPath = processPath, ViolationType = violationType }
                    });
                    
                    SaveSettings();
                }
            }
        }
        
        #endregion
        
        #region Public Methods - Password Management
        
        /// <summary>
        /// Sets a new password with secure hashing
        /// </summary>
        /// <param name="password">Plain text password</param>
        /// <returns>True if password was set successfully</returns>
        public bool SetPassword(string password)
        {
            if (string.IsNullOrEmpty(password))
                return false;
                
            try
            {
                lock (_lockObject)
                {
                    // Generate a new salt
                    byte[] saltBytes = new byte[16];
                    using (var rng = System.Security.Cryptography.RandomNumberGenerator.Create())
                    {
                        rng.GetBytes(saltBytes);
                    }
                    
                    // Hash the password with the salt
                    string salt = Convert.ToBase64String(saltBytes);
                    string hash = HashPassword(password, salt);
                    
                    _currentSettings.PasswordSalt = salt;
                    _currentSettings.PasswordHash = hash;
                    _currentSettings.IsPasswordSet = true;
                    
                    SaveSettings();
                    _logger?.LogEvent("Password set successfully", "SettingsManager");
                    
                    return true;
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error setting password: {ex.Message}", "SettingsManager", LogLevel.Error);
                return false;
            }
        }
        
        /// <summary>
        /// Changes the existing password
        /// </summary>
        /// <param name="currentPassword">Current password</param>
        /// <param name="newPassword">New password</param>
        /// <returns>True if password was changed successfully</returns>
        public bool ChangePassword(string currentPassword, string newPassword)
        {
            if (!ValidatePassword(currentPassword))
                return false;
                
            return SetPassword(newPassword);
        }
        
        /// <summary>
        /// Validates a password against the stored hash
        /// </summary>
        /// <param name="password">Plain text password to validate</param>
        /// <returns>True if password is correct</returns>
        public bool ValidatePassword(string password)
        {
            if (string.IsNullOrEmpty(password))
                return false;
                
            lock (_lockObject)
            {
                if (!_currentSettings.IsPasswordSet)
                    return false;
                    
                string hash = HashPassword(password, _currentSettings.PasswordSalt);
                return hash == _currentSettings.PasswordHash;
            }
        }
        
        /// <summary>
        /// Clears the password (for forget password scenario)
        /// </summary>
        public void ClearPassword()
        {
            lock (_lockObject)
            {
                _currentSettings.PasswordHash = string.Empty;
                _currentSettings.PasswordSalt = string.Empty;
                _currentSettings.IsPasswordSet = false;
                
                SaveSettings();
                _logger?.LogEvent("Password cleared", "SettingsManager");
            }
        }
        
        /// <summary>
        /// Checks if a password has been set
        /// </summary>
        /// <returns>True if a password is set</returns>
        public bool IsPasswordSet()
        {
            lock (_lockObject)
            {
                return _currentSettings.IsPasswordSet;
            }
        }
        
        /// <summary>
        /// Validates the serial code for password recovery and general authorization
        /// Only validates against the securely stored serial code that was saved during setup
        /// </summary>
        /// <param name="inputSerialCode">Serial code entered by user</param>
        /// <returns>True if serial code matches the stored serial code</returns>
        public bool ValidateSerialCode(string inputSerialCode)
        {
            if (string.IsNullOrWhiteSpace(inputSerialCode))
                return false;

            try
            {
                // Only validate against securely stored serial key that was saved during setup
                var secureSerialKeyData = SecureStorage.RetrieveSerialKey();
                if (secureSerialKeyData != null)
                {
                    // Use the secure storage validation
                    string cleanInput = inputSerialCode.Trim().Replace("-", "").ToUpperInvariant();
                    string cleanStored = secureSerialKeyData.SerialKey.Replace("-", "").ToUpperInvariant();
                    
                    bool isValid = cleanInput == cleanStored;
                    
                    if (isValid)
                    {
                        _logger?.LogEvent("Serial code validated successfully using stored serial key", "SettingsManager");
                        SecureStorage.UpdateLastAccess();
                    }
                    else
                    {
                        _logger?.LogEvent("Invalid serial code attempted - does not match stored key", "SettingsManager", LogLevel.Warning);
                    }
                    
                    return isValid;
                }
                else
                {
                    // No stored serial key found - user must complete setup first
                    _logger?.LogEvent("Serial code validation failed - no stored serial key found. Setup required.", "SettingsManager", LogLevel.Warning);
                    return false;
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error during serial code validation: {ex.Message}", "SettingsManager", LogLevel.Error);
                return false;
            }
        }
        
        /// <summary>
        /// Legacy serial code validation for backward compatibility
        /// NOTE: This method is obsolete and should not be used.
        /// Serial codes should only be validated against stored keys from the setup process.
        /// </summary>
        /// <param name="inputSerialCode">Serial code to validate</param>
        /// <returns>True if valid legacy serial code</returns>
        [Obsolete("This method validates against hardcoded legacy serial codes and should not be used. Use ValidateSerialCode() which validates against stored serial keys from setup.")]
        private bool ValidateLegacySerialCode(string inputSerialCode)
        {
            // The legacy master serial code (should be migrated to secure storage)
            const string LEGACY_MASTER_SERIAL_CODE = "00000-00000-00000-00000-00000";
            
            // Compare case-insensitive and remove any extra whitespace
            string cleanInput = inputSerialCode.Trim().ToUpperInvariant();
            string cleanStored = LEGACY_MASTER_SERIAL_CODE.ToUpperInvariant();
            
            bool isValid = cleanInput == cleanStored;
            
            if (isValid)
            {
                _logger?.LogEvent("Serial code validated successfully using legacy method", "SettingsManager");
                
                // Attempt to migrate legacy serial code to secure storage
                TryMigrateLegacySerialCode(LEGACY_MASTER_SERIAL_CODE);
            }
            else
            {
                _logger?.LogEvent("Invalid serial code attempted (legacy validation)", "SettingsManager", LogLevel.Warning);
            }
            
            return isValid;
        }
        
        /// <summary>
        /// Attempts to migrate a legacy serial code to secure storage
        /// </summary>
        /// <param name="legacySerialCode">The legacy serial code to migrate</param>
        private void TryMigrateLegacySerialCode(string legacySerialCode)
        {
            try
            {
                // Only migrate if we don't already have secure storage
                if (!SecureStorage.HasValidSerialKey())
                {
                    var secureData = new SecureStorage.SecureSerialKeyData
                    {
                        SerialKey = legacySerialCode,
                        ValidationDate = DateTime.Now,
                        MachineId = MachineIdentifier.GetMachineId(),
                        UsedBy = Environment.UserName,
                        ProductVersion = GetProductVersion(),
                        IsLegacyKey = true,
                        ExpirationDate = DateTime.MaxValue // Legacy keys don't expire
                    };
                    
                    if (SecureStorage.StoreSerialKey(secureData))
                    {
                        _logger?.LogEvent("Successfully migrated legacy serial code to secure storage", "SettingsManager");
                    }
                    else
                    {
                        _logger?.LogEvent("Failed to migrate legacy serial code to secure storage", "SettingsManager", LogLevel.Warning);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error migrating legacy serial code: {ex.Message}", "SettingsManager", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Resets password using valid serial code (forgot password scenario)
        /// </summary>
        /// <param name="serialCode">Serial code for validation</param>
        /// <returns>True if password was successfully reset</returns>
        public bool ResetPasswordWithSerialCode(string serialCode)
        {
            if (!ValidateSerialCode(serialCode))
                return false;
                
            lock (_lockObject)
            {
                ClearPassword();
                _logger?.LogEvent("Password reset using valid serial code", "SettingsManager");
                return true;
            }
        }
        
        /// <summary>
        /// Stores a validated serial key securely using the SecureStorage system (async version)
        /// </summary>
        /// <param name="serialKey">The validated serial key to store</param>
        /// <param name="record">The serial key record with additional metadata</param>
        /// <returns>True if stored successfully, false otherwise</returns>
        public async Task<bool> StoreValidatedSerialKeyAsync(string serialKey, SerialKeyRecord? record = null)
        {
            return await Task.Run(() => 
            {
                try
                {
                    var secureData = new SecureStorage.SecureSerialKeyData
                    {
                        SerialKey = serialKey,
                        ValidationDate = DateTime.UtcNow,
                        MachineId = MachineIdentifier.GetMachineId(),
                        UsedBy = Environment.UserName,
                        ProductVersion = ProductVersion,
                        IsLegacyKey = record == null,
                        CustomerEmail = record?.CustomerEmail,
                        CompanyName = record?.CompanyName,
                        ExpirationDate = DateTime.MaxValue // No expiration by default
                    };
                    
                    return SecureStorage.StoreSerialKey(secureData);
                }
                catch (Exception ex)
                {
                    _logger?.LogEvent($"Error storing serial key securely: {ex.Message}", "SettingsManager", LogLevel.Error);
                    return false;
                }
            });
        }
        
        /// <summary>
        /// Stores a validated serial key securely using the SecureStorage system
        /// </summary>
        /// <param name="serialKey">The serial key to store</param>
        /// <param name="customerEmail">Optional customer email</param>
        /// <param name="companyName">Optional company name</param>
        /// <param name="expirationDate">Optional expiration date</param>
        /// <returns>True if storage was successful</returns>
        public bool StoreValidatedSerialKey(string serialKey, string? customerEmail = null, string? companyName = null, DateTime? expirationDate = null)
        {
            try
            {
                var secureData = new SecureStorage.SecureSerialKeyData
                {
                    SerialKey = serialKey,
                    ValidationDate = DateTime.Now,
                    MachineId = MachineIdentifier.GetMachineId(),
                    UsedBy = Environment.UserName,
                    ProductVersion = GetProductVersion(),
                    IsLegacyKey = false,
                    CustomerEmail = customerEmail,
                    CompanyName = companyName,
                    ExpirationDate = expirationDate ?? DateTime.MaxValue
                };
                
                bool success = SecureStorage.StoreSerialKey(secureData);
                
                if (success)
                {
                    _logger?.LogEvent($"Serial key stored securely for user: {Environment.UserName}", "SettingsManager");
                }
                else
                {
                    _logger?.LogEvent("Failed to store serial key securely", "SettingsManager", LogLevel.Error);
                }
                
                return success;
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error storing serial key: {ex.Message}", "SettingsManager", LogLevel.Error);
                return false;
            }
        }
        
        /// <summary>
        /// Checks if a valid serial key is stored locally
        /// </summary>
        /// <returns>True if a valid serial key is available</returns>
        public bool HasValidSerialKey()
        {
            return SecureStorage.HasValidSerialKey();
        }
        
        /// <summary>
        /// Retrieves the stored serial key in decrypted form for password recovery operations
        /// </summary>
        /// <returns>The decrypted serial key string if available, null if not found or invalid</returns>
        public string? GetStoredSerialKey()
        {
            try
            {
                var secureData = SecureStorage.RetrieveSerialKey();
                if (secureData == null)
                {
                    _logger?.LogEvent("No serial key found in secure storage", "SettingsManager", LogLevel.Warning);
                    return null;
                }
                
                // Validate the retrieved key is not empty or invalid
                if (string.IsNullOrWhiteSpace(secureData.SerialKey))
                {
                    _logger?.LogEvent("Retrieved serial key is empty or invalid", "SettingsManager", LogLevel.Warning);
                    return null;
                }
                
                _logger?.LogEvent("Serial key retrieved successfully for password recovery", "SettingsManager");
                return secureData.SerialKey;
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error retrieving stored serial key: {ex.Message}", "SettingsManager", LogLevel.Error);
                return null;
            }
        }
        
        /// <summary>
        /// Gets a masked version of the stored serial key for safe display in UI
        /// Shows first group and masks the rest (e.g., "12345-***-***-***-***")
        /// </summary>
        /// <returns>Masked serial key string, or null if no key stored</returns>
        public string? GetMaskedStoredSerialKey()
        {
            try
            {
                var serialKey = GetStoredSerialKey();
                if (string.IsNullOrWhiteSpace(serialKey))
                    return null;
                    
                // Split by dashes and mask all but the first group
                var parts = serialKey.Split('-');
                if (parts.Length >= 2)
                {
                    var masked = parts[0];
                    for (int i = 1; i < parts.Length; i++)
                    {
                        masked += "-***";
                    }
                    return masked;
                }
                
                // Fallback: mask most of the key if not in expected format
                return serialKey.Length > 5 ? 
                    serialKey.Substring(0, 5) + "-***-***-***-***" : 
                    "***-***-***-***-***";
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error creating masked serial key: {ex.Message}", "SettingsManager", LogLevel.Error);
                return "***-***-***-***-***";
            }
        }
        
        /// <summary>
        /// Gets information about the stored serial key (without exposing the key itself)
        /// </summary>
        /// <returns>Serial key information or null if none stored</returns>
        public SecureSerialKeyInfo? GetSerialKeyInfo()
        {
            try
            {
                var secureData = SecureStorage.RetrieveSerialKey();
                if (secureData == null)
                    return null;
                
                return new SecureSerialKeyInfo
                {
                    ValidationDate = secureData.ValidationDate,
                    UsedBy = secureData.UsedBy,
                    ProductVersion = secureData.ProductVersion,
                    IsLegacyKey = secureData.IsLegacyKey,
                    CustomerEmail = secureData.CustomerEmail,
                    CompanyName = secureData.CompanyName,
                    ExpirationDate = secureData.ExpirationDate,
                    MachineId = MachineIdentifier.GetShortMachineId() // Only show short ID for security
                };
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error retrieving serial key info: {ex.Message}", "SettingsManager", LogLevel.Error);
                return null;
            }
        }
        
        /// <summary>
        /// Clears stored serial key data
        /// </summary>
        /// <returns>True if cleared successfully</returns>
        public bool ClearStoredSerialKey()
        {
            try
            {
                bool success = SecureStorage.DeleteSerialKey();
                
                if (success)
                {
                    _logger?.LogEvent("Stored serial key cleared successfully", "SettingsManager");
                }
                else
                {
                    _logger?.LogEvent("Failed to clear stored serial key", "SettingsManager", LogLevel.Warning);
                }
                
                return success;
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error clearing serial key: {ex.Message}", "SettingsManager", LogLevel.Error);
                return false;
            }
        }
        
        /// <summary>
        /// Gets the current product version
        /// </summary>
        /// <returns>Product version string</returns>
        private string GetProductVersion()
        {
            try
            {
                var assembly = System.Reflection.Assembly.GetExecutingAssembly();
                var version = assembly.GetName().Version;
                return version?.ToString() ?? "1.0.0.0";
            }
            catch
            {
                return "1.0.0.0";
            }
        }
        
        /// <summary>
        /// Hashes a password with the given salt using PBKDF2
        /// </summary>
        /// <param name="password">Plain text password</param>
        /// <param name="salt">Salt as base64 string</param>
        /// <returns>Hashed password as base64 string</returns>
        private string HashPassword(string password, string salt)
        {
            using var pbkdf2 = new System.Security.Cryptography.Rfc2898DeriveBytes(
                password,
                Convert.FromBase64String(salt),
                10000);
            byte[] hash = pbkdf2.GetBytes(20);
            return Convert.ToBase64String(hash);
        }
        
        #endregion
        
        #region Public Methods - Settings Persistence
        
        /// <summary>
        /// Loads settings from disk
        /// </summary>
        public void LoadSettings()
        {
            try
            {
                if (File.Exists(SettingsFilePath))
                {
                    string json = File.ReadAllText(SettingsFilePath);
                    
                    // Use same JSON options as SaveSettings to ensure proper deserialization
                    var options = new JsonSerializerOptions
                    {
                        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
                    };
                    
                    var loadedSettings = JsonSerializer.Deserialize<TaktisSettings>(json, options);
                    
                    if (loadedSettings != null)
                    {
                        lock (_lockObject)
                        {
                            _currentSettings = loadedSettings;
                        }
                        
                        _logger?.LogEvent("Settings loaded successfully from disk", "SettingsManager");
                        _logger?.LogEvent($"Loaded DefaultVaultPath: '{loadedSettings.DefaultVaultPath}'", "SettingsManager");
                    }
                }
                else
                {
                    // Create default settings file
                    SaveSettings();
                    _logger?.LogEvent("Created default settings file", "SettingsManager");
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error loading settings: {ex.Message}", "SettingsManager", LogLevel.Error);
                
                // Reset to defaults on error
                lock (_lockObject)
                {
                    _currentSettings = new TaktisSettings();
                }
            }
        }
        
        /// <summary>
        /// Saves current settings to disk
        /// </summary>
        public void SaveSettings()
        {
            try
            {
                // Ensure directory exists
                var settingsDir = Path.GetDirectoryName(SettingsFilePath);
                if (!string.IsNullOrEmpty(settingsDir) && !Directory.Exists(settingsDir))
                {
                    Directory.CreateDirectory(settingsDir);
                }
                
                TaktisSettings settingsToSave;
                lock (_lockObject)
                {
                    settingsToSave = _currentSettings.Clone();
                }
                
                var options = new JsonSerializerOptions
                {
                    WriteIndented = true,
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase
                };
                
                string json = JsonSerializer.Serialize(settingsToSave, options);
                File.WriteAllText(SettingsFilePath, json);
                
                _logger?.LogEvent("Settings saved successfully to disk", "SettingsManager");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error saving settings: {ex.Message}", "SettingsManager", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Resets all settings to defaults and deletes setup completion flag
        /// This simulates a first-time installation scenario
        /// </summary>
        public void ResetAllSettings()
        {
            try
            {
                lock (_lockObject)
                {
                    // Reset to default settings
                    _currentSettings = new TaktisSettings();
                    
                    // Save the reset settings
                    SaveSettings();
                    
                    _logger?.LogEvent("All settings reset to defaults", "SettingsManager", LogLevel.Warning);
                }
                
                // Delete setup completion flag file to simulate first-time run
                var setupFlagFile = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "TaktisLiteDLP", "setup_completed.flag");
                    
                if (File.Exists(setupFlagFile))
                {
                    File.Delete(setupFlagFile);
                    _logger?.LogEvent("Setup completion flag deleted - next run will show setup window", "SettingsManager", LogLevel.Warning);
                }
                
                // Also try to clear any application data directory entirely
                var appDataDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "TaktisLiteDLP");
                    
                if (Directory.Exists(appDataDir))
                {
                    try
                    {
                        Directory.Delete(appDataDir, true);
                        _logger?.LogEvent("Application data directory cleared completely", "SettingsManager", LogLevel.Warning);
                    }
                    catch (Exception ex)
                    {
                        _logger?.LogEvent($"Could not fully clear application data directory: {ex.Message}", "SettingsManager", LogLevel.Warning);
                    }
                }
                
                _logger?.LogEvent("Complete settings reset performed - application will behave as first-time installation", "SettingsManager", LogLevel.Warning);
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error during complete settings reset: {ex.Message}", "SettingsManager", LogLevel.Error);
            }
        }
        
        #endregion
        
        #region IDisposable Implementation
        
        public void Dispose()
        {
            lock (_lockObject)
            {
                // Save settings before disposal
                try
                {
                    SaveSettings();
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Error saving settings during disposal: {ex.Message}");
                }
                
                // Dispose logger
                _logger?.Dispose();
                _logger = null;
            }
            
            GC.SuppressFinalize(this);
        }
        
        #endregion
    }
    
    #region Settings Data Classes
    
    /// <summary>
    /// Main settings data structure
    /// </summary>
    public class TaktisSettings
    {
        public bool MasterSwitchEnabled { get; set; } = true;
        public List<string> VaultFolders { get; set; } = new();
        public string DefaultVaultPath { get; set; } = string.Empty;
        
        // Process management
        public List<string> AuthorizedProcesses { get; set; } = new();
        
        // Configurable process detection arrays with comprehensive Windows application coverage
        public List<string> FileProcessesBlacklist { get; set; } = new() 
        {
            // Windows System Processes
            "explorer", "dwm", "winlogon", "csrss", "services", "svchost", "lsass",
            "conhost", "dllhost", "rundll32", "taskmgr", "mmc", "regedit",
            
            // Text Editors
            "notepad", "wordpad", "notepad++", "code", "sublime_text", "atom",
            "vim", "gvim", "emacs", "brackets", "texteditor", "edit",
            
            // Development Tools  
            "devenv", "blend", "rider", "intellij", "eclipse", "netbeans",
            "androidstudio", "pycharm", "webstorm", "phpstorm", "clion",
            
            // Microsoft Office Suite
            "winword", "excel", "powerpnt", "outlook", "onenote", "teams", 
            "msaccess", "publisher", "visio", "project", "lync", "skype",
            
            // LibreOffice Suite
            "soffice", "libreoffice", "swriter", "scalc", "simpress", "sbase", 
            "sdraw", "smath", "startcenter",
            
            // File Managers
            "totalcmd", "freecommander", "q-dir", "xplorer2", "xyplorer",
            "directoryopus", "windowsfileexplorer"
        };
        
        public List<string> FileHandlersMonitoringList { get; set; } = new()
        {
            // Text and Code Editors
            "notepad", "wordpad", "notepad++", "code", "sublime_text", "atom",
            "vim", "gvim", "emacs", "brackets", "texteditor", "edit",
            
            // Development Environments
            "devenv", "blend", "rider", "intellij", "eclipse", "netbeans",
            "androidstudio", "pycharm", "webstorm", "phpstorm", "clion",
            
            // Office Applications
            "winword", "excel", "powerpnt", "outlook", "onenote", "teams", 
            "msaccess", "publisher", "visio", "project", "lync", "skype",
            "soffice", "libreoffice", "swriter", "scalc", "simpress", "sbase", 
            "sdraw", "smath", "startcenter",
            
            // PDF Viewers and Editors
            "acrord32", "acrobat", "sumatra", "foxit", "foxitreader", "pdf", 
            "reader", "pdfxchange", "nitro", "bluebeam",
            
            // Web Browsers
            "chrome", "firefox", "edge", "msedge", "iexplore", "opera", 
            "brave", "vivaldi", "safari", "chromium",
            
            // File Managers and Utilities
            "explorer", "totalcmd", "freecommander", "q-dir", "xplorer2", 
            "xyplorer", "directoryopus",
            
            // Archive Tools
            "7z", "7zip", "winrar", "winzip", "peazip", "bandizip",
            
            // Media Applications
            "wmplayer", "vlc", "mpc", "potplayer", "kmplayer", "gom",
            "itunes", "spotify", "foobar2000", "aimp",
            
            // Image Viewers and Editors
            "mspaint", "paint", "photoshop", "gimp", "paintnet", "irfanview",
            "faststone", "xnview", "acdsee", "photoviewer"
        };
        
        public List<string> ClipboardVaultProcessesBlacklist { get; set; } = new() 
        {
            // Text and Document Editors
            "notepad", "wordpad", "notepad++", "code", "sublime_text", "atom",
            "vim", "gvim", "emacs", "brackets", "texteditor", "edit",
            
            // Microsoft Office Applications
            "winword", "excel", "powerpnt", "outlook", "onenote", "teams", 
            "msaccess", "publisher", "visio", "project", "lync", "skype",
            
            // LibreOffice Applications
            "soffice", "libreoffice", "swriter", "scalc", "simpress", "sbase", 
            "sdraw", "smath", "startcenter",
            
            // Development Tools
            "devenv", "blend", "rider", "intellij", "eclipse", "netbeans",
            "androidstudio", "pycharm", "webstorm", "phpstorm", "clion",
            
            // PDF Applications
            "acrord32", "acrobat", "sumatra", "foxit", "foxitreader", "pdf", 
            "reader", "pdfxchange", "nitro", "bluebeam",
            
            // Web Browsers (clipboard operations)
            "chrome", "firefox", "edge", "msedge", "iexplore", "opera", 
            "brave", "vivaldi", "safari", "chromium",
            
            // Communication Apps
            "discord", "telegram", "whatsapp", "signal", "slack", "zoom",
            "slack", "msteams", "webex", "gotomeeting",
            
            // Email Clients
            "thunderbird", "outlook", "mailbird", "postbox", "emclient"
        };
        
        // Screenshot Tools Blacklist - processes that should be blocked for screenshot prevention
        public List<string> ScreenshotToolsBlacklist { get; set; } = new()
        {
            // Windows Built-in Screenshot Tools
            "snippingtool", "screenclippinghost", "screensketch", "clipchamp",
            "gamebar", "gamebarfullscreenprojection", "gamepanel", "gamingoverlay",
            
            // Popular Third-party Screenshot Tools
            "lightshot", "app_lightshot", "lightshot5",
            "greenshot", "greenshot-editor",
            "snagit32", "snagit64", "snagiteditor", "snagitcapture",
            "sharex", "screentogif",
            "puush", "gyazo", "gyazostudio",
            "picpick", "picpick_exe",
            "faststone", "fscapture",
            "screenshot", "screencapture", "screengrab", "capture",
            "hypersnap", "hypersnapshot",
            "snipping", "clipboardmaster",
            "fireshot", "nimbus", "awesome_screenshot",
            "flameshot", "ksnip", "spectacle",
            "monosnap", "droplr", "cloudapp",
            "jing", "camtasia", "techsmith",
            "screenpresso", "screenshot_captor",
            "irfanview", "paintnet", "paint", "mspaint",  // Image editors that can capture
            "obs", "obs32", "obs64", "streamlabs",  // Streaming software with capture
            "bandicam", "camstudio", "fraps"  // Screen recording with capture capability
        };
        
        // Notifications
        public bool ShowNotifications { get; set; } = true;
        public bool SilentMode { get; set; } = false;
        
        // Clipboard authorization settings
        public int TemporaryClipboardAuthorizationDurationMinutes { get; set; } = 5; // Default 5 minutes
        public int ClipboardFreePeriodSeconds { get; set; } = 15; // Default 15 seconds for global free period
        
        // Password settings
        public string PasswordHash { get; set; } = string.Empty; // Store hashed password
        public string PasswordSalt { get; set; } = string.Empty; // Store salt for password
        public bool IsPasswordSet { get; set; } = false;
        
        // General settings
        public bool LaunchAtStartup { get; set; } = true;
        public bool RequirePasswordForSettings { get; set; } = true;
        
        // Logging settings
        public int LogRetentionDays { get; set; } = 30;
        
        // System Tray settings
        public bool MinimizeToTray { get; set; } = true;
        public bool ShowTrayNotifications { get; set; } = true;
        public bool StartMinimizedToTray { get; set; } = false;
        public bool CloseToTray { get; set; } = true; // Close to tray vs. actual exit
        public bool ShowTrayOnStartup { get; set; } = true;
        
        // Device Transfer Prevention settings
        public bool UsbTransferPrevention { get; set; } = true;
        public bool BluetoothTransferPrevention { get; set; } = true;
        
        // Debug settings
        public bool ShowDebugAlerts { get; set; } = true; // Default to true for testing
        
        /// <summary>
        /// Creates a deep copy of the settings
        /// </summary>
        public TaktisSettings Clone()
        {
            return new TaktisSettings
            {
                MasterSwitchEnabled = this.MasterSwitchEnabled,
                VaultFolders = new List<string>(this.VaultFolders),
                DefaultVaultPath = this.DefaultVaultPath,
                AuthorizedProcesses = new List<string>(this.AuthorizedProcesses),
                FileProcessesBlacklist = new List<string>(this.FileProcessesBlacklist),
                FileHandlersMonitoringList = new List<string>(this.FileHandlersMonitoringList),
                ClipboardVaultProcessesBlacklist = new List<string>(this.ClipboardVaultProcessesBlacklist),
                ScreenshotToolsBlacklist = new List<string>(this.ScreenshotToolsBlacklist),
                ShowNotifications = this.ShowNotifications,
                SilentMode = this.SilentMode,
                TemporaryClipboardAuthorizationDurationMinutes = this.TemporaryClipboardAuthorizationDurationMinutes,
                ClipboardFreePeriodSeconds = this.ClipboardFreePeriodSeconds,
                PasswordHash = this.PasswordHash,
                PasswordSalt = this.PasswordSalt,
                IsPasswordSet = this.IsPasswordSet,
                LaunchAtStartup = this.LaunchAtStartup,
                RequirePasswordForSettings = this.RequirePasswordForSettings,
                LogRetentionDays = this.LogRetentionDays,
                MinimizeToTray = this.MinimizeToTray,
                ShowTrayNotifications = this.ShowTrayNotifications,
                StartMinimizedToTray = this.StartMinimizedToTray,
                CloseToTray = this.CloseToTray,
                ShowTrayOnStartup = this.ShowTrayOnStartup,
                
                // Device Transfer Prevention settings
                UsbTransferPrevention = this.UsbTransferPrevention,
                BluetoothTransferPrevention = this.BluetoothTransferPrevention,
                
                // Debug settings
                ShowDebugAlerts = this.ShowDebugAlerts
            };
        }
    }
    
    /// <summary>
    /// Event arguments for settings change notifications
    /// </summary>
    public class SettingsChangedEventArgs : EventArgs
    {
        public string SettingName { get; set; } = string.Empty;
        public object? OldValue { get; set; }
        public object? NewValue { get; set; }
        public bool RequiresRestart { get; set; } = false;
    }
    
    /// <summary>
    /// Public information about a stored serial key (without exposing the key itself)
    /// </summary>
    public class SecureSerialKeyInfo
    {
        public DateTime ValidationDate { get; set; }
        public string UsedBy { get; set; } = string.Empty;
        public string ProductVersion { get; set; } = string.Empty;
        public bool IsLegacyKey { get; set; }
        public string? CustomerEmail { get; set; }
        public string? CompanyName { get; set; }
        public DateTime ExpirationDate { get; set; }
        public string MachineId { get; set; } = string.Empty; // Short machine ID for display
    }
    
    #endregion
}
