# NkkinSoft.Sqlite

Modern, high-performance SQLite ORM and interop packages for **.NET 10** and **.NET 11**, with source-generated
mappings, compiled queries, query interceptors, WAL read pooling, async streaming, incremental BLOB I/O, SIMD vector
search, and verified zero-warning **NativeAOT** support.

## Packages

- **`NkkinSoft.Sqlite`** — core synchronous and asynchronous (`SQLiteAsyncConnection`) ORM built on `SQLitePCLRaw` and SQLite `3.55.0`.
- **`NkkinSoft.Sqlite.RawProvider`** — the same `NkkinSqlite` ORM API built on `NkkinSoft.Sqlite.Raw` (`1.3.0`), a modernized native interop fork. Choose **either** `NkkinSoft.Sqlite` **or** `NkkinSoft.Sqlite.RawProvider`, not both.
- **`NkkinSoft.Sqlite.SourceGenerators`** — Roslyn source generator for `[GenerateTableMapping]` (reflection-free NativeAOT readers/binders) and inline LINQ query interceptors. Works with both `NkkinSoft.Sqlite` and `NkkinSoft.Sqlite.RawProvider`.
- **`NkkinSoft.Sqlite.Async`** — convenience metapackage referencing `NkkinSoft.Sqlite`.
- **`NkkinSoft.Sqlite.Native.Tuned`** — optional drop-in replacement for `e_sqlite3` (`3.55.0`) compiled with tuned flags (`DEFAULT_MEMSTATUS=0`, `MAX_EXPR_DEPTH=0`, `USE_ALLOCA`) across 8 desktop/server RIDs.

## Quick start

```csharp
using NkkinSqlite;

using var db = new SQLiteConnection(":memory:");
var sqliteVersion = db.ExecuteScalar<string>("SELECT sqlite_version()");
```

No manual `Batteries.Init()` call is required — the native library initializes automatically on first connection open.

## Credits

The ORM derives from [sqlite-net](https://github.com/praeclarum/sqlite-net) by Frank Krueger and contributors (MIT).
The interop fork (`NkkinSoft.Sqlite.Raw`) derives from [SQLitePCL.raw](https://github.com/ericsink/SQLitePCL.raw)
by Eric Sink and contributors (Apache 2.0).
