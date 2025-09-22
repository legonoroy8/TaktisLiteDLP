using System;
using System.Management;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text;
using System.Linq;
using Microsoft.Win32;
using System.IO;

namespace TaktisLiteDLP
{
    /// <summary>
    /// Generates a unique, consistent identifier for the current machine
    /// Uses hardware characteristics to create a fingerprint that ties software to specific hardware
    /// </summary>
    public static class MachineIdentifier
    {
        private static string? _cachedMachineId;
        private static readonly object _lockObject = new object();

        /// <summary>
        /// Gets a unique identifier for the current machine
        /// This ID is consistent across reboots but unique per machine
        /// </summary>
        /// <returns>A Base64-encoded machine identifier string</returns>
        public static string GetMachineId()
        {
            lock (_lockObject)
            {
                if (_cachedMachineId != null)
                    return _cachedMachineId;

                try
                {
                    var components = new StringBuilder();

                    // Component 1: CPU ID (most stable)
                    var cpuId = GetProcessorId();
                    if (!string.IsNullOrEmpty(cpuId))
                        components.Append(cpuId);

                    // Component 2: Motherboard Serial Number
                    var motherboardSerial = GetMotherboardSerial();
                    if (!string.IsNullOrEmpty(motherboardSerial))
                        components.Append(motherboardSerial);

                    // Component 3: BIOS Serial Number
                    var biosSerial = GetBiosSerial();
                    if (!string.IsNullOrEmpty(biosSerial))
                        components.Append(biosSerial);

                    // Component 4: Windows Installation ID
                    var windowsId = GetWindowsInstallationId();
                    if (!string.IsNullOrEmpty(windowsId))
                        components.Append(windowsId);

                    // Component 5: Primary MAC Address (least stable, used as fallback)
                    var macAddress = GetPrimaryMacAddress();
                    if (!string.IsNullOrEmpty(macAddress))
                        components.Append(macAddress);

                    // Component 6: System Drive Serial Number
                    var driveSerial = GetSystemDriveSerial();
                    if (!string.IsNullOrEmpty(driveSerial))
                        components.Append(driveSerial);

                    if (components.Length == 0)
                    {
                        // Fallback: generate a persistent ID based on computer name and user
                        components.Append(Environment.MachineName);
                        components.Append(Environment.UserName);
                        components.Append("FALLBACK");
                    }

                    // Hash the combined components to create a consistent, fixed-length identifier
                    using (var sha256 = SHA256.Create())
                    {
                        var hashBytes = sha256.ComputeHash(Encoding.UTF8.GetBytes(components.ToString()));
                        _cachedMachineId = Convert.ToBase64String(hashBytes)
                            .Replace("+", "")
                            .Replace("/", "")
                            .Replace("=", "")
                            .Substring(0, 32); // Take first 32 characters
                    }

                    return _cachedMachineId;
                }
                catch (Exception)
                {
                    // Fallback to a simple but consistent ID
                    var fallback = $"{Environment.MachineName}_{Environment.UserName}_FALLBACK";
                    using (var sha256 = SHA256.Create())
                    {
                        var hashBytes = sha256.ComputeHash(Encoding.UTF8.GetBytes(fallback));
                        _cachedMachineId = Convert.ToBase64String(hashBytes)
                            .Replace("+", "")
                            .Replace("/", "")
                            .Replace("=", "")
                            .Substring(0, 32);
                    }
                    return _cachedMachineId;
                }
            }
        }

        /// <summary>
        /// Gets a shorter version of the machine ID for display purposes
        /// </summary>
        /// <returns>First 8 characters of the machine ID</returns>
        public static string GetShortMachineId()
        {
            return GetMachineId().Substring(0, 8);
        }

        /// <summary>
        /// Validates if the current machine matches the provided machine ID
        /// </summary>
        /// <param name="storedMachineId">Previously stored machine ID</param>
        /// <returns>True if the machine IDs match</returns>
        public static bool ValidateMachineId(string storedMachineId)
        {
            if (string.IsNullOrEmpty(storedMachineId))
                return false;

            return string.Equals(GetMachineId(), storedMachineId, StringComparison.OrdinalIgnoreCase);
        }

        #region Private Hardware Detection Methods

