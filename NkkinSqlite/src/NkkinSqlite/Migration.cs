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
using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace NkkinSqlite;

/// <summary>
/// Represents a database migration.
/// </summary>
public sealed class Migration
{
    /// <summary>
    /// Gets the migration version (timestamp or sequential number).
    /// </summary>
    public long Version { get; init; }

    /// <summary>
    /// Gets the migration description.
    /// </summary>
    public string Description { get; init; } = string.Empty;

    /// <summary>
    /// Gets the SQL to apply this migration.
    /// </summary>
    public string UpSql { get; init; } = string.Empty;

    /// <summary>
    /// Gets the SQL to rollback this migration.
    /// </summary>
    public string DownSql { get; init; } = string.Empty;

    /// <summary>
    /// Gets the timestamp when this migration was created.
    /// </summary>
    public DateTime CreatedAt { get; init; } = DateTime.UtcNow;

    /// <summary>
    /// Gets the author of this migration.
    /// </summary>
    public string Author { get; init; } = string.Empty;

    /// <summary>
    /// Gets additional metadata.
    /// </summary>
    public Dictionary<string, string> Metadata { get; init; } = new();
}

/// <summary>
/// Result of a migration operation.
/// </summary>
public sealed class MigrationResult
{
    /// <summary>
    /// Gets whether the migration was successful.
    /// </summary>
    public bool Success { get; init; }

    /// <summary>
    /// Gets the version that was migrated to.
    /// </summary>
    public long Version { get; init; }

    /// <summary>
    /// Gets the error message if failed.
    /// </summary>
    public string? Error { get; init; }

    /// <summary>
    /// Gets the time taken to execute the migration.
    /// </summary>
    public TimeSpan Duration { get; init; }

    /// <summary>
    /// Creates a successful result.
    /// </summary>
    public static MigrationResult Succeeded(long version, TimeSpan duration)
        => new() { Success = true, Version = version, Duration = duration };

    /// <summary>
    /// Creates a failed result.
    /// </summary>
    public static MigrationResult Failure(long version, string error, TimeSpan duration)
        => new() { Success = false, Version = version, Error = error, Duration = duration };
}

/// <summary>
/// Migration manager for applying and tracking database migrations.
/// </summary>
public sealed class MigrationManager : IDisposable
{
    private readonly SQLiteConnection _connection;
    private readonly List<Migration> _migrations = new();
    private readonly string _migrationsTable = "__migrations";
    private bool _disposed;

    /// <summary>
    /// Gets the current migration version.
    /// </summary>
    public long CurrentVersion { get; private set; }

    /// <summary>
    /// Gets the pending migrations.
    /// </summary>
    public IReadOnlyList<Migration> PendingMigrations => _migrations
        .Where(m => m.Version > CurrentVersion)
        .OrderBy(m => m.Version)
        .ToImmutableList();

    /// <summary>
    /// Initializes a new migration manager.
    /// </summary>
    /// <param name="connection">The SQLite connection.</param>
    /// <param name="migrationsTable">The name of the migrations tracking table.</param>
    public MigrationManager(SQLiteConnection connection, string migrationsTable = "__migrations")
    {
        _connection = connection ?? throw new ArgumentNullException(nameof(connection));
        _migrationsTable = migrationsTable ?? "__migrations";

        InitializeMigrationsTable();
        LoadMigrations();
    }

    /// <summary>
    /// Adds a migration to be applied.
    /// </summary>
    public MigrationManager AddMigration(Migration migration)
    {
        ArgumentNullException.ThrowIfNull(migration);

        if (migration.Version <= CurrentVersion)
            throw new ArgumentException($"Migration version {migration.Version} is already applied", nameof(migration));

        if (_migrations.Count > 0 && migration.Version <= _migrations[^1].Version)
            throw new ArgumentException($"Migration version {migration.Version} must be greater than previously registered versions", nameof(migration));

        _migrations.Add(migration);
        _migrations.Sort((a, b) => a.Version.CompareTo(b.Version));
        return this;
    }

    /// <summary>
    /// Adds multiple migrations.
    /// </summary>
    public MigrationManager AddMigrations(IEnumerable<Migration> migrations)
    {
        foreach (var m in migrations)
            AddMigration(m);
        return this;
    }

