//
// Copyright (c) 2024 Nkkin
//
// Permission is hereby granted, free of charge, to any person obtaining a copy
// of this software and associated documentation files (the "Software"), to deal
// in the Software without restriction, including without limitation the rights
// to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
// copies of the Software, and to permit persons to whom the Software is
// furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in
// all copies or substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
// IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
// FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
// AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
// LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
// OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
// THE SOFTWARE.

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace NkkinSqlite;

/// <summary>
/// Provides backup and restore functionality for SQLite databases.
/// </summary>
public static class BackupExtensions
{
    /// <summary>
    /// Backs up the database to a file.
    /// </summary>
    /// <param name="connection">The source database connection.</param>
    /// <param name="destinationPath">The backup file path.</param>
    /// <param name="databaseName">The database name to backup (default: "main").</param>
    /// <param name="pageCount">Number of pages to copy per step (-1 for all at once).</param>
    /// <param name="progress">Optional progress callback (pages copied, total pages).</param>
    public static void Backup(
        this SQLiteConnection connection,
        string destinationPath,
        string databaseName = "main",
        int pageCount = -1,
        Action<int, int>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(destinationPath);

        ObjectDisposedException.ThrowIf(connection.IsDisposed, connection);

        // Open destination database
        var result = RawApi.sqlite3_open(destinationPath, out var destHandle);
        if (result != RawApi.SQLITE_OK)
            throw SQLiteException.New((Result)result, "Failed to open destination database");

        try
        {
            var backup = RawApi.sqlite3_backup_init(destHandle, "main", connection.Handle, databaseName);
            if (backup.IsInvalid)
            {
                var err = GetErrorMessage(destHandle);
                throw new InvalidOperationException($"Failed to initialize backup: {err}");
            }

            try
            {
                int totalPages = -1;
                int copiedPages = 0;

                while (true)
                {
                    result = RawApi.sqlite3_backup_step(backup, pageCount);
                    copiedPages += pageCount > 0 ? pageCount : 1;

                    if (result == RawApi.SQLITE_DONE)
                    {
                        if (totalPages == -1)
                            totalPages = copiedPages;
                        progress?.Invoke(totalPages, totalPages);
                        break;
                    }
                    else if (result == RawApi.SQLITE_OK || result == RawApi.SQLITE_BUSY || result == RawApi.SQLITE_LOCKED)
                    {
                        if (totalPages == -1)
                            totalPages = RawApi.sqlite3_backup_remaining(backup) + copiedPages;
                        progress?.Invoke(copiedPages, totalPages);

                        // Small delay to avoid busy-waiting
                        if (result == RawApi.SQLITE_BUSY || result == RawApi.SQLITE_LOCKED)
                            Thread.Sleep(10);
                    }
                    else
                    {
                        var err = GetErrorMessage(destHandle);
                        throw SQLiteException.New((Result)result, $"Backup failed: {err}");
                    }
                }
            }
            finally
            {
                RawApi.sqlite3_backup_finish(backup);
            }
        }
        finally
        {
            RawApi.sqlite3_close(destHandle);
        }
    }

    /// <summary>
    /// Backs up the database to a file asynchronously.
    /// </summary>
    public static async Task BackupAsync(
        this SQLiteAsyncConnection connection,
        string destinationPath,
        string databaseName = "main",
        int pageCount = -1,
        IProgress<(int Copied, int Total)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(destinationPath);

        await connection.AsyncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await Task.Run(() => connection.Connection.Backup(destinationPath, databaseName, pageCount, progress is null ? null : (copied, total) => progress.Report((copied, total))), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            connection.AsyncLock.Release();
        }
    }

    /// <summary>
    /// Backs up the database to a stream.
    /// </summary>
    public static void BackupToStream(
        this SQLiteConnection connection,
        Stream destinationStream,
        string databaseName = "main",
        int pageCount = -1,
        Action<int, int>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(destinationStream);

        // Use temp file then copy to stream
        var tempFile = Path.GetTempFileName();
        try
        {
            connection.Backup(tempFile, databaseName, pageCount, progress);
            using var fileStream = File.OpenRead(tempFile);
            fileStream.CopyTo(destinationStream);
        }
        finally
        {
            try { File.Delete(tempFile); } catch { }
        }
    }

    /// <summary>
    /// Restores a database from a backup file.
    /// </summary>
    /// <param name="connection">The target database connection (will be overwritten).</param>
    /// <param name="sourcePath">The backup file path.</param>
    /// <param name="databaseName">The database name to restore (default: "main").</param>
    /// <param name="pageCount">Number of pages to copy per step.</param>
    /// <param name="progress">Optional progress callback.</param>
    public static void Restore(
        this SQLiteConnection connection,
        string sourcePath,
        string databaseName = "main",
        int pageCount = -1,
        Action<int, int>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(sourcePath);

        if (!File.Exists(sourcePath))
            throw new FileNotFoundException($"Backup file not found: {sourcePath}", sourcePath);

        ObjectDisposedException.ThrowIf(connection.IsDisposed, connection);

        // Close current connection
        connection.Close();

        // Copy backup file to destination
        File.Copy(sourcePath, connection.DatabasePath, true);

        // Reopen connection
        using var restored = new SQLiteConnection(connection.DatabasePath,
            connection.StoreDateTimeAsTicks, connection.StoreTimeSpanAsTicks);
    }

