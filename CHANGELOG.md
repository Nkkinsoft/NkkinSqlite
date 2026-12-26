# Changelog

All notable changes to NkkinSoft.Sqlite (ORM), NkkinSoft.Sqlite.Async, NkkinSoft.Sqlite.SourceGenerators and
NkkinSoft.Sqlite.Raw (native interop fork). Measurements and methodology: `PERFORMANCE-AUDIT.md`.

## NkkinSoft.Sqlite 2.1.0 / NkkinSoft.Sqlite.Raw 1.3.1

### Changed (behaviour)
- **`SQLiteConnectionPool` now caps simultaneous leases at `maxPoolSize`.** Before, an acquisition beyond the cap opened an extra connection; now it waits until a lease is returned (`AcquireAsync` honours its cancellation token while waiting). Code that holds a lease while acquiring another one from a full pool now waits forever: return the first lease before acquiring again, or raise `maxPoolSize`.
- A returned lease is rolled back to autocommit, including transactions started with raw `BEGIN`. A connection that can't be reset is closed instead of reused.
- A bare database path (`"app.db".CreatePool()`) is accepted as documented, and `SQLiteConnectionString.CreatePool()` keeps the typed open flags and options.

### Fixed
- `SQLitePreparedQuery`: every `Bind` overload now records its binding, so a reset clears values bound through the direct `int`/`long`/`double`/`string` paths; binding on a closed connection or detached statement throws `ObjectDisposedException`.
- `SQLiteConnectionPool`: idle connections are reused most-recent-first, so surplus connections left after a burst now close after the idle timeout instead of being kept alive by round-robin reuse. The idle check runs as often as the idle timeout (between 50 ms and 1 minute) on a monotonic clock. Opening a new native connection no longer blocks returns and reuse of idle connections.
- `SQLiteConnectionPool` closes discarded connections (expired, broken, or idle at disposal) and rolls back a leftover transaction outside its lock, so a slow close (for example a WAL checkpoint) or rollback no longer blocks other leases. A connection that fails to close no longer throws on the idle-cleanup timer thread, where it would have ended the process.
- Releasing a lease checks for a leftover transaction through the direct native path when available. Warm acquire + release: 131 ns → 89 ns, 0 bytes allocated (linux-x64, .NET 11, SQLitePCLRaw provider).
- **`NkkinSoft.Sqlite.Raw` 1.3.1** adds `sqlite3_get_autocommit`, which `NkkinSoft.Sqlite.RawProvider` 2.1.0 calls when a lease is returned; publish Raw 1.3.1 before RawProvider 2.1.0.

## NkkinSoft.Sqlite 2.0.2

### Fixed
- **Source Generator (`NkkinSoft.Sqlite.SourceGenerators`):** fixed `error CS0136` (`A local or parameter named 'v_<N>' cannot be declared in this scope`) when `[GenerateTableMapping]` is applied to entities with nullable value-type properties (`int?`, `double?`, `DateTime?`, `TimeSpan?`, etc.). Generated `BindInsert` now isolates the `replacing` and non-replacing paths into `if` / `else` sibling blocks and emits branch-prefixed pattern variable names (`v_r_<N>`, `v_i_<N>`, `v_u_<N>`).
- Added unit tests (`GeneratedMappingTests`) and NativeAOT smoke tests (`AotSmokeTest`) covering both `AutoIncrement` and manual primary-key entities with multiple nullable value-type columns across `Insert`, `InsertOrReplace`, `InsertAll`, `Update`, `UpdateAll`, and generated readers.

## NkkinSoft.Sqlite 2.0.1 / NkkinSoft.Sqlite.Native.Tuned 3.55.0

### NativeAOT & Trimming
- **Zero-warning `PublishAot=true` builds across both providers:** resolved 28 whole-program ILC trim/AOT warnings across `SQLiteConnection`, `SQLiteCommand`, `SQLiteAsyncConnection`, `SQLiteConnection.Bulk`, `TableMapping`, `RowMaterializer`, `FastColumnSetter`, and `QueryTemplate`.
  - Replaced `Activator.CreateInstance` with `Expression.Default` in `RowMaterializer` and `Nullable<T>` constructor lookup with `Expression.Convert` in `FastColumnSetter`.
  - Short-circuited legacy `AppDomain` assembly scanning in `TableMapping` when `RuntimeFeature.IsDynamicCodeCompiled` is `false`, and switched `TableMapping.GetPublicMembers` to `GetProperties(Public | Instance | DeclaredOnly)`.
  - Removed stale `[RequiresDynamicCode]` / `[RequiresUnreferencedCode]` attributes on `CreateTable`, `GetMapping`, and `SQLiteCommand` query methods so `[GenerateTableMapping]` consumers compile cleanly under `TreatWarningsAsErrors`.
