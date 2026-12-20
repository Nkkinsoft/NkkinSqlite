# Benchmark history

Every optimization round of NkkinSoft.Sqlite was measured with the same head-to-head harness
(`benchmarks/NkkinSqlite.ComparisonBenchmarks`). The raw output of every run is kept in
`benchmarks/NkkinSqlite.ComparisonBenchmarks/results-*.txt`.

## v2.0.0 head-to-head (.NET 11.0.1, SQLite 3.55.0)

- **Machine:** Linux x64 cloud VM, Ubuntu 24.04.5 LTS, `.NET 11.0.1`, SQLite `3.55.0` for every contender
  (`benchmarks/NkkinSqlite.ComparisonBenchmarks/results-v2.0.0.txt`).
- **Method:** 3 warmup passes, then 9 rounds with contender order rotated every round. Values are **median microseconds
  per operation** (lower is better) and **managed bytes allocated per operation** on the calling thread.
- **Contenders:** `NkkinSoft.Sqlite` (`SQLitePCLRaw` provider), `NkkinSoft.Sqlite.RawProvider` (`NkkinSoft.Sqlite.Raw`
  `1.3.0`), `sqlite-net-pcl` (`1.11.285`), `Dapper` (`2.1.100` on `Microsoft.Data.Sqlite`), `Microsoft.Data.Sqlite`
  (`11.0.1`, hand-written ADO.NET), and hand-written `SQLitePCLRaw` (`3.0.5`). All six contenders load the exact same
  `e_sqlite3` `3.55.0` binary.

### Time per operation (µs, lower is better)

| Workload | NkkinSoft.Sqlite | RawProvider | sqlite-net-pcl | Dapper | Microsoft.Data.Sqlite | SQLitePCLRaw (raw) | Best Nkkin vs MDS |
|---|---:|---:|---:|---:|---:|---:|---:|
| Point read (scalar) | **0.541** | 0.545 | 3.57 | 6.80 | 5.61 | 3.18 | **10.4× faster** |
| Map 128 rows (2 cols) | 22.51 | **22.17** | 67.42 | 106.33 | 77.08 | 38.96 | **3.5× faster** |
| Map 1000 rows (7 cols, text/null) | 577.5 | **573.5** | 1,401 | 2,499 | 1,818 | 969.6 | **3.2× faster** |
| Get object by PK | **1.071** | 1.096 | 21.00 | 16.23 | 12.47 | 8.54 | **11.6× faster** |
| Single-row update | 1.870 | **1.786** | 5.71 | 8.62 | 7.45 | 5.38 | **4.2× faster** |
| Insert 1000 rows in txn | 1,434 | **1,196** | 1,775 | 3,411 | 2,360 | 1,279 | **2.0× faster** |
| Async point read | 0.777 | **0.692** | — | 7.14 | 6.32 | 3.45 | **9.1× faster** |
| Async get object by PK | 1.307 | **1.242** | — | 16.91 | 10.37 | 8.56 | **8.3× faster** |
| Point read (interpolated SQL) | 0.805 | **0.719** | — | — | 6.11 | 3.55 | **8.5× faster** |
| `InsertAll` 1000 rows | 496.9 | **390.1** | 1,619 | — | 2,086 | 1,112 | **5.3× faster** |
| `UpdateAll` 1000 rows (7 cols) | 1,049 | **903.3** | 7,860 | 8,363 | 3,332 | 1,301 | **3.7× faster** |
| LINQ `Where(x => x.Id == id).First()` | 3.059 | **2.715** | 25.44 | — | 11.83 | 8.28 | **4.4× faster** |
| Row reader: map 1000 rows (7 cols) | 544.2 | **537.2** | — | — | 1,838 | 956.4 | **3.4× faster** |
| Prepared statement point read (reused) | 0.622 | **0.516** | — | — | 1.685 | 0.629 | **3.3× faster** |
| Compiled query: `Where(x => x.Id == id).FirstOrDefault()` | 1.310 | **1.193** | — | — | 11.77 | 8.67 | **9.9× faster** |
| LINQ `ids.Contains(x.Id)`, 3 ids, `ToList()` | 10.20 | **10.02** | — | — | 22.99 | 16.66 | **2.3× faster** |
| Parallel reads (4 workers, file DB, single conn) | 8.80 | — | — | — | — | — | — |
| Parallel reads (4 workers, file DB, read pool ×4) | **2.71** | — | — | — | — | — | **3.2× vs single** |
| File DB: autocommit insert (default pragmas) | 11,651 | — | — | — | 11,299 | 11,488 | 1.0× (fsync-bound) |
| File DB: autocommit insert (Balanced profile) | **27.04** | — | — | — | 11,299 | 11,488 | 418× (WAL + NORMAL) |

### Allocations per operation (bytes, v2.0.0)

