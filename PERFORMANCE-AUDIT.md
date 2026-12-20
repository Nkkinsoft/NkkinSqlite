# NkkinSqlite: performance audit and optimization report

**Scope:** `NkkinSqlite` (ORM, both providers), `NkkinSqlite.Async` and `NkkinSqlite.Native` (interop fork)
**Targets:** .NET 10 (LTS) and .NET 11, built with C# 15 (`LangVersion latest`, .NET 11 SDK)
**Status:** 306/306 tests pass on both providers (`net10.0` and `net11.0`), with the source generator and its query interceptors running over the test models, plus an end-to-end NativeAOT smoke test (`tests/NkkinSqlite.AotSmokeTest`, `PublishAot=true`, zero ILC trim/AOT warnings) passing on both providers.

| Round | Date | Summary |
|---|---|---|
| 7 (v2.0.0) | 2026-12-20 | `[SkipLocalsInit]`/`[SuppressGCTransition]` in `NkkinSqlite.Native` (`1.3.0`), lock-free `SQLitePreparedQuery`, unboxed `int`/`long` async overloads, single-entry lock-free mapping cache, `IList` bulk batching (`0 B` on `InsertAll`, `32 B` on `UpdateAll`), small `Contains` `IN (?, …)` with `[ThreadStatic]` scratch args, reflection-free NativeAOT `BindInsert`/`BindUpdate`/`TrySetAutoIncPk`, 28 ILC trim/AOT warnings resolved, and fresh 6-contender `.NET 11.0.1` / SQLite `3.55.0` benchmarks (`sqlite-net-pcl`, `Dapper`, `Microsoft.Data.Sqlite`, `SQLitePCLRaw`). |
| 6 | 2026-12-11 | Dependency updates (SQLite 3.55.0, NUnit 5, analyzers), C# 14 `Contains` span overload fixes, and culture-invariant SQL export. |
| 5 | 2026-12-10 | Multi-row `InsertAll` (2.3× faster) and `UpdateAll`, cheaper string binding everywhere, and a fix for `[GenerateTableMapping]` entities, which were read 2× slower than plain entities on JIT runtimes. |
| 4 | 2026-12-10 | LINQ translation cache (any query shape is translated once), compiled queries (0.69 µs by id, 7.4× faster than Microsoft.Data.Sqlite), call-site interceptors, a tuned native SQLite package for 8 RIDs, async streaming on the read pool, blob streams, metrics, and SIMD vector search. |
| 3 | 2026-12-09 | Fixes a critical LINQ bug (captured variables matched every row) and makes LINQ parameterized and 4.5× faster. Fixes the source generator (its output did not compile) and makes it AOT-safe. Adds a WAL read pool (3.2× read throughput), row readers, prepared queries, a native build kit (tuned/max profiles, 9–40% faster SQLite), CI and a changelog. |
| 2 | 2026-12-07 | Multi-targets .NET 10 and .NET 11. Adds an injection-safe, allocation-free interpolated SQL API, `InsertAll`/`UpdateAll`/`InsertOrReplaceAll`, performance profiles, and synchronous async fast paths. `RunInTransaction` is about 28% faster for bulk writes, and the statement cache is cheaper. |
| 1 | 2026-12-06 | Statement cache, compiled row materializers, pointer-based native calls, boxing-free inserts, and 4 bug fixes. NkkinSqlite went from 13–500× slower than Microsoft.Data.Sqlite to 1.5–9× faster. |

---

# Round 7 — v2.0.0 / Raw 1.3.0 & NativeAOT Verification (2026-12-20)

## R7.1 Results (.NET 11.0.1, SQLite 3.55.0, 9 rounds)

Measured on Ubuntu 24.04.5 LTS x64 with `.NET 11.0.1` and stock SQLite `3.55.0` across all 6 contenders (`benchmarks/NkkinSqlite.ComparisonBenchmarks/results-v2.0.0.txt`, median µs/op and managed B/op):

| Workload | NkkinSoft.Sqlite | RawProvider | sqlite-net-pcl | Dapper | Microsoft.Data.Sqlite | SQLitePCLRaw (raw) | Managed B/op (Nkkin) |
|---|---:|---:|---:|---:|---:|---:|---:|
| Point read (scalar) | **0.541** | 0.545 | 3.57 | 6.80 | 5.61 | 3.18 | **0 B** |
| Get object by PK | **1.071** | 1.096 | 21.00 | 16.23 | 12.47 | 8.54 | **104 B** |
| Map 128 rows (2 cols) | 22.51 | **22.17** | 67.42 | 106.33 | 77.08 | 38.96 | **5,120 B** |
| Map 1000 rows (7 cols, text/null) | 577.5 | **573.5** | 1,401 | 2,499 | 1,818 | 969.6 | **120,456 B** |
| Single-row update | 1.870 | **1.786** | 5.71 | 8.62 | 7.45 | 5.38 | **0 B** |
| Insert 1000 rows in txn | 1,434 | **1,196** | 1,775 | 3,411 | 2,360 | 1,279 | **0 B** |
| `InsertAll` 1000 rows | 496.9 | **390.1** | 1,619 | — | 2,086 | 1,112 | **0 B** |
| `UpdateAll` 1000 rows (7 cols) | 1,049 | **903.3** | 7,860 | 8,363 | 3,332 | 1,301 | **32 B** |
| Async point read | 0.777 | **0.692** | — | 7.14 | 6.32 | 3.45 | **0 B** |
| Async get object by PK | 1.307 | **1.242** | — | 16.91 | 10.37 | 8.56 | **104 B** |
| Prepared statement point read (reused) | 0.622 | **0.516** | — | — | 1.685 | 0.629 | **0 B** |
| LINQ `Where(x => x.Id == id).First()` | 3.059 | **2.715** | 25.44 | — | 11.83 | 8.28 | **1,096 B** |
| Compiled query by id | 1.310 | **1.193** | — | — | 11.77 | 8.67 | **104 B** |
| LINQ `ids.Contains(x.Id)` (3 ids) | 10.20 | **10.02** | — | — | 22.99 | 16.66 | **2,136 B** |