- **End-to-end NativeAOT smoke test (`tests/NkkinSqlite.AotSmokeTest`):** added and wired into CI for both `NkkinSoft.Sqlite` and `NkkinSoft.Sqlite.RawProvider` (28 runtime checks verified with `DynamicCodeCompiled=False`, ~4.2–4.3 MB self-contained native binaries).

### Native Package & CI
- **First release of `NkkinSoft.Sqlite.Native.Tuned` `3.55.0`** across all 8 RIDs (`win-x64`, `win-x86`, `win-arm64`, `linux-x64`, `linux-arm64`, `linux-musl-x64`, `osx-arm64`, `osx-x64`), with Linux glibc binaries built against Ubuntu 22.04 (`glibc 2.35`) and verified against the full 306-test suite in CI.
- Fixed MSVC `win-arm64` tuned builds in `native/build.ps1` (`/FI malloc.h /Dalloca=_alloca`).
- Fixed `NU1603` restore warnings in `NkkinSqlite.ProviderBenchmarks` and upgraded CI workflow actions to Node 24.

### Benchmarks & Documentation
- Added `Dapper` (`2.1.100`) to `NkkinSqlite.ComparisonBenchmarks` alongside `sqlite-net-pcl` (`1.11.285`), `Microsoft.Data.Sqlite` (`11.0.1`), and raw `SQLitePCLRaw` (`3.0.5`), and recorded fresh 9-round `.NET 11.0.1` / SQLite `3.55.0` results in `BENCHMARKS.md`, `PERFORMANCE-AUDIT.md`, and `README.md`.

## NkkinSoft.Sqlite 2.0.0 / NkkinSoft.Sqlite.Raw 1.3.0

### Highlights
- **Promoted to stable `2.0.0`** (`NkkinSoft.Sqlite`, `NkkinSoft.Sqlite.Async`, `NkkinSoft.Sqlite.RawProvider`, `NkkinSoft.Sqlite.SourceGenerators`) and **`1.3.0`** (`NkkinSoft.Sqlite.Raw`).
- **Native interop (`NkkinSoft.Sqlite.Raw`):** `[SkipLocalsInit]` on `sqlite3_prepare_v2`, `sqlite3_prepare_v3`, `sqlite3_bind_text` (`ArrayPool` rent for large strings, static empty-byte fast path), and `sqlite3_bind_parameter_index`; `[SuppressGCTransition]` on trivial UDF accessors and `sqlite3_column_bytes_cached`; explicit C# 15 / .NET 11 targets.
- **ORM, Async & Prepared Queries:** lock-free `SQLitePreparedQuery` with direct typed `Bind(int, int/long/double/string?)` and parameterless `Execute()`/`ExecuteScalar<T>()`; unboxed `int`/`long` async overloads on `SQLiteAsyncConnection` (`0 B` on async point reads); hoisted compiled row materializer loop; single-entry lock-free default mapping cache; `IList` reusable-statement bulk batching (`0 B` on `InsertAll`).
- **LINQ & Source Generators:** cached `IN (?, …)` parameter lists for small `Contains` collections (`0–8` items) with `[ThreadStatic]` scratch argument buffers on synchronous queries; reflection-free NativeAOT `BindInsert`, `BindUpdate`, and `TrySetAutoIncPk` in `TableMappingGenerator`.
- **Comparison Benchmarks:** added head-to-head `sqlite-net-pcl` (`1.11.285`) coverage alongside `Microsoft.Data.Sqlite` and raw `SQLitePCLRaw`.

## NkkinSoft.Sqlite 2.0.0-preview.5

### Dependencies
- **Removed the deprecated `SQLitePCLRaw.lib.e_sqlite3` 2.1.x** (flagged by NuGet for a high-severity vulnerability).
  It came in through the comparison benchmarks' old `Microsoft.Data.Sqlite` 9.0.0 and `sqlite-net-pcl` 1.9.172, now
  11.0.1 and 1.11.285. sqlite-net's own copy of e_sqlite3 is excluded, so every library in the comparison runs on the
  same SQLite.
- Native SQLite **3.55.0** (`SQLite` package; the bundle alone resolved 3.53.4), also for the raw provider.
  `NkkinSoft.Sqlite.Native.Tuned` follows: 3.55.0.
