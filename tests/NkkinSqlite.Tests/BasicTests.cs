using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NkkinSqlite;
using NkkinSqlite.Tests.Models;
using NUnit.Framework;

namespace NkkinSqlite.Tests;

/// <summary>
/// Basic CRUD and connection tests
/// </summary>
[TestFixture]
public class BasicTests
{
    private string _dbPath = null!;
    private SQLiteConnection _conn = null!;

    [SetUp]
    public void SetUp()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"nkkin_test_{Guid.NewGuid():N}.db");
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
    public void Connection_OpenAndClose_Success()
    {
        Assert.That(_conn.Handle, Is.Not.EqualTo(IntPtr.Zero));
        Assert.That(_conn.DatabasePath, Is.EqualTo(_dbPath));
        Assert.That(_conn.LibVersionNumber, Is.GreaterThan(0));
    }

    [Test]
    public void CreateTable_SimpleEntity_Success()
    {
        // Clear mapping cache to ensure fresh compiled setters
        TableMapping.ClearCache();

        _conn.CreateTable<SimpleEntity>();

        var tableInfo = _conn.GetTableInfo("SimpleEntity");

        // Debug output
        foreach (var c in tableInfo)
        {
            Console.WriteLine($"Column: {c.Name}, Type: {c.Type}, NotNull: {c.NotNull}, Pk: {c.Pk}, DefaultValue: {c.DefaultValue}");
        }

        Assert.That(tableInfo.Count, Is.EqualTo(5)); // Id, Name, Age, Score, IsActive
        Assert.That(tableInfo.Any(c => c.Name == "Id" && c.Pk == 1), Is.True);
    }

    [Test]
    public void CreateTable_FullEntity_Success()
    {
        _conn.CreateTable<FullEntity>();

        var tableInfo = _conn.GetTableInfo("FullEntity");
        Assert.That(tableInfo.Count, Is.GreaterThan(15));
    }

    [Test]
    public void Insert_SimpleEntity_ReturnsRowId()
    {
        _conn.CreateTable<SimpleEntity>();

        var entity = new SimpleEntity { Name = "Test", Age = 25, Score = 95.5, IsActive = true };
        var result = _conn.Insert(entity);

        Assert.That(result, Is.EqualTo(1));
        Assert.That(entity.Id, Is.EqualTo(1));
    }

    [Test]
    public void Insert_MultipleEntities_AutoIncrements()
    {
        _conn.CreateTable<SimpleEntity>();

        var e1 = new SimpleEntity { Name = "First", Age = 1, Score = 1.0, IsActive = true };
        var e2 = new SimpleEntity { Name = "Second", Age = 2, Score = 2.0, IsActive = true };
        var e3 = new SimpleEntity { Name = "Third", Age = 3, Score = 3.0, IsActive = true };

        _conn.Insert(e1);
        _conn.Insert(e2);
        _conn.Insert(e3);

        Assert.That(e1.Id, Is.EqualTo(1));
        Assert.That(e2.Id, Is.EqualTo(2));
        Assert.That(e3.Id, Is.EqualTo(3));
    }

    [Test]
    public void Insert_WithTransaction_Success()
    {
        _conn.CreateTable<SimpleEntity>();

        _conn.BeginTransaction();
        try
        {
            for (int i = 0; i < 100; i++)
            {
                _conn.Insert(new SimpleEntity { Name = $"Item {i}", Age = i, Score = i, IsActive = true });
            }
            _conn.Commit();
        }
        catch
        {
            _conn.Rollback();
            throw;
        }

        var count = _conn.Table<SimpleEntity>().Count();
        Assert.That(count, Is.EqualTo(100));
    }

    [Test]
    public void Insert_RollbackTransaction_NoDataPersisted()
    {
        _conn.CreateTable<SimpleEntity>();

        _conn.BeginTransaction();
        try
        {
            _conn.Insert(new SimpleEntity { Name = "Test", Age = 1, Score = 1.0, IsActive = true });
            throw new Exception("Simulated error");
        }
        catch
        {
            _conn.Rollback();
        }

        var count = _conn.Table<SimpleEntity>().Count();
        Assert.That(count, Is.EqualTo(0));
    }

    [Test]
    public void Find_ByPrimaryKey_ReturnsEntity()
    {
        _conn.CreateTable<SimpleEntity>();

        var entity = new SimpleEntity { Name = "FindMe", Age = 30, Score = 88.0, IsActive = true };
        _conn.Insert(entity);

        var found = _conn.Find<SimpleEntity>(entity.Id);

        Assert.That(found, Is.Not.Null);
        Assert.That(found!.Name, Is.EqualTo("FindMe"));
        Assert.That(found.Age, Is.EqualTo(30));
    }

    [Test]
    public void Find_NonExistentKey_ReturnsNull()
    {
        _conn.CreateTable<SimpleEntity>();

        var found = _conn.Find<SimpleEntity>(999);

        Assert.That(found, Is.Null);
    }

    [Test]
    public void Get_ByPrimaryKey_ReturnsEntity()
    {
        _conn.CreateTable<SimpleEntity>();

        var entity = new SimpleEntity { Name = "GetMe", Age = 30, Score = 88.0, IsActive = true };
        _conn.Insert(entity);

        var found = _conn.Get<SimpleEntity>(entity.Id);

        Assert.That(found.Name, Is.EqualTo("GetMe"));
    }

    [Test]
    public void Get_NonExistentKey_Throws()
    {
        _conn.CreateTable<SimpleEntity>();

        Assert.Throws<InvalidOperationException>(() => _conn.Get<SimpleEntity>(999));
    }

    [Test]
    public void Update_ExistingEntity_Success()
    {
        _conn.CreateTable<SimpleEntity>();

        var entity = new SimpleEntity { Name = "Original", Age = 20, Score = 50.0, IsActive = true };
        _conn.Insert(entity);

        entity.Name = "Updated";
        entity.Age = 21;
        entity.Score = 75.0;

        var result = _conn.Update(entity);

        Assert.That(result, Is.EqualTo(1));

        var found = _conn.Get<SimpleEntity>(entity.Id);
        Assert.That(found.Name, Is.EqualTo("Updated"));
        Assert.That(found.Age, Is.EqualTo(21));
        Assert.That(found.Score, Is.EqualTo(75.0));
    }

    [Test]
    public void Update_NonExistentEntity_ReturnsZero()
    {
        _conn.CreateTable<SimpleEntity>();

        var entity = new SimpleEntity { Id = 999, Name = "Ghost", Age = 99, Score = 99.0, IsActive = false };
        var result = _conn.Update(entity);

        Assert.That(result, Is.EqualTo(0));
    }

    [Test]
    public void Delete_ByEntity_Success()
    {
        _conn.CreateTable<SimpleEntity>();

        var entity = new SimpleEntity { Name = "ToDelete", Age = 25, Score = 10.0, IsActive = true };
        _conn.Insert(entity);

        var result = _conn.Delete(entity);

        Assert.That(result, Is.EqualTo(1));
        Assert.That(_conn.Find<SimpleEntity>(entity.Id), Is.Null);
    }

    [Test]
    public void Delete_ByPrimaryKey_Success()
    {
        _conn.CreateTable<SimpleEntity>();

        var entity = new SimpleEntity { Name = "ToDeletePk", Age = 25, Score = 10.0, IsActive = true };
        _conn.Insert(entity);

        var result = _conn.Delete<SimpleEntity>(entity.Id);

        Assert.That(result, Is.EqualTo(1));
        Assert.That(_conn.Find<SimpleEntity>(entity.Id), Is.Null);
    }

    [Test]
    public void DeleteAll_RemovesAllEntities()
    {
        _conn.CreateTable<SimpleEntity>();

        for (int i = 0; i < 10; i++)
        {
            _conn.Insert(new SimpleEntity { Name = $"Item {i}", Age = i, Score = i, IsActive = true });
        }

        var result = _conn.DeleteAll<SimpleEntity>();

        Assert.That(result, Is.EqualTo(10));
        Assert.That(_conn.Table<SimpleEntity>().Count(), Is.EqualTo(0));
    }

    [Test]
    public void InsertOrReplace_NewEntity_Inserts()
    {
        _conn.CreateTable<SimpleEntity>();

        var entity = new SimpleEntity { Id = 5, Name = "New", Age = 10, Score = 10.0, IsActive = true };
        var result = _conn.InsertOrReplace(entity);

        Assert.That(result, Is.EqualTo(1));
        Assert.That(entity.Id, Is.EqualTo(5));
    }

    [Test]
    public void InsertOrReplace_ExistingEntity_Replaces()
    {
        _conn.CreateTable<SimpleEntity>();

        var entity = new SimpleEntity { Name = "Original", Age = 20, Score = 50.0, IsActive = true };
        _conn.Insert(entity);

        var replaceEntity = new SimpleEntity { Id = entity.Id, Name = "Replaced", Age = 30, Score = 75.0, IsActive = false };
        var result = _conn.InsertOrReplace(replaceEntity);

        Assert.That(result, Is.EqualTo(1));

        var found = _conn.Get<SimpleEntity>(entity.Id);
        Assert.That(found.Name, Is.EqualTo("Replaced"));
        Assert.That(found.Age, Is.EqualTo(30));
    }

    [Test]
    public void Execute_RawSql_Success()
    {
        _conn.CreateTable<SimpleEntity>();

        _conn.Execute("INSERT INTO SimpleEntity (Name, Age, Score, IsActive) VALUES (?, ?, ?, ?)", "Raw", 99, 99.9, 1);

        var found = _conn.Query<SimpleEntity>("SELECT * FROM SimpleEntity WHERE Name = ?", "Raw").FirstOrDefault();
        Assert.That(found, Is.Not.Null);
        Assert.That(found!.Name, Is.EqualTo("Raw"));
    }

    [Test]
    public void ExecuteScalar_ReturnsValue()
    {
        _conn.CreateTable<SimpleEntity>();

        _conn.Insert(new SimpleEntity { Name = "Test", Age = 10, Score = 10.0, IsActive = true });

        var count = _conn.ExecuteScalar<int>("SELECT COUNT(*) FROM SimpleEntity");
        Assert.That(count, Is.EqualTo(1));

        var maxAge = _conn.ExecuteScalar<int>("SELECT MAX(Age) FROM SimpleEntity");
        Assert.That(maxAge, Is.EqualTo(10));
    }

    [Test]
    public void Query_RawSql_ReturnsList()
    {
        _conn.CreateTable<SimpleEntity>();

        _conn.Insert(new SimpleEntity { Name = "A", Age = 10, Score = 10.0, IsActive = true });
        _conn.Insert(new SimpleEntity { Name = "B", Age = 20, Score = 20.0, IsActive = true });
        _conn.Insert(new SimpleEntity { Name = "C", Age = 30, Score = 30.0, IsActive = false });

        var results = _conn.Query<SimpleEntity>("SELECT * FROM SimpleEntity WHERE IsActive = 1 ORDER BY Age");

        Assert.That(results.Count, Is.EqualTo(2));
        Assert.That(results[0].Name, Is.EqualTo("A"));
        Assert.That(results[1].Name, Is.EqualTo("B"));
    }

    [Test]
    public void DeferredQuery_ReturnsEnumerable()
    {
        _conn.CreateTable<SimpleEntity>();

        for (int i = 0; i < 100; i++)
        {
            _conn.Insert(new SimpleEntity { Name = $"Item {i}", Age = i, Score = i, IsActive = true });
        }

        var count = 0;
        foreach (var _ in _conn.DeferredQuery<SimpleEntity>("SELECT * FROM SimpleEntity"))
        {
            count++;
        }

        Assert.That(count, Is.EqualTo(100));
    }

    [Test]
    public void TableQuery_WhereClause_FiltersCorrectly()
    {
        _conn.CreateTable<SimpleEntity>();

        _conn.Insert(new SimpleEntity { Name = "Active1", Age = 10, Score = 10.0, IsActive = true });
        _conn.Insert(new SimpleEntity { Name = "Inactive", Age = 20, Score = 20.0, IsActive = false });
        _conn.Insert(new SimpleEntity { Name = "Active2", Age = 30, Score = 30.0, IsActive = true });

        var active = _conn.Table<SimpleEntity>().Where(e => e.IsActive).ToList();

        Assert.That(active.Count, Is.EqualTo(2));
        Assert.That(active.All(e => e.IsActive), Is.True);
    }

    [Test]
    public void TableQuery_OrderBy_SortsCorrectly()
    {
        _conn.CreateTable<SimpleEntity>();

        _conn.Insert(new SimpleEntity { Name = "C", Age = 30, Score = 30.0, IsActive = true });
        _conn.Insert(new SimpleEntity { Name = "A", Age = 10, Score = 10.0, IsActive = true });
        _conn.Insert(new SimpleEntity { Name = "B", Age = 20, Score = 20.0, IsActive = true });

        var ordered = _conn.Table<SimpleEntity>().OrderBy(e => e.Age).ToList();

        Assert.That(ordered[0].Name, Is.EqualTo("A"));
        Assert.That(ordered[1].Name, Is.EqualTo("B"));
        Assert.That(ordered[2].Name, Is.EqualTo("C"));
    }

    [Test]
    public void TableQuery_SkipTake_PagesCorrectly()
    {
        _conn.CreateTable<SimpleEntity>();

        for (int i = 0; i < 20; i++)
        {
            _conn.Insert(new SimpleEntity { Name = $"Item {i}", Age = i, Score = i, IsActive = true });
        }

        var page1 = _conn.Table<SimpleEntity>().OrderBy(e => e.Id).Take(5).ToList();
        var page2 = _conn.Table<SimpleEntity>().OrderBy(e => e.Id).Skip(5).Take(5).ToList();

        Assert.That(page1.Count, Is.EqualTo(5));
        Assert.That(page2.Count, Is.EqualTo(5));
        Assert.That(page1[0].Id, Is.EqualTo(1));
        Assert.That(page2[0].Id, Is.EqualTo(6));
    }

    [Test]
    public void ScalarParametersPreserveUnicodeEmptyValuesAndNull()
    {
        using var connection = new SQLiteConnection(":memory:");
        const string text = "Café 水";
        byte[] blob = [0, 128, 255];

        Assert.That(connection.ExecuteScalar<string>("SELECT ?", text), Is.EqualTo(text));
        Assert.That(connection.ExecuteScalar<byte[]>("SELECT ?", blob), Is.EqualTo(blob));
        Assert.That(connection.ExecuteScalar<string>("SELECT typeof(?)", string.Empty), Is.EqualTo("text"));
        Assert.That(connection.ExecuteScalar<string>("SELECT typeof(?)", Array.Empty<byte>()), Is.EqualTo("blob"));
        Assert.That(connection.ExecuteScalar<string>("SELECT typeof(?)", (object?)null), Is.EqualTo("null"));
    }
}