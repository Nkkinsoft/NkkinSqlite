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

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace NkkinSqlite;

/// <summary>
/// High-performance connection pool for SQLite connections.
/// Thread-safe and optimized for high-concurrency scenarios.
/// </summary>
public sealed class SQLiteConnectionPool : IDisposable, IAsyncDisposable
{
    private readonly string _connectionString;
    private readonly SQLiteConnectionString _connectionStringParsed;
    private readonly int _maxPoolSize;
    private readonly TimeSpan _idleTimeout;
    // Idle connections, most recently returned last. Leases take from the end (LIFO), so the warmest connection
    // (statement cache, page cache) is reused and surplus connections left over from a burst really go idle and
    // are closed by the cleanup, instead of being kept alive by round-robin reuse.
    private readonly List<PooledConnection> _availableConnections = new();
    private readonly Dictionary<SQLiteConnection, PooledConnection> _connections = new(ReferenceEqualityComparer.Instance);
    private readonly Timer _cleanupTimer;
    private readonly SemaphoreSlim _leaseSlots;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly object _gate = new();
    private int _inUseCount;
    private int _totalCreated;
    private int _totalDisposed;
    private volatile bool _disposed;

    /// <summary>
    /// Gets the connection string used by this pool.
    /// </summary>
    public string ConnectionString => _connectionString;

    /// <summary>
    /// Gets the maximum number of simultaneous leases and live connections.
    /// </summary>
    public int MaxPoolSize => _maxPoolSize;

    /// <summary>
    /// Gets the current number of available connections in the pool.
    /// </summary>
    public int AvailableCount { get { lock (_gate) return _availableConnections.Count; } }

    /// <summary>
    /// Gets the current number of in-use connections.
    /// </summary>
    public int InUseCount { get { lock (_gate) return _inUseCount; } }

    /// <summary>
    /// Gets the total number of connections created since pool creation.
    /// </summary>
    public int TotalCreated
    {
        get { lock (_gate) return _totalCreated; }
    }

    /// <summary>
    /// Gets the total number of connections disposed since pool creation.
    /// </summary>
    public int TotalDisposed
    {
        get { lock (_gate) return _totalDisposed; }
    }

    /// <summary>
    /// Initializes a new connection pool.
    /// </summary>
    /// <param name="connectionString">The connection string or database path.</param>
    /// <param name="maxPoolSize">Maximum number of live connections and concurrent leases.</param>
    /// <param name="idleTimeout">Time after which idle connections are closed.</param>
    public SQLiteConnectionPool(
        string connectionString,
        int maxPoolSize = 10,
        TimeSpan? idleTimeout = null)
        : this(connectionString, ParsePoolConnectionString(connectionString), maxPoolSize, idleTimeout)
    {
    }

    internal SQLiteConnectionPool(SQLiteConnectionString connectionString, int maxPoolSize, TimeSpan? idleTimeout)
        : this(connectionString.DatabasePath, connectionString, maxPoolSize, idleTimeout)
    {
    }

    private SQLiteConnectionPool(string connectionString, SQLiteConnectionString parsed, int maxPoolSize, TimeSpan? idleTimeout)
    {
        if (string.IsNullOrWhiteSpace(parsed.DatabasePath))
            throw new ArgumentException("Connection string cannot be empty", nameof(connectionString));
        if (maxPoolSize <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxPoolSize), "Max pool size must be positive");

        _connectionString = connectionString;
        _connectionStringParsed = parsed;
        _maxPoolSize = maxPoolSize;
        _leaseSlots = new SemaphoreSlim(maxPoolSize, maxPoolSize);
        _idleTimeout = idleTimeout ?? TimeSpan.FromMinutes(5);