- Tests: NUnit 5.0.0 (async assertions are now awaited), NUnit3TestAdapter 6.4.0, Microsoft.NET.Test.Sdk 18.12.0.
- BenchmarkDotNet 0.15.8, Microsoft.Data.Sqlite.Core 11.0.1, Microsoft.CodeAnalysis.Analyzers 3.11.0.
- `Microsoft.CodeAnalysis.CSharp` stays at 4.14.0 on purpose: a source generator only loads in compilers at least as
  new as the Roslyn it references, and 4.14 is the oldest with the interceptor API.

### Performance
- **`InsertAll` / `InsertOrReplaceAll` insert up to 50 rows per statement** inside the transaction: 1,000 rows
  770 → 332 µs, 2.4× faster than the same loop hand-written with SQLitePCLRaw and 3.8× faster than
  Microsoft.Data.Sqlite. Auto-increment ids are still written back to every object.
- **`UpdateAll` updates up to 50 rows per statement** (`UPDATE … FROM (VALUES …)`): 1,000 rows of 7 columns in
  711 µs (SQLitePCLRaw by hand 819, Microsoft.Data.Sqlite 1,770).
- `Update(obj)` binds through a compiled, boxing-free binder (the one inserts use) instead of an `object[]`.
- Every bound string is faster: the UTF-8 stack buffer is no longer zero-filled on each bind (`[SkipLocalsInit]`).
  This alone took 1,000-row `InsertAll` from 413 to 293 µs in the micro-benchmark.
- **`[GenerateTableMapping]` entities were read 2× slower than plain entities on JIT runtimes** (1,000 rows 698 vs
  327 µs, `Find` 1.05 vs 0.62 µs; inserts and updates also took the boxed path), because generated columns carried
  no member for the compiled readers. They now get the same compiled readers and binders.
- NativeAOT (generated) reader: one call per row instead of one per column, a straight-line path for `SELECT *`, and
  `SQLiteRow.GetDateTime` reads ticks directly: 505 → 421 µs per 1,000 rows.

### Behaviour
- Batching runs only inside a transaction (the default for these methods) and only where results cannot change:
  plain `INSERT`, `INSERT OR REPLACE` on tables without an auto-increment key, and for auto-increment keys only on
  `AUTOINCREMENT` tables without triggers (rows of one statement then get consecutive rowids). Anything else, and
  `runInTransaction: false` outside a transaction, keeps the row-by-row path.
- A failing batch is replayed row by row, so the exception (including `NotNullConstraintViolationException` with the
  object) and the partial progress are the same as before. `UpdateAll` batches that repeat a key are replayed in order
  (last write wins). `TableChanged` still fires once per row.

### Added
- `ISQLiteGeneratedMapping.ReadRow` (default implementation; the generator overrides it).

### Fixed
- LINQ `array.Contains(x.Enum)` threw `NotSupportedException` when compiled with C# 14: for types that aren't
  `IEquatable<T>` (enums), the compiler picks `MemoryExtensions.Contains(span, value, comparer = null)`, which the
  translator now accepts.
- A compiled query with an array parameter used in `Contains` threw `InvalidProgramException` under C# 14 (the array
  arrives as a `ReadOnlySpan<T>`, which can't be boxed). The array itself is bound now.
- `ExportToSql` wrote `float`/`decimal` values (and other formattable values) with the current culture, so on
  comma-decimal systems `1.5` became `1,5` and the export could not be imported. All literals are culture-invariant now.

### Documentation
- New `README.md` covering every feature, with samples that are compiled and run by `ReadmeSamplesTests`.
- New `BENCHMARKS.md`: all optimization rounds side by side, and how to run the benchmarks in Visual Studio.
- The original project brief moved to `docs/PROJECT-BRIEF.md`.

## NkkinSoft.Sqlite 2.0.0-preview.4 / NkkinSoft.Sqlite.Native.Tuned 3.54.1 (new)

### Performance
- **LINQ translation cache.** A query's SQL now depends only on its shape: every value (constants, captured variables,
  method results) is a parameter. Translations are cached per table by query structure, so a query built repeatedly
  from the same code is translated once. `Where(x => x.Id == id).First()`: 2.03 → 1.78 µs, 1,976 → 1,128 B allocated.
- **Compiled queries** (`SQLiteCompiledQuery.Create`): translate once, bind arguments with their real type, reuse the
  prepared statement. By-id lookup: **0.69 µs**, 7.4× faster than the same lookup hand-written with
  Microsoft.Data.Sqlite and 5.2× faster than hand-written SQLitePCLRaw.
- **Query interceptors** (source generator): inline `db.Table<T>()…First()` call sites keep their translation in a
  static field, skipping even the cache lookup: by-id LINQ 1.57 → 1.14 µs. On by default with the generator package;
  `<NkkinSqliteInterceptors>false</NkkinSqliteInterceptors>` turns them off.
