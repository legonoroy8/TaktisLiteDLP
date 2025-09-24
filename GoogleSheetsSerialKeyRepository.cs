using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Services;
using Google.Apis.Sheets.v4;
using Google.Apis.Sheets.v4.Data;
using Newtonsoft.Json;

namespace TaktisLiteDLP
{
    /// <summary>
    /// Google Sheets implementation of the serial key repository
    /// </summary>
    public class GoogleSheetsSerialKeyRepository : ISerialKeyRepository, IDisposable
    {
        private readonly SheetsService _sheetsService;
        private readonly string _spreadsheetId;
        private readonly string _sheetName;
        private readonly GoogleSheetsConfig _config;
        private bool _disposed = false;

        // Column mappings based on your spreadsheet structure
        // A = SerialKey, B = Status, C = ActivatedDate, D = MachineId, E = CustomerEmail, F = CompanyName, G = PurchaseDate, H = Notes
        private const int SerialKeyColumn = 0;      // A
        private const int StatusColumn = 1;         // B
        private const int ActivatedDateColumn = 2;  // C
        private const int MachineIdColumn = 3;      // D
        private const int CustomerEmailColumn = 4;  // E
        private const int CompanyNameColumn = 5;    // F
        private const int PurchaseDateColumn = 6;   // G
        private const int NotesColumn = 7;          // H

        /// <summary>
        /// Configuration for Google Sheets connection
        /// </summary>
        public class GoogleSheetsConfig
        {
            public string SpreadsheetId { get; set; } = "1AeDlJP71OgJg3vfXMNWuWkGFHAuvRPDncPimSkXJEw0";
            public string SheetName { get; set; } = "Sheet1";
            public string ApplicationName { get; set; } = "TaktisLiteDLP";
            public int MaxRetryAttempts { get; set; } = 3;
            public TimeSpan RetryDelay { get; set; } = TimeSpan.FromSeconds(1);
        }

        /// <summary>
        /// Creates a new instance of GoogleSheetsSerialKeyRepository
        /// </summary>
        /// <param name="config">Configuration for the Google Sheets connection</param>
        public GoogleSheetsSerialKeyRepository(GoogleSheetsConfig config)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _spreadsheetId = config.SpreadsheetId;
            _sheetName = config.SheetName;

            if (string.IsNullOrEmpty(_spreadsheetId))
                throw new ArgumentException("SpreadsheetId cannot be null or empty", nameof(config));

            _sheetsService = CreateSheetsService();
        }

        /// <summary>
        /// Creates and configures the Google Sheets service
        /// </summary>
        /// <returns>Configured SheetsService instance</returns>
        private SheetsService CreateSheetsService()
        {
            try
            {
                // Load service account credentials from embedded resource
                var credential = LoadServiceAccountCredential();

                return new SheetsService(new BaseClientService.Initializer()
                {
                    HttpClientInitializer = credential,
                    ApplicationName = _config.ApplicationName,
                });
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("Failed to create Google Sheets service", ex);
            }
        }

        /// <summary>
        /// Loads service account credentials from secure storage
        /// SECURITY: Uses SecureCredentialManager instead of embedded resources
        /// </summary>
        /// <returns>Service account credential</returns>
        private GoogleCredential LoadServiceAccountCredential()
        {
            try
            {
                if (!SecureCredentialManager.HasCredentials())
                {
                    throw new InvalidOperationException("Google API credentials not found. Please run initial setup.");
                }

                var credential = SecureCredentialManager.CreateGoogleCredential();
                return credential.CreateScoped(SheetsService.Scope.Spreadsheets);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("Failed to load service account credentials", ex);
            }
        }