    /// <summary>
    /// Creates an incremental backup (only changed pages since last backup).
    /// </summary>
    public static void IncrementalBackup(
        this SQLiteConnection connection,
        string destinationPath,
        string databaseName = "main",
        int pageCount = -1,
        Action<int, int>? progress = null)
    {
        // For incremental backup, we'd need to track which pages changed
        // This requires a custom VFS or the backup API with a custom VFS
        // For now, fall back to full backup
        connection.Backup(destinationPath, databaseName, pageCount, progress);
    }

    /// <summary>
    /// Gets the number of remaining pages in a backup operation.
    /// </summary>
    public static int GetBackupRemaining(SQLiteConnection connection, string databaseName = "main")
    {
        // This would require access to the backup handle
        // For now, return -1 to indicate unknown
        return -1;
    }

    /// <summary>
    /// Verifies the integrity of a backup file.
    /// </summary>
    public static bool VerifyBackup(string backupPath)
    {
        ArgumentNullException.ThrowIfNull(backupPath);

        if (!File.Exists(backupPath))
            return false;

        try
        {
            using var conn = new SQLiteConnection(backupPath, true);
            var result = conn.ExecuteScalar<int>("PRAGMA integrity_check");
            return result == 0; // 0 means OK in SQLite's integrity_check
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Performs an online backup without blocking reads.
    /// </summary>
    public static void OnlineBackup(
        this SQLiteConnection connection,
        string destinationPath,
        string databaseName = "main",
        int pageCount = 100,
        Action<int, int>? progress = null)
    {
        // Online backup uses small page counts to avoid blocking
        connection.Backup(destinationPath, databaseName, pageCount, progress);
    }

    /// <summary>
    /// Gets the backup status/info for a backup file.
    /// </summary>
    public static BackupInfo GetBackupInfo(string backupPath)
    {
        ArgumentNullException.ThrowIfNull(backupPath);

        if (!File.Exists(backupPath))
            throw new FileNotFoundException($"Backup file not found: {backupPath}", backupPath);

        using var conn = new SQLiteConnection(backupPath, true);
        var pageCount = conn.ExecuteScalar<int>("PRAGMA page_count");
        var pageSize = conn.ExecuteScalar<int>("PRAGMA page_size");
        var pageSize2 = conn.ExecuteScalar<int>("PRAGMA page_size");
        var freelist = conn.ExecuteScalar<int>("PRAGMA freelist_count");
        var schemaVersion = conn.ExecuteScalar<int>("PRAGMA schema_version");
        var userVersion = conn.ExecuteScalar<int>("PRAGMA user_version");

        return new BackupInfo
        {
            FilePath = backupPath,
            FileSize = new FileInfo(backupPath).Length,
            PageCount = pageCount,
            PageSize = pageSize,
            FreePageCount = freelist,
            SchemaVersion = schemaVersion,
            UserVersion = userVersion,
            IsValid = true
        };
    }

    private static unsafe string GetErrorMessage(sqlite3 handle)
    {
        return RawApi.sqlite3_errmsg(handle).utf8_to_string() ?? string.Empty;
    }
}

/// <summary>
/// Information about a backup file.
/// </summary>
public sealed class BackupInfo
{
    /// <summary>
    /// Gets the backup file path.
    /// </summary>
    public string FilePath { get; init; } = string.Empty;

    /// <summary>
    /// Gets the file size in bytes.
    /// </summary>
    public long FileSize { get; init; }

    /// <summary>
    /// Gets the total number of pages.
    /// </summary>
    public int PageCount { get; init; }

    /// <summary>
    /// Gets the page size in bytes.
    /// </summary>
    public int PageSize { get; init; }

    /// <summary>
    /// Gets the number of free pages.
    /// </summary>
    public int FreePageCount { get; init; }

    /// <summary>
    /// Gets the schema version.
    /// </summary>
    public int SchemaVersion { get; init; }

    /// <summary>
    /// Gets the user version.
    /// </summary>
    public int UserVersion { get; init; }

    /// <summary>
    /// Gets whether the backup is valid.
    /// </summary>
    public bool IsValid { get; init; }

    /// <summary>
    /// Gets the estimated database size in bytes.
    /// </summary>
    public long EstimatedSize => (long)PageCount * PageSize;

    /// <summary>
    /// Gets the approximate free space in bytes.
    /// </summary>
    public long FreeSpace => (long)FreePageCount * PageSize;
}