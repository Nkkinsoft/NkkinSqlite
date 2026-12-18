using System;
using System.Collections.Generic;
using System.Data.Common;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Columns;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Exporters;
using BenchmarkDotNet.Exporters.Csv;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Loggers;
using BenchmarkDotNet.Running;
using Microsoft.Data.Sqlite;
using NkkinSqlite;
using NkkinSqlite.Benchmarks.Models;
using Perfolizer.Horology;
using SQLitePCL; // For raw SQLite access if needed
using LinqAsync = System.Linq.AsyncEnumerable;

[module: System.Diagnostics.CodeAnalysis.SuppressMessage("Style", "IDE0022:Use expression body for methods", Justification = "Benchmark methods need explicit bodies")]

namespace NkkinSqlite.Benchmarks;

/// <summary>
/// Module initializer to ensure SQLitePCL is initialized before any benchmark runs.
/// This runs once per process, which is important since BenchmarkDotNet runs each benchmark in a separate process.
/// </summary>
internal static class BenchmarkInitializer
{
    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void Initialize()
    {
        SQLitePCL.Batteries.Init();
    }
}

/// <summary>
/// Configuration for benchmarks
/// </summary>
public class BenchmarkConfig : ManualConfig
{
    public BenchmarkConfig()
    {
        AddJob(Job.Default
            .WithIterationCount(3)
            .WithWarmupCount(1)
            .WithMinIterationTime(TimeInterval.FromMilliseconds(100))
            .WithLaunchCount(1)
        );

        AddColumnProvider(DefaultColumnProviders.Instance);
        AddExporter(MarkdownExporter.GitHub);
        AddExporter(HtmlExporter.Default);
        AddExporter(new CsvMeasurementsExporter(CsvSeparator.Comma));
        AddLogger(BenchmarkDotNet.Loggers.ConsoleLogger.Default);
    }
}

/// <summary>
/// Base class for benchmarks providing common setup
/// </summary>
public abstract class BenchmarkBase
{
    protected string _dbPath = null!;
    protected string _sqliteNetDbPath = null!;
    protected string _msSqliteDbPath = null!;

    protected void SetupDatabasePaths()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"nkkin_bench_{Guid.NewGuid():N}.db");
        _sqliteNetDbPath = Path.Combine(Path.GetTempPath(), $"sqlite_net_bench_{Guid.NewGuid():N}.db");
        _msSqliteDbPath = Path.Combine(Path.GetTempPath(), $"ms_sqlite_bench_{Guid.NewGuid():N}.db");
    }

    protected void CleanupDatabasePaths()
    {
        // Microsoft.Data.Sqlite pools connections and sqlite-net's async API caches them, so both keep
        // the database files open after the benchmark's own using blocks end. Release them before deleting,
        // otherwise File.Delete throws and BenchmarkDotNet discards the benchmark's results.
        SqliteConnection.ClearAllPools();
        SQLite.SQLiteAsyncConnection.ResetPool();
        if (File.Exists(_dbPath)) File.Delete(_dbPath);
        if (File.Exists(_sqliteNetDbPath)) File.Delete(_sqliteNetDbPath);
        if (File.Exists(_msSqliteDbPath)) File.Delete(_msSqliteDbPath);
    }

    protected NkkinSqlite.SQLiteConnection CreateNkkinConnection()
    {
        return new NkkinSqlite.SQLiteConnection(_dbPath, true);
    }

    protected SQLite.SQLiteConnection CreateSqliteNetConnection()
    {
        return new SQLite.SQLiteConnection(_sqliteNetDbPath, SQLite.SQLiteOpenFlags.ReadWrite | SQLite.SQLiteOpenFlags.Create, true);
    }

    protected SqliteConnection CreateMsSqliteConnection()
    {
        var conn = new SqliteConnection($"Data Source={_msSqliteDbPath}");
        conn.Open();
        return conn;
    }

    protected static List<SimpleEntity> GenerateSimpleEntities(int count)
    {
        var random = new Random(42);
        var entities = new List<SimpleEntity>(count);
        for (int i = 0; i < count; i++)
        {
            entities.Add(new SimpleEntity
            {
                Id = i + 1,
                Name = $"Entity {i}",
                Age = random.Next(18, 80),
                Score = random.NextDouble() * 100,
                IsActive = random.Next(2) == 0
            });
        }
        return entities;
    }

    protected static List<FullEntity> GenerateFullEntities(int count)
    {
        var random = new Random(42);
        var entities = new List<FullEntity>(count);
        for (int i = 0; i < count; i++)
        {
            entities.Add(new FullEntity
            {
                Id = i + 1,
                Name = $"Entity {i}",
                Description = $"Description for entity {i}",
                IntValue = random.Next(),
                LongValue = random.NextInt64(),
                FloatValue = (float)random.NextDouble(),
                DoubleValue = random.NextDouble(),
                DecimalValue = (decimal)random.NextDouble(),
                BoolValue = random.Next(2) == 0,
                DateTimeValue = DateTime.UtcNow.AddDays(-random.Next(365)),
                DateTimeOffsetValue = DateTimeOffset.UtcNow.AddDays(-random.Next(365)),
                TimeSpanValue = TimeSpan.FromMinutes(random.Next(10000)),
                GuidValue = Guid.NewGuid(),
                BlobValue = Encoding.UTF8.GetBytes($"Blob data {i}"),
                ShortValue = (short)random.Next(short.MinValue, short.MaxValue),
                UShortValue = (ushort)random.Next(0, ushort.MaxValue),
                UIntValue = (uint)random.Next(),
                ULongValue = (ulong)random.NextInt64(),
                SByteValue = (sbyte)random.Next(sbyte.MinValue, sbyte.MaxValue),
                ByteValue = (byte)random.Next(0, 255),
                UriValue = new Uri($"https://example.com/{i}")
            });
        }
        return entities;
    }

    protected static List<IndexedEntity> GenerateIndexedEntities(int count)
    {
        var random = new Random(42);
        var entities = new List<IndexedEntity>(count);
        for (int i = 0; i < count; i++)
        {
            entities.Add(new IndexedEntity
            {
                Email = $"user{i}@example.com",
                Name = $"User {i}",
                Title = $"Title {i}",
                RequiredField = $"Required {i}",
                Age = random.Next(18, 80),
                IsActive = random.Next(2) == 0,
                CreatedAt = DateTime.UtcNow.AddDays(-random.Next(365))
            });
        }
        return entities;
    }

    protected static List<OrderEntity> GenerateOrderEntities(int count)
    {
        var random = new Random(42);
        var entities = new List<OrderEntity>(count);
        for (int i = 0; i < count; i++)
        {
            entities.Add(new OrderEntity
            {
                CustomerId = random.Next(1, 1000),
                ProductName = $"Product {random.Next(1, 100)}",
                Quantity = random.Next(1, 10),
                UnitPrice = (decimal)(random.NextDouble() * 1000),
                OrderDate = DateTime.UtcNow.AddDays(-random.Next(365)),
                Status = (OrderStatus)random.Next(5)
            });
        }
        return entities;
    }
}

/// <summary>
/// Benchmarks for table creation
/// </summary>
[BenchmarkCategory("CreateTable")]
public class CreateTableBenchmarks : BenchmarkBase
{
    [GlobalSetup]
    public void SetupData()
    {
        SetupDatabasePaths();
    }

    [IterationSetup]
    public void ResetTables()
    {
        // Drop tables before each iteration to ensure clean state
        using (var conn = CreateNkkinConnection())
        {
            conn.Execute("DROP TABLE IF EXISTS \"SimpleEntity\"");
            conn.Execute("DROP TABLE IF EXISTS \"FullEntity\"");
            conn.Execute("DROP TABLE IF EXISTS \"IndexedEntity\"");
        }
        using (var conn = CreateSqliteNetConnection())
        {
            conn.Execute("DROP TABLE IF EXISTS \"SimpleEntity\"");
            conn.Execute("DROP TABLE IF EXISTS \"FullEntity\"");
            conn.Execute("DROP TABLE IF EXISTS \"IndexedEntity\"");
        }
        using (var conn = CreateMsSqliteConnection())
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DROP TABLE IF EXISTS \"SimpleEntity\"; DROP TABLE IF EXISTS \"FullEntity\"; DROP TABLE IF EXISTS \"IndexedEntity\"";
            cmd.ExecuteNonQuery();
        }
    }

    [GlobalCleanup]
    public void Cleanup() => CleanupDatabasePaths();

    [Benchmark(Baseline = true)]
    public void NkkinSqlite_CreateSimpleTable()
    {
        using var conn = CreateNkkinConnection();
        conn.CreateTable<SimpleEntity>();
    }

    [Benchmark]
    public void SqliteNet_CreateSimpleTable()
    {
        using var conn = CreateSqliteNetConnection();
        conn.CreateTable<SimpleEntity>();
    }

    [Benchmark]
    public void MsSqlite_CreateSimpleTable()
    {
        using var conn = CreateMsSqliteConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            CREATE TABLE IF NOT EXISTS ""SimpleEntity"" (
                ""Id"" INTEGER PRIMARY KEY AUTOINCREMENT,
                ""Name"" TEXT NOT NULL,
                ""Age"" INTEGER NOT NULL,
                ""Score"" REAL NOT NULL,
                ""IsActive"" INTEGER NOT NULL
            )";
        cmd.ExecuteNonQuery();
    }

    [Benchmark]
    public void NkkinSqlite_CreateFullTable()
    {
        using var conn = CreateNkkinConnection();
        conn.CreateTable<FullEntity>();
    }

    [Benchmark]
    public void SqliteNet_CreateFullTable()
    {
        using var conn = CreateSqliteNetConnection();
        conn.CreateTable<FullEntity>();
    }

    [Benchmark]
    public void MsSqlite_CreateFullTable()
    {
        using var conn = CreateMsSqliteConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            CREATE TABLE IF NOT EXISTS ""FullEntity"" (
                ""Id"" INTEGER PRIMARY KEY,
                ""Name"" TEXT NOT NULL,
                ""Description"" TEXT NOT NULL,
                ""IntValue"" INTEGER NOT NULL,
                ""LongValue"" INTEGER NOT NULL,
                ""FloatValue"" REAL NOT NULL,
                ""DoubleValue"" REAL NOT NULL,
                ""DecimalValue"" REAL NOT NULL,
                ""BoolValue"" INTEGER NOT NULL,
                ""DateTimeValue"" INTEGER NOT NULL,
                ""DateTimeOffsetValue"" INTEGER NOT NULL,
                ""TimeSpanValue"" INTEGER NOT NULL,
                ""GuidValue"" TEXT NOT NULL,
                ""BlobValue"" BLOB,
                ""ShortValue"" INTEGER NOT NULL,
                ""UShortValue"" INTEGER NOT NULL,
                ""UIntValue"" INTEGER NOT NULL,
                ""ULongValue"" INTEGER NOT NULL,
                ""SByteValue"" INTEGER NOT NULL,
                ""ByteValue"" INTEGER NOT NULL,
                ""UriValue"" TEXT
            )";
        cmd.ExecuteNonQuery();
    }

    [Benchmark]
    public void NkkinSqlite_CreateIndexedTable()
    {
        using var conn = CreateNkkinConnection();
        conn.CreateTable<IndexedEntity>();
    }

    [Benchmark]
    public void SqliteNet_CreateIndexedTable()
    {
        using var conn = CreateSqliteNetConnection();
        conn.CreateTable<IndexedEntity>();
    }

    [Benchmark]
    public void MsSqlite_CreateIndexedTable()
    {
        using var conn = CreateMsSqliteConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            CREATE TABLE IF NOT EXISTS ""IndexedEntity"" (
                ""Id"" INTEGER PRIMARY KEY AUTOINCREMENT,
                ""Email"" TEXT NOT NULL UNIQUE,
                ""Name"" TEXT NOT NULL,
                ""Title"" TEXT NOT NULL,
                ""RequiredField"" TEXT NOT NULL,
                ""Age"" INTEGER NOT NULL,
                ""IsActive"" INTEGER NOT NULL,
                ""CreatedAt"" INTEGER NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ""idx_name"" ON ""IndexedEntity"" (""Name"")";
        cmd.ExecuteNonQuery();
    }
}

