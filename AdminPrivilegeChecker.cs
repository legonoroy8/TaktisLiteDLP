using System;
using System.Security.Principal;

namespace TaktisLiteDLP
{
    /// <summary>
    /// Simple administrator privilege checker for applications using manifest-based elevation
    /// </summary>
    public static class AdminPrivilegeChecker
    {
        /// <summary>
        /// Checks if the current process is running with administrator privileges
        /// </summary>
        /// <returns>True if running as administrator, false otherwise</returns>
        public static bool IsRunningAsAdministrator()
        {
            try
            {
                using var identity = WindowsIdentity.GetCurrent();
                var principal = new WindowsPrincipal(identity);
                return principal.IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Gets a friendly description of the current privilege level
        /// </summary>
        /// <returns>String description of privilege level</returns>
        public static string GetPrivilegeLevelDescription()
        {
            return IsRunningAsAdministrator() 
                ? "Administrator (Full Access)" 
                : "Standard User (Limited Access)";
        }

        /// <summary>
        /// Validates that administrator privileges are available for registry operations
        /// This should always return true when using the application manifest
        /// </summary>
        /// <returns>True if admin privileges are available, false otherwise</returns>
        public static bool ValidateAdminPrivilegesForRegistry()
        {
            return IsRunningAsAdministrator();
        }

        /// <summary>
        /// Gets the current user's identity information for logging
        /// </summary>
        /// <returns>User identity information</returns>
        public static string GetUserIdentityInfo()
        {
            try
            {
                using var identity = WindowsIdentity.GetCurrent();
                return $"User: {identity.Name}, Admin: {IsRunningAsAdministrator()}";
            }
            catch (Exception ex)
            {
                return $"Unable to get identity info: {ex.Message}";
            }
        }
    }
}
