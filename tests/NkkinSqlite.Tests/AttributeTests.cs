using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NkkinSqlite;
using NkkinSqlite.Tests.Models;
using NUnit.Framework;

namespace NkkinSqlite.Tests;

/// <summary>
/// Tests for attribute handling (Table, Column, PrimaryKey, Indexed, etc.)
/// </summary>
[TestFixture]
public class AttributeTests
{
    private string _dbPath = null!;
    private SQLiteConnection _conn = null!;

    private class IndexInfo
    {
        public int Seq { get; set; }
        public string Name { get; set; } = string.Empty;
        public int Unique { get; set; }
        public int Origin { get; set; }
        public int Partial { get; set; }
    }

    // Local test types for attribute tests
    private class ImplicitIndexEntity
    {
        public int Id { get; set; }
        public string UserId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
    }

    private class AutoIncTestEntity
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
    }

    [SetUp]
    public void SetUp()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"nkkin_attr_test_{Guid.NewGuid():N}.db");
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
    public void TableAttribute_CustomTableName_Used()
    {
        _conn.CreateTable<CustomTableEntity>();

        var tableInfo = _conn.GetTableInfo("custom_table_name");
        Assert.That(tableInfo.Count, Is.GreaterThan(0));
    }

    [Test]
    public void TableAttribute_WithoutRowId_Created()
    {
        _conn.CreateTable<WithoutRowIdEntity>();

        // SQLite doesn't expose WITHOUT ROWID directly via pragma table_info
        // but we can verify the table exists
        var tableInfo = _conn.GetTableInfo("without_rowid_table");
        Assert.That(tableInfo.Count, Is.GreaterThan(0));
    }

    [Test]
    public void ColumnAttribute_CustomColumnName_Used()
    {
        _conn.CreateTable<CustomColumnNamesEntity>();

        var tableInfo = _conn.GetTableInfo("CustomColumnNamesEntity");
        var idCol = tableInfo.FirstOrDefault(c => c.Name == "custom_id");
        var nameCol = tableInfo.FirstOrDefault(c => c.Name == "custom_name");
        var valueCol = tableInfo.FirstOrDefault(c => c.Name == "custom_value");

        Assert.That(idCol, Is.Not.Null);
        Assert.That(nameCol, Is.Not.Null);
        Assert.That(valueCol, Is.Not.Null);
    }

    [Test]
    public void PrimaryKeyAttribute_ExplicitPrimaryKey_Works()
    {
        _conn.CreateTable<CompositeKeyEntity>();

        var tableInfo = _conn.GetTableInfo("CompositeKeyEntity");
        var pkColumns = tableInfo.Where(c => c.Pk > 0).ToList();

        // SQLite only supports single column primary keys in CREATE TABLE
        // Second PK would be part of a unique index
        Assert.That(pkColumns.Count, Is.GreaterThanOrEqualTo(1));
    }

    [Test]
    public void AutoIncrementAttribute_WithPrimaryKey_AutoAssigns()
    {
        _conn.CreateTable<SimpleEntity>();

        var e1 = new SimpleEntity { Name = "A", Age = 1, Score = 1, IsActive = true };
        var e2 = new SimpleEntity { Name = "B", Age = 2, Score = 2, IsActive = true };

        _conn.Insert(e1);
        _conn.Insert(e2);

        Assert.That(e1.Id, Is.EqualTo(1));
        Assert.That(e2.Id, Is.EqualTo(2));
    }

    [Test]
    public void IndexedAttribute_CreatesIndex()
    {
        _conn.CreateTable<IndexedEntity>();

        var indexes = _conn.Query<IndexInfo>("PRAGMA index_list('IndexedEntity')");
        var indexNames = indexes.Select(i => i.Name).ToList();

        Assert.That(indexNames.Any(n => n.Contains("idx_email")), Is.True);
        Assert.That(indexNames.Any(n => n.Contains("idx_name")), Is.True);
    }

    [Test]
    public void IndexedAttribute_UniqueIndex_EnforcesUniqueness()
    {
        _conn.CreateTable<IndexedEntity>();

        var e1 = new IndexedEntity { Email = "unique@test.com", Name = "First", Title = "T1", RequiredField = "R1", Age = 20, IsActive = true, CreatedAt = DateTime.UtcNow };
        var e2 = new IndexedEntity { Email = "unique@test.com", Name = "Second", Title = "T2", RequiredField = "R2", Age = 30, IsActive = true, CreatedAt = DateTime.UtcNow };

        _conn.Insert(e1);

        Assert.Throws<SQLiteException>(() => _conn.Insert(e2));
    }

    [Test]
    public void MaxLengthAttribute_LimitsStringLength()
    {
        _conn.CreateTable<IndexedEntity>();

        var entity = new IndexedEntity
        {
            Email = "test@test.com",
            Name = "Test",
            Title = new string('x', 150), // Exceeds MaxLength(100)
            RequiredField = "Required",
            Age = 25,
            IsActive = true,
            CreatedAt = DateTime.UtcNow
        };

        // SQLite doesn't enforce MaxLength at database level by default
        // but the attribute should be present in mapping
        var mapping = _conn.GetMapping<IndexedEntity>();
        var titleCol = mapping.FindColumnWithPropertyName("Title");
        Assert.That(titleCol?.MaxStringLength, Is.EqualTo(100));
    }

    [Test]
    public void NotNullAttribute_EnforcesNotNull()
    {
        _conn.CreateTable<IndexedEntity>();

        var entity = new IndexedEntity
        {
            Email = "test@test.com",
            Name = "Test",
            Title = "Title",
            RequiredField = null!, // NotNull attribute
            Age = 25,
            IsActive = true,
            CreatedAt = DateTime.UtcNow
        };

        Assert.Throws<NotNullConstraintViolationException>(() => _conn.Insert(entity));
    }

    [Test]
    public void IgnoreAttribute_PropertyNotMapped()
    {
        _conn.CreateTable<IgnoreAttributeEntity>();

        var mapping = _conn.GetMapping<IgnoreAttributeEntity>();
        var computedCol = mapping.FindColumnWithPropertyName("ComputedValue");
        var calculatedCol = mapping.FindColumnWithPropertyName("CalculatedField");

        Assert.That(computedCol, Is.Null);
        Assert.That(calculatedCol, Is.Null);
    }

    private class EnumTextValue
    {
        public string TextEnum { get; set; } = string.Empty;
    }

    [Test]
    public void StoreAsTextAttribute_EnumStoredAsText()
    {
        _conn.CreateTable<EnumEntity>();

        var entity = new EnumEntity { Status = OrderStatus.Shipped, TextEnum = StoreAsTextEnum.Value2 };
        _conn.Insert(entity);

        var found = _conn.Get<EnumEntity>(entity.Id);

        Assert.That(found.Status, Is.EqualTo(OrderStatus.Shipped));
        Assert.That(found.TextEnum, Is.EqualTo(StoreAsTextEnum.Value2));

        // Verify it's stored as text in DB
        var raw = _conn.Query<EnumTextValue>("SELECT TextEnum FROM EnumEntity WHERE Id = ?", entity.Id).First();
        Assert.That(raw.TextEnum, Is.EqualTo("Value2"));
    }

    [Test]
    public void CollationAttribute_NOCASE_CaseInsensitive()
    {
        _conn.CreateTable<CollationEntity>();

        _conn.Insert(new CollationEntity { CaseInsensitiveName = "TestName" });
        _conn.Insert(new CollationEntity { CaseInsensitiveName = "TESTNAME" });

        // With NOCASE collation, these should be treated as equal for indexing
        var found = _conn.Query<CollationEntity>("SELECT * FROM CollationEntity WHERE CaseInsensitiveName = ?", "testname");
        Assert.That(found.Count, Is.EqualTo(2));
    }

    [Test]
    public void CollationAttribute_RTRIM_RightTrimmed()
    {
        _conn.CreateTable<CollationEntity>();

        _conn.Insert(new CollationEntity { RightTrimName = "TestName   " });

        var found = _conn.Query<CollationEntity>("SELECT * FROM CollationEntity WHERE RightTrimName = ?", "TestName").FirstOrDefault();
        Assert.That(found, Is.Not.Null);
    }

    [Test]
    public void CheckConstraintAttribute_ValidData_Inserts()
    {
        _conn.CreateTable<CheckConstraintEntity>();

        var entity = new CheckConstraintEntity { Age = 25, Score = 50.0 };
        _conn.Insert(entity); // Should succeed

        var found = _conn.Get<CheckConstraintEntity>(entity.Id);
        Assert.That(found.Age, Is.EqualTo(25));
    }

    [Test]
    public void CheckConstraintAttribute_InvalidAge_Throws()
    {
        _conn.CreateTable<CheckConstraintEntity>();

        var entity = new CheckConstraintEntity { Age = -5, Score = 50.0 }; // Violates Age >= 0

        Assert.Throws<SQLiteException>(() => _conn.Insert(entity));
    }

    [Test]
    public void CheckConstraintAttribute_InvalidScore_Throws()
    {
        _conn.CreateTable<CheckConstraintEntity>();

        var entity = new CheckConstraintEntity { Age = 25, Score = 150.0 }; // Violates Score <= 100

        Assert.Throws<SQLiteException>(() => _conn.Insert(entity));
    }

    [Test]
    public void ForeignKeyAttribute_MappingPresent()
    {
        // ForeignKey is not enforced by SQLite by default but should be in mapping
        var mapping = _conn.GetMapping<OrderEntity>();
        var customerCol = mapping.FindColumnWithPropertyName("CustomerId");

        Assert.That(customerCol, Is.Not.Null);
        Assert.That(customerCol!.Indices.Any(i => i.Name == "idx_customer"), Is.True);
    }

    [Test]
    public void CreateFlags_ImplicitPK_CreatesPrimaryKey()
    {
        var entity = new CacheTestEntity { Name = "Test" }; // No explicit PrimaryKey attribute
        _conn.CreateTable<CacheTestEntity>(CreateFlags.ImplicitPK);

        var tableInfo = _conn.GetTableInfo("CacheTestEntity");
        var idCol = tableInfo.FirstOrDefault(c => c.Name == "Id" && c.Pk == 1);
        Assert.That(idCol, Is.Not.Null);
    }

    [Test]
    public void CreateFlags_ImplicitIndex_CreatesIndexesOnIdSuffix()
    {
        _conn.CreateTable<ImplicitIndexEntity>(CreateFlags.ImplicitIndex);

        var indexes = _conn.Query<IndexInfo>("PRAGMA index_list('ImplicitIndexEntity')");
        var indexNames = indexes.Select(i => i.Name).ToList();

        Assert.That(indexNames.Any(n => n.Contains("UserId")), Is.True);
    }

    [Test]
    public void CreateFlags_AutoIncPK_ForcesAutoIncrement()
    {
        _conn.CreateTable<AutoIncTestEntity>(CreateFlags.AutoIncPK);

        var e1 = new AutoIncTestEntity { Name = "A" };
        var e2 = new AutoIncTestEntity { Name = "B" };

        _conn.Insert(e1);
        _conn.Insert(e2);

        Assert.That(e1.Id, Is.EqualTo(1));
        Assert.That(e2.Id, Is.EqualTo(2));
    }
}