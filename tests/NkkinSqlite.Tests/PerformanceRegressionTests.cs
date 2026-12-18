using NUnit.Framework;

namespace NkkinSqlite.Tests;

/// <summary>
/// Guards the behaviour of the performance work: the per-connection statement cache, the cached row
/// materializers, and the pointer-based native fast path must be invisible to callers.
/// </summary>
[TestFixture]
public class PerformanceRegressionTests
{
    public class Item
    {
        [PrimaryKey]
        public int Id { get; set; }
        public string? Name { get; set; }
        public int? Maybe { get; set; }
        public int Initialized { get; set; } = 7;
        public Color Shade { get; set; }
        public DateTime When { get; set; }
        public string? Extra { get; set; }
    }

    public enum Color { Red = 1, Green = 2 }

    private static SQLiteConnection Open()
    {
        var db = new SQLiteConnection(":memory:");
        db.Execute("CREATE TABLE Item(Id INTEGER PRIMARY KEY, Name TEXT, Maybe INTEGER, Initialized INTEGER, Shade INTEGER, \"When\" INTEGER)");
        return db;
    }

    [Test]
    public void RepeatedQueries_ReturnFreshResults()
    {
        using var db = Open();
        for (var i = 1; i <= 50; i++)
        {
            db.Execute("INSERT INTO Item(Id, Name) VALUES (?, ?)", i, "n" + i);
            Assert.That(db.ExecuteScalar<int>("SELECT COUNT(*) FROM Item"), Is.EqualTo(i));
            Assert.That(db.Get<Item>(i).Name, Is.EqualTo("n" + i));
        }
    }

    [Test]
    public void NullColumns_LeaveMemberInitializersUntouched()
    {
        using var db = Open();
        db.Execute("INSERT INTO Item(Id, Name, Maybe, Initialized) VALUES (1, NULL, NULL, NULL)");
        db.Execute("INSERT INTO Item(Id, Name, Maybe, Initialized) VALUES (2, '', 0, 0)");

        var rows = db.Query<Item>("SELECT * FROM Item ORDER BY Id");
        Assert.That(rows[0].Name, Is.Null);
        Assert.That(rows[0].Maybe, Is.Null);
        Assert.That(rows[0].Initialized, Is.EqualTo(7), "NULL must not overwrite the initializer");
        Assert.That(rows[1].Name, Is.EqualTo(string.Empty));
        Assert.That(rows[1].Maybe, Is.EqualTo(0), "zero must be distinguished from NULL");
        Assert.That(rows[1].Initialized, Is.EqualTo(0));
    }

    [Test]
    public void EnumColumns_ReadIntegerAndText()
    {
        using var db = Open();
        db.Execute("INSERT INTO Item(Id, Shade) VALUES (1, 2)");
        db.Execute("INSERT INTO Item(Id, Shade) VALUES (2, 'red')");
        var rows = db.Query<Item>("SELECT Id, Shade FROM Item ORDER BY Id");
        Assert.That(rows[0].Shade, Is.EqualTo(Color.Green));
        Assert.That(rows[1].Shade, Is.EqualTo(Color.Red));
    }

    [Test]
    public void SchemaChange_InvalidatesCachedResultLayout()
    {
        using var db = Open();
        db.Execute("INSERT INTO Item(Id, Name) VALUES (1, 'a')");
        Assert.That(db.Query<Item>("SELECT * FROM Item")[0].Extra, Is.Null);

        db.Execute("ALTER TABLE Item ADD COLUMN Extra TEXT");
        db.Execute("UPDATE Item SET Extra = 'x'");

        Assert.That(db.Query<Item>("SELECT * FROM Item")[0].Extra, Is.EqualTo("x"));
    }

    [Test]
    public void ReentrantUseOfSameSql_DuringDeferredQuery()
    {
        using var db = Open();
        for (var i = 1; i <= 5; i++)
            db.Execute("INSERT INTO Item(Id, Name) VALUES (?, ?)", i, "n" + i);

        const string sql = "SELECT * FROM Item ORDER BY Id";
        var outer = 0;
        foreach (var item in db.DeferredQuery<Item>(sql))
        {
            outer++;
            Assert.That(db.Query<Item>(sql), Has.Count.EqualTo(5));
            Assert.That(db.ExecuteScalar<string>("SELECT Name FROM Item WHERE Id = ?", item.Id), Is.EqualTo(item.Name));
        }
        Assert.That(outer, Is.EqualTo(5));
    }

