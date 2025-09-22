using System;

namespace TaktisLiteDLP
{
    /// <summary>
    /// Represents one row of serial key data from the spreadsheet
    /// Matches Google Sheets columns: A=SerialKey, B=Status, C=ActivatedDate, D=MachineId, E=CustomerEmail, F=CompanyName, G=PurchaseDate, H=Notes
    /// </summary>
    public class SerialKeyRecord
    {
        /// <summary>
        /// The serial key string (Column A)
        /// </summary>
        public string SerialKey { get; set; } = string.Empty;

        /// <summary>
        /// Current status of the serial key (Column B)
        /// </summary>
        public string Status { get; set; } = string.Empty;

        /// <summary>
        /// Date when the key was activated (Column C)
        /// </summary>
        public DateTime? ActivatedDate { get; set; }

        /// <summary>
        /// Machine ID where the key was activated (Column D)
        /// </summary>
        public string? MachineId { get; set; }

        /// <summary>
        /// Customer email address (Column E)
        /// </summary>
        public string? CustomerEmail { get; set; }

        /// <summary>
        /// Company name (Column F)
        /// </summary>
        public string? CompanyName { get; set; }

        /// <summary>
        /// Purchase date (Column G)
        /// </summary>
        public DateTime? PurchaseDate { get; set; }

        /// <summary>
        /// Additional notes or comments about this key (Column H)
        /// </summary>
        public string? Notes { get; set; }

        /// <summary>
        /// Row number in the spreadsheet (for tracking purposes)
        /// </summary>
        public int RowNumber { get; set; }

        /// <summary>
        /// Creates a new SerialKeyRecord instance
        /// </summary>
        public SerialKeyRecord()
        {
        }

        /// <summary>
        /// Creates a new SerialKeyRecord with basic information
        /// </summary>
        /// <param name="serialKey">The serial key string</param>
        /// <param name="status">Current status of the key</param>
        /// <param name="rowNumber">Row number in spreadsheet</param>
        public SerialKeyRecord(string serialKey, string status, int rowNumber = 0)
        {
            SerialKey = serialKey;
            Status = status;
            RowNumber = rowNumber;
        }

        /// <summary>
        /// Returns a string representation of the serial key record
        /// </summary>
        /// <returns>String containing key and status information</returns>
        public override string ToString()
        {
            return $"SerialKey: {SerialKey}, Status: {Status}, Row: {RowNumber}";
        }
    }
}