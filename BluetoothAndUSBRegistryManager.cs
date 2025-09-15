using Microsoft.Win32;
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;
using System.Threading.Tasks;

namespace TaktisLiteDLP
{
    /// <summary>
    /// Manages Windows registry settings to block Bluetooth and removable storage file transfers
    /// Automatically backs up original settings and restores them when disposed
    /// </summary>
    public class BluetoothAndUSBRegistryManager : IDisposable
    {
        #region Constants

        // Bluetooth fsquirt registry paths
        private const string BT_KEY_PATH = @"SYSTEM\CurrentControlSet\Services\BthPort\Parameters";
        private const string BT_VALUE_NAME = "DisableFsquirt";

        // Removable Storage Access policy paths
        private const string RSA_BASE = @"SOFTWARE\Policies\Microsoft\Windows\RemovableStorageDevices";
        private const string GUID_REMOVABLE_DISKS = "{53f5630d-b6bf-11d0-94f2-00a0c91efb8b}";
        private const string GUID_WPD = "{6AC27878-A6FA-4155-BA85-F98F491D4F33}";
        private const string VALUE_DENY_WRITE = "Deny_Write";

        #endregion

        #region Fields

        private readonly Logger? _logger;
        private readonly string _backupFilePath;
        private readonly string _programDataDir;
        private bool _isBlocked = false;
        private bool _isDisposed = false;

        #endregion

        #region Properties

        /// <summary>
        /// Gets whether file transfers are currently blocked
        /// </summary>
        public bool IsBlocked => _isBlocked;

        /// <summary>
        /// Gets the path to the registry backup file
        /// </summary>
        public string BackupFilePath => _backupFilePath;

        #endregion

        #region Constructor

        /// <summary>
        /// Initializes a new instance of the BluetoothAndUSBRegistryManager
        /// </summary>
        /// <param name="logger">Optional logger for debugging and monitoring</param>
        public BluetoothAndUSBRegistryManager(Logger? logger = null)
        {
            _logger = logger;
            
            // Setup backup directory and file path
            _programDataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), 
                "TaktisLiteDLP"
            );
            _backupFilePath = Path.Combine(_programDataDir, "TaktisRegistryBackup.json");