- `First/FirstOrDefault` on LINQ queries read one row directly instead of building a list.
- `Contains` lists are bound as one JSON array (`IN (SELECT value FROM json_each(?))`): one prepared statement for
  every list length and no parameter-count limit. 3-id lookup: 5.7 µs vs 9.9 µs with Microsoft.Data.Sqlite.

### Added
- `SQLiteCompiledQuery.Create((SQLiteConnection db, int id) => db.Table<T>().Where(...).FirstOrDefault())` with 0–3
  arguments; terminals `ToList`, `First(OrDefault)`, `Single(OrDefault)`, `Count`, `Any`, `Delete`; `Invoke(db, …)` and
  `InvokeAsync(asyncDb, …)` (uses the read pool when enabled). Unsupported shapes fail at `Create`.
- **Streaming:** `SQLiteAsyncConnection.QueryStreamAsync<T>(sql, args)` (entities or a row reader) and
  `TableQuery<T>.ToAsyncEnumerable(asyncDb)`. With the read pool enabled the stream runs on a pooled reader, so the
  writer stays free during enumeration.
- **Blob streams:** `db.OpenBlob(table, column, rowid, writable)` / `db.OpenBlob<T>(x => x.Data, rowid)` return a
  `Stream` over SQLite's incremental blob I/O (read/write/seek/`Reopen(rowid)`) without loading the value.
- **Metrics:** meter `"NkkinSqlite"` (statements prepared, statement-cache hits, LINQ translations and cache hits,
  transactions committed/rolled back, read-pool reads/fallbacks, connections opened) for OpenTelemetry or
  `dotnet-counters`; `db.GetStatistics()` adds SQLite's page-cache hit/miss/write and memory counters.
- **Vector search:** `db.EnableVectorFunctions()` registers SIMD `vec_cosine`, `vec_dot`, `vec_l2` over float32 BLOBs;
  `db.VectorSearch<T>(x => x.Embedding, query, k, metric, filter)` returns the k nearest rows with scores;
  `SQLiteVector.ToBlob/FromBlob`.
- **`NkkinSoft.Sqlite.Native.Tuned`** package: the `tuned` e_sqlite3 for win-x64/x86/arm64, linux-x64/arm64,
  linux-musl-x64 and osx-arm64/x64 (glibc 2.31+). Referencing it replaces the stock binary for those RIDs only;
  `<NkkinSqliteUseTunedNative>false</NkkinSqliteUseTunedNative>` opts out. CI builds, tests and packs it.

### Changed
- `ToSql()` output: equality against a value that can be null is written `x IS ?` (SQLite uses indexes for `IS` exactly
  as for `=`), `!=` as `(x IS NOT ? AND x IS NOT NULL)`, and `Contains` as `x IN (SELECT value FROM json_each(?))`.
  Results are unchanged.
- The source generator references Microsoft.CodeAnalysis.CSharp 4.14 (the compiler in the .NET 9.0.300+ and .NET 10
  SDKs, Visual Studio 17.14+).

