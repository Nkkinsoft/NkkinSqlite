using NUnit.Framework;

namespace NkkinSqlite.Tests;

/// <summary>
/// Tests for the round-2 additions: span-params overloads, interpolated SQL, async fast paths, bulk operations,
/// performance profiles and the identity-slot statement cache.
/// </summary>
[TestFixture]
public class ModernApiTests
{
    public class Person
    {
        [PrimaryKey, AutoIncrement]
        public int Id { get; set; }
        public string? Name { get; set; }
        public int Age { get; set; }
        public double? Score { get; set; }
        public DateTime Born { get; set; }
        public Mood Mood { get; set; }
    }

    public enum Mood { Calm = 1, Happy = 2 }

    private static SQLiteConnection Open()
    {
        var db = new SQLiteConnection(":memory:");
        db.CreateTable<Person>();
        return db;
    }

    private static List<Person> People(int n) =>
        Enumerable.Range(1, n).Select(i => new Person { Name = "p" + i, Age = i, Score = i % 2 == 0 ? i * 1.5 : null, Born = new DateTime(2000, 1, 1).AddDays(i), Mood = (Mood)(1 + (i % 2)) }).ToList();

    // ------------------------------------------------------------------ span params overloads

    [Test]
    public void SpanParamsOverloads_BindLikeTheArrayOverloads()
    {
        using var db = Open();
        Assert.That(db.Execute("INSERT INTO Person(Name, Age) VALUES (?, ?)", "a", 1), Is.EqualTo(1));
        object?[] array = ["b", 2];
        Assert.That(db.Execute("INSERT INTO Person(Name, Age) VALUES (?, ?)", array), Is.EqualTo(1));

        Assert.That(db.ExecuteScalar<int>("SELECT COUNT(*) FROM Person WHERE Age >= ?", 1), Is.EqualTo(2));
        Assert.That(db.Query<Person>("SELECT * FROM Person WHERE Name = ?", "b").Single().Age, Is.EqualTo(2));
        Assert.That(db.QueryScalars<string>("SELECT Name FROM Person ORDER BY Age"), Is.EqualTo(new[] { "a", "b" }));
        Assert.That(db.FindWithQuery<Person>("SELECT * FROM Person WHERE Age = ?", 2)!.Name, Is.EqualTo("b"));
        Assert.That(db.FindWithQuery<Person>("SELECT * FROM Person WHERE Age = ?", 99), Is.Null);
        Assert.That(db.FindWithQuery(db.GetMapping<Person>(), "SELECT * FROM Person WHERE Age = ?", 1), Is.InstanceOf<Person>());
    }

    // ------------------------------------------------------------------ interpolated SQL

    [Test]
    public void InterpolatedSql_BindsValuesAsParameters()
    {
        using var db = Open();
        db.InsertAll(People(10));
        var minAge = 5;
        string pattern = "p%";

        var rows = db.QuerySql<Person>($"SELECT * FROM Person WHERE Age > {minAge} AND Name LIKE {pattern} ORDER BY Age");
        Assert.That(rows.Select(p => p.Age), Is.EqualTo(new[] { 6, 7, 8, 9, 10 }));

        Assert.That(db.ExecuteScalarSql<int>($"SELECT COUNT(*) FROM Person WHERE Age <= {3}"), Is.EqualTo(3));
        Assert.That(db.FindWithQuerySql<Person>($"SELECT * FROM Person WHERE Name = {"p7"}")!.Age, Is.EqualTo(7));
        Assert.That(db.FindWithQuerySql<Person>($"SELECT * FROM Person WHERE Name = {"nobody"}"), Is.Null);
        Assert.That(db.QueryScalarsSql<int>($"SELECT Age FROM Person WHERE Age BETWEEN {2} AND {4} ORDER BY Age"), Is.EqualTo(new[] { 2, 3, 4 }));
        Assert.That(db.ExecuteSql($"UPDATE Person SET Name = {"renamed"} WHERE Age = {1}"), Is.EqualTo(1));
        Assert.That(db.Get<Person>(1).Name, Is.EqualTo("renamed"));
    }

    [Test]
    public void InterpolatedSql_IsInjectionSafe()
    {
        using var db = Open();
        db.Insert(new Person { Name = "alice" });
        var hostile = "x' OR '1'='1";
        Assert.That(db.QuerySql<Person>($"SELECT * FROM Person WHERE Name = {hostile}"), Is.Empty);
        var drop = "'; DROP TABLE Person; --";
        db.ExecuteSql($"INSERT INTO Person(Name, Age) VALUES ({drop}, {0})");
        Assert.That(db.ExecuteScalar<int>("SELECT COUNT(*) FROM Person"), Is.EqualTo(2));
    }

