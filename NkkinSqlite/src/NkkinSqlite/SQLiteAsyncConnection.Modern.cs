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

using System.Collections;

namespace NkkinSqlite;

public sealed partial class SQLiteAsyncConnection
{
    // ------------------------------------------------------------------ interpolated SQL
    // A ref struct handler cannot cross an await, so these run synchronously when the connection is idle and
    // otherwise capture the command (SQL text + boxed arguments) for the awaited path.

    /// <inheritdoc cref="SQLiteConnection.ExecuteSql"/>
    public ValueTask<int> ExecuteSqlAsync(ref SqlInterpolatedStringHandler sql, CancellationToken cancellationToken = default)
    {
        if (TryEnterFast(cancellationToken))
        {
            try
            {
                return new ValueTask<int>(_connection.ExecuteSql(ref sql));
            }
            catch (Exception ex)
            {
                return Fault<int>(ex);
            }
            finally
            {
                _asyncLock.Release();
            }
        }

        var (text, args) = sql.ToCommand();
        sql.Dispose();
        return ExecuteAsync(text, cancellationToken, args);
    }

    /// <inheritdoc cref="SQLiteConnection.ExecuteScalarSql{T}"/>
    public ValueTask<T> ExecuteScalarSqlAsync<T>(ref SqlInterpolatedStringHandler sql, CancellationToken cancellationToken = default)
    {
        if (_readPool != null)
        {
            var (pooledSql, pooledArgs) = sql.ToCommand();
            sql.Dispose();
            return ExecuteScalarAsync<T>(pooledSql, cancellationToken, pooledArgs);
        }

        if (TryEnterFast(cancellationToken))
        {
            try
            {
                return new ValueTask<T>(_connection.ExecuteScalarSql<T>(ref sql));
            }
            catch (Exception ex)
            {
                return Fault<T>(ex);
            }
            finally
            {
                _asyncLock.Release();
            }
        }

        var (text, args) = sql.ToCommand();
        sql.Dispose();
        return ExecuteScalarAsync<T>(text, cancellationToken, args);
    }

    /// <inheritdoc cref="SQLiteConnection.QuerySql{T}(ref SqlInterpolatedStringHandler)"/>
    public ValueTask<List<T>> QuerySqlAsync<T>(ref SqlInterpolatedStringHandler sql, CancellationToken cancellationToken = default)
        where T : new()
    {
        if (_readPool != null)
        {
            var (pooledSql, pooledArgs) = sql.ToCommand();
            sql.Dispose();
            return QueryAsync<T>(pooledSql, cancellationToken, pooledArgs);
        }

        if (TryEnterFast(cancellationToken))
        {
            try
            {
                return new ValueTask<List<T>>(_connection.QuerySql<T>(ref sql));
            }
            catch (Exception ex)
            {
                return Fault<List<T>>(ex);
            }
            finally
            {
                _asyncLock.Release();
            }
        }

        var (text, args) = sql.ToCommand();
        sql.Dispose();
        return QueryAsync<T>(text, cancellationToken, args);
    }

    /// <inheritdoc cref="SQLiteConnection.FindWithQuerySql{T}"/>
    public ValueTask<T?> FindWithQuerySqlAsync<T>(ref SqlInterpolatedStringHandler sql, CancellationToken cancellationToken = default)
        where T : new()
    {
        if (_readPool != null)
        {
            var (pooledSql, pooledArgs) = sql.ToCommand();
            sql.Dispose();
            return FindWithQueryAsync<T>(pooledSql, cancellationToken, pooledArgs);
        }

        if (TryEnterFast(cancellationToken))
        {
            try
            {
                return new ValueTask<T?>(_connection.FindWithQuerySql<T>(ref sql));
            }
            catch (Exception ex)
            {
                return Fault<T?>(ex);
            }
            finally
            {
                _asyncLock.Release();
            }
        }

        var (text, args) = sql.ToCommand();
        sql.Dispose();
        return FindWithQueryAsync<T>(text, cancellationToken, args);
    }

    // ------------------------------------------------------------------ row readers

