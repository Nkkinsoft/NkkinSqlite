extern alias UpstreamOrm;
extern alias ForkOrm;

using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Data.Sqlite;
using SQLitePCL;
using UpstreamConnection = UpstreamOrm::NkkinSqlite.SQLiteConnection;
using ForkConnection = ForkOrm::NkkinSqlite.SQLiteConnection;

const string lookup = "SELECT Value FROM Data WHERE Id = $value";
const string scan = "SELECT Id, Value FROM Data ORDER BY Id";
const string update = "UPDATE Data SET Value = Value + $value WHERE Id = 42";
const string setup = "CREATE TABLE Data(Id INTEGER PRIMARY KEY, Value INTEGER NOT NULL)";
const string seed = "WITH RECURSIVE numbers(n) AS (VALUES(1) UNION ALL SELECT n + 1 FROM numbers WHERE n < 128) INSERT INTO Data SELECT n, n FROM numbers";
const int rounds = 9;

Batteries.Init();
using var upstream = new UpstreamConnection(":memory:");
using var fork = new ForkConnection(":memory:");
using var microsoft = new SqliteConnection("Data Source=:memory:");
microsoft.Open();
Check(raw.sqlite3_open(":memory:", out var rawDb), raw.SQLITE_OK);
using var native = rawDb;

foreach (var sql in new[] { setup, seed })
{
    upstream.Execute(sql);
    fork.Execute(sql);
    using var cmd = MicrosoftCommand(sql);
    cmd.ExecuteNonQuery();
    Check(raw.sqlite3_exec(native, sql), raw.SQLITE_OK);
}

Console.WriteLine($"SQLite {raw.sqlite3_libversion().utf8_to_string()}, {RuntimeInformation.FrameworkDescription}, {RuntimeInformation.ProcessArchitecture}; {rounds} rounds per workload");
Console.WriteLine("Workload | Implementation | Median µs/op | Min µs/op | Max µs/op | Managed B/op");

Measure("Point read", 10000, 42,
    () => upstream.ExecuteScalar<int>(lookup, 42),
    () => fork.ExecuteScalar<int>(lookup, 42),
    () =>
    {
        using var cmd = MicrosoftCommand(lookup, 42);
        return Convert.ToInt32(cmd.ExecuteScalar());
    },
    () =>
    {
        using var stmt = RawStatement(lookup, 42);
        Check(raw.sqlite3_step(stmt), raw.SQLITE_ROW);
        return raw.sqlite3_column_int(stmt, 0);
    });

Measure("Map 128 rows", 500, 8256,
    () => Sum(upstream.Query<Data>(scan)),
    () => Sum(fork.Query<Data>(scan)),
    () =>
    {
        using var cmd = MicrosoftCommand(scan);
        using var reader = cmd.ExecuteReader();
        var rows = new List<Data>();
        while (reader.Read())
            rows.Add(new Data { Id = reader.GetInt32(0), Value = reader.GetInt32(1) });
        return Sum(rows);
    },
    () =>
    {
        using var stmt = RawStatement(scan);
        var rows = new List<Data>();
        int result;
        while ((result = raw.sqlite3_step(stmt)) == raw.SQLITE_ROW)
            rows.Add(new Data { Id = raw.sqlite3_column_int(stmt, 0), Value = raw.sqlite3_column_int(stmt, 1) });
        Check(result, raw.SQLITE_DONE);
        return Sum(rows);
    });

Measure("Single-row update", 6000, 1,
    () => upstream.Execute(update, 1),
    () => fork.Execute(update, 1),
    () =>
    {
        using var cmd = MicrosoftCommand(update, 1);
        return cmd.ExecuteNonQuery();
    },
    () =>
    {
        using var stmt = RawStatement(update, 1);
        Check(raw.sqlite3_step(stmt), raw.SQLITE_DONE);
        return raw.sqlite3_changes(native);
    });

SqliteCommand MicrosoftCommand(string sql, int? parameter = null)
{
    var cmd = microsoft.CreateCommand();
    cmd.CommandText = sql;
    if (parameter.HasValue)
        cmd.Parameters.AddWithValue("$value", parameter.Value);
    return cmd;
}

sqlite3_stmt RawStatement(string sql, int? parameter = null)
{
    var result = raw.sqlite3_prepare_v2(native, sql, out var stmt);
    try
    {
        Check(result, raw.SQLITE_OK);
        if (parameter.HasValue)
            Check(raw.sqlite3_bind_int(stmt, 1, parameter.Value), raw.SQLITE_OK);
        return stmt;
    }
    catch
    {
        stmt?.Dispose();
        throw;
    }
}

static int Sum(List<Data> rows)
{
    if (rows.Count != 128 || rows[0].Id != 1 || rows[^1].Id != 128)
        throw new InvalidOperationException("Unexpected rows.");
    var total = 0;
    foreach (var row in rows)
        total += row.Value;
    return total;
}

static void Check(int actual, int expected)
{
    if (actual != expected)
        throw new InvalidOperationException($"Expected {expected}, got {actual}.");
}

static void Measure(string workload, int operations, int expected, params Func<int>[] implementations)
{
    string[] names = ["NkkinSoft.Sqlite", "NkkinSoft.Sqlite.RawProvider", "Microsoft.Data.Sqlite.Core", "SQLitePCLRaw"];
    var samples = new (double Microseconds, double Bytes)[implementations.Length, rounds];
    for (var warmup = 0; warmup < 3; warmup++)
        foreach (var run in implementations)
            for (var n = 0; n < operations; n++)
                Check(run(), expected);

    for (var round = 0; round < rounds; round++)
    {
        for (var offset = 0; offset < implementations.Length; offset++)
        {
            var index = (round + offset) % implementations.Length;
            var run = implementations[index];
            var before = GC.GetAllocatedBytesForCurrentThread();
            var start = Stopwatch.GetTimestamp();
            long sum = 0;
            for (var n = 0; n < operations; n++)
                sum += run();
            var elapsed = Stopwatch.GetElapsedTime(start);
            var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            if (sum != (long)expected * operations)
                throw new InvalidOperationException($"Incorrect results in {workload} for {names[index]}.");
            samples[index, round] = (elapsed.TotalMicroseconds / operations, bytes / (double)operations);
        }
    }

    for (var index = 0; index < implementations.Length; index++)
    {
        var timings = new double[rounds];
        var bytes = new double[rounds];
        for (var round = 0; round < rounds; round++)
            (timings[round], bytes[round]) = samples[index, round];
        Array.Sort(timings);
        Array.Sort(bytes);
        Console.WriteLine(FormattableString.Invariant($"{workload} | {names[index]} | {timings[rounds / 2]:F3} | {timings[0]:F3} | {timings[^1]:F3} | {bytes[rounds / 2]:F0}"));
    }
}

public sealed class Data
{
    public int Id { get; set; }
    public int Value { get; set; }
}
