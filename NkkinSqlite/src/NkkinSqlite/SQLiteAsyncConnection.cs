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
using System.Collections.Immutable;
using System.Data;
using System.Globalization;
using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace NkkinSqlite;

/// <summary>
/// Async wrapper around SQLiteConnection providing true async operations using ValueTask and ValueTask-based APIs.
/// Unlike the legacy SQLiteAsyncConnection, this uses actual async I/O where possible and avoids Task.Factory.StartNew.
/// </summary>
public sealed partial class SQLiteAsyncConnection : IDisposable, IAsyncDisposable
{
    private readonly SQLiteConnection _connection;
    internal SemaphoreSlim AsyncLock => _asyncLock;
    private readonly SemaphoreSlim _asyncLock = new(1, 1);
    private bool _disposed;

    /// <summary>
    /// Gets the underlying synchronous connection.
    /// </summary>
    public SQLiteConnection Connection => _connection;

    // Fast path: when the connection is idle (the common case) the call completes synchronously without an async
    // state machine, a SemaphoreSlim waiter or any allocation; under contention it falls back to the awaited path.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool TryEnterFast(CancellationToken cancellationToken) =>
        !cancellationToken.IsCancellationRequested && _asyncLock.Wait(0);

    private static ValueTask<TResult> Fault<TResult>(Exception ex) =>
        ex is OperationCanceledException oce && oce.CancellationToken.IsCancellationRequested
            ? ValueTask.FromCanceled<TResult>(oce.CancellationToken)
            : ValueTask.FromException<TResult>(ex);

    private static ValueTask Fault(Exception ex) =>
        ex is OperationCanceledException oce && oce.CancellationToken.IsCancellationRequested
            ? ValueTask.FromCanceled(oce.CancellationToken)
            : ValueTask.FromException(ex);


    /// <summary>
    /// Initializes a new instance with a database path.
    /// </summary>
    public SQLiteAsyncConnection(string databasePath, bool storeDateTimeAsTicks = true)
        : this(new SQLiteConnectionString(databasePath, SQLiteOpenFlags.ReadWrite | SQLiteOpenFlags.Create, storeDateTimeAsTicks))
    {
    }

    /// <summary>
    /// Initializes a new instance with a database path and open flags.
    /// </summary>
    public SQLiteAsyncConnection(string databasePath, SQLiteOpenFlags openFlags, bool storeDateTimeAsTicks = true)
        : this(new SQLiteConnectionString(databasePath, openFlags, storeDateTimeAsTicks))
    {
    }

    /// <summary>
    /// Initializes a new instance with a connection string.
    /// </summary>
    public SQLiteAsyncConnection(SQLiteConnectionString connectionString)
    {
        ArgumentNullException.ThrowIfNull(connectionString);
        _connection = new SQLiteConnection(connectionString);
    }

    /// <summary>
    /// Initializes a new instance wrapping an existing connection.
    /// </summary>
    public SQLiteAsyncConnection(SQLiteConnection connection)
    {
        _connection = connection ?? throw new ArgumentNullException(nameof(connection));
    }

    #region Properties

    /// <summary>
    /// Gets the native SQLite database handle.
    /// </summary>
    public sqlite3 Handle => _connection.Handle;

    /// <summary>
    /// Gets the database file path.
    /// </summary>
    public string DatabasePath => _connection.DatabasePath;

    /// <summary>
    /// Gets the SQLite library version number.
    /// </summary>
    public int LibVersionNumber => _connection.LibVersionNumber;

    /// <summary>
    /// Gets or sets whether to trace query execution times.
    /// </summary>
    public bool TimeExecution
    {
        get => _connection.TimeExecution;
        set => _connection.TimeExecution = value;
    }

    /// <summary>
    /// Gets or sets whether to trace queries.
    /// </summary>
    public bool Trace
    {
        get => _connection.Trace;
        set => _connection.Trace = value;
    }

    /// <summary>
    /// Gets or sets the trace delegate.
    /// </summary>
    public Action<string>? Tracer
    {
        get => _connection.Tracer;
        set => _connection.Tracer = value;
    }

    /// <summary>
    /// Gets whether DateTime values are stored as ticks.
    /// </summary>
    public bool StoreDateTimeAsTicks => _connection.StoreDateTimeAsTicks;

    /// <summary>
    /// Gets whether TimeSpan values are stored as ticks.
    /// </summary>
    public bool StoreTimeSpanAsTicks => _connection.StoreTimeSpanAsTicks;

    /// <summary>
    /// Gets the DateTime string format.
    /// </summary>
    public string DateTimeStringFormat => _connection.DateTimeStringFormat;

    /// <summary>
    /// Gets the DateTimeStyles for parsing.
    /// </summary>
    public DateTimeStyles DateTimeStyle => _connection.DateTimeStyle;

    /// <summary>
    /// Gets or sets the busy timeout.
    /// </summary>
    public TimeSpan BusyTimeout
    {
        get => _connection.BusyTimeout;
        set => _connection.BusyTimeout = value;
    }

    /// <summary>
    /// Gets whether a transaction is in progress.
    /// </summary>
    public bool IsInTransaction => _connection.IsInTransaction;

    /// <summary>
    /// Gets all table mappings known to this connection.
    /// </summary>
    public IEnumerable<TableMapping> TableMappings => _connection.TableMappings;

    /// <summary>
    /// Event raised when a table changes.
    /// </summary>
    public event EventHandler<NotifyTableChangedEventArgs>? TableChanged
    {
        add => _connection.TableChanged += value;
        remove => _connection.TableChanged -= value;
    }

    #endregion

    #region Database Configuration

    /// <summary>
    /// Enables write-ahead logging for better concurrency.
    /// </summary>
    public ValueTask EnableWriteAheadLoggingAsync(CancellationToken cancellationToken = default)
    {
        if (TryEnterFast(cancellationToken))
        {
            try
            {
                    _connection.EnableWriteAheadLogging();
                return default;
            }
            catch (Exception ex)
            {
                return Fault(ex);
            }
            finally
            {
                _asyncLock.Release();
            }
        }

        return EnableWriteAheadLoggingAsyncSlow(cancellationToken);
    }

