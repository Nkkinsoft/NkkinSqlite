extern alias UpstreamOrm;
extern alias ForkOrm;

using System.Data;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Dapper;
using Microsoft.Data.Sqlite;
using SQLitePCL;
using UpstreamConnection = UpstreamOrm::NkkinSqlite.SQLiteConnection;
using ForkConnection = ForkOrm::NkkinSqlite.SQLiteConnection;
using SqliteNetConnection = SQLite.SQLiteConnection;

SqlMapper.AddTypeHandler(new TicksDateTimeHandler());

// Workloads -------------------------------------------------------------
const string lookup = "SELECT Value FROM Data WHERE Id = $value";
const string dapperLookup = "SELECT Value FROM Data WHERE Id = @value";
const string scan = "SELECT Id, Value FROM Data ORDER BY Id";
const string update = "UPDATE Data SET Value = Value + $value WHERE Id = 42";
const string dapperUpdate = "UPDATE Data SET Value = Value + @value WHERE Id = 42";
const string wideScan = "SELECT Id, Name, Big, Score, Active, Created, Maybe FROM Wide ORDER BY Id";
const string wideByPk = "SELECT Id, Name, Big, Score, Active, Created, Maybe FROM Wide WHERE Id = ?";
const string dapperWideByPk = "SELECT Id, Name, Big, Score, Active, Created, Maybe FROM Wide WHERE Id = @id";
const string insertSql = "INSERT INTO Ins(Name, Value) VALUES (?, ?)";
const string dapperInsertSql = "INSERT INTO Ins(Name, Value) VALUES (@Name, @Value)";
string[] setup =
[
    "CREATE TABLE Data(Id INTEGER PRIMARY KEY, Value INTEGER NOT NULL)",
    "WITH RECURSIVE n(i) AS (VALUES(1) UNION ALL SELECT i + 1 FROM n WHERE i < 128) INSERT INTO Data SELECT i, i FROM n",
    "CREATE TABLE Wide(Id INTEGER PRIMARY KEY, Name TEXT, Big INTEGER, Score REAL, Active INTEGER, Created INTEGER, Maybe INTEGER)",
    "WITH RECURSIVE n(i) AS (VALUES(1) UNION ALL SELECT i + 1 FROM n WHERE i < 1000) INSERT INTO Wide SELECT i, 'name-' || i, i * 1000000000, i * 0.5, i % 2, 638000000000000000 + i, CASE WHEN i % 3 = 0 THEN NULL ELSE i END FROM n",
    "CREATE TABLE Ins(Id INTEGER PRIMARY KEY AUTOINCREMENT, Name TEXT NOT NULL, Value INTEGER NOT NULL)",
];
var rounds = args.Length > 0 ? int.Parse(args[0]) : 9;
var label = args.Length > 1 ? args[1] : "";

Batteries.Init();
using var upstream = new UpstreamConnection(":memory:");
using var fork = new ForkConnection(":memory:");
using var sqliteNet = new SqliteNetConnection(":memory:");
using var microsoft = new SqliteConnection("Data Source=:memory:");
microsoft.Open();
Check(raw.sqlite3_open(":memory:", out var rawDb), raw.SQLITE_OK);
using var native = rawDb;

foreach (var sql in setup)
{
    upstream.Execute(sql);
    fork.Execute(sql);
    sqliteNet.Execute(sql);
    using var cmd = microsoft.CreateCommand(); cmd.CommandText = sql; cmd.ExecuteNonQuery();
    Check(raw.sqlite3_exec(native, sql), raw.SQLITE_OK);
}

Console.WriteLine($"# {label} SQLite {raw.sqlite3_libversion().utf8_to_string()}, {RuntimeInformation.FrameworkDescription}, {RuntimeInformation.ProcessArchitecture}, {RuntimeInformation.OSDescription}; {rounds} rounds");
foreach (var asm in new[] { typeof(UpstreamConnection).Assembly, typeof(ForkConnection).Assembly })
{
    var fast = asm.GetType("NkkinSqlite.NativeFast")?.GetProperty("IsAvailable", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)?.GetValue(null);
    Console.WriteLine($"# {asm.GetName().Name}: native fast path = {fast?.ToString() ?? "n/a (pre-optimization build)"}");
}
Console.WriteLine("Workload | Implementation | Median µs/op | Min µs/op | Max µs/op | Managed B/op");

var insertRows = Enumerable.Range(1, 1000).Select(i => new Ins { Name = "row-" + i, Value = i }).ToArray();