        /// <summary>
        /// Validates a serial key and returns the validation result
        /// </summary>
        public async Task<ValidationResult> ValidateSerialKeyAsync(string serialKey)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(serialKey))
                    return ValidationResult.Failure(serialKey, ValidationStatus.InvalidFormat, "Serial key cannot be empty");

                var record = await GetSerialKeyAsync(serialKey);
                if (record == null)
                    return ValidationResult.Failure(serialKey, ValidationStatus.NotFound, "Serial key not found");

                // Check status
                var status = record.Status?.ToLowerInvariant();
                switch (status)
                {
                    case "valid":
                    case "available":
                        return ValidationResult.Success(serialKey, record, "Serial key is valid and ready to use");

                    case "used":
                    case "activated":
                        return ValidationResult.Failure(serialKey, ValidationStatus.Used, 
                            $"Serial key was already activated on {record.ActivatedDate?.ToString("yyyy-MM-dd") ?? "unknown date"}");

                    case "revoked":
                        return ValidationResult.Failure(serialKey, ValidationStatus.Revoked, "Serial key has been revoked");

                    case "expired":
                        return ValidationResult.Failure(serialKey, ValidationStatus.Expired, "Serial key has expired");

                    default:
                        return ValidationResult.Failure(serialKey, ValidationStatus.Error, $"Unknown status: {record.Status}");
                }
            }
            catch (Exception ex)
            {
                return ValidationResult.Error(serialKey, ex, "Error occurred during validation");
            }
        }

        /// <summary>
        /// Retrieves a serial key record by its key value
        /// </summary>
        public async Task<SerialKeyRecord?> GetSerialKeyAsync(string serialKey)
        {
            try
            {
                var allRecords = await GetAllSerialKeysAsync();
                return allRecords.FirstOrDefault(r => 
                    string.Equals(r.SerialKey, serialKey, StringComparison.OrdinalIgnoreCase));
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// Retrieves all serial key records from the spreadsheet
        /// </summary>
        public async Task<IEnumerable<SerialKeyRecord>> GetAllSerialKeysAsync()
        {
            return await ExecuteWithRetryAsync(async () =>
            {
                var range = $"{_sheetName}!A:H"; // Read all columns A through H
                var request = _sheetsService.Spreadsheets.Values.Get(_spreadsheetId, range);
                var response = await request.ExecuteAsync();

                var records = new List<SerialKeyRecord>();
                var values = response.Values;

                if (values?.Count > 1) // Skip header row
                {
                    for (int i = 1; i < values.Count; i++)
                    {
                        var row = values[i];
                        if (row?.Count > 0 && !string.IsNullOrWhiteSpace(row[SerialKeyColumn]?.ToString()))
                        {
                            var record = ParseRowToSerialKeyRecord(row, i + 1);
                            if (record != null)
                                records.Add(record);
                        }
                    }
                }

                return records;
            });
        }

        /// <summary>
        /// Updates the status of a serial key
        /// </summary>
        public async Task<bool> UpdateSerialKeyStatusAsync(string serialKey, string newStatus, string? usedBy = null, string? notes = null)
        {
            return await ExecuteWithRetryAsync(async () =>
            {
                var record = await GetSerialKeyAsync(serialKey);
                if (record == null)
                    return false;

                var rowIndex = record.RowNumber;
                var updates = new List<ValueRange>();

                // Update status (Column B)
                updates.Add(new ValueRange
                {
                    Range = $"{_sheetName}!{GetColumnLetter(StatusColumn)}{rowIndex}",
                    Values = new List<IList<object>> { new List<object> { newStatus } }
                });

                // Update activated date if marking as used/activated (Column C)
                if (newStatus.ToLowerInvariant() is "used" or "activated")
                {
                    updates.Add(new ValueRange
                    {
                        Range = $"{_sheetName}!{GetColumnLetter(ActivatedDateColumn)}{rowIndex}",
                        Values = new List<IList<object>> { new List<object> { DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss") } }
                    });
                }

                // Update machine ID if provided (Column D)
                if (!string.IsNullOrWhiteSpace(usedBy))
                {
                    updates.Add(new ValueRange
                    {
                        Range = $"{_sheetName}!{GetColumnLetter(MachineIdColumn)}{rowIndex}",
                        Values = new List<IList<object>> { new List<object> { usedBy } }
                    });
                }

                // Update notes if provided (Column H)
                if (!string.IsNullOrWhiteSpace(notes))
                {
                    updates.Add(new ValueRange
                    {
                        Range = $"{_sheetName}!{GetColumnLetter(NotesColumn)}{rowIndex}",
                        Values = new List<IList<object>> { new List<object> { notes } }
                    });
                }

                var batchUpdate = new BatchUpdateValuesRequest
                {
                    ValueInputOption = "RAW",
                    Data = updates
                };

                var request = _sheetsService.Spreadsheets.Values.BatchUpdate(batchUpdate, _spreadsheetId);
                await request.ExecuteAsync();

                return true;
            });
        }

        /// <summary>
        /// Marks a serial key as used/activated
        /// </summary>
        public async Task<bool> MarkSerialKeyAsUsedAsync(string serialKey, string usedBy, string? notes = null)
        {
            return await UpdateSerialKeyStatusAsync(serialKey, "Used", usedBy, notes);
        }

        /// <summary>
        /// Adds a new serial key record to the spreadsheet
        /// </summary>
        public async Task<bool> AddSerialKeyAsync(SerialKeyRecord record)
        {
            return await ExecuteWithRetryAsync(async () =>
            {
                var values = new List<IList<object>>
                {
                    new List<object>
                    {
                        record.SerialKey,                                                    // A: SerialKey
                        record.Status,                                                       // B: Status
                        record.ActivatedDate?.ToString("yyyy-MM-dd HH:mm:ss") ?? "",       // C: ActivatedDate
                        record.MachineId ?? "",                                             // D: MachineId
                        record.CustomerEmail ?? "",                                         // E: CustomerEmail
                        record.CompanyName ?? "",                                           // F: CompanyName
                        record.PurchaseDate?.ToString("yyyy-MM-dd HH:mm:ss") ?? "",        // G: PurchaseDate
                        record.Notes ?? ""                                                  // H: Notes
                    }
                };

                var valueRange = new ValueRange
                {
                    Values = values
                };

                var request = _sheetsService.Spreadsheets.Values.Append(valueRange, _spreadsheetId, $"{_sheetName}!A:H");
                request.ValueInputOption = SpreadsheetsResource.ValuesResource.AppendRequest.ValueInputOptionEnum.RAW;
                
                await request.ExecuteAsync();
                return true;
            });
        }

        /// <summary>
        /// Removes a serial key from the spreadsheet
        /// </summary>
        public async Task<bool> RemoveSerialKeyAsync(string serialKey)
        {
            return await ExecuteWithRetryAsync(async () =>
            {
                var record = await GetSerialKeyAsync(serialKey);
                if (record == null)
                    return false;

                var deleteRequest = new DeleteDimensionRequest
                {
                    Range = new DimensionRange
                    {
                        SheetId = await GetSheetIdAsync(),
                        Dimension = "ROWS",
                        StartIndex = record.RowNumber - 1, // 0-based index
                        EndIndex = record.RowNumber
                    }
                };

                var batchUpdate = new BatchUpdateSpreadsheetRequest
                {
                    Requests = new List<Request> { new Request { DeleteDimension = deleteRequest } }
                };

                var request = _sheetsService.Spreadsheets.BatchUpdate(batchUpdate, _spreadsheetId);
                await request.ExecuteAsync();

                return true;
            });
        }

        /// <summary>
        /// Retrieves serial keys with a specific status
        /// </summary>
        public async Task<IEnumerable<SerialKeyRecord>> GetSerialKeysByStatusAsync(string status)
        {
            var allRecords = await GetAllSerialKeysAsync();
            return allRecords.Where(r => string.Equals(r.Status, status, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Tests the connection to Google Sheets
        /// </summary>
        public async Task<bool> TestConnectionAsync()
        {
            try
            {
                var request = _sheetsService.Spreadsheets.Get(_spreadsheetId);
                await request.ExecuteAsync();
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Gets the last time the spreadsheet was updated
        /// </summary>
        public async Task<DateTime?> GetLastUpdateTimeAsync()
        {
            try
            {
                var request = _sheetsService.Spreadsheets.Get(_spreadsheetId);
                var spreadsheet = await request.ExecuteAsync();
                // Google Sheets doesn't provide last modified time directly
                // This would need to be tracked manually or through Drive API
                return DateTime.UtcNow; // Placeholder - returns current time
            }
            catch
            {
                return null;
            }
        }

        #region Helper Methods

        /// <summary>
        /// Parses a spreadsheet row to a SerialKeyRecord
        /// </summary>
        private SerialKeyRecord? ParseRowToSerialKeyRecord(IList<object> row, int rowNumber)
        {
            try
            {
                var record = new SerialKeyRecord
                {
                    SerialKey = row.ElementAtOrDefault(SerialKeyColumn)?.ToString() ?? "",
                    Status = row.ElementAtOrDefault(StatusColumn)?.ToString() ?? "",
                    MachineId = row.ElementAtOrDefault(MachineIdColumn)?.ToString(),
                    CustomerEmail = row.ElementAtOrDefault(CustomerEmailColumn)?.ToString(),
                    CompanyName = row.ElementAtOrDefault(CompanyNameColumn)?.ToString(),
                    Notes = row.ElementAtOrDefault(NotesColumn)?.ToString(),
                    RowNumber = rowNumber
                };

                // Parse dates safely
                if (DateTime.TryParse(row.ElementAtOrDefault(ActivatedDateColumn)?.ToString(), out var activatedDate))
                    record.ActivatedDate = activatedDate;

                if (DateTime.TryParse(row.ElementAtOrDefault(PurchaseDateColumn)?.ToString(), out var purchaseDate))
                    record.PurchaseDate = purchaseDate;

                return record;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Converts column index to Excel-style letter
        /// </summary>
        private string GetColumnLetter(int columnIndex)
        {
            string columnLetter = "";
            while (columnIndex >= 0)
            {
                columnLetter = (char)('A' + columnIndex % 26) + columnLetter;
                columnIndex = columnIndex / 26 - 1;
            }
            return columnLetter;
        }

        /// <summary>
        /// Gets the sheet ID for the configured sheet name
        /// </summary>
        private async Task<int> GetSheetIdAsync()
        {
            var request = _sheetsService.Spreadsheets.Get(_spreadsheetId);
            var spreadsheet = await request.ExecuteAsync();
            
            var sheet = spreadsheet.Sheets?.FirstOrDefault(s => s.Properties.Title == _sheetName);
            return sheet?.Properties?.SheetId ?? 0;
        }

        /// <summary>
        /// Executes an operation with retry logic
        /// </summary>
        private async Task<T> ExecuteWithRetryAsync<T>(Func<Task<T>> operation)
        {
            for (int attempt = 1; attempt <= _config.MaxRetryAttempts; attempt++)
            {
                try
                {
                    return await operation();
                }
                catch (Exception ex) when (attempt < _config.MaxRetryAttempts && IsRetriableException(ex))
                {
                    await Task.Delay(_config.RetryDelay);
                }
            }

            // Final attempt without catching exceptions
            return await operation();
        }

        /// <summary>
        /// Determines if an exception is retriable
        /// </summary>
        private bool IsRetriableException(Exception ex)
        {
            // Add logic to determine if the exception is worth retrying
            // For example: network timeouts, temporary service unavailable, etc.
            return ex is TaskCanceledException || 
                   ex.Message.Contains("timeout") ||
                   ex.Message.Contains("temporarily unavailable") ||
                   ex.Message.Contains("rate limit") ||
                   ex.Message.Contains("quota");
        }

        #endregion

        #region IDisposable

        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        protected virtual void Dispose(bool disposing)
        {
            if (!_disposed && disposing)
            {
                _sheetsService?.Dispose();
                _disposed = true;
            }
        }

        #endregion
    }
}
