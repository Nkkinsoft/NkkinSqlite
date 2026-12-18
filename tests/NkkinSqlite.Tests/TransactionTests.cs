using System;
using System.IO;
using System.Threading.Tasks;
using NkkinSqlite;
using NkkinSqlite.Tests.Models;
using NUnit.Framework;

namespace NkkinSqlite.Tests;

/// <summary>
/// Tests for transaction handling
/// </summary>
[TestFixture]
public class TransactionTests
{
    private string _dbPath = null!;
    private SQLiteConnection _conn = null!;

    [SetUp]
    public void SetUp()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"nkkin_txn_test_{Guid.NewGuid():N}.db");
        _conn = new SQLiteConnection(_dbPath);
        _conn.CreateTable<SimpleEntity>();
    }

    [TearDown]
    public void TearDown()
    {
        _conn?.Dispose();
        if (File.Exists(_dbPath))
            File.Delete(_dbPath);
    }

    [Test]
    public void BeginTransaction_SetsInTransaction()
    {
        Assert.That(_conn.IsInTransaction, Is.False);
        _conn.BeginTransaction();
        Assert.That(_conn.IsInTransaction, Is.True);
        _conn.Commit();
        Assert.That(_conn.IsInTransaction, Is.False);
    }

    [Test]
    public void BeginTransaction_WhenAlreadyInTransaction_Throws()
    {
        _conn.BeginTransaction();
        Assert.Throws<InvalidOperationException>(() => _conn.BeginTransaction());
        _conn.Rollback();
    }

    [Test]
    public void Commit_WithoutTransaction_Throws()
    {
        Assert.Throws<InvalidOperationException>(() => _conn.Commit());
    }

    [Test]
    public void Rollback_WithoutTransaction_NoOp()
    {
        // Rollback without transaction should not throw
        _conn.Rollback();
        Assert.That(_conn.IsInTransaction, Is.False);
    }

    [Test]
    public void RunInTransaction_Action_CommitsOnSuccess()
    {
        _conn.RunInTransaction(() =>
        {
            _conn.Insert(new SimpleEntity { Name = "Tx1", Age = 1, Score = 1, IsActive = true });
            _conn.Insert(new SimpleEntity { Name = "Tx2", Age = 2, Score = 2, IsActive = true });
        });

        var count = _conn.Table<SimpleEntity>().Count();
        Assert.That(count, Is.EqualTo(2));
    }

    [Test]
    public void RunInTransaction_Action_RollsBackOnException()
    {
        Assert.Throws<InvalidOperationException>(() =>
        {
            _conn.RunInTransaction(() =>
            {
                _conn.Insert(new SimpleEntity { Name = "Tx1", Age = 1, Score = 1, IsActive = true });
                throw new InvalidOperationException("Test exception");
            });
        });

        var count = _conn.Table<SimpleEntity>().Count();
        Assert.That(count, Is.EqualTo(0));
    }

    [Test]
    public void RunInTransaction_Func_ReturnsValue()
    {
        var result = _conn.RunInTransaction(() =>
        {
            _conn.Insert(new SimpleEntity { Name = "Func1", Age = 1, Score = 1, IsActive = true });
            return 42;
        });

        Assert.That(result, Is.EqualTo(42));
        Assert.That(_conn.Table<SimpleEntity>().Count(), Is.EqualTo(1));
    }

    [Test]
    public void SaveTransactionPoint_CreatesSavepoint()
    {
        _conn.BeginTransaction();
        _conn.Insert(new SimpleEntity { Name = "BeforeSavepoint", Age = 1, Score = 1, IsActive = true });

        var savepoint = _conn.SaveTransactionPoint();
        Assert.That(savepoint, Does.StartWith("S").And.Contains("D"));

        _conn.Insert(new SimpleEntity { Name = "AfterSavepoint", Age = 2, Score = 2, IsActive = true });

        _conn.RollbackTo(savepoint);

        var count = _conn.Table<SimpleEntity>().Where(e => e.Name == "AfterSavepoint").Count();
        Assert.That(count, Is.EqualTo(0));

        var beforeCount = _conn.Table<SimpleEntity>().Where(e => e.Name == "BeforeSavepoint").Count();
        Assert.That(beforeCount, Is.EqualTo(1));

        _conn.Commit();
    }

    [Test]
    public void Release_Savepoint_Releases()
    {
        _conn.BeginTransaction();
        var savepoint = _conn.SaveTransactionPoint();
        _conn.Release(savepoint);
        _conn.Commit(); // Should work without issues
    }

    [Test]
    public void NestedSavepoints_WorkCorrectly()
    {
        _conn.BeginTransaction();
        _conn.Insert(new SimpleEntity { Name = "Level0", Age = 0, Score = 0, IsActive = true });

        var sp1 = _conn.SaveTransactionPoint();
        _conn.Insert(new SimpleEntity { Name = "Level1", Age = 1, Score = 1, IsActive = true });

        var sp2 = _conn.SaveTransactionPoint();
        _conn.Insert(new SimpleEntity { Name = "Level2", Age = 2, Score = 2, IsActive = true });

        _conn.RollbackTo(sp2); // Rollback to level 2 (removes Level2)
        var count = _conn.Table<SimpleEntity>().Count();
        Assert.That(count, Is.EqualTo(2)); // Level0 and Level1

        _conn.RollbackTo(sp1); // Rollback to level 1 (removes Level1)
        count = _conn.Table<SimpleEntity>().Count();
        Assert.That(count, Is.EqualTo(1)); // Only Level0

        _conn.Commit();
    }

    [Test]
    public void Transaction_WithMultipleOperations_AllOrNothing()
    {
        _conn.BeginTransaction();
        try
        {
            _conn.Insert(new SimpleEntity { Name = "A", Age = 1, Score = 1, IsActive = true });
            _conn.Insert(new SimpleEntity { Name = "B", Age = 2, Score = 2, IsActive = true });
            _conn.Update(new SimpleEntity { Id = 1, Name = "A-Updated", Age = 1, Score = 10, IsActive = true });
            _conn.Delete<SimpleEntity>(2);
            _conn.Commit();
        }
        catch
        {
            _conn.Rollback();
            throw;
        }

        var entities = _conn.Table<SimpleEntity>().ToList();
        Assert.That(entities.Count, Is.EqualTo(1));
        Assert.That(entities[0].Name, Is.EqualTo("A-Updated"));
    }

    [Test]
    public void ConcurrentTransactions_OnSameConnection_Throws()
    {
        _conn.BeginTransaction();
        Assert.Throws<InvalidOperationException>(() => _conn.BeginTransaction());
        _conn.Rollback();
    }
}