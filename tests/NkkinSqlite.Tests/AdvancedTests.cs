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
/// Advanced tests for complex scenarios
/// </summary>
[TestFixture]
public class AdvancedTests
{
    private string _dbPath = null!;
    private SQLiteConnection _conn = null!;

    // Local test types for migration test
    [Table("MigratableEntity")]
    private class MigratableV1
    {
        [PrimaryKey, AutoIncrement]
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
    }

    [Table("MigratableEntity")]
    private class MigratableV2
    {
        [PrimaryKey, AutoIncrement]
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public int Version { get; set; }
    }

    [SetUp]
    public void SetUp()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"nkkin_adv_test_{Guid.NewGuid():N}.db");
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
    public void Blob_InsertAndRetrieve_PreservesData()
    {
        _conn.CreateTable<BlobEntity>();

        var originalData = Encoding.UTF8.GetBytes("Test binary data \0 with null bytes");
        var entity = new BlobEntity { Data = originalData, Description = "Test blob" };
        _conn.Insert(entity);

        var found = _conn.Get<BlobEntity>(entity.Id);
        Assert.That(found.Data, Is.EqualTo(originalData));
    }

    [Test]
    public void Blob_LargeData_Works()
    {
        _conn.CreateTable<BlobEntity>();

        var largeData = new byte[100000];
        new Random(42).NextBytes(largeData);
        var entity = new BlobEntity { Data = largeData, Description = "Large blob" };
        _conn.Insert(entity);

        var found = _conn.Get<BlobEntity>(entity.Id);
        Assert.That(found.Data, Is.EqualTo(largeData));
    }

    [Test]
    public void Guid_PrimaryKey_Works()
    {
        _conn.CreateTable<GuidPkEntity>();

        var guid = Guid.NewGuid();
        var entity = new GuidPkEntity { Id = guid, Name = "Guid PK" };
        _conn.Insert(entity);

        var found = _conn.Get<GuidPkEntity>(guid);
        Assert.That(found.Id, Is.EqualTo(guid));
        Assert.That(found.Name, Is.EqualTo("Guid PK"));
    }

    [Test]
    public void AutoGuid_GeneratesGuid()
    {
        _conn.CreateTable<AutoGuidEntity>();

        var entity = new AutoGuidEntity { Name = "Auto Guid" };
        _conn.Insert(entity);

        Assert.That(entity.Id, Is.Not.EqualTo(Guid.Empty));

        var found = _conn.Get<AutoGuidEntity>(entity.Id);
        Assert.That(found.Id, Is.EqualTo(entity.Id));
    }

    [Test]
    public void NullableTypes_InsertAndRetrieve_Works()
    {
        _conn.CreateTable<NullableEntity>();

        var entity = new NullableEntity
        {
            NullableString = "Has Value",
            NullableInt = 42,
            NullableDateTime = DateTime.UtcNow,
            NullableBool = true,
            NullableEnum = OrderStatus.Shipped
        };
        _conn.Insert(entity);

        var found = _conn.Get<NullableEntity>(entity.Id);
        Assert.That(found.NullableString, Is.EqualTo("Has Value"));
        Assert.That(found.NullableInt, Is.EqualTo(42));
        Assert.That(found.NullableDateTime, Is.Not.Null);
        Assert.That(found.NullableBool, Is.True);
        Assert.That(found.NullableEnum, Is.EqualTo(OrderStatus.Shipped));
    }

    [Test]
    public void NullableTypes_NullValues_Works()
    {
        _conn.CreateTable<NullableEntity>();

        var entity = new NullableEntity
        {
            NullableString = null,
            NullableInt = null,
            NullableDateTime = null,
            NullableBool = null,
            NullableEnum = null
        };
        _conn.Insert(entity);

        var found = _conn.Get<NullableEntity>(entity.Id);
        Assert.That(found.NullableString, Is.Null);
        Assert.That(found.NullableInt, Is.Null);
        Assert.That(found.NullableDateTime, Is.Null);
        Assert.That(found.NullableBool, Is.Null);
        Assert.That(found.NullableEnum, Is.Null);
    }

    [Test]
    public void DateTime_StoredAsTicks_Works()
    {
        var conn = new SQLiteConnection(_dbPath, storeDateTimeAsTicks: true);
        conn.CreateTable<FullEntity>();

        var dt = new DateTime(2024, 6, 15, 12, 30, 45, DateTimeKind.Utc);
        var entity = new FullEntity { DateTimeValue = dt };
        conn.Insert(entity);

        var found = conn.Get<FullEntity>(entity.Id);
        Assert.That(found.DateTimeValue, Is.EqualTo(dt));
        conn.Dispose();
    }

    [Test]
    public void DateTime_StoredAsString_Works()
    {
        var conn = new SQLiteConnection(_dbPath, storeDateTimeAsTicks: false);
        conn.CreateTable<FullEntity>();

        var dt = new DateTime(2024, 6, 15, 12, 30, 45, DateTimeKind.Utc);
        var entity = new FullEntity { DateTimeValue = dt };
        conn.Insert(entity);

        var found = conn.Get<FullEntity>(entity.Id);
        Assert.That(found.DateTimeValue, Is.EqualTo(dt));
        conn.Dispose();
    }

    [Test]
    public void DateTimeOffset_StoredAsTicks_Works()
    {
        _conn.CreateTable<FullEntity>();

        var dto = new DateTimeOffset(2024, 6, 15, 12, 30, 45, TimeSpan.FromHours(5));
        var entity = new FullEntity { DateTimeOffsetValue = dto };
        _conn.Insert(entity);

        var found = _conn.Get<FullEntity>(entity.Id);
        Assert.That(found.DateTimeOffsetValue, Is.EqualTo(dto));
    }

    [Test]
    public void TimeSpan_StoredAsTicks_Works()
    {
        var conn = new SQLiteConnection(_dbPath, storeTimeSpanAsTicks: true);
        conn.CreateTable<FullEntity>();

        var ts = TimeSpan.FromHours(2.5);
        var entity = new FullEntity { TimeSpanValue = ts };
        conn.Insert(entity);

        var found = conn.Get<FullEntity>(entity.Id);
        Assert.That(found.TimeSpanValue, Is.EqualTo(ts));
        conn.Dispose();
    }

    [Test]
    public void TimeSpan_StoredAsString_Works()
    {
        var conn = new SQLiteConnection(_dbPath, storeTimeSpanAsTicks: false);
        conn.CreateTable<FullEntity>();

        var ts = TimeSpan.FromHours(2.5);
        var entity = new FullEntity { TimeSpanValue = ts };
        conn.Insert(entity);

        var found = conn.Get<FullEntity>(entity.Id);
        Assert.That(found.TimeSpanValue, Is.EqualTo(ts));
        conn.Dispose();
    }

    [Test]
    public void Enum_StoredAsInteger_Default()
    {
        _conn.CreateTable<EnumEntity>();

        var entity = new EnumEntity { Status = OrderStatus.Processing, TextEnum = StoreAsTextEnum.Value1 };
        _conn.Insert(entity);

        var found = _conn.Get<EnumEntity>(entity.Id);
        Assert.That(found.Status, Is.EqualTo(OrderStatus.Processing));

        // Verify stored as integer
        var raw = _conn.Query<EnumStatus>("SELECT Status FROM EnumEntity WHERE Id = ?", entity.Id).First();
        Assert.That(raw.Status, Is.EqualTo((int)OrderStatus.Processing));
    }

    private class EnumStatus
    {
        public int Status { get; set; }
    }

    [Test]
    public void TableMapping_Cache_ReusesMapping()
    {
        _conn.CreateTable<CacheTestEntity>();

        var mapping1 = _conn.GetMapping<CacheTestEntity>();
        var mapping2 = _conn.GetMapping<CacheTestEntity>();

        Assert.That(mapping1, Is.SameAs(mapping2));
    }

    [Test]
    public void TableMapping_DifferentCreateFlags_DifferentMappings()
    {
        _conn.CreateTable<CacheTestEntity>(CreateFlags.None);
        _conn.CreateTable<CacheTestEntity>(CreateFlags.ImplicitPK);

        var mapping1 = _conn.GetMapping<CacheTestEntity>(CreateFlags.None);
        var mapping2 = _conn.GetMapping<CacheTestEntity>(CreateFlags.ImplicitPK);

        Assert.That(mapping1, Is.Not.SameAs(mapping2));
    }

    [Test]
    public void CreateTable_Migration_AddsColumns()
    {
        // Create table with initial schema
        _conn.CreateTable<MigratableV1>();
        _conn.Insert(new MigratableV1 { Name = "Test" });

        // Now create with additional column (simulated by creating different type)
        var result = _conn.CreateTable<MigratableV2>();
        Assert.That(result, Is.EqualTo(CreateTableResult.Migrated));

        var tableInfo = _conn.GetTableInfo("MigratableEntity");
        Assert.That(tableInfo.Any(c => c.Name == "Version"), Is.True);
    }

    [Test]
    public void DropTable_RemovesTable()
    {
        _conn.CreateTable<SimpleEntity>();
        _conn.Insert(new SimpleEntity { Name = "Test", Age = 1, Score = 1, IsActive = true });

        _conn.DropTable<SimpleEntity>();

        var tables = _conn.Query<TableName>("SELECT name FROM sqlite_master WHERE type='table' AND name='SimpleEntity'");
        Assert.That(tables.Count, Is.EqualTo(0));
    }

    private class TableName
    {
        public string Name { get; set; } = string.Empty;
    }

    [Test]
    public void EnableWriteAheadLogging_EnablesWAL()
    {
        _conn.EnableWriteAheadLogging();

        var journalMode = _conn.ExecuteScalar<string>("PRAGMA journal_mode");
        Assert.That(journalMode, Is.EqualTo("wal").IgnoreCase);
    }

    [Test]
    public void SetKey_EncryptsDatabase_NotSupported()
    {
        Assert.Throws<NotSupportedException>(() => _conn.SetKey("test-encryption-key"));
    }

    [Test]
    public void ReKey_ChangesEncryptionKey_NotSupported()
    {
        Assert.Throws<NotSupportedException>(() => _conn.ReKey("new-key"));
    }

    [Test]
    public void CreateIndex_FromExpression_Works()
    {
        _conn.CreateTable<OrderEntity>();

        var result = _conn.CreateIndex<OrderEntity>(o => o.CustomerId, unique: false);
        Assert.That(result, Is.EqualTo(0));

        var indexes = _conn.Query<IndexInfo>("PRAGMA index_list('OrderEntity')");
        var indexNames = indexes.Select(i => i.Name).ToList();
        Console.WriteLine($"Index names: {string.Join(", ", indexNames)}");
        Assert.That(indexNames.Any(n => n.Contains("CustomerId")), Is.True);
    }

    private class IndexInfo
    {
        public int Seq { get; set; }
        public string Name { get; set; } = string.Empty;
        public int Unique { get; set; }
        public int Origin { get; set; }
        public int Partial { get; set; }
    }

    [Test]
    public void GetTableInfo_ReturnsColumnInfo()
    {
        _conn.CreateTable<FullEntity>();

        var columns = _conn.GetTableInfo("FullEntity");

        Assert.That(columns.Count, Is.GreaterThan(15));
        Assert.That(columns.All(c => !string.IsNullOrEmpty(c.Name)), Is.True);
        Assert.That(columns.Any(c => c.Name == "Id" && c.Pk == 1), Is.True);
    }

    [Test]
    public void Backup_CreatesValidCopy()
    {
        _conn.CreateTable<SimpleEntity>();
        _conn.Insert(new SimpleEntity { Name = "Original", Age = 1, Score = 1, IsActive = true });

        var backupPath = Path.Combine(Path.GetTempPath(), $"backup_{Guid.NewGuid():N}.db");
        try
        {
            _conn.Backup(backupPath);

            using var backupConn = new SQLiteConnection(backupPath);
            var count = backupConn.Table<SimpleEntity>().Count();
            Assert.That(count, Is.EqualTo(1));

            var entity = backupConn.Table<SimpleEntity>().First();
            Assert.That(entity.Name, Is.EqualTo("Original"));
        }
        finally
        {
            if (File.Exists(backupPath))
                File.Delete(backupPath);
        }
    }

    [Test]
    public void TableChangedEvent_FiresOnInsert()
    {
        _conn.CreateTable<SimpleEntity>();

        TableMapping? changedTable = null;
        NotifyTableChangedAction? action = null;

        _conn.TableChanged += (sender, e) =>
        {
            changedTable = e.Table;
            action = e.Action;
        };

        _conn.Insert(new SimpleEntity { Name = "EventTest", Age = 1, Score = 1, IsActive = true });

        Assert.That(changedTable, Is.Not.Null);
        Assert.That(changedTable!.TableName, Is.EqualTo("SimpleEntity"));
        Assert.That(action, Is.EqualTo(NotifyTableChangedAction.Insert));
    }

    [Test]
    public void TableChangedEvent_FiresOnUpdate()
    {
        _conn.CreateTable<SimpleEntity>();

        var entity = new SimpleEntity { Name = "UpdateTest", Age = 1, Score = 1, IsActive = true };
        _conn.Insert(entity);

        TableMapping? changedTable = null;
        NotifyTableChangedAction? action = null;

        _conn.TableChanged += (sender, e) =>
        {
            changedTable = e.Table;
            action = e.Action;
        };

        entity.Name = "Updated";
        _conn.Update(entity);

        Assert.That(changedTable, Is.Not.Null);
        Assert.That(action, Is.EqualTo(NotifyTableChangedAction.Update));
    }

    [Test]
    public void TableChangedEvent_FiresOnDelete()
    {
        _conn.CreateTable<SimpleEntity>();

        var entity = new SimpleEntity { Name = "DeleteTest", Age = 1, Score = 1, IsActive = true };
        _conn.Insert(entity);

        TableMapping? changedTable = null;
        NotifyTableChangedAction? action = null;

        _conn.TableChanged += (sender, e) =>
        {
            changedTable = e.Table;
            action = e.Action;
        };

        _conn.Delete(entity);

        Assert.That(changedTable, Is.Not.Null);
        Assert.That(action, Is.EqualTo(NotifyTableChangedAction.Delete));
    }

    [Test]
    public void ComplexQuery_Join_Works()
    {
        _conn.CreateTable<OrderEntity>();
        _conn.CreateTable<IndexedEntity>();

        var customer = new IndexedEntity
        {
            Email = "customer@test.com",
            Name = "Customer",
            Title = "Cust",
            RequiredField = "Req",
            Age = 30,
            IsActive = true,
            CreatedAt = DateTime.UtcNow
        };
        _conn.Insert(customer);

        _conn.Insert(new OrderEntity { CustomerId = customer.Id, ProductName = "Product1", Quantity = 2, UnitPrice = 10.0m, OrderDate = DateTime.UtcNow, Status = OrderStatus.Shipped });
        _conn.Insert(new OrderEntity { CustomerId = customer.Id, ProductName = "Product2", Quantity = 1, UnitPrice = 20.0m, OrderDate = DateTime.UtcNow, Status = OrderStatus.Pending });

        var results = _conn.Query<OrderEntity>(@"
            SELECT o.* FROM OrderEntity o
            INNER JOIN IndexedEntity c ON o.CustomerId = c.Id
            WHERE c.Email = ? AND o.Status = ?",
            "customer@test.com", (int)OrderStatus.Shipped);

        Assert.That(results.Count, Is.EqualTo(1));
        Assert.That(results[0].ProductName, Is.EqualTo("Product1"));
    }

    [Test]
    public void BulkInsert_Performance_Reasonable()
    {
        _conn.CreateTable<SimpleEntity>();

        var entities = new List<SimpleEntity>();
        for (int i = 0; i < 1000; i++)
        {
            entities.Add(new SimpleEntity { Name = $"Item {i}", Age = i, Score = i, IsActive = true });
        }

        _conn.BeginTransaction();
        foreach (var e in entities)
        {
            _conn.Insert(e);
        }
        _conn.Commit();

        var count = _conn.Table<SimpleEntity>().Count();
        Assert.That(count, Is.EqualTo(1000));
    }

    [Test]
    public void ConnectionString_ParsesCorrectly()
    {
        var cs = SQLiteConnectionString.Parse("Data Source=test.db;DateTimeAsTicks=true;ReadOnly=false;Create=true");

        Assert.That(cs.DatabasePath, Is.EqualTo("test.db"));
        Assert.That(cs.StoreDateTimeAsTicks, Is.True);
        Assert.That(cs.OpenFlags.HasFlag(SQLiteOpenFlags.Create), Is.True);
        Assert.That(cs.OpenFlags.HasFlag(SQLiteOpenFlags.ReadWrite), Is.True);
    }

    [Test]
    public void ConnectionString_TryParse_ReturnsFalseForInvalid()
    {
        var result = SQLiteConnectionString.TryParse("invalid", out var cs);

        Assert.That(result, Is.False);
        Assert.That(cs, Is.Null);
    }

    [Test]
    public void BusyTimeout_SetsCorrectly()
    {
        _conn.BusyTimeout = TimeSpan.FromSeconds(5);

        // Verify it's set by checking the connection property
        Assert.That(_conn.BusyTimeout, Is.EqualTo(TimeSpan.FromSeconds(5)));
    }

    [Test]
    public void Trace_LogsQueries()
    {
        var loggedQueries = new List<string>();
        _conn.Trace = true;
        _conn.Tracer = msg => loggedQueries.Add(msg);

        _conn.CreateTable<SimpleEntity>();
        _conn.Insert(new SimpleEntity { Name = "TraceTest", Age = 1, Score = 1, IsActive = true });

        Assert.That(loggedQueries.Count, Is.GreaterThan(0));
        Assert.That(loggedQueries.Any(q => q.Contains("INSERT", StringComparison.OrdinalIgnoreCase)), Is.True);
    }
}