        // Check at least once a minute, and as often as the idle timeout for shorter timeouts,
        // so an idle connection never outlives its timeout by more than one period.
        var period = _idleTimeout > TimeSpan.Zero
            ? TimeSpan.FromTicks(Math.Clamp(_idleTimeout.Ticks, MinimumCleanupPeriod.Ticks, MaximumCleanupPeriod.Ticks))
            : MaximumCleanupPeriod;
        _cleanupTimer = new Timer(CleanupIdleConnections, null, period, period);
    }

    private static SQLiteConnectionString ParsePoolConnectionString(string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new ArgumentException("Connection string cannot be empty", nameof(connectionString));
        // The existing API documents either a key/value string or a bare database path.
        // A path containing '=' can be supplied via Data Source=<path> or the typed overload.
        return connectionString.Contains('=')
            ? SQLiteConnectionString.Parse(connectionString)
            : new SQLiteConnectionString(connectionString, SQLiteOpenFlags.Create | SQLiteOpenFlags.ReadWrite);
    }

    /// <summary>
    /// Gets a connection from the pool, waiting if all lease slots are in use.
    /// Release it before making another acquisition when the pool is at capacity.
    /// </summary>
    public SQLiteConnection Acquire()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        try
        {
            if (!_leaseSlots.Wait(0))
                _leaseSlots.Wait(_shutdown.Token);
        }
        catch (OperationCanceledException) when (_disposed)
        {
            throw new ObjectDisposedException(nameof(SQLiteConnectionPool));
        }

        return RentSlot();
    }

    /// <summary>
    /// Asynchronously waits for a connection from the pool. Native SQLite connection
    /// initialization itself is synchronous. The cancellation token cancels waiting.
    /// </summary>
    public async ValueTask<SQLiteAsyncConnection> AcquireAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();

        if (!_leaseSlots.Wait(0))
        {
            try
            {
                if (cancellationToken.CanBeCanceled)
                {
                    using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
                    await _leaseSlots.WaitAsync(linked.Token).ConfigureAwait(false);
                }
                else
                {
                    await _leaseSlots.WaitAsync(_shutdown.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (_disposed && !cancellationToken.IsCancellationRequested)
            {
                throw new ObjectDisposedException(nameof(SQLiteConnectionPool));
            }
        }

        return new SQLiteAsyncConnection(RentSlot(cancellationToken));
    }

    private static readonly TimeSpan MinimumCleanupPeriod = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan MaximumCleanupPeriod = TimeSpan.FromMinutes(1);

    private SQLiteConnection RentSlot(CancellationToken cancellationToken = default)
    {
        List<SQLiteConnection>? broken = null;
        try
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                cancellationToken.ThrowIfCancellationRequested();

                while (_availableConnections.Count > 0)
                {
                    var last = _availableConnections.Count - 1;
                    var pooled = _availableConnections[last];
                    _availableConnections.RemoveAt(last);
                    if (pooled.IsValid)
                    {
                        pooled.IsLeased = true;
                        _inUseCount++;
                        return pooled.Connection;
                    }

                    (broken ??= new()).Add(Untrack(pooled));
                }
            }

            // Close idle connections found broken before opening a replacement, so the pool never holds more
            // native connections than MaxPoolSize. Closing is I/O and stays outside the lock.
            CloseDiscarded(broken);
            broken = null;

            // Opening a native connection does file I/O; do it outside the lock so returns and reuse of
            // idle connections are never stuck behind it. The lease slot already bounds the number of opens.
            var connection = new SQLiteConnection(_connectionStringParsed);
            lock (_gate)
            {
                if (_disposed)
                {
                    connection.Dispose();
                    throw new ObjectDisposedException(nameof(SQLiteConnectionPool));
                }

                _connections.Add(connection, new PooledConnection(connection));
                _totalCreated++;
                _inUseCount++;
                return connection;
            }
        }
        catch
        {
            _leaseSlots.Release();
            throw;
        }
        finally
        {
            // Only set when a valid idle connection was handed out above; it never throws.
            CloseDiscarded(broken);
        }
    }

    /// <summary>
    /// Releases a connection back to the pool. Pending transactions are rolled
    /// back; a connection which cannot be reset is discarded. Foreign and already
    /// idle connections are ignored. A lease must not be used after release.
    /// </summary>
    public void Release(SQLiteConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        PooledConnection? pooled;
        bool discard;
        lock (_gate)
        {
            // Do not close foreign connections or a connection already returned to
            // the idle queue. As with any raw connection pool, a borrower must not
            // use the connection (or release it again) after it has been returned.
            if (!_connections.TryGetValue(connection, out pooled) || !pooled.IsLeased)
                return;

            // Marking it returned first makes a second Release a no-op while this one finishes.
            pooled.IsLeased = false;
            _inUseCount--;
            discard = _disposed || !pooled.IsValid;

            // Common case: a clean, open connection goes straight back to the idle list.
            if (!discard && !NeedsReset(connection))
            {
                pooled.LastUsedTicks = Environment.TickCount64;
                _availableConnections.Add(pooled);
                _leaseSlots.Release();
                return;
            }
        }

        // A rollback or a close is I/O, so it runs outside the lock. The connection belongs to
        // nobody else until it is back in the idle list.
        try
        {
            if (!discard)
            {
                try
                {
                    connection.ResetPoolTransaction();
                }
                catch (SQLiteException)
                {
                    discard = true;
                }
                catch
                {
                    discard = true;
                    throw;
                }
            }
        }
        finally
        {
            lock (_gate)
            {
                // The pool may have been disposed while the transaction was rolled back.
                discard |= _disposed || !pooled.IsValid;
                if (discard)
                {
                    Untrack(pooled);
                }
                else
                {
                    pooled.LastUsedTicks = Environment.TickCount64;
                    _availableConnections.Add(pooled);
                }
            }

            try
            {
                // Close before freeing the lease, so a waiter that opens a new connection never
                // takes the pool above MaxPoolSize native connections.
                if (discard)
                    CloseDiscarded(connection);
            }
            finally
            {
                _leaseSlots.Release();
            }
        }
    }

    /// <summary>
    /// Releases a connection back to the pool. Cleanup cannot be cancelled.
    /// </summary>
    public ValueTask ReleaseAsync(SQLiteAsyncConnection asyncConnection, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(asyncConnection);
        Release(asyncConnection.Connection);
        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// Executes an action with a connection from the pool.
    /// </summary>
    public T Use<T>(Func<SQLiteConnection, T> action)
    {
        var conn = Acquire();
        try
        {
            return action(conn);
        }
        finally
        {
            Release(conn);
        }
    }

    /// <summary>
    /// Executes an async action with a connection from the pool.
    /// </summary>
    public async ValueTask<T> UseAsync<T>(Func<SQLiteAsyncConnection, ValueTask<T>> action, CancellationToken cancellationToken = default)
    {
        var conn = await AcquireAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await action(conn).ConfigureAwait(false);
        }
        finally
        {
            await ReleaseAsync(conn).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Executes an action with a connection from the pool.
    /// </summary>
    public void Use(Action<SQLiteConnection> action)
    {
        var conn = Acquire();
        try
        {
            action(conn);
        }
        finally
        {
            Release(conn);
        }
    }

    /// <summary>
    /// Executes an async action with a connection from the pool.
    /// </summary>
    public async ValueTask UseAsync(Func<SQLiteAsyncConnection, ValueTask> action, CancellationToken cancellationToken = default)
    {
        var conn = await AcquireAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await action(conn).ConfigureAwait(false);
        }
        finally
        {
            await ReleaseAsync(conn).ConfigureAwait(false);
        }
    }

    private void CleanupIdleConnections(object? state)
    {
        List<SQLiteConnection>? expired = null;
        lock (_gate)
        {
            if (_disposed) return;

            // A monotonic clock: moving the wall clock back can't keep an idle connection open.
            var now = Environment.TickCount64;
            var idleMs = (long)_idleTimeout.TotalMilliseconds;
            // Oldest first; the list is at most MaxPoolSize long.
            var kept = 0;
            for (var i = 0; i < _availableConnections.Count; i++)
            {
                var pooled = _availableConnections[i];
                if (now - pooled.LastUsedTicks > idleMs || !pooled.IsValid)
                    (expired ??= new()).Add(Untrack(pooled));
                else
                    _availableConnections[kept++] = pooled;
            }
            _availableConnections.RemoveRange(kept, _availableConnections.Count - kept);
        }

        // Closing can checkpoint the WAL; keep it off the lock. This runs on a timer thread, where an
        // exception would end the process, so CloseDiscarded never throws.
        CloseDiscarded(expired);
    }

    private static bool NeedsReset(SQLiteConnection connection)
    {
        try
        {
            return connection.NeedsPoolReset;
        }
        catch (Exception)
        {
            // Let ResetPoolTransaction decide, outside the lock.
            return true;
        }
    }

    /// <summary>Stops tracking a connection the pool is discarding. Call under <c>_gate</c>, then close it outside.</summary>
    private SQLiteConnection Untrack(PooledConnection pooled)
    {
        _connections.Remove(pooled.Connection);
        _totalDisposed++;
        return pooled.Connection;
    }

    private static void CloseDiscarded(List<SQLiteConnection>? connections)
    {
        if (connections is null) return;
        foreach (var connection in connections)
            CloseDiscarded(connection);
    }

    /// <summary>
    /// Closes a connection the pool no longer uses. Nobody is left to act on a failure to close a
    /// discarded (often already broken) connection, and it must not stop the others from closing.
    /// </summary>
    private static void CloseDiscarded(SQLiteConnection connection)
    {
        try
        {
            connection.Dispose();
        }
        catch (Exception)
        {
            // Ignored: see above.
        }
    }

    private sealed class PooledConnection
    {
        public SQLiteConnection Connection { get; }
        public long LastUsedTicks { get; set; }
        public bool IsLeased { get; set; } = true;
        public bool IsValid => !Connection.IsDisposed && Connection.IsOpen;

        public PooledConnection(SQLiteConnection connection)
        {
            Connection = connection;
            LastUsedTicks = Environment.TickCount64;
        }
    }

    /// <summary>
    /// Closes idle connections and wakes waiting acquisitions. Checked-out
    /// connections are closed when returned, not during active work.
    /// </summary>
    public void Dispose()
    {
        List<SQLiteConnection>? idle = null;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _cleanupTimer.Dispose();
            foreach (var pooled in _availableConnections)
                (idle ??= new()).Add(Untrack(pooled));
            _availableConnections.Clear();
        }

        try
        {
            CloseDiscarded(idle);
        }
        finally
        {
            // Waiters and active borrowers may still unwind; keep the lease
            // semaphore alive until they are done. No OS wait handle is created.
            _shutdown.Cancel();
        }
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// Extension methods for SQLiteConnectionPool.
/// </summary>
public static class ConnectionPoolExtensions
{
    /// <summary>
    /// Creates a connection pool from a connection string.
    /// </summary>
    public static SQLiteConnectionPool CreatePool(
        this string connectionString,
        int maxPoolSize = 10,
        TimeSpan? idleTimeout = null)
    {
        return new SQLiteConnectionPool(connectionString, maxPoolSize, idleTimeout);
    }

    /// <summary>
    /// Creates a connection pool from a SQLiteConnectionString.
    /// </summary>
    public static SQLiteConnectionPool CreatePool(
        this SQLiteConnectionString connectionString,
        int maxPoolSize = 10,
        TimeSpan? idleTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(connectionString);
        return new SQLiteConnectionPool(connectionString, maxPoolSize, idleTimeout);
    }
}