            _logger?.LogEvent("BluetoothAndUSBRegistryManager initialized", "BluetoothAndUSBRegistryManager");
        }

        #endregion

        #region Public Methods

        /// <summary>
        /// Enables file transfer blocking by modifying registry settings
        /// Automatically creates backup of original settings before making changes
        /// </summary>
        /// <returns>True if blocking was successfully enabled</returns>
        public async Task<bool> EnableBlockingAsync()
        {
            try
            {
                RequireAdministratorPrivileges();
                
                // Ensure backup directory exists
                Directory.CreateDirectory(_programDataDir);

                // Create backup of original registry state
                await CreateRegistryBackupAsync();

                // Apply blocking settings
                ApplyBlockingSettings();

                _isBlocked = true;
                _logger?.LogEvent("File transfer blocking enabled successfully", "BluetoothAndUSBRegistryManager");
                
                return true;
            }
            catch (UnauthorizedAccessException ex)
            {
                _logger?.LogEvent($"Administrator privileges required: {ex.Message}", "BluetoothAndUSBRegistryManager", LogLevel.Error);
                return false;
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Failed to enable blocking: {ex.Message}", "BluetoothAndUSBRegistryManager", LogLevel.Error);
                return false;
            }
        }

        /// <summary>
        /// Disables file transfer blocking based on settings configuration
        /// </summary>
        /// <returns>True if blocking was successfully disabled</returns>
        public async Task<bool> DisableBlockingAsync()
        {
            try
            {
                RequireAdministratorPrivileges();
                
                // Get current settings from SettingsManager
                var settingsManager = SettingsManager.Instance;
                bool usbPreventionEnabled = settingsManager.UsbTransferPrevention;
                bool bluetoothPreventionEnabled = settingsManager.BluetoothTransferPrevention;
                
                _logger?.LogEvent($"DisableBlockingAsync: USB prevention = {usbPreventionEnabled}, Bluetooth prevention = {bluetoothPreventionEnabled}", "BluetoothAndUSBRegistryManager");
                
                // Only restore USB registry values if USB prevention is disabled
                if (!usbPreventionEnabled)
                {
                    // Set Deny_Write to 0 for both removable disk and phone/camera registry
                    WriteDwordHKLM(Path.Combine(RSA_BASE, GUID_REMOVABLE_DISKS), VALUE_DENY_WRITE, 0);
                    WriteDwordHKLM(Path.Combine(RSA_BASE, GUID_WPD), VALUE_DENY_WRITE, 0);
                    _logger?.LogEvent("Disabled USB transfer blocking (Deny_Write set to 0)", "BluetoothAndUSBRegistryManager");
                }
                
                // Only restore Bluetooth registry values if Bluetooth prevention is disabled
                if (!bluetoothPreventionEnabled)
                {
                    // Set Bluetooth fsquirt value to 0 (enabled)
                    WriteDwordHKLM(BT_KEY_PATH, BT_VALUE_NAME, 0);
                    RegisterBluetoothWizard(true); // Re-enable Bluetooth wizard
                    _logger?.LogEvent("Disabled Bluetooth transfer blocking (fsquirt set to 0)", "BluetoothAndUSBRegistryManager");
                }
                
                // Only mark as not blocked if both features are disabled
                if (!usbPreventionEnabled && !bluetoothPreventionEnabled)
                {
                    _isBlocked = false;
                    _logger?.LogEvent("File transfer blocking fully disabled", "BluetoothAndUSBRegistryManager");
                }
                else
                {
                    _logger?.LogEvent("Partial blocking remains active based on settings", "BluetoothAndUSBRegistryManager");
                }
                
                return true;
            }
            catch (UnauthorizedAccessException ex)
            {
                _logger?.LogEvent($"Administrator privileges required: {ex.Message}", "BluetoothAndUSBRegistryManager", LogLevel.Error);
                return false;
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Failed to disable blocking: {ex.Message}", "BluetoothAndUSBRegistryManager", LogLevel.Error);
                return false;
            }
        }

        /// <summary>
        /// Gets the current status of file transfer blocking
        /// </summary>
        /// <returns>Registry status information</returns>
        public RegistryStatus GetCurrentStatus()
        {
            try
            {
                var status = new RegistryStatus
                {
                    RemovableDisksWriteBlocked = ReadDwordHKLM(Path.Combine(RSA_BASE, GUID_REMOVABLE_DISKS), VALUE_DENY_WRITE) == 1,
                    WPDWriteBlocked = ReadDwordHKLM(Path.Combine(RSA_BASE, GUID_WPD), VALUE_DENY_WRITE) == 1,
                    BluetoothTransferDisabled = ReadDwordHKLM(BT_KEY_PATH, BT_VALUE_NAME) == 1,
                    BackupExists = File.Exists(_backupFilePath),
                    IsManagerBlocked = _isBlocked
                };

                _logger?.LogEvent($"Status check: RemovableDisks={status.RemovableDisksWriteBlocked}, WPD={status.WPDWriteBlocked}, BT={status.BluetoothTransferDisabled}", 
                    "BluetoothAndUSBRegistryManager");

                return status;
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Failed to get current status: {ex.Message}", "BluetoothAndUSBRegistryManager", LogLevel.Error);
                return new RegistryStatus(); // Return default status on error
            }
        }

        /// <summary>
        /// Forces restoration of registry settings from backup
        /// </summary>
        /// <returns>True if restoration was successful</returns>
        public async Task<bool> ForceRestoreAsync()
        {
            try
            {
                RequireAdministratorPrivileges();
                await RestoreFromBackupAsync();
                _isBlocked = false;
                _logger?.LogEvent("Force restore completed successfully", "BluetoothAndUSBRegistryManager");
                return true;
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Force restore failed: {ex.Message}", "BluetoothAndUSBRegistryManager", LogLevel.Error);
                return false;
            }
        }

        #endregion

        #region Private Methods

        /// <summary>
        /// Creates a backup of current registry settings before modification
        /// </summary>
        private async Task CreateRegistryBackupAsync()
        {
            try
            {
                // Read current original values (may be null if not present)
                int? currentBt = ReadDwordHKLM(BT_KEY_PATH, BT_VALUE_NAME);
                int? currentRemovable = ReadDwordHKLM(Path.Combine(RSA_BASE, GUID_REMOVABLE_DISKS), VALUE_DENY_WRITE);
                int? currentWpd = ReadDwordHKLM(Path.Combine(RSA_BASE, GUID_WPD), VALUE_DENY_WRITE);

                // Policy: if a value is null/non-existent, store "enabled" (0) as its original value.
                int normalizedBt = currentBt ?? 0;
                int normalizedRemovable = currentRemovable ?? 0;
                int normalizedWpd = currentWpd ?? 0;

                RegistryBackup backupData;

                if (File.Exists(_backupFilePath))
                {
                    // Load existing backup and fill only missing (null) fields, preserving true existing values.
                    var existingJson = await File.ReadAllTextAsync(_backupFilePath);
                    var existing = JsonSerializer.Deserialize<RegistryBackup>(existingJson, new JsonSerializerOptions
                    {
                        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
                    }) ?? new RegistryBackup();

                    if (!existing.BluetoothFsquirtValue.HasValue)
                        existing.BluetoothFsquirtValue = normalizedBt;
                    if (!existing.RemovableDisksWriteValue.HasValue)
                        existing.RemovableDisksWriteValue = normalizedRemovable;
                    if (!existing.WPDWriteValue.HasValue)
                        existing.WPDWriteValue = normalizedWpd;

                    existing.BackupCreatedUtc = existing.BackupCreatedUtc == default ? DateTime.UtcNow : existing.BackupCreatedUtc;
                    existing.TaktisVersion = string.IsNullOrWhiteSpace(existing.TaktisVersion)
                        ? System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "Unknown"
                        : existing.TaktisVersion;

                    backupData = existing;

                    _logger?.LogEvent("Registry backup exists; updated null fields with defaults (enabled=0) where necessary", "BluetoothAndUSBRegistryManager");
                }
                else
                {
                    // Create new backup with normalized values (no nulls)
                    backupData = new RegistryBackup
                    {
                        BluetoothFsquirtValue = normalizedBt,
                        RemovableDisksWriteValue = normalizedRemovable,
                        WPDWriteValue = normalizedWpd,
                        BackupCreatedUtc = DateTime.UtcNow,
                        TaktisVersion = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "Unknown"
                    };
                }

                var json = JsonSerializer.Serialize(backupData, new JsonSerializerOptions
                {
                    WriteIndented = true,
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase
                });

                await File.WriteAllTextAsync(_backupFilePath, json);
                _logger?.LogEvent($"Registry backup saved: {_backupFilePath}", "BluetoothAndUSBRegistryManager");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Failed to create/update registry backup: {ex.Message}", "BluetoothAndUSBRegistryManager", LogLevel.Error);
                throw;
            }
        }

        /// <summary>
        /// Applies registry settings to block file transfers based on current settings
        /// </summary>
        private void ApplyBlockingSettings()
        {
            try
            {
                // Get current settings
                var settingsManager = SettingsManager.Instance;
                bool usbPreventionEnabled = settingsManager.UsbTransferPrevention;
                bool bluetoothPreventionEnabled = settingsManager.BluetoothTransferPrevention;

                _logger?.LogEvent($"ApplyBlockingSettings: USB prevention = {usbPreventionEnabled}, Bluetooth prevention = {bluetoothPreventionEnabled}", "BluetoothAndUSBRegistryManager");

                // Apply USB-related blocking only if enabled
                if (usbPreventionEnabled)
                {
                    // Block write access to removable disks
                    WriteDwordHKLM(Path.Combine(RSA_BASE, GUID_REMOVABLE_DISKS), VALUE_DENY_WRITE, 1);
                    _logger?.LogEvent("Blocked write access to removable disks (per settings)", "BluetoothAndUSBRegistryManager");

                    // Block write access to WPD devices (phones, cameras, etc.)
                    WriteDwordHKLM(Path.Combine(RSA_BASE, GUID_WPD), VALUE_DENY_WRITE, 1);
                    _logger?.LogEvent("Blocked write access to WPD devices (per settings)", "BluetoothAndUSBRegistryManager");
                }

                // Apply Bluetooth-related blocking only if enabled
                if (bluetoothPreventionEnabled)
                {
                    // Disable Bluetooth file transfer wizard
                    WriteDwordHKLM(BT_KEY_PATH, BT_VALUE_NAME, 1);
                    RegisterBluetoothWizard(false);
                    _logger?.LogEvent("Disabled Bluetooth file transfer wizard (per settings)", "BluetoothAndUSBRegistryManager");
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Failed to apply blocking settings: {ex.Message}", "BluetoothAndUSBRegistryManager", LogLevel.Error);
                throw;
            }
        }

        /// <summary>
        /// Restores registry settings from backup
        /// </summary>
        private async Task RestoreFromBackupAsync()
        {
            try
            {
                if (!File.Exists(_backupFilePath))
                {
                    _logger?.LogEvent("No registry backup found, unable to restore original settings", "BluetoothAndUSBRegistryManager", LogLevel.Warning);
                    return;
                }

                var json = await File.ReadAllTextAsync(_backupFilePath);
                var backupData = JsonSerializer.Deserialize<RegistryBackup>(json, new JsonSerializerOptions
                {
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase
                });

                if (backupData == null)
                {
                    throw new InvalidOperationException("Failed to deserialize backup data");
                }

                // Restore Bluetooth settings
                if (backupData.BluetoothFsquirtValue.HasValue)
                {
                    WriteDwordHKLM(BT_KEY_PATH, BT_VALUE_NAME, backupData.BluetoothFsquirtValue.Value);
                    RegisterBluetoothWizard(backupData.BluetoothFsquirtValue.Value == 0);
                    _logger?.LogEvent($"Restored Bluetooth fsquirt to: {backupData.BluetoothFsquirtValue.Value}", "BluetoothAndUSBRegistryManager");
                }

                // Restore removable disks settings
                if (backupData.RemovableDisksWriteValue.HasValue)
                {
                    WriteDwordHKLM(Path.Combine(RSA_BASE, GUID_REMOVABLE_DISKS), VALUE_DENY_WRITE, backupData.RemovableDisksWriteValue.Value);
                    _logger?.LogEvent($"Restored removable disks write to: {backupData.RemovableDisksWriteValue.Value}", "BluetoothAndUSBRegistryManager");
                }

                // Restore WPD settings
                if (backupData.WPDWriteValue.HasValue)
                {
                    WriteDwordHKLM(Path.Combine(RSA_BASE, GUID_WPD), VALUE_DENY_WRITE, backupData.WPDWriteValue.Value);
                    _logger?.LogEvent($"Restored WPD write to: {backupData.WPDWriteValue.Value}", "BluetoothAndUSBRegistryManager");
                }

                _logger?.LogEvent("Registry settings restored from backup successfully", "BluetoothAndUSBRegistryManager");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Failed to restore from backup: {ex.Message}", "BluetoothAndUSBRegistryManager", LogLevel.Error);
                throw;
            }
        }

        /// <summary>
        /// Reads a DWORD value from HKEY_LOCAL_MACHINE registry
        /// </summary>
        private static int? ReadDwordHKLM(string keyPath, string valueName)
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,
                    Environment.Is64BitOperatingSystem ? RegistryView.Registry64 : RegistryView.Registry32);
                using var key = baseKey.OpenSubKey(keyPath, false);
                var obj = key?.GetValue(valueName);
                return obj is int i ? i : null;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Writes a DWORD value to HKEY_LOCAL_MACHINE registry
        /// </summary>
        private void WriteDwordHKLM(string keyPath, string valueName, int value)
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,
                    Environment.Is64BitOperatingSystem ? RegistryView.Registry64 : RegistryView.Registry32);
                using var key = baseKey.CreateSubKey(keyPath, true) 
                    ?? throw new InvalidOperationException($"Failed to open/create HKLM\\{keyPath}");
                
                key.SetValue(valueName, value, RegistryValueKind.DWord);
                key.Flush();
                
                // Force registry flush for immediate effect
                RegFlushKey(key.Handle.DangerousGetHandle());
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Failed to write registry value HKLM\\{keyPath}\\{valueName}={value}: {ex.Message}", 
                    "BluetoothAndUSBRegistryManager", LogLevel.Error);
                throw;
            }
        }

        /// <summary>
        /// Registers or unregisters the Bluetooth file transfer wizard
        /// </summary>
        private void RegisterBluetoothWizard(bool enable)
        {
            try
            {
                string fsquirtPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "fsquirt.exe");
                
                if (!File.Exists(fsquirtPath))
                {
                    _logger?.LogEvent($"fsquirt.exe not found at: {fsquirtPath}", "BluetoothAndUSBRegistryManager", LogLevel.Warning);
                    return;
                }

                string arguments = enable ? "-Register" : "-UnRegister";
                
                using var process = Process.Start(new ProcessStartInfo
                {
                    FileName = fsquirtPath,
                    Arguments = arguments,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                });

                if (process != null)
                {
                    process.WaitForExit(5000); // 5 second timeout
                    
                    if (process.ExitCode != 0)
                    {
                        _logger?.LogEvent($"fsquirt.exe returned exit code: {process.ExitCode}", 
                            "BluetoothAndUSBRegistryManager", LogLevel.Warning);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Failed to register/unregister Bluetooth wizard: {ex.Message}", 
                    "BluetoothAndUSBRegistryManager", LogLevel.Error);
            }
        }

        /// <summary>
        /// Ensures the current process is running with administrator privileges
        /// </summary>
        private static void RequireAdministratorPrivileges()
        {
            if (!AdminPrivilegeChecker.IsRunningAsAdministrator())
            {
                throw new UnauthorizedAccessException("Administrator privileges are required to modify registry settings for file transfer blocking.");
            }
        }

        #endregion

        #region IDisposable Implementation

        /// <summary>
        /// Disposes the registry manager without automatic restoration
        /// Registry settings remain as configured by user preferences
        /// </summary>
        public void Dispose()
        {
            if (_isDisposed) return;

            try
            {
                if (_isBlocked)
                {
                    _logger?.LogEvent("Disposing BluetoothAndUSBRegistryManager - registry settings maintained per user preferences", "BluetoothAndUSBRegistryManager");
                    // No automatic restoration - settings are maintained based on user configuration
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error during disposal: {ex.Message}", "BluetoothAndUSBRegistryManager", LogLevel.Error);
            }
            finally
            {
                _isDisposed = true;
                _logger?.LogEvent("BluetoothAndUSBRegistryManager disposed", "BluetoothAndUSBRegistryManager");
            }
        }

        #endregion

        #region Win32 API

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern int RegFlushKey(IntPtr hKey);

        #endregion
    }

    #region Supporting Classes

    /// <summary>
    /// Represents the current status of registry settings
    /// </summary>
    public class RegistryStatus
    {
        public bool RemovableDisksWriteBlocked { get; set; }
        public bool WPDWriteBlocked { get; set; }
        public bool BluetoothTransferDisabled { get; set; }
        public bool BackupExists { get; set; }
        public bool IsManagerBlocked { get; set; }
    }

    /// <summary>
    /// Represents backed up registry data for restoration
    /// </summary>
    public class RegistryBackup
    {
        public int? BluetoothFsquirtValue { get; set; }
        public int? RemovableDisksWriteValue { get; set; }
        public int? WPDWriteValue { get; set; }
        public DateTime BackupCreatedUtc { get; set; }
        public string TaktisVersion { get; set; } = string.Empty;
    }

    #endregion
}
