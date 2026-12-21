using System.Runtime.CompilerServices;
using NkkinSqlite;

var expectAot = args.Contains("--expect-aot", StringComparer.Ordinal);
if (expectAot && RuntimeFeature.IsDynamicCodeCompiled)
    throw new InvalidOperationException("Expected NativeAOT execution (RuntimeFeature.IsDynamicCodeCompiled == false), but dynamic code is enabled.");

var checks = 0;
void Assert(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException("AOT smoke test failed: " + message);
    checks++;
}

var dbPath = Path.Combine(Path.GetTempPath(), $"nkkin-aot-{Guid.NewGuid():N}.db");
try
{
    using var db = new SQLiteConnection(":memory:");
    var sqliteVersion = db.ExecuteScalar<string>("SELECT sqlite_version()");
    Assert(!string.IsNullOrEmpty(sqliteVersion), "sqlite_version() returned empty");

    // 1. Source-generated table creation, single insert, auto-inc PK writeback, Find/Get
    db.CreateTable<AotItem>();
    var firstKey = Guid.NewGuid();
    var first = new AotItem
    {
        Name = "alpha",
        Maybe = 42,
        Big = 9_000_000_000L,
        Score = 3.25,
        Flag = true,
        When = new DateTime(2026, 6, 15, 10, 30, 0, DateTimeKind.Utc),
        Span = TimeSpan.FromMinutes(45),
        Kind = AotKind.Beta,
        Color = AotColor.Green,
        Key = firstKey,
        Data = [1, 2, 3, 4],
        Price = 19.75m,
    };
    Assert(db.Insert(first) == 1 && first.Id == 1, "single Insert auto-inc PK writeback");

    var loaded = db.Get<AotItem>(1);
    Assert(loaded.Name == "alpha" && loaded.Maybe == 42 && loaded.Big == 9_000_000_000L, "Get<AotItem> scalar fields");
    Assert(loaded.Score == 3.25 && loaded.Flag && loaded.When == first.When && loaded.Span == first.Span, "Get<AotItem> date/bool/span fields");
    Assert(loaded.Kind == AotKind.Beta && loaded.Color == AotColor.Green && loaded.Key == firstKey, "Get<AotItem> enum/guid fields");
    Assert(loaded.Data is [1, 2, 3, 4] && loaded.Price == 19.75m && loaded.Initialized == 7,
        $"Get<AotItem> blob/decimal/initializer (Data={(loaded.Data == null ? "null" : string.Join(",", loaded.Data))}, Price={loaded.Price}, Initialized={loaded.Initialized})");

    // 2. Partial/out-of-order SELECT + NULL leaving member initializer untouched
    db.Execute("INSERT INTO AotItem(Name, Big, Score, Flag, \"When\", Span, Kind, Color, Key, Price, Initialized) VALUES (NULL, 5, 0, 0, 0, 0, 0, 'Red', ?, 0, NULL)", Guid.Empty);
    var partial = db.Query<AotItem>("SELECT 'extra' AS Unmapped, Big, Name, Initialized FROM AotItem WHERE Id = ?", 2).Single();
    Assert(partial.Big == 5 && partial.Name is null && partial.Initialized == 7, "out-of-order ReadRow and NULL initializer preservation");
    Assert(db.Delete(loaded) == 1 && db.Execute("DELETE FROM AotItem") == 1, "Delete and cleanup");

    // 3. Bulk InsertAll + Update + UpdateAll (generated BindInsert/BindUpdate/TrySetAutoIncPk)
    var batch = Enumerable.Range(1, 120).Select(i => new AotItem
    {
        Name = "item-" + i,
        Maybe = i % 3 == 0 ? null : i,
        Big = i * 100L,
        Score = i * 0.5,
        Flag = (i & 1) == 0,
        When = new DateTime(2026, 1, 1).AddDays(i),
        Span = TimeSpan.FromSeconds(i),
        Kind = (AotKind)(i % 3),
        Color = (AotColor)(i % 3),
        Key = new Guid(i, 0, 0, new byte[8]),
        Price = i * 1.25m,
    }).ToList();
    db.InsertAll(batch);
    Assert(batch[0].Id > 0 && batch[^1].Id == batch[0].Id + 119, "InsertAll consecutive auto-inc PKs");

    var firstId = batch[0].Id;
    batch[0].Name = "updated-first";
    Assert(db.Update(batch[0]) == 1 && db.Find<AotItem>(firstId)!.Name == "updated-first", "single Update");

    foreach (var row in batch)
        row.Big *= 2;
    Assert(db.UpdateAll(batch) == 120, "UpdateAll 120 rows");
    Assert(db.Find<AotItem>(batch[^1].Id)!.Big == 24_000L, "UpdateAll persisted");

    // 4. Parameterized LINQ + query interceptors + small & large Contains
    var targetId = batch[9].Id;
    var linqFirst = db.Table<AotItem>().Where(x => x.Id == targetId).First();
    Assert(linqFirst.Name == "item-10", "LINQ Where/First");

    int[] smallIds = [batch[0].Id, batch[4].Id, batch[9].Id];
    var smallHits = db.Table<AotItem>().Where(x => smallIds.Contains(x.Id)).OrderBy(x => x.Id).ToList();
    Assert(smallHits.Count == 3 && smallHits[1].Name == "item-5", "LINQ small Contains IN (?, ?, ?)");

    int[] largeIds = batch.Take(12).Select(x => x.Id).ToArray();
    var largeHits = db.Table<AotItem>().Where(x => largeIds.Contains(x.Id)).Count();
    Assert(largeHits == 12, "LINQ large Contains json_each");

    // 5. Compiled query
    var byId = SQLiteCompiledQuery.Create((SQLiteConnection c, int id) => c.Table<AotItem>().Where(x => x.Id == id).FirstOrDefault());
    var compiledRow = byId.Invoke(db, targetId);
    Assert(compiledRow is not null && compiledRow.Name == "item-10", "SQLiteCompiledQuery.Invoke");

    // 6. Interpolated SQL, prepared query, zero-copy row reader
    var scalarSql = db.ExecuteScalarSql<long>($"SELECT Big FROM AotItem WHERE Id = {targetId}");
    Assert(scalarSql == 2000L, "ExecuteScalarSql");
    var querySql = db.QuerySql<AotItem>($"SELECT * FROM AotItem WHERE Id = {targetId}");
    Assert(querySql.Count == 1 && querySql[0].Id == targetId, "QuerySql");

    using (var prep = db.Prepare("SELECT Big FROM AotItem WHERE Id = ?"))
    {
        Assert(prep.Bind(1, targetId).ExecuteScalar<long>() == 2000L, "SQLitePreparedQuery");
    }

    var rowReaderSum = db.Query("SELECT Id, Big FROM AotItem WHERE Id = ?", static r => (r.GetInt32(0), r.GetInt64(1)), targetId).Single();
    Assert(rowReaderSum == (targetId, 2000L), "SQLiteRow zero-copy reader");

    // 7. Incremental BLOB streaming
    var blobData = Enumerable.Range(0, 4096).Select(i => (byte)(i * 13)).ToArray();
    db.Execute("UPDATE AotItem SET Data = zeroblob(?) WHERE Id = ?", blobData.Length, targetId);
    using (var writer = db.OpenBlob<AotItem>(x => x.Data, targetId, writable: true))
    {
        writer.Write(blobData, 0, 2048);
        writer.Write(blobData.AsSpan(2048));
    }
    using (var reader = db.OpenBlob("AotItem", "Data", targetId))
    {
        var roundTrip = new byte[blobData.Length];
        Assert(reader.Read(roundTrip, 0, roundTrip.Length) == blobData.Length && roundTrip.SequenceEqual(blobData), "OpenBlob read/write");
    }

    // 8. SIMD vector functions & search
    db.EnableVectorFunctions();
    db.CreateTable<AotDoc>();
    db.InsertAll(new[]
    {
        new AotDoc { Tag = "a", Embedding = SQLiteVector.ToBlob([1f, 0f, 0f, 0f]) },
        new AotDoc { Tag = "b", Embedding = SQLiteVector.ToBlob([0f, 1f, 0f, 0f]) },
        new AotDoc { Tag = "c", Embedding = SQLiteVector.ToBlob([0.9f, 0.1f, 0f, 0f]) },
    });
    var hits = db.VectorSearch<AotDoc>(d => d.Embedding, [1f, 0f, 0f, 0f], k: 2);
    Assert(hits.Count == 2 && hits[0].Item.Tag == "a" && hits[1].Item.Tag == "c", "VectorSearch");
    Assert(Math.Abs(db.ExecuteScalar<double>("SELECT vec_dot(?, ?)", SQLiteVector.ToBlob([1f, 2f]), SQLiteVector.ToBlob([3f, 4f])) - 11.0) < 1e-6, "vec_dot UDF");

    // 9. Async connection, WAL read pool, concurrent streaming + writer, compiled InvokeAsync, statistics
    await using var asyncDb = new SQLiteAsyncConnection(dbPath);
    await asyncDb.CreateTableAsync<AotItem>();
    await asyncDb.InsertAllAsync(Enumerable.Range(1, 20).Select(i => new AotItem { Name = "async-" + i, Big = i, Color = AotColor.Blue }));
    await asyncDb.EnableReadPoolAsync(2);

    var asyncScalar = await asyncDb.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM AotItem WHERE Big > ?", 10);
    Assert(asyncScalar == 10, "ExecuteScalarAsync unboxed int");

    var asyncCompiled = await byId.InvokeAsync(asyncDb, 5);
    Assert(asyncCompiled is not null && asyncCompiled.Name == "async-5", "SQLiteCompiledQuery.InvokeAsync on read pool");

    var streamed = 0;
    await foreach (var _ in asyncDb.QueryStreamAsync<AotItem>("SELECT * FROM AotItem ORDER BY Id"))
    {
        if (streamed++ == 0)
            await asyncDb.InsertAsync(new AotItem { Name = "writer-during-stream", Big = 999 });
    }
    Assert(streamed == 20, "QueryStreamAsync snapshot isolation on read pool");
    Assert(await asyncDb.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM AotItem") == 21, "concurrent write during stream persisted");

    var stats = db.GetStatistics();
    Assert(stats.StatementsPrepared > 0 && stats.StatementCacheHits > 0, "GetStatistics");

    // 10. Multiple nullable value-type columns (regression check for CS0136 + NativeAOT BindInsert/BindUpdate)
    db.CreateTable<AotNullableItem>();
    var nullableWhen = new DateTime(2026, 12, 21, 9, 45, 0, DateTimeKind.Utc);
    var nullableSpan = TimeSpan.FromMinutes(15);
    var n1 = new AotNullableItem { Id = "a", Count = 5, Score = 2.5, When = nullableWhen, Duration = nullableSpan };
    var n2 = new AotNullableItem { Id = "b" };
    Assert(db.Insert(n1) == 1 && db.Insert(n2) == 1, "AotNullableItem Insert");
    n1.Score = 6.25;
    n1.Duration = null;
    Assert(db.Update(n1) == 1, "AotNullableItem Update");
    Assert(db.InsertOrReplace(new AotNullableItem { Id = "b", Count = 11, When = nullableWhen }) == 1, "AotNullableItem InsertOrReplace");
    var loadedN1 = db.Get<AotNullableItem>("a");
    var loadedN2 = db.Get<AotNullableItem>("b");
    Assert(loadedN1.Count == 5 && loadedN1.Score == 6.25 && loadedN1.When == nullableWhen && loadedN1.Duration is null, "AotNullableItem updated row");
    Assert(loadedN2.Count == 11 && loadedN2.Score is null && loadedN2.When == nullableWhen && loadedN2.Duration is null, "AotNullableItem replaced row");

    var provider =
#if NKKINSOFT_RAW
        "NkkinSoft.Sqlite.RawProvider";
#else
        "NkkinSoft.Sqlite (SQLitePCLRaw)";
#endif
    Console.WriteLine($"PASS: {checks} checks succeeded ({provider}, SQLite {sqliteVersion}, DynamicCodeCompiled={RuntimeFeature.IsDynamicCodeCompiled})");
}
finally
{
    foreach (var f in new[] { dbPath, dbPath + "-wal", dbPath + "-shm" })
        if (File.Exists(f)) File.Delete(f);
}

public enum AotKind { None, Alpha, Beta }

[StoreAsText]
public enum AotColor { Red, Green, Blue }

[GenerateTableMapping]
public sealed class AotItem
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }
    public string? Name { get; set; }
    public int? Maybe { get; set; }
    public long Big { get; set; }
    public double Score { get; set; }
    public bool Flag { get; set; }
    public DateTime When { get; set; }
    public TimeSpan Span { get; set; }
    public AotKind Kind { get; set; }
    public AotColor Color { get; set; }
    public Guid Key { get; set; }
    public byte[]? Data { get; set; }
    public decimal Price { get; set; }
    public int Initialized { get; set; } = 7;
}

[GenerateTableMapping]
public sealed class AotDoc
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }
    public string Tag { get; set; } = "";
    public byte[]? Embedding { get; set; }
}

[GenerateTableMapping]
public sealed class AotNullableItem
{
    [PrimaryKey]
    public string Id { get; set; } = "";
    public int? Count { get; set; }
    public double? Score { get; set; }
    public DateTime? When { get; set; }
    public TimeSpan? Duration { get; set; }
}
