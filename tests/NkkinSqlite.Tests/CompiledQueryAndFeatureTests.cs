using System.Diagnostics.Metrics;
using System.Reflection;
using NUnit.Framework;

namespace NkkinSqlite.Tests;

/// <summary>Translation cache, compiled queries, interceptors, blob streams, metrics, vectors and async streaming.</summary>
[TestFixture]
public class CompiledQueryAndFeatureTests
{
    public enum Level { Low, Mid, High }

    [StoreAsText]
    public enum Color { Red, Green, Blue }

    public class Item
    {
        [PrimaryKey]
        public int Id { get; set; }
        [Indexed]
        public string? Name { get; set; }
        public int Qty { get; set; }
        public int? Maybe { get; set; }
        public Level Level { get; set; }
        public Color Color { get; set; }
        public DateTime When { get; set; }
        public Guid Key { get; set; }
        public byte[]? Data { get; set; }
    }

    private static SQLiteConnection Open(string path = ":memory:")
    {
        var db = new SQLiteConnection(path);
        db.CreateTable<Item>();
        db.InsertAll(Enumerable.Range(1, 30).Select(i => new Item
        {
            Id = i,
            Name = i % 10 == 0 ? null : (i == 3 ? "a_b%c" : "n" + i),
            Qty = i * 2,
            Maybe = i % 3 == 0 ? null : i,
            Level = (Level)(i % 3),
            Color = (Color)(i % 3),
            When = new DateTime(2024, 1, 1).AddDays(i),
            Key = new Guid(i, 0, 0, new byte[8]),
            Data = i == 1 ? [1, 2] : null,
        }));
        return db;
    }

    private static string TempDb() => Path.Combine(Path.GetTempPath(), $"nkkin-r4-{Guid.NewGuid():N}.db");

    private static void Delete(string path)
    {
        foreach (var f in new[] { path, path + "-wal", path + "-shm" })
            if (File.Exists(f)) File.Delete(f);
    }

    // ------------------------------------------------------------------ translation cache: same shape, different values

    [Test]
    public void CachedTranslation_ValuesChangeBetweenCalls()
    {
        using var db = Open();
        for (var id = 1; id <= 30; id++)
            Assert.That(db.Table<Item>().Where(x => x.Id == id).First().Id, Is.EqualTo(id));

        // A null value at the same call site must still mean IS NULL, a non-null value plain equality.
        foreach (var name in new[] { "n5", null, "n7", null })
        {
            var rows = db.Table<Item>().Where(x => x.Name == name).ToList();
            if (name == null)
                Assert.That(rows.Select(r => r.Id), Is.EqualTo(new[] { 10, 20, 30 }));
            else
                Assert.That(rows.Single().Name, Is.EqualTo(name));
        }
    }

    [Test]
    public void NotEqual_NullAndNonNullValues_MatchSqlSemantics()
    {
        using var db = Open();
        string? name = null;
        Assert.That(db.Table<Item>().Where(x => x.Name != name).Count(), Is.EqualTo(27));
        name = "n1";
        Assert.That(db.Table<Item>().Where(x => x.Name != name).Count(), Is.EqualTo(26)); // NULL rows excluded, as before
        int? maybe = null;
        Assert.That(db.Table<Item>().Where(x => x.Maybe == maybe).Count(), Is.EqualTo(10));
        maybe = 4;
        Assert.That(db.Table<Item>().Where(x => x.Maybe == maybe).Single().Id, Is.EqualTo(4));
        Assert.That(db.Table<Item>().Where(x => x.Maybe == 5).Single().Id, Is.EqualTo(5));
    }

    [Test]
    public void Contains_JsonList_AllElementKinds()
    {
        using var db = Open();
        int[] ids = [2, 4, 99];
        Assert.That(db.Table<Item>().Where(x => ids.Contains(x.Id)).Count(), Is.EqualTo(2));
        ids = [];
        Assert.That(db.Table<Item>().Where(x => ids.Contains(x.Id)).Count(), Is.EqualTo(0));

        var names = new List<string?> { "a_b%c", "n2", "q\"uote" };
        Assert.That(db.Table<Item>().Where(x => names.Contains(x.Name)).OrderBy(x => x.Id).ToList().Select(x => x.Id), Is.EqualTo(new[] { 2, 3 }));

        var levels = new HashSet<Level> { Level.High };
        Assert.That(db.Table<Item>().Where(x => levels.Contains(x.Level)).Count(), Is.EqualTo(10));
        var colors = new[] { Color.Blue, Color.Red };
        Assert.That(db.Table<Item>().Where(x => colors.Contains(x.Color)).Count(), Is.EqualTo(20)); // stored as text

        var dates = new[] { new DateTime(2024, 1, 2), new DateTime(2024, 1, 3) };
        Assert.That(db.Table<Item>().Where(x => dates.Contains(x.When)).Count(), Is.EqualTo(2));
        var keys = new[] { new Guid(5, 0, 0, new byte[8]) };
        Assert.That(db.Table<Item>().Where(x => keys.Contains(x.Key)).Single().Id, Is.EqualTo(5));

        var sql = db.Table<Item>().Where(x => names.Contains(x.Name)).ToSql();
        Assert.That(sql, Does.Contain("json_each(?)"));
    }

