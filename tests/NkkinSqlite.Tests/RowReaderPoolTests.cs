using NUnit.Framework;

namespace NkkinSqlite.Tests;

/// <summary>Row-reader mapping, prepared queries and the WAL read pool.</summary>
[TestFixture]
public class RowReaderPoolTests
{
    public class Person
    {
        [PrimaryKey]
        public int Id { get; set; }
        public string? Name { get; set; }
        public int Age { get; set; }
        public DateTime Born { get; set; }
        public byte[]? Photo { get; set; }
    }

    private readonly record struct PersonDto(int Id, string? Name, int Age);

    private static SQLiteConnection Open(string path = ":memory:")
    {
        var db = new SQLiteConnection(path);
        db.CreateTable<Person>();
        db.InsertAll(Enumerable.Range(1, 20).Select(i => new Person
        {
            Id = i, Name = i == 7 ? null : "p" + i, Age = 20 + i, Born = new DateTime(1990, 1, 1).AddDays(i), Photo = i == 1 ? [1, 2, 3] : null,
        }));
        return db;
    }

    private static string TempDb() => Path.Combine(Path.GetTempPath(), $"nkkin-pool-{Guid.NewGuid():N}.db");

    private static void Delete(string path)
    {
        foreach (var f in new[] { path, path + "-wal", path + "-shm" })
            if (File.Exists(f)) File.Delete(f);
    }

    // ------------------------------------------------------------------ SQLiteRow

    [Test]
    public void RowReader_TypedGetters()
    {
        using var db = Open();
        var rows = db.Query("SELECT Id, Name, Age, Born, Photo FROM Person WHERE Age > ? ORDER BY Id",
            static r => (Dto: new PersonDto(r.GetInt32(0), r.GetString(1), r.GetInt32(2)), Born: r.GetDateTime(3),
                         NameIsNull: r.IsNull(1), Photo: r.GetBytes(4), Count: r.ColumnCount, Ordinal: r.GetOrdinal("age")), 25);

        Assert.That(rows, Has.Count.EqualTo(15));
        Assert.That(rows[0].Dto, Is.EqualTo(new PersonDto(6, "p6", 26)));
        Assert.That(rows[1].NameIsNull, Is.True);
        Assert.That(rows[1].Dto.Name, Is.Null);
        Assert.That(rows[0].Born, Is.EqualTo(new DateTime(1990, 1, 7)));
        Assert.That(rows[0].Photo, Is.Null);
        Assert.That(rows[0].Count, Is.EqualTo(5));
        Assert.That(rows[0].Ordinal, Is.EqualTo(2));

        var photo = db.Query("SELECT Photo, Name FROM Person WHERE Id = 1", static r => (r.GetBlob(0).ToArray(), r.GetUtf8(1).Length, r.Get<int?>(0) is not null));
        Assert.That(photo.Single().Item1, Is.EqualTo(new byte[] { 1, 2, 3 }));
        Assert.That(photo.Single().Item2, Is.EqualTo(2));
    }

    [Test]
    public void RowReader_GenericGetAndInterpolated()
    {
        using var db = Open();
        var min = 38;
        var rows = db.QuerySql($"SELECT Name, Age FROM Person WHERE Age >= {min} ORDER BY Age", static r => (r.Get<string>(0), r.Get<long>(1), r.Get<double?>(1)));
        Assert.That(rows.Select(r => r.Item2), Is.EqualTo(new long[] { 38, 39, 40 }));
        Assert.That(rows[0].Item3, Is.EqualTo(38.0));
    }

    [Test]
    public async Task RowReader_Async()
    {
        await using var adb = new SQLiteAsyncConnection(":memory:");
        await adb.ExecuteAsync("CREATE TABLE T(x INTEGER)");
        await adb.ExecuteAsync("INSERT INTO T VALUES (1), (2), (3)");
        var xs = await adb.QueryAsync("SELECT x FROM T WHERE x > ?", static r => r.GetInt32(0), default, 1);
        Assert.That(xs, Is.EqualTo(new[] { 2, 3 }));
    }

    // ------------------------------------------------------------------ prepared queries