    [Test]
    public void InterpolatedSql_LiteralQuestionMarksDoNotShiftParameters()
    {
        using var db = Open();
        Assert.That(db.ExecuteScalarSql<string>($"SELECT '?' || {"a"} || '?' || {"b"}"), Is.EqualTo("?a?b"));
    }

    [Test]
    public void InterpolatedSql_SupportsAllValueKinds()
    {
        using var db = Open();
        int? none = null;
        long? some = 5;
        var guid = Guid.NewGuid();
        Assert.That(db.ExecuteScalarSql<int?>($"SELECT {none}"), Is.Null);
        Assert.That(db.ExecuteScalarSql<long>($"SELECT {some}"), Is.EqualTo(5));
        Assert.That(db.ExecuteScalarSql<double>($"SELECT {1.25m}"), Is.EqualTo(1.25));
        Assert.That(db.ExecuteScalarSql<bool>($"SELECT {true}"), Is.True);
        Assert.That(db.ExecuteScalarSql<string>($"SELECT {guid}"), Is.EqualTo(guid.ToString()));
        Assert.That(db.ExecuteScalarSql<int>($"SELECT {Mood.Happy}"), Is.EqualTo(2));
        Assert.That(db.ExecuteScalarSql<byte[]>($"SELECT {new byte[] { 9, 8 }}"), Is.EqualTo(new byte[] { 9, 8 }));
        Assert.That(db.ExecuteScalarSql<long>($"SELECT {new DateTime(1234)}"), Is.EqualTo(1234));
        Assert.That(db.ExecuteScalarSql<long>($"SELECT {TimeSpan.FromTicks(77)}"), Is.EqualTo(77));
        Assert.That(db.ExecuteScalarSql<string>($"SELECT {"ünïcødé ✓"}"), Is.EqualTo("ünïcødé ✓"));
    }

    [Test]
    public void InterpolatedSql_TextDateTimesFollowConnectionSettings()
    {
        var cs = new SQLiteConnectionString(":memory:", SQLiteOpenFlags.ReadWrite | SQLiteOpenFlags.Create, storeDateTimeAsTicks: false);
        using var db = new SQLiteConnection(cs);
        var when = new DateTime(2024, 1, 2, 3, 4, 5, 678);
        Assert.That(db.ExecuteScalarSql<string>($"SELECT {when}"), Is.EqualTo(db.ExecuteScalar<string>("SELECT ?", when)));
    }

    [Test]
    public void InterpolatedSql_IdFormatQuotesIdentifiers()
    {
        using var db = Open();
        db.Execute("CREATE TABLE \"we\"\"ird\"(x INTEGER)");
        var table = "we\"ird";
        db.ExecuteSql($"INSERT INTO {table:id}(x) VALUES ({42})");
        Assert.That(db.ExecuteScalarSql<int>($"SELECT x FROM {table:id}"), Is.EqualTo(42));
    }

    [Test]
    public void InterpolatedSql_WorksWithTraceEnabled()
    {
        using var db = Open();
        var log = new List<string>();
        db.Tracer = log.Add;
        db.Trace = true;
        Assert.That(db.ExecuteScalarSql<int>($"SELECT {7} + {8}"), Is.EqualTo(15));
        Assert.That(log, Has.Some.Contains("?1"));
    }

    [Test]
    public void InterpolatedSql_ManyHolesAndLongText()
    {
        using var db = Open();
        var big = new string('z', 3000);
        Assert.That(db.ExecuteScalarSql<int>($"SELECT {1}+{2}+{3}+{4}+{5}+{6}+{7}+{8}+{9}+{10}+{11}+{12}"), Is.EqualTo(78));
        Assert.That(db.ExecuteScalarSql<int>($"SELECT length({big}) /* {big.Length} */"), Is.EqualTo(3000));
    }

    // ------------------------------------------------------------------ bulk

    [Test]
    public void InsertAll_UpdateAll_InsertOrReplaceAll()
    {
        using var db = Open();
        var people = People(100);
        Assert.That(db.InsertAll(people), Is.EqualTo(100));
        Assert.That(people.Select(p => p.Id), Is.EqualTo(Enumerable.Range(1, 100)), "auto-increment keys assigned");

        foreach (var p in people) p.Age += 1000;
        Assert.That(db.UpdateAll(people), Is.EqualTo(100));
        Assert.That(db.ExecuteScalar<int>("SELECT MIN(Age) FROM Person"), Is.EqualTo(1001));

        people[0].Name = "replaced";
        Assert.That(db.InsertOrReplaceAll(people.Take(3)), Is.EqualTo(3));
        Assert.That(db.ExecuteScalar<int>("SELECT COUNT(*) FROM Person"), Is.EqualTo(100));
        Assert.That(db.Get<Person>(1).Name, Is.EqualTo("replaced"));
    }