MeasureWithDapper("Point read (scalar)", 20000, 42,
    () => upstream.ExecuteScalar<int>(lookup, 42),
    () => fork.ExecuteScalar<int>(lookup, 42),
    () => sqliteNet.ExecuteScalar<int>("SELECT Value FROM Data WHERE Id = ?", 42),
    () => microsoft.ExecuteScalar<int>(dapperLookup, new { value = 42 }),
    () => { using var cmd = Mds(lookup, 42); return Convert.ToInt32(cmd.ExecuteScalar()); },
    () => { using var stmt = RawStatement(lookup, 42); Check(raw.sqlite3_step(stmt), raw.SQLITE_ROW); return raw.sqlite3_column_int(stmt, 0); });

MeasureWithDapper("Map 128 rows (2 cols)", 1000, 8256,
    () => Sum(upstream.Query<Data>(scan)),
    () => Sum(fork.Query<Data>(scan)),
    () => Sum(sqliteNet.Query<Data>(scan)),
    () => Sum(microsoft.Query<Data>(scan).AsList()),
    () =>
    {
        using var cmd = Mds(scan);
        using var reader = cmd.ExecuteReader();
        var rows = new List<Data>();
        while (reader.Read()) rows.Add(new Data { Id = reader.GetInt32(0), Value = reader.GetInt32(1) });
        return Sum(rows);
    },
    () =>
    {
        using var stmt = RawStatement(scan);
        var rows = new List<Data>();
        int rc;
        while ((rc = raw.sqlite3_step(stmt)) == raw.SQLITE_ROW)
            rows.Add(new Data { Id = raw.sqlite3_column_int(stmt, 0), Value = raw.sqlite3_column_int(stmt, 1) });
        Check(rc, raw.SQLITE_DONE);
        return Sum(rows);
    });

MeasureWithDapper("Map 1000 rows (7 cols, text/null)", 100, 500500,
    () => WideSum(upstream.Query<Wide>(wideScan)),
    () => WideSum(fork.Query<Wide>(wideScan)),
    () => WideSum(sqliteNet.Query<Wide>(wideScan)),
    () => WideSum(microsoft.Query<Wide>(wideScan).AsList()),
    () =>
    {
        using var cmd = Mds(wideScan);
        using var r = cmd.ExecuteReader();
        var rows = new List<Wide>();
        while (r.Read())
            rows.Add(new Wide
            {
                Id = r.GetInt32(0), Name = r.IsDBNull(1) ? null : r.GetString(1), Big = r.GetInt64(2), Score = r.GetDouble(3),
                Active = r.GetInt64(4) != 0, Created = new DateTime(r.GetInt64(5)), Maybe = r.IsDBNull(6) ? null : r.GetInt32(6),
            });
        return WideSum(rows);
    },
    () =>
    {
        using var stmt = RawStatement(wideScan);
        var rows = new List<Wide>();
        int rc;
        while ((rc = raw.sqlite3_step(stmt)) == raw.SQLITE_ROW)
            rows.Add(RawWide(stmt));
        Check(rc, raw.SQLITE_DONE);
        return WideSum(rows);
    });

MeasureWithDapper("Get object by PK", 20000, 77,
    () => upstream.Get<Wide>(77).Id,
    () => fork.Get<Wide>(77).Id,
    () => sqliteNet.Get<Wide>(77).Id,
    () => microsoft.QuerySingle<Wide>(dapperWideByPk, new { id = 77 }).Id,
    () =>
    {
        using var cmd = microsoft.CreateCommand(); cmd.CommandText = wideByPk.Replace("?", "$id"); cmd.Parameters.AddWithValue("$id", 77);
        using var r = cmd.ExecuteReader();
        r.Read();
        var w = new Wide
        {
            Id = r.GetInt32(0), Name = r.IsDBNull(1) ? null : r.GetString(1), Big = r.GetInt64(2), Score = r.GetDouble(3),
            Active = r.GetInt64(4) != 0, Created = new DateTime(r.GetInt64(5)), Maybe = r.IsDBNull(6) ? null : r.GetInt32(6),
        };
        return w.Id;
    },
    () =>
    {
        using var stmt = RawStatement(wideByPk, 77);
        Check(raw.sqlite3_step(stmt), raw.SQLITE_ROW);
        return RawWide(stmt).Id;
    });

MeasureWithDapper("Single-row update", 20000, 1,
    () => upstream.Execute(update, 1),
    () => fork.Execute(update, 1),
    () => sqliteNet.Execute("UPDATE Data SET Value = Value + ? WHERE Id = 42", 1),
    () => microsoft.Execute(dapperUpdate, new { value = 1 }),
    () => { using var cmd = Mds(update, 1); return cmd.ExecuteNonQuery(); },
    () => { using var stmt = RawStatement(update, 1); Check(raw.sqlite3_step(stmt), raw.SQLITE_DONE); return raw.sqlite3_changes(native); });

