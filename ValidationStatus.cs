using System;

namespace TaktisLiteDLP
{
    /// <summary>
    /// Represents the different possible statuses of a serial key
    /// </summary>
    public enum ValidationStatus
    {
        /// <summary>
        /// Serial key is valid and can be used
        /// </summary>
        Valid,

        /// <summary>
        /// Serial key has already been used/activated
        /// </summary>
        Used,

        /// <summary>
        /// Serial key has been revoked and cannot be used
        /// </summary>
        Revoked,

        /// <summary>
        /// Serial key has expired based on its expiration date
        /// </summary>
        Expired,

        /// <summary>
        /// Serial key was not found in the database
        /// </summary>
        NotFound,

        /// <summary>
        /// Serial key format is invalid
        /// </summary>
        InvalidFormat,

        /// <summary>
        /// Error occurred during validation process
        /// </summary>
        Error
    }
}