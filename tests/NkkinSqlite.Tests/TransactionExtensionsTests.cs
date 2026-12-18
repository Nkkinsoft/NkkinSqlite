using System;
using System.Threading.Tasks;
using NkkinSqlite;
using NUnit.Framework;

namespace NkkinSqlite.Tests;

/// <summary>
/// Tests for TransactionExtensions functionality
/// </summary>
[TestFixture]
public class TransactionExtensionsTests
{
    private string _dbPath = null!;
    private SQLiteConnection _conn = null!;

    [SetUp]
    public void SetUp()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"nkkin_tx_test_{Guid.NewGuid():N}.db");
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
    public void BeginTransaction_Default_Immediate()
    {
        _conn.CreateTable<SimpleEntity>();

        _conn.BeginTransaction();
        _conn.Insert(new SimpleEntity { Name = "Test", Age = 1, Score = 1, IsActive = true });
        _conn.Commit();

        var count = _conn.Table<SimpleEntity>().Count();
        Assert.That(count, Is.EqualTo(1));
    }

    [Test]
    public void BeginTransaction_Deferred()
    {
        _conn.CreateTable<SimpleEntity>();

        _conn.BeginTransaction(TransactionOptions.Deferred);
        _conn.Insert(new SimpleEntity { Name = "Test", Age = 1, Score = 1, IsActive = true });
        _conn.Commit();

        var count = _conn.Table<SimpleEntity>().Count();
        Assert.That(count, Is.EqualTo(1));
    }

    [Test]
    public void BeginTransaction_Immediate()
    {
        _conn.CreateTable<SimpleEntity>();

        _conn.BeginTransaction(TransactionOptions.Immediate);
        _conn.Insert(new SimpleEntity { Name = "Test", Age = 1, Score = 1, IsActive = true });
        _conn.Commit();

        var count = _conn.Table<SimpleEntity>().Count();
        Assert.That(count, Is.EqualTo(1));
    }

    [Test]
    public void BeginTransaction_Exclusive()
    {
        _conn.CreateTable<SimpleEntity>();

        _conn.BeginTransaction(TransactionOptions.Exclusive);
        _conn.Insert(new SimpleEntity { Name = "Test", Age = 1, Score = 1, IsActive = true });
        _conn.Commit();

        var count = _conn.Table<SimpleEntity>().Count();
        Assert.That(count, Is.EqualTo(1));
    }

    [Test]
    public void BeginTransaction_ReadOnly()
    {
        _conn.CreateTable<SimpleEntity>();
        _conn.Insert(new SimpleEntity { Name = "Existing", Age = 1, Score = 1, IsActive = true });

        _conn.BeginTransaction(TransactionOptions.ReadOnly);

        // Should be able to read
        var count = _conn.Table<SimpleEntity>().Count();
        Assert.That(count, Is.EqualTo(1));

        // Write should fail
        Assert.Throws<SQLiteException>(() =>
            _conn.Insert(new SimpleEntity { Name = "ShouldFail", Age = 2, Score = 2, IsActive = true }));

        _conn.Rollback();
    }

    [Test]
    public void RunInTransaction_CommitsOnSuccess()
    {
        _conn.CreateTable<SimpleEntity>();

        var result = _conn.RunInTransaction(TransactionOptions.None, () =>
        {
            _conn.Insert(new SimpleEntity { Name = "Tx1", Age = 1, Score = 1, IsActive = true });
            _conn.Insert(new SimpleEntity { Name = "Tx2", Age = 2, Score = 2, IsActive = true });
            return 42;
        });

        Assert.That(result, Is.EqualTo(42));
        var count = _conn.Table<SimpleEntity>().Count();
        Assert.That(count, Is.EqualTo(2));
    }

    [Test]
    public void RunInTransaction_RollbacksOnException()
    {
        _conn.CreateTable<SimpleEntity>();

        Assert.Throws<InvalidOperationException>(() =>
        {
            _conn.RunInTransaction(TransactionOptions.None, () =>
            {
                _conn.Insert(new SimpleEntity { Name = "Tx1", Age = 1, Score = 1, IsActive = true });
                throw new InvalidOperationException("Test error");
            });
        });

        var count = _conn.Table<SimpleEntity>().Count();
        Assert.That(count, Is.EqualTo(0));
    }

    [Test]
    public void RunInTransaction_WithOptions()
    {
        _conn.CreateTable<SimpleEntity>();

        _conn.RunInTransaction(TransactionOptions.Exclusive, () =>
        {
            _conn.Insert(new SimpleEntity { Name = "Exclusive", Age = 1, Score = 1, IsActive = true });
        });

        var count = _conn.Table<SimpleEntity>().Count();
        Assert.That(count, Is.EqualTo(1));
    }

    [Test]
    public void RunInTransactionWithSavepoint_Commits()
    {
        _conn.CreateTable<SimpleEntity>();

        var result = _conn.RunInTransactionWithSavepoint(() =>
        {
            _conn.Insert(new SimpleEntity { Name = "SP1", Age = 1, Score = 1, IsActive = true });
            return "success";
        });

        Assert.That(result, Is.EqualTo("success"));
        var count = _conn.Table<SimpleEntity>().Count();
        Assert.That(count, Is.EqualTo(1));
    }

    [Test]
    public void RunInTransactionWithSavepoint_RollbacksOnException()
    {
        _conn.CreateTable<SimpleEntity>();

        Assert.Throws<InvalidOperationException>(() =>
        {
            _conn.RunInTransactionWithSavepoint(() =>
            {
                _conn.Insert(new SimpleEntity { Name = "SP1", Age = 1, Score = 1, IsActive = true });
                throw new InvalidOperationException("Error");
            });
        });

        var count = _conn.Table<SimpleEntity>().Count();
        Assert.That(count, Is.EqualTo(0));
    }

    [Test]
    public void RunWithRetry_SucceedsOnFirstTry()
    {
        _conn.CreateTable<SimpleEntity>();

        var result = _conn.RunWithRetry(() =>
        {
            _conn.Insert(new SimpleEntity { Name = "Retry1", Age = 1, Score = 1, IsActive = true });
            return "ok";
        });

        Assert.That(result, Is.EqualTo("ok"));
        var count = _conn.Table<SimpleEntity>().Count();
        Assert.That(count, Is.EqualTo(1));
    }

    [Test]
    public void CreateSavepoint_ReturnsName()
    {
        _conn.CreateTable<SimpleEntity>();
        _conn.BeginTransaction();

        var savepoint = _conn.CreateSavepoint();
        Assert.That(savepoint, Does.StartWith("sp_"));
        Assert.That(savepoint.Length, Is.GreaterThan(3));

        _conn.Commit();
    }

    [Test]
    public void CreateSavepoint_CustomName()
    {
        _conn.CreateTable<SimpleEntity>();
        _conn.BeginTransaction();

        var savepoint = _conn.CreateSavepoint("my_savepoint");
        Assert.That(savepoint, Is.EqualTo("my_savepoint"));

        _conn.Commit();
    }

    [Test]
    public void RollbackToSavepoint_Works()
    {
        _conn.CreateTable<SimpleEntity>();
        _conn.BeginTransaction();

        _conn.Insert(new SimpleEntity { Name = "BeforeSP", Age = 1, Score = 1, IsActive = true });
        var savepoint = _conn.CreateSavepoint();
        _conn.Insert(new SimpleEntity { Name = "AfterSP", Age = 2, Score = 2, IsActive = true });

        _conn.RollbackToSavepoint(savepoint);

        var count = _conn.Table<SimpleEntity>().Count();
        Assert.That(count, Is.EqualTo(1));
        Assert.That(_conn.Table<SimpleEntity>().First().Name, Is.EqualTo("BeforeSP"));

        _conn.Commit();
    }

    [Test]
    public void ReleaseSavepoint_Works()
    {
        _conn.CreateTable<SimpleEntity>();
        _conn.BeginTransaction();

        _conn.Insert(new SimpleEntity { Name = "BeforeSP", Age = 1, Score = 1, IsActive = true });
        var savepoint = _conn.CreateSavepoint();
        _conn.Insert(new SimpleEntity { Name = "AfterSP", Age = 2, Score = 2, IsActive = true });

        _conn.ReleaseSavepoint(savepoint);

        var count = _conn.Table<SimpleEntity>().Count();
        Assert.That(count, Is.EqualTo(2));

        _conn.Commit();
    }

    [Test]
    public void TransactionScope_CommitsOnComplete()
    {
        _conn.CreateTable<SimpleEntity>();

        using (var scope = _conn.CreateTransactionScope())
        {
            _conn.Insert(new SimpleEntity { Name = "Scope1", Age = 1, Score = 1, IsActive = true });
            _conn.Insert(new SimpleEntity { Name = "Scope2", Age = 2, Score = 2, IsActive = true });
            scope.Complete();
        }

        var count = _conn.Table<SimpleEntity>().Count();
        Assert.That(count, Is.EqualTo(2));
    }

    [Test]
    public void TransactionScope_RollbacksWithoutComplete()
    {
        _conn.CreateTable<SimpleEntity>();

        using (var scope = _conn.CreateTransactionScope())
        {
            _conn.Insert(new SimpleEntity { Name = "Scope1", Age = 1, Score = 1, IsActive = true });
            // No Complete() called
        }

        var count = _conn.Table<SimpleEntity>().Count();
        Assert.That(count, Is.EqualTo(0));
    }

    [Test]
    public void TransactionScope_WithOptions()
    {
        _conn.CreateTable<SimpleEntity>();

        using (var scope = _conn.CreateTransactionScope(TransactionOptions.Exclusive))
        {
            _conn.Insert(new SimpleEntity { Name = "ExclusiveScope", Age = 1, Score = 1, IsActive = true });
            scope.Complete();
        }

        var count = _conn.Table<SimpleEntity>().Count();
        Assert.That(count, Is.EqualTo(1));
    }

    [Test]
    public void GetTransactionState_ReturnsCorrectState()
    {
        _conn.CreateTable<SimpleEntity>();

        var state1 = _conn.GetTransactionState();
        Assert.That(state1.IsInTransaction, Is.False);
        Assert.That(state1.TransactionDepth, Is.EqualTo(0));

        _conn.BeginTransaction();

        var state2 = _conn.GetTransactionState();
        Assert.That(state2.IsInTransaction, Is.True);
        Assert.That(state2.TransactionDepth, Is.EqualTo(1));

        _conn.CreateSavepoint();

        var state3 = _conn.GetTransactionState();
        Assert.That(state3.IsInTransaction, Is.True);
        Assert.That(state3.TransactionDepth, Is.EqualTo(2));

        _conn.Commit();

        var state4 = _conn.GetTransactionState();
        Assert.That(state4.IsInTransaction, Is.False);
        Assert.That(state4.TransactionDepth, Is.EqualTo(0));
    }

    [Test]
    public void IsInTransaction_Property()
    {
        _conn.CreateTable<SimpleEntity>();

        Assert.That(_conn.IsInTransaction(), Is.False);

        _conn.BeginTransaction();
        Assert.That(_conn.IsInTransaction(), Is.True);

        _conn.Commit();
        Assert.That(_conn.IsInTransaction(), Is.False);
    }

    [Test]
    public void GetTransactionDepth_Property()
    {
        _conn.CreateTable<SimpleEntity>();

        Assert.That(_conn.GetTransactionDepth(), Is.EqualTo(0));

        _conn.BeginTransaction();
        Assert.That(_conn.GetTransactionDepth(), Is.EqualTo(1));

        var savepoint = _conn.CreateSavepoint();
        Assert.That(_conn.GetTransactionDepth(), Is.EqualTo(2));

        _conn.Release(savepoint);
        Assert.That(_conn.GetTransactionDepth(), Is.EqualTo(1));

        _conn.Commit();
        Assert.That(_conn.GetTransactionDepth(), Is.EqualTo(0));
    }

    [Test]
    public async Task BeginTransactionAsync_Works()
    {
        using var conn = new SQLiteAsyncConnection(_dbPath);
        await conn.CreateTableAsync<SimpleEntity>();

        await conn.BeginTransactionAsync(TransactionOptions.Immediate);
        await conn.InsertAsync(new SimpleEntity { Name = "AsyncTx", Age = 1, Score = 1, IsActive = true });
        await conn.CommitAsync();

        var count = await conn.Table<SimpleEntity>().CountAsync(conn);
        Assert.That(count, Is.EqualTo(1));
    }

    [Test]
    public async Task RunInTransactionAsync_Commits()
    {
        using var conn = new SQLiteAsyncConnection(_dbPath);
        await conn.CreateTableAsync<SimpleEntity>();

        var result = await conn.RunInTransactionAsync(async () =>
        {
            await conn.InsertAsync(new SimpleEntity { Name = "Async1", Age = 1, Score = 1, IsActive = true });
            await conn.InsertAsync(new SimpleEntity { Name = "Async2", Age = 2, Score = 2, IsActive = true });
            return 99;
        });

        Assert.That(result, Is.EqualTo(99));
        var count = await conn.Table<SimpleEntity>().CountAsync(conn);
        Assert.That(count, Is.EqualTo(2));
    }

    [Test]
    public async Task RunInTransactionAsync_RollbacksOnException()
    {
        using var conn = new SQLiteAsyncConnection(_dbPath);
        await conn.CreateTableAsync<SimpleEntity>();

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await conn.RunInTransactionAsync(async () =>
            {
                await conn.InsertAsync(new SimpleEntity { Name = "Async1", Age = 1, Score = 1, IsActive = true });
                throw new InvalidOperationException("Async error");
            });
        });

        var count = await conn.Table<SimpleEntity>().CountAsync(conn);
        Assert.That(count, Is.EqualTo(0));
    }

    [Test]
    public async Task RunInTransactionWithSavepointAsync_Works()
    {
        using var conn = new SQLiteAsyncConnection(_dbPath);
        await conn.CreateTableAsync<SimpleEntity>();

        await conn.RunInTransactionWithSavepointAsync(async () =>
        {
            await conn.InsertAsync(new SimpleEntity { Name = "SP1", Age = 1, Score = 1, IsActive = true });
            var savepoint = await conn.SaveTransactionPointAsync();
            await conn.InsertAsync(new SimpleEntity { Name = "SP2", Age = 2, Score = 2, IsActive = true });
            await conn.RollbackToAsync(savepoint);
        });

        var count = await conn.Table<SimpleEntity>().CountAsync(conn);
        Assert.That(count, Is.EqualTo(1));
    }

    [Test]
    public async Task RunWithRetryAsync_Succeeds()
    {
        using var conn = new SQLiteAsyncConnection(_dbPath);
        await conn.CreateTableAsync<SimpleEntity>();

        var result = await conn.RunWithRetryAsync(async () =>
        {
            await conn.InsertAsync(new SimpleEntity { Name = "Retry1", Age = 1, Score = 1, IsActive = true });
            return "retry-ok";
        });

        Assert.That(result, Is.EqualTo("retry-ok"));
        var count = await conn.Table<SimpleEntity>().CountAsync(conn);
        Assert.That(count, Is.EqualTo(1));
    }

    [Test]
    public async Task CreateSavepointAsync_ReturnsName()
    {
        using var conn = new SQLiteAsyncConnection(_dbPath);
        await conn.CreateTableAsync<SimpleEntity>();
        await conn.BeginTransactionAsync();

        var savepoint = await conn.CreateSavepointAsync();
        Assert.That(savepoint, Does.StartWith("sp_"));

        await conn.CommitAsync();
    }

    [Test]
    public async Task RollbackToSavepointAsync_Works()
    {
        using var conn = new SQLiteAsyncConnection(_dbPath);
        await conn.CreateTableAsync<SimpleEntity>();
        await conn.BeginTransactionAsync();

        await conn.InsertAsync(new SimpleEntity { Name = "BeforeSP", Age = 1, Score = 1, IsActive = true });
        var savepoint = await conn.CreateSavepointAsync();
        await conn.InsertAsync(new SimpleEntity { Name = "AfterSP", Age = 2, Score = 2, IsActive = true });

        await conn.RollbackToAsync(savepoint);

        var count = await conn.Table<SimpleEntity>().CountAsync(conn);
        Assert.That(count, Is.EqualTo(1));
        Assert.That((await conn.Table<SimpleEntity>().ToListAsync(conn)).First().Name, Is.EqualTo("BeforeSP"));

        await conn.CommitAsync();
    }

    [Test]
    public async Task ReleaseSavepointAsync_Works()
    {
        using var conn = new SQLiteAsyncConnection(_dbPath);
        await conn.CreateTableAsync<SimpleEntity>();
        await conn.BeginTransactionAsync();

        await conn.InsertAsync(new SimpleEntity { Name = "BeforeSP", Age = 1, Score = 1, IsActive = true });
        var savepoint = await conn.CreateSavepointAsync();
        await conn.InsertAsync(new SimpleEntity { Name = "AfterSP", Age = 2, Score = 2, IsActive = true });

        await conn.ReleaseAsync(savepoint);

        var count = await conn.Table<SimpleEntity>().CountAsync(conn);
        Assert.That(count, Is.EqualTo(2));

        await conn.CommitAsync();
    }

    [Test]
    public async Task TransactionScopeAsync_Works()
    {
        using var conn = new SQLiteAsyncConnection(_dbPath);
        await conn.CreateTableAsync<SimpleEntity>();

        var scope = await conn.CreateTransactionScopeAsync();
        await conn.InsertAsync(new SimpleEntity { Name = "Scope1", Age = 1, Score = 1, IsActive = true });
        scope.Complete();
        await scope.DisposeAsync();

        var count = await conn.Table<SimpleEntity>().CountAsync(conn);
        Assert.That(count, Is.EqualTo(1));
    }

    private class SimpleEntity
    {
        [PrimaryKey, AutoIncrement]
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public int Age { get; set; }
        public double Score { get; set; }
        public bool IsActive { get; set; }
    }
}