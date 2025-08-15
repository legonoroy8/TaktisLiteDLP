using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Taktis_Lite_DLP;

namespace TaktisLiteDLP
{
    /// <summary>
    /// Git-like backup manager with content-addressable storage and versioning
    /// Provides incremental backups, commit-based snapshots, and atomic operations
    /// </summary>
    public class GitLikeBackupManager : IDisposable
    {
        private readonly string _vaultPath;
        private readonly string _backupRootPath;
        private readonly string _objectStorePath;
        private readonly string _databasePath;
        private readonly Logger _logger;
        private readonly SemaphoreSlim _semaphore = new SemaphoreSlim(1, 1);
        private bool _disposed = false;

        // Events for progress reporting
        public event EventHandler<BackupProgressEventArgs> ProgressReported;
        public event EventHandler<BackupCommitEventArgs> CommitCreated;

        /// <summary>
        /// Constructor for GitLikeBackupManager
        /// </summary>
        /// <param name="vaultPath">Path to the vault being backed up</param>
        /// <param name="logger">Logger instance</param>
        public GitLikeBackupManager(string vaultPath, Logger logger)
        {
            _vaultPath = vaultPath ?? throw new ArgumentNullException(nameof(vaultPath));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));

            // Setup backup directory structure
            _backupRootPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), 
                                         "TaktisLiteDLP", "GitBackup");
            _objectStorePath = Path.Combine(_backupRootPath, "objects");
            _databasePath = Path.Combine(_backupRootPath, "backup.db");

            InitializeBackupSystem();
        }

        /// <summary>
        /// Initialize the backup system directories and database
        /// </summary>
        private void InitializeBackupSystem()
        {
            try
            {
                // Create backup directories
                Directory.CreateDirectory(_backupRootPath);
                Directory.CreateDirectory(_objectStorePath);

                // Hide the backup directory
                var dirInfo = new DirectoryInfo(_backupRootPath);
                dirInfo.Attributes |= FileAttributes.Hidden | FileAttributes.System;

                // Initialize database
                InitializeDatabase();

                _logger?.LogEvent("Git-like backup system initialized", "GitLikeBackupManager");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Failed to initialize backup system: {ex.Message}", "GitLikeBackupManager", LogLevel.Error);
                throw;
            }
        }

        /// <summary>
        /// Initialize SQLite database for backup metadata
        /// </summary>
        private void InitializeDatabase()
        {
            using var connection = new SqliteConnection($"Data Source={_databasePath}");
            connection.Open();

            // Enable foreign key constraints
            var enableFkCommand = connection.CreateCommand();
            enableFkCommand.CommandText = "PRAGMA foreign_keys = ON;";
            enableFkCommand.ExecuteNonQuery();

            var createTablesCommand = connection.CreateCommand();
            createTablesCommand.CommandText = @"
                CREATE TABLE IF NOT EXISTS commits (
                    id TEXT PRIMARY KEY,
                    timestamp INTEGER NOT NULL,
                    message TEXT NOT NULL,
                    parent_commit_id TEXT,
                    vault_path TEXT NOT NULL,
                    file_count INTEGER NOT NULL,
                    total_size INTEGER NOT NULL,
                    created_at INTEGER NOT NULL,
                    FOREIGN KEY (parent_commit_id) REFERENCES commits (id) DEFERRABLE INITIALLY DEFERRED
                );

                CREATE TABLE IF NOT EXISTS commit_files (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    commit_id TEXT NOT NULL,
                    file_path TEXT NOT NULL,
                    file_hash TEXT NOT NULL,
                    file_size INTEGER NOT NULL,
                    last_modified INTEGER NOT NULL,
                    permissions TEXT,
                    FOREIGN KEY (commit_id) REFERENCES commits (id) ON DELETE CASCADE
                );

                CREATE TABLE IF NOT EXISTS branches (
                    name TEXT PRIMARY KEY,
                    commit_id TEXT,
                    updated_at INTEGER NOT NULL,
                    FOREIGN KEY (commit_id) REFERENCES commits (id) DEFERRABLE INITIALLY DEFERRED
                );

                CREATE INDEX IF NOT EXISTS idx_commits_timestamp ON commits (timestamp);
                CREATE INDEX IF NOT EXISTS idx_commit_files_commit_id ON commit_files (commit_id);
                CREATE INDEX IF NOT EXISTS idx_commit_files_file_hash ON commit_files (file_hash);

                -- Initialize main branch without commit_id (will be set after first commit)
                INSERT OR IGNORE INTO branches (name, commit_id, updated_at) VALUES ('main', NULL, 0);
            ";

            createTablesCommand.ExecuteNonQuery();
        }

        /// <summary>
        /// Create a new backup commit with all vault files
        /// </summary>
        /// <param name="message">Commit message</param>
        /// <param name="branchName">Branch name (default: main)</param>
        /// <returns>Commit ID if successful</returns>
        public async Task<string> CreateCommitAsync(string message, string branchName = "main")
        {
            if (string.IsNullOrEmpty(_vaultPath) || !Directory.Exists(_vaultPath))
            {
                _logger?.LogEvent("Cannot create commit - vault path is empty or doesn't exist", "GitLikeBackupManager", LogLevel.Warning);
                return null;
            }

            await _semaphore.WaitAsync();
            try
            {
                try
                {
                    var commitId = Guid.NewGuid().ToString();
                    var timestamp = DateTimeOffset.Now.ToUnixTimeSeconds();
                    var files = new List<BackupFileEntry>();

                    _logger?.LogEvent($"Starting backup commit: {message}", "GitLikeBackupManager");

                    // Get parent commit ID
                    string parentCommitId = GetLatestCommitId(branchName);

                    // Scan all files in vault
                    var vaultFiles = Directory.GetFiles(_vaultPath, "*", SearchOption.AllDirectories).ToArray();
                    var totalFiles = vaultFiles.Length;
                    var processedFiles = 0;
                    var totalSize = 0L;

                    foreach (var filePath in vaultFiles)
                    {
                        try
                        {
                            var relativePath = Path.GetRelativePath(_vaultPath, filePath);
                            var fileInfo = new FileInfo(filePath);
                            
                            // Calculate file hash
                            var fileHash = CalculateFileHash(filePath);
                            
                            // Store file content if not already exists
                            await StoreFileContentAsync(fileHash, filePath);

                            // Add to commit files
                            files.Add(new BackupFileEntry
                            {
                                Path = relativePath,
                                Hash = fileHash,
                                Size = fileInfo.Length,
                                LastModified = fileInfo.LastWriteTime,
                                Permissions = GetFilePermissions(filePath)
                            });

                            totalSize += fileInfo.Length;
                            processedFiles++;

                            // Report progress
                            ReportProgress(processedFiles, totalFiles, $"Processing: {Path.GetFileName(filePath)}");
                        }
                        catch (Exception ex)
                        {
                            _logger?.LogEvent($"Failed to process file {filePath}: {ex.Message}", "GitLikeBackupManager", LogLevel.Warning);
                        }
                    }

                    // Save commit to database
                    SaveCommit(commitId, timestamp, message, parentCommitId, files, totalSize);

                    // Update branch pointer
                    UpdateBranch(branchName, commitId);

                    _logger?.LogEvent($"Backup commit created: {commitId} with {files.Count} files", "GitLikeBackupManager");
                    
                    // Fire commit created event
                    CommitCreated?.Invoke(this, new BackupCommitEventArgs
                    {
                        CommitId = commitId,
                        Message = message,
                        FileCount = files.Count,
                        TotalSize = totalSize,
                        BranchName = branchName
                    });

                    return commitId;
                }
                catch (SqliteException sqlEx) when (sqlEx.SqliteErrorCode == 19) // SQLITE_CONSTRAINT
                {
                    _logger?.LogEvent($"SQLite constraint violation during backup commit: {sqlEx.Message}", "GitLikeBackupManager", LogLevel.Error);
                    _logger?.LogEvent($"This may be due to foreign key constraints. Attempting to recreate database...", "GitLikeBackupManager", LogLevel.Warning);
                    
                    // Try to recreate the database schema
                    try
                    {
                        await ClearBackupAsync();
                        return await CreateCommitAsync(message, branchName); // Retry once
                    }
                    catch (Exception retryEx)
                    {
                        _logger?.LogEvent($"Failed to recover from constraint violation: {retryEx.Message}", "GitLikeBackupManager", LogLevel.Error);
                        return null;
                    }
                }
                catch (Exception ex)
                {
                    _logger?.LogEvent($"Failed to create backup commit: {ex.Message}", "GitLikeBackupManager", LogLevel.Error);
                    _logger?.LogEvent($"Exception type: {ex.GetType().Name}, Stack trace: {ex.StackTrace}", "GitLikeBackupManager", LogLevel.Error);
                    return null;
                }
            }
            finally
            {
                _semaphore.Release();
            }
        }

        /// <summary>
        /// Store file content in object store using content-addressable storage
        /// </summary>
        private async Task StoreFileContentAsync(string hash, string filePath)
        {
            var objectPath = GetObjectPath(hash);
            
            // Only store if not already exists (deduplication)
            if (!File.Exists(objectPath))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(objectPath));
                await File.ReadAllBytesAsync(filePath).ContinueWith(async task => 
                {
                    await File.WriteAllBytesAsync(objectPath, task.Result);
                    
                    // Set hidden and system attributes
                    var fileInfo = new FileInfo(objectPath);
                    fileInfo.Attributes |= FileAttributes.Hidden | FileAttributes.System;
                });
            }
        }

        /// <summary>
        /// Get object storage path for a hash
        /// </summary>
        private string GetObjectPath(string hash)
        {
            // Split hash into directory structure like Git (first 2 chars as dir, rest as filename)
            return Path.Combine(_objectStorePath, hash.Substring(0, 2), hash.Substring(2));
        }

        /// <summary>
        /// Calculate SHA-256 hash of file content
        /// </summary>
        private string CalculateFileHash(string filePath)
        {
            using var sha256 = SHA256.Create();
            using var stream = File.OpenRead(filePath);
            var hash = sha256.ComputeHash(stream);
            return Convert.ToHexString(hash).ToLowerInvariant();
        }

        /// <summary>
        /// Get file permissions as string
        /// </summary>
        private string GetFilePermissions(string filePath)
        {
            try
            {
                var attributes = File.GetAttributes(filePath);
                return attributes.ToString();
            }
            catch
            {
                return "Normal";
            }
        }

        /// <summary>
        /// Save commit information to database
        /// </summary>
        private void SaveCommit(string commitId, long timestamp, string message, string parentCommitId, 
                               List<BackupFileEntry> files, long totalSize)
        {
            using var connection = new SqliteConnection($"Data Source={_databasePath}");
            connection.Open();
            
            // Enable foreign key constraints
            var enableFkCommand = connection.CreateCommand();
            enableFkCommand.CommandText = "PRAGMA foreign_keys = ON;";
            enableFkCommand.ExecuteNonQuery();
            
            using var transaction = connection.BeginTransaction();

            try
            {
                // Insert commit
                var insertCommitCommand = connection.CreateCommand();
                insertCommitCommand.CommandText = @"
                    INSERT INTO commits (id, timestamp, message, parent_commit_id, vault_path, file_count, total_size, created_at)
                    VALUES ($id, $timestamp, $message, $parent, $vault_path, $file_count, $total_size, $created_at)
                ";
                insertCommitCommand.Parameters.AddWithValue("$id", commitId);
                insertCommitCommand.Parameters.AddWithValue("$timestamp", timestamp);
                insertCommitCommand.Parameters.AddWithValue("$message", message);
                // Use DBNull.Value for null parent commit ID instead of empty string
                insertCommitCommand.Parameters.AddWithValue("$parent", (object)parentCommitId ?? DBNull.Value);
                insertCommitCommand.Parameters.AddWithValue("$vault_path", _vaultPath);
                insertCommitCommand.Parameters.AddWithValue("$file_count", files.Count);
                insertCommitCommand.Parameters.AddWithValue("$total_size", totalSize);
                insertCommitCommand.Parameters.AddWithValue("$created_at", DateTimeOffset.Now.ToUnixTimeSeconds());
                insertCommitCommand.ExecuteNonQuery();

                // Insert commit files
                foreach (var file in files)
                {
                    var insertFileCommand = connection.CreateCommand();
                    insertFileCommand.CommandText = @"
                        INSERT INTO commit_files (commit_id, file_path, file_hash, file_size, last_modified, permissions)
                        VALUES ($commit_id, $file_path, $file_hash, $file_size, $last_modified, $permissions)
                    ";
                    insertFileCommand.Parameters.AddWithValue("$commit_id", commitId);
                    insertFileCommand.Parameters.AddWithValue("$file_path", file.Path);
                    insertFileCommand.Parameters.AddWithValue("$file_hash", file.Hash);
                    insertFileCommand.Parameters.AddWithValue("$file_size", file.Size);
                    insertFileCommand.Parameters.AddWithValue("$last_modified", ((DateTimeOffset)file.LastModified).ToUnixTimeSeconds());
                    insertFileCommand.Parameters.AddWithValue("$permissions", file.Permissions);
                    insertFileCommand.ExecuteNonQuery();
                }

                transaction.Commit();
            }
            catch
            {
                transaction.Rollback();
                throw;
            }
        }

        /// <summary>
        /// Update branch pointer to new commit
        /// </summary>
        private void UpdateBranch(string branchName, string commitId)
        {
            using var connection = new SqliteConnection($"Data Source={_databasePath}");
            connection.Open();
            
            // Enable foreign key constraints
            var enableFkCommand = connection.CreateCommand();
            enableFkCommand.CommandText = "PRAGMA foreign_keys = ON;";
            enableFkCommand.ExecuteNonQuery();

            var updateCommand = connection.CreateCommand();
            updateCommand.CommandText = @"
                INSERT OR REPLACE INTO branches (name, commit_id, updated_at)
                VALUES ($name, $commit_id, $updated_at)
            ";
            updateCommand.Parameters.AddWithValue("$name", branchName);
            updateCommand.Parameters.AddWithValue("$commit_id", commitId);
            updateCommand.Parameters.AddWithValue("$updated_at", DateTimeOffset.Now.ToUnixTimeSeconds());
            updateCommand.ExecuteNonQuery();
        }

        /// <summary>
        /// Get the latest commit ID for a branch
        /// </summary>
        private string GetLatestCommitId(string branchName)
        {
            using var connection = new SqliteConnection($"Data Source={_databasePath}");
            connection.Open();

            var selectCommand = connection.CreateCommand();
            selectCommand.CommandText = "SELECT commit_id FROM branches WHERE name = $name";
            selectCommand.Parameters.AddWithValue("$name", branchName);

            var result = selectCommand.ExecuteScalar();
            // Return null if no result, empty string, or DBNull
            if (result == null || result == DBNull.Value || string.IsNullOrEmpty(result.ToString()))
                return null;
            return result.ToString();
        }

        /// <summary>
        /// Restore a file from a specific commit
        /// </summary>
        public async Task<bool> RestoreFileAsync(string filePath, string restorePath, string commitId = null)
        {
            try
            {
                commitId ??= GetLatestCommitId("main");
                if (string.IsNullOrEmpty(commitId))
                {
                    _logger?.LogEvent("No commits found for file restoration", "GitLikeBackupManager", LogLevel.Warning);
                    return false;
                }

                using var connection = new SqliteConnection($"Data Source={_databasePath}");
                connection.Open();

                var selectCommand = connection.CreateCommand();
                selectCommand.CommandText = @"
                    SELECT file_hash, file_size, permissions FROM commit_files 
                    WHERE commit_id = $commit_id AND file_path = $file_path
                ";
                selectCommand.Parameters.AddWithValue("$commit_id", commitId);
                selectCommand.Parameters.AddWithValue("$file_path", Path.GetRelativePath(_vaultPath, filePath));

                using var reader = selectCommand.ExecuteReader();
                if (reader.Read())
                {
                    var fileHash = Convert.ToString(reader["file_hash"]);
                    var permissions = Convert.ToString(reader["permissions"]);

                    // Get file content from object store
                    var objectPath = GetObjectPath(fileHash);
                    if (File.Exists(objectPath))
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(restorePath));
                        await File.WriteAllBytesAsync(restorePath, await File.ReadAllBytesAsync(objectPath));

                        // Restore file attributes
                        if (Enum.TryParse<FileAttributes>(permissions, out var attrs))
                        {
                            File.SetAttributes(restorePath, attrs);
                        }

                        _logger?.LogEvent($"File restored from backup: {filePath} -> {restorePath}", "GitLikeBackupManager");
                        return true;
                    }
                }

                _logger?.LogEvent($"File not found in backup: {filePath}", "GitLikeBackupManager", LogLevel.Warning);
                return false;
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Failed to restore file {filePath}: {ex.Message}", "GitLikeBackupManager", LogLevel.Error);
                return false;
            }
        }

        /// <summary>
        /// Clear all backup data (used when vault changes)
        /// </summary>
        public async Task ClearBackupAsync()
        {
            try
            {
                if (Directory.Exists(_backupRootPath))
                {
                    Directory.Delete(_backupRootPath, true);
                    _logger?.LogEvent("Backup data cleared", "GitLikeBackupManager");
                }
                
                // Reinitialize
                InitializeBackupSystem();
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Failed to clear backup: {ex.Message}", "GitLikeBackupManager", LogLevel.Error);
            }
        }

        /// <summary>
        /// Get backup statistics
        /// </summary>
        public BackupStatistics GetBackupStatistics()
        {
            try
            {
                using var connection = new SqliteConnection($"Data Source={_databasePath}");
                connection.Open();

                var statsCommand = connection.CreateCommand();
                statsCommand.CommandText = @"
                    SELECT 
                        COUNT(*) as commit_count,
                        SUM(total_size) as total_backup_size,
                        MAX(timestamp) as last_backup_time
                    FROM commits
                ";

                using var reader = statsCommand.ExecuteReader();
                if (reader.Read())
                {
                    return new BackupStatistics
                    {
                        TotalCommits = Convert.ToInt32(reader["commit_count"]),
                        TotalBackupSize = reader.IsDBNull(reader.GetOrdinal("total_backup_size")) ? 0 : Convert.ToInt64(reader["total_backup_size"]),
                        LastBackupTime = reader.IsDBNull(reader.GetOrdinal("last_backup_time")) ? null : 
                                        DateTimeOffset.FromUnixTimeSeconds(Convert.ToInt64(reader["last_backup_time"])).DateTime
                    };
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Failed to get backup statistics: {ex.Message}", "GitLikeBackupManager", LogLevel.Error);
            }

            return new BackupStatistics();
        }

        /// <summary>
        /// Report progress to subscribers
        /// </summary>
        private void ReportProgress(int processedFiles, int totalFiles, string currentOperation)
        {
            ProgressReported?.Invoke(this, new BackupProgressEventArgs
            {
                ProcessedFiles = processedFiles,
                TotalFiles = totalFiles,
                CurrentOperation = currentOperation,
                ProgressPercentage = totalFiles > 0 ? (int)((double)processedFiles / totalFiles * 100) : 0
            });
        }

        /// <summary>
        /// Dispose resources
        /// </summary>
        public void Dispose()
        {
            if (!_disposed)
            {
                _disposed = true;
                _logger?.LogEvent("GitLikeBackupManager disposed", "GitLikeBackupManager");
            }
        }
    }

    /// <summary>
    /// Backup file entry
    /// </summary>
    public class BackupFileEntry
    {
        public string Path { get; set; }
        public string Hash { get; set; }
        public long Size { get; set; }
        public DateTime LastModified { get; set; }
        public string Permissions { get; set; }
    }

    /// <summary>
    /// Backup progress event arguments
    /// </summary>
    public class BackupProgressEventArgs : EventArgs
    {
        public int ProcessedFiles { get; set; }
        public int TotalFiles { get; set; }
        public string CurrentOperation { get; set; }
        public int ProgressPercentage { get; set; }
    }

    /// <summary>
    /// Backup commit event arguments
    /// </summary>
    public class BackupCommitEventArgs : EventArgs
    {
        public string CommitId { get; set; }
        public string Message { get; set; }
        public int FileCount { get; set; }
        public long TotalSize { get; set; }
        public string BranchName { get; set; }
    }

    /// <summary>
    /// Backup statistics
    /// </summary>
    public class BackupStatistics
    {
        public int TotalCommits { get; set; }
        public long TotalBackupSize { get; set; }
        public DateTime? LastBackupTime { get; set; }
    }
}