    [Test]
    public void PreparedQuery_ReusesStatementWithTypedBinding()
    {
        using var db = Open();
        using var byId = db.Prepare("SELECT Name FROM Person WHERE Id = ?");
        Assert.That(byId.ParameterCount, Is.EqualTo(1));
        for (var i = 1; i <= 20; i++)
            Assert.That(byId.Bind(1, i).ExecuteScalar<string>(), Is.EqualTo(i == 7 ? null : "p" + i));

        Assert.That(byId.ExecuteScalar<string>(3), Is.EqualTo("p3"));
        Assert.That(byId.ExecuteScalar<string>(), Is.Null, "bindings are cleared after each execution");

        using var named = db.Prepare("SELECT * FROM Person WHERE Age BETWEEN :lo AND :hi ORDER BY Id");
        var people = named.Bind(":lo", 30).Bind(":hi", 32).Query<Person>();
        Assert.That(people.Select(p => p.Id), Is.EqualTo(new[] { 10, 11, 12 }));
        Assert.That(named.Bind(":lo", 40).Bind(":hi", 99).FirstOrDefault<Person>()!.Id, Is.EqualTo(20));
        Assert.That(named.Bind(":lo", 21).Bind(":hi", 22).Query(static r => r.GetInt32(0)), Is.EqualTo(new[] { 1, 2 }));
        Assert.Throws<ArgumentException>(() => named.Bind(":nope", 1));

        using var update = db.Prepare("UPDATE Person SET Age = Age + ? WHERE Id = ?");
        Assert.That(update.Bind(1, 100).Bind(2, 5L).Execute(), Is.EqualTo(1));
        Assert.That(db.Get<Person>(5).Age, Is.EqualTo(125));
    }

    [Test]
    public void PreparedQuery_DirectTextBindingDoesNotLeakIntoNextExecution()
    {
        using var db = Open();
        using var query = db.Prepare("SELECT COALESCE(?, 'none') || ':' || COALESCE(?, 'none')");
        Assert.That(query.Bind(1, "first").Bind(2, "second").ExecuteScalar<string>(), Is.EqualTo("first:second"));
        Assert.That(query.Bind(2, "new").ExecuteScalar<string>(), Is.EqualTo("none:new"));
        Assert.That(query.Bind(1, (string?)null).ExecuteScalar<string>(), Is.EqualTo("none:none"));
        Assert.That(query.ExecuteScalar<string>(), Is.EqualTo("none:none"));
    }

    [Test]
    public void PreparedQuery_DirectScalarsAboveMaskWidthAreCleared()
    {
        using var db = Open();
        using var query = db.Prepare("SELECT COALESCE(?65, -1)");
        Assert.That(query.Bind(65, 11).ExecuteScalar<long>(), Is.EqualTo(11));
        Assert.That(query.ExecuteScalar<long>(), Is.EqualTo(-1));
        Assert.That(query.Bind(65, 4_000_000_000L).ExecuteScalar<long>(), Is.EqualTo(4_000_000_000L));
        Assert.That(query.ExecuteScalar<long>(), Is.EqualTo(-1));
        Assert.That(query.Bind(65, 2.5).ExecuteScalar<double>(), Is.EqualTo(2.5));
        Assert.That(query.ExecuteScalar<double>(), Is.EqualTo(-1));
    }

    [Test]
    public void PreparedQuery_MixedGenericDirectAndArgumentBindingsAreCleared()
    {
        using var db = Open();
        using var query = db.Prepare("SELECT COALESCE(:a, 'x') || COALESCE(:b, 'y') || COALESCE(:c, 'z')");
        Assert.That(query.Bind(":a", "A").Bind(2, "B").Bind(3, 3).ExecuteScalar<string>(), Is.EqualTo("AB3"));
        Assert.That(query.Bind(1, "C").ExecuteScalar<string>(), Is.EqualTo("Cyz"));
        Assert.That(query.ExecuteScalar<string>("D", "E"), Is.EqualTo("DEz"));
        Assert.That(query.ExecuteScalar<string>(), Is.EqualTo("xyz"));
    }

    [Test]
    public void PreparedQuery_DisposeAndConnectionClose()
    {
        var db = Open();
        var q = db.Prepare("SELECT COUNT(*) FROM Person");
        Assert.That(q.ExecuteScalar<int>(), Is.EqualTo(20));
        q.Dispose();
        Assert.Throws<ObjectDisposedException>(() => q.ExecuteScalar<int>());

        var leaked = db.Prepare("SELECT 1");
        Assert.That(leaked.ExecuteScalar<int>(), Is.EqualTo(1));
        Assert.DoesNotThrow(() => db.Dispose(), "undisposed prepared queries are finalized on close");
    }

