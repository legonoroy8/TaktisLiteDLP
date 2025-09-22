using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace TaktisLiteDLP
{
    /// <summary>
    /// Interface defining the contract for serial key repository operations
    /// </summary>
    public interface ISerialKeyRepository : IDisposable
    {
        /// <summary>
        /// Validates a serial key and returns the validation result
        /// </summary>
        /// <param name="serialKey">The serial key to validate</param>
        /// <returns>ValidationResult containing the validation status and details</returns>
        Task<ValidationResult> ValidateSerialKeyAsync(string serialKey);

        /// <summary>
        /// Retrieves a serial key record by its key value
        /// </summary>
        /// <param name="serialKey">The serial key to find</param>
        /// <returns>SerialKeyRecord if found, null otherwise</returns>
        Task<SerialKeyRecord?> GetSerialKeyAsync(string serialKey);

        /// <summary>
        /// Retrieves all serial key records from the data source
        /// </summary>
        /// <returns>Collection of all serial key records</returns>
        Task<IEnumerable<SerialKeyRecord>> GetAllSerialKeysAsync();

        /// <summary>
        /// Updates the status of a serial key
        /// </summary>
        /// <param name="serialKey">The serial key to update</param>
        /// <param name="newStatus">The new status to set</param>
        /// <param name="usedBy">Optional: who used the key</param>
        /// <param name="notes">Optional: additional notes</param>
        /// <returns>True if update was successful, false otherwise</returns>
        Task<bool> UpdateSerialKeyStatusAsync(string serialKey, string newStatus, string? usedBy = null, string? notes = null);

        /// <summary>
        /// Marks a serial key as used/activated
        /// </summary>
        /// <param name="serialKey">The serial key to mark as used</param>
        /// <param name="usedBy">Who used the key</param>
        /// <param name="notes">Optional: additional notes</param>
        /// <returns>True if update was successful, false otherwise</returns>
        Task<bool> MarkSerialKeyAsUsedAsync(string serialKey, string usedBy, string? notes = null);

        /// <summary>
        /// Adds a new serial key record to the data source
        /// </summary>
        /// <param name="record">The serial key record to add</param>
        /// <returns>True if addition was successful, false otherwise</returns>
        Task<bool> AddSerialKeyAsync(SerialKeyRecord record);

        /// <summary>
        /// Removes a serial key from the data source
        /// </summary>
        /// <param name="serialKey">The serial key to remove</param>
        /// <returns>True if removal was successful, false otherwise</returns>
        Task<bool> RemoveSerialKeyAsync(string serialKey);

        /// <summary>
        /// Retrieves serial keys with a specific status
        /// </summary>
        /// <param name="status">The status to filter by</param>
        /// <returns>Collection of serial key records with the specified status</returns>
        Task<IEnumerable<SerialKeyRecord>> GetSerialKeysByStatusAsync(string status);

        /// <summary>
        /// Tests the connection to the data source
        /// </summary>
        /// <returns>True if connection is successful, false otherwise</returns>
        Task<bool> TestConnectionAsync();

        /// <summary>
        /// Gets the last time the data source was updated
        /// </summary>
        /// <returns>DateTime of last update, null if unavailable</returns>
        Task<DateTime?> GetLastUpdateTimeAsync();
    }
}