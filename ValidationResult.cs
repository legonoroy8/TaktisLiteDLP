using System;

namespace TaktisLiteDLP
{
    /// <summary>
    /// Represents the result of validating a serial key
    /// </summary>
    public class ValidationResult
    {
        /// <summary>
        /// The validation status of the serial key
        /// </summary>
        public ValidationStatus Status { get; set; }

        /// <summary>
        /// The serial key that was validated
        /// </summary>
        public string SerialKey { get; set; } = string.Empty;

        /// <summary>
        /// The complete serial key record from the spreadsheet (if found)
        /// </summary>
        public SerialKeyRecord? Record { get; set; }

        /// <summary>
        /// Additional message or details about the validation result
        /// </summary>
        public string Message { get; set; } = string.Empty;

        /// <summary>
        /// Whether the validation was successful (no errors occurred)
        /// </summary>
        public bool IsSuccess { get; set; }

        /// <summary>
        /// Whether the serial key is valid and can be used
        /// </summary>
        public bool IsValid => Status == ValidationStatus.Valid;

        /// <summary>
        /// Exception details if an error occurred during validation
        /// </summary>
        public Exception? Exception { get; set; }

        /// <summary>
        /// Timestamp when this validation was performed
        /// </summary>
        public DateTime ValidationTimestamp { get; set; }

        /// <summary>
        /// Creates a new ValidationResult instance
        /// </summary>
        public ValidationResult()
        {
            ValidationTimestamp = DateTime.UtcNow;
            IsSuccess = true;
        }

        /// <summary>
        /// Creates a new ValidationResult with basic information
        /// </summary>
        /// <param name="serialKey">The serial key that was validated</param>
        /// <param name="status">The validation status</param>
        /// <param name="message">Additional message about the result</param>
        public ValidationResult(string serialKey, ValidationStatus status, string message = "")
        {
            SerialKey = serialKey;
            Status = status;
            Message = message;
            ValidationTimestamp = DateTime.UtcNow;
            IsSuccess = status != ValidationStatus.Error;
        }

        /// <summary>
        /// Creates a successful validation result
        /// </summary>
        /// <param name="serialKey">The validated serial key</param>
        /// <param name="record">The serial key record from the spreadsheet</param>
        /// <param name="message">Optional success message</param>
        /// <returns>ValidationResult indicating success</returns>
        public static ValidationResult Success(string serialKey, SerialKeyRecord record, string message = "Serial key is valid")
        {
            return new ValidationResult(serialKey, ValidationStatus.Valid, message)
            {
                Record = record,
                IsSuccess = true
            };
        }

        /// <summary>
        /// Creates a failed validation result
        /// </summary>
        /// <param name="serialKey">The serial key that failed validation</param>
        /// <param name="status">The failure status</param>
        /// <param name="message">Error message</param>
        /// <returns>ValidationResult indicating failure</returns>
        public static ValidationResult Failure(string serialKey, ValidationStatus status, string message)
        {
            return new ValidationResult(serialKey, status, message)
            {
                IsSuccess = false
            };
        }

        /// <summary>
        /// Creates an error validation result
        /// </summary>
        /// <param name="serialKey">The serial key being validated</param>
        /// <param name="exception">The exception that occurred</param>
        /// <param name="message">Optional error message</param>
        /// <returns>ValidationResult indicating an error</returns>
        public static ValidationResult Error(string serialKey, Exception exception, string message = "An error occurred during validation")
        {
            return new ValidationResult(serialKey, ValidationStatus.Error, message)
            {
                Exception = exception,
                IsSuccess = false
            };
        }

        /// <summary>
        /// Returns a string representation of the validation result
        /// </summary>
        /// <returns>String containing validation status and details</returns>
        public override string ToString()
        {
            var result = $"ValidationResult - Key: {SerialKey}, Status: {Status}";
            if (!string.IsNullOrEmpty(Message))
            {
                result += $", Message: {Message}";
            }
            return result;
        }
    }
}