    /// <summary>
    /// Adds a migration from SQL strings.
    /// </summary>
    public MigrationManager AddMigration(long version, string description, string upSql, string downSql = "", string author = "")
    {
        return AddMigration(new Migration
        {
            Version = version,
            Description = description,
            UpSql = upSql,
            DownSql = downSql,
            Author = author
        });
    }

    /// <summary>
    /// Adds a migration from a class implementing IMigration.
    /// </summary>
    public MigrationManager AddMigration<T>() where T : IMigration, new()
    {
        var migration = new T();
        return AddMigration(new Migration
        {
            Version = migration.Version,
            Description = migration.Description,
            UpSql = migration.UpSql,
            DownSql = migration.DownSql,
            Author = migration.Author
        });
    }

    /// <summary>
    /// Applies all pending migrations.
    /// </summary>
    /// <returns>Results of each migration.</returns>
    public List<MigrationResult> Migrate()
    {
        var results = new List<MigrationResult>();
        var pending = PendingMigrations.ToList();

        foreach (var migration in pending)
        {
            var result = ApplyMigration(migration);
            results.Add(result);

            if (!result.Success)
                break;
        }

        return results;
    }

    /// <summary>
    /// Applies all pending migrations asynchronously.
    /// </summary>
    public async Task<List<MigrationResult>> MigrateAsync(CancellationToken cancellationToken = default)
    {
        var results = new List<MigrationResult>();
        var pending = PendingMigrations.ToList();

        foreach (var migration in pending)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = await Task.Run(() => ApplyMigration(migration), cancellationToken).ConfigureAwait(false);
            results.Add(result);

            if (!result.Success)
                break;
        }