| Workload | NkkinSoft.Sqlite | RawProvider | sqlite-net-pcl | Dapper | Microsoft.Data.Sqlite | SQLitePCLRaw (raw) |
|---|---:|---:|---:|---:|---:|---:|
| Point read (scalar) | **0** | **0** | 320 | 1,352 | 1,024 | 112 |
| Single-row update | **0** | **0** | 304 | 1,112 | 784 | 120 |
| Async point read | **0** | **0** | — | 1,424 | 1,096 | 112 |
| Point read (interpolated SQL) | **0** | **0** | — | — | 1,024 | 112 |
| Prepared statement point read (reused) | **0** | **0** | — | — | 520 | **0** |
| Insert 1000 rows in txn | **0** | **0** | 144,456 | 906,264 | 370,208 | 312 |
| `InsertAll` 1000 rows | **0** | **0** | 144,810 | — | 370,208 | 312 |
| `UpdateAll` 1000 rows (7 cols) | **32** | **32** | 2,160,675 | 2,953,912 | 962,232 | 288 |
| Get object by PK | **104** | **104** | 4,816 | 2,008 | 1,248 | 248 |
| Async get object by PK | **104** | **104** | — | 2,224 | 1,280 | 248 |
| Map 128 rows (2 cols) | **5,120** | **5,120** | 6,416 | 12,584 | 5,960 | 5,368 |
| Map 1000 rows (7 cols, text/null) | **120,456** | **120,456** | 125,144 | 282,080 | 121,336 | 120,744 |

---

## Historical progression (Baseline → R6 on .NET 9.0.23, SQLite 3.53.4)

These earlier runs used a separate Linux x64 cloud VM (2 vCPU, Ubuntu 24.04, `.NET 9.0.23`, SQLite `3.53.4`), so their
absolute µs values are kept in their own table to compare round-over-round progress cleanly on identical hardware.

| Workload | Baseline | R1 | R2 | R3 | R4 | R5 | R6 | Gain (Baseline → R6) | Microsoft.Data.Sqlite (R6) | R6 vs MDS |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| Point read (scalar) | 1.65 | 0.350 | 0.319 | 0.316 | 0.321 | 0.317 | 0.316 | 5.2× | 2.75 | 8.7× faster |
| Map 128 rows (2 cols) | 524 | 12.24 | 12.12 | 12.20 | 12.40 | 12.41 | 12.26 | 42.7× | 38.72 | 3.2× faster |
| Map 1000 rows (7 cols, text/null) | 2,094 | 328 | 332 | 331 | 332 | 325 | 327 | 6.4× | 970 | 3.0× faster |
| Get object by PK | 2,585 | 0.632 | 0.618 | 0.646 | 0.629 | 0.615 | 0.611 | 4,230.7× | 4.94 | 8.1× faster |
| Single-row update | 2.23 | 0.927 | 0.903 | 0.907 | 0.913 | 0.915 | 0.908 | 2.5× | 2.96 | 3.3× faster |
| Insert 1000 rows in txn | 1,038 | 741 | 755 | 740 | 733 | 741 | 739 | 1.4× | 1,111 | 1.5× faster |
| Async point read | — | — | 0.405 | 0.409 | 0.406 | 0.405 | 0.403 | 1.0× | 2.47 | 6.1× faster |
| Async get object by PK | — | — | 0.727 | 0.728 | 0.714 | 0.707 | 0.702 | 1.0× | 4.14 | 5.9× faster |
| Point read (interpolated SQL) | — | — | 0.421 | 0.453 | 0.414 | 0.417 | 0.415 | 1.0× | 2.45 | 5.9× faster |
| InsertAll 1000 rows | — | — | 741 | 746 | 770 | 332 | 314 | 2.4× | 1,108 | 3.5× faster |
| File DB: autocommit insert (default pragmas) | — | — | 1,617 | 307 | 340 | 320 | 321 | 5.0× | 333 | 1.0× faster |
| File DB: autocommit insert (Balanced profile) | — | — | 8.84 | 6.85 | 6.72 | 6.76 | 6.59 | 1.3× | 333 | 50.5× faster |
| LINQ Where(x => x.Id == id).First() | — | — | — | 2.03 | 1.78 | 1.84 | 1.81 | 1.1× | 4.99 | 2.8× faster |
| Row reader: map 1000 rows (7 cols) | — | — | — | 303 | 308 | 306 | 305 | 1.0× | 971 | 3.2× faster |
| Prepared statement point read (reused) | — | — | — | 0.346 | 0.348 | 0.345 | 0.344 | 1.0× | 0.843 | 2.5× faster |
| Parallel reads (4 workers, file DB) (single connection) | — | — | — | 3.18 | 5.06 | 3.31 | 4.29 | 0.7× | — | — |
| Parallel reads (4 workers, file DB) (read pool, 4 readers) | — | — | — | 0.994 | 0.966 | 1.12 | 0.906 | 1.1× | — | — |
| Compiled query: Where(x => x.Id == id).FirstOrDefault() | — | — | — | — | 0.693 | 0.726 | 0.723 | 1.0× | 5.04 | 7.0× faster |
| LINQ ids.Contains(x.Id), 3 ids, ToList() | — | — | — | — | 5.69 | 5.53 | 5.58 | 1.0× | 9.85 | 1.8× faster |
| UpdateAll 1000 rows (7 cols) | — | — | — | — | — | 711 | 593 | 1.2× | 1,578 | 2.7× faster |

