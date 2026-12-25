# NkkinSoft.Sqlite

**A modern, fast SQLite ORM for .NET 10 and .NET 11, with source-generated mappings and AOT support.**

[![NuGet](https://img.shields.io/nuget/v/NkkinSoft.Sqlite.svg)](https://www.nuget.org/packages/NkkinSoft.Sqlite)
[![CI](https://github.com/Nkkinsoft/NkkinSqlite/actions/workflows/ci.yml/badge.svg)](https://github.com/Nkkinsoft/NkkinSqlite/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](#license)
[![.NET](https://img.shields.io/badge/.NET-10%20%7C%2011-512BD4.svg)](#supported-platforms)

NkkinSoft.Sqlite started as a fork of [sqlite-net](https://github.com/praeclarum/sqlite-net) and keeps its simple,
attribute-based API (`CreateTable<T>`, `Insert`, `Table<T>().Where(...)`). Underneath, it has been rebuilt for
speed and correctness. On the same machine and the same native SQLite, it reads an object by primary key
**8× faster than Microsoft.Data.Sqlite** and maps 1,000 rows **3× faster**. Its bulk inserts are faster than the
same loop written by hand against the raw SQLite API.

```csharp
using NkkinSqlite;

using var db = new SQLiteConnection("app.db");
db.CreateTable<Customer>();
db.Insert(new Customer { Name = "Ada" });
var ada = db.Table<Customer>().Where(c => c.Name == "Ada").First();
```

---

## Contents

- [Why NkkinSoft.Sqlite](#why-nkkinsoftsqlite)
- [Packages](#packages)
- [Quick start](#quick-start)
- [Defining tables](#defining-tables)
- [Querying with LINQ](#querying-with-linq)
- [Querying with SQL](#querying-with-sql)
- [Compiled queries and interceptors](#compiled-queries-and-interceptors)
- [Writing data: bulk operations and transactions](#writing-data-bulk-operations-and-transactions)
- [Async, the read pool and streaming](#async-the-read-pool-and-streaming)
- [Performance tuning](#performance-tuning)
- [Source generator, trimming and NativeAOT](#source-generator-trimming-and-nativeaot)
- [More features](#more-features)
- [Benchmarks](#benchmarks)
- [Migrating from sqlite-net-pcl](#migrating-from-sqlite-net-pcl)
- [Supported platforms](#supported-platforms)
- [Building and testing](#building-and-testing)
- [Credits](#credits)
- [License](#license)

---

## Why NkkinSoft.Sqlite

- **Fast where apps spend their time.** Statements are prepared once and cached. Each table type's row reader and
  writer is compiled once. Native calls go through raw pointers, without SafeHandle overhead. A by-id lookup takes
  about 0.6 µs and allocates 128 bytes; Microsoft.Data.Sqlite takes 4.9 µs and allocates 1,256 bytes.
  ([numbers](#benchmarks))
- **Correct LINQ.** Every value in a query becomes a bound parameter, and a query's SQL depends only on its shape,
  so translations are cached. `Contains`, `StartsWith` and `EndsWith` match `%` and `_` literally, and enums and
  dates follow your storage settings.
- **No reflection when you don't want it.** Add `[GenerateTableMapping]` and a source generator writes the
  mapping at build time, so trimmed and NativeAOT apps work. Other entities keep using the reflection path.
- **More than CRUD.** Compiled queries, bulk writes, a WAL read pool that serves reads in parallel with writes,
  async streaming, BLOB streams, vector search, FTS5, R\*Tree, JSON, migrations, backup and import/export, and
  metrics for OpenTelemetry.
- **Familiar.** Most sqlite-net code compiles after changing `using SQLite;` to `using NkkinSqlite;`.

## Packages

| Package | What it is |
|---|---|
| `NkkinSoft.Sqlite` | The ORM. Uses the standard `SQLitePCLRaw` interop and the `SQLite` native package (SQLite 3.55.0). **Start here.** |
| `NkkinSoft.Sqlite.SourceGenerators` | Optional. Generates table mappings at build time (`[GenerateTableMapping]`) and speeds up inline LINQ call sites (interceptors). |
| `NkkinSoft.Sqlite.Async` | A convenience package that references the ORM. `SQLiteAsyncConnection` is already in the core package. |
| `NkkinSoft.Sqlite.RawProvider` | The same ORM API built on `NkkinSoft.Sqlite.Raw`, a modernized fork of SQLitePCL.raw. Use **either** this **or** `NkkinSoft.Sqlite`, not both. |
| `NkkinSoft.Sqlite.Native.Tuned` | Optional. A faster build of the native `e_sqlite3` library (same features, tuned compiler options) for Windows, Linux and macOS. See [native/README.md](native/README.md). |

## Quick start

```powershell
dotnet add package NkkinSoft.Sqlite
dotnet add package NkkinSoft.Sqlite.SourceGenerators   # optional
```

No initialization call is needed: the native library loads when the first connection opens.

```csharp
using NkkinSqlite;

[Table("customers")]
public class Customer
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }

    [MaxLength(100), NotNull, Indexed]
    public string Name { get; set; } = "";

    [Unique, Collation("NOCASE")]
    public string? Email { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public Tier Tier { get; set; }

    [Ignore]
    public string DisplayName => $"{Name} <{Email}>";
}

[StoreAsText]                             // stored as 'Pro' instead of 1
public enum Tier { Free, Pro, Enterprise }
```

### Synchronous

```csharp
using var db = new SQLiteConnection("app.db");
db.CreateTable<Customer>();               // creates the table, or adds missing columns and indexes

var ada = new Customer { Name = "Ada", Email = "ada@example.com", Tier = Tier.Pro };
db.Insert(ada);                           // ada.Id is filled in

var pros = db.Table<Customer>()
             .Where(c => c.Tier == Tier.Pro && c.Name.StartsWith("A"))
             .OrderBy(c => c.Name)
             .ToList();

ada.Email = "ada@lovelace.dev";
db.Update(ada);

var same = db.Get<Customer>(ada.Id);      // throws if missing; Find<T> returns null instead
db.Delete(same);
```

### Asynchronous

`SQLiteAsyncConnection` serializes calls onto one connection. When the connection is idle, a call completes
synchronously without allocating. Methods return `ValueTask`.

```csharp
await using var db = new SQLiteAsyncConnection("app.db");
await db.CreateTableAsync<Customer>();

await db.InsertAsync(new Customer { Name = "Grace", Tier = Tier.Enterprise });

var customer = await db.FindAsync<Customer>(c => c.Name == "Grace");
var all      = await db.Table<Customer>().Where(c => c.Tier != Tier.Free).ToListAsync(db);
var count    = await db.Table<Customer>().CountAsync(db);
```

## Defining tables

Tables are plain classes with a public parameterless constructor. Public properties become columns unless they
have `[Ignore]`.

| Attribute | Effect |
|---|---|
| `[Table("name")]` | Table name (default: the class name). |
| `[Column("name")]` | Column name (default: the property name). |
| `[PrimaryKey]` | Primary key. An `int`/`long` primary key is SQLite's rowid. |
| `[AutoIncrement]` | `AUTOINCREMENT`: the id is assigned on insert and written back to the object. |
| `[Indexed]`, `[Indexed("name", order)]` | Index, optionally named and multi-column. |
| `[Unique]` | Unique index. |
| `[NotNull]` | `NOT NULL`. Violations throw `NotNullConstraintViolationException`, which carries the object. |
| `[MaxLength(n)]` | `varchar(n)` for strings. |
| `[Collation("NOCASE")]` | Column collation. |
| `[Check("expr")]` | `CHECK` constraint (repeatable). |
| `[ForeignKey(ReferencedTable = ..., ReferencedColumn = ..., OnDelete = "CASCADE")]` | Foreign-key constraint (enforced while `PRAGMA foreign_keys` is on). |
| `[StoreAsText]` (on an enum type) | Store the enum's name instead of its number. |
| `[Ignore]` | Not a column. |
| `[GenerateTableMapping]` | Generate the mapping at build time ([details](#source-generator-trimming-and-nativeaot)). |

```csharp
public class Order
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }

    [Indexed, ForeignKey(ReferencedTable = "customers", ReferencedColumn = "Id", OnDelete = "CASCADE")]
    public int CustomerId { get; set; }

    [Check("Total >= 0")]
    public decimal Total { get; set; }
}
```

**Supported member types:** all integer types, `bool`, `float`, `double`, `decimal`, `string`, `char`, `byte[]`,
`DateTime`, `DateTimeOffset`, `TimeSpan`, `Guid`, enums, and nullable versions of all of them.

**Dates** are stored as ticks by default, which is fast and sorts correctly. To store ISO-8601 text instead, open
the connection with `new SQLiteConnection(path, storeDateTimeAsTicks: false)`. `TimeSpan` behaves the same way
(`storeTimeSpanAsTicks`).

`CreateTable<T>` is safe to call at every start-up. It creates the table, or adds columns and indexes that are
missing. `CreateFlags` can make implicit primary keys or indexes. For anything beyond added columns, use
[migrations](#more-features).

## Querying with LINQ

`db.Table<T>()` returns a `TableQuery<T>` that is translated to SQL. Translation happens once per query shape:
every value (constants, captured variables, method results) is bound as a parameter, and the SQL is cached.

```csharp
int[] ids = [1, 2, 3];
var tiers = new[] { Tier.Pro, Tier.Enterprise };
string? search = "a";

var page = db.Table<Customer>()
    .Where(c => ids.Contains(c.Id) && tiers.Contains(c.Tier))
    .Where(c => search == null || c.Name.ToLower().Contains(search))
    .OrderByDescending(c => c.CreatedAt).ThenBy(c => c.Name)
    .Skip(0).Take(20)
    .ToList();

var first   = db.Table<Customer>().FirstOrDefault(c => c.Email == null);
var exists  = db.Table<Customer>().Any(c => c.Name.Length > 3);
var removed = db.Table<Customer>().Delete(c => c.Tier == Tier.Free);   // DELETE ... WHERE, returns the row count

var (sql, args) = db.Table<Customer>().Where(c => c.Id == 42).ToSqlWithArgs();   // see the SQL and values
```

**Supported in queries**

- Operators: `== != < <= > >= && || !`, arithmetic, `??`, `? :`.
- Nullable values: `.HasValue`, `.Value`. `== null` is translated to `IS NULL`.
- Strings: `Contains`, `StartsWith`, `EndsWith` (wildcards match literally), `ToUpper`, `ToLower`, `Trim`,
  `Length`, `string.IsNullOrEmpty`, `string.IsNullOrWhiteSpace`.
- Collections: `list.Contains(x.Column)` for arrays, `List<T>`, `HashSet<T>` and spans. The values are bound as one
  JSON parameter, so a list of any length uses one cached statement.
- `Math.Abs`, enums (as numbers or `[StoreAsText]` names), `DateTime`/`TimeSpan` comparisons.
- Ending a query: `ToList`, `First(OrDefault)`, `Single(OrDefault)`, `Count`, `Any`, `Delete`,
  `AsEnumerable` (streams rows), and async `ToListAsync(db)`, `CountAsync(db)`, `AnyAsync(db)`,
  `ToAsyncEnumerable(db)`.

A method that can't be translated throws `NotSupportedException` with its name. For those queries, use SQL.

## Querying with SQL

```csharp
// Positional parameters.
var byName = db.Query<Customer>("SELECT * FROM customers WHERE Name = ?", "Ada");
var total  = db.ExecuteScalar<int>("SELECT count(*) FROM customers");

// Interpolated SQL: every {value} becomes a bound parameter (injection-safe, no allocations);
// {name:id} writes a quoted identifier.
var name = "Ada";
var table = "customers";
var rows = db.QuerySql<Customer>($"SELECT * FROM {table:id} WHERE Name = {name}");
db.ExecuteSql($"UPDATE customers SET Tier = {nameof(Tier.Pro)} WHERE Name = {name}");

// Row readers: map straight from the statement into any type, no reflection, no intermediate objects.
var summaries = db.Query("SELECT Id, Name FROM customers WHERE Tier = ?",
    static row => new CustomerSummary(row.GetInt32(0), row.GetString(1)), "Pro");

// Prepared statements: prepare once, bind with real types (no boxing), run many times.
using var lookup = db.Prepare("SELECT Name FROM customers WHERE Id = ?");
var found = lookup.Bind(1, 1).ExecuteScalar<string>();
```

`Query<T>` maps columns to properties by name, so it works for any class or record with settable properties, and
for value tuples (by position). `SQLiteRow` is an allocation-free `ref struct` with typed getters (`GetInt32`,
`GetString`, `GetDateTime`, `IsNull`, ...) and zero-copy `GetUtf8`/`GetBlob` spans.

Every method has an async version on `SQLiteAsyncConnection` (`QueryAsync`, `ExecuteSqlAsync`,
`QuerySqlAsync`, ...).

## Compiled queries and interceptors

A **compiled query** translates a LINQ query once and then only binds new arguments. It is the fastest way to run a
LINQ query you use often: a by-id lookup takes 0.72 µs, 7× faster than Microsoft.Data.Sqlite.

```csharp
// Create once (for example as static fields) and reuse.
static readonly SQLiteCompiledQuery<int, Customer?> CustomerById =
    SQLiteCompiledQuery.Create((SQLiteConnection db, int id) =>
        db.Table<Customer>().Where(c => c.Id == id).FirstOrDefault());

static readonly SQLiteCompiledQuery<Tier, int, List<Customer>> TopByTier =
    SQLiteCompiledQuery.Create((SQLiteConnection db, Tier tier, int take) =>
        db.Table<Customer>().Where(c => c.Tier == tier).OrderBy(c => c.Name).Take(take).ToList());

var ada  = CustomerById.Invoke(db, 1);
var pros = TopByTier.Invoke(db, Tier.Pro, 10);
var same = await CustomerById.InvokeAsync(asyncDb, 1);   // uses the read pool when it's enabled
```

Compiled queries take 0 to 3 arguments and end in `ToList`, `First(OrDefault)`, `Single(OrDefault)`, `Count`, `Any`
or `Delete`. A query the translator can't handle fails at `Create`, not on first use.

**Interceptors** give ordinary inline queries most of this speed without any code change. With the
`NkkinSoft.Sqlite.SourceGenerators` package referenced, each `db.Table<T>()...First()`-style call site stores its
translation in a static field, skipping even the cache lookup (by-id LINQ 1.57 → 1.14 µs). Results are identical with
or without them. They are on by default; to turn them off:

```xml
<PropertyGroup>
  <NkkinSqliteInterceptors>false</NkkinSqliteInterceptors>
</PropertyGroup>
```

## Writing data: bulk operations and transactions

```csharp
var customers = Enumerable.Range(1, 1000).Select(i => new Customer { Name = $"c{i}" }).ToList();
db.InsertAll(customers);                  // one transaction, up to 50 rows per statement, ids written back
foreach (var c in customers) c.Tier = Tier.Pro;
db.UpdateAll(customers);

db.RunInTransaction(() =>
{
    db.Insert(new Customer { Name = "inside" });
    db.Execute("UPDATE customers SET Tier = ? WHERE Name = ?", "Enterprise", "inside");
});                                       // committed; rolled back if the delegate throws

var savepoint = db.CreateSavepoint();
db.Insert(new Customer { Name = "maybe" });
db.RollbackToSavepoint(savepoint);
db.ReleaseSavepoint(savepoint);
```

- `InsertAll`, `InsertOrReplaceAll` and `UpdateAll` write up to 50 rows per SQL statement: 1,000 rows take about
  0.3 ms, 3.5× faster than Microsoft.Data.Sqlite. Batching is only used where the result is guaranteed to be the
  same as row by row. If a batch fails, it is replayed row by row, so you get the same exception for the same row
  as without batching.
- Transactions nest. The outermost level uses `BEGIN`/`COMMIT` and inner levels use savepoints. A transaction you
  open yourself with SQL is detected and joined.
- `RunWithRetry` retries on `SQLITE_BUSY`/`SQLITE_LOCKED`. `RunInTransaction(TransactionOptions.Immediate, ...)` and
  `BeginTransaction(options)` select the transaction type (`Deferred`, `Immediate`, `Exclusive`).
  `GetTransactionState()` tells you whether a transaction is open.
- Constraint failures throw typed exceptions: `UniqueConstraintViolationException`,
  `ForeignKeyConstraintViolationException`, `NotNullConstraintViolationException`, `DatabaseLockedException`, all
  derived from `SQLiteException`.

## Async, the read pool and streaming

```csharp
await using var db = new SQLiteAsyncConnection("app.db");
await db.ApplyPerformanceProfileAsync(SQLitePerformanceProfile.Balanced);   // WAL, synchronous=NORMAL, ...
await db.EnableReadPoolAsync(maxReaders: 4);                                 // reads run beside writes

await foreach (var customer in db.QueryStreamAsync<Customer>("SELECT * FROM customers ORDER BY Id"))
{
    // rows are read as you go; with the read pool the writer stays free meanwhile
}

await foreach (var c in db.Table<Customer>().Where(c => c.Id > 90).ToAsyncEnumerable(db))
{
}
```

**The read pool** (WAL databases) keeps up to `maxReaders` read-only connections. Async reads are served from them
in parallel with writes and with each other: 4 workers reading together get 3.7× the throughput of one connection.
Routing is automatic. Writes, reads inside a write transaction, and reads that need the writer (for example TEMP
tables) go to the writer connection.

## Performance tuning

| Setting | What it does |
|---|---|
| `db.ApplyPerformanceProfile(SQLitePerformanceProfile.Balanced)` | WAL journal, `synchronous=NORMAL`, in-memory temp storage, 16 MB page cache, 256 MB memory-mapped I/O. The setting SQLite recommends for most apps: a crash never corrupts the file, and a power loss can lose only the last transactions. Small autocommit writes go from ~320 µs to ~7 µs. |
| `SQLitePerformanceProfile.HighThroughput` | `Balanced` plus `synchronous=OFF`. For caches and data you can rebuild. |
| `db.Optimize()` | Runs `PRAGMA optimize`. Call it before closing a long-lived connection. |
| `db.StatementCacheSize` | Prepared statements kept per connection (default 128; 0 disables the cache). |
| `NkkinSoft.Sqlite.Native.Tuned` | A faster native SQLite with the same features: 10–40% less time per call, depending on the workload. |

Tips: batch writes in a transaction (or use `InsertAll`), use compiled queries or interceptors for hot LINQ queries,
use row readers or `Prepare` for the hottest SQL, and enable the read pool for concurrent async reads.

## Source generator, trimming and NativeAOT

Add the `NkkinSoft.Sqlite.SourceGenerators` package and mark entities:

```csharp
[GenerateTableMapping]
public class Customer { /* same attributes as before */ }
```

The generator writes the mapping, typed row readers and binders at build time, and registers them through a module
initializer. Behaviour is identical to the reflection path, which still handles every type without the attribute.

- **JIT apps** (the normal case): generated entities use the same compiled fast paths as reflected ones.
- **Trimmed / NativeAOT apps:** the libraries are `IsAotCompatible` and verified end-to-end with `PublishAot=true`
  for both `NkkinSoft.Sqlite` and `NkkinSoft.Sqlite.RawProvider` in `tests/NkkinSqlite.AotSmokeTest` (zero trim/AOT
  warnings). Mark every entity with `[GenerateTableMapping]`. When dynamic code isn't available, the library reads,
  inserts, and updates rows through the generated code, with no reflection.
- The generator targets `netstandard2.0` and needs a compiler from the .NET 10 SDK or Visual Studio 2022 17.14+.

## More features

| Feature | API |
|---|---|
| **BLOB streams** | `db.OpenBlob<Document>(d => d.Content, rowId, writable: true)` returns a `Stream` over SQLite's incremental BLOB I/O. It reads, writes and seeks without loading the whole value. |
| **Vector search** | `db.EnableVectorFunctions()`, then `db.VectorSearch<T>(x => x.Embedding, query, k, SQLiteVectorMetric.Cosine, filter)`. SIMD `vec_cosine`/`vec_dot`/`vec_l2` over float32 BLOBs; `SQLiteVector.ToBlob/FromBlob`. |
| **Full-text search** | `Fts5Extensions.CreateFts5Table(...)`, `db.Fts5Search<T>(table, "query")`, `Fts5SearchWithRank`, `Highlight`, `Snippet`. |
| **Spatial (R\*Tree)** | `RTreeExtensions.CreateRTreeTable(...)`, `db.InsertBoundingBox2D(...)`, `db.QueryIntersect2D(...)`, `QueryNearPoint2D`. |
| **JSON** | `JsonExtensions.JsonExtract/JsonSet/JsonArrayLength/...` over SQLite's JSON functions. |
| **Import / export** | `db.ExportToSql`, `ExportToJson`, `ExportTableToCsv`, `ExportAllToCsv`, `ExportSchema`, and `ImportFromSql`, `ImportFromJson`, `ImportCsv`. Output doesn't depend on regional settings. |
| **Backup** | `db.Backup(path, progress: ...)`, `BackupAsync`, `BackupToStream`, `Restore`, `IncrementalBackup`, `VerifyBackup`. |
| **Migrations** | `new MigrationManager(db).AddMigration(1, "description", upSql, downSql).Migrate()`, plus `Rollback`, `RollbackTo`, `GetHistory`, `Validate`. |
| **Encryption** | `db.SetEncryptionKey(key)`, `ReKey`, `IsEncrypted`. Needs a SQLCipher-compatible native library. The standard `e_sqlite3` does not encrypt. |
| **Change tracking** | `db.Attach(entity)` returns a `ChangeTracker<T>` with `HasChanges`, `GetChanges()`, `AcceptChanges()`, `RejectChanges()`. |
| **Connection pool** | `"app.db".CreatePool(maxPoolSize: 10)`, then `pool.Use(db => ...)` / `UseAsync`. Caps simultaneous leases; `AcquireAsync` supports cancellation while waiting. Return each lease before acquiring another if the pool is full. Returned transactions are rolled back. |
| **Metrics** | Meter `"NkkinSqlite"` (`SQLiteMetrics.MeterName`): statements prepared, cache hits, LINQ translations, transactions, read-pool traffic. Works with OpenTelemetry and `dotnet-counters`. `db.GetStatistics()` adds SQLite's page-cache and memory counters. |

```csharp
db.EnableVectorFunctions();
var nearest = db.VectorSearch<Document>(d => d.Embedding, [0.0f, 1.0f, 0.0f], k: 5,
    metric: SQLiteVectorMetric.Cosine, filter: d => d.Title != "draft");

db.Backup("backup.db");
db.ExportToJson("dump.json");

new MigrationManager(db)
    .AddMigration(1, "add notes", "ALTER TABLE customers ADD COLUMN Notes TEXT", "ALTER TABLE customers DROP COLUMN Notes")
    .Migrate();
```

## Benchmarks

Median µs per operation, lower is better. All contenders ran on the same machine, runtime (`.NET 11.0.1`) and native
SQLite (`3.55.0`). `SQLitePCLRaw` is the same work written by hand against the low-level API; `Dapper` runs on
`Microsoft.Data.Sqlite`.

| Workload | NkkinSoft.Sqlite | RawProvider | sqlite-net-pcl | Dapper | Microsoft.Data.Sqlite | SQLitePCLRaw (raw) |
|---|---:|---:|---:|---:|---:|---:|
| Point read (scalar) | **0.541** | 0.545 | 3.57 | 6.80 | 5.61 | 3.18 |
| Get object by primary key | **1.071** | 1.096 | 21.00 | 16.23 | 12.47 | 8.54 |
| Map 128 rows (2 columns) | 22.5 | **22.2** | 67.4 | 106.3 | 77.1 | 39.0 |
| Map 1,000 rows (7 columns, text/null) | 578 | **574** | 1,401 | 2,499 | 1,818 | 970 |
| Single-row update | 1.87 | **1.79** | 5.71 | 8.62 | 7.45 | 5.38 |
| `InsertAll` 1,000 rows | 497 | **390** | 1,619 | — | 2,086 | 1,112 |
| `UpdateAll` 1,000 rows (7 columns) | 1,049 | **903** | 7,860 | 8,363 | 3,332 | 1,301 |
| LINQ `Where(x => x.Id == id).First()` | 3.06 | **2.72** | 25.44 | — | 11.83 | 8.28 |
| Compiled query by id | 1.31 | **1.19** | — | — | 11.77 | 8.67 |
| Async get object by primary key | 1.31 | **1.24** | — | 16.91 | 10.37 | 8.56 |

Linux x64, .NET 11.0.1, SQLite 3.55.0 (`results-v2.0.0.txt`). Your PC's absolute numbers will differ, but the ratios
carry over. **[BENCHMARKS.md](BENCHMARKS.md)** has every workload, allocation counts (`0 B` on scalar reads, updates,
async reads, and `InsertAll`), and every optimization round side by side, plus how to run the benchmarks yourself.

## Migrating from sqlite-net-pcl

Most code moves over unchanged. The differences:

| sqlite-net-pcl | NkkinSoft.Sqlite |
|---|---|
| `using SQLite;` | `using NkkinSqlite;` |
| Async methods return `Task` | They return `ValueTask`. `await` works the same, but don't await the same `ValueTask` twice, or call `.Result` on an unfinished one. Use `.AsTask()` if you need a `Task`. |
| `asyncDb.Table<T>().ToListAsync()` | `asyncDb.Table<T>().ToListAsync(asyncDb)`. Async query terminals take the async connection. |
| LINQ bound captured variables as column names (a captured `id` in `x.Id == id` matched every row) | Values are always parameters. Queries that silently returned too many rows now return the right ones. |
| `Contains`/`StartsWith` treated `%` and `_` in values as wildcards | They match literally. |
| `Query<T>` could return partial results when a step failed | The error is raised as `SQLiteException`. |
| `TableQuery.ToSql()` inlined values | It returns parameterized SQL. `ToSqlWithArgs()` also returns the values. |
| Targets netstandard2.0 | Targets net10.0 and net11.0. |

The database file format is unchanged. NkkinSoft.Sqlite opens databases created by sqlite-net and the other way
round, with the same table layout and the same date storage (ticks by default).

## Supported platforms

- **.NET:** net10.0 and net11.0 (C# 15). The source generator targets netstandard2.0.
- **Native SQLite:** 3.55.0 from the `SQLite` NuGet package, on every runtime identifier that package includes.
- **Tuned native package:** win-x64/x86/arm64, linux-x64/arm64, linux-musl-x64 and osx-x64/arm64. Other runtimes
  keep the stock library.
- Tested on Windows, Linux and macOS in CI, for both providers and both runtimes.

## Building and testing

```powershell
git clone https://github.com/Nkkinsoft/NkkinSqlite.git
cd NkkinSqlite
dotnet build NkkinSqlite.sln -c Release
dotnet test tests\NkkinSqlite.Tests -c Release                      # net10.0 + net11.0
dotnet test tests\NkkinSqlite.Tests -c Release -p:UseNkkinRaw=true  # against the RawProvider build
.\clean.ps1                                                         # delete bin/obj/TestResults
```

Requires the .NET 11 SDK; open `NkkinSqlite.sln` in a Visual Studio version that supports it. The code samples in this README are compiled and run by `tests/NkkinSqlite.Tests/ReadmeSamplesTests.cs`.

Other documents: [CHANGELOG.md](CHANGELOG.md) · [BENCHMARKS.md](BENCHMARKS.md) ·
[PERFORMANCE-AUDIT.md](PERFORMANCE-AUDIT.md) (findings and measurements per round) ·
[native/README.md](native/README.md) (building the tuned native library).

## Credits

NkkinSoft.Sqlite is a derivative work of two open-source projects:

- **[sqlite-net](https://github.com/praeclarum/sqlite-net)** by Frank A. Krueger and contributors, under the
  [MIT License](https://github.com/praeclarum/sqlite-net/blob/master/LICENSE.txt). The ORM and its public API come from it.
- **[SQLitePCL.raw](https://github.com/ericsink/SQLitePCL.raw)** by Eric Sink and contributors, under the
  [Apache License 2.0](https://github.com/ericsink/SQLitePCL.raw/blob/master/LICENSE.TXT). It is the interop layer
  `NkkinSoft.Sqlite` uses, and `NkkinSoft.Sqlite.Raw` is a fork of it.

SQLite itself is in the public domain ([sqlite.org](https://sqlite.org)).

## License

MIT for NkkinSoft.Sqlite. The forked interop layer (`NkkinSoft.Sqlite.Raw`) keeps SQLitePCL.raw's Apache 2.0 license.