Key shifts vs R6:
- **Zero-allocation hot paths:** scalar point reads (`24 → 0 B`), single-row updates (`24 → 0 B`), async point reads (`56 → 0 B`), and 1,000-row `InsertAll` (`608 → 0 B`) now allocate `0 B`; `UpdateAll` dropped from `2,520 B` to `32 B`; PK lookups dropped from `128 B` to `104 B`.
- **`RawProvider` leads on nearly every workload:** with `[SkipLocalsInit]`, `[SuppressGCTransition]`, and `ArrayPool` string binding in `NkkinSqlite.Native` `1.3.0`, `RawProvider` beats hand-written `SQLitePCLRaw` even on reused prepared statements (`0.516` vs `0.629` µs) and runs `InsertAll` 2.9× faster (`390` vs `1,112` µs).
- **End-to-end NativeAOT verification (`tests/NkkinSqlite.AotSmokeTest`):** publishing with `PublishAot=true` and `TreatWarningsAsErrors=true` uncovered 28 whole-program ILC trim/AOT warnings (legacy reflection fallback in `TableMapping`, `Activator.CreateInstance` in `RowMaterializer`, `Nullable<T>` constructor lookup in `FastColumnSetter`, stale `[RequiresDynamicCode]`/`[RequiresUnreferencedCode]` on `CreateTable`/`ExecuteQuery`, and unannotated internal `GetMapping`/`CreateTable` forwarding). All 28 were fixed; both `NkkinSoft.Sqlite` (4.3 MB) and `NkkinSoft.Sqlite.RawProvider` (4.2 MB) publish cleanly with zero warnings and pass all 28 runtime checks with `RuntimeFeature.IsDynamicCodeCompiled == false`.

---

# Round 5 (2026-12-10)

## R5.1 Results

Same machine and method as before (Linux x64, 2 vCPU, .NET 9.0.23, stock SQLite 3.53.4, median µs, 9 rounds).

| Workload | Round 4 | **Round 5** | Microsoft.Data.Sqlite | SQLitePCLRaw by hand | Round 5 vs MDS |
|---|---:|---:|---:|---:|---:|
| `InsertAll` 1,000 rows | 770 | **332** | 1,274 | 809 | 3.8× faster |
| `UpdateAll` 1,000 rows, 7 columns | n/a | **711** | 1,770 | 819 | 2.5× faster |

Micro-benchmark (`Ins(Id AUTOINCREMENT, Name, Value)`, 1,000 rows, best of 40):

| | Before | After |
|---|---:|---:|
| `InsertAll` | 880 | **293** |
| `UpdateAll` (3 columns) | 755 | **416** |
| Hand-written prepared single-row INSERT loop | 789 | n/a |
| Hand-written 50-row INSERT, reused | 335 | 200 (faster string binding) |

`[GenerateTableMapping]` entity, 1,000 rows × 7 columns:

| Path | Before | After |
|---|---:|---:|
| JIT (default) | 698 | **330** (same as a plain entity) |
| `Find` on JIT | 1.05 | **0.62** |
| Generated reader (NativeAOT path, forced on JIT) | 505 | **421** |

All other workloads are within noise of round 4 (`results-round5.txt`).

## R5.2 Multi-row writes

Each statement execution costs SQLite a fixed amount: VDBE start and finish, the statement journal, and for
AUTOINCREMENT tables an update of `sqlite_sequence`. A single-row INSERT loop pays that per row (~0.5 of its
~0.8 µs). Rows per statement, measured: 1 row 789, 4 rows 465, 8 rows 382, 20 rows 346, **50 rows 325**,
100 rows 378, 200 rows 354 µs per 1,000 rows. NkkinSqlite uses up to 50 (fewer if 50 rows would exceed 999 parameters,
the lowest limit any SQLite build uses). Tails use power-of-two sizes, so a table never needs more than 6 statement
shapes.

Ids: rows of one INSERT get consecutive rowids when the table is `AUTOINCREMENT` (strictly increasing, never reused)
and has no triggers (a trigger could insert into the same table in between). The check reads `sqlite_schema` once and
is cached until `PRAGMA schema_version` changes. Other tables with auto-increment keys stay row by row.

`UPDATE … FROM (VALUES …) AS v WHERE t.pk = v.columnN`: SQLite scans the 50 VALUES rows and looks each key up by
rowid. A target matched by several VALUES rows is updated once with an arbitrary one, so repeated keys need care.
Without repeats every existing key changes exactly one row, so keys are only inspected when `changes() < rows`; a batch
that does repeat a key is replayed row by row in order.

Measured but not done: `INSERT … SELECT … FROM json_each(?)` (one statement for everything) is no faster (862 µs) than
single rows, because SQLite's JSON parsing costs about what it saves.

## R5.3 String binding

Profiling the batch path showed binding at 230 µs per 1,000 rows against 135 µs of SQLite execution. `BindText`
transcodes into a 512-byte `stackalloc` buffer, and .NET zero-fills `stackalloc` by default. `[SkipLocalsInit]` on that
method (the buffer is always fully written before use) cut `InsertAll` from 413 to 293 µs. Every API that binds a
string benefits.

## R5.4 Generated mappings on JIT runtimes

Columns built from generated code had no `MemberInfo`. On a JIT runtime the compiled (IL-emitting) readers and
binders need it, so `[GenerateTableMapping]` entities fell back to reflection-style boxed reads and writes, the
opposite of what the attribute is for. The mapping now attaches each column's property when dynamic code is available.
Under NativeAOT nothing changes: the generated code is used.

For that NativeAOT path the generator now emits `ReadRow`, which reads a whole row in one interface call (straight
through for `SELECT *`, a switch per column otherwise). `SQLiteRow.GetDateTime` reads ticks directly instead of
through the generic conversion path.

## R5.5 Not done

* Short `Contains` lists as parameter lists: `json_each` costs 0.3–0.4 µs more than `IN (?, …)` at 3–8 elements and
  1.9 µs more for a single element. Removing it would complicate the translation cache, compiled queries and
  interceptors, so it stays.

---

# Round 4 (2026-12-10)

## R4.1 Results

Same machine and method as round 3 (Linux x64, 2 vCPU, .NET 9.0.23, stock SQLite 3.53.4, median µs per operation,
9 rounds). "Microsoft.Data.Sqlite" and "SQLitePCLRaw" are the same lookups written by hand, prepared on each call.

| Workload | Round 3 | **Round 4** | Microsoft.Data.Sqlite | SQLitePCLRaw by hand | Round 4 vs MDS |
|---|---:|---:|---:|---:|---:|
| LINQ `Where(x => x.Id == id).First()` | 2.03 | **1.78** | 5.07 | 3.56 | 2.8× faster |
| ... same, with the generator's interceptors on ¹ | n/a | **1.14** | | | 4.4× faster |
| Compiled query, by id | new | **0.69** | 5.12 | 3.59 | 7.4× faster |
| LINQ `ids.Contains(x.Id)`, 3 ids, `ToList()` | new | **5.69** | 9.92 | 7.25 | 1.7× faster |