    [Test]
    public void InsertAll_RollsBackOnFailure()
    {
        using var db = new SQLiteConnection(":memory:");
        db.Execute("CREATE TABLE U(Id INTEGER PRIMARY KEY, Name TEXT NOT NULL)");
        var rows = new[] { new URow { Id = 1, Name = "a" }, new URow { Id = 2, Name = null } };
        Assert.Throws<NotNullConstraintViolationException>(() => db.InsertAll(rows));
        Assert.That(db.ExecuteScalar<int>("SELECT COUNT(*) FROM U"), Is.EqualTo(0));
        Assert.That(db.IsInTransaction, Is.False);
    }

    [Table("U")]
    public class URow
    {
        [PrimaryKey]
        public int Id { get; set; }
        public string? Name { get; set; }
    }

    [Test]
    public void RunInTransaction_OuterBeginCommit_NestedSavepoints_RawBegin()
    {
        using var db = Open();

        // Outer transaction commits; a failing nested block rolls back the whole unit (existing semantics).
        db.RunInTransaction(() =>
        {
            db.Insert(new Person { Name = "outer" });
            Assert.That(db.IsInTransaction, Is.True);
            db.RunInTransaction(() => db.Insert(new Person { Name = "inner" }));
        });
        Assert.That(db.ExecuteScalar<int>("SELECT COUNT(*) FROM Person"), Is.EqualTo(2));
        Assert.That(db.IsInTransaction, Is.False);

        Assert.Throws<InvalidOperationException>(() => db.RunInTransaction(() =>
        {
            db.Insert(new Person { Name = "doomed" });
            throw new InvalidOperationException("boom");
        }));
        Assert.That(db.ExecuteScalar<int>("SELECT COUNT(*) FROM Person"), Is.EqualTo(2));
        Assert.That(db.IsInTransaction, Is.False);

        Assert.That(db.RunInTransaction(() => db.Insert(new Person { Name = "value" })), Is.EqualTo(1));

        // A transaction opened with raw SQL must not trigger "cannot start a transaction within a transaction".
        db.Execute("BEGIN");
        Assert.DoesNotThrow(() => db.InsertAll(People(3)));
        db.Execute("COMMIT");
        Assert.That(db.ExecuteScalar<int>("SELECT COUNT(*) FROM Person"), Is.EqualTo(6));

        // Bulk insert inside an explicit transaction joins it and rolls back with it.
        db.BeginTransaction();
        db.InsertAll(People(5));
        db.Rollback();
        Assert.That(db.ExecuteScalar<int>("SELECT COUNT(*) FROM Person"), Is.EqualTo(6));
    }

    // ------------------------------------------------------------------ async

    [Test]
    public async Task Async_FastPathAndContention_ProduceCorrectResults()
    {
        await using var db = new SQLiteAsyncConnection(":memory:");
        await db.CreateTableAsync<Person>();
        Assert.That(await db.InsertAllAsync(People(50)), Is.EqualTo(50));

        // Many concurrent callers force the awaited (contended) path as well as the synchronous one.
        var tasks = Enumerable.Range(1, 200).Select(async i =>
        {
            await Task.Yield();
            var age = (i % 50) + 1;
            var person = await db.FindWithQueryAsync<Person>("SELECT * FROM Person WHERE Age = ?", default, age);
            var count = await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Person WHERE Age <= ?", age);
            return person!.Age == age && count == age;
        });
        var results = await Task.WhenAll(tasks);
        Assert.That(results, Is.All.True);

        Assert.That(await db.ExecuteSqlAsync($"UPDATE Person SET Name = {"x"} WHERE Age = {1}"), Is.EqualTo(1));
        Assert.That((await db.QuerySqlAsync<Person>($"SELECT * FROM Person WHERE Name = {"x"}")).Single().Age, Is.EqualTo(1));
        Assert.That(await db.ExecuteScalarSqlAsync<int>($"SELECT {2} * {21}"), Is.EqualTo(42));
        Assert.That((await db.FindWithQuerySqlAsync<Person>($"SELECT * FROM Person WHERE Age = {3}"))!.Name, Is.EqualTo("p3"));
    }