    /// <inheritdoc cref="SQLiteConnection.Query{T}(string, SQLiteRowReader{T}, ReadOnlySpan{object?})"/>
    public ValueTask<List<T>> QueryAsync<T>(string query, SQLiteRowReader<T> reader, CancellationToken cancellationToken = default, params object?[] args)
    {
        if (_readPool != null && TryRead(static (c, s) => c.Query(s.query, s.reader, s.args), (query, reader, args), cancellationToken, out var pooled))
            return pooled;
        return RunLocked(static (c, s) => c.Query(s.query, s.reader, s.args), (query, reader, args), cancellationToken);
    }

    // ------------------------------------------------------------------ bulk operations

    /// <inheritdoc cref="SQLiteConnection.InsertAll(IEnumerable, bool)"/>
    public ValueTask<int> InsertAllAsync(IEnumerable objects, bool runInTransaction = true, CancellationToken cancellationToken = default) =>
        RunLocked(static (c, s) => c.InsertAll(s.objects, s.runInTransaction), (objects, runInTransaction), cancellationToken);

    /// <inheritdoc cref="SQLiteConnection.InsertAll(IEnumerable, string, bool)"/>
    public ValueTask<int> InsertAllAsync(IEnumerable objects, string extra, bool runInTransaction = true, CancellationToken cancellationToken = default) =>
        RunLocked(static (c, s) => c.InsertAll(s.objects, s.extra, s.runInTransaction), (objects, extra, runInTransaction), cancellationToken);

    /// <inheritdoc cref="SQLiteConnection.InsertOrReplaceAll(IEnumerable, bool)"/>
    public ValueTask<int> InsertOrReplaceAllAsync(IEnumerable objects, bool runInTransaction = true, CancellationToken cancellationToken = default) =>
        RunLocked(static (c, s) => c.InsertOrReplaceAll(s.objects, s.runInTransaction), (objects, runInTransaction), cancellationToken);

    /// <inheritdoc cref="SQLiteConnection.UpdateAll(IEnumerable, bool)"/>
    public ValueTask<int> UpdateAllAsync(IEnumerable objects, bool runInTransaction = true, CancellationToken cancellationToken = default) =>
        RunLocked(static (c, s) => c.UpdateAll(s.objects, s.runInTransaction), (objects, runInTransaction), cancellationToken);

    // ------------------------------------------------------------------ WAL read pool

    private ReadConnectionPool? _readPool;

