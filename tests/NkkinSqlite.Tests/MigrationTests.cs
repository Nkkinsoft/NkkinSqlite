using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NkkinSqlite;
using NUnit.Framework;

namespace NkkinSqlite.Tests;

/// <summary>
/// Tests for Migration functionality
/// </summary>
[TestFixture]
public class MigrationTests
{
    private string _dbPath = null!;
    private SQLiteConnection _conn = null!;

    [SetUp]
    public void SetUp()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"nkkin_mig_test_{Guid.NewGuid():N}.db");
        _conn = new SQLiteConnection(_dbPath);
    }

    [TearDown]
    public void TearDown()
    {
        _conn?.Dispose();
        if (File.Exists(_dbPath))
            File.Delete(_dbPath);
    }

    [Test]
    public void MigrationManager_CreatesMigrationsTable()
    {
        var manager = new MigrationManager(_conn);

        var tables = _conn.Query<TableName>("SELECT name FROM sqlite_master WHERE type='table' AND name='__migrations'");
        Assert.That(tables.Count, Is.EqualTo(1));
    }

    [Test]
    public void MigrationManager_AddAndApplyMigration()
    {
        var manager = new MigrationManager(_conn);

        manager.AddMigration(1, "Create users table",
            "CREATE TABLE Users (Id INTEGER PRIMARY KEY, Name TEXT NOT NULL)",
            "DROP TABLE Users");

        var results = manager.Migrate();

        Assert.That(results.Count, Is.EqualTo(1));
        Assert.That(results[0].Success, Is.True);
        Assert.That(results[0].Version, Is.EqualTo(1));
        Assert.That(manager.CurrentVersion, Is.EqualTo(1));

        // Verify table was created
        var users = _conn.Query<User>("SELECT * FROM Users");
        Assert.That(users.Count, Is.EqualTo(0));
    }

    [Test]
    public void MigrationManager_MultipleMigrations()
    {
        var manager = new MigrationManager(_conn);

        manager.AddMigration(1, "Create users",
            "CREATE TABLE Users (Id INTEGER PRIMARY KEY, Name TEXT)");
        manager.AddMigration(2, "Add email column",
            "ALTER TABLE Users ADD COLUMN Email TEXT",
            "ALTER TABLE Users DROP COLUMN Email");
        manager.AddMigration(3, "Create orders",
            "CREATE TABLE Orders (Id INTEGER PRIMARY KEY, UserId INTEGER, Amount REAL)");

        var results = manager.Migrate();

        Assert.That(results.Count, Is.EqualTo(3));
        Assert.That(results.All(r => r.Success), Is.True);
        Assert.That(manager.CurrentVersion, Is.EqualTo(3));
    }

    [Test]
    public void MigrationManager_Rollback()
    {
        var manager = new MigrationManager(_conn);

        manager.AddMigration(1, "Create users",
            "CREATE TABLE Users (Id INTEGER PRIMARY KEY, Name TEXT)");
        manager.AddMigration(2, "Create orders",
            "CREATE TABLE Orders (Id INTEGER PRIMARY KEY, UserId INTEGER)", "DROP TABLE Orders");

        manager.Migrate();
        Assert.That(manager.CurrentVersion, Is.EqualTo(2));

        var result = manager.Rollback();

        Assert.That(result.Success, Is.True);
        Assert.That(result.Version, Is.EqualTo(2));
        Assert.That(manager.CurrentVersion, Is.EqualTo(1));

        // Orders table should be dropped
        var tables = _conn.Query<TableName>("SELECT name FROM sqlite_master WHERE type='table' AND name='Orders'");
        Assert.That(tables.Count, Is.EqualTo(0));
    }

    [Test]
    public void MigrationManager_RollbackTo()
    {
        var manager = new MigrationManager(_conn);

        manager.AddMigration(1, "Create users", "CREATE TABLE Users (Id INTEGER PRIMARY KEY, Name TEXT)");
        manager.AddMigration(2, "Add email", "ALTER TABLE Users ADD COLUMN Email TEXT");
        manager.AddMigration(3, "Create orders", "CREATE TABLE Orders (Id INTEGER PRIMARY KEY, UserId INTEGER)");

        manager.Migrate();
        Assert.That(manager.CurrentVersion, Is.EqualTo(3));

        var results = manager.RollbackTo(1);

        Assert.That(results.Count, Is.EqualTo(2));
        Assert.That(results.All(r => r.Success), Is.True);
        Assert.That(manager.CurrentVersion, Is.EqualTo(1));
    }

    [Test]
    public void MigrationManager_Validate()
    {
        var manager = new MigrationManager(_conn);

        manager.AddMigration(1, "Create users", "CREATE TABLE Users (Id INTEGER PRIMARY KEY, Name TEXT)");
        manager.AddMigration(2, "Create orders", "CREATE TABLE Orders (Id INTEGER PRIMARY KEY, UserId INTEGER)");

        manager.Migrate();

        var validation = manager.Validate();

        Assert.That(validation.IsValid, Is.True);
        Assert.That(validation.MissingVersions.Count, Is.EqualTo(0));
        Assert.That(validation.ExtraVersions.Count, Is.EqualTo(0));
    }

    [Test]
    public void MigrationManager_DuplicateVersion_Throws()
    {
        var manager = new MigrationManager(_conn);

        manager.AddMigration(1, "First", "CREATE TABLE T1 (Id INTEGER)");

        Assert.Throws<ArgumentException>(() =>
            manager.AddMigration(1, "Duplicate", "CREATE TABLE T2 (Id INTEGER)"));
    }

    [Test]
    public void MigrationManager_OutOfOrderVersion_Throws()
    {
        var manager = new MigrationManager(_conn);

        manager.AddMigration(2, "Second", "CREATE TABLE T2 (Id INTEGER)");

        Assert.Throws<ArgumentException>(() =>
            manager.AddMigration(1, "First", "CREATE TABLE T1 (Id INTEGER)"));
    }

    [Test]
    public void MigrationManager_ApplyMigrationAsync()
    {
        var manager = new MigrationManager(_conn);

        manager.AddMigration(1, "Create users", "CREATE TABLE Users (Id INTEGER PRIMARY KEY, Name TEXT)");

        var results = manager.MigrateAsync().GetAwaiter().GetResult();

        Assert.That(results.Count, Is.EqualTo(1));
        Assert.That(results[0].Success, Is.True);
        Assert.That(manager.CurrentVersion, Is.EqualTo(1));
    }

    [Test]
    public void MigrationManager_GetHistory()
    {
        var manager = new MigrationManager(_conn);

        manager.AddMigration(1, "Create users", "CREATE TABLE Users (Id INTEGER PRIMARY KEY, Name TEXT)");
        manager.AddMigration(2, "Create orders", "CREATE TABLE Orders (Id INTEGER PRIMARY KEY, UserId INTEGER)");

        manager.Migrate();

        var history = manager.GetHistory();

        Assert.That(history.Count, Is.EqualTo(2));
        Assert.That(history[0].Version, Is.EqualTo(1));
        Assert.That(history[1].Version, Is.EqualTo(2));
        Assert.That(history.All(h => h.Success), Is.True);
    }

    [Test]
    public void MigrationManager_CustomTableName()
    {
        var manager = new MigrationManager(_conn, "custom_migrations");

        var tables = _conn.Query<TableName>("SELECT name FROM sqlite_master WHERE type='table' AND name='custom_migrations'");
        Assert.That(tables.Count, Is.EqualTo(1));

        manager.AddMigration(1, "Test", "CREATE TABLE Test (Id INTEGER)");
        manager.Migrate();

        Assert.That(manager.CurrentVersion, Is.EqualTo(1));
    }

    [Test]
    public void MigrationManager_FailedMigration_RecordsFailure()
    {
        var manager = new MigrationManager(_conn);

        manager.AddMigration(1, "Create users", "CREATE TABLE Users (Id INTEGER PRIMARY KEY, Name TEXT)");
        manager.AddMigration(2, "Invalid SQL", "THIS IS NOT VALID SQL");
        manager.AddMigration(3, "Create orders", "CREATE TABLE Orders (Id INTEGER PRIMARY KEY)");

        var results = manager.Migrate();

        Assert.That(results.Count, Is.EqualTo(2));
        Assert.That(results[0].Success, Is.True);
        Assert.That(results[1].Success, Is.False);
        Assert.That(results[1].Error, Is.Not.Null);
        Assert.That(manager.CurrentVersion, Is.EqualTo(1)); // Stays at last successful
    }

    [Test]
    public void MigrationManager_AddMigrationsFromList()
    {
        var manager = new MigrationManager(_conn);

        var migrations = new List<Migration>
        {
            new Migration { Version = 1, Description = "Create users", UpSql = "CREATE TABLE Users (Id INTEGER PRIMARY KEY, Name TEXT)" },
            new Migration { Version = 2, Description = "Create orders", UpSql = "CREATE TABLE Orders (Id INTEGER PRIMARY KEY, UserId INTEGER)" }
        };

        manager.AddMigrations(migrations);
        var results = manager.Migrate();

        Assert.That(results.Count, Is.EqualTo(2));
        Assert.That(results.All(r => r.Success), Is.True);
    }

    [Test]
    public void Migration_ComputeChecksum()
    {
        var sql = "CREATE TABLE Test (Id INTEGER PRIMARY KEY, Name TEXT)";
        var checksum1 = MigrationManager_ComputeChecksum(sql);
        var checksum2 = MigrationManager_ComputeChecksum(sql);

        Assert.That(checksum1, Is.EqualTo(checksum2));
        Assert.That(checksum1.Length, Is.EqualTo(64)); // SHA256 hex = 64 chars
    }

    private static string MigrationManager_ComputeChecksum(string sql)
    {
        // Access private method via reflection for testing
        var method = typeof(MigrationManager).GetMethod("ComputeChecksum",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        return (string)method!.Invoke(null, new object[] { sql })!;
    }

    private class TableName { public string Name { get; set; } = string.Empty; }
    private class User { public int Id { get; set; } public string Name { get; set; } = string.Empty; }
}