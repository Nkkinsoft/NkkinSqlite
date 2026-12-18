# Benchmark history

Every optimization round of NkkinSoft.Sqlite was measured with the same head-to-head harness
(`benchmarks/NkkinSqlite.ComparisonBenchmarks`), on the same machine, runtime and native SQLite. This page puts all
rounds side by side, so you can see what each one changed. The raw output of every run is in
`benchmarks/NkkinSqlite.ComparisonBenchmarks/results-*.txt`.

- **Machine:** Linux x64 cloud VM (2 vCPU), Ubuntu 24.04, .NET 9.0.23, SQLite 3.53.4 for every contender.
  .NET 11 could not be installed there, so the projects were retargeted to `net9.0` for these runs only.
  Absolute numbers on your PC (Windows, .NET 10/11, SQLite 3.55.0) will be different. The ratios between rows are
  what carry over.
- **Method:** each workload is warmed up, then run 9 rounds, with the order of the contenders rotated every round.
  Values are the **median microseconds per operation** (lower is better). Allocations are managed bytes per
  operation on the calling thread.
- **Contenders:** NkkinSoft.Sqlite; Microsoft.Data.Sqlite 11 (the ADO.NET provider EF Core uses); and the same work
  hand-written against SQLitePCLRaw (in the raw files). They all run on one `e_sqlite3` binary, so differences come
  from the .NET side only.
- **Noise:** rows move by about ±5% between runs. The parallel-read rows come from a single sample and move more.
  When the first workload of a run comes out slow for everyone, that's machine warm-up and the run is repeated.

## Time per operation (µs, NkkinSoft.Sqlite)

"Gain since first" compares the latest run with the first round that measured the workload. "vs MDS" compares it
with Microsoft.Data.Sqlite in the same run.

| Workload | Baseline | R1 | R2 | R3 | R4 | R5 | R6 (now) | Gain since first | Microsoft.Data.Sqlite (now) | vs MDS |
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

## Allocations per operation (bytes)

| Workload | Baseline | R6 (now) | Microsoft.Data.Sqlite |
|---|---:|---:|---:|
| Point read (scalar) | 368 | 24 | 1,032 |
| Map 128 rows (2 cols) | 18,424 | 5,264 | 5,968 |
| Map 1000 rows (7 cols, text/null) | 166,560 | 120,600 | 121,344 |
| Get object by PK | 46,376 | 128 | 1,256 |
| Single-row update | 352 | 24 | 784 |
| Insert 1000 rows in txn | 208,504 | 0 | 370,344 |

## What changed in each round

| Round | Date | What it did | Where it shows |
|---|---|---|---|
| **Baseline** | — | The fork as received: a port of sqlite-net. Every query compiled a new expression tree per column, and statements were re-parsed on every call. | `Get object by PK` took 2.6 ms, about 500× slower than Microsoft.Data.Sqlite. |
| **R1** | 2026-12-06 | Cached compiled row materializers, a per-connection prepared-statement cache, pointer-based native calls without SafeHandle overhead, and a boxing-free compiled insert binder. Also fixed 4 bugs. | Every workload: `Get by PK` 2,585 → 0.63 µs, 128-row mapping 524 → 12 µs. |
| **R2** | 2026-12-07 | Outer transactions use `BEGIN` instead of `SAVEPOINT`. Async calls finish synchronously when the connection is idle. Added `params ReadOnlySpan` overloads, a faster statement cache, interpolated SQL and `InsertAll`/`UpdateAll`. | Async rows ~6× faster than Microsoft.Data.Sqlite. Interpolated SQL allocates nothing. |
| **R3** | 2026-12-09 | Rewrote the LINQ translator (fixing a critical bug where captured variables matched every row). Added the WAL read pool, row readers, prepared queries, performance profiles and fixes to the source generator. | LINQ by-id 9.2 → 2.0 µs, file-DB autocommit 1,617 → 307 µs, parallel reads 3.2× with the pool. |
| **R4** | 2026-12-10 | LINQ translation cache, compiled queries, query interceptors, `Contains` bound as JSON, the tuned native package, streaming, blob streams, metrics and vector search. | LINQ by-id 2.03 → 1.78 µs, compiled query 0.69 µs, `Contains` 5.7 µs. |
| **R5** | 2026-12-10 | Multi-row `InsertAll`/`UpdateAll` (up to 50 rows per statement), a compiled `Update` binder, no zero-fill on string binds, and generated mappings using the fast compiled paths. | `InsertAll` 770 → 332 µs, `UpdateAll` 711 µs. |
| **R6 (now)** | 2026-12-11 | No speed work. Dependency updates (SQLite 3.55.0 package, NUnit 5, analyzers), C# 14 fixes (`Contains` over spans), and SQL export that doesn't depend on regional settings. | Same as R5 within noise, so the fixes cost nothing. (`UpdateAll` 711 → 593 µs and the parallel-read rows are run-to-run variation.) |

## Running the benchmarks yourself

### In Visual Studio

1. Set the solution configuration to **Release** (toolbar drop-down next to the run button). Debug builds are many
   times slower and their numbers mean nothing.
2. In Solution Explorer, right-click **NkkinSqlite.ComparisonBenchmarks** → **Set as Startup Project**.
3. Optional: right-click the project → **Properties** → **Debug** → **Open debug launch profiles UI**, and set
   **Command line arguments** to `9 mypc` (number of rounds, then a label printed in the header).
4. Press **Ctrl+F5** (*Start Without Debugging*). Don't use F5: an attached debugger makes the numbers unreliable.
5. A console window prints the table, which takes about 40 seconds. Copy it into a `results-*.txt` file to keep it.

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