        private static string GetProcessorId()
        {
            try
            {
                using (var searcher = new ManagementObjectSearcher("SELECT ProcessorId FROM Win32_Processor"))
                {
                    foreach (ManagementObject obj in searcher.Get())
                    {
                        var processorId = obj["ProcessorId"]?.ToString();
                        if (!string.IsNullOrEmpty(processorId))
                            return processorId;
                    }
                }
            }
            catch { }
            return string.Empty;
        }

        private static string GetMotherboardSerial()
        {
            try
            {
                using (var searcher = new ManagementObjectSearcher("SELECT SerialNumber FROM Win32_BaseBoard"))
                {
                    foreach (ManagementObject obj in searcher.Get())
                    {
                        var serial = obj["SerialNumber"]?.ToString();
                        if (!string.IsNullOrEmpty(serial) && serial != "None" && serial != "To be filled by O.E.M.")
                            return serial;
                    }
                }
            }
            catch { }
            return string.Empty;
        }

        private static string GetBiosSerial()
        {
            try
            {
                using (var searcher = new ManagementObjectSearcher("SELECT SerialNumber FROM Win32_BIOS"))
                {
                    foreach (ManagementObject obj in searcher.Get())
                    {
                        var serial = obj["SerialNumber"]?.ToString();
                        if (!string.IsNullOrEmpty(serial) && serial != "None" && serial != "To be filled by O.E.M.")
                            return serial;
                    }
                }
            }
            catch { }
            return string.Empty;
        }

        private static string GetWindowsInstallationId()
        {
            try
            {
                using (var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography"))
                {
                    var machineGuid = key?.GetValue("MachineGuid")?.ToString();
                    if (!string.IsNullOrEmpty(machineGuid))
                        return machineGuid;
                }
            }
            catch { }
            return string.Empty;
        }

        private static string GetPrimaryMacAddress()
        {
            try
            {
                var nics = NetworkInterface.GetAllNetworkInterfaces()
                    .Where(nic => nic.OperationalStatus == OperationalStatus.Up &&
                                 nic.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                                 nic.NetworkInterfaceType != NetworkInterfaceType.Tunnel)
                    .OrderBy(nic => nic.NetworkInterfaceType) // Prefer Ethernet over Wireless
                    .ToArray();

                foreach (var nic in nics)
                {
                    var macAddress = nic.GetPhysicalAddress().ToString();
                    if (!string.IsNullOrEmpty(macAddress) && macAddress != "000000000000")
                        return macAddress;
                }
            }
            catch { }
            return string.Empty;
        }

        private static string GetSystemDriveSerial()
        {
            try
            {
                var systemDrive = Path.GetPathRoot(Environment.SystemDirectory);
                if (string.IsNullOrEmpty(systemDrive))
                    return string.Empty;

                var driveLetter = systemDrive.Substring(0, 1);
                using (var searcher = new ManagementObjectSearcher($"SELECT VolumeSerialNumber FROM Win32_LogicalDisk WHERE DeviceID='{driveLetter}:'"))
                {
                    foreach (ManagementObject obj in searcher.Get())
                    {
                        var serial = obj["VolumeSerialNumber"]?.ToString();
                        if (!string.IsNullOrEmpty(serial))
                            return serial;
                    }
                }
            }
            catch { }
            return string.Empty;
        }

        #endregion

        /// <summary>
        /// Gets detailed machine information for diagnostic purposes
        /// </summary>
        /// <returns>Machine information string</returns>
        public static string GetMachineInfo()
        {
            var info = new StringBuilder();
            info.AppendLine($"Machine ID: {GetMachineId()}");
            info.AppendLine($"Short ID: {GetShortMachineId()}");
            info.AppendLine($"Computer Name: {Environment.MachineName}");
            info.AppendLine($"User: {Environment.UserName}");
            info.AppendLine($"OS: {Environment.OSVersion}");
            info.AppendLine($"CPU ID: {GetProcessorId()}");
            info.AppendLine($"Motherboard: {GetMotherboardSerial()}");
            info.AppendLine($"BIOS: {GetBiosSerial()}");
            info.AppendLine($"Windows ID: {GetWindowsInstallationId()}");
            info.AppendLine($"Primary MAC: {GetPrimaryMacAddress()}");
            info.AppendLine($"System Drive: {GetSystemDriveSerial()}");
            return info.ToString();
        }
    }
}