/// <summary>
/// Benchmarks for single row inserts
/// </summary>
[BenchmarkCategory("Insert")]
public class InsertBenchmarks : BenchmarkBase
{
    private static readonly string[] FullEntityParamNames =
    [
        "id", "name", "desc", "intv", "longv", "floatv", "doublev", "decimalv", "boolv", "dtv", "dtofv",
        "tsv", "guidv", "blobv", "shortv", "ushortv", "uintv", "ulongv", "sbytev", "bytev", "uriv"
    ];

    private List<SimpleEntity> _simpleEntities = null!;
    private List<FullEntity> _fullEntities = null!;

    [GlobalSetup]
    public void SetupData()
    {
        SetupDatabasePaths();
        _simpleEntities = GenerateSimpleEntities(200);
        _fullEntities = GenerateFullEntities(50);
    }

    [GlobalCleanup]
    public void Cleanup() => CleanupDatabasePaths();

    [Benchmark(Baseline = true)]
    public void NkkinSqlite_InsertSimple_Single()
    {
        using var conn = CreateNkkinConnection();
        conn.CreateTable<SimpleEntity>();
        foreach (var entity in _simpleEntities)
        {
            conn.Insert(entity);
        }
    }

    [Benchmark]
    public void SqliteNet_InsertSimple_Single()
    {
        using var conn = CreateSqliteNetConnection();
        conn.CreateTable<SimpleEntity>();
        foreach (var entity in _simpleEntities)
        {
            conn.Insert(entity);
        }
    }

    [Benchmark]
    public void MsSqlite_InsertSimple_Single()
    {
        using var conn = CreateMsSqliteConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            CREATE TABLE IF NOT EXISTS ""SimpleEntity"" (
                ""Id"" INTEGER PRIMARY KEY AUTOINCREMENT,
                ""Name"" TEXT NOT NULL,
                ""Age"" INTEGER NOT NULL,
                ""Score"" REAL NOT NULL,
                ""IsActive"" INTEGER NOT NULL
            )";
        cmd.ExecuteNonQuery();

        cmd.CommandText = @"INSERT INTO ""SimpleEntity"" (""Name"", ""Age"", ""Score"", ""IsActive"") VALUES (@name, @age, @score, @active)";
        var nameParam = cmd.CreateParameter();
        nameParam.ParameterName = "@name";
        var ageParam = cmd.CreateParameter();
        ageParam.ParameterName = "@age";
        var scoreParam = cmd.CreateParameter();
        scoreParam.ParameterName = "@score";
        var activeParam = cmd.CreateParameter();
        activeParam.ParameterName = "@active";
        cmd.Parameters.Add(nameParam);
        cmd.Parameters.Add(ageParam);
        cmd.Parameters.Add(scoreParam);
        cmd.Parameters.Add(activeParam);

        foreach (var entity in _simpleEntities)
        {
            nameParam.Value = entity.Name;
            ageParam.Value = entity.Age;
            scoreParam.Value = entity.Score;
            activeParam.Value = entity.IsActive ? 1 : 0;
            cmd.ExecuteNonQuery();
        }
    }

    [Benchmark]
    public void NkkinSqlite_InsertFull_Single()
    {
        using var conn = CreateNkkinConnection();
        conn.CreateTable<FullEntity>();
        foreach (var entity in _fullEntities)
        {
            conn.Insert(entity);
        }
    }

    [Benchmark]
    public void SqliteNet_InsertFull_Single()
    {
        using var conn = CreateSqliteNetConnection();
        conn.CreateTable<FullEntity>();
        foreach (var entity in _fullEntities)
        {
            conn.Insert(entity);
        }
    }

    [Benchmark]
    public void MsSqlite_InsertFull_Single()
    {
        using var conn = CreateMsSqliteConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            CREATE TABLE IF NOT EXISTS ""FullEntity"" (
                ""Id"" INTEGER NOT NULL, -- no PK: FullEntity has none in NkkinSqlite/sqlite-net, and rows are re-inserted each invocation
                ""Name"" TEXT NOT NULL,
                ""Description"" TEXT NOT NULL,
                ""IntValue"" INTEGER NOT NULL,
                ""LongValue"" INTEGER NOT NULL,
                ""FloatValue"" REAL NOT NULL,
                ""DoubleValue"" REAL NOT NULL,
                ""DecimalValue"" REAL NOT NULL,
                ""BoolValue"" INTEGER NOT NULL,
                ""DateTimeValue"" INTEGER NOT NULL,
                ""DateTimeOffsetValue"" INTEGER NOT NULL,
                ""TimeSpanValue"" INTEGER NOT NULL,
                ""GuidValue"" TEXT NOT NULL,
                ""BlobValue"" BLOB,
                ""ShortValue"" INTEGER NOT NULL,
                ""UShortValue"" INTEGER NOT NULL,
                ""UIntValue"" INTEGER NOT NULL,
                ""ULongValue"" INTEGER NOT NULL,
                ""SByteValue"" INTEGER NOT NULL,
                ""ByteValue"" INTEGER NOT NULL,
                ""UriValue"" TEXT
            )";
        cmd.ExecuteNonQuery();

        cmd.CommandText = @"
            INSERT INTO ""FullEntity"" (""Id"", ""Name"", ""Description"", ""IntValue"", ""LongValue"", ""FloatValue"", ""DoubleValue"", ""DecimalValue"", ""BoolValue"", ""DateTimeValue"", ""DateTimeOffsetValue"", ""TimeSpanValue"", ""GuidValue"", ""BlobValue"", ""ShortValue"", ""UShortValue"", ""UIntValue"", ""ULongValue"", ""SByteValue"", ""ByteValue"", ""UriValue"")
            VALUES (@id, @name, @desc, @intv, @longv, @floatv, @doublev, @decimalv, @boolv, @dtv, @dtofv, @tsv, @guidv, @blobv, @shortv, @ushortv, @uintv, @ulongv, @sbytev, @bytev, @uriv)";

        // Parameter names must match the placeholders in the INSERT above.
        var paramsDict = new Dictionary<string, SqliteParameter>();
        foreach (var name in FullEntityParamNames)
        {
            var p = cmd.CreateParameter();
            p.ParameterName = "@" + name;
            cmd.Parameters.Add(p);
            paramsDict[name] = p;
        }

        foreach (var entity in _fullEntities)
        {
            paramsDict["id"].Value = entity.Id;
            paramsDict["name"].Value = entity.Name;
            paramsDict["desc"].Value = entity.Description;
            paramsDict["intv"].Value = entity.IntValue;
            paramsDict["longv"].Value = entity.LongValue;
            paramsDict["floatv"].Value = entity.FloatValue;
            paramsDict["doublev"].Value = entity.DoubleValue;
            paramsDict["decimalv"].Value = entity.DecimalValue;
            paramsDict["boolv"].Value = entity.BoolValue ? 1 : 0;
            paramsDict["dtv"].Value = entity.DateTimeValue.Ticks;
            paramsDict["dtofv"].Value = entity.DateTimeOffsetValue.Ticks;
            paramsDict["tsv"].Value = entity.TimeSpanValue.Ticks;
            paramsDict["guidv"].Value = entity.GuidValue.ToString();
            paramsDict["blobv"].Value = entity.BlobValue;
            paramsDict["shortv"].Value = entity.ShortValue;
            paramsDict["ushortv"].Value = entity.UShortValue;
            paramsDict["uintv"].Value = entity.UIntValue;
            paramsDict["ulongv"].Value = entity.ULongValue;
            paramsDict["sbytev"].Value = entity.SByteValue;
            paramsDict["bytev"].Value = entity.ByteValue;
            paramsDict["uriv"].Value = entity.UriValue?.ToString() ?? (object)DBNull.Value;
            cmd.ExecuteNonQuery();
        }
    }