    [Test]
    public async Task Async_ErrorsAndCancellation_AreReportedThroughTheTask()
    {
        await using var db = new SQLiteAsyncConnection(":memory:");
        var faulted = db.ExecuteAsync("THIS IS NOT SQL");
        await Assert.ThrowsAsync<SQLiteException>(async () => await faulted);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var canceled = db.ExecuteAsync("SELECT 1", cts.Token);
        Assert.That(canceled.IsCanceled || canceled.IsFaulted || !canceled.IsCompleted, Is.True);
        await Assert.CatchAsync<OperationCanceledException>(async () => await canceled);
    }

    // ------------------------------------------------------------------ tuning & cache

    [Test]
    public void PerformanceProfile_AppliesPragmas()
    {
        var path = Path.Combine(Path.GetTempPath(), $"nkkin-profile-{Guid.NewGuid():N}.db");
        try
        {
            using (var db = new SQLiteConnection(path))
            {
                db.ApplyPerformanceProfile(SQLitePerformanceProfile.Balanced);
                Assert.That(db.ExecuteScalar<string>("PRAGMA journal_mode"), Is.EqualTo("wal"));
                Assert.That(db.ExecuteScalar<int>("PRAGMA synchronous"), Is.EqualTo(1));
                Assert.That(db.ExecuteScalar<int>("PRAGMA temp_store"), Is.EqualTo(2));

                db.ApplyPerformanceProfile(SQLitePerformanceProfile.HighThroughput);
                Assert.That(db.ExecuteScalar<int>("PRAGMA synchronous"), Is.EqualTo(0));
                db.Optimize();
            }

            using var memory = new SQLiteConnection(":memory:");
            Assert.DoesNotThrow(() => memory.ApplyPerformanceProfile(SQLitePerformanceProfile.Balanced));
        }
        finally
        {
            foreach (var f in new[] { path, path + "-wal", path + "-shm" })
                if (File.Exists(f)) File.Delete(f);
        }
    }

    [Test]
    public void StatementCache_IdentitySlotsSurviveEvictionAndEqualStrings()
    {
        using var db = Open();
        db.StatementCacheSize = 4;
        for (var round = 0; round < 3; round++)
        {
            for (var i = 0; i < 20; i++)
            {
                var sql = "SELECT " + i.ToString(); // distinct instances with equal text across rounds
                Assert.That(db.ExecuteScalar<int>(sql), Is.EqualTo(i));
                Assert.That(db.ExecuteScalar<int>("SELECT 99"), Is.EqualTo(99)); // literal: identity slot
            }
        }
        Assert.That(db.CachedStatementCount, Is.LessThanOrEqualTo(4));
    }

    public class GuidHolder
    {
        [PrimaryKey, AutoIncrement]
        public int Id { get; set; }
        public Guid Token { get; set; }
        public Guid? OptionalToken { get; set; }
        public string? Note { get; set; }
    }

    [Test]
    public void TypedPkLookupsAndScalarArgs_AndPreparedQueryStaleClearingWork()
    {
        using var db = Open();
        db.InsertAll(People(5));

        // Typed unboxed int/long Get & Find and unboxed single int/long Execute/ExecuteScalar
        var p3 = db.Get<Person>(3);
        Assert.That(p3.Name, Is.EqualTo("p3"));
        Assert.That(db.Get<Person>(3L).Name, Is.EqualTo("p3"));
        Assert.That(db.Find<Person>(999), Is.Null);
        Assert.That(db.Find<Person>(4L)?.Name, Is.EqualTo("p4"));
        Assert.That(db.ExecuteScalar<string>("SELECT Name FROM Person WHERE Id = ?", 2), Is.EqualTo("p2"));
        Assert.That(db.Execute("UPDATE Person SET Age = Age + 10 WHERE Id = ?", 2), Is.EqualTo(1));
        Assert.That(db.Get<Person>(2).Age, Is.EqualTo(12));

        // Lock-free SQLitePreparedQuery clears stale parameter slots between executions
        using var q = db.Prepare("SELECT COALESCE(?, -1) + COALESCE(?, 0)");
        Assert.That(q.Bind(1, 10).Bind(2, 5).ExecuteScalar<int>(), Is.EqualTo(15));
        Assert.That(q.Bind(1, 10).ExecuteScalar<int>(), Is.EqualTo(10));
        Assert.That(q.ExecuteScalar<int>(), Is.EqualTo(-1));
        Assert.That(q.ExecuteScalar<int>(7, 3), Is.EqualTo(10));

        // Direct UTF-8 Guid materialization + empty string BindText fast path
        db.CreateTable<GuidHolder>();
        var g = Guid.NewGuid();
        db.Insert(new GuidHolder { Token = g, OptionalToken = null, Note = string.Empty });
        var loaded = db.Get<GuidHolder>(1);
        Assert.That(loaded.Token, Is.EqualTo(g));
        Assert.That(loaded.OptionalToken, Is.Null);
        Assert.That(loaded.Note, Is.EqualTo(string.Empty));
        Assert.That(db.ExecuteScalar<Guid>("SELECT Token FROM GuidHolder WHERE Id = ?", 1), Is.EqualTo(g));
        Assert.That(db.ExecuteScalar<DateTime>("SELECT Born FROM Person WHERE Id = ?", 1), Is.EqualTo(new DateTime(2000, 1, 2)));
    }

