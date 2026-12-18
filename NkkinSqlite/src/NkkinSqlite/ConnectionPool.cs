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
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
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
    private readonly ConcurrentQueue<PooledConnection> _availableConnections = new();
    private readonly ConcurrentDictionary<int, PooledConnection> _inUseConnections = new();
    private readonly Timer _cleanupTimer;
    private readonly SemaphoreSlim _creationLock = new(1, 1);
    private readonly object _statsLock = new();
    private int _totalCreated;
    private int _totalDisposed;
    private volatile bool _disposed;

    /// <summary>
    /// Gets the connection string used by this pool.
    /// </summary>
    public string ConnectionString => _connectionString;

    /// <summary>
    /// Gets the maximum pool size.
    /// </summary>
    public int MaxPoolSize => _maxPoolSize;

    /// <summary>
    /// Gets the current number of available connections in the pool.
    /// </summary>
    public int AvailableCount => _availableConnections.Count;

    /// <summary>
    /// Gets the current number of in-use connections.
    /// </summary>
    public int InUseCount => _inUseConnections.Count;

    /// <summary>
    /// Gets the total number of connections created since pool creation.
    /// </summary>
    public int TotalCreated
    {
        get { lock (_statsLock) return _totalCreated; }
    }

    /// <summary>
    /// Gets the total number of connections disposed since pool creation.
    /// </summary>
    public int TotalDisposed
    {
        get { lock (_statsLock) return _totalDisposed; }
    }

    /// <summary>
    /// Initializes a new connection pool.
    /// </summary>
    /// <param name="connectionString">The connection string or database path.</param>
    /// <param name="maxPoolSize">Maximum number of connections in the pool.</param>
    /// <param name="idleTimeout">Time after which idle connections are closed.</param>
    public SQLiteConnectionPool(
        string connectionString,
        int maxPoolSize = 10,
        TimeSpan? idleTimeout = null)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new ArgumentException("Connection string cannot be empty", nameof(connectionString));
        if (maxPoolSize <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxPoolSize), "Max pool size must be positive");

        _connectionString = connectionString;
        _connectionStringParsed = SQLiteConnectionString.Parse(connectionString);
        _maxPoolSize = maxPoolSize;
        _idleTimeout = idleTimeout ?? TimeSpan.FromMinutes(5);

        // Start cleanup timer
        _cleanupTimer = new Timer(CleanupIdleConnections, null,
            TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
    }

    /// <summary>
    /// Gets a connection from the pool.
    /// </summary>
    public SQLiteConnection Acquire()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        // Try to get an existing connection
        if (_availableConnections.TryDequeue(out var pooled))
        {
            if (pooled.IsValid)
            {
                pooled.LastUsed = DateTime.UtcNow;
                _inUseConnections.TryAdd(pooled.Id, pooled);
                return pooled.Connection;
            }
            else
            {
                // Connection is stale, dispose and create new
                pooled.Dispose();
                Interlocked.Increment(ref _totalDisposed);
            }
        }

        // Create new connection
        return CreateNewConnection();
    }

    /// <summary>
    /// Asynchronously gets a connection from the pool.
    /// </summary>
    public async ValueTask<SQLiteAsyncConnection> AcquireAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_availableConnections.TryDequeue(out var pooled))
        {
            if (pooled.IsValid)
            {
                pooled.LastUsed = DateTime.UtcNow;
                _inUseConnections.TryAdd(pooled.Id, pooled);
                return new SQLiteAsyncConnection(pooled.Connection);
            }
            else
            {
                pooled.Dispose();
                Interlocked.Increment(ref _totalDisposed);
            }
        }

        // Create new connection
        var syncConn = CreateNewConnection();
        return new SQLiteAsyncConnection(syncConn);
    }

    /// <summary>
    /// Releases a connection back to the pool.
    /// </summary>
    public void Release(SQLiteConnection connection)
    {
        if (_disposed) return;

        // Find the pooled connection
        var pooled = _inUseConnections.Values.FirstOrDefault(p => p.Connection == connection);
        if (pooled == null)
        {
            // Not from this pool, just dispose
            connection.Dispose();
            return;
        }

        if (_inUseConnections.TryRemove(pooled.Id, out _))
        {
            pooled.LastUsed = DateTime.UtcNow;
            if (pooled.IsValid && _availableConnections.Count < _maxPoolSize)
            {
                _availableConnections.Enqueue(pooled);
            }
            else
            {
                pooled.Dispose();
                Interlocked.Increment(ref _totalDisposed);
            }
        }
    }

    /// <summary>
    /// Asynchronously releases a connection back to the pool.
    /// </summary>
    public async ValueTask ReleaseAsync(SQLiteAsyncConnection asyncConnection, CancellationToken cancellationToken = default)
    {
        if (_disposed) return;

        var connection = asyncConnection.Connection;
        Release(connection);
        await ValueTask.CompletedTask;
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
        var conn = await AcquireAsync(cancellationToken);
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
        var conn = await AcquireAsync(cancellationToken);
        try
        {
            await action(conn).ConfigureAwait(false);
        }
        finally
        {
            await ReleaseAsync(conn).ConfigureAwait(false);
        }
    }

    private SQLiteConnection CreateNewConnection()
    {
        _creationLock.Wait();
        try
        {
            var connection = new SQLiteConnection(_connectionStringParsed);
            var pooled = new PooledConnection(connection);
            Interlocked.Increment(ref _totalCreated);
            _inUseConnections.TryAdd(pooled.Id, pooled);
            return connection;
        }
        finally
        {
            _creationLock.Release();
        }
    }

    private void CleanupIdleConnections(object? state)
    {
        if (_disposed) return;

        var now = DateTime.UtcNow;
        var toRemove = new List<PooledConnection>();

        while (_availableConnections.TryDequeue(out var pooled))
        {
            if (now - pooled.LastUsed > _idleTimeout || !pooled.IsValid)
            {
                toRemove.Add(pooled);
            }
            else
            {
                _availableConnections.Enqueue(pooled);
                break; // Queue is ordered by last used, so we can stop
            }
        }

        foreach (var pooled in toRemove)
        {
            pooled.Dispose();
            Interlocked.Increment(ref _totalDisposed);
        }
    }

    private sealed class PooledConnection
    {
        public int Id { get; }
        public SQLiteConnection Connection { get; }
        public DateTime LastUsed { get; set; }
        public bool IsValid => !Connection.IsDisposed && Connection.IsOpen;

        public PooledConnection(SQLiteConnection connection)
        {
            Id = Interlocked.Increment(ref _nextId);
            Connection = connection;
            LastUsed = DateTime.UtcNow;
        }

        public void Dispose()
        {
            Connection?.Dispose();
        }

        private static int _nextId;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _cleanupTimer.Dispose();
        _creationLock.Dispose();

        while (_availableConnections.TryDequeue(out var pooled))
        {
            pooled.Dispose();
            Interlocked.Increment(ref _totalDisposed);
        }

        foreach (var pooled in _inUseConnections.Values)
        {
            pooled.Dispose();
            Interlocked.Increment(ref _totalDisposed);
        }

        _inUseConnections.Clear();
        _availableConnections.Clear();
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;

        _cleanupTimer.Dispose();
        _creationLock.Dispose();

        while (_availableConnections.TryDequeue(out var pooled))
        {
            pooled.Dispose();
            Interlocked.Increment(ref _totalDisposed);
        }

        foreach (var pooled in _inUseConnections.Values)
        {
            pooled.Dispose();
            Interlocked.Increment(ref _totalDisposed);
        }

        _inUseConnections.Clear();
        _availableConnections.Clear();

        await ValueTask.CompletedTask;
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
        return new SQLiteConnectionPool(connectionString.DatabasePath, maxPoolSize, idleTimeout);
    }
}