    [Benchmark]
    public void NkkinSqlite_InsertSimple_Transaction()
    {
        using var conn = CreateNkkinConnection();
        conn.CreateTable<SimpleEntity>();
        conn.BeginTransaction();
        try
        {
            foreach (var entity in _simpleEntities)
            {
                conn.Insert(entity);
            }
            conn.Commit();
        }
        catch
        {
            conn.Rollback();
            throw;
        }
    }

    [Benchmark]
    public void SqliteNet_InsertSimple_Transaction()
    {
        using var conn = CreateSqliteNetConnection();
        conn.CreateTable<SimpleEntity>();
        conn.BeginTransaction();
        try
        {
            foreach (var entity in _simpleEntities)
            {
                conn.Insert(entity);
            }
            conn.Commit();
        }
        catch
        {
            conn.Rollback();
            throw;
        }
    }

    [Benchmark]
    public void MsSqlite_InsertSimple_Transaction()
    {
        using var conn = CreateMsSqliteConnection();
        using var tx = conn.BeginTransaction();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = @"
            CREATE TABLE IF NOT EXISTS ""SimpleEntity"" (
                ""Id"" INTEGER PRIMARY KEY AUTOINCREMENT,
                ""Name"" TEXT NOT NULL,
                ""Age"" INTEGER NOT NULL,
                ""Score"" REAL NOT NULL,
                ""IsActive"" INTEGER NOT NULL
            )";
        cmd.ExecuteNonQuery();

        cmd.CommandText = @"INSERT INTO ""SimpleEntity"" (""Name"", ""Age"", ""Score"", ""IsActive"") VALUES (@name, @age, @score, @active)";
        var nameParam = cmd.CreateParameter();
        nameParam.ParameterName = "@name";
        var ageParam = cmd.CreateParameter();
        ageParam.ParameterName = "@age";
        var scoreParam = cmd.CreateParameter();
        scoreParam.ParameterName = "@score";
        var activeParam = cmd.CreateParameter();
        activeParam.ParameterName = "@active";
        cmd.Parameters.Add(nameParam);
        cmd.Parameters.Add(ageParam);
        cmd.Parameters.Add(scoreParam);
        cmd.Parameters.Add(activeParam);

        foreach (var entity in _simpleEntities)
        {
            nameParam.Value = entity.Name;
            ageParam.Value = entity.Age;
            scoreParam.Value = entity.Score;
            activeParam.Value = entity.IsActive ? 1 : 0;
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    [Benchmark]
    public void NkkinSqlite_InsertFull_Transaction()
    {
        using var conn = CreateNkkinConnection();
        conn.CreateTable<FullEntity>();
        conn.BeginTransaction();
        try
        {
            foreach (var entity in _fullEntities)
            {
                conn.Insert(entity);
            }
            conn.Commit();
        }
        catch
        {
            conn.Rollback();
            throw;
        }
    }

    [Benchmark]
    public void SqliteNet_InsertFull_Transaction()
    {
        using var conn = CreateSqliteNetConnection();
        conn.CreateTable<FullEntity>();
        conn.BeginTransaction();
        try
        {
            foreach (var entity in _fullEntities)
            {
                conn.Insert(entity);
            }
            conn.Commit();
        }
        catch
        {
            conn.Rollback();
            throw;
        }
    }

    [Benchmark]
    public void MsSqlite_InsertFull_Transaction()
    {
        using var conn = CreateMsSqliteConnection();
        using var tx = conn.BeginTransaction();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = @"
            CREATE TABLE IF NOT EXISTS ""FullEntity"" (
                ""Id"" INTEGER NOT NULL, -- no PK: matches the NkkinSqlite/sqlite-net schema
                ""Name"" TEXT NOT NULL,
                ""Description"" TEXT NOT NULL,
                ""IntValue"" INTEGER NOT NULL,
                ""LongValue"" INTEGER NOT NULL,
                ""FloatValue"" REAL NOT NULL,
                ""DoubleValue"" REAL NOT NULL,
                ""DecimalValue"" REAL NOT NULL,
                ""BoolValue"" INTEGER NOT NULL,
                ""DateTimeValue"" INTEGER NOT NULL,
                ""DateTimeOffsetValue"" INTEGER NOT NULL,
                ""TimeSpanValue"" INTEGER NOT NULL,
                ""GuidValue"" TEXT NOT NULL,
                ""BlobValue"" BLOB,
                ""ShortValue"" INTEGER NOT NULL,
                ""UShortValue"" INTEGER NOT NULL,
                ""UIntValue"" INTEGER NOT NULL,
                ""ULongValue"" INTEGER NOT NULL,
                ""SByteValue"" INTEGER NOT NULL,
                ""ByteValue"" INTEGER NOT NULL,
                ""UriValue"" TEXT
            )";
        cmd.ExecuteNonQuery();

        cmd.CommandText = @"
            INSERT INTO ""FullEntity"" (""Id"", ""Name"", ""Description"", ""IntValue"", ""LongValue"", ""FloatValue"", ""DoubleValue"", ""DecimalValue"", ""BoolValue"", ""DateTimeValue"", ""DateTimeOffsetValue"", ""TimeSpanValue"", ""GuidValue"", ""BlobValue"", ""ShortValue"", ""UShortValue"", ""UIntValue"", ""ULongValue"", ""SByteValue"", ""ByteValue"", ""UriValue"")
            VALUES (@id, @name, @desc, @intv, @longv, @floatv, @doublev, @decimalv, @boolv, @dtv, @dtofv, @tsv, @guidv, @blobv, @shortv, @ushortv, @uintv, @ulongv, @sbytev, @bytev, @uriv)";

        // Parameter names must match the placeholders in the INSERT above.
        var paramsDict = new Dictionary<string, SqliteParameter>();
        foreach (var name in FullEntityParamNames)
        {
            var p = cmd.CreateParameter();
            p.ParameterName = "@" + name;
            cmd.Parameters.Add(p);
            paramsDict[name] = p;
        }

        foreach (var entity in _fullEntities)
        {
            paramsDict["id"].Value = entity.Id;
            paramsDict["name"].Value = entity.Name;
            paramsDict["desc"].Value = entity.Description;
            paramsDict["intv"].Value = entity.IntValue;
            paramsDict["longv"].Value = entity.LongValue;
            paramsDict["floatv"].Value = entity.FloatValue;
            paramsDict["doublev"].Value = entity.DoubleValue;
            paramsDict["decimalv"].Value = entity.DecimalValue;
            paramsDict["boolv"].Value = entity.BoolValue ? 1 : 0;
            paramsDict["dtv"].Value = entity.DateTimeValue.Ticks;
            paramsDict["dtofv"].Value = entity.DateTimeOffsetValue.Ticks;
            paramsDict["tsv"].Value = entity.TimeSpanValue.Ticks;
            paramsDict["guidv"].Value = entity.GuidValue.ToString();
            paramsDict["blobv"].Value = entity.BlobValue;
            paramsDict["shortv"].Value = entity.ShortValue;
            paramsDict["ushortv"].Value = entity.UShortValue;
            paramsDict["uintv"].Value = entity.UIntValue;
            paramsDict["ulongv"].Value = entity.ULongValue;
            paramsDict["sbytev"].Value = entity.SByteValue;
            paramsDict["bytev"].Value = entity.ByteValue;
            paramsDict["uriv"].Value = entity.UriValue?.ToString() ?? (object)DBNull.Value;
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    [Benchmark]
    public void MsSqlite_InsertOrReplace()
    {
        using var conn = CreateMsSqliteConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            CREATE TABLE IF NOT EXISTS ""SimpleEntity"" (
                ""Id"" INTEGER PRIMARY KEY AUTOINCREMENT,
                ""Name"" TEXT NOT NULL,
                ""Age"" INTEGER NOT NULL,
                ""Score"" REAL NOT NULL,
                ""IsActive"" INTEGER NOT NULL
            )";
        cmd.ExecuteNonQuery();

        cmd.CommandText = @"INSERT OR REPLACE INTO ""SimpleEntity"" (""Id"", ""Name"", ""Age"", ""Score"", ""IsActive"") VALUES (@id, @name, @age, @score, @active)";
        var idParam = cmd.CreateParameter();
        idParam.ParameterName = "@id";
        var nameParam = cmd.CreateParameter();
        nameParam.ParameterName = "@name";
        var ageParam = cmd.CreateParameter();
        ageParam.ParameterName = "@age";
        var scoreParam = cmd.CreateParameter();
        scoreParam.ParameterName = "@score";
        var activeParam = cmd.CreateParameter();
        activeParam.ParameterName = "@active";
        cmd.Parameters.Add(idParam);
        cmd.Parameters.Add(nameParam);
        cmd.Parameters.Add(ageParam);
        cmd.Parameters.Add(scoreParam);
        cmd.Parameters.Add(activeParam);

        foreach (var entity in _simpleEntities)
        {
            idParam.Value = entity.Id;
            nameParam.Value = entity.Name;
            ageParam.Value = entity.Age;
            scoreParam.Value = entity.Score;
            activeParam.Value = entity.IsActive ? 1 : 0;
            cmd.ExecuteNonQuery();
        }
    }

    [Benchmark]
    public void NkkinSqlite_InsertOrReplace()
    {
        using var conn = CreateNkkinConnection();
        conn.CreateTable<SimpleEntity>();
        foreach (var entity in _simpleEntities)
        {
            conn.InsertOrReplace(entity);
        }
    }

    [Benchmark]
    public void SqliteNet_InsertOrReplace()
    {
        using var conn = CreateSqliteNetConnection();
        conn.CreateTable<SimpleEntity>();
        foreach (var entity in _simpleEntities)
        {
            conn.InsertOrReplace(entity);
        }
    }
}

/// <summary>
/// Benchmarks for select/queries
/// </summary>
[BenchmarkCategory("Query")]
public class QueryBenchmarks : BenchmarkBase
{
    private List<SimpleEntity> _simpleEntities = null!;
    private List<FullEntity> _fullEntities = null!;

    // Each library keeps one open connection for the whole run. Microsoft.Data.Sqlite pools connections,
    // so opening one per call costs it almost nothing while NkkinSqlite and sqlite-net reopen the file:
    // that measured connection opening, not the query.
    private NkkinSqlite.SQLiteConnection _nkkin = null!;
    private SQLite.SQLiteConnection _sqliteNet = null!;
    private SqliteConnection _ms = null!;

    [GlobalSetup]
    public void SetupData()
    {
        SetupDatabasePaths();
        _simpleEntities = GenerateSimpleEntities(2000);
        _fullEntities = GenerateFullEntities(1000);

        // Pre-populate databases
        using (var conn = CreateNkkinConnection())
        {
            conn.CreateTable<SimpleEntity>();
            conn.CreateTable<FullEntity>();
            conn.BeginTransaction();
            foreach (var e in _simpleEntities) conn.Insert(e);
            foreach (var e in _fullEntities) conn.Insert(e);
            conn.Commit();
        }

        using (var conn = CreateSqliteNetConnection())
        {
            conn.CreateTable<SimpleEntity>();
            conn.CreateTable<FullEntity>();
            conn.BeginTransaction();
            foreach (var e in _simpleEntities) conn.Insert(e);
            foreach (var e in _fullEntities) conn.Insert(e);
            conn.Commit();
        }

        using (var conn = CreateMsSqliteConnection())
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                CREATE TABLE IF NOT EXISTS ""SimpleEntity"" (
                    ""Id"" INTEGER PRIMARY KEY AUTOINCREMENT,
                    ""Name"" TEXT NOT NULL,
                    ""Age"" INTEGER NOT NULL,
                    ""Score"" REAL NOT NULL,
                    ""IsActive"" INTEGER NOT NULL
                )";
            cmd.ExecuteNonQuery();

            cmd.CommandText = @"
                CREATE TABLE IF NOT EXISTS ""FullEntity"" (
                    ""Id"" INTEGER PRIMARY KEY,
                    ""Name"" TEXT NOT NULL,
                    ""Description"" TEXT NOT NULL,
                    ""IntValue"" INTEGER NOT NULL,
                    ""LongValue"" INTEGER NOT NULL,
                    ""FloatValue"" REAL NOT NULL,
                    ""DoubleValue"" REAL NOT NULL,
                    ""DecimalValue"" REAL NOT NULL,
                    ""BoolValue"" INTEGER NOT NULL,
                    ""DateTimeValue"" INTEGER NOT NULL,
                    ""DateTimeOffsetValue"" INTEGER NOT NULL,
                    ""TimeSpanValue"" INTEGER NOT NULL,
                    ""GuidValue"" TEXT NOT NULL,
                    ""BlobValue"" BLOB,
                    ""ShortValue"" INTEGER NOT NULL,
                    ""UShortValue"" INTEGER NOT NULL,
                    ""UIntValue"" INTEGER NOT NULL,
                    ""ULongValue"" INTEGER NOT NULL,
                    ""SByteValue"" INTEGER NOT NULL,
                    ""ByteValue"" INTEGER NOT NULL,
                    ""UriValue"" TEXT
                )";
            cmd.ExecuteNonQuery();

            using var tx = conn.BeginTransaction();
            cmd.Transaction = tx;
            cmd.CommandText = @"INSERT INTO ""SimpleEntity"" (""Id"", ""Name"", ""Age"", ""Score"", ""IsActive"") VALUES (@id, @name, @age, @score, @active)";
            var idParam = cmd.CreateParameter();
            idParam.ParameterName = "@id";
            var nameParam = cmd.CreateParameter();
            nameParam.ParameterName = "@name";
            var ageParam = cmd.CreateParameter();
            ageParam.ParameterName = "@age";
            var scoreParam = cmd.CreateParameter();
            scoreParam.ParameterName = "@score";
            var activeParam = cmd.CreateParameter();
            activeParam.ParameterName = "@active";
            cmd.Parameters.Add(idParam);
            cmd.Parameters.Add(nameParam);
            cmd.Parameters.Add(ageParam);
            cmd.Parameters.Add(scoreParam);
            cmd.Parameters.Add(activeParam);

            foreach (var entity in _simpleEntities)
            {
                idParam.Value = entity.Id;
                nameParam.Value = entity.Name;
                ageParam.Value = entity.Age;
                scoreParam.Value = entity.Score;
                activeParam.Value = entity.IsActive ? 1 : 0;
                cmd.ExecuteNonQuery();
            }

            // Populate FullEntity too (it was left empty, so MsSqlite_SelectAll_Full read zero rows).
            // Values use the encodings MsSqlite_SelectAll_Full reads back.
            cmd.Parameters.Clear();
            cmd.CommandText = @"INSERT INTO ""FullEntity"" VALUES (@p0, @p1, @p2, @p3, @p4, @p5, @p6, @p7, @p8, @p9, @p10, @p11, @p12, @p13, @p14, @p15, @p16, @p17, @p18, @p19, @p20)";
            var fullParams = new SqliteParameter[21];
            for (int i = 0; i < fullParams.Length; i++)
            {
                fullParams[i] = cmd.CreateParameter();
                fullParams[i].ParameterName = "@p" + i;
                cmd.Parameters.Add(fullParams[i]);
            }
            foreach (var e in _fullEntities)
            {
                fullParams[0].Value = e.Id;
                fullParams[1].Value = e.Name;
                fullParams[2].Value = e.Description;
                fullParams[3].Value = e.IntValue;
                fullParams[4].Value = e.LongValue;
                fullParams[5].Value = e.FloatValue;
                fullParams[6].Value = e.DoubleValue;
                fullParams[7].Value = (double)e.DecimalValue;
                fullParams[8].Value = e.BoolValue ? 1 : 0;
                fullParams[9].Value = e.DateTimeValue.Ticks;
                fullParams[10].Value = e.DateTimeOffsetValue.UtcTicks;
                fullParams[11].Value = e.TimeSpanValue.Ticks;
                fullParams[12].Value = e.GuidValue.ToString();
                fullParams[13].Value = (object?)e.BlobValue ?? DBNull.Value;
                fullParams[14].Value = e.ShortValue;
                fullParams[15].Value = (int)e.UShortValue;
                fullParams[16].Value = (long)e.UIntValue;
                fullParams[17].Value = unchecked((long)e.ULongValue);
                fullParams[18].Value = (short)e.SByteValue;
                fullParams[19].Value = e.ByteValue;
                fullParams[20].Value = (object?)e.UriValue?.ToString() ?? DBNull.Value;
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }

        _nkkin = CreateNkkinConnection();
        _sqliteNet = CreateSqliteNetConnection();
        _ms = CreateMsSqliteConnection();
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _nkkin.Dispose();
        _sqliteNet.Dispose();
        _ms.Dispose();
        CleanupDatabasePaths();
    }

    [Benchmark(Baseline = true)]
    public List<SimpleEntity> NkkinSqlite_SelectAll_Simple()
    {
        var conn = _nkkin;
        return conn.Table<SimpleEntity>().ToList();
    }

    [Benchmark]
    public List<SimpleEntity> SqliteNet_SelectAll_Simple()
    {
        var conn = _sqliteNet;
        return conn.Table<SimpleEntity>().ToList();
    }

    [Benchmark]
    public List<SimpleEntity> MsSqlite_SelectAll_Simple()
    {
        var conn = _ms;
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"SELECT * FROM ""SimpleEntity""";
        using var reader = cmd.ExecuteReader();
        var results = new List<SimpleEntity>();
        while (reader.Read())
        {
            results.Add(new SimpleEntity
            {
                Id = reader.GetInt32(0),
                Name = reader.GetString(1),
                Age = reader.GetInt32(2),
                Score = reader.GetDouble(3),
                IsActive = reader.GetInt32(4) == 1
            });
        }
        return results;
    }

    [Benchmark]
    public List<FullEntity> NkkinSqlite_SelectAll_Full()
    {
        var conn = _nkkin;
        return conn.Table<FullEntity>().ToList();
    }

    [Benchmark]
    public List<FullEntity> SqliteNet_SelectAll_Full()
    {
        var conn = _sqliteNet;
        return conn.Table<FullEntity>().ToList();
    }

    [Benchmark]
    public List<FullEntity> MsSqlite_SelectAll_Full()
    {
        var conn = _ms;
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"SELECT * FROM ""FullEntity""";
        using var reader = cmd.ExecuteReader();
        var results = new List<FullEntity>();
        while (reader.Read())
        {
            results.Add(new FullEntity
            {
                Id = reader.GetInt64(0),
                Name = reader.GetString(1),
                Description = reader.GetString(2),
                IntValue = reader.GetInt32(3),
                LongValue = reader.GetInt64(4),
                FloatValue = reader.GetFloat(5),
                DoubleValue = reader.GetDouble(6),
                DecimalValue = reader.GetDecimal(7),
                BoolValue = reader.GetInt32(8) == 1,
                DateTimeValue = new DateTime(reader.GetInt64(9)),
                DateTimeOffsetValue = new DateTimeOffset(reader.GetInt64(10), TimeSpan.Zero),
                TimeSpanValue = new TimeSpan(reader.GetInt64(11)),
                GuidValue = Guid.Parse(reader.GetString(12)),
                BlobValue = reader.IsDBNull(13) ? null : (byte[])reader.GetValue(13),
                ShortValue = reader.GetInt16(14),
                UShortValue = (ushort)reader.GetInt32(15),
                UIntValue = (uint)reader.GetInt64(16),
                ULongValue = (ulong)reader.GetInt64(17),
                SByteValue = (sbyte)reader.GetInt16(18),
                ByteValue = reader.GetByte(19),
                UriValue = reader.IsDBNull(20) ? null : new Uri(reader.GetString(20))
            });
        }
        return results;
    }

    [Benchmark]
    public List<SimpleEntity> NkkinSqlite_SelectWhere_Simple()
    {
        var conn = _nkkin;
        return conn.Table<SimpleEntity>().Where(e => e.IsActive && e.Age > 30).ToList();
    }

    [Benchmark]
    public List<SimpleEntity> SqliteNet_SelectWhere_Simple()
    {
        var conn = _sqliteNet;
        return conn.Table<SimpleEntity>().Where(e => e.IsActive && e.Age > 30).ToList();
    }

    [Benchmark]
    public List<SimpleEntity> MsSqlite_SelectWhere_Simple()
    {
        var conn = _ms;
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"SELECT * FROM ""SimpleEntity"" WHERE ""IsActive"" = 1 AND ""Age"" > 30";
        using var reader = cmd.ExecuteReader();
        var results = new List<SimpleEntity>();
        while (reader.Read())
        {
            results.Add(new SimpleEntity
            {
                Id = reader.GetInt32(0),
                Name = reader.GetString(1),
                Age = reader.GetInt32(2),
                Score = reader.GetDouble(3),
                IsActive = reader.GetInt32(4) == 1
            });
        }
        return results;
    }

    [Benchmark]
    public SimpleEntity? NkkinSqlite_FindByPk()
    {
        var conn = _nkkin;
        return conn.Find<SimpleEntity>(1000);
    }

    [Benchmark]
    public SimpleEntity? SqliteNet_FindByPk()
    {
        var conn = _sqliteNet;
        return conn.Find<SimpleEntity>(1000);
    }

    [Benchmark]
    public SimpleEntity? MsSqlite_FindByPk()
    {
        var conn = _ms;
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"SELECT * FROM ""SimpleEntity"" WHERE ""Id"" = 1000";
        using var reader = cmd.ExecuteReader();
        if (reader.Read())
        {
            return new SimpleEntity
            {
                Id = reader.GetInt32(0),
                Name = reader.GetString(1),
                Age = reader.GetInt32(2),
                Score = reader.GetDouble(3),
                IsActive = reader.GetInt32(4) == 1
            };
        }
        return null;
    }

    [Benchmark]
    public int NkkinSqlite_Count()
    {
        var conn = _nkkin;
        return conn.Table<SimpleEntity>().Count();
    }

    [Benchmark]
    public int SqliteNet_Count()
    {
        var conn = _sqliteNet;
        return conn.Table<SimpleEntity>().Count();
    }

    [Benchmark]
    public int MsSqlite_Count()
    {
        var conn = _ms;
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"SELECT COUNT(*) FROM ""SimpleEntity""";
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    [Benchmark]
    public List<SimpleEntity> NkkinSqlite_SelectWithSkipTake()
    {
        var conn = _nkkin;
        return conn.Table<SimpleEntity>().Where(e => e.IsActive).Skip(100).Take(50).ToList();
    }

    [Benchmark]
    public List<SimpleEntity> SqliteNet_SelectWithSkipTake()
    {
        var conn = _sqliteNet;
        return conn.Table<SimpleEntity>().Where(e => e.IsActive).Skip(100).Take(50).ToList();
    }

    [Benchmark]
    public List<SimpleEntity> MsSqlite_SelectWithSkipTake()
    {
        var conn = _ms;
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"SELECT * FROM ""SimpleEntity"" WHERE ""IsActive"" = 1 LIMIT 50 OFFSET 100";
        using var reader = cmd.ExecuteReader();
        var results = new List<SimpleEntity>();
        while (reader.Read())
        {
            results.Add(new SimpleEntity
            {
                Id = reader.GetInt32(0),
                Name = reader.GetString(1),
                Age = reader.GetInt32(2),
                Score = reader.GetDouble(3),
                IsActive = reader.GetInt32(4) == 1
            });
        }
        return results;
    }

    [Benchmark]
    public List<SimpleEntity> NkkinSqlite_RawQuery()
    {
        var conn = _nkkin;
        return conn.Query<SimpleEntity>("SELECT * FROM SimpleEntity WHERE IsActive = 1 AND Age > ? ORDER BY Score DESC LIMIT 100", 30);
    }

    [Benchmark]
    public List<SimpleEntity> SqliteNet_RawQuery()
    {
        var conn = _sqliteNet;
        return conn.Query<SimpleEntity>("SELECT * FROM SimpleEntity WHERE IsActive = 1 AND Age > ? ORDER BY Score DESC LIMIT 100", 30);
    }

    [Benchmark]
    public List<SimpleEntity> MsSqlite_RawQuery()
    {
        var conn = _ms;
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"SELECT * FROM ""SimpleEntity"" WHERE ""IsActive"" = 1 AND ""Age"" > 30 ORDER BY ""Score"" DESC LIMIT 100";
        using var reader = cmd.ExecuteReader();
        var results = new List<SimpleEntity>();
        while (reader.Read())
        {
            results.Add(new SimpleEntity
            {
                Id = reader.GetInt32(0),
                Name = reader.GetString(1),
                Age = reader.GetInt32(2),
                Score = reader.GetDouble(3),
                IsActive = reader.GetInt32(4) == 1
            });
        }
        return results;
    }

    [Benchmark]
    public List<SimpleEntity> NkkinSqlite_DeferredQuery()
    {
        var conn = _nkkin;
        return conn.DeferredQuery<SimpleEntity>("SELECT * FROM SimpleEntity WHERE IsActive = 1 AND Age > ? ORDER BY Score DESC LIMIT 100", 30).ToList();
    }

    [Benchmark]
    public List<SimpleEntity> SqliteNet_DeferredQuery()
    {
        var conn = _sqliteNet;
        return conn.Query<SimpleEntity>("SELECT * FROM SimpleEntity WHERE IsActive = 1 AND Age > ? ORDER BY Score DESC LIMIT 100", 30).ToList();
    }

    [Benchmark]
    public List<SimpleEntity> MsSqlite_DeferredQuery()
    {
        var conn = _ms;
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"SELECT * FROM ""SimpleEntity"" WHERE ""IsActive"" = 1 AND ""Age"" > 30 ORDER BY ""Score"" DESC LIMIT 100";
        using var reader = cmd.ExecuteReader();
        var results = new List<SimpleEntity>();
        while (reader.Read())
        {
            results.Add(new SimpleEntity
            {
                Id = reader.GetInt32(0),
                Name = reader.GetString(1),
                Age = reader.GetInt32(2),
                Score = reader.GetDouble(3),
                IsActive = reader.GetInt32(4) == 1
            });
        }
        return results;
    }
}

/// <summary>
/// Benchmarks for updates
/// </summary>
[BenchmarkCategory("Update")]
public class UpdateBenchmarks : BenchmarkBase
{
    private List<SimpleEntity> _simpleEntities = null!;

    [GlobalSetup]
    public void SetupData()
    {
        SetupDatabasePaths();
        _simpleEntities = GenerateSimpleEntities(200);

        using (var conn = CreateNkkinConnection())
        {
            conn.CreateTable<SimpleEntity>();
            conn.BeginTransaction();
            foreach (var e in _simpleEntities) conn.Insert(e);
            conn.Commit();
        }

        using (var conn = CreateSqliteNetConnection())
        {
            conn.CreateTable<SimpleEntity>();
            conn.BeginTransaction();
            foreach (var e in _simpleEntities) conn.Insert(e);
            conn.Commit();
        }

        using (var conn = CreateMsSqliteConnection())
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                CREATE TABLE IF NOT EXISTS ""SimpleEntity"" (
                    ""Id"" INTEGER PRIMARY KEY AUTOINCREMENT,
                    ""Name"" TEXT NOT NULL,
                    ""Age"" INTEGER NOT NULL,
                    ""Score"" REAL NOT NULL,
                    ""IsActive"" INTEGER NOT NULL
                )";
            cmd.ExecuteNonQuery();

            using var tx = conn.BeginTransaction();
            cmd.Transaction = tx;
            cmd.CommandText = @"INSERT INTO ""SimpleEntity"" (""Id"", ""Name"", ""Age"", ""Score"", ""IsActive"") VALUES (@id, @name, @age, @score, @active)";
            var idParam = cmd.CreateParameter();
            idParam.ParameterName = "@id";
            var nameParam = cmd.CreateParameter();
            nameParam.ParameterName = "@name";
            var ageParam = cmd.CreateParameter();
            ageParam.ParameterName = "@age";
            var scoreParam = cmd.CreateParameter();
            scoreParam.ParameterName = "@score";
            var activeParam = cmd.CreateParameter();
            activeParam.ParameterName = "@active";
            cmd.Parameters.Add(idParam);
            cmd.Parameters.Add(nameParam);
            cmd.Parameters.Add(ageParam);
            cmd.Parameters.Add(scoreParam);
            cmd.Parameters.Add(activeParam);

            foreach (var entity in _simpleEntities)
            {
                idParam.Value = entity.Id;
                nameParam.Value = entity.Name;
                ageParam.Value = entity.Age;
                scoreParam.Value = entity.Score;
                activeParam.Value = entity.IsActive ? 1 : 0;
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    [IterationSetup]
    public void ResetData()
    {
        // Re-insert fresh data for each iteration to avoid cumulative updates
        using (var conn = CreateNkkinConnection())
        {
            conn.DeleteAll<SimpleEntity>();
            conn.BeginTransaction();
            foreach (var e in _simpleEntities) conn.Insert(e);
            conn.Commit();
        }

        using (var conn = CreateSqliteNetConnection())
        {
            conn.DeleteAll<SimpleEntity>();
            conn.BeginTransaction();
            foreach (var e in _simpleEntities) conn.Insert(e);
            conn.Commit();
        }

        using (var conn = CreateMsSqliteConnection())
        {
            using var delCmd = conn.CreateCommand();
            delCmd.CommandText = "DELETE FROM \"SimpleEntity\"";
            delCmd.ExecuteNonQuery();
            using var tx = conn.BeginTransaction();
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"INSERT INTO ""SimpleEntity"" (""Id"", ""Name"", ""Age"", ""Score"", ""IsActive"") VALUES (@id, @name, @age, @score, @active)";
            var idParam = cmd.CreateParameter();
            idParam.ParameterName = "@id";
            var nameParam = cmd.CreateParameter();
            nameParam.ParameterName = "@name";
            var ageParam = cmd.CreateParameter();
            ageParam.ParameterName = "@age";
            var scoreParam = cmd.CreateParameter();
            scoreParam.ParameterName = "@score";
            var activeParam = cmd.CreateParameter();
            activeParam.ParameterName = "@active";
            cmd.Parameters.Add(idParam);
            cmd.Parameters.Add(nameParam);
            cmd.Parameters.Add(ageParam);
            cmd.Parameters.Add(scoreParam);
            cmd.Parameters.Add(activeParam);

            foreach (var entity in _simpleEntities)
            {
                idParam.Value = entity.Id;
                nameParam.Value = entity.Name;
                ageParam.Value = entity.Age;
                scoreParam.Value = entity.Score;
                activeParam.Value = entity.IsActive ? 1 : 0;
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    [GlobalCleanup]
    public void Cleanup() => CleanupDatabasePaths();

    [Benchmark(Baseline = true)]
    public void NkkinSqlite_Update_Single()
    {
        using var conn = CreateNkkinConnection();
        foreach (var entity in _simpleEntities)
        {
            entity.Score += 1;
            conn.Update(entity);
        }
    }

    [Benchmark]
    public void SqliteNet_Update_Single()
    {
        using var conn = CreateSqliteNetConnection();
        foreach (var entity in _simpleEntities)
        {
            entity.Score += 1;
            conn.Update(entity);
        }
    }

    [Benchmark]
    public void MsSqlite_Update_Single()
    {
        using var conn = CreateMsSqliteConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"UPDATE ""SimpleEntity"" SET ""Score"" = @score WHERE ""Id"" = @id";
        var scoreParam = cmd.CreateParameter();
        scoreParam.ParameterName = "@score";
        var idParam = cmd.CreateParameter();
        idParam.ParameterName = "@id";
        cmd.Parameters.Add(scoreParam);
        cmd.Parameters.Add(idParam);

        foreach (var entity in _simpleEntities)
        {
            idParam.Value = entity.Id;
            scoreParam.Value = entity.Score + 1;
            cmd.ExecuteNonQuery();
        }
    }

    [Benchmark]
    public void NkkinSqlite_Update_Transaction()
    {
        using var conn = CreateNkkinConnection();
        conn.BeginTransaction();
        try
        {
            foreach (var entity in _simpleEntities)
            {
                entity.Score += 1;
                conn.Update(entity);
            }
            conn.Commit();
        }
        catch
        {
            conn.Rollback();
            throw;
        }
    }

    [Benchmark]
    public void SqliteNet_Update_Transaction()
    {
        using var conn = CreateSqliteNetConnection();
        conn.BeginTransaction();
        try
        {
            foreach (var entity in _simpleEntities)
            {
                entity.Score += 1;
                conn.Update(entity);
            }
            conn.Commit();
        }
        catch
        {
            conn.Rollback();
            throw;
        }
    }

    [Benchmark]
    public void MsSqlite_Update_Transaction()
    {
        using var conn = CreateMsSqliteConnection();
        using var tx = conn.BeginTransaction();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = @"UPDATE ""SimpleEntity"" SET ""Score"" = @score WHERE ""Id"" = @id";
        var scoreParam = cmd.CreateParameter();
        scoreParam.ParameterName = "@score";
        var idParam = cmd.CreateParameter();
        idParam.ParameterName = "@id";
        cmd.Parameters.Add(scoreParam);
        cmd.Parameters.Add(idParam);

        foreach (var entity in _simpleEntities)
        {
            idParam.Value = entity.Id;
            scoreParam.Value = entity.Score + 1;
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    [Benchmark]
    public void NkkinSqlite_Update_RawSql()
    {
        using var conn = CreateNkkinConnection();
        conn.Execute("UPDATE SimpleEntity SET Score = Score + 1 WHERE IsActive = 1");
    }

    [Benchmark]
    public void SqliteNet_Update_RawSql()
    {
        using var conn = CreateSqliteNetConnection();
        conn.Execute("UPDATE SimpleEntity SET Score = Score + 1 WHERE IsActive = 1");
    }

    [Benchmark]
    public void MsSqlite_Update_RawSql()
    {
        using var conn = CreateMsSqliteConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE \"SimpleEntity\" SET \"Score\" = \"Score\" + 1 WHERE \"IsActive\" = 1";
        cmd.ExecuteNonQuery();
    }
}

/// <summary>
/// Benchmarks for deletes
/// </summary>
[BenchmarkCategory("Delete")]
public class DeleteBenchmarks : BenchmarkBase
{
    private List<SimpleEntity> _simpleEntities = null!;

    [GlobalSetup]
    public void SetupData()
    {
        SetupDatabasePaths();
        _simpleEntities = GenerateSimpleEntities(200);

        using (var conn = CreateNkkinConnection())
        {
            conn.CreateTable<SimpleEntity>();
            conn.BeginTransaction();
            foreach (var e in _simpleEntities) conn.Insert(e);
            conn.Commit();
        }

        using (var conn = CreateSqliteNetConnection())
        {
            conn.CreateTable<SimpleEntity>();
            conn.BeginTransaction();
            foreach (var e in _simpleEntities) conn.Insert(e);
            conn.Commit();
        }

        using (var conn = CreateMsSqliteConnection())
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                CREATE TABLE IF NOT EXISTS ""SimpleEntity"" (
                    ""Id"" INTEGER PRIMARY KEY AUTOINCREMENT,
                    ""Name"" TEXT NOT NULL,
                    ""Age"" INTEGER NOT NULL,
                    ""Score"" REAL NOT NULL,
                    ""IsActive"" INTEGER NOT NULL
                )";
            cmd.ExecuteNonQuery();

            using var tx = conn.BeginTransaction();
            cmd.Transaction = tx;
            cmd.CommandText = @"INSERT INTO ""SimpleEntity"" (""Id"", ""Name"", ""Age"", ""Score"", ""IsActive"") VALUES (@id, @name, @age, @score, @active)";
            var idParam = cmd.CreateParameter();
            idParam.ParameterName = "@id";
            var nameParam = cmd.CreateParameter();
            nameParam.ParameterName = "@name";
            var ageParam = cmd.CreateParameter();
            ageParam.ParameterName = "@age";
            var scoreParam = cmd.CreateParameter();
            scoreParam.ParameterName = "@score";
            var activeParam = cmd.CreateParameter();
            activeParam.ParameterName = "@active";
            cmd.Parameters.Add(idParam);
            cmd.Parameters.Add(nameParam);
            cmd.Parameters.Add(ageParam);
            cmd.Parameters.Add(scoreParam);
            cmd.Parameters.Add(activeParam);

            foreach (var entity in _simpleEntities)
            {
                idParam.Value = entity.Id;
                nameParam.Value = entity.Name;
                ageParam.Value = entity.Age;
                scoreParam.Value = entity.Score;
                activeParam.Value = entity.IsActive ? 1 : 0;
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    [IterationSetup]
    public void ResetData()
    {
        // Re-insert fresh data for each iteration
        using (var conn = CreateNkkinConnection())
        {
            conn.DeleteAll<SimpleEntity>();
            conn.BeginTransaction();
            foreach (var e in _simpleEntities) conn.Insert(e);
            conn.Commit();
        }

        using (var conn = CreateSqliteNetConnection())
        {
            conn.DeleteAll<SimpleEntity>();
            conn.BeginTransaction();
            foreach (var e in _simpleEntities) conn.Insert(e);
            conn.Commit();
        }

        using (var conn = CreateMsSqliteConnection())
        {
            using var delCmd = conn.CreateCommand();
            delCmd.CommandText = "DELETE FROM \"SimpleEntity\"";
            delCmd.ExecuteNonQuery();
            using var tx = conn.BeginTransaction();
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"INSERT INTO ""SimpleEntity"" (""Id"", ""Name"", ""Age"", ""Score"", ""IsActive"") VALUES (@id, @name, @age, @score, @active)";
            var idParam = cmd.CreateParameter();
            idParam.ParameterName = "@id";
            var nameParam = cmd.CreateParameter();
            nameParam.ParameterName = "@name";
            var ageParam = cmd.CreateParameter();
            ageParam.ParameterName = "@age";
            var scoreParam = cmd.CreateParameter();
            scoreParam.ParameterName = "@score";
            var activeParam = cmd.CreateParameter();
            activeParam.ParameterName = "@active";
            cmd.Parameters.Add(idParam);
            cmd.Parameters.Add(nameParam);
            cmd.Parameters.Add(ageParam);
            cmd.Parameters.Add(scoreParam);
            cmd.Parameters.Add(activeParam);

            foreach (var entity in _simpleEntities)
            {
                idParam.Value = entity.Id;
                nameParam.Value = entity.Name;
                ageParam.Value = entity.Age;
                scoreParam.Value = entity.Score;
                activeParam.Value = entity.IsActive ? 1 : 0;
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    [GlobalCleanup]
    public void Cleanup() => CleanupDatabasePaths();

    [Benchmark(Baseline = true)]
    public void NkkinSqlite_Delete_Single()
    {
        using var conn = CreateNkkinConnection();
        foreach (var entity in _simpleEntities)
        {
            conn.Delete(entity);
        }
    }

    [Benchmark]
    public void SqliteNet_Delete_Single()
    {
        using var conn = CreateSqliteNetConnection();
        foreach (var entity in _simpleEntities)
        {
            conn.Delete(entity);
        }
    }

    [Benchmark]
    public void MsSqlite_Delete_Single()
    {
        using var conn = CreateMsSqliteConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"DELETE FROM ""SimpleEntity"" WHERE ""Id"" = @id";
        var idParam = cmd.CreateParameter();
        idParam.ParameterName = "@id";
        cmd.Parameters.Add(idParam);

        foreach (var entity in _simpleEntities)
        {
            idParam.Value = entity.Id;
            cmd.ExecuteNonQuery();
        }
    }

    [Benchmark]
    public void NkkinSqlite_Delete_Transaction()
    {
        using var conn = CreateNkkinConnection();
        conn.BeginTransaction();
        try
        {
            foreach (var entity in _simpleEntities)
            {
                conn.Delete(entity);
            }
            conn.Commit();
        }
        catch
        {
            conn.Rollback();
            throw;
        }
    }

    [Benchmark]
    public void SqliteNet_Delete_Transaction()
    {
        using var conn = CreateSqliteNetConnection();
        conn.BeginTransaction();
        try
        {
            foreach (var entity in _simpleEntities)
            {
                conn.Delete(entity);
            }
            conn.Commit();
        }
        catch
        {
            conn.Rollback();
            throw;
        }
    }

    [Benchmark]
    public void MsSqlite_Delete_Transaction()
    {
        using var conn = CreateMsSqliteConnection();
        using var tx = conn.BeginTransaction();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = @"DELETE FROM ""SimpleEntity"" WHERE ""Id"" = @id";
        var idParam = cmd.CreateParameter();
        idParam.ParameterName = "@id";
        cmd.Parameters.Add(idParam);

        foreach (var entity in _simpleEntities)
        {
            idParam.Value = entity.Id;
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    [Benchmark]
    public void NkkinSqlite_DeleteAll()
    {
        using var conn = CreateNkkinConnection();
        conn.DeleteAll<SimpleEntity>();
    }

    [Benchmark]
    public void SqliteNet_DeleteAll()
    {
        using var conn = CreateSqliteNetConnection();
        conn.DeleteAll<SimpleEntity>();
    }

    [Benchmark]
    public void MsSqlite_DeleteAll()
    {
        using var conn = CreateMsSqliteConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM \"SimpleEntity\"";
        cmd.ExecuteNonQuery();
    }
}

/// <summary>
/// Benchmarks for complex operations
/// </summary>
[BenchmarkCategory("Complex")]
public class ComplexBenchmarks : BenchmarkBase
{
    private List<OrderEntity> _orders = null!;
    private List<IndexedEntity> _customers = null!;

    [GlobalSetup]
    public void SetupData()
    {
        SetupDatabasePaths();
        _orders = GenerateOrderEntities(5000);
        _customers = GenerateIndexedEntities(1000);

        using (var conn = CreateNkkinConnection())
        {
            conn.CreateTable<OrderEntity>();
            conn.CreateTable<IndexedEntity>();
            conn.BeginTransaction();
            foreach (var e in _customers) conn.Insert(e);
            foreach (var e in _orders) conn.Insert(e);
            conn.Commit();
        }

        using (var conn = CreateSqliteNetConnection())
        {
            conn.CreateTable<OrderEntity>();
            conn.CreateTable<IndexedEntity>();
            conn.BeginTransaction();
            foreach (var e in _customers) conn.Insert(e);
            foreach (var e in _orders) conn.Insert(e);
            conn.Commit();
        }
    }

    [GlobalCleanup]
    public void Cleanup() => CleanupDatabasePaths();

    [Benchmark(Baseline = true)]
    public int NkkinSqlite_JoinQuery()
    {
        using var conn = CreateNkkinConnection();
        var query = @"
            SELECT o.*, c.Name as CustomerName, c.Email as CustomerEmail
            FROM OrderEntity o
            INNER JOIN IndexedEntity c ON o.CustomerId = c.Id
            WHERE o.Status = ? AND c.IsActive = 1";
        return conn.Query<OrderEntity>(query, (int)OrderStatus.Shipped).Count;
    }

    [Benchmark]
    public int SqliteNet_JoinQuery()
    {
        using var conn = CreateSqliteNetConnection();
        var query = @"
            SELECT o.*, c.Name as CustomerName, c.Email as CustomerEmail
            FROM OrderEntity o
            INNER JOIN IndexedEntity c ON o.CustomerId = c.Id
            WHERE o.Status = ? AND c.IsActive = 1";
        return conn.Query<OrderEntity>(query, (int)OrderStatus.Shipped).Count;
    }

    [Benchmark]
    public List<OrderEntity> NkkinSqlite_ComplexWhere()
    {
        using var conn = CreateNkkinConnection();
        return conn.Table<OrderEntity>()
            .Where(o => o.Status == OrderStatus.Shipped || o.Status == OrderStatus.Delivered)
            .Where(o => o.Quantity > 5)
            .Where(o => o.UnitPrice > 100)
            .OrderByDescending(o => o.OrderDate)
            .Take(100)
            .ToList();
    }

    [Benchmark]
    public List<OrderEntity> SqliteNet_ComplexWhere()
    {
        using var conn = CreateSqliteNetConnection();
        return conn.Table<OrderEntity>()
            .Where(o => o.Status == OrderStatus.Shipped || o.Status == OrderStatus.Delivered)
            .Where(o => o.Quantity > 5)
            .Where(o => o.UnitPrice > 100)
            .OrderByDescending(o => o.OrderDate)
            .Take(100)
            .ToList();
    }

    [Benchmark]
    public void NkkinSqlite_BulkInsert_WithIndex()
    {
        using var conn = CreateNkkinConnection();
        conn.Execute("DROP TABLE IF EXISTS \"IndexedEntity\"");
        conn.CreateTable<IndexedEntity>();
        var newCustomers = GenerateIndexedEntities(1000);
        conn.BeginTransaction();
        try
        {
            foreach (var c in newCustomers)
            {
                conn.Insert(c);
            }
            conn.Commit();
        }
        catch
        {
            conn.Rollback();
            throw;
        }
    }

    [Benchmark]
    public void SqliteNet_BulkInsert_WithIndex()
    {
        using var conn = CreateSqliteNetConnection();
        conn.Execute("DROP TABLE IF EXISTS \"IndexedEntity\"");
        conn.CreateTable<IndexedEntity>();
        var newCustomers = GenerateIndexedEntities(1000);
        conn.BeginTransaction();
        try
        {
            foreach (var c in newCustomers)
            {
                conn.Insert(c);
            }
            conn.Commit();
        }
        catch
        {
            conn.Rollback();
            throw;
        }
    }

    [Benchmark]
    public void MsSqlite_BulkInsert_WithIndex()
    {
        using var conn = CreateMsSqliteConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DROP TABLE IF EXISTS \"IndexedEntity\"; CREATE TABLE \"IndexedEntity\" (\"Id\" INTEGER PRIMARY KEY AUTOINCREMENT, \"Email\" TEXT NOT NULL UNIQUE, \"Name\" TEXT NOT NULL, \"Title\" TEXT NOT NULL, \"RequiredField\" TEXT NOT NULL, \"Age\" INTEGER NOT NULL, \"IsActive\" INTEGER NOT NULL, \"CreatedAt\" INTEGER NOT NULL); CREATE INDEX \"idx_name\" ON \"IndexedEntity\" (\"Name\")";
        cmd.ExecuteNonQuery();

        var newCustomers = GenerateIndexedEntities(1000);
        using var tx = conn.BeginTransaction();
        cmd.Transaction = tx;
        cmd.CommandText = @"INSERT INTO ""IndexedEntity"" (""Email"", ""Name"", ""Title"", ""RequiredField"", ""Age"", ""IsActive"", ""CreatedAt"") VALUES (@email, @name, @title, @req, @age, @active, @created)";
        var emailParam = cmd.CreateParameter();
        emailParam.ParameterName = "@email";
        var nameParam = cmd.CreateParameter();
        nameParam.ParameterName = "@name";
        var titleParam = cmd.CreateParameter();
        titleParam.ParameterName = "@title";
        var reqParam = cmd.CreateParameter();
        reqParam.ParameterName = "@req";
        var ageParam = cmd.CreateParameter();
        ageParam.ParameterName = "@age";
        var activeParam = cmd.CreateParameter();
        activeParam.ParameterName = "@active";
        var createdParam = cmd.CreateParameter();
        createdParam.ParameterName = "@created";
        cmd.Parameters.Add(emailParam);
        cmd.Parameters.Add(nameParam);
        cmd.Parameters.Add(titleParam);
        cmd.Parameters.Add(reqParam);
        cmd.Parameters.Add(ageParam);
        cmd.Parameters.Add(activeParam);
        cmd.Parameters.Add(createdParam);

        foreach (var c in newCustomers)
        {
            emailParam.Value = c.Email;
            nameParam.Value = c.Name;
            titleParam.Value = c.Title;
            reqParam.Value = c.RequiredField;
            ageParam.Value = c.Age;
            activeParam.Value = c.IsActive ? 1 : 0;
            createdParam.Value = c.CreatedAt.Ticks;
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }
}

/// <summary>
/// Benchmarks for async operations (NkkinSqlite.Async vs sqlite-net SQLiteAsyncConnection)
/// </summary>
[BenchmarkCategory("Async")]
public class AsyncBenchmarks : BenchmarkBase
{
    private List<SimpleEntity> _prepopulatedEntities = null!;

    // The read benchmarks share one open connection per library. sqlite-net's SQLiteAsyncConnection
    // silently reuses a cached connection, so opening a new NkkinSqlite connection on every call
    // would measure file-open cost against a warm connection rather than the read itself.
    private NkkinSqlite.SQLiteAsyncConnection _nkkinAsync = null!;
    private SQLite.SQLiteAsyncConnection _sqliteNetAsync = null!;

    [GlobalSetup]
    public void SetupData()
    {
        SetupDatabasePaths();
        _prepopulatedEntities = GenerateSimpleEntities(200);

        // Pre-populate databases for query benchmarks
        using (var conn = CreateNkkinConnection())
        {
            conn.CreateTable<SimpleEntity>();
            conn.BeginTransaction();
            foreach (var e in _prepopulatedEntities) conn.Insert(e);
            conn.Commit();
        }

        using (var conn = CreateSqliteNetConnection())
        {
            conn.CreateTable<SimpleEntity>();
            conn.BeginTransaction();
            foreach (var e in _prepopulatedEntities) conn.Insert(e);
            conn.Commit();
        }

        _nkkinAsync = new NkkinSqlite.SQLiteAsyncConnection(_dbPath);
        _sqliteNetAsync = new SQLite.SQLiteAsyncConnection(_sqliteNetDbPath);
    }

    [GlobalCleanup]
    public async Task Cleanup()
    {
        await _nkkinAsync.DisposeAsync();
        await _sqliteNetAsync.CloseAsync();
        CleanupDatabasePaths();
    }

    // Helper to generate entities without explicit IDs (for inserts)
    private static List<SimpleEntity> GenerateEntitiesForInsert(int count)
    {
        var random = new Random(42);
        var entities = new List<SimpleEntity>(count);
        for (int i = 0; i < count; i++)
        {
            entities.Add(new SimpleEntity
            {
                // Id = 0 (default) - let SQLite auto-assign
                Name = $"Entity {i}",
                Age = random.Next(18, 80),
                Score = random.NextDouble() * 100,
                IsActive = random.Next(2) == 0
            });
        }
        return entities;
    }

    [Benchmark(Baseline = true)]
    public async Task NkkinSqlite_Async_Insert()
    {
        var entities = GenerateEntitiesForInsert(200);
        await using var conn = new NkkinSqlite.SQLiteAsyncConnection(_dbPath);
        await conn.ExecuteAsync("DROP TABLE IF EXISTS \"SimpleEntity\"");
        await conn.CreateTableAsync<SimpleEntity>();
        foreach (var entity in entities)
        {
            await conn.InsertAsync(entity);
        }
    }

    [Benchmark]
    public async Task SqliteNet_Async_Insert()
    {
        var entities = GenerateEntitiesForInsert(200);
        var conn = new SQLite.SQLiteAsyncConnection(_sqliteNetDbPath);
        await conn.ExecuteAsync("DROP TABLE IF EXISTS \"SimpleEntity\"");
        await conn.CreateTableAsync<SimpleEntity>();
        foreach (var entity in entities)
        {
            await conn.InsertAsync(entity);
        }
    }

    [Benchmark]
    public async Task NkkinSqlite_Async_Insert_Transaction()
    {
        var entities = GenerateEntitiesForInsert(200);
        await using var conn = new NkkinSqlite.SQLiteAsyncConnection(_dbPath);
        await conn.ExecuteAsync("DROP TABLE IF EXISTS \"SimpleEntity\"");
        await conn.CreateTableAsync<SimpleEntity>();
        await conn.RunInTransactionAsync(async () =>
        {
            foreach (var entity in entities)
            {
                await conn.InsertAsync(entity);
            }
        });
    }

    [Benchmark]
    public async Task SqliteNet_Async_Insert_Transaction()
    {
        var entities = GenerateEntitiesForInsert(200);
        var conn = new SQLite.SQLiteAsyncConnection(_sqliteNetDbPath);
        await conn.ExecuteAsync("DROP TABLE IF EXISTS \"SimpleEntity\"");
        await conn.CreateTableAsync<SimpleEntity>();
        // sqlite-net runs this callback synchronously on its locked connection: insert through it directly.
        // (An async lambda here becomes async void and races the transaction.)
        await conn.RunInTransactionAsync(c =>
        {
            foreach (var entity in entities)
            {
                c.Insert(entity);
            }
        });
    }

    [Benchmark]
    public async Task<List<SimpleEntity>> NkkinSqlite_Async_Query()
    {
        var query = _nkkinAsync.DeferredQueryAsync<SimpleEntity>("SELECT * FROM SimpleEntity WHERE IsActive = 1");
        return await LinqAsync.ToListAsync(query);
    }

    [Benchmark]
    public async Task<List<SimpleEntity>> SqliteNet_Async_Query()
    {
        return await _sqliteNetAsync.Table<SimpleEntity>().Where(e => e.IsActive).ToListAsync();
    }

    [Benchmark]
    public async Task<SimpleEntity?> NkkinSqlite_Async_FindByPk()
    {
        return await _nkkinAsync.FindAsync<SimpleEntity>(100);
    }

    [Benchmark]
    public async Task<SimpleEntity?> SqliteNet_Async_FindByPk()
    {
        return await _sqliteNetAsync.FindAsync<SimpleEntity>(100);
    }
}

/// <summary>
/// Memory allocation benchmarks
/// </summary>
[BenchmarkCategory("Memory")]
[MemoryDiagnoser]
public class MemoryBenchmarks : BenchmarkBase
{
    private List<SimpleEntity> _simpleEntities = null!;

    [GlobalSetup]
    public void SetupData()
    {
        SetupDatabasePaths();
        _simpleEntities = GenerateSimpleEntities(2000);

        using (var conn = CreateNkkinConnection())
        {
            conn.CreateTable<SimpleEntity>();
            conn.BeginTransaction();
            foreach (var e in _simpleEntities) conn.Insert(e);
            conn.Commit();
        }

        using (var conn = CreateSqliteNetConnection())
        {
            conn.CreateTable<SimpleEntity>();
            conn.BeginTransaction();
            foreach (var e in _simpleEntities) conn.Insert(e);
            conn.Commit();
        }
    }

    [GlobalCleanup]
    public void Cleanup() => CleanupDatabasePaths();

    [Benchmark(Baseline = true)]
    public List<SimpleEntity> NkkinSqlite_Memory_SelectAll()
    {
        using var conn = CreateNkkinConnection();
        return conn.Table<SimpleEntity>().ToList();
    }

    [Benchmark]
    public List<SimpleEntity> SqliteNet_Memory_SelectAll()
    {
        using var conn = CreateSqliteNetConnection();
        return conn.Table<SimpleEntity>().ToList();
    }

    [Benchmark]
    public List<SimpleEntity> NkkinSqlite_Memory_RawQuery()
    {
        using var conn = CreateNkkinConnection();
        return conn.Query<SimpleEntity>("SELECT * FROM SimpleEntity WHERE IsActive = 1");
    }

    [Benchmark]
    public List<SimpleEntity> SqliteNet_Memory_RawQuery()
    {
        using var conn = CreateSqliteNetConnection();
        return conn.Query<SimpleEntity>("SELECT * FROM SimpleEntity WHERE IsActive = 1");
    }

    [Benchmark]
    public void NkkinSqlite_Memory_InsertTransaction()
    {
        using var conn = CreateNkkinConnection();
        conn.Execute("DROP TABLE IF EXISTS \"SimpleEntity\"");
        conn.CreateTable<SimpleEntity>();
        var entities = GenerateSimpleEntities(1000);
        conn.BeginTransaction();
        foreach (var e in entities) conn.Insert(e);
        conn.Commit();
    }

    [Benchmark]
    public void SqliteNet_Memory_InsertTransaction()
    {
        using var conn = CreateSqliteNetConnection();
        conn.Execute("DROP TABLE IF EXISTS \"SimpleEntity\"");
        conn.CreateTable<SimpleEntity>();
        var entities = GenerateSimpleEntities(1000);
        conn.BeginTransaction();
        foreach (var e in entities) conn.Insert(e);
        conn.Commit();
    }
}

/// <summary>
/// Benchmark for source generator vs reflection mapping
/// </summary>
[BenchmarkCategory("SourceGen")]
public class SourceGeneratorBenchmarks : BenchmarkBase
{
    [GlobalSetup]
    public void SetupData()
    {
        SetupDatabasePaths();
    }

    [GlobalCleanup]
    public void Cleanup() => CleanupDatabasePaths();

    [Benchmark(Baseline = true)]
    public void NkkinSqlite_ReflectionMapping()
    {
        using var conn = CreateNkkinConnection();
        conn.Execute("DROP TABLE IF EXISTS \"IndexedEntity\"");
        conn.CreateTable<IndexedEntity>();
        var entities = GenerateIndexedEntities(1000);
        conn.BeginTransaction();
        foreach (var e in entities) conn.Insert(e);
        conn.Commit();
    }

    [Benchmark]
    public void NkkinSqlite_SourceGenMapping()
    {
        // This would use the [GenerateTableMapping] attribute
        // For now, it's the same as reflection since we don't have the attribute applied
        using var conn = CreateNkkinConnection();
        conn.Execute("DROP TABLE IF EXISTS \"IndexedEntity\"");
        conn.CreateTable<IndexedEntity>();
        var entities = GenerateIndexedEntities(1000);
        conn.BeginTransaction();
        foreach (var e in entities) conn.Insert(e);
        conn.Commit();
    }
}

/// <summary>
/// Main entry point for running benchmarks
/// </summary>
public class Program
{
    public static void Main(string[] args)
    {
        var config = new BenchmarkConfig();
        var summary = BenchmarkRunner.Run(typeof(Program).Assembly, config);
    }
}