    [Test]
    public async Task AsyncUnboxedOverloads_AndPreparedDirectBind_Work()
    {
        using var db = Open();
        db.InsertAll(People(10));
        var adb = new SQLiteAsyncConnection(db);

        Assert.That(await adb.ExecuteScalarAsync<string>("SELECT Name FROM Person WHERE Id = ?", 3), Is.EqualTo("p3"));
        Assert.That(await adb.ExecuteScalarAsync<int>("SELECT Age FROM Person WHERE Id = ?", 4L), Is.EqualTo(4));
        Assert.That(await adb.ExecuteAsync("UPDATE Person SET Age = Age + 5 WHERE Id = ?", 3), Is.EqualTo(1));
        Assert.That((await adb.GetAsync<Person>(3)).Age, Is.EqualTo(8));
        Assert.That((await adb.GetAsync<Person>(4L)).Age, Is.EqualTo(4));
        Assert.That(await adb.FindAsync<Person>(999), Is.Null);
        Assert.That((await adb.FindAsync<Person>(5L))?.Name, Is.EqualTo("p5"));

        using var pq = db.Prepare("UPDATE Person SET Age = ?, Score = ?, Name = ? WHERE Id = ?");
        Assert.That(pq.Bind(1, 42).Bind(2, 9.5).Bind(3, "updated").Bind(4, 5L).Execute(), Is.EqualTo(1));
        Assert.That(pq.Bind(1, 43).Bind(2, (string?)null).Bind(3, "p6").Bind(4, 6).Execute(), Is.EqualTo(1));

        using var pqs = db.Prepare("SELECT Age FROM Person WHERE Id = ?");
        Assert.That(pqs.Bind(1, 5).ExecuteScalar<int>(), Is.EqualTo(42));
        Assert.That(pqs.Bind(1, 6L).ExecuteScalar<int>(), Is.EqualTo(43));
    }

    [Test]
    public void SmallContainsInList_SwitchesSizesAndJsonFallbackCleanly()
    {
        using var db = Open();
        db.InsertAll(People(15));

        int[] RunAtSameSite(int[] ids) =>
            [.. db.Table<Person>().Where(x => ids.Contains(x.Id)).OrderBy(x => x.Id).ToList().Select(x => x.Id)];

        Assert.That(RunAtSameSite([]), Is.Empty);
        Assert.That(RunAtSameSite([4]), Is.EqualTo(new[] { 4 }));
        Assert.That(RunAtSameSite([2, 7, 11]), Is.EqualTo(new[] { 2, 7, 11 }));
        Assert.That(RunAtSameSite([1, 2, 3, 4, 5, 6, 7, 8]), Is.EqualTo(new[] { 1, 2, 3, 4, 5, 6, 7, 8 }));
        Assert.That(RunAtSameSite([1, 3, 5, 7, 9, 11, 13, 14, 15]), Is.EqualTo(new[] { 1, 3, 5, 7, 9, 11, 13, 14, 15 }));
        Assert.That(RunAtSameSite([10, 12]), Is.EqualTo(new[] { 10, 12 }));

        // Negation with empty and small lists
        var emptyIds = Array.Empty<int>();
        Assert.That(db.Table<Person>().Where(x => !emptyIds.Contains(x.Id)).Count(), Is.EqualTo(15));
        int[] few = [1, 2, 3];
        Assert.That(db.Table<Person>().Where(x => !few.Contains(x.Id)).Count(), Is.EqualTo(12));
        // Combined with other parameters before and after
        Assert.That(db.Table<Person>().Where(x => x.Age >= 5 && few.Contains(x.Id) || x.Id == 14).OrderBy(x => x.Id).ToList().Select(x => x.Id), Is.EqualTo(new[] { 14 }));

        // Heterogeneous/chunked IList bulk update & insert
        var items = People(120);
        Assert.That(db.InsertAll(items), Is.EqualTo(120));
        foreach (var item in items) item.Age += 100;
        Assert.That(db.UpdateAll(items), Is.EqualTo(120));
        Assert.That(db.Get<Person>(items[119].Id).Age, Is.EqualTo(220));
    }
}