    [Test]
    public void Contains_ElementTypeWithoutJsonForm_UsesParameterList()
    {
        using var db = Open();
        var blobs = new List<byte[]> { new byte[] { 1, 2 } };
        Assert.That(db.Table<Item>().Where(x => blobs.Contains(x.Data!)).Single().Id, Is.EqualTo(1));
    }

    [Test]
    public void Like_EscapingStillApplied_WithCache()
    {
        using var db = Open();
        foreach (var (fragment, expected) in new[] { ("_b%", 1), ("n29", 1), ("n2", 10), ("%", 1) })
            Assert.That(db.Table<Item>().Where(x => x.Name!.Contains(fragment)).Count(), Is.EqualTo(expected), fragment);
    }

    [Test]
    public void CachedTranslation_MetricsShowHits()
    {
        using var db = Open();
        long translations = 0, hits = 0;
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Name == SQLiteMetrics.MeterName)
                l.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((instrument, value, _, _) =>
        {
            if (instrument.Name == "nkkinsqlite.linq.translations") Interlocked.Add(ref translations, value);
            if (instrument.Name == "nkkinsqlite.linq.cache_hits") Interlocked.Add(ref hits, value);
        });
        listener.Start();

        var qty = 1000; // a shape no other test uses, so the first call translates
        for (var i = 0; i < 10; i++)
            db.Table<Item>().Where(x => x.Qty > qty + 1 && x.Name != "zz-unique-shape").Count();
        listener.RecordObservableInstruments();
        Assert.That(translations, Is.LessThanOrEqualTo(1));
        Assert.That(hits, Is.GreaterThanOrEqualTo(9));
    }

    // ------------------------------------------------------------------ compiled queries

    private static readonly SQLiteCompiledQuery<int, Item?> ById =
        SQLiteCompiledQuery.Create((SQLiteConnection db, int id) => db.Table<Item>().Where(x => x.Id == id).FirstOrDefault());

    private static readonly SQLiteCompiledQuery<string?, List<Item>> ByName =
        SQLiteCompiledQuery.Create((SQLiteConnection db, string? name) => db.Table<Item>().Where(x => x.Name == name).OrderBy(x => x.Id).ToList());

    private static readonly SQLiteCompiledQuery<Level, int, int, List<Item>> Page =
        SQLiteCompiledQuery.Create((SQLiteConnection db, Level level, int skip, int take) =>
            db.Table<Item>().Where(x => x.Level == level).OrderByDescending(x => x.Id).Skip(skip).Take(take).ToList());

    [Test]
    public void Compiled_FirstOrDefault_ToList_Page()
    {
        using var db = Open();
        Assert.That(ById.Invoke(db, 7)!.Name, Is.EqualTo("n7"));
        Assert.That(ById.Invoke(db, 700), Is.Null);
        Assert.That(ByName.Invoke(db, null).Select(x => x.Id), Is.EqualTo(new[] { 10, 20, 30 }));
        Assert.That(ByName.Invoke(db, "n4").Single().Id, Is.EqualTo(4));
        Assert.That(Page.Invoke(db, Level.Mid, 1, 3).Select(x => x.Id), Is.EqualTo(new[] { 25, 22, 19 }));
        Assert.That(Page.Invoke(db, Level.Low, 0, 2).Select(x => x.Id), Is.EqualTo(new[] { 30, 27 }));
        Assert.That(ById.Sql, Does.StartWith("select * from \"Item\" where"));
    }

    // C# 14 (first-class spans) compiles `array.Contains(x)` inside a lambda to MemoryExtensions.Contains over an
    // implicit array-to-span conversion, and picks the overload with an optional comparer for non-IEquatable<T>
    // types such as enums. These trees are built by hand so the shapes are covered whatever the compiler version.
    private static MethodInfo? SpanContains(int parameterCount) => typeof(MemoryExtensions).GetMethods()
        .FirstOrDefault(m => m.Name == "Contains" && m.IsGenericMethodDefinition && m.GetParameters().Length == parameterCount &&
            m.GetParameters()[0].ParameterType.IsGenericType &&
            m.GetParameters()[0].ParameterType.GetGenericTypeDefinition() == typeof(ReadOnlySpan<>) &&
            (parameterCount == 2 || m.GetParameters()[2].ParameterType.IsGenericType &&
                m.GetParameters()[2].ParameterType.GetGenericTypeDefinition() == typeof(IEqualityComparer<>)));

    private static System.Linq.Expressions.Expression SpanContainsCall<T>(System.Linq.Expressions.Expression array, System.Linq.Expressions.Expression item, bool withComparer)
    {
        var method = SpanContains(withComparer ? 3 : 2);
        if (method == null) Assert.Ignore("MemoryExtensions.Contains overload not available on this runtime.");
        var toSpan = typeof(ReadOnlySpan<T>).GetMethod("op_Implicit", [typeof(T[])])!;
        var span = System.Linq.Expressions.Expression.Call(toSpan, array);
        var args = new List<System.Linq.Expressions.Expression> { span, item };
        if (withComparer) args.Add(System.Linq.Expressions.Expression.Constant(null, typeof(IEqualityComparer<T>)));
        return System.Linq.Expressions.Expression.Call(method!.MakeGenericMethod(typeof(T)), args);
    }

    [Test]
    public void Contains_Csharp14SpanShapes_AreTranslated()
    {
        using var db = Open();
        var x = System.Linq.Expressions.Expression.Parameter(typeof(Item), "x");

        var ids = new[] { 1, 2, 3, 300 };
        var byId = System.Linq.Expressions.Expression.Lambda<Func<Item, bool>>(
            SpanContainsCall<int>(System.Linq.Expressions.Expression.Constant(ids), System.Linq.Expressions.Expression.Property(x, nameof(Item.Id)), withComparer: false), x);
        Assert.That(db.Table<Item>().Where(byId).Count(), Is.EqualTo(3));

        var colors = new[] { Color.Blue, Color.Red };
        var byColor = System.Linq.Expressions.Expression.Lambda<Func<Item, bool>>(
            SpanContainsCall<Color>(System.Linq.Expressions.Expression.Constant(colors), System.Linq.Expressions.Expression.Property(x, nameof(Item.Color)), withComparer: true), x);
        Assert.That(db.Table<Item>().Where(byColor).Count(), Is.EqualTo(20));
    }

    [Test]
    public void Compiled_ArrayParameterPassedAsSpan_BindsTheArray()
    {
        using var db = Open();
        var c = System.Linq.Expressions.Expression.Parameter(typeof(SQLiteConnection), "c");
        var list = System.Linq.Expressions.Expression.Parameter(typeof(int[]), "l");
        var x = System.Linq.Expressions.Expression.Parameter(typeof(Item), "x");
        var predicate = System.Linq.Expressions.Expression.Lambda<Func<Item, bool>>(
            SpanContainsCall<int>(list, System.Linq.Expressions.Expression.Property(x, nameof(Item.Id)), withComparer: false), x);
        var table = System.Linq.Expressions.Expression.Call(c, typeof(SQLiteConnection).GetMethod(nameof(SQLiteConnection.Table))!.MakeGenericMethod(typeof(Item)));
        var where = System.Linq.Expressions.Expression.Call(table,
            typeof(TableQuery<Item>).GetMethod(nameof(TableQuery<Item>.Where), [typeof(System.Linq.Expressions.Expression<Func<Item, bool>>)])!,
            System.Linq.Expressions.Expression.Quote(predicate));
        var count = System.Linq.Expressions.Expression.Call(where, typeof(TableQuery<Item>).GetMethod(nameof(TableQuery<Item>.Count), Type.EmptyTypes)!);
        var query = SQLiteCompiledQuery.Create(System.Linq.Expressions.Expression.Lambda<Func<SQLiteConnection, int[], int>>(count, c, list));

        Assert.That(query.Invoke(db, [1, 2, 3, 300]), Is.EqualTo(3));
        Assert.That(query.Invoke(db, [5, 6]), Is.EqualTo(2));
        Assert.That(query.Invoke(db, []), Is.EqualTo(0));
    }

    [Test]
    public void Compiled_ScalarTerminals_AndErrors()
    {
        using var db = Open();
        var count = SQLiteCompiledQuery.Create((SQLiteConnection c, int min) => c.Table<Item>().Where(x => x.Qty >= min).Count());
        var any = SQLiteCompiledQuery.Create((SQLiteConnection c, string n) => c.Table<Item>().Any(x => x.Name == n));
        var single = SQLiteCompiledQuery.Create((SQLiteConnection c, int q) => c.Table<Item>().Where(x => x.Qty == q).Single());
        var inList = SQLiteCompiledQuery.Create((SQLiteConnection c, int[] l) => c.Table<Item>().Where(x => l.Contains(x.Id)).Count());
        var captured = 3;
        var closure = SQLiteCompiledQuery.Create((SQLiteConnection c) => c.Table<Item>().Where(x => x.Id <= captured).Count());

        Assert.That(count.Invoke(db, 50), Is.EqualTo(6));
        Assert.That(any.Invoke(db, "n9"), Is.True);
        Assert.That(any.Invoke(db, "nope"), Is.False);
        Assert.That(single.Invoke(db, 8).Id, Is.EqualTo(4));
        Assert.Throws<InvalidOperationException>(() => single.Invoke(db, 7));
        Assert.That(inList.Invoke(db, [1, 2, 3, 300]), Is.EqualTo(3));
        Assert.That(closure.Invoke(db), Is.EqualTo(3));
        captured = 5; // captured variables are read on every execution
        Assert.That(closure.Invoke(db), Is.EqualTo(5));

        var delete = SQLiteCompiledQuery.Create((SQLiteConnection c, int id) => c.Table<Item>().Delete(x => x.Id == id));
        Assert.That(delete.Invoke(db, 30), Is.EqualTo(1));
        Assert.That(ById.Invoke(db, 30), Is.Null);
    }

    [Test]
    public void Compiled_UnsupportedShapes_ThrowAtCreate()
    {
        Assert.Throws<NotSupportedException>(() =>
            SQLiteCompiledQuery.Create((SQLiteConnection c, int id) => c.Table<Item>().Where(x => x.Id == id).ToList().Count));
        var other = new SQLiteConnection(":memory:");
        Assert.Throws<NotSupportedException>(() =>
            SQLiteCompiledQuery.Create((SQLiteConnection c, int id) => other.Table<Item>().Where(x => x.Id == id).Count()));
        other.Dispose();
    }

    [Test]
    public void Compiled_WorksAcrossConnections()
    {
        using var a = Open();
        using var b = Open();
        b.Execute("UPDATE Item SET Name = 'other' WHERE Id = 7");
        Assert.That(ById.Invoke(a, 7)!.Name, Is.EqualTo("n7"));
        Assert.That(ById.Invoke(b, 7)!.Name, Is.EqualTo("other"));
    }

    [Test]
    public async Task Compiled_InvokeAsync_WithReadPool()
    {
        var path = TempDb();
        try
        {
            using (var seed = Open(path)) { }
            var db = new SQLiteAsyncConnection(path);
            await db.EnableReadPoolAsync(2);
            Assert.That((await ById.InvokeAsync(db, 9))!.Name, Is.EqualTo("n9"));
            var results = await Task.WhenAll(Enumerable.Range(1, 20).Select(i => ById.InvokeAsync(db, i).AsTask()));
            Assert.That(results.Select(r => r!.Id), Is.EqualTo(Enumerable.Range(1, 20)));
            await db.DisposeAsync();
        }
        finally
        {
            Delete(path);
        }
    }

    // ------------------------------------------------------------------ interceptors

    [Test]
    public void Interceptors_CacheTranslationPerCallSite()
    {
        using var db = Open();
        var id = 11;
        var first = db.Table<Item>().Where(x => x.Id == id).FirstOrDefault(); // intercepted when the generator runs
        Assert.That(first!.Id, Is.EqualTo(11));

        var interceptors = typeof(CompiledQueryAndFeatureTests).Assembly.GetTypes()
            .Where(t => t.Name.Contains("NkkinSqliteQueryInterceptors", StringComparison.Ordinal)).ToList();
        if (interceptors.Count == 0)
            Assert.Ignore("Interceptors are not enabled for this build (InterceptorsNamespaces).");

        var sites = interceptors.SelectMany(t => t.GetFields(BindingFlags.NonPublic | BindingFlags.Static))
            .Where(f => f.FieldType == typeof(SQLiteQuerySite))
            .Select(f => (SQLiteQuerySite)f.GetValue(null)!)
            .ToList();
        Assert.That(sites, Is.Not.Empty);
        var populated = sites.Count(s =>
            ((Array)typeof(SQLiteQuerySite).GetField("_templates", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(s)!)
                .Cast<object?>().Any(t => t != null));
        Assert.That(populated, Is.GreaterThanOrEqualTo(1));

        // Same call site, new value: still correct.
        for (id = 1; id <= 5; id++)
            Assert.That(db.Table<Item>().Where(x => x.Id == id).FirstOrDefault()!.Id, Is.EqualTo(id));
    }

    // ------------------------------------------------------------------ blob streams

    [Test]
    public void BlobStream_WriteReadSeekReopen()
    {
        using var db = Open();
        if (!NativeFastAvailable(db))
            Assert.Ignore("Native fast path not available.");

        var payload = Enumerable.Range(0, 100_000).Select(i => (byte)(i * 7)).ToArray();
        db.Execute("UPDATE Item SET Data = zeroblob(?) WHERE Id = 2", payload.Length);
        using (var blob = db.OpenBlob<Item>(x => x.Data, 2, writable: true))
        {
            Assert.That(blob.Length, Is.EqualTo(payload.Length));
            blob.Write(payload, 0, 60_000);
            blob.Write(payload.AsSpan(60_000));
            Assert.Throws<NotSupportedException>(() => blob.Write(new byte[1]));
            Assert.Throws<NotSupportedException>(() => blob.SetLength(1));
        }

        Assert.That(db.ExecuteScalar<byte[]>("SELECT Data FROM Item WHERE Id = 2"), Is.EqualTo(payload));

        using (var blob = db.OpenBlob("Item", "Data", 2))
        {
            Assert.That(blob.CanWrite, Is.False);
            blob.Seek(-10, SeekOrigin.End);
            var tail = new byte[32];
            Assert.That(blob.Read(tail, 0, tail.Length), Is.EqualTo(10));
            Assert.That(tail.Take(10), Is.EqualTo(payload.Skip(payload.Length - 10)));
            Assert.Throws<NotSupportedException>(() => blob.WriteByte(1));

            blob.Reopen(1);
            Assert.That(blob.Length, Is.EqualTo(2));
            using var copy = new MemoryStream();
            blob.CopyTo(copy);
            Assert.That(copy.ToArray(), Is.EqualTo(new byte[] { 1, 2 }));
        }

        Assert.Throws<SQLiteException>(() => db.OpenBlob("Item", "Data", 999));
    }

    private static bool NativeFastAvailable(SQLiteConnection db)
    {
        db.ExecuteScalar<int>("SELECT count(*) FROM sqlite_master"); // load the schema
        return db.GetStatistics().SchemaBytes > 0;
    }

    // ------------------------------------------------------------------ statistics

    [Test]
    public void Statistics_CountPreparesAndCacheHits()
    {
        using var db = Open();
        var before = db.GetStatistics();
        for (var i = 0; i < 10; i++)
            db.ExecuteScalar<int>("SELECT count(*) FROM Item WHERE Qty > ?", i);
        var after = db.GetStatistics();
        Assert.That(after.StatementsPrepared - before.StatementsPrepared, Is.EqualTo(1));
        Assert.That(after.StatementCacheHits - before.StatementCacheHits, Is.EqualTo(9));
        Assert.That(after.CachedStatements, Is.GreaterThan(0));
        Assert.That(after.StatementCacheHitRatio, Is.GreaterThan(0));
    }

    // ------------------------------------------------------------------ vectors

    public class Doc
    {
        [PrimaryKey, AutoIncrement]
        public int Id { get; set; }
        public string Lang { get; set; } = "en";
        public byte[]? Embedding { get; set; }
    }

    [Test]
    public void Vector_FunctionsAndSearch()
    {
        using var db = new SQLiteConnection(":memory:");
        if (!NativeFastAvailable(db))
            Assert.Ignore("Native fast path not available.");
        db.EnableVectorFunctions();
        db.CreateTable<Doc>();

        var rng = new Random(42);
        var vectors = Enumerable.Range(0, 200).Select(_ => Enumerable.Range(0, 37).Select(_ => (float)rng.NextDouble() - 0.5f).ToArray()).ToList();
        db.InsertAll(vectors.Select((v, i) => new Doc { Lang = i % 2 == 0 ? "en" : "fr", Embedding = SQLiteVector.ToBlob(v) }));
        db.Insert(new Doc { Embedding = null });

        var query = vectors[10];
        var hits = db.VectorSearch<Doc>(d => d.Embedding, query, k: 3);
        Assert.That(hits, Has.Count.EqualTo(3));
        Assert.That(hits[0].Item.Id, Is.EqualTo(11)); // itself
        Assert.That(hits[0].Score, Is.EqualTo(1.0).Within(1e-5));
        Assert.That(hits[1].Score, Is.LessThanOrEqualTo(hits[0].Score));

        var expected = vectors.Select((v, i) => (Id: i + 1, Score: SQLiteVector.Cosine(query, v)))
            .Where(x => x.Id % 2 == 0).OrderByDescending(x => x.Score).Take(5).Select(x => x.Id);
        var filtered = db.VectorSearch<Doc>(d => d.Embedding, query, k: 5, filter: d => d.Lang == "fr");
        Assert.That(filtered.Select(h => h.Item.Id), Is.EqualTo(expected));

        var nearest = db.VectorSearch<Doc>(d => d.Embedding, query, k: 1, metric: SQLiteVectorMetric.Euclidean).Single();
        Assert.That(nearest.Score, Is.EqualTo(0).Within(1e-6));

        var dot = db.ExecuteScalar<double>("SELECT vec_dot(?, ?)", SQLiteVector.ToBlob([1, 2, 3]), SQLiteVector.ToBlob([4, 5, 6]));
        Assert.That(dot, Is.EqualTo(32));
        Assert.That(SQLiteVector.FromBlob(SQLiteVector.ToBlob([1.5f, -2f])), Is.EqualTo(new[] { 1.5f, -2f }));
        Assert.Throws<SQLiteException>(() => db.ExecuteScalar<double>("SELECT vec_cosine(?, ?)", new byte[] { 1, 2, 3, 4 }, new byte[] { 1 }));
    }

    // ------------------------------------------------------------------ async streaming

    [Test]
    public async Task Streaming_EntitiesRowReaderAndEarlyExit()
    {
        var db = new SQLiteAsyncConnection(":memory:");
        await db.CreateTableAsync<Item>();
        await db.InsertAllAsync(Enumerable.Range(1, 50).Select(i => new Item { Id = i, Name = "s" + i, Qty = i }));

        var sum = 0;
        await foreach (var item in db.QueryStreamAsync<Item>("SELECT * FROM Item WHERE Qty > ?", 10))
            sum += item.Qty;
        Assert.That(sum, Is.EqualTo(Enumerable.Range(11, 40).Sum()));

        var names = new List<string?>();
        await foreach (var name in db.QueryStreamAsync("SELECT Name FROM Item ORDER BY Id", static r => r.GetString(0)))
        {
            names.Add(name);
            if (names.Count == 3)
                break; // must release the connection
        }
        Assert.That(names, Is.EqualTo(new[] { "s1", "s2", "s3" }));
        Assert.That(await db.ExecuteScalarAsync<int>("SELECT count(*) FROM Item"), Is.EqualTo(50));

        var linq = new List<int>();
        var min = 45;
        await foreach (var item in db.Table<Item>().Where(x => x.Qty > min).OrderBy(x => x.Id).ToAsyncEnumerable(db))
            linq.Add(item.Id);
        Assert.That(linq, Is.EqualTo(new[] { 46, 47, 48, 49, 50 }));
        await db.DisposeAsync();
    }

    [Test]
    public async Task Streaming_UsesReadPool_WriterStaysFree()
    {
        var path = TempDb();
        try
        {
            var db = new SQLiteAsyncConnection(path);
            await db.CreateTableAsync<Item>();
            await db.InsertAllAsync(Enumerable.Range(1, 20).Select(i => new Item { Id = i, Qty = i }));
            await db.EnableReadPoolAsync(2);

            var seen = 0;
            await foreach (var _ in db.QueryStreamAsync<Item>("SELECT * FROM Item"))
            {
                if (seen++ == 0)
                    await db.InsertAsync(new Item { Id = 100, Qty = 1 }); // would deadlock if the stream held the writer
            }
            Assert.That(seen, Is.EqualTo(20)); // snapshot taken before the insert
            Assert.That(await db.ExecuteScalarAsync<int>("SELECT count(*) FROM Item"), Is.EqualTo(21));
            await db.DisposeAsync();
        }
        finally
        {
            Delete(path);
        }
    }
}