    [Test]
    public void PartiallyReadStatements_DoNotHoldReadLocks()
    {
        var path = Path.Combine(Path.GetTempPath(), $"nkkin-lock-{Guid.NewGuid():N}.db");
        try
        {
            using (var reader = new SQLiteConnection(path))
            using (var writer = new SQLiteConnection(path))
            {
                reader.Execute("CREATE TABLE T(Id INTEGER PRIMARY KEY)");
                reader.Execute("INSERT INTO T VALUES (1), (2), (3)");

                // Reads only the first of three rows; the cached statement must be reset afterwards.
                Assert.That(reader.ExecuteScalar<int>("SELECT Id FROM T ORDER BY Id"), Is.EqualTo(1));
                _ = reader.Find<TRow>(2);

                writer.BusyTimeout = TimeSpan.Zero;
                Assert.DoesNotThrow(() => writer.Execute("INSERT INTO T VALUES (4)"));
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Table("T")]
    public class TRow
    {
        [PrimaryKey]
        public int Id { get; set; }
    }

    [Test]
    public void ScalarDateTime_UsesTheExecutingConnectionsSettings()
    {
        var text = new SQLiteConnectionString(":memory:", SQLiteOpenFlags.ReadWrite | SQLiteOpenFlags.Create, storeDateTimeAsTicks: false);
        using var textDb = new SQLiteConnection(text);
        using var ticksDb = new SQLiteConnection(":memory:"); // opened last: previously became the ambient connection

        var expected = new DateTime(2024, 5, 6, 7, 8, 9, 123);
        var stored = textDb.ExecuteScalar<string>("SELECT ?", expected);
        Assert.That(textDb.ExecuteScalar<DateTime>("SELECT ?", stored), Is.EqualTo(expected));
        Assert.That(ticksDb.ExecuteScalar<DateTime>("SELECT ?", expected), Is.EqualTo(expected));
    }

    [Test]
    public void StatementCacheCanBeDisabledAndCleared()
    {
        using var db = Open();
        db.StatementCacheSize = 0;
        db.Execute("INSERT INTO Item(Id, Name) VALUES (1, 'a')");
        Assert.That(db.Get<Item>(1).Name, Is.EqualTo("a"));

        db.StatementCacheSize = 2;
        for (var i = 0; i < 10; i++)
            Assert.That(db.ExecuteScalar<int>($"SELECT {i}"), Is.EqualTo(i)); // forces LRU eviction
        db.ClearStatementCache();
        Assert.That(db.ExecuteScalar<int>("SELECT 42"), Is.EqualTo(42));
        Assert.Throws<ArgumentOutOfRangeException>(() => db.StatementCacheSize = -1);
    }

    [Test]
    public void NonGenericQuery_CreatesInstancesOfTheMappedType()
    {
        using var db = Open();
        db.Execute("INSERT INTO Item(Id, Name) VALUES (1, 'a')");
        var mapping = db.GetMapping<Item>();

        var rows = db.Query(mapping, "SELECT * FROM Item");
        Assert.That(rows.Single(), Is.InstanceOf<Item>());
        Assert.That(((Item)rows[0]).Name, Is.EqualTo("a"));
        Assert.That(db.Find(1, mapping), Is.InstanceOf<Item>());
    }

    [Test]
    public void ValueTupleResults_AreFilledByPosition()
    {
        using var db = Open();
        db.Execute("INSERT INTO Item(Id, Name) VALUES (5, 'five')");
        var row = db.Query<(int Id, string Name)>("SELECT Id, Name FROM Item").Single();
        Assert.That(row.Id, Is.EqualTo(5));
        Assert.That(row.Name, Is.EqualTo("five"));
    }

    [Test]
    public void StepErrors_AreReportedFromQueries()
    {
        using var db = Open();
        db.Execute("CREATE TABLE U(Id INTEGER PRIMARY KEY, V TEXT NOT NULL)");
        var ex = Assert.Throws<NotNullConstraintViolationException>(() => db.Query<Item>("INSERT INTO U(V) VALUES (NULL) RETURNING Id"));
        Assert.That(ex!.Result, Is.EqualTo(Result.Constraint));
    }

    [Test]
    public void BindsAllSupportedParameterTypes()
    {
        using var db = new SQLiteConnection(":memory:");
        var guid = Guid.NewGuid();
        Assert.That(db.ExecuteScalar<string>("SELECT ?", guid), Is.EqualTo(guid.ToString()));
        Assert.That(db.ExecuteScalar<string>("SELECT ?", "héllo wörld ✓"), Is.EqualTo("héllo wörld ✓"));
        Assert.That(db.ExecuteScalar<string>("SELECT ?", ""), Is.EqualTo(""));
        Assert.That(db.ExecuteScalar<string>("SELECT ?", new string('x', 5000)), Has.Length.EqualTo(5000));
        Assert.That(db.ExecuteScalar<long>("SELECT ?", long.MaxValue), Is.EqualTo(long.MaxValue));
        Assert.That(db.ExecuteScalar<double>("SELECT ?", 1.5m), Is.EqualTo(1.5));
        Assert.That(db.ExecuteScalar<bool>("SELECT ?", true), Is.True);
        Assert.That(db.ExecuteScalar<int?>("SELECT ?", (object?)null), Is.Null);
        Assert.That(db.ExecuteScalar<byte[]>("SELECT ?", new byte[] { 1, 2, 3 }), Is.EqualTo(new byte[] { 1, 2, 3 }));
        Assert.That(db.ExecuteScalar<int>("SELECT length(?)", Array.Empty<byte>()), Is.EqualTo(0));
        Assert.That(db.ExecuteScalar<long>("SELECT ?", TimeSpan.FromSeconds(1)), Is.EqualTo(TimeSpan.TicksPerSecond));

        var named = db.CreateCommand("SELECT $a || $b", new Dictionary<string, object?> { ["$a"] = "x", ["$b"] = 5 });
        Assert.That(named.ExecuteScalar<string>(), Is.EqualTo("x5"));
    }
}
