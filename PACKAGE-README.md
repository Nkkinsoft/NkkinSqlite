# NkkinSoft.Sqlite

SQLite ORM and interop packages for .NET 11.

`NkkinSoft.Sqlite` provides synchronous and asynchronous database connections
in the `NkkinSqlite` namespace. `NkkinSoft.Sqlite.Async` references the ORM
for projects that install the async package directly.

Initialize the bundled SQLite provider once before opening a connection.

```csharp
SQLitePCL.Batteries.Init();
using var database = new NkkinSqlite.SQLiteConnection(":memory:");
var sqliteVersion = database.ExecuteScalar<string>("SELECT sqlite_version()");
```

`NkkinSoft.Sqlite.SourceGenerators` provides a Roslyn analyzer for models
annotated with `GenerateTableMappingAttribute`. Reference the ORM alongside it.

`NkkinSoft.Sqlite.RawProvider` builds the same synchronous and asynchronous
ORM APIs against the `NkkinSoft.Sqlite.Raw` interop fork. It initializes
SQLite when a connection is opened. Its connection handle types come from
`NkkinSoft.Sqlite.Raw`, and it uses the ORM's reflection mapping path.

Choose one ORM package per application. Both expose the `NkkinSqlite`
namespace. The separate source-generator package targets the upstream
SQLitePCLRaw variant.

The ORM derives from [sqlite-net](https://github.com/praeclarum/sqlite-net)
by Frank Krueger and contributors (MIT). The interop fork derives from
[SQLitePCL.raw](https://github.com/ericsink/SQLitePCL.raw) by Eric Sink and
contributors (Apache 2.0).
