using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NkkinSqlite;
using NkkinSqlite.Tests.Models;
using NUnit.Framework;
using SysLinAsync = System.Linq.AsyncEnumerable;

namespace NkkinSqlite.Tests;

/// <summary>
/// Tests for async operations (SQLiteAsyncConnection)
/// </summary>
[TestFixture]
public class AsyncTests
{
    private string _dbPath = null!;

    [SetUp]
    public void SetUp()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"nkkin_async_test_{Guid.NewGuid():N}.db");
    }

    [TearDown]
    public void TearDown()
    {
        if (File.Exists(_dbPath))
            File.Delete(_dbPath);
    }

    [Test]
    public async Task CreateTableAsync_CreatesTable()
    {
        await using var conn = new SQLiteAsyncConnection(_dbPath);
        await conn.CreateTableAsync<SimpleEntity>();

        var tableInfo = await conn.GetTableInfoAsync("SimpleEntity");
        Assert.That(tableInfo.Count, Is.EqualTo(5));
    }

    [Test]
    public async Task InsertAsync_InsertsEntity()
    {
        await using var conn = new SQLiteAsyncConnection(_dbPath);
        await conn.CreateTableAsync<SimpleEntity>();

        var entity = new SimpleEntity { Name = "Async", Age = 25, Score = 95.5, IsActive = true };
        var result = await conn.InsertAsync(entity);

        Assert.That(result, Is.EqualTo(1));
        Assert.That(entity.Id, Is.EqualTo(1));
    }

    [Test]
    public async Task InsertAsync_MultipleEntities_AutoIncrements()
    {
        await using var conn = new SQLiteAsyncConnection(_dbPath);
        await conn.CreateTableAsync<SimpleEntity>();

        var e1 = new SimpleEntity { Name = "First", Age = 1, Score = 1.0, IsActive = true };
        var e2 = new SimpleEntity { Name = "Second", Age = 2, Score = 2.0, IsActive = true };

        await conn.InsertAsync(e1);
        await conn.InsertAsync(e2);

        Assert.That(e1.Id, Is.EqualTo(1));
        Assert.That(e2.Id, Is.EqualTo(2));
    }

    [Test]
    public async Task FindAsync_ByPrimaryKey_ReturnsEntity()
    {
        await using var conn = new SQLiteAsyncConnection(_dbPath);
        await conn.CreateTableAsync<SimpleEntity>();

        var entity = new SimpleEntity { Name = "FindMe", Age = 30, Score = 88.0, IsActive = true };
        await conn.InsertAsync(entity);

        var found = await conn.FindAsync<SimpleEntity>(entity.Id);

        Assert.That(found, Is.Not.Null);
        Assert.That(found!.Name, Is.EqualTo("FindMe"));
    }

    [Test]
    public async Task FindAsync_NonExistentKey_ReturnsNull()
    {
        await using var conn = new SQLiteAsyncConnection(_dbPath);
        await conn.CreateTableAsync<SimpleEntity>();

        var found = await conn.FindAsync<SimpleEntity>(999);

        Assert.That(found, Is.Null);
    }

    [Test]
    public async Task GetAsync_ByPrimaryKey_ReturnsEntity()
    {
        await using var conn = new SQLiteAsyncConnection(_dbPath);
        await conn.CreateTableAsync<SimpleEntity>();

        var entity = new SimpleEntity { Name = "GetMe", Age = 30, Score = 88.0, IsActive = true };
        await conn.InsertAsync(entity);

        var found = await conn.GetAsync<SimpleEntity>(entity.Id);

        Assert.That(found.Name, Is.EqualTo("GetMe"));
    }

    [Test]
    public async Task GetAsync_NonExistentKey_Throws()
    {
        await using var conn = new SQLiteAsyncConnection(_dbPath);
        await conn.CreateTableAsync<SimpleEntity>();

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await conn.GetAsync<SimpleEntity>(999).AsTask());
    }

    [Test]
    public async Task UpdateAsync_UpdatesEntity()
    {
        await using var conn = new SQLiteAsyncConnection(_dbPath);
        await conn.CreateTableAsync<SimpleEntity>();

        var entity = new SimpleEntity { Name = "Original", Age = 20, Score = 50.0, IsActive = true };
        await conn.InsertAsync(entity);

        entity.Name = "Updated";
        entity.Age = 21;
        var result = await conn.UpdateAsync(entity);

        Assert.That(result, Is.EqualTo(1));

        var found = await conn.GetAsync<SimpleEntity>(entity.Id);
        Assert.That(found.Name, Is.EqualTo("Updated"));
    }

    [Test]
    public async Task DeleteAsync_DeletesEntity()
    {
        await using var conn = new SQLiteAsyncConnection(_dbPath);
        await conn.CreateTableAsync<SimpleEntity>();

        var entity = new SimpleEntity { Name = "ToDelete", Age = 25, Score = 10.0, IsActive = true };
        await conn.InsertAsync(entity);

        var result = await conn.DeleteAsync(entity);

        Assert.That(result, Is.EqualTo(1));
        Assert.That(await conn.FindAsync<SimpleEntity>(entity.Id), Is.Null);
    }

    [Test]
    public async Task DeleteAllAsync_DeletesAll()
    {
        await using var conn = new SQLiteAsyncConnection(_dbPath);
        await conn.CreateTableAsync<SimpleEntity>();

        for (int i = 0; i < 10; i++)
        {
            await conn.InsertAsync(new SimpleEntity { Name = $"Item {i}", Age = i, Score = i, IsActive = true });
        }

        var result = await conn.DeleteAllAsync<SimpleEntity>();

        Assert.That(result, Is.EqualTo(10));
        var list = await SysLinAsync.ToListAsync(conn.DeferredQueryAsync<SimpleEntity>("SELECT * FROM SimpleEntity"));
        Assert.That(list.Count, Is.EqualTo(0));
    }

    [Test]
    public async Task QueryAsync_RawSql_ReturnsList()
    {
        await using var conn = new SQLiteAsyncConnection(_dbPath);
        await conn.CreateTableAsync<SimpleEntity>();

        await conn.InsertAsync(new SimpleEntity { Name = "A", Age = 10, Score = 10.0, IsActive = true });
        await conn.InsertAsync(new SimpleEntity { Name = "B", Age = 20, Score = 20.0, IsActive = true });

        var results = await conn.QueryAsync<SimpleEntity>("SELECT * FROM SimpleEntity WHERE IsActive = 1 ORDER BY Age");

        Assert.That(results.Count, Is.EqualTo(2));
        Assert.That(results[0].Name, Is.EqualTo("A"));
    }

    [Test]
    public async Task ExecuteAsync_RawSql_Executes()
    {
        await using var conn = new SQLiteAsyncConnection(_dbPath);
        await conn.CreateTableAsync<SimpleEntity>();

        await conn.ExecuteAsync("INSERT INTO SimpleEntity (Name, Age, Score, IsActive) VALUES (?, ?, ?, ?)", "Raw", 99, 99.9, 1);

        var found = await conn.FindWithQueryAsync<SimpleEntity>("SELECT * FROM SimpleEntity WHERE Name = ?", CancellationToken.None, "Raw");
        Assert.That(found, Is.Not.Null);
        Assert.That(found!.Name, Is.EqualTo("Raw"));
    }

    [Test]
    public async Task ExecuteScalarAsync_ReturnsValue()
    {
        await using var conn = new SQLiteAsyncConnection(_dbPath);
        await conn.CreateTableAsync<SimpleEntity>();

        await conn.InsertAsync(new SimpleEntity { Name = "Test", Age = 10, Score = 10.0, IsActive = true });

        var count = await conn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM SimpleEntity");
        Assert.That(count, Is.EqualTo(1));
    }

    [Test]
    public async Task RunInTransactionAsync_CommitsOnSuccess()
    {
        await using var conn = new SQLiteAsyncConnection(_dbPath);
        await conn.CreateTableAsync<SimpleEntity>();

        await conn.RunInTransactionAsync(async () =>
        {
            await conn.InsertAsync(new SimpleEntity { Name = "Tx1", Age = 1, Score = 1, IsActive = true });
            await conn.InsertAsync(new SimpleEntity { Name = "Tx2", Age = 2, Score = 2, IsActive = true });
        });

        var list = await SysLinAsync.ToListAsync(conn.DeferredQueryAsync<SimpleEntity>("SELECT * FROM SimpleEntity"));
        Assert.That(list.Count, Is.EqualTo(2));
    }

    [Test]
    public async Task RunInTransactionAsync_RollsBackOnException()
    {
        await using var conn = new SQLiteAsyncConnection(_dbPath);
        await conn.CreateTableAsync<SimpleEntity>();

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await conn.RunInTransactionAsync(async () =>
            {
                await conn.InsertAsync(new SimpleEntity { Name = "Tx1", Age = 1, Score = 1, IsActive = true });
                throw new InvalidOperationException("Test exception");
            });
        });

        var list = await SysLinAsync.ToListAsync(conn.DeferredQueryAsync<SimpleEntity>("SELECT * FROM SimpleEntity"));
        Assert.That(list.Count, Is.EqualTo(0));
    }

    [Test]
    public async Task RunInTransactionAsync_Func_ReturnsValue()
    {
        await using var conn = new SQLiteAsyncConnection(_dbPath);
        await conn.CreateTableAsync<SimpleEntity>();

        var result = await conn.RunInTransactionAsync(async () =>
        {
            await conn.InsertAsync(new SimpleEntity { Name = "Func1", Age = 1, Score = 1, IsActive = true });
            return 42;
        });

        Assert.That(result, Is.EqualTo(42));
    }

    [Test]
    public async Task RunInTransactionAsync_SyncAction_Works()
    {
        await using var conn = new SQLiteAsyncConnection(_dbPath);
        await conn.CreateTableAsync<SimpleEntity>();

        await conn.RunInTransactionAsync(() =>
        {
            conn.Connection.Insert(new SimpleEntity { Name = "Sync1", Age = 1, Score = 1, IsActive = true });
            conn.Connection.Insert(new SimpleEntity { Name = "Sync2", Age = 2, Score = 2, IsActive = true });
        });

        var list = await SysLinAsync.ToListAsync(conn.DeferredQueryAsync<SimpleEntity>("SELECT * FROM SimpleEntity"));
        Assert.That(list.Count, Is.EqualTo(2));
    }

    [Test]
    public async Task RunInTransactionAsync_SyncFunc_Works()
    {
        await using var conn = new SQLiteAsyncConnection(_dbPath);
        await conn.CreateTableAsync<SimpleEntity>();

        var result = await conn.RunInTransactionAsync(() =>
        {
            conn.Connection.Insert(new SimpleEntity { Name = "Sync1", Age = 1, Score = 1, IsActive = true });
            return 99;
        });

        Assert.That(result, Is.EqualTo(99));
    }

    [Test]
    public async Task BeginTransactionAsync_CommitAsync_RollbackAsync_Work()
    {
        await using var conn = new SQLiteAsyncConnection(_dbPath);
        await conn.CreateTableAsync<SimpleEntity>();

        await conn.BeginTransactionAsync();
        await conn.InsertAsync(new SimpleEntity { Name = "Tx", Age = 1, Score = 1, IsActive = true });
        await conn.CommitAsync();

        var list = await SysLinAsync.ToListAsync(conn.DeferredQueryAsync<SimpleEntity>("SELECT * FROM SimpleEntity"));
        Assert.That(list.Count, Is.EqualTo(1));

        await conn.BeginTransactionAsync();
        await conn.InsertAsync(new SimpleEntity { Name = "Tx2", Age = 2, Score = 2, IsActive = true });
        await conn.RollbackAsync();

        list = await SysLinAsync.ToListAsync(conn.DeferredQueryAsync<SimpleEntity>("SELECT * FROM SimpleEntity"));
        Assert.That(list.Count, Is.EqualTo(1)); // Rolled back
    }

    [Test]
    public async Task SaveTransactionPointAsync_RollbackToAsync_Works()
    {
        await using var conn = new SQLiteAsyncConnection(_dbPath);
        await conn.CreateTableAsync<SimpleEntity>();

        await conn.BeginTransactionAsync();
        await conn.InsertAsync(new SimpleEntity { Name = "Before", Age = 1, Score = 1, IsActive = true });

        var savepoint = await conn.SaveTransactionPointAsync();
        await conn.InsertAsync(new SimpleEntity { Name = "After", Age = 2, Score = 2, IsActive = true });

        await conn.RollbackToAsync(savepoint);

        var count = (await SysLinAsync.ToListAsync(conn.DeferredQueryAsync<SimpleEntity>("SELECT * FROM SimpleEntity WHERE Name = 'After'"))).Count;
        Assert.That(count, Is.EqualTo(0));

        count = (await SysLinAsync.ToListAsync(conn.DeferredQueryAsync<SimpleEntity>("SELECT * FROM SimpleEntity WHERE Name = 'Before'"))).Count;
        Assert.That(count, Is.EqualTo(1));

        await conn.CommitAsync();
    }

    [Test]
    public async Task BackupAsync_CreatesBackup()
    {
        await using var conn = new SQLiteAsyncConnection(_dbPath);
        await conn.CreateTableAsync<SimpleEntity>();
        await conn.InsertAsync(new SimpleEntity { Name = "Backup", Age = 1, Score = 1, IsActive = true });

        var backupPath = Path.Combine(Path.GetTempPath(), $"backup_{Guid.NewGuid():N}.db");
        try
        {
            await conn.BackupAsync(backupPath);

            await using var backupConn = new SQLiteAsyncConnection(backupPath);
            var list = await SysLinAsync.ToListAsync(backupConn.DeferredQueryAsync<SimpleEntity>("SELECT * FROM SimpleEntity"));
            Assert.That(list.Count, Is.EqualTo(1));
        }
        finally
        {
            if (File.Exists(backupPath))
                File.Delete(backupPath);
        }
    }

    [Test]
    public async Task DeferredQueryAsync_StreamsResults()
    {
        await using var conn = new SQLiteAsyncConnection(_dbPath);
        await conn.CreateTableAsync<SimpleEntity>();

        for (int i = 0; i < 100; i++)
        {
            await conn.InsertAsync(new SimpleEntity { Name = $"Item {i}", Age = i, Score = i, IsActive = true });
        }

        var count = 0;
        await foreach (var _ in conn.DeferredQueryAsync<SimpleEntity>("SELECT * FROM SimpleEntity"))
        {
            count++;
        }

        Assert.That(count, Is.EqualTo(100));
    }

    [Test]
    public async Task TableQueryAsync_LinqWorks()
    {
        await using var conn = new SQLiteAsyncConnection(_dbPath);
        await conn.CreateTableAsync<SimpleEntity>();

        await conn.InsertAsync(new SimpleEntity { Name = "Active1", Age = 10, Score = 10.0, IsActive = true });
        await conn.InsertAsync(new SimpleEntity { Name = "Inactive", Age = 20, Score = 20.0, IsActive = false });
        await conn.InsertAsync(new SimpleEntity { Name = "Active2", Age = 30, Score = 30.0, IsActive = true });

        var active = await SysLinAsync.ToListAsync(conn.DeferredQueryAsync<SimpleEntity>("SELECT * FROM SimpleEntity WHERE IsActive = 1"));

        Assert.That(active.Count, Is.EqualTo(2));
        Assert.That(active.All(e => e.IsActive), Is.True);
    }

    [Test]
    public async Task DisposeAsync_CleansUp()
    {
        var conn = new SQLiteAsyncConnection(_dbPath);
        await conn.CreateTableAsync<SimpleEntity>();
        await conn.InsertAsync(new SimpleEntity { Name = "Test", Age = 1, Score = 1, IsActive = true });

        await conn.DisposeAsync();

        // Connection should be closed
        Assert.Throws<ObjectDisposedException>(() => { var h = conn.Connection.Handle; });
    }
}