### Fixed
- Interceptors are never applied inside expression trees (for example a compiled query's lambda), where the compiler
  would otherwise put the interceptor into the tree.

## NkkinSoft.Sqlite 2.0.0-preview.3 / NkkinSoft.Sqlite.Raw 1.2.0

### Fixed (correctness)
- **LINQ: captured variables were translated as column names.** `Table<T>().Where(x => x.Id == id)` produced
  `"Id" = "id"`, which SQLite resolves to the `Id` column, so the predicate was always true and **every row matched**.
  The same happened for captured strings, and captured collections threw. Predicates are now parameterized: values are
  evaluated once and bound as `?` with the connection's conversion rules.
- LINQ `Contains/StartsWith/EndsWith` treated `%` and `_` in the value as wildcards; they now match literally.
- LINQ enum comparisons on `[StoreAsText]` enums compared against the integer value; they now bind the name.
- LINQ date comparisons ignored `storeDateTimeAsTicks: false`.
- Source generator: generated code did not compile for many entities: nullable reference members (`typeof(string?)`),
  `TimeSpan`/`Guid`/enum members, and any entity in a project using the RawProvider package.
- Source generator: generated mappings were found by type-name reflection, which NativeAOT trimming removes. They are now
  registered by a generated `[ModuleInitializer]`.

### Performance
- `RunInTransaction` (and the new bulk APIs) open the outermost transaction with `BEGIN` instead of `SAVEPOINT`. SQLite
  journals every page twice under a savepoint, so bulk writes are ~25–30% faster.
- LINQ `First/FirstOrDefault/Single` add `LIMIT 1/2`, `Any()` uses `EXISTS`, `Take/Skip` are inlined as integer literals
  (a bound `LIMIT ?` makes SQLite re-prepare the statement on every bind), and each predicate is analyzed in one pass:
  `Where(x => x.Id == id).First()` went from 9.2 µs to 2.1 µs.
- Async API: methods complete synchronously without allocation when the connection is idle; `GetAsync` no longer adds a
  second state machine.
- Statement cache: `System.Threading.Lock`, a reference-identity fast slot (no SQL hashing for literal SQL), and span-keyed
  lookups.
- `params ReadOnlySpan<object?>` overloads remove the argument array from every `Execute/Query/ExecuteScalar` call.
- `FindWithQuery` stops after the first row.
- Native interop: `SuppressGCTransition` on trivial accessors; pointer-based calls in the ORM hot path.

### Added
- **WAL read pool:** `SQLiteAsyncConnection.EnableReadPoolAsync(maxReaders)` serves reads from read-only connections in
  parallel with writes (3.7× read throughput with 4 workers in the benchmark). Statements that write
  (`sqlite3_stmt_readonly`), reads inside a writer transaction, and reads that need writer-only objects (TEMP tables)
  are routed to the writer automatically.
- **Row readers:** `db.Query(sql, static row => new Dto(row.GetInt32(0), row.GetString(1)), args)`, plus async and
  interpolated variants. `SQLiteRow` is an allocation-free `ref struct` with typed getters and zero-copy `GetUtf8`/`GetBlob`.
- **Prepared queries:** `using var q = db.Prepare(sql); q.Bind(1, id).ExecuteScalar<string>()` with boxing-free `Bind<T>`,
  named parameters and `Query/FirstOrDefault/Execute`.
- **Interpolated SQL:** `ExecuteSql`, `QuerySql<T>`, `ExecuteScalarSql<T>`, `FindWithQuerySql<T>`, `QueryScalarsSql<T>` (+ async).
  They are injection-safe and allocation-free, and `{name:id}` inserts a quoted identifier.
- **Bulk APIs:** `InsertAll`, `InsertOrReplaceAll`, `UpdateAll` (+ async).
- **LINQ:** `ThenBy/ThenByDescending`, `Delete()`/`Delete(predicate)`, `ToSqlWithArgs()`, `string.ToUpper/ToLower/Trim/Length`,
  `string.IsNullOrEmpty/IsNullOrWhiteSpace`, `??`, nullable `.HasValue/.Value`, `Math.Abs`, conditional expressions,
  `Contains` on List/HashSet/arrays (including C# 14 span overload binding).
- **Tuning:** `ApplyPerformanceProfile(Balanced | HighThroughput)`, `Optimize()`, `StatementCacheSize`,
  `ClearStatementCache()`, `CachedStatementCount`.
- **Source generator:** typed `ISQLiteGeneratedMapping.ReadColumn` readers (used automatically when dynamic code is
  unavailable, e.g. NativeAOT), and `ForAttributeWithMetadataName` discovery (cheaper in the IDE).
- `native/`: scripts to build a tuned `e_sqlite3` (compat/tuned/max profiles) with the shipped feature set.

### Changed
- Libraries target **net10.0 and net11.0** (C# 15, .NET 11 SDK). The source generator targets **netstandard2.0**.
- The test suite runs on net10.0 and net11.0 and now runs the source generator over its models.
- `TableQuery<T>.ToSql()` returns parameterized SQL (`?` placeholders). Use `ToSqlWithArgs()` for the values.
- Generated `ISQLiteTableMapping<T>.ReadFromStatement/BindTo*` now throw `NotSupportedException`. The runtime never
  called them, and their previous bodies did not compile for most entities.
- `Query<T>`/`QueryScalars<T>` raise step errors instead of returning partial results.

### Earlier in 2.0.0-preview (rounds 1–2, see PERFORMANCE-AUDIT.md)
- Per-connection prepared-statement cache; compiled, cached row materializers (previously every query compiled an
  expression tree per column: `Get<T>` was ~500× slower than Microsoft.Data.Sqlite); boxing-free compiled insert binder.
- Fixed: `Query(TableMapping, …)`/`Find(pk, mapping)` threw `InvalidCastException`; `ExecuteScalar<DateTime>` used the
  date settings of the most recently opened connection; value-tuple queries returned default values.

### Infrastructure
- `.github/workflows/ci.yml`: build and test on Windows, Linux and macOS for both providers and both runtimes; comparison
  benchmarks and tuned native builds as artifacts; packages on `v*` tags.
- Solutions include the RawProvider, Native and benchmark projects.