The *Balanced profile* row isn't a fair "vs MDS" comparison: Microsoft.Data.Sqlite ran with SQLite's default
settings (rollback journal, `synchronous=FULL`). With the default pragmas both libraries are equally fast, because
the time is the disk flush. The row shows what one call to `ApplyPerformanceProfile(Balanced)` does for small
autocommit writes.

## What changed in each round

| Round | Date | What it did | Where it shows |
|---|---|---|---|
| **Baseline** | — | The fork as received: a port of sqlite-net. Every query compiled a new expression tree per column, and statements were re-parsed on every call. | `Get object by PK` took 2.6 ms, about 500× slower than Microsoft.Data.Sqlite. |
| **R1** | 2026-12-06 | Cached compiled row materializers, a per-connection prepared-statement cache, pointer-based native calls without SafeHandle overhead, and a boxing-free compiled insert binder. Also fixed 4 bugs. | Every workload: `Get by PK` 2,585 → 0.63 µs, 128-row mapping 524 → 12 µs. |
| **R2** | 2026-12-07 | Outer transactions use `BEGIN` instead of `SAVEPOINT`. Async calls finish synchronously when the connection is idle. Added `params ReadOnlySpan` overloads, a faster statement cache, interpolated SQL and `InsertAll`/`UpdateAll`. | Async rows ~6× faster than Microsoft.Data.Sqlite. Interpolated SQL allocates nothing. |
| **R3** | 2026-12-09 | Rewrote the LINQ translator (fixing a critical bug where captured variables matched every row). Added the WAL read pool, row readers, prepared queries, performance profiles and fixes to the source generator. | LINQ by-id 9.2 → 2.0 µs, file-DB autocommit 1,617 → 307 µs, parallel reads 3.2× with the pool. |
| **R4** | 2026-12-10 | LINQ translation cache, compiled queries, query interceptors, `Contains` bound as JSON, the tuned native package, streaming, blob streams, metrics and vector search. | LINQ by-id 2.03 → 1.78 µs, compiled query 0.69 µs, `Contains` 5.7 µs. |
| **R5** | 2026-12-10 | Multi-row `InsertAll`/`UpdateAll` (up to 50 rows per statement), a compiled `Update` binder, no zero-fill on string binds, and generated mappings using the fast compiled paths. | `InsertAll` 770 → 332 µs, `UpdateAll` 711 µs. |
| **R6** | 2026-12-11 | Dependency updates (SQLite 3.55.0 package, NUnit 5, analyzers), C# 14 fixes (`Contains` over spans), and culture-invariant SQL export. | Same as R5 within noise. |
| **v2.0.0** | 2026-12-20 | `[SkipLocalsInit]`/`[SuppressGCTransition]` in `NkkinSqlite.Native`, lock-free `SQLitePreparedQuery`, unboxed `int`/`long` async overloads, single-entry lock-free mapping cache, `IList` reusable-statement bulk batching, cached `IN (?, …)` for small `Contains` (`0–8`), `[ThreadStatic]` scratch query args, reflection-free NativeAOT `BindInsert`/`BindUpdate`/`TrySetAutoIncPk`, and zero-warning ILC NativeAOT smoke tests. Added `sqlite-net-pcl` and `Dapper` to the comparison suite. | `0 B` on scalar reads, updates, async point reads, and `InsertAll`; `32 B` on `UpdateAll`; `RawProvider` beats hand-written `SQLitePCLRaw` even on reused prepared statements (`0.516` vs `0.629` µs) and beats `Dapper` by 3–15×. |

## Running the benchmarks yourself

### In Visual Studio

1. Set the solution configuration to **Release** (toolbar drop-down next to the run button). Debug builds are many
   times slower and their numbers mean nothing.
2. In Solution Explorer, right-click **NkkinSqlite.ComparisonBenchmarks** → **Set as Startup Project**.
3. Optional: right-click the project → **Properties** → **Debug** → **Open debug launch profiles UI**, and set
   **Command line arguments** to `9 mypc` (number of rounds, then a label printed in the header).
4. Press **Ctrl+F5** (*Start Without Debugging*). Don't use F5: an attached debugger makes the numbers unreliable.
5. A console window prints the table, which takes about 40–60 seconds. Copy it into a `results-*.txt` file to keep it.

Close other heavy programs while it runs, and plug in a laptop (power-saving modes throttle the CPU).

The BenchmarkDotNet suite (**NkkinSqlite.Benchmarks**) works the same way: Release, set as startup project,
Ctrl+F5. BenchmarkDotNet asks which benchmarks to run, takes several minutes per benchmark and writes reports to
`BenchmarkDotNet.Artifacts/results/`.

### From a terminal

```powershell
dotnet run -c Release --project benchmarks\NkkinSqlite.ComparisonBenchmarks -- 9 mypc > benchmarks\NkkinSqlite.ComparisonBenchmarks\results-mypc.txt
dotnet run -c Release --project benchmarks\NkkinSqlite.Benchmarks
```

CI runs the comparison (3 rounds) on every push to `main` and uploads it as the `benchmark-results` artifact.