        return results;
    }

    /// <summary>
    /// Rolls back the last applied migration.
    /// </summary>
    public MigrationResult Rollback()
    {
        var applied = _migrations
            .Where(m => m.Version <= CurrentVersion)
            .OrderByDescending(m => m.Version)
            .FirstOrDefault();

        if (applied == null)
            return MigrationResult.Failure(CurrentVersion, "No migrations to rollback", TimeSpan.Zero);

        return RollbackMigration(applied);
    }

    /// <summary>
    /// Rolls back to a specific version.
    /// </summary>
    public List<MigrationResult> RollbackTo(long targetVersion)
    {
        var results = new List<MigrationResult>();

        if (targetVersion >= CurrentVersion)
            return results;

        var toRollback = _migrations
            .Where(m => m.Version <= CurrentVersion && m.Version > targetVersion)
            .OrderByDescending(m => m.Version)
            .ToList();

        foreach (var migration in toRollback)
        {
            var result = RollbackMigration(migration);
            results.Add(result);

            if (!result.Success)
                break;
        }

        return results;
    }

    /// <summary>
    /// Gets the migration history.
    /// </summary>
    public List<MigrationHistory> GetHistory()
    {
        var sql = $@"SELECT version, description, applied_at, author, duration_ms, success, error
                     FROM ""{_migrationsTable}""
                     ORDER BY version";

        return _connection.Query<MigrationHistory>(sql);
    }

    /// <summary>
    /// Validates that applied migrations match the registered migrations.
    /// </summary>
    public ValidationResult Validate()
    {
        var applied = _connection.Query<MigrationHistory>(
            $@"SELECT version FROM ""{_migrationsTable}"" ORDER BY version");

        var appliedVersions = applied.Select(a => a.Version).ToHashSet();
        var registeredVersions = _migrations.Select(m => m.Version).ToHashSet();

        var missing = registeredVersions.Except(appliedVersions).OrderBy(v => v).ToList();
        var extra = appliedVersions.Except(registeredVersions).OrderBy(v => v).ToList();

        var mismatched = new List<long>();
        foreach (var migration in _migrations.Where(m => appliedVersions.Contains(m.Version)))
        {
            var history = _connection.Query<MigrationHistory>(
                $@"SELECT * FROM ""{_migrationsTable}"" WHERE version = ?", migration.Version).FirstOrDefault();

            if (history != null && history.Checksum != ComputeChecksum(migration.UpSql))
            {
                mismatched.Add(migration.Version);
            }
        }

        return new ValidationResult
        {
            IsValid = missing.Count == 0 && extra.Count == 0 && mismatched.Count == 0,
            MissingVersions = missing,
            ExtraVersions = extra,
            MismatchedVersions = mismatched
        };
    }

    /// <summary>
    /// Repairs the migration history by re-applying checksums.
    /// </summary>
    public void RepairHistory()
    {
        foreach (var migration in _migrations.Where(m => m.Version <= CurrentVersion))
        {
            var checksum = ComputeChecksum(migration.UpSql);
            _connection.Execute(
                $@"UPDATE ""{_migrationsTable}"" SET checksum = ? WHERE version = ?",
                checksum, migration.Version);
        }
    }

    private void InitializeMigrationsTable()
    {
        _connection.Execute($@"
            CREATE TABLE IF NOT EXISTS ""{_migrationsTable}"" (
                version INTEGER PRIMARY KEY,
                description TEXT NOT NULL,
                up_sql TEXT NOT NULL,
                down_sql TEXT,
                checksum TEXT NOT NULL,
                applied_at TEXT NOT NULL DEFAULT (datetime('now')),
                author TEXT,
                duration_ms INTEGER NOT NULL DEFAULT 0,
                success INTEGER NOT NULL DEFAULT 1,
                error TEXT
            )");
    }

    private void LoadMigrations()
    {
        var applied = _connection.Query<MigrationHistory>(
            $@"SELECT version FROM ""{_migrationsTable}"" ORDER BY version");

        CurrentVersion = applied.Count > 0 ? applied.Max(a => a.Version) : 0;
    }

    private MigrationResult ApplyMigration(Migration migration)
    {
        var stopwatch = Stopwatch.StartNew();
        var checksum = ComputeChecksum(migration.UpSql);

        try
        {
            _connection.BeginTransaction();

            // Execute migration SQL
            if (!string.IsNullOrWhiteSpace(migration.UpSql))
            {
                var statements = SplitSql(migration.UpSql);
                foreach (var stmt in statements)
                {
                    if (!string.IsNullOrWhiteSpace(stmt))
                        _connection.Execute(stmt);
                }
            }

            // Record migration
            _connection.Execute(
                $@"INSERT INTO ""{_migrationsTable}""
                  (version, description, up_sql, down_sql, checksum, author, duration_ms, success)
                  VALUES (?, ?, ?, ?, ?, ?, ?, 1)",
                migration.Version,
                migration.Description,
                migration.UpSql,
                migration.DownSql ?? "",
                checksum,
                migration.Author,
                stopwatch.ElapsedMilliseconds);

            _connection.Commit();
            CurrentVersion = migration.Version;

            stopwatch.Stop();
            return MigrationResult.Succeeded(migration.Version, stopwatch.Elapsed);
        }
        catch (Exception ex)
        {
            try { _connection.Rollback(); } catch { }

            stopwatch.Stop();
            var result = MigrationResult.Failure(migration.Version, ex.Message, stopwatch.Elapsed);

            // Record failure
            try
            {
                _connection.Execute(
                    $@"INSERT INTO ""{_migrationsTable}""
                      (version, description, up_sql, down_sql, checksum, author, duration_ms, success, error)
                      VALUES (?, ?, ?, ?, ?, ?, ?, 0, ?)",
                    migration.Version,
                    migration.Description,
                    migration.UpSql,
                    migration.DownSql ?? "",
                    checksum,
                    migration.Author,
                    stopwatch.ElapsedMilliseconds,
                    ex.Message);
            }
            catch { }

            return result;
        }
    }

    private MigrationResult RollbackMigration(Migration migration)
    {
        var stopwatch = Stopwatch.StartNew();

        try
        {
            _connection.BeginTransaction();

            if (!string.IsNullOrWhiteSpace(migration.DownSql))
            {
                var statements = SplitSql(migration.DownSql);
                foreach (var stmt in statements)
                {
                    if (!string.IsNullOrWhiteSpace(stmt))
                        _connection.Execute(stmt);
                }
            }

            _connection.Execute(
                $@"DELETE FROM ""{_migrationsTable}"" WHERE version = ?",
                migration.Version);

            _connection.Commit();
            CurrentVersion = _migrations.Where(m => m.Version < migration.Version)
                .Select(m => m.Version).DefaultIfEmpty(0).Max();

            stopwatch.Stop();
            return MigrationResult.Succeeded(migration.Version, stopwatch.Elapsed);
        }
        catch (Exception ex)
        {
            try { _connection.Rollback(); } catch { }

            stopwatch.Stop();
            return MigrationResult.Failure(migration.Version, ex.Message, stopwatch.Elapsed);
        }
    }

    private static string ComputeChecksum(string sql)
    {
        using var sha256 = System.Security.Cryptography.SHA256.Create();
        var bytes = Encoding.UTF8.GetBytes(sql ?? "");
        var hash = sha256.ComputeHash(bytes);
        return Convert.ToHexString(hash);
    }

    private static string[] SplitSql(string sql)
    {
        var statements = new List<string>();
        var current = new StringBuilder();
        bool inSingleQuote = false, inDoubleQuote = false, inMultiLineComment = false, inSingleLineComment = false;

        for (int i = 0; i < sql.Length; i++)
        {
            char c = sql[i];
            char next = i + 1 < sql.Length ? sql[i + 1] : '\0';

            if (!inSingleQuote && !inDoubleQuote && !inMultiLineComment && !inSingleLineComment)
            {
                if (c == '-' && i + 1 < sql.Length && sql[i + 1] == '-')
                {
                    inSingleLineComment = true;
                }
                else if (c == '/' && i + 1 < sql.Length && sql[i + 1] == '*')
                {
                    inMultiLineComment = true;
                    i++;
                }
            }
            else if (inSingleLineComment)
            {
                if (c == '\n') inSingleLineComment = false;
            }
            else if (inMultiLineComment)
            {
                if (c == '*' && i + 1 < sql.Length && sql[i + 1] == '/')
                {
                    inMultiLineComment = false;
                    i++;
                }
            }
            else
            {
                if (c == '\'' && !inDoubleQuote)
                    inSingleQuote = !inSingleQuote;
                else if (c == '"' && !inSingleQuote)
                    inDoubleQuote = !inDoubleQuote;
                else if (c == ';' && !inSingleQuote && !inDoubleQuote)
                {
                    var stmt = current.ToString().Trim();
                    if (!string.IsNullOrWhiteSpace(stmt))
                        statements.Add(stmt);
                    current.Clear();
                    continue;
                }
            }

            if (!inSingleLineComment && !inMultiLineComment)
                current.Append(c);
        }

        var last = current.ToString().Trim();
        if (!string.IsNullOrWhiteSpace(last))
            statements.Add(last);

        return statements.ToArray();
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
        }
    }

    public void DisposeAsync() => Dispose();
}

