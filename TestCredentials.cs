using System;
using System.Linq;
using System.Threading.Tasks;
using TaktisLiteDLP.Services;

namespace TaktisLiteDLP
{
    public class CredentialTest
    {
        public static async Task Main(string[] args)
        {
            Console.WriteLine("Testing Google Sheets credential loading...");
            
            try
            {
                // Test SecureCredentialLoader
                Console.WriteLine("\n1. Testing SecureCredentialLoader...");
                var credLoader = SecureCredentialLoaderFactory.Create();
                Console.WriteLine($"Environment detected: {credLoader.Environment}");
                Console.WriteLine($"Credentials available: {credLoader.AreCredentialsAvailable()}");
                
                if (credLoader.AreCredentialsAvailable())
                {
                    var creds = credLoader.LoadGoogleCredentials();
                    var isValid = credLoader.ValidateCredentials(creds);
                    Console.WriteLine($"Credentials validation: {(isValid ? "PASSED" : "FAILED")}");
                    
                    // Test Google Sheets Repository
                    Console.WriteLine("\n2. Testing GoogleSheetsSerialKeyRepository...");
                    var config = new GoogleSheetsSerialKeyRepository.GoogleSheetsConfig
                    {
                        SpreadsheetId = "1AeDlJP71OgJg3vfXMNWuWkGFHAuvRPDncPimSkXJEw0",
                        SheetName = "Sheet1",
                        ApplicationName = "TaktisLiteDLP"
                    };
                    
                    var repository = new GoogleSheetsSerialKeyRepository(config);
                    var connectionTest = await repository.TestConnectionAsync();
                    Console.WriteLine($"Google Sheets connection: {(connectionTest ? "SUCCESS" : "FAILED")}");
                    
                    if (connectionTest)
                    {
                        // Test fetching records
                        Console.WriteLine("\n3. Testing record retrieval...");
                        var records = await repository.GetAllSerialKeysAsync();
                        Console.WriteLine($"Records found: {records.Count()}");
                        
                        if (records.Any())
                        {
                            Console.WriteLine("Sample records:");
                            foreach (var record in records.Take(3))
                            {
                                Console.WriteLine($"  - Key: {record.SerialKey}, Status: {record.Status}");
                            }
                        }
                    }
                    
                    repository.Dispose();
                }
                else
                {
                    Console.WriteLine("❌ Credentials not available - cannot proceed with testing");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"❌ Test failed: {ex.Message}");
                Console.WriteLine($"Exception type: {ex.GetType().Name}");
                if (ex.InnerException != null)
                {
                    Console.WriteLine($"Inner exception: {ex.InnerException.Message}");
                }
            }
            
            Console.WriteLine("\nPress any key to exit...");
            Console.ReadKey();
        }
    }
}