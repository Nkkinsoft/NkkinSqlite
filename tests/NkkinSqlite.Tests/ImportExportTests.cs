using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using NkkinSqlite;
using NUnit.Framework;

namespace NkkinSqlite.Tests;

/// <summary>
/// Tests for Import/Export functionality
/// </summary>
[TestFixture]
public class ImportExportTests
{
    private string _dbPath = null!;
    private string _exportPath = null!;
    private SQLiteConnection _conn = null!;

    [SetUp]
    public void SetUp()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"nkkin_imex_test_{Guid.NewGuid():N}.db");
        _exportPath = Path.Combine(Path.GetTempPath(), $"nkkin_export_{Guid.NewGuid():N}.sql");
        _conn = new SQLiteConnection(_dbPath);
    }

    [TearDown]
    public void TearDown()
    {
        _conn?.Dispose();
        if (File.Exists(_dbPath))
            File.Delete(_dbPath);
        if (File.Exists(_exportPath))
            File.Delete(_exportPath);
    }

    [Test]
    public void ExportToSql_CreatesValidSqlFile()
    {
        _conn.CreateTable<SimpleEntity>();
        _conn.Insert(new SimpleEntity { Name = "Test1", Age = 1, Score = 10, IsActive = true });
        _conn.Insert(new SimpleEntity { Name = "Test2", Age = 2, Score = 20, IsActive = true });

        _conn.ExportToSql(_exportPath);

        Assert.That(File.Exists(_exportPath), Is.True);
        var content = File.ReadAllText(_exportPath);

        Assert.That(content, Does.Contain("CREATE TABLE"));
        Assert.That(content, Does.Contain("INSERT INTO"));
        Assert.That(content, Does.Contain("Test1"));
        Assert.That(content, Does.Contain("Test2"));
    }

    [Test]
    public void ExportToSql_SchemaOnly_DoesNotIncludeData()
    {
        _conn.CreateTable<SimpleEntity>();
        _conn.Insert(new SimpleEntity { Name = "Test1", Age = 1, Score = 10, IsActive = true });

        _conn.ExportToSql(_exportPath, includeData: false);

        var content = File.ReadAllText(_exportPath);
        Assert.That(content, Does.Contain("CREATE TABLE"));
        Assert.That(content, Does.Not.Contain("INSERT INTO"));
        Assert.That(content, Does.Not.Contain("Test1"));
    }

    [Test]
    public void ExportToSql_SpecificTables_OnlyExportsSelected()
    {
        _conn.CreateTable<SimpleEntity>();
        _conn.CreateTable<OrderEntity>();

        _conn.Insert(new SimpleEntity { Name = "Simple", Age = 1, Score = 1, IsActive = true });
        _conn.Insert(new OrderEntity { CustomerId = 1, ProductName = "Product", Quantity = 1, UnitPrice = 10, OrderDate = DateTime.UtcNow, Status = OrderStatus.Pending });

        _conn.ExportToSql(_exportPath, tables: new[] { "SimpleEntity" });

        var content = File.ReadAllText(_exportPath);
        Assert.That(content, Does.Contain("SimpleEntity"));
        Assert.That(content, Does.Not.Contain("OrderEntity"));
    }

    [Test]
    public void ExportSchema_OnlyCreatesSchema()
    {
        _conn.CreateTable<SimpleEntity>();
        _conn.CreateTable<OrderEntity>();
        _conn.Insert(new SimpleEntity { Name = "Test", Age = 1, Score = 1, IsActive = true });

        _conn.ExportSchema(_exportPath);

        var content = File.ReadAllText(_exportPath);
        Assert.That(content, Does.Contain("CREATE TABLE"));
        Assert.That(content, Does.Not.Contain("INSERT INTO"));
        Assert.That(content, Does.Contain("SimpleEntity"));
        Assert.That(content, Does.Contain("OrderEntity"));
    }

    [Test]
    public void ExportToJson_CreatesValidJson()
    {
        _conn.CreateTable<SimpleEntity>();
        _conn.Insert(new SimpleEntity { Name = "Test1", Age = 1, Score = 10, IsActive = true });
        _conn.Insert(new SimpleEntity { Name = "Test2", Age = 2, Score = 20, IsActive = false });

        _conn.ExportToJson(_exportPath);

        Assert.That(File.Exists(_exportPath), Is.True);
        var content = File.ReadAllText(_exportPath);

        var doc = JsonDocument.Parse(content);
        Assert.That(doc.RootElement.TryGetProperty("SimpleEntity", out _), Is.True);
        Assert.That(doc.RootElement.GetProperty("SimpleEntity").GetArrayLength(), Is.EqualTo(2));
    }

    [Test]
    public void ExportToJson_PrettyPrint_FormatsOutput()
    {
        _conn.CreateTable<SimpleEntity>();
        _conn.Insert(new SimpleEntity { Name = "Test", Age = 1, Score = 1, IsActive = true });

        _conn.ExportToJson(_exportPath, prettyPrint: true);

        var content = File.ReadAllText(_exportPath);
        Assert.That(content, Does.Contain("\n")); // Has newlines
        Assert.That(content, Does.Contain("  ")); // Has indentation
    }

    [Test]
    public void ExportTableToCsv_CreatesValidCsv()
    {
        _conn.CreateTable<SimpleEntity>();
        _conn.Insert(new SimpleEntity { Name = "Test, with comma", Age = 1, Score = 10.5, IsActive = true });
        _conn.Insert(new SimpleEntity { Name = "Test with \"quotes\"", Age = 2, Score = 20.0, IsActive = false });

        _conn.ExportTableToCsv("SimpleEntity", _exportPath);

        var content = File.ReadAllText(_exportPath);
        var lines = content.Split('\n', StringSplitOptions.RemoveEmptyEntries);

        Assert.That(lines.Length, Is.EqualTo(3)); // Header + 2 data rows
        Assert.That(lines[0], Does.Contain("Name"));
        Assert.That(lines[0], Does.Contain("Age"));
        Assert.That(lines[1], Does.Contain("\"Test, with comma\"")); // Quoted
        Assert.That(lines[2], Does.Contain("\"Test with \"\"quotes\"\"\"")); // Escaped quotes
    }

    [Test]
    public void ExportTableToCsv_WithoutHeader()
    {
        _conn.CreateTable<SimpleEntity>();
        _conn.Insert(new SimpleEntity { Name = "Test", Age = 1, Score = 1, IsActive = true });

        _conn.ExportTableToCsv("SimpleEntity", _exportPath, includeHeader: false);

        var content = File.ReadAllText(_exportPath);
        var lines = content.Split('\n', StringSplitOptions.RemoveEmptyEntries);

        Assert.That(lines.Length, Is.EqualTo(1));
        Assert.That(lines[0], Does.Not.Contain("Name,Age")); // No header
    }

    [Test]
    public void ExportTableToCsv_CustomDelimiter()
    {
        _conn.CreateTable<SimpleEntity>();
        _conn.Insert(new SimpleEntity { Name = "Test", Age = 1, Score = 1, IsActive = true });

        var csvPath = _exportPath.Replace(".sql", ".csv");
        _conn.ExportTableToCsv("SimpleEntity", csvPath, delimiter: ';');

        var content = File.ReadAllText(csvPath);
        Assert.That(content, Does.Contain(";"));
        Assert.That(content, Does.Not.Contain(",")); // No commas in delimiter positions

        if (File.Exists(csvPath))
            File.Delete(csvPath);
    }

    [Test]
    public void ExportAllToCsv_CreatesMultipleFiles()
    {
        _conn.CreateTable<SimpleEntity>();
        _conn.CreateTable<OrderEntity>();
        _conn.Insert(new SimpleEntity { Name = "Test", Age = 1, Score = 1, IsActive = true });
        _conn.Insert(new OrderEntity { CustomerId = 1, ProductName = "Product", Quantity = 1, UnitPrice = 10, OrderDate = DateTime.UtcNow, Status = OrderStatus.Pending });

        var dirPath = Path.Combine(Path.GetTempPath(), $"csv_export_{Guid.NewGuid():N}");
        try
        {
            _conn.ExportAllToCsv(dirPath);

            Assert.That(Directory.Exists(dirPath), Is.True);
            Assert.That(File.Exists(Path.Combine(dirPath, "SimpleEntity.csv")), Is.True);
            Assert.That(File.Exists(Path.Combine(dirPath, "OrderEntity.csv")), Is.True);
        }
        finally
        {
            if (Directory.Exists(dirPath))
                Directory.Delete(dirPath, true);
        }
    }

    [Test]
    public void ImportFromSql_ImportsData()
    {
        _conn.CreateTable<SimpleEntity>();

        var sql = @"INSERT INTO SimpleEntity (Name, Age, Score, IsActive) VALUES ('Imported1', 10, 100.0, 1);
INSERT INTO SimpleEntity (Name, Age, Score, IsActive) VALUES ('Imported2', 20, 200.0, 0);";

        File.WriteAllText(_exportPath, sql);
        _conn.ImportFromSql(_exportPath);

        var count = _conn.Table<SimpleEntity>().Count();
        Assert.That(count, Is.EqualTo(2));

        var e1 = _conn.Table<SimpleEntity>().First(e => e.Name == "Imported1");
        Assert.That(e1.Age, Is.EqualTo(10));
        Assert.That(e1.Score, Is.EqualTo(100.0));
    }

    [Test]
    public void ImportFromSql_WithBatchSize()
    {
        _conn.CreateTable<SimpleEntity>();

        var sb = new StringBuilder();
        for (int i = 0; i < 100; i++)
        {
            sb.AppendLine(FormattableString.Invariant($"INSERT INTO SimpleEntity (Name, Age, Score, IsActive) VALUES ('Item{i}', {i}, {i * 1.5}, 1);"));
        }

        File.WriteAllText(_exportPath, sb.ToString());
        _conn.ImportFromSql(_exportPath, batchSize: 25);

        var count = _conn.Table<SimpleEntity>().Count();
        Assert.That(count, Is.EqualTo(100));
    }

    [Test]
    public void ImportFromSql_ContinueOnError_SkipsBadStatements()
    {
        _conn.CreateTable<SimpleEntity>();

        var sql = @"INSERT INTO SimpleEntity (Name, Age, Score, IsActive) VALUES ('Good1', 1, 1, 1);
INVALID SQL STATEMENT;
INSERT INTO SimpleEntity (Name, Age, Score, IsActive) VALUES ('Good2', 2, 2, 1);";

        File.WriteAllText(_exportPath, sql);
        _conn.ImportFromSql(_exportPath, continueOnError: true);

        var count = _conn.Table<SimpleEntity>().Count();
        Assert.That(count, Is.EqualTo(2));
    }

    [Test]
    public void ImportFromSql_ThrowsOnError()
    {
        _conn.CreateTable<SimpleEntity>();

        var sql = @"INSERT INTO SimpleEntity (Name, Age, Score, IsActive) VALUES ('Good1', 1, 1, 1);
INVALID SQL STATEMENT;";

        File.WriteAllText(_exportPath, sql);

        Assert.Throws<InvalidOperationException>(() =>
            _conn.ImportFromSql(_exportPath, continueOnError: false));
    }

    [Test]
    public void ImportFromJson_CreatesTablesAndImports()
    {
        var json = """
            {
              "SimpleEntity": [
                { "Name": "JsonItem1", "Age": 5, "Score": 50.0, "IsActive": true },
                { "Name": "JsonItem2", "Age": 10, "Score": 100.0, "IsActive": false }
              ]
            }
            """;

        File.WriteAllText(_exportPath, json);
        _conn.ImportFromJson(_exportPath, createTables: true);

        var count = _conn.Table<SimpleEntity>().Count();
        Assert.That(count, Is.EqualTo(2));

        var e1 = _conn.Table<SimpleEntity>().First(e => e.Name == "JsonItem1");
        Assert.That(e1.Age, Is.EqualTo(5));
    }

    [Test]
    public void ImportFromJson_ClearExisting()
    {
        _conn.CreateTable<SimpleEntity>();
        _conn.Insert(new SimpleEntity { Name = "Existing", Age = 1, Score = 1, IsActive = true });

        var json = """
            {
              "SimpleEntity": [
                { "Name": "NewItem", "Age": 99, "Score": 99.0, "IsActive": true }
              ]
            }
            """;

        File.WriteAllText(_exportPath, json);
        _conn.ImportFromJson(_exportPath, clearExisting: true);

        var count = _conn.Table<SimpleEntity>().Count();
        Assert.That(count, Is.EqualTo(1));
        Assert.That(_conn.Table<SimpleEntity>().First().Name, Is.EqualTo("NewItem"));
    }

    [Test]
    public void ImportCsv_ImportsData()
    {
        var csv = """
Name,Age,Score,IsActive
"Test, with comma",1,10.5,True
"Normal",2,20.0,False
""";

        File.WriteAllText(_exportPath, csv);
        var inserted = ImportExportExtensions.ImportCsv(_conn, "SimpleEntity", _exportPath, hasHeader: true);

        Assert.That(inserted, Is.EqualTo(2));
        var count = _conn.Table<SimpleEntity>().Count();
        Assert.That(count, Is.EqualTo(2));
    }

    [Test]
    public void ImportCsv_CreatesTable()
    {
        var csv = """
Name,Age,Score
Test1,1,10.5
Test2,2,20.0
""";

        File.WriteAllText(_exportPath, csv);
        var inserted = _conn.ImportCsv("SimpleEntity", _exportPath, hasHeader: true, createTable: true);

        Assert.That(inserted, Is.EqualTo(2));
        var tableInfo = _conn.GetTableInfo("SimpleEntity");
        Assert.That(tableInfo.Any(c => c.Name == "Name"), Is.True);
    }

    [Test]
    public void ImportCsv_CustomDelimiter()
    {
        var csv = """
Name;Age;Score
Test1;1;10.5
Test2;2;20.0
""";

        File.WriteAllText(_exportPath, csv);
        var inserted = _conn.ImportCsv("SimpleEntity", _exportPath, hasHeader: true, delimiter: ';', createTable: true);

        Assert.That(inserted, Is.EqualTo(2));
    }

    [Test]
    public void ImportCsv_WithBatchSize()
    {
        var sb = new StringBuilder();
        sb.AppendLine("Name,Age,Score,IsActive");
        for (int i = 0; i < 100; i++)
        {
            sb.AppendLine($"Item{i},{i},{i * 1.5},True");
        }

        File.WriteAllText(_exportPath, sb.ToString());
        var inserted = _conn.ImportCsv("SimpleEntity", _exportPath, hasHeader: true, batchSize: 25, createTable: true);

        Assert.That(inserted, Is.EqualTo(100));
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

    private class OrderEntity
    {
        [PrimaryKey, AutoIncrement]
        public int Id { get; set; }
        public int CustomerId { get; set; }
        public string ProductName { get; set; } = string.Empty;
        public int Quantity { get; set; }
        public decimal UnitPrice { get; set; }
        public DateTime OrderDate { get; set; }
        public OrderStatus Status { get; set; }
    }

    private enum OrderStatus
    {
        Pending = 0,
        Processing = 1,
        Shipped = 2,
        Delivered = 3,
        Cancelled = 4
    }
}