MeasureWithDapper("Insert 1000 rows in txn", 20, 1000,
    () =>
    {
        upstream.BeginTransaction();
        foreach (var row in insertRows) upstream.Insert(row);
        upstream.Commit();
        return upstream.Execute("DELETE FROM Ins");
    },
    () =>
    {
        fork.BeginTransaction();
        foreach (var row in insertRows) fork.Insert(row);
        fork.Commit();
        return fork.Execute("DELETE FROM Ins");
    },
    () =>
    {
        sqliteNet.BeginTransaction();
        foreach (var row in insertRows) sqliteNet.Insert(row);
        sqliteNet.Commit();
        return sqliteNet.Execute("DELETE FROM Ins");
    },
    () =>
    {
        using (var tx = microsoft.BeginTransaction())
        {
            microsoft.Execute(dapperInsertSql, insertRows, tx);
            tx.Commit();
        }
        return microsoft.Execute("DELETE FROM Ins");
    },
    () =>
    {
        using (var tx = microsoft.BeginTransaction())
        using (var cmd = microsoft.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO Ins(Name, Value) VALUES ($n, $v)";
            var pn = cmd.Parameters.Add("$n", SqliteType.Text);
            var pv = cmd.Parameters.Add("$v", SqliteType.Integer);
            foreach (var row in insertRows)
            {
                pn.Value = row.Name; pv.Value = row.Value;
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
        using var del = Mds("DELETE FROM Ins");
        return del.ExecuteNonQuery();
    },
    () =>
    {
        Check(raw.sqlite3_exec(native, "BEGIN"), raw.SQLITE_OK);
        Check(raw.sqlite3_prepare_v2(native, insertSql, out var stmt), raw.SQLITE_OK);
        using (stmt)
        {
            foreach (var row in insertRows)
            {
                raw.sqlite3_bind_text(stmt, 1, row.Name);
                raw.sqlite3_bind_int(stmt, 2, row.Value);
                Check(raw.sqlite3_step(stmt), raw.SQLITE_DONE);
                raw.sqlite3_reset(stmt);
            }
        }
        Check(raw.sqlite3_exec(native, "COMMIT"), raw.SQLITE_OK);
        Check(raw.sqlite3_exec(native, "DELETE FROM Ins"), raw.SQLITE_OK);
        return raw.sqlite3_changes(native);
    });


// Async API (completes synchronously when uncontended in both libraries) ---------------------------------
var upstreamAsync = new UpstreamOrm::NkkinSqlite.SQLiteAsyncConnection(upstream);
var forkAsync = new ForkOrm::NkkinSqlite.SQLiteAsyncConnection(fork);
Measure4WithDapper("Async point read", 20000, 7,
    () => upstreamAsync.ExecuteScalarAsync<int>(lookup, 7).GetAwaiter().GetResult(),
    () => forkAsync.ExecuteScalarAsync<int>(lookup, 7).GetAwaiter().GetResult(),
    () => microsoft.ExecuteScalarAsync<int>(dapperLookup, new { value = 7 }).GetAwaiter().GetResult(),
    () => { using var cmd = Mds(lookup, 7); return Convert.ToInt32(cmd.ExecuteScalarAsync().GetAwaiter().GetResult()); },
    () => { using var stmt = RawStatement(lookup, 7); Check(raw.sqlite3_step(stmt), raw.SQLITE_ROW); return raw.sqlite3_column_int(stmt, 0); });

Measure4WithDapper("Async get object by PK", 20000, 77,
    () => upstreamAsync.GetAsync<Wide>(77).GetAwaiter().GetResult().Id,
    () => forkAsync.GetAsync<Wide>(77).GetAwaiter().GetResult().Id,
    () => microsoft.QuerySingleAsync<Wide>(dapperWideByPk, new { id = 77 }).GetAwaiter().GetResult().Id,
    () =>
    {
        using var cmd = microsoft.CreateCommand(); cmd.CommandText = wideByPk.Replace("?", "$id"); cmd.Parameters.AddWithValue("$id", 77);
        using var r = cmd.ExecuteReaderAsync().GetAwaiter().GetResult();
        r.ReadAsync().GetAwaiter().GetResult();
        return r.GetInt32(0);
    },
    () =>
    {
        using var stmt = RawStatement(wideByPk, 77);
        Check(raw.sqlite3_step(stmt), raw.SQLITE_ROW);
        return RawWide(stmt).Id;
    });

var probe = 7;
Measure4("Point read (interpolated SQL)", 20000, 7,
    () => upstream.ExecuteScalarSql<int>($"SELECT Value FROM Data WHERE Id = {probe}"),
    () => fork.ExecuteScalarSql<int>($"SELECT Value FROM Data WHERE Id = {probe}"),
    () => { using var cmd = Mds(lookup, 7); return Convert.ToInt32(cmd.ExecuteScalar()); },
    () => { using var stmt = RawStatement(lookup, 7); Check(raw.sqlite3_step(stmt), raw.SQLITE_ROW); return raw.sqlite3_column_int(stmt, 0); });

Measure("InsertAll 1000 rows", 20, 1000,
    () => { upstream.InsertAll(insertRows); return upstream.Execute("DELETE FROM Ins"); },
    () => { fork.InsertAll(insertRows); return fork.Execute("DELETE FROM Ins"); },
    () => { sqliteNet.InsertAll(insertRows); return sqliteNet.Execute("DELETE FROM Ins"); },
    () =>
    {
        using (var tx = microsoft.BeginTransaction())
        using (var cmd = microsoft.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO Ins(Name, Value) VALUES ($n, $v)";
            var pn = cmd.Parameters.Add("$n", SqliteType.Text);
            var pv = cmd.Parameters.Add("$v", SqliteType.Integer);
            foreach (var row in insertRows) { pn.Value = row.Name; pv.Value = row.Value; cmd.ExecuteNonQuery(); }
            tx.Commit();
        }
        using var del = Mds("DELETE FROM Ins");
        return del.ExecuteNonQuery();
    },
    () =>
    {
        Check(raw.sqlite3_exec(native, "BEGIN"), raw.SQLITE_OK);
        Check(raw.sqlite3_prepare_v2(native, insertSql, out var stmt), raw.SQLITE_OK);
        using (stmt)
        {
            foreach (var row in insertRows)
            {
                raw.sqlite3_bind_text(stmt, 1, row.Name);
                raw.sqlite3_bind_int(stmt, 2, row.Value);
                Check(raw.sqlite3_step(stmt), raw.SQLITE_DONE);
                raw.sqlite3_reset(stmt);
            }
        }
        Check(raw.sqlite3_exec(native, "COMMIT"), raw.SQLITE_OK);
        Check(raw.sqlite3_exec(native, "DELETE FROM Ins"), raw.SQLITE_OK);
        return raw.sqlite3_changes(native);
    });

// File database, one autocommitted INSERT per operation (each commit is durable on disk) -----------------
var dir = Path.Combine(Path.GetTempPath(), "nkkin-bench-" + Environment.ProcessId);
Directory.CreateDirectory(dir);
const string fileDdl = "CREATE TABLE IF NOT EXISTS Ins(Id INTEGER PRIMARY KEY AUTOINCREMENT, Name TEXT NOT NULL, Value INTEGER NOT NULL)";
using var fileDefault = new UpstreamConnection(Path.Combine(dir, "default.db"));
using var fileBalanced = new UpstreamConnection(Path.Combine(dir, "balanced.db"));
fileBalanced.ApplyPerformanceProfile(UpstreamOrm::NkkinSqlite.SQLitePerformanceProfile.Balanced);
using var fileMds = new SqliteConnection("Data Source=" + Path.Combine(dir, "mds.db"));
fileMds.Open();
Check(raw.sqlite3_open(Path.Combine(dir, "raw.db"), out var fileRawDb), raw.SQLITE_OK);
using var fileRaw = fileRawDb;
fileDefault.Execute(fileDdl); fileBalanced.Execute(fileDdl);
using (var c = fileMds.CreateCommand()) { c.CommandText = fileDdl; c.ExecuteNonQuery(); }
Check(raw.sqlite3_exec(fileRaw, fileDdl), raw.SQLITE_OK);
var one = new Ins { Name = "row", Value = 1 };
MeasureNamed("File DB: autocommit insert", 200, 1,
    ["NkkinSoft.Sqlite (default pragmas)", "NkkinSoft.Sqlite + Balanced profile", "Microsoft.Data.Sqlite", "SQLitePCLRaw (raw)"],
    [
        () => fileDefault.Insert(one),
        () => fileBalanced.Insert(one),
        () => { using var cmd = fileMds.CreateCommand(); cmd.CommandText = "INSERT INTO Ins(Name, Value) VALUES ($n, $v)"; cmd.Parameters.AddWithValue("$n", one.Name); cmd.Parameters.AddWithValue("$v", one.Value); return cmd.ExecuteNonQuery(); },
        () =>
        {
            Check(raw.sqlite3_prepare_v2(fileRaw, insertSql, out var stmt), raw.SQLITE_OK);
            using (stmt)
            {
                raw.sqlite3_bind_text(stmt, 1, one.Name);
                raw.sqlite3_bind_int(stmt, 2, one.Value);
                Check(raw.sqlite3_step(stmt), raw.SQLITE_DONE);
            }
            return raw.sqlite3_changes(fileRaw);
        },
    ]);


// ------------------------------------------------------------------ round 3 workloads
var lookupId = 77;
Measure("LINQ Where(x => x.Id == id).First()", 20000, 77,
    () => upstream.Table<Wide>().Where(x => x.Id == lookupId).First().Id,
    () => fork.Table<Wide>().Where(x => x.Id == lookupId).First().Id,
    () => sqliteNet.Table<Wide>().Where(x => x.Id == lookupId).First().Id,
    () =>
    {
        using var cmd = microsoft.CreateCommand(); cmd.CommandText = wideByPk.Replace("?", "$id"); cmd.Parameters.AddWithValue("$id", lookupId);
        using var r = cmd.ExecuteReader();
        r.Read();
        return new Wide { Id = r.GetInt32(0), Name = r.IsDBNull(1) ? null : r.GetString(1), Big = r.GetInt64(2), Score = r.GetDouble(3),
            Active = r.GetInt64(4) != 0, Created = new DateTime(r.GetInt64(5)), Maybe = r.IsDBNull(6) ? null : r.GetInt32(6) }.Id;
    },
    () => { using var stmt = RawStatement(wideByPk, lookupId); Check(raw.sqlite3_step(stmt), raw.SQLITE_ROW); return RawWide(stmt).Id; });

Measure4("Row reader: map 1000 rows (7 cols)", 100, 500500,
    () => WideSum(upstream.Query(wideScan, static r => new Wide { Id = r.GetInt32(0), Name = r.GetString(1), Big = r.GetInt64(2), Score = r.GetDouble(3),
        Active = r.GetInt64(4) != 0, Created = new DateTime(r.GetInt64(5)), Maybe = r.IsNull(6) ? null : r.GetInt32(6) })),
    () => WideSum(fork.Query(wideScan, static r => new Wide { Id = r.GetInt32(0), Name = r.GetString(1), Big = r.GetInt64(2), Score = r.GetDouble(3),
        Active = r.GetInt64(4) != 0, Created = new DateTime(r.GetInt64(5)), Maybe = r.IsNull(6) ? null : r.GetInt32(6) })),
    () =>
    {
        using var cmd = Mds(wideScan);
        using var r = cmd.ExecuteReader();
        var rows = new List<Wide>();
        while (r.Read())
            rows.Add(new Wide { Id = r.GetInt32(0), Name = r.IsDBNull(1) ? null : r.GetString(1), Big = r.GetInt64(2), Score = r.GetDouble(3),
                Active = r.GetInt64(4) != 0, Created = new DateTime(r.GetInt64(5)), Maybe = r.IsDBNull(6) ? null : r.GetInt32(6) });
        return WideSum(rows);
    },
    () =>
    {
        using var stmt = RawStatement(wideScan);
        var rows = new List<Wide>();
        int rc;
        while ((rc = raw.sqlite3_step(stmt)) == raw.SQLITE_ROW) rows.Add(RawWide(stmt));
        Check(rc, raw.SQLITE_DONE);
        return WideSum(rows);
    });

// Best case for every library: statement prepared once, re-bound per call.
using var prepUpstream = upstream.Prepare("SELECT Value FROM Data WHERE Id = ?");
using var prepFork = fork.Prepare("SELECT Value FROM Data WHERE Id = ?");
using var prepMds = microsoft.CreateCommand();
prepMds.CommandText = "SELECT Value FROM Data WHERE Id = $id";
var prepMdsParam = prepMds.Parameters.Add("$id", SqliteType.Integer);
prepMdsParam.Value = 7;
prepMds.Prepare();
Check(raw.sqlite3_prepare_v2(native, "SELECT Value FROM Data WHERE Id = ?", out var prepRaw), raw.SQLITE_OK);
using var prepRawHandle = prepRaw;
Measure4("Prepared statement point read (reused)", 50000, 7,
    () => prepUpstream.Bind(1, 7).ExecuteScalar<int>(),
    () => prepFork.Bind(1, 7).ExecuteScalar<int>(),
    () => { prepMdsParam.Value = 7; return Convert.ToInt32(prepMds.ExecuteScalar()); },
    () =>
    {
        raw.sqlite3_bind_int(prepRaw, 1, 7);
        Check(raw.sqlite3_step(prepRaw), raw.SQLITE_ROW);
        var v = raw.sqlite3_column_int(prepRaw, 0);
        raw.sqlite3_reset(prepRaw);
        return v;
    });

// Parallel reads: 4 workers x N async lookups on one file database, with and without the WAL read pool.
var parPath = Path.Combine(Path.GetTempPath(), "nkkin-par-" + Environment.ProcessId + ".db");
using (var seed = new UpstreamConnection(parPath))
{
    seed.Execute(setup[2]);
    seed.Execute(setup[3]);
}
foreach (var pooled in new[] { false, true })
{
    var adb = new UpstreamOrm::NkkinSqlite.SQLiteAsyncConnection(parPath);
    if (pooled) await adb.EnableReadPoolAsync(4);
    else await adb.ExecuteScalarAsync<string>("PRAGMA journal_mode=WAL");
    const int perWorker = 20000;
    double best = double.MaxValue;
    for (var round = 0; round < Math.Max(3, rounds / 2); round++)
    {
        var start = Stopwatch.GetTimestamp();
        await Task.WhenAll(Enumerable.Range(0, 4).Select(w => Task.Run(async () =>
        {
            for (var i = 0; i < perWorker; i++)
            {
                var row = await adb.FindAsync<Wide>(((i * 7 + w) % 1000) + 1);
                if (row == null) throw new InvalidOperationException("missing row");
            }
        })));
        best = Math.Min(best, Stopwatch.GetElapsedTime(start).TotalMicroseconds / (4.0 * perWorker));
    }
    Console.WriteLine(FormattableString.Invariant($"Parallel reads (4 workers, file DB) | NkkinSoft.Sqlite {(pooled ? "+ read pool (4 readers)" : "single connection")} | {best:F3} | {best:F3} | {best:F3} | 0"));
    await adb.DisposeAsync();
}

// ------------------------------------------------------------------ round 4 workloads
var compiledUpstream = UpstreamOrm::NkkinSqlite.SQLiteCompiledQuery.Create((UpstreamConnection c, int id) => c.Table<Wide>().Where(x => x.Id == id).FirstOrDefault());
var compiledFork = ForkOrm::NkkinSqlite.SQLiteCompiledQuery.Create((ForkConnection c, int id) => c.Table<Wide>().Where(x => x.Id == id).FirstOrDefault());
Measure4("Compiled query: Where(x => x.Id == id).FirstOrDefault()", 20000, 77,
    () => compiledUpstream.Invoke(upstream, lookupId)!.Id,
    () => compiledFork.Invoke(fork, lookupId)!.Id,
    () =>
    {
        using var cmd = microsoft.CreateCommand(); cmd.CommandText = wideByPk.Replace("?", "$id"); cmd.Parameters.AddWithValue("$id", lookupId);
        using var r = cmd.ExecuteReader();
        r.Read();
        return new Wide { Id = r.GetInt32(0), Name = r.IsDBNull(1) ? null : r.GetString(1), Big = r.GetInt64(2), Score = r.GetDouble(3),
            Active = r.GetInt64(4) != 0, Created = new DateTime(r.GetInt64(5)), Maybe = r.IsDBNull(6) ? null : r.GetInt32(6) }.Id;
    },
    () => { using var stmt = RawStatement(wideByPk, lookupId); Check(raw.sqlite3_step(stmt), raw.SQLITE_ROW); return RawWide(stmt).Id; });

int[] someIds = [3, 77, 500];
const string wideIn3 = "SELECT Id, Name, Big, Score, Active, Created, Maybe FROM Wide WHERE Id IN (?, ?, ?)";
Measure4("LINQ ids.Contains(x.Id), 3 ids, ToList()", 20000, 580,
    () => upstream.Table<Wide>().Where(x => someIds.Contains(x.Id)).ToList().Sum(w => w.Id),
    () => fork.Table<Wide>().Where(x => someIds.Contains(x.Id)).ToList().Sum(w => w.Id),
    () =>
    {
        using var cmd = microsoft.CreateCommand(); cmd.CommandText = "SELECT Id, Name, Big, Score, Active, Created, Maybe FROM Wide WHERE Id IN ($a, $b, $c)";
        cmd.Parameters.AddWithValue("$a", someIds[0]); cmd.Parameters.AddWithValue("$b", someIds[1]); cmd.Parameters.AddWithValue("$c", someIds[2]);
        using var r = cmd.ExecuteReader();
        var rows = new List<Wide>();
        while (r.Read())
            rows.Add(new Wide { Id = r.GetInt32(0), Name = r.IsDBNull(1) ? null : r.GetString(1), Big = r.GetInt64(2), Score = r.GetDouble(3),
                Active = r.GetInt64(4) != 0, Created = new DateTime(r.GetInt64(5)), Maybe = r.IsDBNull(6) ? null : r.GetInt32(6) });
        return rows.Sum(w => w.Id);
    },
    () =>
    {
        Check(raw.sqlite3_prepare_v2(native, wideIn3, out var stmt), raw.SQLITE_OK);
        using var _ = stmt;
        for (var i = 0; i < 3; i++) raw.sqlite3_bind_int(stmt, i + 1, someIds[i]);
        var rows = new List<Wide>();
        int rc;
        while ((rc = raw.sqlite3_step(stmt)) == raw.SQLITE_ROW) rows.Add(RawWide(stmt));
        Check(rc, raw.SQLITE_DONE);
        return rows.Sum(w => w.Id);
    });

// ------------------------------------------------------------------ round 5 workloads
var wideUp = upstream.Query<Wide>(wideScan);
var wideFork = fork.Query<Wide>(wideScan);
var wideSnp = sqliteNet.Query<Wide>(wideScan);
const string wideUpdate = "UPDATE Wide SET Name = ?, Big = ?, Score = ?, Active = ?, Created = ?, Maybe = ? WHERE Id = ?";
const string dapperWideUpdate = "UPDATE Wide SET Name = @Name, Big = @Big, Score = @Score, Active = @Active, Created = @Created, Maybe = @Maybe WHERE Id = @Id";
MeasureWithDapper("UpdateAll 1000 rows (7 cols)", 20, 1000,
    () => upstream.UpdateAll(wideUp),
    () => fork.UpdateAll(wideFork),
    () => sqliteNet.UpdateAll(wideSnp),
    () =>
    {
        using var tx = microsoft.BeginTransaction();
        var n = microsoft.Execute(dapperWideUpdate, wideUp, tx);
        tx.Commit();
        return n;
    },
    () =>
    {
        using var tx = microsoft.BeginTransaction();
        using var cmd = microsoft.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "UPDATE Wide SET Name = $n, Big = $b, Score = $s, Active = $a, Created = $c, Maybe = $m WHERE Id = $id";
        var pn = cmd.Parameters.Add("$n", SqliteType.Text); var pb = cmd.Parameters.Add("$b", SqliteType.Integer);
        var ps = cmd.Parameters.Add("$s", SqliteType.Real); var pa = cmd.Parameters.Add("$a", SqliteType.Integer);
        var pc = cmd.Parameters.Add("$c", SqliteType.Integer); var pm = cmd.Parameters.Add("$m", SqliteType.Integer);
        var pid = cmd.Parameters.Add("$id", SqliteType.Integer);
        var n = 0;
        foreach (var w in wideUp)
        {
            pn.Value = w.Name; pb.Value = w.Big; ps.Value = w.Score; pa.Value = w.Active ? 1 : 0; pc.Value = w.Created.Ticks;
            pm.Value = (object?)w.Maybe ?? DBNull.Value; pid.Value = w.Id;
            n += cmd.ExecuteNonQuery();
        }
        tx.Commit();
        return n;
    },
    () =>
    {
        Check(raw.sqlite3_exec(native, "BEGIN"), raw.SQLITE_OK);
        Check(raw.sqlite3_prepare_v2(native, wideUpdate, out var stmt), raw.SQLITE_OK);
        var n = 0;
        using (stmt)
        {
            foreach (var w in wideUp)
            {
                raw.sqlite3_bind_text(stmt, 1, w.Name); raw.sqlite3_bind_int64(stmt, 2, w.Big); raw.sqlite3_bind_double(stmt, 3, w.Score);
                raw.sqlite3_bind_int(stmt, 4, w.Active ? 1 : 0); raw.sqlite3_bind_int64(stmt, 5, w.Created.Ticks);
                if (w.Maybe is int m) raw.sqlite3_bind_int(stmt, 6, m); else raw.sqlite3_bind_null(stmt, 6);
                raw.sqlite3_bind_int(stmt, 7, w.Id);
                Check(raw.sqlite3_step(stmt), raw.SQLITE_DONE);
                n += raw.sqlite3_changes(native);
                raw.sqlite3_reset(stmt);
            }
        }
        Check(raw.sqlite3_exec(native, "COMMIT"), raw.SQLITE_OK);
        return n;
    });

// Helpers ---------------------------------------------------------------
SqliteCommand Mds(string sql, int? parameter = null)
{
    var cmd = microsoft.CreateCommand();
    cmd.CommandText = sql;
    if (parameter.HasValue) cmd.Parameters.AddWithValue("$value", parameter.Value);
    return cmd;
}

sqlite3_stmt RawStatement(string sql, int? parameter = null)
{
    var result = raw.sqlite3_prepare_v2(native, sql, out var stmt);
    Check(result, raw.SQLITE_OK);
    if (parameter.HasValue) Check(raw.sqlite3_bind_int(stmt, 1, parameter.Value), raw.SQLITE_OK);
    return stmt;
}

static Wide RawWide(sqlite3_stmt s) => new()
{
    Id = raw.sqlite3_column_int(s, 0),
    Name = raw.sqlite3_column_type(s, 1) == raw.SQLITE_NULL ? null : raw.sqlite3_column_text(s, 1).utf8_to_string(),
    Big = raw.sqlite3_column_int64(s, 2),
    Score = raw.sqlite3_column_double(s, 3),
    Active = raw.sqlite3_column_int(s, 4) != 0,
    Created = new DateTime(raw.sqlite3_column_int64(s, 5)),
    Maybe = raw.sqlite3_column_type(s, 6) == raw.SQLITE_NULL ? null : raw.sqlite3_column_int(s, 6),
};

static int Sum(List<Data> rows)
{
    if (rows.Count != 128 || rows[0].Id != 1 || rows[^1].Id != 128) throw new InvalidOperationException("Unexpected rows.");
    var total = 0;
    foreach (var row in rows) total += row.Id;
    return total;
}

static int WideSum(List<Wide> rows)
{
    if (rows.Count != 1000) throw new InvalidOperationException("Unexpected rows " + rows.Count);
    var w = rows[332];
    if (w.Id != 333 || w.Name != "name-333" || w.Big != 333000000000L || w.Score != 166.5 || !w.Active || w.Created.Ticks != 638000000000000333 || w.Maybe != null)
        throw new InvalidOperationException("Wide row mismatch");
    if (rows[333].Maybe != 334) throw new InvalidOperationException("Nullable mismatch");
    var total = 0;
    foreach (var row in rows) total += row.Id;
    return total;
}

static void Check(int actual, int expected)
{
    if (actual != expected) throw new InvalidOperationException($"Expected {expected}, got {actual}.");
}

void Measure(string workload, int operations, int expected, params Func<int>[] implementations) =>
    MeasureNamed(workload, operations, expected, ["NkkinSoft.Sqlite", "NkkinSoft.Sqlite.RawProvider", "sqlite-net-pcl", "Microsoft.Data.Sqlite", "SQLitePCLRaw (raw)"], implementations);

void MeasureWithDapper(string workload, int operations, int expected, params Func<int>[] implementations) =>
    MeasureNamed(workload, operations, expected, ["NkkinSoft.Sqlite", "NkkinSoft.Sqlite.RawProvider", "sqlite-net-pcl", "Dapper", "Microsoft.Data.Sqlite", "SQLitePCLRaw (raw)"], implementations);

void Measure4(string workload, int operations, int expected, params Func<int>[] implementations) =>
    MeasureNamed(workload, operations, expected, ["NkkinSoft.Sqlite", "NkkinSoft.Sqlite.RawProvider", "Microsoft.Data.Sqlite", "SQLitePCLRaw (raw)"], implementations);

void Measure4WithDapper(string workload, int operations, int expected, params Func<int>[] implementations) =>
    MeasureNamed(workload, operations, expected, ["NkkinSoft.Sqlite", "NkkinSoft.Sqlite.RawProvider", "Dapper", "Microsoft.Data.Sqlite", "SQLitePCLRaw (raw)"], implementations);

void MeasureNamed(string workload, int operations, int expected, string[] names, Func<int>[] implementations)
{
    var samples = new (double Us, double Bytes)[implementations.Length, rounds];
    for (var warmup = 0; warmup < 3; warmup++)
        foreach (var run in implementations)
            for (var n = 0; n < operations; n++) Check(run(), expected);

    for (var round = 0; round < rounds; round++)
    {
        for (var offset = 0; offset < implementations.Length; offset++)
        {
            var index = (round + offset) % implementations.Length;
            var run = implementations[index];
            var before = GC.GetAllocatedBytesForCurrentThread();
            var start = Stopwatch.GetTimestamp();
            long sum = 0;
            for (var n = 0; n < operations; n++) sum += run();
            var elapsed = Stopwatch.GetElapsedTime(start);
            var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            if (sum != (long)expected * operations) throw new InvalidOperationException($"Incorrect results in {workload} for {names[index]}.");
            samples[index, round] = (elapsed.TotalMicroseconds / operations, bytes / (double)operations);
        }
    }

    for (var index = 0; index < implementations.Length; index++)
    {
        var t = new double[rounds]; var b = new double[rounds];
        for (var r = 0; r < rounds; r++) (t[r], b[r]) = samples[index, r];
        Array.Sort(t); Array.Sort(b);
        Console.WriteLine(FormattableString.Invariant($"{workload} | {names[index]} | {t[rounds / 2]:F3} | {t[0]:F3} | {t[^1]:F3} | {b[rounds / 2]:F0}"));
    }
}

sealed class TicksDateTimeHandler : SqlMapper.TypeHandler<DateTime>
{
    public override void SetValue(IDbDataParameter parameter, DateTime value) => parameter.Value = value.Ticks;
    public override DateTime Parse(object value) => value is long ticks ? new DateTime(ticks) : Convert.ToDateTime(value);
}

public sealed class Data { public int Id { get; set; } public int Value { get; set; } }

public sealed class Wide
{
    [UpstreamOrm::NkkinSqlite.PrimaryKey, ForkOrm::NkkinSqlite.PrimaryKey, SQLite.PrimaryKey] public int Id { get; set; }
    public string? Name { get; set; }
    public long Big { get; set; }
    public double Score { get; set; }
    public bool Active { get; set; }
    public DateTime Created { get; set; }
    public int? Maybe { get; set; }
}

public sealed class Ins
{
    [UpstreamOrm::NkkinSqlite.PrimaryKey, UpstreamOrm::NkkinSqlite.AutoIncrement, ForkOrm::NkkinSqlite.PrimaryKey, ForkOrm::NkkinSqlite.AutoIncrement, SQLite.PrimaryKey, SQLite.AutoIncrement] public int Id { get; set; }
    public string Name { get; set; } = "";
    public int Value { get; set; }
}