    private async ValueTask EnableWriteAheadLoggingAsyncSlow(CancellationToken cancellationToken)
    {
        await _asyncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _connection.EnableWriteAheadLogging();
        }
        finally
        {
            _asyncLock.Release();
        }
    }

    /// <summary>
    /// Sets the encryption key for the database.
    /// </summary>
    public ValueTask SetKeyAsync(string key, CancellationToken cancellationToken = default)
    {
        if (TryEnterFast(cancellationToken))
        {
            try
            {
                    _connection.SetKey(key);
                return default;
            }
            catch (Exception ex)
            {
                return Fault(ex);
            }
            finally
            {
                _asyncLock.Release();
            }
        }

        return SetKeyAsyncSlow(key, cancellationToken);
    }

    private async ValueTask SetKeyAsyncSlow(string key, CancellationToken cancellationToken)
    {
        await _asyncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _connection.SetKey(key);
        }
        finally
        {
            _asyncLock.Release();
        }
    }

    /// <summary>
    /// Sets the encryption key for the database (binary key).
    /// </summary>
    public ValueTask SetKeyAsync(byte[] key, CancellationToken cancellationToken = default)
    {
        if (TryEnterFast(cancellationToken))
        {
            try
            {
                    _connection.SetKey(key);
                return default;
            }
            catch (Exception ex)
            {
                return Fault(ex);
            }
            finally
            {
                _asyncLock.Release();
            }
        }

        return SetKeyAsyncSlow(key, cancellationToken);
    }

    private async ValueTask SetKeyAsyncSlow(byte[] key, CancellationToken cancellationToken)
    {
        await _asyncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _connection.SetKey(key);
        }
        finally
        {
            _asyncLock.Release();
        }
    }

    /// <summary>
    /// Changes the encryption key.
    /// </summary>
    public ValueTask ReKeyAsync(string key, CancellationToken cancellationToken = default)
    {
        if (TryEnterFast(cancellationToken))
        {
            try
            {
                    _connection.ReKey(key);
                return default;
            }
            catch (Exception ex)
            {
                return Fault(ex);
            }
            finally
            {
                _asyncLock.Release();
            }
        }

        return ReKeyAsyncSlow(key, cancellationToken);
    }

    private async ValueTask ReKeyAsyncSlow(string key, CancellationToken cancellationToken)
    {
        await _asyncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _connection.ReKey(key);
        }
        finally
        {
            _asyncLock.Release();
        }
    }

    /// <summary>
    /// Changes the encryption key (binary).
    /// </summary>
    public ValueTask ReKeyAsync(byte[] key, CancellationToken cancellationToken = default)
    {
        if (TryEnterFast(cancellationToken))
        {
            try
            {
                    _connection.ReKey(key);
                return default;
            }
            catch (Exception ex)
            {
                return Fault(ex);
            }
            finally
            {
                _asyncLock.Release();
            }
        }

        return ReKeyAsyncSlow(key, cancellationToken);
    }

    private async ValueTask ReKeyAsyncSlow(byte[] key, CancellationToken cancellationToken)
    {
        await _asyncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _connection.ReKey(key);
        }
        finally
        {
            _asyncLock.Release();
        }
    }

    /// <summary>
    /// Enables or disables extension loading.
    /// </summary>
    public ValueTask EnableLoadExtensionAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        if (TryEnterFast(cancellationToken))
        {
            try
            {
                    _connection.EnableLoadExtension(enabled);
                return default;
            }
            catch (Exception ex)
            {
                return Fault(ex);
            }
            finally
            {
                _asyncLock.Release();
            }
        }

        return EnableLoadExtensionAsyncSlow(enabled, cancellationToken);
    }

    private async ValueTask EnableLoadExtensionAsyncSlow(bool enabled, CancellationToken cancellationToken)
    {
        await _asyncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _connection.EnableLoadExtension(enabled);
        }
        finally
        {
            _asyncLock.Release();
        }
    }

    #endregion

    #region Command Execution

    /// <summary>
    /// Creates a new command for this connection.
    /// </summary>
    public SQLiteCommand CreateCommand(string commandText, params object?[] parameters)
    {
        return _connection.CreateCommand(commandText, parameters);
    }

    /// <summary>
    /// Creates a new command with named parameters.
    /// </summary>
    public SQLiteCommand CreateCommand(string commandText, Dictionary<string, object?> parameters)
    {
        return _connection.CreateCommand(commandText, parameters);
    }

    /// <summary>Executes a non-query command with a single 32-bit integer argument without boxing.</summary>
    public ValueTask<int> ExecuteAsync(string query, int arg, CancellationToken cancellationToken = default) =>
        ExecuteAsync(query, (long)arg, cancellationToken);

    /// <summary>Executes a non-query command with a single 64-bit integer argument without boxing.</summary>
    public ValueTask<int> ExecuteAsync(string query, long arg, CancellationToken cancellationToken = default)
    {
        if (TryEnterFast(cancellationToken))
        {
            try
            {
                return new ValueTask<int>(_connection.Execute(query, arg));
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

        return ExecuteAsyncSlow(query, arg, cancellationToken);
    }

    private async ValueTask<int> ExecuteAsyncSlow(string query, long arg, CancellationToken cancellationToken)
    {
        await _asyncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return _connection.Execute(query, arg);
        }
        finally
        {
            _asyncLock.Release();
        }
    }

    /// <summary>
    /// Executes a non-query command asynchronously.
    /// </summary>
    public ValueTask<int> ExecuteAsync(string query, params object?[] args)
    {
        return ExecuteAsync(query, CancellationToken.None, args);
    }

    /// <summary>
    /// Executes a non-query command asynchronously with cancellation.
    /// </summary>
    public ValueTask<int> ExecuteAsync(string query, CancellationToken cancellationToken, params object?[] args)
    {
        if (TryEnterFast(cancellationToken))
        {
            try
            {
                return new ValueTask<int>(_connection.Execute(query, args));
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

        return ExecuteAsyncSlow(query, cancellationToken, args);
    }

    private async ValueTask<int> ExecuteAsyncSlow(string query, CancellationToken cancellationToken, params object?[] args)
    {
        await _asyncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return _connection.Execute(query, args);
        }
        finally
        {
            _asyncLock.Release();
        }
    }

    /// <summary>Executes a scalar query with a single 32-bit integer argument without boxing.</summary>
    public ValueTask<T> ExecuteScalarAsync<T>(string query, int arg, CancellationToken cancellationToken = default) =>
        ExecuteScalarAsync<T>(query, (long)arg, cancellationToken);

    /// <summary>Executes a scalar query with a single 64-bit integer argument without boxing.</summary>
    public ValueTask<T> ExecuteScalarAsync<T>(string query, long arg, CancellationToken cancellationToken = default)
    {
        if (_readPool != null && TryRead(static (c, s) => c.ExecuteScalar<T>(s.Item1, s.Item2), ValueTuple.Create(query, arg), cancellationToken, out var pooled))
            return pooled;

        if (TryEnterFast(cancellationToken))
        {
            try
            {
                return new ValueTask<T>(_connection.ExecuteScalar<T>(query, arg));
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

        return ExecuteScalarAsyncSlow<T>(query, arg, cancellationToken);
    }

    private async ValueTask<T> ExecuteScalarAsyncSlow<T>(string query, long arg, CancellationToken cancellationToken)
    {
        await _asyncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return _connection.ExecuteScalar<T>(query, arg);
        }
        finally
        {
            _asyncLock.Release();
        }
    }

    /// <summary>
    /// Executes a query and returns a scalar value asynchronously.
    /// </summary>
    public ValueTask<T> ExecuteScalarAsync<T>(string query, params object?[] args)
    {
        return ExecuteScalarAsync<T>(query, CancellationToken.None, args);
    }

    /// <summary>
    /// Executes a query and returns a scalar value asynchronously with cancellation.
    /// </summary>
    public ValueTask<T> ExecuteScalarAsync<T>(string query, CancellationToken cancellationToken, params object?[] args)
    {
        if (_readPool != null && TryRead(static (c, s) => c.ExecuteScalar<T>(s.Item1, s.Item2), ValueTuple.Create(query, args), cancellationToken, out var pooled))
            return pooled;

        if (TryEnterFast(cancellationToken))
        {
            try
            {
                return new ValueTask<T>(_connection.ExecuteScalar<T>(query, args));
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

        return ExecuteScalarAsyncSlow<T>(query, cancellationToken, args);
    }

    private async ValueTask<T> ExecuteScalarAsyncSlow<T>(string query, CancellationToken cancellationToken, params object?[] args)
    {
        await _asyncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return _connection.ExecuteScalar<T>(query, args);
        }
        finally
        {
            _asyncLock.Release();
        }
    }

    /// <summary>
    /// Executes a query and returns a list of objects asynchronously.
    /// </summary>
    public ValueTask<List<T>> QueryAsync<T>(string query, params object?[] args) where T : new()
    {
        return QueryAsync<T>(query, CancellationToken.None, args);
    }

    /// <summary>
    /// Executes a query and returns a list of objects asynchronously with cancellation.
    /// </summary>
    public ValueTask<List<T>> QueryAsync<T>(string query, CancellationToken cancellationToken, params object?[] args) where T : new()
    {
        if (_readPool != null && TryRead(static (c, s) => c.Query<T>(s.Item1, s.Item2), ValueTuple.Create(query, args), cancellationToken, out var pooled))
            return pooled;

        if (TryEnterFast(cancellationToken))
        {
            try
            {
                return new ValueTask<List<T>>(_connection.Query<T>(query, args));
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

        return QueryAsyncSlow<T>(query, cancellationToken, args);
    }

    private async ValueTask<List<T>> QueryAsyncSlow<T>(string query, CancellationToken cancellationToken, params object?[] args) where T : new()
    {
        await _asyncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return _connection.Query<T>(query, args);
        }
        finally
        {
            _asyncLock.Release();
        }
    }

    /// <summary>
    /// Executes a query with a specific mapping and returns a list asynchronously.
    /// </summary>
    public ValueTask<List<object>> QueryAsync(TableMapping mapping, string query, params object?[] args)
    {
        return QueryAsync(mapping, query, CancellationToken.None, args);
    }

    /// <summary>
    /// Executes a query with a specific mapping and returns a list asynchronously with cancellation.
    /// </summary>
    public ValueTask<List<object>> QueryAsync(TableMapping mapping, string query, CancellationToken cancellationToken, params object?[] args)
    {
        if (_readPool != null && TryRead(static (c, s) => c.Query(s.Item1, s.Item2, s.Item3), ValueTuple.Create(mapping, query, args), cancellationToken, out var pooled))
            return pooled;

        if (TryEnterFast(cancellationToken))
        {
            try
            {
                return new ValueTask<List<object>>(_connection.Query(mapping, query, args));
            }
            catch (Exception ex)
            {
                return Fault<List<object>>(ex);
            }
            finally
            {
                _asyncLock.Release();
            }
        }

        return QueryAsyncSlow(mapping, query, cancellationToken, args);
    }

    private async ValueTask<List<object>> QueryAsyncSlow(TableMapping mapping, string query, CancellationToken cancellationToken, params object?[] args)
    {
        await _asyncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return _connection.Query(mapping, query, args);
        }
        finally
        {
            _asyncLock.Release();
        }
    }

    /// <summary>
    /// Executes a query and returns scalar values asynchronously.
    /// </summary>
    public ValueTask<List<T>> QueryScalarsAsync<T>(string query, params object?[] args)
    {
        return QueryScalarsAsync<T>(query, CancellationToken.None, args);
    }

    /// <summary>
    /// Executes a query and returns scalar values asynchronously with cancellation.
    /// </summary>
    public ValueTask<List<T>> QueryScalarsAsync<T>(string query, CancellationToken cancellationToken, params object?[] args)
    {
        if (_readPool != null && TryRead(static (c, s) => c.QueryScalars<T>(s.Item1, s.Item2), ValueTuple.Create(query, args), cancellationToken, out var pooled))
            return pooled;

        if (TryEnterFast(cancellationToken))
        {
            try
            {
                return new ValueTask<List<T>>(_connection.QueryScalars<T>(query, args));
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

        return QueryScalarsAsyncSlow<T>(query, cancellationToken, args);
    }

    private async ValueTask<List<T>> QueryScalarsAsyncSlow<T>(string query, CancellationToken cancellationToken, params object?[] args)
    {
        await _asyncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return _connection.QueryScalars<T>(query, args);
        }
        finally
        {
            _asyncLock.Release();
        }
    }

    /// <summary>
    /// Executes a deferred query asynchronously (returns IAsyncEnumerable).
    /// </summary>
    public IAsyncEnumerable<T> DeferredQueryAsync<T>(string query, params object?[] args) where T : new()
    {
        return DeferredQueryAsync<T>(query, CancellationToken.None, args);
    }

    /// <summary>
    /// Executes a deferred query asynchronously with cancellation (returns IAsyncEnumerable).
    /// </summary>
    public async IAsyncEnumerable<T> DeferredQueryAsync<T>(string query, [EnumeratorCancellation] CancellationToken cancellationToken, params object?[] args) where T : new()
    {
        await _asyncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var cmd = _connection.CreateCommand(query, args);
            var enumerable = cmd.ExecuteDeferredQuery<T>();

            foreach (var item in enumerable)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return item;
            }
        }
        finally
        {
            _asyncLock.Release();
        }
    }

    /// <summary>
    /// Executes a deferred query with a specific mapping asynchronously (returns IAsyncEnumerable).
    /// </summary>
    public async IAsyncEnumerable<object> DeferredQueryAsync(TableMapping mapping, string query, [EnumeratorCancellation] CancellationToken cancellationToken, params object?[] args)
    {
        await _asyncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var cmd = _connection.CreateCommand(query, args);
            var enumerable = cmd.ExecuteDeferredQuery<object>(mapping);

            foreach (var item in enumerable)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return item;
            }
        }
        finally
        {
            _asyncLock.Release();
        }
    }

    #endregion

    #region Table Operations

    /// <summary>
    /// Gets a table query for the given type.
    /// </summary>
    public TableQuery<T> Table<T>() where T : new()
    {
        return _connection.Table<T>();
    }

    /// <summary>
    /// Gets or creates a table mapping for the given type.
    /// </summary>
    public TableMapping GetMapping(Type type, CreateFlags createFlags = CreateFlags.None)
    {
        return _connection.GetMapping(type, createFlags);
    }

    /// <summary>
    /// Gets or creates a table mapping for the given type.
    /// </summary>
    public TableMapping GetMapping<T>(CreateFlags createFlags = CreateFlags.None) where T : new()
    {
        return _connection.GetMapping<T>(createFlags);
    }

    /// <summary>
    /// Creates a table for the given type asynchronously.
    /// </summary>
    public ValueTask<CreateTableResult> CreateTableAsync<T>(CreateFlags createFlags = CreateFlags.ImplicitPK | CreateFlags.AutoIncPK, CancellationToken cancellationToken = default) where T : new()
    {
        return CreateTableAsync(typeof(T), createFlags, cancellationToken);
    }

    /// <summary>
    /// Creates a table for the given type asynchronously.
    /// </summary>
    public ValueTask<CreateTableResult> CreateTableAsync(Type type, CreateFlags createFlags = CreateFlags.ImplicitPK | CreateFlags.AutoIncPK, CancellationToken cancellationToken = default)
    {
        if (TryEnterFast(cancellationToken))
        {
            try
            {
                return new ValueTask<CreateTableResult>(_connection.CreateTableInternal(type, createFlags));
            }
            catch (Exception ex)
            {
                return Fault<CreateTableResult>(ex);
            }
            finally
            {
                _asyncLock.Release();
            }
        }

        return CreateTableAsyncSlow(type, createFlags, cancellationToken);
    }

    private async ValueTask<CreateTableResult> CreateTableAsyncSlow(Type type, CreateFlags createFlags, CancellationToken cancellationToken)
    {
        await _asyncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return _connection.CreateTableInternal(type, createFlags);
        }
        finally
        {
            _asyncLock.Release();
        }
    }

    /// <summary>
    /// Creates tables for multiple types asynchronously.
    /// </summary>
    public ValueTask<CreateTablesResult> CreateTablesAsync(CreateFlags createFlags = CreateFlags.ImplicitPK | CreateFlags.AutoIncPK, CancellationToken cancellationToken = default, params Type[] types)
    {
        if (TryEnterFast(cancellationToken))
        {
            try
            {
                return new ValueTask<CreateTablesResult>(_connection.CreateTables(createFlags, types));
            }
            catch (Exception ex)
            {
                return Fault<CreateTablesResult>(ex);
            }
            finally
            {
                _asyncLock.Release();
            }
        }

        return CreateTablesAsyncSlow(createFlags, cancellationToken, types);
    }

    private async ValueTask<CreateTablesResult> CreateTablesAsyncSlow(CreateFlags createFlags, CancellationToken cancellationToken, params Type[] types)
    {
        await _asyncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return _connection.CreateTables(createFlags, types);
        }
        finally
        {
            _asyncLock.Release();
        }
    }

    /// <summary>
    /// Gets table info from the database asynchronously.
    /// </summary>
    public ValueTask<List<ColumnInfo>> GetTableInfoAsync(string tableName, CancellationToken cancellationToken = default)
    {
        if (TryEnterFast(cancellationToken))
        {
            try
            {
                return new ValueTask<List<ColumnInfo>>(_connection.GetTableInfo(tableName));
            }
            catch (Exception ex)
            {
                return Fault<List<ColumnInfo>>(ex);
            }
            finally
            {
                _asyncLock.Release();
            }
        }

        return GetTableInfoAsyncSlow(tableName, cancellationToken);
    }

    private async ValueTask<List<ColumnInfo>> GetTableInfoAsyncSlow(string tableName, CancellationToken cancellationToken)
    {
        await _asyncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return _connection.GetTableInfo(tableName);
        }
        finally
        {
            _asyncLock.Release();
        }
    }

    /// <summary>
    /// Creates an index asynchronously.
    /// </summary>
    public ValueTask<int> CreateIndexAsync(string indexName, string tableName, string[] columnNames, bool unique = false, CancellationToken cancellationToken = default)
    {
        if (TryEnterFast(cancellationToken))
        {
            try
            {
                return new ValueTask<int>(_connection.CreateIndex(indexName, tableName, columnNames, unique));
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

        return CreateIndexAsyncSlow(indexName, tableName, columnNames, unique, cancellationToken);
    }

    private async ValueTask<int> CreateIndexAsyncSlow(string indexName, string tableName, string[] columnNames, bool unique, CancellationToken cancellationToken)
    {
        await _asyncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return _connection.CreateIndex(indexName, tableName, columnNames, unique);
        }
        finally
        {
            _asyncLock.Release();
        }
    }

    /// <summary>
    /// Creates an index asynchronously.
    /// </summary>
    public ValueTask<int> CreateIndexAsync(string indexName, string tableName, string columnName, bool unique = false, CancellationToken cancellationToken = default)
    {
        return CreateIndexAsync(indexName, tableName, [columnName], unique, cancellationToken);
    }

    /// <summary>
    /// Creates an index asynchronously.
    /// </summary>
    public ValueTask<int> CreateIndexAsync(string tableName, string columnName, bool unique = false, CancellationToken cancellationToken = default)
    {
        return CreateIndexAsync($"{tableName}_{columnName}", tableName, columnName, unique, cancellationToken);
    }

    /// <summary>
    /// Creates an index asynchronously.
    /// </summary>
    public ValueTask<int> CreateIndexAsync(string tableName, string[] columnNames, bool unique = false, CancellationToken cancellationToken = default)
    {
        return CreateIndexAsync($"{tableName}_{string.Join("_", columnNames)}", tableName, columnNames, unique, cancellationToken);
    }

    /// <summary>
    /// Creates an index from a property expression asynchronously.
    /// </summary>
    public ValueTask<int> CreateIndexAsync<T>(Expression<Func<T, object>> property, bool unique = false, CancellationToken cancellationToken = default) where T : new()
    {
        if (TryEnterFast(cancellationToken))
        {
            try
            {
                return new ValueTask<int>(_connection.CreateIndex(property, unique));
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

        return CreateIndexAsyncSlow<T>(property, unique, cancellationToken);
    }

    private async ValueTask<int> CreateIndexAsyncSlow<T>(Expression<Func<T, object>> property, bool unique, CancellationToken cancellationToken) where T : new()
    {
        await _asyncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return _connection.CreateIndex(property, unique);
        }
        finally
        {
            _asyncLock.Release();
        }
    }

    /// <summary>
    /// Drops a table asynchronously.
    /// </summary>
    public ValueTask<int> DropTableAsync<T>(CancellationToken cancellationToken = default) where T : new()
    {
        return DropTableAsync(GetMapping<T>(), cancellationToken);
    }

    /// <summary>
    /// Drops a table asynchronously.
    /// </summary>
    public ValueTask<int> DropTableAsync(TableMapping mapping, CancellationToken cancellationToken = default)
    {
        if (TryEnterFast(cancellationToken))
        {
            try
            {
                return new ValueTask<int>(_connection.DropTable(mapping));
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

        return DropTableAsyncSlow(mapping, cancellationToken);
    }

    private async ValueTask<int> DropTableAsyncSlow(TableMapping mapping, CancellationToken cancellationToken)
    {
        await _asyncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return _connection.DropTable(mapping);
        }
        finally
        {
            _asyncLock.Release();
        }
    }

    #endregion

    #region CRUD Operations

    /// <summary>
    /// Inserts an object asynchronously.
    /// </summary>
    public ValueTask<int> InsertAsync(object obj, CancellationToken cancellationToken = default)
    {
        return InsertAsync(obj, string.Empty, Orm.GetType(obj), cancellationToken);
    }

    /// <summary>
    /// Inserts an object with extra SQL asynchronously.
    /// </summary>
    public ValueTask<int> InsertAsync(object obj, string extra, CancellationToken cancellationToken = default)
    {
        return InsertAsync(obj, extra, Orm.GetType(obj), cancellationToken);
    }

    /// <summary>
    /// Inserts an object with explicit type asynchronously.
    /// </summary>
    public ValueTask<int> InsertAsync(object obj, Type objType, CancellationToken cancellationToken = default)
    {
        return InsertAsync(obj, string.Empty, objType, cancellationToken);
    }

    /// <summary>
    /// Inserts an object with extra SQL and explicit type asynchronously.
    /// </summary>
    public ValueTask<int> InsertAsync(object obj, string extra, Type objType, CancellationToken cancellationToken = default)
    {
        if (TryEnterFast(cancellationToken))
        {
            try
            {
                return new ValueTask<int>(_connection.Insert(obj, extra, objType));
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

        return InsertAsyncSlow(obj, extra, objType, cancellationToken);
    }

    private async ValueTask<int> InsertAsyncSlow(object obj, string extra, Type objType, CancellationToken cancellationToken)
    {
        await _asyncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return _connection.Insert(obj, extra, objType);
        }
        finally
        {
            _asyncLock.Release();
        }
    }

    /// <summary>
    /// Inserts or replaces an object asynchronously.
    /// </summary>
    public ValueTask<int> InsertOrReplaceAsync(object obj, CancellationToken cancellationToken = default)
    {
        return InsertAsync(obj, "OR REPLACE", Orm.GetType(obj), cancellationToken);
    }

    /// <summary>
    /// Inserts or replaces an object with explicit type asynchronously.
    /// </summary>
    public ValueTask<int> InsertOrReplaceAsync(object obj, Type objType, CancellationToken cancellationToken = default)
    {
        return InsertAsync(obj, "OR REPLACE", objType, cancellationToken);
    }

    /// <summary>
    /// Updates an object asynchronously.
    /// </summary>
    public ValueTask<int> UpdateAsync(object obj, CancellationToken cancellationToken = default)
    {
        return UpdateAsync(obj, Orm.GetType(obj), cancellationToken);
    }

    /// <summary>
    /// Updates an object with explicit type asynchronously.
    /// </summary>
    public ValueTask<int> UpdateAsync(object obj, Type objType, CancellationToken cancellationToken = default)
    {
        if (TryEnterFast(cancellationToken))
        {
            try
            {
                return new ValueTask<int>(_connection.Update(obj, objType));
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

        return UpdateAsyncSlow(obj, objType, cancellationToken);
    }

    private async ValueTask<int> UpdateAsyncSlow(object obj, Type objType, CancellationToken cancellationToken)
    {
        await _asyncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return _connection.Update(obj, objType);
        }
        finally
        {
            _asyncLock.Release();
        }
    }

    /// <summary>
    /// Deletes an object by primary key asynchronously.
    /// </summary>
    public ValueTask<int> DeleteAsync(object obj, CancellationToken cancellationToken = default)
    {
        if (TryEnterFast(cancellationToken))
        {
            try
            {
                return new ValueTask<int>(_connection.Delete(obj));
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

        return DeleteAsyncSlow(obj, cancellationToken);
    }

    private async ValueTask<int> DeleteAsyncSlow(object obj, CancellationToken cancellationToken)
    {
        await _asyncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return _connection.Delete(obj);
        }
        finally
        {
            _asyncLock.Release();
        }
    }

    /// <summary>
    /// Deletes an object by primary key value asynchronously.
    /// </summary>
    public ValueTask<int> DeleteAsync<T>(object primaryKey, CancellationToken cancellationToken = default) where T : new()
    {
        return DeleteAsync(primaryKey, GetMapping<T>(), cancellationToken);
    }

    /// <summary>
    /// Deletes an object by primary key value with explicit mapping asynchronously.
    /// </summary>
    public ValueTask<int> DeleteAsync(object primaryKey, TableMapping mapping, CancellationToken cancellationToken = default)
    {
        if (TryEnterFast(cancellationToken))
        {
            try
            {
                return new ValueTask<int>(_connection.Delete(primaryKey, mapping));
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

        return DeleteAsyncSlow(primaryKey, mapping, cancellationToken);
    }

    private async ValueTask<int> DeleteAsyncSlow(object primaryKey, TableMapping mapping, CancellationToken cancellationToken)
    {
        await _asyncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return _connection.Delete(primaryKey, mapping);
        }
        finally
        {
            _asyncLock.Release();
        }
    }

    /// <summary>
    /// Deletes all objects of a type asynchronously.
    /// </summary>
    public ValueTask<int> DeleteAllAsync<T>(CancellationToken cancellationToken = default) where T : new()
    {
        return DeleteAllAsync(GetMapping<T>(), cancellationToken);
    }

    /// <summary>
    /// Deletes all objects of a type with explicit mapping asynchronously.
    /// </summary>
    public ValueTask<int> DeleteAllAsync(TableMapping mapping, CancellationToken cancellationToken = default)
    {
        if (TryEnterFast(cancellationToken))
        {
            try
            {
                return new ValueTask<int>(_connection.DeleteAll(mapping));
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

        return DeleteAllAsyncSlow(mapping, cancellationToken);
    }

    private async ValueTask<int> DeleteAllAsyncSlow(TableMapping mapping, CancellationToken cancellationToken)
    {
        await _asyncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return _connection.DeleteAll(mapping);
        }
        finally
        {
            _asyncLock.Release();
        }
    }

    /// <summary>Gets an object by integer primary key asynchronously without boxing (throws if not found).</summary>
    public ValueTask<T> GetAsync<T>(int pk, CancellationToken cancellationToken = default) where T : new() =>
        GetAsync<T>((long)pk, cancellationToken);

    /// <summary>Gets an object by 64-bit integer primary key asynchronously without boxing (throws if not found).</summary>
    public ValueTask<T> GetAsync<T>(long pk, CancellationToken cancellationToken = default) where T : new()
    {
        var find = FindAsync<T>(pk, cancellationToken);
        if (find.IsCompletedSuccessfully)
        {
            var found = find.Result;
            return found != null ? new ValueTask<T>(found) : ValueTask.FromException<T>(NotFound(pk));
        }
        return Awaited(find, pk);

        static async ValueTask<T> Awaited(ValueTask<T?> pending, long pk) =>
            await pending.ConfigureAwait(false) ?? throw NotFound(pk);

        static InvalidOperationException NotFound(long pk) =>
            new($"Entity of type {typeof(T).Name} with primary key {pk} not found");
    }

    /// <summary>
    /// Gets an object by primary key asynchronously (throws if not found).
    /// </summary>
    public ValueTask<T> GetAsync<T>(object pk, CancellationToken cancellationToken = default) where T : new()
    {
        var find = FindAsync<T>(pk, cancellationToken);
        if (find.IsCompletedSuccessfully)
        {
            var found = find.Result;
            return found != null ? new ValueTask<T>(found) : ValueTask.FromException<T>(NotFound(pk));
        }
        return Awaited(find, pk);

        static async ValueTask<T> Awaited(ValueTask<T?> pending, object pk) =>
            await pending.ConfigureAwait(false) ?? throw NotFound(pk);

        static InvalidOperationException NotFound(object pk) =>
            new($"Entity of type {typeof(T).Name} with primary key {pk} not found");
    }

    /// <summary>
    /// Gets an object by primary key with explicit mapping asynchronously (throws if not found).
    /// </summary>
    public async ValueTask<object> GetAsync(object pk, TableMapping mapping, CancellationToken cancellationToken = default)
    {
        var result = await FindAsync(pk, mapping, cancellationToken).ConfigureAwait(false);
        if (result == null)
            throw new InvalidOperationException($"Entity with primary key {pk} not found");
        return result;
    }

    /// <summary>
    /// Gets an object by predicate asynchronously (throws if not found).
    /// </summary>
    public ValueTask<T> GetAsync<T>(Expression<Func<T, bool>> predicate, CancellationToken cancellationToken = default) where T : new()
    {
        if (_readPool != null && TryRead(static (c, s) => c.Table<T>().Where(s.Item1).First(), ValueTuple.Create(predicate), cancellationToken, out var pooled))
            return pooled;

        if (TryEnterFast(cancellationToken))
        {
            try
            {
                return new ValueTask<T>(_connection.Table<T>().Where(predicate).First());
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

        return GetAsyncSlow<T>(predicate, cancellationToken);
    }

    private async ValueTask<T> GetAsyncSlow<T>(Expression<Func<T, bool>> predicate, CancellationToken cancellationToken) where T : new()
    {
        await _asyncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return _connection.Table<T>().Where(predicate).First();
        }
        finally
        {
            _asyncLock.Release();
        }
    }

    /// <summary>Finds an object by integer primary key asynchronously without boxing (returns null if not found).</summary>
    public ValueTask<T?> FindAsync<T>(int pk, CancellationToken cancellationToken = default) where T : new() =>
        FindAsync<T>((long)pk, cancellationToken);

    /// <summary>Finds an object by 64-bit integer primary key asynchronously without boxing (returns null if not found).</summary>
    public ValueTask<T?> FindAsync<T>(long pk, CancellationToken cancellationToken = default) where T : new()
    {
        if (_readPool != null && TryRead(static (c, pkVal) => c.Find<T>(pkVal), pk, cancellationToken, out var pooled))
            return pooled;

        if (TryEnterFast(cancellationToken))
        {
            try
            {
                return new ValueTask<T?>(_connection.Find<T>(pk));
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

        return FindAsyncSlow<T>(pk, cancellationToken);
    }

    private async ValueTask<T?> FindAsyncSlow<T>(long pk, CancellationToken cancellationToken) where T : new()
    {
        await _asyncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return _connection.Find<T>(pk);
        }
        finally
        {
            _asyncLock.Release();
        }
    }

    /// <summary>
    /// Finds an object by primary key asynchronously (returns null if not found).
    /// </summary>
    public ValueTask<T?> FindAsync<T>(object pk, CancellationToken cancellationToken = default) where T : new()
    {
        if (_readPool != null && TryRead(static (c, s) => c.Find<T>(s.Item1), ValueTuple.Create(pk), cancellationToken, out var pooled))
            return pooled;

        if (TryEnterFast(cancellationToken))
        {
            try
            {
                return new ValueTask<T?>(_connection.Find<T>(pk));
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

        return FindAsyncSlow<T>(pk, cancellationToken);
    }

    private async ValueTask<T?> FindAsyncSlow<T>(object pk, CancellationToken cancellationToken) where T : new()
    {
        await _asyncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return _connection.Find<T>(pk);
        }
        finally
        {
            _asyncLock.Release();
        }
    }

    /// <summary>
    /// Finds an object by primary key with explicit mapping asynchronously (returns null if not found).
    /// </summary>
    public ValueTask<object?> FindAsync(object pk, TableMapping mapping, CancellationToken cancellationToken = default)
    {
        if (_readPool != null && TryRead(static (c, s) => c.Find(s.Item1, s.Item2), ValueTuple.Create(pk, mapping), cancellationToken, out var pooled))
            return pooled;

        if (TryEnterFast(cancellationToken))
        {
            try
            {
                return new ValueTask<object?>(_connection.Find(pk, mapping));
            }
            catch (Exception ex)
            {
                return Fault<object?>(ex);
            }
            finally
            {
                _asyncLock.Release();
            }
        }

        return FindAsyncSlow(pk, mapping, cancellationToken);
    }

    private async ValueTask<object?> FindAsyncSlow(object pk, TableMapping mapping, CancellationToken cancellationToken)
    {
        await _asyncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return _connection.Find(pk, mapping);
        }
        finally
        {
            _asyncLock.Release();
        }
    }

    /// <summary>
    /// Finds an object by predicate asynchronously (returns null if not found).
    /// </summary>
    public ValueTask<T?> FindAsync<T>(Expression<Func<T, bool>> predicate, CancellationToken cancellationToken = default) where T : new()
    {
        if (_readPool != null && TryRead(static (c, s) => c.Table<T>().Where(s.Item1).FirstOrDefault(), ValueTuple.Create(predicate), cancellationToken, out var pooled))
            return pooled;

        if (TryEnterFast(cancellationToken))
        {
            try
            {
                return new ValueTask<T?>(_connection.Table<T>().Where(predicate).FirstOrDefault());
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

        return FindAsyncSlow<T>(predicate, cancellationToken);
    }

    private async ValueTask<T?> FindAsyncSlow<T>(Expression<Func<T, bool>> predicate, CancellationToken cancellationToken) where T : new()
    {
        await _asyncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return _connection.Table<T>().Where(predicate).FirstOrDefault();
        }
        finally
        {
            _asyncLock.Release();
        }
    }

    /// <summary>
    /// Finds an object by custom query asynchronously (returns null if not found).
    /// </summary>
    public ValueTask<T?> FindWithQueryAsync<T>(string query, CancellationToken cancellationToken = default, params object?[] args) where T : new()
    {
        if (_readPool != null && TryRead(static (c, s) => c.FindWithQuery<T>(s.Item1, s.Item2), ValueTuple.Create(query, args), cancellationToken, out var pooled))
            return pooled;

        if (TryEnterFast(cancellationToken))
        {
            try
            {
                return new ValueTask<T?>(_connection.FindWithQuery<T>(query, args));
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

        return FindWithQueryAsyncSlow<T>(query, cancellationToken, args);
    }

    private async ValueTask<T?> FindWithQueryAsyncSlow<T>(string query, CancellationToken cancellationToken, params object?[] args) where T : new()
    {
        await _asyncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return _connection.FindWithQuery<T>(query, args);
        }
        finally
        {
            _asyncLock.Release();
        }
    }

    /// <summary>
    /// Finds an object by custom query with explicit mapping asynchronously (returns null if not found).
    /// </summary>
    public ValueTask<object?> FindWithQueryAsync(TableMapping mapping, string query, CancellationToken cancellationToken = default, params object?[] args)
    {
        if (_readPool != null && TryRead(static (c, s) => c.FindWithQuery(s.Item1, s.Item2, s.Item3), ValueTuple.Create(mapping, query, args), cancellationToken, out var pooled))
            return pooled;

        if (TryEnterFast(cancellationToken))
        {
            try
            {
                return new ValueTask<object?>(_connection.FindWithQuery(mapping, query, args));
            }
            catch (Exception ex)
            {
                return Fault<object?>(ex);
            }
            finally
            {
                _asyncLock.Release();
            }
        }

        return FindWithQueryAsyncSlow(mapping, query, cancellationToken, args);
    }

    private async ValueTask<object?> FindWithQueryAsyncSlow(TableMapping mapping, string query, CancellationToken cancellationToken, params object?[] args)
    {
        await _asyncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return _connection.FindWithQuery(mapping, query, args);
        }
        finally
        {
            _asyncLock.Release();
        }
    }

    #endregion

    #region Transaction Management

    /// <summary>
    /// Begins a transaction asynchronously.
    /// </summary>
    public ValueTask BeginTransactionAsync(CancellationToken cancellationToken = default)
    {
        if (TryEnterFast(cancellationToken))
        {
            try
            {
                    _connection.BeginTransaction();
                return default;
            }
            catch (Exception ex)
            {
                return Fault(ex);
            }
            finally
            {
                _asyncLock.Release();
            }
        }

        return BeginTransactionAsyncSlow(cancellationToken);
    }

    private async ValueTask BeginTransactionAsyncSlow(CancellationToken cancellationToken)
    {
        await _asyncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _connection.BeginTransaction();
        }
        finally
        {
            _asyncLock.Release();
        }
    }

    /// <summary>
    /// Commits the current transaction asynchronously.
    /// </summary>
    public ValueTask CommitAsync(CancellationToken cancellationToken = default)
    {
        if (TryEnterFast(cancellationToken))
        {
            try
            {
                    _connection.Commit();
                return default;
            }
            catch (Exception ex)
            {
                return Fault(ex);
            }
            finally
            {
                _asyncLock.Release();
            }
        }

        return CommitAsyncSlow(cancellationToken);
    }

    private async ValueTask CommitAsyncSlow(CancellationToken cancellationToken)
    {
        await _asyncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _connection.Commit();
        }
        finally
        {
            _asyncLock.Release();
        }
    }

    /// <summary>
    /// Rolls back the current transaction asynchronously.
    /// </summary>
    public ValueTask RollbackAsync(CancellationToken cancellationToken = default)
    {
        if (TryEnterFast(cancellationToken))
        {
            try
            {
                    _connection.Rollback();
                return default;
            }
            catch (Exception ex)
            {
                return Fault(ex);
            }
            finally
            {
                _asyncLock.Release();
            }
        }

        return RollbackAsyncSlow(cancellationToken);
    }

    private async ValueTask RollbackAsyncSlow(CancellationToken cancellationToken)
    {
        await _asyncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _connection.Rollback();
        }
        finally
        {
            _asyncLock.Release();
        }
    }

    /// <summary>
    /// Rolls back to a savepoint asynchronously.
    /// </summary>
    public ValueTask RollbackToAsync(string? savepoint, CancellationToken cancellationToken = default)
    {
        if (TryEnterFast(cancellationToken))
        {
            try
            {
                    _connection.RollbackTo(savepoint);
                return default;
            }
            catch (Exception ex)
            {
                return Fault(ex);
            }
            finally
            {
                _asyncLock.Release();
            }
        }

        return RollbackToAsyncSlow(savepoint, cancellationToken);
    }

    private async ValueTask RollbackToAsyncSlow(string? savepoint, CancellationToken cancellationToken)
    {
        await _asyncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _connection.RollbackTo(savepoint);
        }
        finally
        {
            _asyncLock.Release();
        }
    }

    /// <summary>
    /// Creates a savepoint asynchronously.
    /// </summary>
    public ValueTask<string> SaveTransactionPointAsync(CancellationToken cancellationToken = default)
    {
        if (TryEnterFast(cancellationToken))
        {
            try
            {
                return new ValueTask<string>(_connection.SaveTransactionPoint());
            }
            catch (Exception ex)
            {
                return Fault<string>(ex);
            }
            finally
            {
                _asyncLock.Release();
            }
        }

        return SaveTransactionPointAsyncSlow(cancellationToken);
    }

    private async ValueTask<string> SaveTransactionPointAsyncSlow(CancellationToken cancellationToken)
    {
        await _asyncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return _connection.SaveTransactionPoint();
        }
        finally
        {
            _asyncLock.Release();
        }
    }

    /// <summary>
    /// Releases a savepoint asynchronously.
    /// </summary>
    public ValueTask ReleaseAsync(string savepoint, CancellationToken cancellationToken = default)
    {
        if (TryEnterFast(cancellationToken))
        {
            try
            {
                    _connection.Release(savepoint);
                return default;
            }
            catch (Exception ex)
            {
                return Fault(ex);
            }
            finally
            {
                _asyncLock.Release();
            }
        }

        return ReleaseAsyncSlow(savepoint, cancellationToken);
    }

    private async ValueTask ReleaseAsyncSlow(string savepoint, CancellationToken cancellationToken)
    {
        await _asyncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _connection.Release(savepoint);
        }
        finally
        {
            _asyncLock.Release();
        }
    }

    /// <summary>
    /// Executes an action within a transaction asynchronously.
    /// </summary>
    public async ValueTask RunInTransactionAsync(Func<ValueTask> action, CancellationToken cancellationToken = default)
    {
        var savepoint = await SaveTransactionPointAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await action().ConfigureAwait(false);
            await ReleaseAsync(savepoint, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await RollbackAsync(cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Executes a function within a transaction asynchronously.
    /// </summary>
    public async ValueTask<T> RunInTransactionAsync<T>(Func<ValueTask<T>> func, CancellationToken cancellationToken = default)
    {
        var savepoint = await SaveTransactionPointAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var result = await func().ConfigureAwait(false);
            await ReleaseAsync(savepoint, cancellationToken).ConfigureAwait(false);
            return result;
        }
        catch
        {
            await RollbackAsync(cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Executes an action within a transaction asynchronously (synchronous action).
    /// </summary>
    public async ValueTask RunInTransactionAsync(Action action, CancellationToken cancellationToken = default)
    {
        var savepoint = await SaveTransactionPointAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            action();
            await ReleaseAsync(savepoint, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await RollbackAsync(cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Executes a function within a transaction asynchronously (synchronous function).
    /// </summary>
    public async ValueTask<T> RunInTransactionAsync<T>(Func<T> func, CancellationToken cancellationToken = default)
    {
        var savepoint = await SaveTransactionPointAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var result = func();
            await ReleaseAsync(savepoint, cancellationToken).ConfigureAwait(false);
            return result;
        }
        catch
        {
            await RollbackAsync(cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    #endregion

    #region Backup

    /// <summary>
    /// Backs up the database to a file asynchronously.
    /// </summary>
    public ValueTask BackupAsync(string destinationPath, string databaseName = "main", CancellationToken cancellationToken = default)
    {
        if (TryEnterFast(cancellationToken))
        {
            try
            {
                    _connection.Backup(destinationPath, databaseName);
                return default;
            }
            catch (Exception ex)
            {
                return Fault(ex);
            }
            finally
            {
                _asyncLock.Release();
            }
        }

        return BackupAsyncSlow(destinationPath, databaseName, cancellationToken);
    }

    private async ValueTask BackupAsyncSlow(string destinationPath, string databaseName, CancellationToken cancellationToken)
    {
        await _asyncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _connection.Backup(destinationPath, databaseName);
        }
        finally
        {
            _asyncLock.Release();
        }
    }

    #endregion

    #region Disposal

    /// <summary>
    /// Disposes the async connection synchronously.
    /// </summary>
    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            DisableReadPool();
            _connection.Dispose();
            _asyncLock.Dispose();
        }
    }

    /// <summary>
    /// Disposes the async connection asynchronously.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        if (!_disposed)
        {
            _disposed = true;
            DisableReadPool();
            await _asyncLock.WaitAsync().ConfigureAwait(false);
            try
            {
                _connection.Dispose();
            }
            finally
            {
                _asyncLock.Release();
                _asyncLock.Dispose();
            }
        }
    }

    #endregion
}