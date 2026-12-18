# NkkinSoft.Sqlite.Native.Tuned

A faster native SQLite (`e_sqlite3`) for NkkinSqlite. It is built from the official SQLite amalgamation with **the same
features as the stock binary** (foreign keys on by default, `DQS=0`, FTS3/4/5, R*Tree, Geopoly, session, snapshot,
math functions, column metadata), compiled with `-O2`/`/O2` and three options that only remove overhead:
`SQLITE_DEFAULT_MEMSTATUS=0`, `SQLITE_MAX_EXPR_DEPTH=0`, `SQLITE_USE_ALLOCA`.

```xml
<PackageReference Include="NkkinSoft.Sqlite" Version="2.0.0-*" />
<PackageReference Include="NkkinSoft.Sqlite.Native.Tuned" Version="3.55.0" />
```

That is all: the package's build targets remove the stock `e_sqlite3` from the output, so only the tuned one is
copied (RID-agnostic builds and `dotnet publish -r <rid>` alike). To go back to the stock library without removing the
reference, set `<NkkinSqliteUseTunedNative>false</NkkinSqliteUseTunedNative>`.

RIDs: `win-x64`, `win-x86`, `win-arm64`, `linux-x64`, `linux-arm64`, `linux-musl-x64`, `osx-arm64`, `osx-x64`.
Linux binaries are built against glibc 2.31 (Ubuntu 20.04 / Debian 11 and newer). Android and iOS keep the stock
library.

Check at run time:

```csharp
db.ExecuteScalar<int>("select sqlite_compileoption_used('DEFAULT_MEMSTATUS=0')"); // 1 = tuned build loaded
```
