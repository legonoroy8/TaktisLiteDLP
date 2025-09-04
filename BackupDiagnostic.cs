using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Data.Sqlite;

namespace TaktisLiteDLP
{
    /// <summary>
    /// Diagnostic tool to investigate backup system state
    /// </summary>
    public class BackupDiagnostic
    {
        private readonly string _backupRootPath;
        private readonly string _databasePath;
        private readonly Logger _logger;

        public BackupDiagnostic(string backupRootPath, Logger logger = null)
        {
            _backupRootPath = backupRootPath;
            _databasePath = Path.Combine(backupRootPath, "backup.db");
            _logger = logger;
        }

        public void RunDiagnostic()
        {
            Console.WriteLine("=== Backup System Diagnostic ===");
            _logger?.LogEvent("Starting backup system diagnostic", "BackupDiagnostic");

            // Check if backup directory exists
            Console.WriteLine($"1. Backup directory: {_backupRootPath}");
            Console.WriteLine($"   Exists: {Directory.Exists(_backupRootPath)}");

            // Check if database file exists
            Console.WriteLine($"2. Database file: {_databasePath}");
            Console.WriteLine($"   Exists: {File.Exists(_databasePath)}");
            
            if (File.Exists(_databasePath))
            {
                var fileInfo = new FileInfo(_databasePath);
                Console.WriteLine($"   Size: {fileInfo.Length} bytes");
                Console.WriteLine($"   Created: {fileInfo.CreationTime}");
                Console.WriteLine($"   Modified: {fileInfo.LastWriteTime}");
            }

            if (!File.Exists(_databasePath))
            {
                Console.WriteLine("   ❌ Database file missing - no commits can exist");
                return;
            }

            try
            {
                using var connection = new SqliteConnection($"Data Source={_databasePath}");
                connection.Open();

                // Check branches table
                Console.WriteLine("\n3. Branch Information:");
                var branchCommand = connection.CreateCommand();
                branchCommand.CommandText = "SELECT name, commit_id, updated_at FROM branches";
                
                using var branchReader = branchCommand.ExecuteReader();
                bool hasBranches = false;
                while (branchReader.Read())
                {
                    hasBranches = true;
                    var name = branchReader["name"]?.ToString();
                    var commitId = branchReader["commit_id"]?.ToString();
                    var updatedAt = branchReader["updated_at"];
                    
                    Console.WriteLine($"   Branch: {name}");
                    Console.WriteLine($"   Commit ID: {commitId ?? "NULL"}");
                    
                    if (updatedAt != DBNull.Value)
                    {
                        var timestamp = DateTimeOffset.FromUnixTimeSeconds(Convert.ToInt64(updatedAt));
                        Console.WriteLine($"   Updated: {timestamp:yyyy-MM-dd HH:mm:ss}");
                    }
                    else
                    {
                        Console.WriteLine("   Updated: NULL");
                    }
                }
                branchReader.Close();

                if (!hasBranches)
                {
                    Console.WriteLine("   ❌ No branches found");
                }

                // Check commits table
                Console.WriteLine("\n4. Commit Information:");
                var commitCommand = connection.CreateCommand();
                commitCommand.CommandText = "SELECT COUNT(*) as commit_count FROM commits";
                
                using var commitReader = commitCommand.ExecuteReader();
                if (commitReader.Read())
                {
                    var commitCount = Convert.ToInt32(commitReader["commit_count"]);
                    Console.WriteLine($"   Total commits: {commitCount}");
                    
                    if (commitCount == 0)
                    {
                        Console.WriteLine("   ❌ No commits found - this is why protected files is empty");
                        Console.WriteLine("   ✅ Solution: Create an initial backup commit");
                    }
                }
                commitReader.Close();

                // If we have commits, get latest commit details
                var latestCommitCommand = connection.CreateCommand();
                latestCommitCommand.CommandText = @"
                    SELECT id, message, timestamp, file_count, total_size, vault_path 
                    FROM commits 
                    ORDER BY timestamp DESC 
                    LIMIT 1";
                
                using var latestReader = latestCommitCommand.ExecuteReader();
                if (latestReader.Read())
                {
                    Console.WriteLine("\n5. Latest Commit Details:");
                    Console.WriteLine($"   ID: {latestReader["id"]}");
                    Console.WriteLine($"   Message: {latestReader["message"]}");
                    Console.WriteLine($"   File Count: {latestReader["file_count"]}");
                    Console.WriteLine($"   Total Size: {latestReader["total_size"]} bytes");
                    Console.WriteLine($"   Vault Path: {latestReader["vault_path"]}");
                    
                    var timestamp = DateTimeOffset.FromUnixTimeSeconds(Convert.ToInt64(latestReader["timestamp"]));
                    Console.WriteLine($"   Timestamp: {timestamp:yyyy-MM-dd HH:mm:ss}");
                }
                latestReader.Close();

                // Check commit_files table for latest commit
                var mainBranchCommand = connection.CreateCommand();
                mainBranchCommand.CommandText = "SELECT commit_id FROM branches WHERE name = 'main'";
                var mainCommitId = mainBranchCommand.ExecuteScalar()?.ToString();
                
                if (!string.IsNullOrEmpty(mainCommitId))
                {
                    Console.WriteLine($"\n6. Main Branch Commit Files (ID: {mainCommitId}):");
                    var filesCommand = connection.CreateCommand();
                    filesCommand.CommandText = "SELECT COUNT(*) as file_count FROM commit_files WHERE commit_id = $commit_id";
                    filesCommand.Parameters.AddWithValue("$commit_id", mainCommitId);
                    
                    using var filesReader = filesCommand.ExecuteReader();
                    if (filesReader.Read())
                    {
                        var fileCount = Convert.ToInt32(filesReader["file_count"]);
                        Console.WriteLine($"   Files in main branch commit: {fileCount}");
                        
                        if (fileCount == 0)
                        {
                            Console.WriteLine("   ❌ No files in main branch commit");
                        }
                        else
                        {
                            Console.WriteLine($"   ✅ {fileCount} files should be in protected list");
                        }
                    }
                }
                else
                {
                    Console.WriteLine("\n6. Main Branch:");
                    Console.WriteLine("   ❌ Main branch has no commit ID (NULL)");
                    Console.WriteLine("   ✅ Solution: Create an initial backup commit");
                }

            }
            catch (Exception ex)
            {
                Console.WriteLine($"   ❌ Database error: {ex.Message}");
                _logger?.LogEvent($"Database diagnostic error: {ex.Message}", "BackupDiagnostic", LogLevel.Error);
            }

            Console.WriteLine("\n=== Diagnostic Complete ===");
        }
    }
}
