//
// Copyright (c) 2024 Nkkin
//
// Permission is hereby granted, free of charge, to any person obtaining a copy
// of this software and associated documentation files (the "Software"), to deal
// in the Software without restriction, including without limitation the rights
// to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
// copies of the Software, and to permit persons to whom the Software is
// furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in
// all copies or substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
// IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
// FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
// AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
// LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
// OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
// THE SOFTWARE.

using System.Diagnostics.Metrics;
using System.Runtime.CompilerServices;

namespace NkkinSqlite;

/// <summary>
/// Process-wide metrics published through <see cref="System.Diagnostics.Metrics"/> under the meter name
/// <c>"NkkinSqlite"</c>: collect them with OpenTelemetry (<c>AddMeter("NkkinSqlite")</c>),
/// <c>dotnet-counters monitor --counters NkkinSqlite</c>, or a <see cref="MeterListener"/>.
/// </summary>
/// <remarks>
/// Every instrument is a counter that costs one field check while nobody listens. Per-connection figures, including
/// SQLite's own page-cache counters, are available from <see cref="SQLiteConnection.GetStatistics"/>.
/// </remarks>
public static class SQLiteMetrics
{
    /// <summary>The meter name.</summary>
    public const string MeterName = "NkkinSqlite";

    private static readonly Meter s_meter = new(MeterName, typeof(SQLiteMetrics).Assembly.GetName().Version?.ToString());

    internal static readonly Counter<long> ConnectionsOpened =
        s_meter.CreateCounter<long>("nkkinsqlite.connections.opened", "{connection}", "Connections opened.");

    internal static readonly Counter<long> StatementsPrepared =
        s_meter.CreateCounter<long>("nkkinsqlite.statements.prepared", "{statement}", "Statements compiled by sqlite3_prepare (statement-cache misses).");

    internal static readonly Counter<long> StatementCacheHits =
        s_meter.CreateCounter<long>("nkkinsqlite.statements.cache_hits", "{statement}", "Statements served from a connection's prepared-statement cache.");

    internal static readonly Counter<long> QueriesTranslated =
        s_meter.CreateCounter<long>("nkkinsqlite.linq.translations", "{query}", "LINQ queries translated to SQL (translation-cache misses).");

    internal static readonly Counter<long> QueryTemplateHits =
        s_meter.CreateCounter<long>("nkkinsqlite.linq.cache_hits", "{query}", "LINQ queries that reused a cached translation.");

    internal static readonly Counter<long> TransactionsCommitted =
        s_meter.CreateCounter<long>("nkkinsqlite.transactions.committed", "{transaction}", "Transactions committed.");

    internal static readonly Counter<long> TransactionsRolledBack =
        s_meter.CreateCounter<long>("nkkinsqlite.transactions.rolled_back", "{transaction}", "Transactions rolled back.");

    internal static readonly Counter<long> ReadPoolReads =
        s_meter.CreateCounter<long>("nkkinsqlite.read_pool.reads", "{operation}", "Async reads served by a pooled read-only connection.");

    internal static readonly Counter<long> ReadPoolFallbacks =
        s_meter.CreateCounter<long>("nkkinsqlite.read_pool.fallbacks", "{operation}", "Async reads re-run on the writer (pool busy, statement writes, or reader error).");

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void Increment(Counter<long> counter)
    {
        if (counter.Enabled)
            counter.Add(1);
    }
}

/// <summary>A snapshot of one connection's statement cache and SQLite memory/page-cache counters.</summary>
/// <param name="StatementsPrepared">Statements compiled on this connection (statement-cache misses).</param>
/// <param name="StatementCacheHits">Statements served from the prepared-statement cache.</param>
/// <param name="CachedStatements">Statements currently held by the cache.</param>
/// <param name="PageCacheHits">SQLite page-cache hits (<c>SQLITE_DBSTATUS_CACHE_HIT</c>).</param>
/// <param name="PageCacheMisses">SQLite page-cache misses (<c>SQLITE_DBSTATUS_CACHE_MISS</c>).</param>
/// <param name="PageCacheWrites">Pages written to disk (<c>SQLITE_DBSTATUS_CACHE_WRITE</c>).</param>
/// <param name="PageCacheBytes">Heap memory used by the page cache (<c>SQLITE_DBSTATUS_CACHE_USED</c>).</param>
/// <param name="SchemaBytes">Heap memory used by schemas (<c>SQLITE_DBSTATUS_SCHEMA_USED</c>).</param>
/// <param name="StatementBytes">Heap memory used by prepared statements (<c>SQLITE_DBSTATUS_STMT_USED</c>).</param>
public readonly record struct SQLiteConnectionStatistics(
    long StatementsPrepared,
    long StatementCacheHits,
    int CachedStatements,
    int PageCacheHits,
    int PageCacheMisses,
    int PageCacheWrites,
    int PageCacheBytes,
    int SchemaBytes,
    int StatementBytes)
{
    /// <summary>Gets the share of statement acquisitions served by the cache (0 to 1).</summary>
    public double StatementCacheHitRatio =>
        StatementsPrepared + StatementCacheHits == 0 ? 0 : (double)StatementCacheHits / (StatementsPrepared + StatementCacheHits);

    /// <summary>Gets the share of page reads served by SQLite's page cache (0 to 1).</summary>
    public double PageCacheHitRatio =>
        PageCacheHits + PageCacheMisses == 0 ? 0 : (double)PageCacheHits / (PageCacheHits + PageCacheMisses);
}

public sealed partial class SQLiteConnection
{
    private long _statementsPreparedCount;
    private long _statementCacheHitCount;

    /// <summary>Returns this connection's statement-cache and SQLite memory/page-cache counters.</summary>
    /// <param name="resetPageCounters">Reset SQLite's page-cache hit/miss/write counters after reading them.</param>
    public SQLiteConnectionStatistics GetStatistics(bool resetPageCounters = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        int cached;
        long prepared, hits;
        lock (_cacheLock)
        {
            cached = _statementCache.Count;
            prepared = _statementsPreparedCount;
            hits = _statementCacheHitCount;
        }

        var db = _dbPtr;
        if (db == IntPtr.Zero)
            return new SQLiteConnectionStatistics(prepared, hits, cached, 0, 0, 0, 0, 0, 0);

        var reset = resetPageCounters ? 1 : 0;
        return new SQLiteConnectionStatistics(
            prepared, hits, cached,
            PageCacheHits: Status(db, 7, reset),
            PageCacheMisses: Status(db, 8, reset),
            PageCacheWrites: Status(db, 9, reset),
            PageCacheBytes: Status(db, 1, 0),
            SchemaBytes: Status(db, 2, 0),
            StatementBytes: Status(db, 3, 0));

        static int Status(IntPtr db, int op, int reset) =>
            NativeFast.sqlite3_db_status(db, op, out var current, out _, reset) == RawApi.SQLITE_OK ? current : 0;
    }
}