¹ Measured in a separate program (the comparison harness references both providers through extern aliases, which the
interceptors skip): 1.57 µs without and 1.14 µs with interceptors, 0.48 µs for `Find`, 0.63 µs for the compiled query.

All other workloads are within run-to-run noise of round 3 (point read 0.32, get by PK 0.63, insert 1,000 rows 733,
row reader 308, prepared statement 0.35, read pool 0.97 µs). The "parallel reads, single connection" row is contention
measured once per run and moves between 3.3 and 5.1 µs from run to run; the read-pool row stays at ~0.9–1.0 µs.
Full output: `benchmarks/NkkinSqlite.ComparisonBenchmarks/results-round4.txt`.

## R4.2 Where LINQ time goes now

For `db.Table<T>().Where(x => x.Id == id).First()` on this machine:

| Step | µs |
|---|---:|
| C# builds the expression tree at the call site (every LINQ provider pays this) | ~0.6–1.0 |
| `Find<T>(id)`: statement, bind, step, materialize | 0.48 |
| Translation cache lookup (one walk over the predicate, no allocation) | ~0.3 |
| Full translation (round 3, now only on the first call of each shape) | ~2–3 |

That is why compiled queries (no expression tree per call, typed binding) land within 0.15 µs of `Find`, and why
interceptors help less than the cache did: they skip only the cache lookup. Nothing can skip building the expression
tree without changing the call site's code, which interceptors are not allowed to do.

## R4.3 Translation cache (all LINQ users, no setup)

* The translator never writes a value into SQL. Each row-independent sub-expression becomes a slot that records where it
  is in the tree and how to prepare it (enum recovery, LIKE escaping, JSON list). Executing a cached template only walks
  those paths and reads the values.
* Value-dependent SQL was removed so templates can be shared:
  * Equality against a value that may be null is `x IS ?`. `IS` is true for NULL = NULL (C# semantics) and SQLite
    plans it like `=`, verified with `EXPLAIN QUERY PLAN` (`SEARCH … USING INDEX (Name=?)`).
  * `!=` against such a value is `(x IS NOT ? AND x IS NOT NULL)`, which keeps the previous result (NULL rows excluded
    for a non-null value, `IS NOT NULL` for a null value).
  * A null literal (`x.Name == null`) and a non-null literal (`x.Maybe == 5`) are recognized statically, and the cache
    key records which case applies, so templates never mix them.
  * `Contains` binds one JSON array: `IN (SELECT value FROM json_each(?))`. Elements are written in their stored form
    (dates as ticks or text per connection settings, `[StoreAsText]` enums as names, GUIDs as text). Element types
    without a JSON form (`byte[]`, custom types) keep one parameter per element and are not cached.
* The key is a flat token list: node types, members, methods, operand types and null/non-null literal markers. Value
  sub-trees are summarized by type, so closures are never retained. 512 shapes per table at most.
* LIMIT/OFFSET stay integer literals (a bound LIMIT re-prepares on every bind); the template caches the last suffix so
  the statement cache's identity slot still hits.

## R4.4 Compiled queries

`SQLiteCompiledQuery.Create((SQLiteConnection db, int id) => db.Table<T>().Where(x => x.Id == id).FirstOrDefault())`
parses the chain once (`Where`, `OrderBy*`, `ThenBy*`, `Take`, `Skip`, then a terminal), translates it, and builds one
binder per slot:

* an argument used directly is bound with `SqlValue.From<TArg>` (no boxing for primitives, strings, dates, GUIDs);
* captured variables are re-read on every call; constants are prepared once;
* anything else (`id + 1`, `name.ToUpper()`) is compiled into a small delegate (interpreted under NativeAOT).

Unsupported shapes throw `NotSupportedException` at `Create`, not at first use. `InvokeAsync` runs on a pooled reader
when the read pool is enabled. Compiled queries are thread-safe and work with any connection.

## R4.5 Interceptors

The generator intercepts terminal calls (`First`, `ToList`, `Count`, `Any`, `Delete`, `ToListAsync`, …) whose receiver
is one inline chain back to `Table<T>()` with lambdas written in place, so every call at that site has the same
shape. The interceptor adds a `SQLiteQuerySite` (a static field) and calls the same method; the library's translator
still produces the SQL, so results are identical with or without the generator. It skips:

* calls inside expression trees: Roslyn applies interceptors there too, which rewrote compiled-query lambdas (found
  and fixed in testing);
* entity types that are generic parameters, private, or file-local, and references behind extern aliases;
* builds where `InterceptorsNamespaces` does not list `NkkinSqlite.Generated` (the package targets add it).

## R4.6 Native package

`NkkinSoft.Sqlite.Native.Tuned` carries the `tuned` build for win-x64/x86/arm64, linux-x64/arm64, linux-musl-x64 and
osx-arm64/x64. Its `buildTransitive` targets run after NuGet resolves assets and remove the stock `e_sqlite3` only for
RIDs the package provides. Verified locally with a packed linux-x64 build:

| Scenario | Loaded library |
|---|---|
| `dotnet run` with the package | 3.54.1, `DEFAULT_MEMSTATUS=0` (tuned) |
| `dotnet publish -r linux-x64` | one `libe_sqlite3.so`, tuned |
| `dotnet publish -r linux-arm64` (not in the local test package) | stock aarch64 library kept |
| `NkkinSqliteUseTunedNative=false` | stock 3.53.4 |

CI builds Linux in Ubuntu 20.04 (glibc 2.31) and Alpine containers, arm64 by cross-compiling, Windows for three
architectures and macOS as a universal binary. It then packs the package and runs the whole test suite against it.

## R4.7 Features

| Feature | API | Notes |
|---|---|---|
| Async streaming | `QueryStreamAsync<T>`, `TableQuery.ToAsyncEnumerable` | On a pooled reader when enabled (writer stays free, snapshot isolation); otherwise holds the connection lock until the loop ends. |
| Blob streams | `OpenBlob`, `SQLiteBlobStream` | Incremental blob I/O; fixed size (insert `zeroblob(n)` first); `Reopen(rowid)` moves to another row. |
| Metrics | meter `NkkinSqlite`, `GetStatistics()` | Counters cost one field check with no listener; statistics include SQLite page-cache hits/misses/writes. |
| Vector search | `EnableVectorFunctions`, `VectorSearch<T>` | SIMD (`Vector<float>`) functions called through `UnmanagedCallersOnly` pointers (AOT-safe); exact scan with an optional LINQ filter. Pooled readers do not have the functions, so such reads fall back to the writer automatically. |

Migrations, FTS5, R*Tree and JSON helpers already existed and are unchanged.

## R4.8 Still open

* The AOT/trim analyzers need packages that are unavailable offline here; CI's `IsAotCompatible` build is the first run
  with them for the new files.
* First real compile of the generator against Roslyn 4.14 as `netstandard2.0` (it was built here against the SDK's
  Roslyn 4.14 as `net9.0`).
* Bucketed `IN` lists: for 1–8 elements a plain parameter list is ~1 µs faster than `json_each`.

---

# Round 3 (2026-12-09)

## R3.1 Results

Median µs per operation, 9 rounds; same machine and method as before (Linux x64, 2 vCPU, .NET 9.0.23, stock SQLite 3.53.4
from the `SQLite` package). "Microsoft.Data.Sqlite" and "SQLitePCLRaw" are hand-written equivalents of each workload,
not LINQ.

| Workload | Round 2 | **Round 3** | Microsoft.Data.Sqlite | SQLitePCLRaw by hand | Round 3 vs MDS |
|---|---:|---:|---:|---:|---:|
| Point read (scalar) | 0.32 | **0.32** | 2.77 | 1.56 | 8.8× faster |
| Map 128 rows (2 cols) | 12.12 | **12.20** | 38.63 | 19.63 | 3.2× faster |
| Map 1000 rows (7 cols, text/null) | 332 | **331** | 1,006 | 516 | 3.0× faster |
| Get object by PK | 0.62 | **0.65** | 5.73 | 3.64 | 8.9× faster |
| Single-row update | 0.90 | **0.91** | 3.01 | 2.27 | 3.3× faster |
| Insert 1000 rows in txn | 755 | **740** | 1,138 | 771 | 1.5× faster |
| Async point read | 0.41 | **0.41** | 2.44 | 1.51 | 6.0× faster |
| Async get object by PK | 0.73 | **0.73** | 4.19 | 3.68 | 5.8× faster |
| Point read (interpolated SQL) | 0.42 | **0.45** | 2.46 | 1.53 | 5.4× faster |
| InsertAll 1000 rows | 741 | **746** | 1,087 | 778 | 1.5× faster |
| LINQ Where(x => x.Id == id).First() | new | **2.03** | 4.91 | 3.53 | 2.4× faster |
| Row reader: map 1000 rows (7 cols) | new | **303** | 965 | 496 | 3.2× faster |
| Prepared statement point read (reused) | new | **0.35** | 0.86 | 0.32 | 2.5× faster |

| Parallel reads, 4 workers, file DB | µs per read |
|---|---:|
| NkkinSoft.Sqlite single connection | 3.18 |
| NkkinSoft.Sqlite + read pool (4 readers) | 0.99 |

| File DB, one durable autocommit insert | µs |
|---|---:|
| NkkinSoft.Sqlite (default pragmas) | 307 |
| NkkinSoft.Sqlite + Balanced profile | 6.85 |
| Microsoft.Data.Sqlite | 293 |
| SQLitePCLRaw (raw) | 296 |


* LINQ point query: **9.2 µs → 2.0 µs** this round, faster than the same lookup hand-written with Microsoft.Data.Sqlite
  or SQLitePCLRaw. About 1.1–1.7 µs of what remains is the C# compiler building the expression tree at the call site,
  which every LINQ provider pays.
* Prepared statements are level with a hand-reused raw `sqlite3_stmt` (0.35 vs 0.32 µs) and 2.5× faster than
  Microsoft.Data.Sqlite's best case (a reused, prepared `SqliteCommand`).
* Read pool: **3.2× read throughput** with 4 concurrent workers, on a 2-vCPU machine.
* Fsync cost varies with the disk. This run's durable inserts cost ~300 µs (round 2's disk: ~1,600 µs); the Balanced
  profile makes them ~7 µs either way.