    /// <summary>
    /// Serves reads from up to <paramref name="maxReaders"/> read-only connections, in parallel with writes.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Requires a file database; the database is switched to WAL mode (readers never block the writer or each other).
    /// Queries, scalars, Find/Get and LINQ reads issued from different threads then run concurrently instead of
    /// queuing behind one connection.
    /// </para>
    /// <para>
    /// A read is sent to the writer instead when: a transaction is open on the writer (so it sees its own uncommitted
    /// changes), all readers are busy, the statement is not read-only (checked with <c>sqlite3_stmt_readonly</c>, so
    /// e.g. <c>INSERT … RETURNING</c> through <c>QueryAsync</c> still works), or the reader cannot run it (for example a
    /// TEMP table or a custom function registered only on the writer).
    /// </para>
    /// </remarks>
    public async ValueTask EnableReadPoolAsync(int maxReaders = 4, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxReaders, 1);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!NativeFast.IsAvailable)
            throw new PlatformNotSupportedException("The read pool needs the native fast path (e_sqlite3 resolvable by name).");

        var path = _connection.DatabasePath;
        if (path.Length == 0 || path == ":memory:" || path.Contains("mode=memory", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The read pool requires a file database.");

        var mode = await ExecuteScalarAsync<string>("PRAGMA journal_mode=WAL", cancellationToken).ConfigureAwait(false);
        if (!string.Equals(mode, "wal", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"The read pool requires WAL mode, but the database stayed in '{mode}' mode.");

        var pool = new ReadConnectionPool(_connection.ConnectionStringSource, maxReaders, _connection.BusyTimeout);
        Interlocked.Exchange(ref _readPool, pool)?.Dispose();
    }

    /// <summary>Stops using the read pool and closes its connections.</summary>
    public void DisableReadPool() => Interlocked.Exchange(ref _readPool, null)?.Dispose();

    /// <summary>Gets the maximum number of pooled readers (0 when the pool is disabled).</summary>
    public int ReadPoolSize => _readPool?.MaxReaders ?? 0;

    /// <summary>Gets the number of reader connections opened so far.</summary>
    public int ReadPoolConnectionsOpened => _readPool?.Created ?? 0;

    /// <summary>
    /// Runs a read on a pooled reader. Returns <c>false</c> (caller uses the writer) when the pool is off, all readers
    /// are busy, the writer is in a transaction, or the reader rejected the statement.
    /// </summary>
    private bool TryRead<TState, TResult>(Func<SQLiteConnection, TState, TResult> work, TState state, CancellationToken cancellationToken, out ValueTask<TResult> result)
    {
        result = default;
        var pool = _readPool;
        if (pool == null || cancellationToken.IsCancellationRequested)
            return false;
        if (_connection.IsInTransaction || !pool.TryRent(out var reader))
        {
            SQLiteMetrics.Increment(SQLiteMetrics.ReadPoolFallbacks);
            return false;
        }

        try
        {
            result = new ValueTask<TResult>(work(reader, state));
            SQLiteMetrics.Increment(SQLiteMetrics.ReadPoolReads);
            return true;
        }
        catch (ReadPoolWriteException)
        {
            SQLiteMetrics.Increment(SQLiteMetrics.ReadPoolFallbacks);
            return false;
        }
        catch (SQLiteException ex) when (ex.Result is Result.Error or Result.ReadOnly)
        {
            SQLiteMetrics.Increment(SQLiteMetrics.ReadPoolFallbacks);
            return false; // e.g. TEMP objects or functions that exist only on the writer: the writer reproduces real errors
        }
        catch (Exception ex)
        {
            result = Fault<TResult>(ex);
            return true;
        }
        finally
        {
            pool.Return(reader);
        }
    }

    // ------------------------------------------------------------------ tuning

    /// <inheritdoc cref="SQLiteConnection.ApplyPerformanceProfile"/>
    public ValueTask ApplyPerformanceProfileAsync(SQLitePerformanceProfile profile, CancellationToken cancellationToken = default) =>
        new(RunLocked(static (c, p) => { c.ApplyPerformanceProfile(p); return true; }, profile, cancellationToken).AsTask());

    /// <inheritdoc cref="SQLiteConnection.Optimize"/>
    public ValueTask OptimizeAsync(CancellationToken cancellationToken = default) =>
        new(RunLocked(static (c, _) => { c.Optimize(); return true; }, 0, cancellationToken).AsTask());

    /// <summary>Runs a read on a pooled reader when one is free (see <see cref="TryRead"/>).</summary>
    internal bool TryReadPooled<TState, TResult>(Func<SQLiteConnection, TState, TResult> work, TState state, CancellationToken cancellationToken, out ValueTask<TResult> result) =>
        TryRead(work, state, cancellationToken, out result);

    /// <summary>Runs work on the writer connection under its lock.</summary>
    internal ValueTask<TResult> RunOnConnection<TState, TResult>(Func<SQLiteConnection, TState, TResult> work, TState state, CancellationToken cancellationToken) =>
        RunLocked(work, state, cancellationToken);

    /// <summary>Runs <paramref name="work"/> under the connection lock; synchronous when uncontended.</summary>
    private ValueTask<TResult> RunLocked<TState, TResult>(Func<SQLiteConnection, TState, TResult> work, TState state, CancellationToken cancellationToken)
    {
        if (TryEnterFast(cancellationToken))
        {
            try
            {
                return new ValueTask<TResult>(work(_connection, state));
            }
            catch (Exception ex)
            {
                return Fault<TResult>(ex);
            }
            finally
            {
                _asyncLock.Release();
            }
        }

        return RunLockedSlow(work, state, cancellationToken);
    }

    private async ValueTask<TResult> RunLockedSlow<TState, TResult>(Func<SQLiteConnection, TState, TResult> work, TState state, CancellationToken cancellationToken)
    {
        await _asyncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return work(_connection, state);
        }
        finally
        {
            _asyncLock.Release();
        }
    }
}