    [Test]
    public void PreparedQuery_ErrorsSurfaceAndStatementStaysUsable()
    {
        using var db = Open();
        using var insert = db.Prepare("INSERT INTO Person(Id, Name, Age, Born) VALUES (?, ?, ?, 0)");
        Assert.Throws<SQLiteException>(() => insert.Execute(1, "dup", 1));
        Assert.That(insert.Execute(100, "new", 1), Is.EqualTo(1));
    }

    // ------------------------------------------------------------------ read pool

    [Test]
    public async Task ReadPool_ServesConcurrentReadsAlongsideWrites()
    {
        var path = TempDb();
        try
        {
            Open(path).Dispose();
            await using var adb = new SQLiteAsyncConnection(path);
            await adb.EnableReadPoolAsync(maxReaders: 3);
            Assert.That(adb.ReadPoolSize, Is.EqualTo(3));
            Assert.That(await adb.ExecuteScalarAsync<string>("PRAGMA journal_mode"), Is.EqualTo("wal"));

            var writer = Task.Run(async () =>
            {
                for (var i = 0; i < 50; i++)
                    await adb.InsertAsync(new Person { Id = 1000 + i, Name = "w" + i, Age = 1 });
            });
            var readers = Enumerable.Range(0, 6).Select(t => Task.Run(async () =>
            {
                var ok = true;
                for (var i = 1; i <= 100; i++)
                {
                    var id = (i % 20) + 1;
                    var p = await adb.FindAsync<Person>(id);
                    var count = await adb.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Person WHERE Id <= ?", 20);
                    var list = await adb.Table<Person>().Where(x => x.Id == id).ToListAsync(adb);
                    ok &= p!.Id == id && count == 20 && list.Single().Id == id;
                }
                return ok;
            })).ToArray();

            await writer;
            Assert.That(await Task.WhenAll(readers), Is.All.True);
            Assert.That(adb.ReadPoolConnectionsOpened, Is.InRange(1, 3));

            // Committed writes are visible to subsequent pooled reads.
            Assert.That(await adb.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Person WHERE Id >= 1000"), Is.EqualTo(50));
        }
        finally
        {
            Delete(path);
        }
    }

    [Test]
    public async Task ReadPool_FallsBackToWriterWhenNeeded()
    {
        var path = TempDb();
        try
        {
            Open(path).Dispose();
            await using var adb = new SQLiteAsyncConnection(path);
            await adb.EnableReadPoolAsync(2);

            // Writes through read-style APIs are detected (sqlite3_stmt_readonly) and run on the writer.
            var id = await adb.ExecuteScalarAsync<int>("INSERT INTO Person(Id, Name, Age, Born) VALUES (500, 'x', 1, 0) RETURNING Id");
            Assert.That(id, Is.EqualTo(500));
            var inserted = await adb.QueryAsync<Person>("INSERT INTO Person(Id, Name, Age, Born) VALUES (501, 'y', 1, 0) RETURNING *");
            Assert.That(inserted.Single().Id, Is.EqualTo(501));

            // TEMP tables exist only on the writer connection.
            await adb.ExecuteAsync("CREATE TEMP TABLE Scratch(v INTEGER)");
            await adb.ExecuteAsync("INSERT INTO Scratch VALUES (42)");
            Assert.That(await adb.ExecuteScalarAsync<int>("SELECT v FROM Scratch"), Is.EqualTo(42));

            // Genuine errors are still reported.
            await Assert.ThrowsAsync<SQLiteException>(async () => await adb.QueryAsync<Person>("SELECT * FROM NoSuchTable"));

            // Inside a writer transaction, reads see uncommitted changes (served by the writer).
            adb.Connection.BeginTransaction();
            adb.Connection.Insert(new Person { Id = 600, Name = "tx", Age = 1 });
            Assert.That(await adb.FindAsync<Person>(600), Is.Not.Null, "uncommitted row visible inside the transaction");
            adb.Connection.Rollback();
            Assert.That(await adb.FindAsync<Person>(600), Is.Null);

            adb.DisableReadPool();
            Assert.That(adb.ReadPoolSize, Is.EqualTo(0));
            Assert.That((await adb.FindAsync<Person>(1))!.Name, Is.EqualTo("p1"));
        }
        finally
        {
            Delete(path);
        }
    }

    [Test]
    public async Task ReadPool_RejectsInMemoryDatabases()
    {
        await using var adb = new SQLiteAsyncConnection(":memory:");
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await adb.EnableReadPoolAsync());
    }
}