## R3.2 Findings and changes

| # | Severity | Finding | Change |
|---|---|---|---|
| 1 | **Critical (bug)** | LINQ translated **every** member access as a column. `Where(x => x.Id == id)` became `"Id" = "id"`, which SQLite resolves to the `Id` column, so it was always true and returned every row (and `Delete`-style use would hit every row). Captured strings did the same; captured lists threw. | New translator: anything that does not read the row is evaluated once and bound as `?` with the connection's rules. 13 new tests. |
| 2 | Bug | LINQ `Contains/StartsWith/EndsWith` treated `%`/`_` in values as wildcards. `[StoreAsText]` enums compared numerically. Dates ignored `storeDateTimeAsTicks: false`. Values were inlined into the SQL, so each value meant a new statement. | LIKE escaping, enum- and date-aware binding, parameterization. |
| 3 | **Bug** | Source generator output **did not compile** for typical entities: `typeof(string?)`, `null` assigned to `TimeSpan`/`Guid`, an undefined `col` in enum code, the internal `SQLiteConnection.Current`, and on RawProvider the internal `OrmInterop`. It had never been wired into the tests, so the existing `[GenerateTableMapping]` test model was never generated. | Fixed, provider-agnostic, and run over the test models on every build. The positional `ReadFromStatement/BindTo*` (never called by the runtime) are explicit stubs. |
| 4 | Bug (AOT) | Generated mappings were discovered with `Type.GetType`/assembly scans and read via reflection, which NativeAOT trimming removes. | A generated `[ModuleInitializer]` registers each mapping. The new `ISQLiteGeneratedMapping` gives reflection-free metadata and typed `ReadColumn` readers over `SQLiteRow`, used automatically when dynamic code is unavailable. Verified equal to the JIT path for 13 member types. |
| 5 | Perf | A bound `LIMIT ?` makes SQLite re-prepare the statement on every bind (~2 µs), which also invalidated the cached result layout. | `Take/Skip` are inlined as integer literals; `First/Single` add `LIMIT 1/2`; `Any()` uses `EXISTS`. |
| 6 | Perf | The translator re-walked sub-expressions repeatedly and evaluated values twice. | One dependency pass per predicate; values evaluated once. |
| 7 | Perf | `GetAsync` wrapped the synchronous fast path in another async state machine. | It completes synchronously when the lookup does. |
| 8 | Packaging | The generator targeted `net11.0`, which some compiler hosts cannot load. | `netstandard2.0` with polyfills for `init`/`required`; discovery via `ForAttributeWithMetadataName` (indexed, cheaper in the IDE). |