/// <summary>
/// Interface for code-based migrations.
/// </summary>
public interface IMigration
{
    long Version { get; }
    string Description { get; }
    string UpSql { get; }
    string DownSql { get; }
    string Author { get; }
}

/// <summary>
/// Migration history record.
/// </summary>
public sealed class MigrationHistory
{
    public long Version { get; init; }
    public string Description { get; init; } = string.Empty;
    [Column("up_sql")]
    public string UpSql { get; init; } = string.Empty;
    [Column("down_sql")]
    public string DownSql { get; init; } = string.Empty;
    public string Checksum { get; init; } = string.Empty;
    [Column("applied_at")]
    public DateTime AppliedAt { get; init; }
    public string Author { get; init; } = string.Empty;
    [Column("duration_ms")]
    public long DurationMs { get; init; }
    [Column("success")]
    public bool Success { get; init; }
    public string? Error { get; init; }
}

/// <summary>
/// Result of migration validation.
/// </summary>
public sealed class ValidationResult
{
    public bool IsValid { get; init; }
    public List<long> MissingVersions { get; init; } = new();
    public List<long> ExtraVersions { get; init; } = new();
    public List<long> MismatchedVersions { get; init; } = new();

    public override string ToString()
    {
        if (IsValid) return "All migrations are valid";

        var parts = new List<string>();
        if (MissingVersions.Count > 0)
            parts.Add($"Missing: {string.Join(", ", MissingVersions)}");
        if (ExtraVersions.Count > 0)
            parts.Add($"Extra: {string.Join(", ", ExtraVersions)}");
        if (MismatchedVersions.Count > 0)
            parts.Add($"Mismatched: {string.Join(", ", MismatchedVersions)}");
        return string.Join("; ", parts);
    }
}