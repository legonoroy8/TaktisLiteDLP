using System;
using System.IO;
using System.Threading.Tasks;

namespace TaktisLiteDLP
{
    /// <summary>
    /// Test program to diagnose backup system and solve empty protected files issue
    /// </summary>
    public class BackupDiagnosticTest
    {
        public static async Task Main(string[] args)
        {
            Console.WriteLine("=== Backup System Diagnostic Test ===");
            
            // Initialize logger
            var logger = new Logger();
            
            try
            {
                // Step 1: Determine vault path
                string vaultPath = DetermineVaultPath();
                if (string.IsNullOrEmpty(vaultPath))
                {
                    Console.WriteLine("❌ Cannot determine vault path. Please set vault path first.");
                    return;
                }
                
                Console.WriteLine($"✅ Using vault path: {vaultPath}");
                Console.WriteLine($"   Vault exists: {Directory.Exists(vaultPath)}");
                
                if (!Directory.Exists(vaultPath))
                {
                    Console.WriteLine("❌ Vault directory does not exist. Cannot continue.");
                    return;
                }
                
                // Step 2: Check backup system location
                var backupRootPath = Path.Combine(vaultPath, ".taktis-backup");
                Console.WriteLine($"✅ Backup directory: {backupRootPath}");
                Console.WriteLine($"   Backup exists: {Directory.Exists(backupRootPath)}");
                
                // Step 3: Run diagnostic
                var diagnostic = new BackupDiagnostic(backupRootPath, logger);
                diagnostic.RunDiagnostic();
                
                // Step 4: If no commits found, create backup manager and initial commit
                var backupManager = new GitLikeBackupManager(vaultPath, logger);
                var stats = backupManager.GetBackupStatistics();
                
                Console.WriteLine($"\n=== Current Backup Statistics ===");
                Console.WriteLine($"Total commits: {stats.TotalCommits}");
                Console.WriteLine($"Total backup size: {stats.TotalBackupSize} bytes");
                Console.WriteLine($"Last backup time: {stats.LastBackupTime?.ToString() ?? "Never"}");
                
                var protectedFiles = backupManager.GetProtectedFiles();
                Console.WriteLine($"Protected files count: {protectedFiles.Count}");
                
                if (stats.TotalCommits == 0)
                {
                    Console.WriteLine("\n=== Creating Initial Backup Commit ===");
                    Console.WriteLine("This should solve the empty protected files issue...");
                    
                    // Count files in vault
                    var vaultFiles = Directory.GetFiles(vaultPath, "*", SearchOption.AllDirectories);
                    Console.WriteLine($"Files in vault: {vaultFiles.Length}");
                    
                    if (vaultFiles.Length > 0)
                    {
                        // Create initial commit
                        var commitId = await backupManager.CreateCommitAsync("Initial backup commit - diagnostic test");
                        
                        if (!string.IsNullOrEmpty(commitId))
                        {
                            Console.WriteLine($"✅ Initial commit created: {commitId}");
                            
                            // Re-check statistics
                            var newStats = backupManager.GetBackupStatistics();
                            var newProtectedFiles = backupManager.GetProtectedFiles();
                            
                            Console.WriteLine($"\n=== Updated Statistics After Initial Commit ===");
                            Console.WriteLine($"Total commits: {newStats.TotalCommits}");
                            Console.WriteLine($"Protected files count: {newProtectedFiles.Count}");
                            
                            if (newProtectedFiles.Count > 0)
                            {
                                Console.WriteLine("✅ SUCCESS: Protected files list is now populated!");
                                Console.WriteLine("First few protected files:");
                                for (int i = 0; i < Math.Min(5, newProtectedFiles.Count); i++)
                                {
                                    Console.WriteLine($"   - {newProtectedFiles[i]}");
                                }
                            }
                            else
                            {
                                Console.WriteLine("❌ Protected files list is still empty - something else is wrong");
                            }
                        }
                        else
                        {
                            Console.WriteLine("❌ Failed to create initial commit");
                        }
                    }
                    else
                    {
                        Console.WriteLine("⚠️ No files in vault to backup");
                    }
                }
                else
                {
                    Console.WriteLine("\n=== Commits Already Exist ===");
                    if (protectedFiles.Count == 0)
                    {
                        Console.WriteLine("❌ Protected files is empty despite existing commits - investigating further...");
                        
                        // Try to reload protected files list manually
                        Console.WriteLine("Attempting to trigger protected files reload...");
                        await backupManager.CreateCommitAsync("Test commit to refresh protected files");
                        
                        var reloadedProtectedFiles = backupManager.GetProtectedFiles();
                        Console.WriteLine($"Protected files after reload: {reloadedProtectedFiles.Count}");
                    }
                    else
                    {
                        Console.WriteLine($"✅ Protected files system is working correctly with {protectedFiles.Count} files");
                        Console.WriteLine("First few protected files:");
                        for (int i = 0; i < Math.Min(5, protectedFiles.Count); i++)
                        {
                            Console.WriteLine($"   - {protectedFiles[i]}");
                        }
                    }
                }
                
                // Final verification
                Console.WriteLine("\n=== Final Verification ===");
                Console.WriteLine("Testing GitLikeBackupManager methods that ClipboardWatcher uses...");
                
                var finalProtectedFiles = backupManager.GetProtectedFiles();
                Console.WriteLine($"GetProtectedFiles() count: {finalProtectedFiles.Count}");
                
                // Test with a sample filename if we have any protected files
                if (finalProtectedFiles.Count > 0)
                {
                    var sampleFile = finalProtectedFiles[0];
                    bool isProtected = backupManager.IsFileProtected(sampleFile);
                    Console.WriteLine($"IsFileProtected('{sampleFile}'): {isProtected}");
                    
                    var backupStatus = backupManager.GetFileBackupStatus(sampleFile);
                    Console.WriteLine($"File backup status - Protected: {backupStatus.IsProtected}, Exists: {backupStatus.FileExists}");
                }
                
                backupManager.Dispose();
                Console.WriteLine("\n✅ Diagnostic complete!");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"❌ Error during diagnostic: {ex.Message}");
                Console.WriteLine($"Stack trace: {ex.StackTrace}");
                logger?.LogEvent($"Diagnostic error: {ex.Message}", "BackupDiagnosticTest", LogLevel.Error);
            }
        }
        
        private static string DetermineVaultPath()
        {
            try
            {
                // Try to get vault path from settings
                var settingsManager = SettingsManager.Instance;
                var vaultPath = settingsManager.LastSelectedVaultPath;
                
                if (!string.IsNullOrEmpty(vaultPath) && Directory.Exists(vaultPath))
                {
                    return vaultPath;
                }
                
                // Fallback: ask user or use default test location
                Console.WriteLine("Vault path not found in settings or directory doesn't exist.");
                Console.Write("Please enter vault path (or press Enter for default test): ");
                var userInput = Console.ReadLine();
                
                if (!string.IsNullOrEmpty(userInput))
                {
                    return userInput.Trim();
                }
                
                // Default test path
                var defaultPath = @"C:\TaktisTestVault";
                if (!Directory.Exists(defaultPath))
                {
                    Console.WriteLine($"Creating test vault directory: {defaultPath}");
                    Directory.CreateDirectory(defaultPath);
                    
                    // Create a sample file for testing
                    File.WriteAllText(Path.Combine(defaultPath, "sample.txt"), "This is a test file for backup testing.");
                }
                
                return defaultPath;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error determining vault path: {ex.Message}");
                return null;
            }
        }
    }
}