## R3.3 New features

```csharp
// Row readers: the fastest mapping, no reflection (also the recommended NativeAOT path)
var dtos = db.Query("SELECT Id, Name FROM Person WHERE Age > ?", static r => new PersonDto(r.GetInt32(0), r.GetString(1)), 30);

// Prepared queries: prepared once, boxing-free binds
using var byId = db.Prepare("SELECT Name FROM Person WHERE Id = ?");
var name = byId.Bind(1, id).ExecuteScalar<string>();

// Parallel reads for multi-threaded apps (file database, WAL)
await asyncDb.EnableReadPoolAsync(maxReaders: 4);
```

LINQ additions: `ThenBy/ThenByDescending`, `Delete()`/`Delete(predicate)`, `ToSqlWithArgs()`, `ToUpper/ToLower/Trim/Length`,
`string.IsNullOrEmpty/IsNullOrWhiteSpace`, `??`, `.HasValue/.Value`, `Math.Abs`, conditional expressions, and `Contains` on
List/HashSet/arrays (including C# 14's span-based overload binding).

## R3.4 Native SQLite build kit (`native/`)

`native/build.sh` and `native/build.ps1` build `e_sqlite3` from the official amalgamation. Their options were verified to
reproduce the shipped binary's exact compile options (`PRAGMA compile_options`). Note that the shipped build turns
**foreign keys on by default** and sets `DQS=0`, so a custom build must keep both, and these scripts do. The swap
recipe (exclude the package's native assets, ship your library) was verified end-to-end.
Same-source measurements (SQLite 3.54.1, NkkinSoft.Sqlite, µs):

| Workload | shipped 3.53.4 | 3.54.1 `-O2` | `tuned` | `max` (THREADSAFE=2) |
|---|---:|---:|---:|---:|
| Point read | 0.340 | 0.327 | 0.279 | 0.197 |
| Map 1,000 rows | 336 | 250 | 255 | 183 |
| Single-row update | 0.892 | 0.709 | 0.612 | 0.520 |
| Insert 1,000 rows | 894 | 773 | 696 | 608 |

`max` is only safe when each connection is used by one thread at a time, which `SQLiteAsyncConnection` and the read
pool guarantee. See `native/README.md`.

## R3.5 Release engineering

* `.github/workflows/ci.yml` builds and tests on Windows, Linux and macOS × {SQLitePCLRaw, RawProvider} × {net10.0, net11.0}.
  It also publishes comparison benchmarks and tuned native binaries as artifacts, and builds packages on `v*` tags.
* Both solution files now include the RawProvider, Native and benchmark projects.
* `CHANGELOG.md` was added. Versions: NkkinSoft.Sqlite **2.0.0-preview.3**, NkkinSoft.Sqlite.Raw **1.2.0**.

## R3.6 Still open

* **A compiled-query API** (`db.CompileQuery((db, id) => db.Table<T>().Where(x => x.Id == id))`) would skip expression-tree
  construction and translation (the last ~1.5 µs of LINQ).
* **Interceptors** could rewrite literal `Query<T>("…")` call sites into generated readers at compile time.
* The tuned/max native profiles are opt-in. Shipping them as the default would need per-RID packaging (Android/iOS cross-builds).

---

# Round 2 (2026-12-07)

## R2.1 Results

Median µs per operation, 9 rounds, lower is better. As in round 1: Linux x64 VM (2 vCPU), .NET 9.0.23 (no .NET 10/11 SDK
was installable in the sandbox), SQLite 3.53.4, with Microsoft.Data.Sqlite 11.0.0 built from source for the same runtime.
"Round 1" was re-measured in the same session. Differences of up to about ±5% between rounds are noise on this VM.

| Workload | Original | Round 1 | **Round 2** | Microsoft.Data.Sqlite | SQLitePCLRaw by hand | Round 2 vs MDS |
|---|---:|---:|---:|---:|---:|---:|
| Point read (scalar) | 1.65 | 0.35 | **0.32** | 3.08 | 1.63 | 9.6× faster |
| Map 128 rows (2 cols) | 524 | 12.24 | **12.12** | 37.85 | 19.04 | 3.1× faster |
| Map 1000 rows (7 cols, text/null) | 2,094 | 325 | **332** | 935 | 472 | 2.8× faster |
| Get object by PK | 2,585 | 0.64 | **0.62** | 5.00 | 3.53 | 8.1× faster |
| Single-row update | 2.23 | 0.94 | **0.90** | 2.98 | 2.25 | 3.3× faster |
| Insert 1000 rows in txn | 1,038 | 811 | **755** | 1,151 | 766 | 1.5× faster |
| Async point read | n/a | 0.47 | **0.41** | 2.43 | 1.50 | 6.0× faster |
| Async get object by PK | n/a | 0.75 | **0.73** | 4.16 | 3.51 | 5.7× faster |
| Point read (interpolated SQL) | n/a | new | **0.42** | 2.47 | 1.55 | 5.9× faster |
| InsertAll 1000 rows | n/a | new | **741** | 1,063 | 773 | 1.4× faster |

| Workload | Round 1 | **Round 2** | Microsoft.Data.Sqlite |
|---|---:|---:|---:|
| Point read (scalar) | 56 | **24** | 1,032 |
| Map 128 rows (2 cols) | 5,264 | **5,264** | 5,968 |
| Map 1000 rows (7 cols, text/null) | 120,600 | **120,600** | 121,344 |
| Get object by PK | 128 | **128** | 1,256 |
| Single-row update | 56 | **24** | 784 |
| Insert 1000 rows in txn | 0 | **0** | 370,344 |
| Async point read | 224 | **56** | 1,104 |
| Async get object by PK | 128 | **128** | 1,288 |
| Point read (interpolated SQL) | new | **0** | 1,032 |
| InsertAll 1000 rows | new | **152** | 370,344 |

| File database, one durable autocommitted INSERT | µs per insert |
|---|---:|
| NkkinSoft.Sqlite (default pragmas) | 1,617 |
| NkkinSoft.Sqlite + Balanced profile | 8.84 |
| Microsoft.Data.Sqlite | 1,767 |
| SQLitePCLRaw (raw) | 1,700 |


The Balanced profile makes a durable file-database insert **about 180× faster** (1,617 → 8.8 µs). WAL with
`synchronous=NORMAL` stops forcing an fsync on every commit. It is the setting SQLite itself recommends for most applications.

## R2.2 Audit findings and changes

| # | Area | Finding | Change |
|---|---|---|---|
| 1 | Transactions | `RunInTransaction` opened the outer transaction with `SAVEPOINT`. While a savepoint is open, SQLite also copies every first-modified page into a sub-journal, costing about 250 µs per 1,000 inserted rows (best-of: 890 vs 641 µs). | The outermost level now uses `BEGIN`/`COMMIT`; nested levels still use savepoints. A transaction opened with raw SQL is detected through `sqlite3_get_autocommit`, so it is never double-begun. Same rollback semantics. |
| 2 | Async API | Every `*Async` call ran an `async` state machine, a `SemaphoreSlim.WaitAsync`, and (for Execute/Query/Scalar) `CreateCommand`, which skipped the round-1 fast paths. Pass-through overloads added a second state machine. | 35 methods now complete **synchronously without allocation when the connection is idle**. The original awaited path is kept verbatim for contention. 18 pass-through overloads forward directly. Exceptions and cancellation still surface through the returned `ValueTask`. |
| 3 | Call overhead | Each call allocated a `params object[]`. | `params ReadOnlySpan<object?>` overloads (C# 13+) for `Execute`, `ExecuteScalar`, `Query` (both), `QueryScalars` and `FindWithQuery` (both). The compiler picks them automatically, and the array overloads stay for binary compatibility. Sync calls now allocate 24 B (the boxed int) instead of 56 B. |
| 4 | Statement cache | Every lookup hashed the full SQL text under a `Monitor` lock. | `System.Threading.Lock`, plus a 64-slot reference-identity cache in front of the dictionary. Repeated call sites pass the same interned literal, so they skip hashing entirely. A span-keyed alternate lookup (`Dictionary.GetAlternateLookup`) serves the interpolated API without building a string. |
| 5 | `FindWithQuery` | Materialized **every** row with `Query(...)` and then took the first. | It stops after the first row. |
| 6 | Missing API | No `InsertAll`/`UpdateAll` (sqlite-net users expect them). | Added, together with `InsertOrReplaceAll` and async versions. They are transactional by default and join an outer transaction when one is open. |

## R2.3 New features

**Interpolated SQL: injection-safe and allocation-free**
```csharp
var adults = db.QuerySql<Person>($"SELECT * FROM Person WHERE Age >= {minAge} AND Name LIKE {pattern}");
db.ExecuteSql($"UPDATE Person SET Name = {name} WHERE Id = {id}");
var n = db.ExecuteScalarSql<int>($"SELECT COUNT(*) FROM {table:id}");   // :id = safely quoted identifier
var p = await asyncDb.FindWithQuerySqlAsync<Person>($"SELECT * FROM Person WHERE Id = {id}");
```
Each `{value}` becomes a numbered parameter (`?1`, `?2`, …) bound with its real type, so user input can never change the SQL.
Primitives, strings, dates and nullables are captured without boxing; the SQL text is built in a pooled buffer and found in the
statement cache by span. A point read allocates **0 bytes**. These use separate method names (`…Sql`), so existing code that
interpolates identifiers into `Query("...")` keeps working unchanged.

**Bulk operations:** `InsertAll`, `InsertOrReplaceAll`, `UpdateAll` (+ `…Async`). They use the compiled, boxing-free insert binder,
so 1,000 rows cost about the same as a hand-written SQLitePCLRaw loop.

**Performance profiles:** `db.ApplyPerformanceProfile(SQLitePerformanceProfile.Balanced)`
* `Balanced`: WAL, `synchronous=NORMAL`, `temp_store=MEMORY`, a 16 MB page cache and (64-bit) 256 MB mmap. Durable across app crashes;
  a power loss can lose only the most recent commits, never corrupt the file.
* `HighThroughput`: adds `synchronous=OFF`, for caches and re-creatable data.
* `db.Optimize()` runs `PRAGMA optimize`; call it periodically or before closing long-lived connections.

**Diagnostics:** `CachedStatementCount`, alongside round 1's `StatementCacheSize` and `ClearStatementCache()`.

## R2.4 .NET 10 / .NET 11 and C# 15

* `NkkinSoft.Sqlite`, `.RawProvider`, `.Async` and `NkkinSoft.Sqlite.Raw` now build for **`net10.0;net11.0`**, so one package serves
  LTS and current apps. Every target uses C# 15 with the .NET 11 SDK.
* The fixed `DocumentationFile` path (it would collide when multi-targeting) is replaced with `GenerateDocumentationFile`.
* The source generator is pinned to a single target. **Recommended:** retarget it to `netstandard2.0`, the standard for Roslyn
  components, so it also loads in Visual Studio's compiler host. That change could not be verified offline here.
* The modern features used are all available on both targets: `params ReadOnlySpan<T>`, `System.Threading.Lock`,
  `Dictionary.GetAlternateLookup`, interpolated string handlers, `LibraryImport` + `SuppressGCTransition`, and `Unsafe.As` for boxing-free
  generics. No .NET 11-only API was needed. Runtime-level gains in .NET 10 and 11 (escape analysis, devirtualization, PGO) apply
  automatically without code changes.

## R2.5 Roadmap: ideas not implemented yet

1. **Compile-time query readers (interceptors).** A generator could intercept `db.Query<T>("literal")` call sites and emit
   readers that call SQLite directly. That would give NativeAOT apps the JIT path's speed with zero reflection (the approach Dapper.AOT uses).
2. **Typed readers in the existing source generator.** `ISQLiteTableMapping` columns have no `MemberInfo`, so they use the boxed path today.
3. **Parameterized LINQ.** `TableQuery<T>` inlines literal values, so each distinct value is a new cached statement. Emitting
   `?` parameters would let LINQ queries reuse prepared statements.
4. **A tuned native build.** Compile `e_sqlite3` with SQLite's recommended options: `SQLITE_DEFAULT_MEMSTATUS=0`, `SQLITE_DQS=0`,
   `SQLITE_THREADSAFE=2` (no per-call mutex; the ORM already serializes access per connection), `SQLITE_OMIT_SHARED_CACHE`,
   `SQLITE_USE_ALLOCA` and `SQLITE_DEFAULT_WAL_SYNCHRONOUS=1`. SQLite documents these as measurable CPU savings.
5. **WAL reader pool.** In WAL mode, `SQLiteAsyncConnection` could route reads to a small pool of read-only connections, giving
   true parallel reads while one connection writes.
6. **Prepared query handles.** `db.Prepare<T>(sql)` would return an object that skips even the cache lookup and offers generic,
   boxing-free `Execute(TArg1, TArg2)` overloads.
7. **UTF-8 SQL literals.** Overloads taking `ReadOnlySpan<byte>` SQL (`"..."u8`) would skip UTF-16 → UTF-8 transcoding on prepare.

## R2.6 Files changed in round 2

**New:** `SQLiteConnection.Modern.cs`, `SqlInterpolatedStringHandler.cs`, `SQLiteAsyncConnection.Modern.cs`,
`tests/NkkinSqlite.Tests/ModernApiTests.cs`
**Modified:** `SQLiteConnection.cs` (partial-class wiring, `RunInTransaction`, `FindWithQuery`), `SQLiteConnection.Fast.cs`
(lock, identity slots, span lookup), `NativeFast.cs` (`sqlite3_get_autocommit`), `SQLiteAsyncConnection.cs` (fast paths),
the project files (multi-targeting), and the benchmark harness (new workloads).

---

# Round 1 (2026-12-06)

## 1. Benchmark results

Median of 9 rounds after 3 warm-up passes, in µs per operation (lower is better). All four implementations ran
in the same process, on the same runtime and the same `e_sqlite3` binary (SQLite 3.53.4), in rotating order.
"Before" is the code as it was in this folder. The Microsoft.Data.Sqlite and SQLitePCLRaw figures come from the "after" run;
they matched the "before" run within noise, which serves as a control.

| Workload | NkkinSoft.Sqlite before | **NkkinSoft.Sqlite after** | RawProvider before | **RawProvider after** | Microsoft.Data.Sqlite | SQLitePCLRaw (hand-written) | After vs MDS | After vs raw |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| Point read (scalar) | 1.65 | **0.35** | 1.73 | **0.37** | 2.86 | 1.57 | 8.2× faster | 4.5× faster |
| Map 128 rows (2 cols) | 524 | **12.24** | 160 | **12.29** | 37.64 | 18.98 | 3.1× faster | 1.55× faster |
| Map 1000 rows (7 cols, text + NULLs) | 2,094 | **328** | 1,193 | **330** | 928 | 470 | 2.8× faster | 1.44× faster |
| Get object by PK | 2,585 | **0.63** | 949 | **0.63** | 4.92 | 3.50 | 7.8× faster | 5.5× faster |
| Single-row update | 2.23 | **0.93** | 2.22 | **0.93** | 2.94 | 2.19 | 3.2× faster | 2.4× faster |
| Insert 1000 rows in a transaction | 1,038 | **741** | 962 | **733** | 1,083 | 728 | 1.5× faster | parity |

**Managed allocations per operation, in bytes (lighter):**

| Workload | NkkinSoft before | NkkinSoft after | Microsoft.Data.Sqlite | SQLitePCLRaw |
|---|---:|---:|---:|---:|
| Point read (scalar) | 368 | **56** | 1,032 | 112 |
| Map 128 rows (2 cols) | 18,424 | **5,264** | 5,968 | 5,368 |
| Map 1000 rows (7 cols) | 166,560 | **120,600** | 121,344 | 120,744 |
| Get object by PK | 46,376 | **128** | 1,256 | 248 |
| Single-row update | 352 | **56** | 784 | 120 |
| Insert 1000 rows | 208,504 | **0** | 370,344 | 312 |

The remaining bytes in the mapping rows are the result objects, strings and `List<T>` growth themselves. They are the same for every implementation.

### What "faster than raw" means here

The SQLitePCLRaw column is idiomatic hand-written code: it prepares, binds, steps and finalizes per call, and reuses one statement for the
insert loop. NkkinSqlite beats it on the per-call workloads mainly because of the new **prepared-statement cache**:
it skips SQLite's parse and plan step. On the row-mapping workloads it also wins per row, because it reads columns through
raw pointers without SafeHandle ref-counting or GC transitions. SQLitePCLRaw pays both of those on every call, on top of the same native work.
Hand-tuned code that caches statements and calls the C API by pointer would match the ORM; it cannot be beaten by much, because the
remaining time is SQLite itself.

### Environment and caveats

* The benchmarks ran in a Linux x64 cloud VM (2 vCPU) on **.NET 9.0.23**. The .NET 11 SDK could not be installed in the
  sandbox, so the projects were retargeted to `net9.0` *for the local build only*. Microsoft.Data.Sqlite **11.0.0** was compiled
  from its official source tag (`dotnet/efcore@v11.0.0`) for the same runtime. The delivered files keep `net11.0`.
* Absolute numbers on your Windows machine with .NET 11 will differ. The ratios should hold, because every
  contender shares the runtime and the native library.
* To reproduce: `dotnet run -c Release --project benchmarks/NkkinSqlite.ComparisonBenchmarks -- 9 local`

---

## 2. Audit findings (root causes)

| # | Severity | Finding | Fix |
|---|---|---|---|
| 1 | **Critical (perf)** | `Query<T>` compiled a new expression tree (`LambdaExpression.Compile()`) **for every column on every query** in the by-name path, which every normal class uses. This was ~95% of the time in "Map 128 rows" and caused the 500× slowdown in `Get<T>`/`Find<T>`. | `RowMaterializer` is built **once** per (mapping, result layout, date settings) and cached. One compiled delegate reads the whole row. |
| 2 | **High (perf)** | No prepared-statement reuse: every `Execute`, `ExecuteScalar`, `Query`, `Get`, `Update` and `Delete` re-parsed and re-planned its SQL. | Per-connection LRU **statement cache** (`StatementCacheSize`, default 128, `0` disables it). Statements are reset and their bindings cleared on release, so they never hold read locks. Cached result layouts are invalidated through SQLite's re-prepare counter when the schema changes. |
| 3 | **High (perf)** | Every native call went through a SafeHandle: two interlocked ref-count operations plus a full GC transition, per column, per row. | `NativeFast`: pointer-based `LibraryImport`s. Each statement is pinned once while in use. `[SuppressGCTransition]` is applied only to trivial accessors (`column_int/int64/double/type/count`, `bind_int/int64/double/null`, `changes`, `last_insert_rowid`). The fast path is enabled only after checking that it binds to *the same native module* as the interop layer (it compares the address of `sqlite3_libversion()`), and it can be turned off with the `NkkinSqlite.DisableNativeFastPath` AppContext switch. |
| 4 | Medium (perf) | Inserts boxed every column value into a new `object[]` and looked up the mapping, the create flags and the command on every row. | `InsertPlan`: a compiled binder that reads each property with its real type and binds natively (**0 B per row**), a typed row-id setter, a dedicated insert statement, and a single-entry "last insert" cache for bulk loops. |
| 5 | Medium (perf) | `GetMapping` built an interpolated string key and took a lock on every call. `TableMapping.Get` did the same under a ReaderWriterLock. | Lock-free `ConcurrentDictionary<(Type, CreateFlags)>`. The global cache is now keyed by `Type` instead of `FullName`, which also fixes collisions between identically named types from different assemblies. |
| 6 | Medium (perf) | `ExecuteScalar<T>` boxed through `ReadColumn(object)`. Each bound parameter allocated a `Binding` class. Text was bound through a heap-allocated UTF-8 copy. `Update`/`Delete` rebuilt their SQL on each call. Enum bindings re-reflected the enum on each call. | Generic, boxing-free scalar readers; `Binding` is now a `record struct`; text is encoded on the stack (or into a pooled buffer when large); `Update`/`Delete` SQL and enum metadata are cached. |
| 7 | Low (perf) | An `AsyncLocal` write happened around every query (it allocates an ExecutionContext). | Removed from the query path; settings are passed explicitly. |
| 8 | **Bug** | `Query(TableMapping, …)`, `Find(pk, mapping)` and `DeferredQuery(mapping, …)` instantiated `System.Object` and then threw `InvalidCastException`. | Materializers always create `mapping.MappedType`. *(Verified failing on the old code by a new test.)* |
| 9 | **Bug** | `ExecuteScalar<DateTime>`/`<TimeSpan>` used the date/time settings of the most recently **opened** connection (an ambient `AsyncLocal`) instead of the connection executing the query. | The executing connection is passed explicitly. *(Verified failing on the old code.)* |
| 10 | **Bug** | `Query<T>`/`QueryScalars<T>` silently stopped on step errors (BUSY, constraint violations in `RETURNING`, and so on) and returned partial results. | Step errors now raise `SQLiteException` (or `NotNullConstraintViolationException`), as `Execute` already did. *(Verified failing on the old code.)* |
| 11 | **Bug** | `Query<(int Id, string Name)>` (value-tuple / by-position mapping) returned `(0, null)`: members were written into a boxed *copy*. | Value types are filled through a single box that is returned. *(Verified failing on the old code.)* |

### Semantics deliberately preserved

* A SQL `NULL` **leaves the member untouched**, so property initializers survive. The fast reader keeps this while making one
  native call per numeric column: it checks the column type only when the value is `0`, the only ambiguous case.
* `bool` mapping still treats only `1` as true (the existing fast-setter rule). Enums read from INTEGER or from TEXT (case-insensitive).
  Date/time ticks versus text formats, `Guid`, `Uri`, `byte[]`, `decimal` and the unsigned types behave exactly as before.
* `DeferredQuery` uses a *private* statement (not the cache), because an abandoned enumeration must not pin a cached statement.
* With `Trace` or `TimeExecution` enabled, the original instrumented code path is used unchanged.
* Without dynamic code (NativeAOT) or without the native fast path, the code falls back to the previous per-column reflection path. That path is still cached and still correct.

---

## 3. Files changed

**New**
* `NkkinSqlite/src/NkkinSqlite/NativeFast.cs`: pointer-based native entry points and the module-identity probe
* `NkkinSqlite/src/NkkinSqlite/PreparedStatement.cs`: cached and owned statement wrapper
* `NkkinSqlite/src/NkkinSqlite/SQLiteConnection.Fast.cs`: statement cache, binder, execution core
* `NkkinSqlite/src/NkkinSqlite/RowMaterializer.cs`: cached compiled row readers
* `NkkinSqlite/src/NkkinSqlite/InsertPlan.cs`: compiled boxing-free insert binder
* `tests/NkkinSqlite.Tests/PerformanceRegressionTests.cs`: 12 tests for cache invalidation, re-entrancy, no lingering locks, NULL semantics, enums, binding round-trips, and the four bug fixes
* `benchmarks/NkkinSqlite.ComparisonBenchmarks/`: the head-to-head harness used for this report

**Modified**
* `SQLiteConnection.cs`: now `partial`; fast paths for Execute, ExecuteScalar, Query, QueryScalars, Get, Find, Insert, Update and Delete; lock-free mapping cache; cache shutdown in `Close`
* `SQLiteCommand.cs`: delegates to the core; struct bindings; explicit-connection `ReadColumn`; cached enum metadata
* `PreparedInsertCommand.cs`: dedicated reusable statement
* `TableMapping.cs`: `Type`-keyed global cache; internal `Column.Member`
* `NkkinSqlite.Native/.../NativeMethods.cs`: `[SuppressGCTransition]` on 17 trivial accessors (also helps direct users of `NkkinSoft.Sqlite.Raw`)
* `NkkinSqlite.Native/.../OrmInterop.cs`: `sqlite3_libversion_ptr()` for the identity probe

**New public API (additive only):** `SQLiteConnection.StatementCacheSize` and `SQLiteConnection.ClearStatementCache()`.

---

## 4. Recommended follow-ups (not done)

1. Run your normal `net11.0` build once with `IsAotCompatible=true`. The trim and AOT analyzers could not run offline in the sandbox.
   The new reflection and Expression calls all fall under IDs your projects already suppress, or carry explicit suppressions.
2. Add `benchmarks/NkkinSqlite.ComparisonBenchmarks` to `NkkinSqlite.sln` if you want it in the IDE.
3. `TableQuery<T>` inlines literal values into its SQL, so each distinct value is a distinct statement-cache entry. Emitting `?` parameters
   would let LINQ queries benefit from the cache as well.
4. The source generator's `ISQLiteTableMapping` columns carry no `MemberInfo`, so they use the generic (boxed) reader. Emitting typed
   readers from the generator would give AOT apps the same speed as the JIT path.
