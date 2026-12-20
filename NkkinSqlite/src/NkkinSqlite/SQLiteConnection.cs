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
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace NkkinSqlite;

/// <summary>
/// Represents an open connection to a SQLite database.
/// </summary>
public sealed partial class SQLiteConnection : IDisposable
{
    private static int _currentId;
    private readonly int _instanceId = Interlocked.Increment(ref _currentId);
    internal bool IsDisposed => _disposed;
    internal bool IsOpen => _open;
    internal int TransactionDepth => Volatile.Read(ref _transactionDepth);
    private bool _disposed;
    private bool _open;

    // Thread-local current connection for column reading
    private static readonly AsyncLocal<SQLiteConnection> _current = new();

    /// <summary>
    /// Gets or sets the current connection for the async context (used during column reading).
    /// </summary>
    internal static SQLiteConnection? Current
    {
        get => _current.Value;
        set => _current.Value = value!;
    }

    /// <summary>
    /// Gets the native SQLite database handle.
    /// </summary>
    /// <exception cref="ObjectDisposedException">Thrown when the connection has been disposed.</exception>
    public sqlite3 Handle
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _handle;
        }
        private set => _handle = value;
    }

    private sqlite3 _handle;

    /// <summary>
    /// Gets the database file path.
    /// </summary>
    public string DatabasePath { get; }

    /// <summary>
    /// Gets the SQLite library version number.
    /// </summary>
    public int LibVersionNumber { get; }

    /// <summary>
    /// Gets or sets whether to trace query execution times.
    /// </summary>
    public bool TimeExecution { get; set; }

    /// <summary>
    /// Gets or sets whether to trace queries.
    /// </summary>
    public bool Trace { get; set; }

    /// <summary>
    /// Gets or sets the trace delegate.
    /// </summary>
    public Action<string>? Tracer { get; set; }

    /// <summary>
    /// Gets whether DateTime values are stored as ticks.
    /// </summary>
    public bool StoreDateTimeAsTicks { get; }

    /// <summary>
    /// Gets whether TimeSpan values are stored as ticks.
    /// </summary>
    public bool StoreTimeSpanAsTicks { get; }

    /// <summary>
    /// Gets the DateTime string format.
    /// </summary>
    public string DateTimeStringFormat { get; }

    /// <summary>
    /// Gets the DateTimeStyles for parsing.
    /// </summary>
    public DateTimeStyles DateTimeStyle { get; }

    /// <summary>
    /// Gets or sets the busy timeout.
    /// </summary>
    public TimeSpan BusyTimeout
    {
        get => _busyTimeout;
        set
        {
            _busyTimeout = value;
            if (Handle != null)
            {
                RawApi.sqlite3_busy_timeout(Handle, (int)value.TotalMilliseconds);
            }
        }
    }
    private TimeSpan _busyTimeout;

    /// <summary>
    /// Gets whether a transaction is in progress.
    /// </summary>
    public bool IsInTransaction => _transactionDepth > 0;

    /// <summary>
    /// Gets all table mappings known to this connection.
    /// </summary>
    public IEnumerable<TableMapping> TableMappings
    {
        get
        {
            lock (_mappingsLock)
            {
                return _mappings.Values.ToImmutableArray();
            }
        }
    }

    /// <summary>
    /// Event raised when a table changes.
    /// </summary>
    public event EventHandler<NotifyTableChangedEventArgs>? TableChanged;

    // Internal state
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(Type Type, CreateFlags Flags), TableMapping> _mappings = new();
    private readonly object _mappingsLock = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Type, CreateFlags> _tableCreateFlags = new();
    private readonly Dictionary<(string, string), PreparedInsertCommand> _insertCommands = [];
    private readonly object _insertCommandsLock = new();
    private LastInsert? _lastInsert;

    private sealed record LastInsert(Type ObjType, string Extra, TableMapping Mapping, PreparedInsertCommand Command, InsertPlan? Plan, bool Replacing);
    private int _transactionDepth;
    private readonly List<string> _savepoints = [];
    private bool _restoreQueryOnly;
    private readonly Random _random = new();
    private Stopwatch? _stopwatch;
    private long _elapsedMilliseconds;

    /// <summary>
    /// Initializes a new instance with a database path.
    /// </summary>
    /// <param name="databasePath">The database file path.</param>
    /// <param name="storeDateTimeAsTicks">Whether to store DateTime as ticks.</param>
    /// <param name="storeTimeSpanAsTicks">Whether to store TimeSpan as ticks.</param>
    public SQLiteConnection(string databasePath, bool storeDateTimeAsTicks = true, bool storeTimeSpanAsTicks = true)
        : this(new SQLiteConnectionString(databasePath, SQLiteOpenFlags.ReadWrite | SQLiteOpenFlags.Create, storeDateTimeAsTicks, storeTimeSpanAsTicks: storeTimeSpanAsTicks))
    {
    }

    /// <summary>
    /// Initializes a new instance with a database path and open flags.
    /// </summary>
    /// <param name="databasePath">The database file path.</param>
    /// <param name="openFlags">The open flags.</param>
    /// <param name="storeDateTimeAsTicks">Whether to store DateTime as ticks.</param>
    /// <param name="storeTimeSpanAsTicks">Whether to store TimeSpan as ticks.</param>
    public SQLiteConnection(string databasePath, SQLiteOpenFlags openFlags, bool storeDateTimeAsTicks = true, bool storeTimeSpanAsTicks = true)
        : this(new SQLiteConnectionString(databasePath, openFlags, storeDateTimeAsTicks, storeTimeSpanAsTicks: storeTimeSpanAsTicks))
    {
    }

    /// <summary>
    /// Initializes a new instance with a connection string.
    /// </summary>
    /// <param name="connectionString">The connection string.</param>
    public SQLiteConnection(SQLiteConnectionString connectionString)
    {
        ArgumentNullException.ThrowIfNull(connectionString);
        ArgumentException.ThrowIfNullOrEmpty(connectionString.DatabasePath);

        DatabasePath = connectionString.DatabasePath;
        ConnectionStringSource = connectionString;
        StoreDateTimeAsTicks = connectionString.StoreDateTimeAsTicks;
        StoreTimeSpanAsTicks = connectionString.StoreTimeSpanAsTicks;
        DateTimeStringFormat = connectionString.DateTimeStringFormat;
        DateTimeStyle = connectionString.DateTimeStyle;
#if !NKKINSOFT_RAW
        SQLitePCL.Batteries_V2.Init();
#endif
        LibVersionNumber = RawApi.sqlite3_libversion_number();

        // Open database
        var result = RawApi.sqlite3_open_v2(
            connectionString.DatabasePath,
            out var handle,
            (int)connectionString.OpenFlags,
            connectionString.VfsName);

        _handle = handle;

        if (result != RawApi.SQLITE_OK)
        {
            var message = GetErrorMessage(handle);
            throw SQLiteException.New((Result)result, $"Could not open database file: {DatabasePath} ({message})");
        }

        _open = true;
        SQLiteMetrics.Increment(SQLiteMetrics.ConnectionsOpened);
        _statementCacheBySpan = _statementCache.GetAlternateLookup<ReadOnlySpan<char>>();
        InitializeFastPath();
        _busyTimeout = TimeSpan.FromSeconds(1.0);

        RawApi.sqlite3_busy_timeout(_handle, (int)_busyTimeout.TotalMilliseconds);

        Tracer = line => Debug.WriteLine(line);

        // Apply encryption key if provided
        connectionString.PreKeyAction?.Invoke(this);
        if (connectionString.Key is string stringKey)
        {
            SetKey(stringKey);
        }
        else if (connectionString.Key is byte[] bytesKey)
        {
            SetKey(bytesKey);
        }
        else if (connectionString.Key != null)
        {
            throw new InvalidOperationException("Encryption keys must be strings or byte arrays");
        }
        connectionString.PostKeyAction?.Invoke(this);

        // Set current for this async context
        _current.Value = this;
    }

    /// <summary>
    /// Enables write-ahead logging for better concurrency.
    /// </summary>
    public void EnableWriteAheadLogging()
    {
        ExecuteScalar<string>("PRAGMA journal_mode=WAL");
    }

    /// <summary>
    /// Sets the encryption key for the database.
    /// <para>Note: This requires SQLCipher or a SQLite build with encryption support. Standard SQLite does not support encryption.</para>
    /// </summary>
    /// <exception cref="NotSupportedException">Thrown when the SQLite build does not support encryption.</exception>
    public void SetKey(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        throw new NotSupportedException("Database encryption is not supported. This requires SQLCipher or a SQLite build with encryption support.");
    }

    /// <summary>
    /// Sets the encryption key for the database (binary key).
    /// <para>Note: This requires SQLCipher or a SQLite build with encryption support. Standard SQLite does not support encryption.</para>
    /// </summary>
    /// <exception cref="NotSupportedException">Thrown when the SQLite build does not support encryption.</exception>
    public void SetKey(byte[] key)
    {
        ArgumentNullException.ThrowIfNull(key);
        throw new NotSupportedException("Database encryption is not supported. This requires SQLCipher or a SQLite build with encryption support.");
    }

    /// <summary>
    /// Changes the encryption key.
    /// <para>Note: This requires SQLCipher or a SQLite build with encryption support. Standard SQLite does not support encryption.</para>
    /// </summary>
    /// <exception cref="NotSupportedException">Thrown when the SQLite build does not support encryption.</exception>
    public void ReKey(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        throw new NotSupportedException("Database encryption is not supported. This requires SQLCipher or a SQLite build with encryption support.");
    }

    /// <summary>
    /// Changes the encryption key (binary).
    /// <para>Note: This requires SQLCipher or a SQLite build with encryption support. Standard SQLite does not support encryption.</para>
    /// </summary>
    /// <exception cref="NotSupportedException">Thrown when the SQLite build does not support encryption.</exception>
    public void ReKey(byte[] key)
    {
        ArgumentNullException.ThrowIfNull(key);
        throw new NotSupportedException("Database encryption is not supported. This requires SQLCipher or a SQLite build with encryption support.");
    }

    /// <summary>
    /// Enables or disables extension loading.
    /// </summary>
    public void EnableLoadExtension(bool enabled)
    {
        var result = RawApi.sqlite3_enable_load_extension(Handle, enabled ? 1 : 0);
        if (result != RawApi.SQLITE_OK)
        {
            throw SQLiteException.New((Result)result, GetErrorMessage(Handle));
        }
    }

    /// <summary>
    /// Creates a new command for this connection.
    /// </summary>
    public SQLiteCommand CreateCommand(string commandText, params object?[] parameters)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var cmd = new SQLiteCommand(this) { CommandText = commandText };
        foreach (var param in parameters)
        {
            cmd.Bind(param);
        }
        return cmd;
    }

    /// <summary>
    /// Creates a new command with named parameters.
    /// </summary>
    public SQLiteCommand CreateCommand(string commandText, Dictionary<string, object?> parameters)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var cmd = new SQLiteCommand(this) { CommandText = commandText };
        foreach (var (key, value) in parameters)
        {
            cmd.Bind(key, value);
        }
        return cmd;
    }

    /// <summary>
    /// Executes a non-query command.
    /// </summary>
    public int Execute(string query, params object?[] args)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!Trace && !TimeExecution)
            return ExecuteNonQueryCore(query, args, null);

        var cmd = CreateCommand(query, args);
        return ExecuteWithTiming(cmd);
    }

    private int ExecuteWithTiming(SQLiteCommand cmd)
    {
        if (TimeExecution)
        {
            _stopwatch ??= new Stopwatch();
            _stopwatch.Restart();
        }

        try
        {
            return cmd.ExecuteNonQuery();
        }
        finally
        {
            if (TimeExecution && _stopwatch != null)
            {
                _stopwatch.Stop();
                _elapsedMilliseconds += _stopwatch.ElapsedMilliseconds;
                Tracer?.Invoke($"Finished in {_stopwatch.ElapsedMilliseconds} ms ({_elapsedMilliseconds / 1000.0:F1} s total)");
            }
        }
    }

    /// <summary>
    /// Executes a query and returns a scalar value.
    /// </summary>
    public T ExecuteScalar<T>(string query, params object?[] args)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!Trace && !TimeExecution)
            return ExecuteScalarCore<T>(query, args, null);

        var cmd = CreateCommand(query, args);
        return ExecuteScalarWithTiming<T>(cmd);
    }

    private T ExecuteScalarWithTiming<T>(SQLiteCommand cmd)
    {
        if (TimeExecution)
        {
            _stopwatch ??= new Stopwatch();
            _stopwatch.Restart();
        }

        try
        {
            return cmd.ExecuteScalar<T>();
        }
        finally
        {
            if (TimeExecution && _stopwatch != null)
            {
                _stopwatch.Stop();
                _elapsedMilliseconds += _stopwatch.ElapsedMilliseconds;
                Tracer?.Invoke($"Finished in {_stopwatch.ElapsedMilliseconds} ms ({_elapsedMilliseconds / 1000.0:F1} s total)");
            }
        }
    }

    /// <summary>
    /// Executes a query and returns a list of objects.
    /// </summary>
    public List<T> Query<T>(string query, params object?[] args)
        where T : new()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!Trace)
            return QueryCore<T>(GetMapping<T>(), query, args, null);
        var cmd = CreateCommand(query, args);
        return cmd.ExecuteQuery<T>();
    }

    /// <summary>
    /// Executes a query with a specific mapping.
    /// </summary>
    public List<object> Query(TableMapping mapping, string query, params object?[] args)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!Trace)
            return QueryCore<object>(mapping, query, args, null);
        var cmd = CreateCommand(query, args);
        return cmd.ExecuteQuery<object>(mapping);
    }

    /// <summary>
    /// Executes a query and returns scalar values.
    /// </summary>
    public List<T> QueryScalars<T>(string query, params object?[] args)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!Trace)
            return QueryScalarsCore<T>(query, args, null);
        var cmd = CreateCommand(query, args);
        return cmd.ExecuteQueryScalars<T>().ToList();
    }

    /// <summary>
    /// Executes a deferred query (enumerable).
    /// </summary>
    public IEnumerable<T> DeferredQuery<T>(string query, params object?[] args)
        where T : new()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var cmd = CreateCommand(query, args);
        return cmd.ExecuteDeferredQuery<T>();
    }

    /// <summary>
    /// Executes a deferred query with a specific mapping.
    /// </summary>
    public IEnumerable<object> DeferredQuery(TableMapping mapping, string query, params object?[] args)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var cmd = CreateCommand(query, args);
        return cmd.ExecuteDeferredQuery<object>(mapping);
    }

    /// <summary>
    /// Gets a table query for the given type.
    /// </summary>
    public TableQuery<T> Table<T>()
        where T : new()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return new TableQuery<T>(this);
    }

    private TableMapping? _lastDefaultMapping;

    /// <summary>
    /// Gets or creates a table mapping for the given type.
    /// </summary>
    public TableMapping GetMapping(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor | DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicFields)]
        Type type,
        CreateFlags createFlags = CreateFlags.None)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (createFlags == CreateFlags.None && Volatile.Read(ref _lastDefaultMapping) is { } last && ReferenceEquals(last.MappedType, type))
            return last;

        // Lock-free hot path; date/time storage flags are fixed per connection so they need not be part of the key.
        if (_mappings.TryGetValue((type, createFlags), out var mapping))
        {
            if (createFlags == CreateFlags.None)
                Volatile.Write(ref _lastDefaultMapping, mapping);
            return mapping;
        }

        lock (_mappingsLock)
        {
            if (_mappings.TryGetValue((type, createFlags), out mapping))
            {
                if (createFlags == CreateFlags.None)
                    Volatile.Write(ref _lastDefaultMapping, mapping);
                return mapping;
            }

            mapping = TableMapping.Get(type, createFlags, StoreDateTimeAsTicks, StoreTimeSpanAsTicks);
            _mappings[(type, createFlags)] = mapping;
            if (createFlags == CreateFlags.None)
                Volatile.Write(ref _lastDefaultMapping, mapping);
            return mapping;
        }
    }

    /// <summary>
    /// Gets or creates a table mapping for the given type.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2087", Justification = "Entities marked with [GenerateTableMapping] use compile-time generated mappings without reflection.")]
    public TableMapping GetMapping<T>(CreateFlags createFlags = CreateFlags.None)
        where T : new()
    {
        return GetMapping(typeof(T), createFlags);
    }

    /// <summary>
    /// Creates a table for the given type.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2087", Justification = "Entities marked with [GenerateTableMapping] use compile-time generated mappings without reflection.")]
    public CreateTableResult CreateTable<T>(CreateFlags createFlags = CreateFlags.ImplicitPK | CreateFlags.AutoIncPK)
        where T : new()
    {
        return CreateTable(typeof(T), createFlags);
    }

    [UnconditionalSuppressMessage("Trimming", "IL2067", Justification = "Entities marked with [GenerateTableMapping] use compile-time generated mappings without reflection.")]
    internal TableMapping GetMappingInternal(Type type, CreateFlags createFlags = CreateFlags.None) =>
        GetMapping(type, createFlags);

    [UnconditionalSuppressMessage("Trimming", "IL2067", Justification = "Entities marked with [GenerateTableMapping] use compile-time generated mappings without reflection.")]
    internal CreateTableResult CreateTableInternal(Type type, CreateFlags createFlags = CreateFlags.ImplicitPK) =>
        CreateTable(type, createFlags);

    /// <summary>
    /// Creates a table for the given type.
    /// </summary>
    public CreateTableResult CreateTable(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor | DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicFields)]
        Type type,
        CreateFlags createFlags = CreateFlags.ImplicitPK)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var mapping = GetMapping(type, createFlags);

        if (mapping.Columns.Length == 0)
        {
            throw new InvalidOperationException($"Cannot create a table without columns (does '{type.FullName}' have public properties?)");
        }

        var result = CreateTableResult.Created;
        var existingCols = GetTableInfo(mapping.TableName);

        if (existingCols.Count == 0)
        {
            // Create new table
            var fts3 = (createFlags & CreateFlags.FullTextSearch3) != 0;
            var fts4 = (createFlags & CreateFlags.FullTextSearch4) != 0;
            var fts5 = (createFlags & CreateFlags.FullTextSearch5) != 0;
            var isFts = fts3 || fts4 || fts5;

            var virtualKeyword = isFts ? "virtual " : string.Empty;
            var usingClause = fts3 ? "using fts3 " : fts4 ? "using fts4 " : fts5 ? "using fts5 " : string.Empty;

            var query = $"create {virtualKeyword}table if not exists \"{mapping.TableName}\" {usingClause}(\n";
            var decls = mapping.Columns.Select(c => Orm.SqlDecl(c, StoreDateTimeAsTicks, StoreTimeSpanAsTicks));
            query += string.Join(",\n", decls);
            query += ")";

            if (mapping.WithoutRowId)
                query += " without rowid";

            Execute(query);
        }
        else
        {
            result = CreateTableResult.Migrated;
            MigrateTable(mapping, existingCols);
        }

        // Create indexes
        CreateIndexes(mapping);

        // Store the CreateFlags used for this table type
        _tableCreateFlags[type] = createFlags;
        _lastInsert = null;

        return result;
    }

    /// <summary>
    /// Creates tables for multiple types.
    /// </summary>
    public CreateTablesResult CreateTables(CreateFlags createFlags = CreateFlags.ImplicitPK | CreateFlags.AutoIncPK, params Type[] types)
    {
        var result = new CreateTablesResult();
        foreach (var type in types)
        {
            result.Results[type] = CreateTable(type, createFlags);
        }
        return result;
    }

    /// <summary>
    /// Creates tables for multiple types.
    /// </summary>
    public CreateTablesResult CreateTables<T1, T2>(CreateFlags createFlags = CreateFlags.ImplicitPK | CreateFlags.AutoIncPK)
        where T1 : new()
        where T2 : new()
    {
        return CreateTables(createFlags, typeof(T1), typeof(T2));
    }

    /// <summary>
    /// Creates tables for multiple types.
    /// </summary>
    public CreateTablesResult CreateTables<T1, T2, T3>(CreateFlags createFlags = CreateFlags.ImplicitPK | CreateFlags.AutoIncPK)
        where T1 : new()
        where T2 : new()
        where T3 : new()
    {
        return CreateTables(createFlags, typeof(T1), typeof(T2), typeof(T3));
    }

    /// <summary>
    /// Creates tables for multiple types.
    /// </summary>
    public CreateTablesResult CreateTables<T1, T2, T3, T4>(CreateFlags createFlags = CreateFlags.ImplicitPK | CreateFlags.AutoIncPK)
        where T1 : new()
        where T2 : new()
        where T3 : new()
        where T4 : new()
    {
        return CreateTables(createFlags, typeof(T1), typeof(T2), typeof(T3), typeof(T4));
    }

    /// <summary>
    /// Creates tables for multiple types.
    /// </summary>
    public CreateTablesResult CreateTables<T1, T2, T3, T4, T5>(CreateFlags createFlags = CreateFlags.ImplicitPK | CreateFlags.AutoIncPK)
        where T1 : new()
        where T2 : new()
        where T3 : new()
        where T4 : new()
        where T5 : new()
    {
        return CreateTables(createFlags, typeof(T1), typeof(T2), typeof(T3), typeof(T4), typeof(T5));
    }

    /// <summary>
    /// Gets table info from the database.
    /// </summary>
    public List<ColumnInfo> GetTableInfo(string tableName)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var query = $"pragma table_info(\"{tableName}\")";
        return Query<ColumnInfo>(query);
    }

    /// <summary>
    /// Migrates an existing table to match the mapping.
    /// </summary>
    private void MigrateTable(TableMapping mapping, List<ColumnInfo> existingCols)
    {
        var existingNames = new HashSet<string>(existingCols.Select(c => c.Name), StringComparer.OrdinalIgnoreCase);
        var toAdd = mapping.Columns.Where(c => !existingNames.Contains(c.Name)).ToArray();

        foreach (var column in toAdd)
        {
            var alterSql = $"alter table \"{mapping.TableName}\" add column {Orm.SqlDecl(column, StoreDateTimeAsTicks, StoreTimeSpanAsTicks)}";
            Execute(alterSql);
        }
    }

    /// <summary>
    /// Creates indexes for a table mapping.
    /// </summary>
    private void CreateIndexes(TableMapping mapping)
    {
        var indexGroups = new Dictionary<string, (bool Unique, List<(int Order, string ColumnName)> Columns)>();

        foreach (var column in mapping.Columns)
        {
            foreach (var indexAttr in column.Indices)
            {
                var indexName = indexAttr.Name ?? $"{mapping.TableName}_{column.Name}";
                if (!indexGroups.TryGetValue(indexName, out var group))
                {
                    group = (indexAttr.Unique, new List<(int, string)>());
                    indexGroups[indexName] = group;
                }
                else if (group.Unique != indexAttr.Unique)
                {
                    throw new InvalidOperationException($"All columns in index '{indexName}' must have the same Unique value");
                }

                group.Columns.Add((indexAttr.Order, column.Name));
            }
        }

        foreach (var (indexName, group) in indexGroups)
        {
            var columns = group.Columns.OrderBy(c => c.Order).Select(c => c.ColumnName).ToArray();
            CreateIndex(indexName, mapping.TableName, columns, group.Unique);
        }
    }

    /// <summary>
    /// Creates an index.
    /// </summary>
    public int CreateIndex(string indexName, string tableName, string[] columnNames, bool unique = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var sql = $"create {(unique ? "unique " : string.Empty)}index if not exists \"{indexName}\" on \"{tableName}\"(\"{string.Join("\", \"", columnNames)}\")";
        return Execute(sql);
    }

    /// <summary>
    /// Creates an index.
    /// </summary>
    public int CreateIndex(string indexName, string tableName, string columnName, bool unique = false)
        => CreateIndex(indexName, tableName, [columnName], unique);

    /// <summary>
    /// Creates an index.
    /// </summary>
    public int CreateIndex(string tableName, string columnName, bool unique = false)
        => CreateIndex($"{tableName}_{columnName}", tableName, columnName, unique);

    /// <summary>
    /// Creates an index.
    /// </summary>
    public int CreateIndex(string tableName, string[] columnNames, bool unique = false)
        => CreateIndex($"{tableName}_{string.Join("_", columnNames)}", tableName, columnNames, unique);

    /// <summary>
    /// Creates an index from a property expression.
    /// </summary>
    public int CreateIndex<T>(System.Linq.Expressions.Expression<Func<T, object>> property, bool unique = false)
        where T : new()
    {
        var memberExpr = property.Body is System.Linq.Expressions.UnaryExpression u
            ? u.Operand as System.Linq.Expressions.MemberExpression
            : property.Body as System.Linq.Expressions.MemberExpression;

        var propertyInfo = memberExpr?.Member as PropertyInfo;
        if (propertyInfo == null)
            throw new ArgumentException("The lambda expression should point to a valid Property");

        var mapping = GetMapping<T>();
        var column = mapping.FindColumnWithPropertyName(propertyInfo.Name);
        if (column == null)
            throw new ArgumentException($"Property '{propertyInfo.Name}' not found in mapping");

        return CreateIndex(mapping.TableName, column.Name, unique);
    }

    /// <summary>
    /// Drops a table.
    /// </summary>
    public int DropTable<T>()
        where T : new()
    {
        return DropTable(GetMapping<T>());
    }

    /// <summary>
    /// Drops a table.
    /// </summary>
    public int DropTable(TableMapping mapping)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var query = $"drop table if exists \"{mapping.TableName}\"";
        return Execute(query);
    }

    /// <summary>
    /// Inserts an object.
    /// </summary>
    public int Insert(object obj)
    {
        return Insert(obj, string.Empty, Orm.GetType(obj));
    }

    /// <summary>
    /// Inserts an object with extra SQL (e.g., "OR REPLACE").
    /// </summary>
    public int Insert(object obj, string extra)
    {
        return Insert(obj, extra, Orm.GetType(obj));
    }

    /// <summary>
    /// Inserts an object with explicit type.
    /// </summary>
    public int Insert(object obj, Type objType)
    {
        return Insert(obj, string.Empty, objType);
    }

    /// <summary>
    /// Inserts an object with extra SQL and explicit type.
    /// </summary>
    public int Insert(object obj, string extra, Type objType)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(obj);
        ArgumentNullException.ThrowIfNull(objType);

        // Bulk inserts of one type hit this single-entry cache and skip every dictionary lookup.
        var last = _lastInsert;
        TableMapping mapping;
        PreparedInsertCommand cmd;
        InsertPlan? plan;
        bool replacing;
        if (last != null && last.ObjType == objType && string.Equals(last.Extra, extra, StringComparison.Ordinal) && !Trace)
        {
            (mapping, cmd, plan, replacing) = (last.Mapping, last.Command, last.Plan, last.Replacing);
        }
        else
        {
            // Use the CreateFlags that were used to create the table, if available
            var createFlags = _tableCreateFlags.TryGetValue(objType, out var flags) ? flags : CreateFlags.None;
            mapping = GetMappingInternal(objType, createFlags);
            replacing = string.Equals(extra, "OR REPLACE", StringComparison.OrdinalIgnoreCase);
            cmd = GetInsertCommand(mapping, extra);
            // Compiled, boxing-free binder when available; otherwise box each value as before.
            plan = Trace ? null : InsertPlan.Get(mapping, replacing, this);
            if (!Trace)
                _lastInsert = new LastInsert(objType, extra, mapping, cmd, plan, replacing);
        }

        // Handle auto GUID
        if (mapping.PK != null && mapping.PK.IsAutoGuid)
        {
            var pkValue = mapping.PK.GetValue(obj);
            if (pkValue is Guid guid && guid == Guid.Empty)
            {
                mapping.PK.SetValue(obj, Guid.NewGuid());
            }
        }

        int count;

        try
        {
            if (plan != null)
            {
                count = ExecuteInsertCore(cmd, plan, obj);
            }
            else
            {
                var columns = replacing ? mapping.InsertOrReplaceColumns : mapping.InsertColumns;
                var values = new object?[columns.Length];
                for (int i = 0; i < columns.Length; i++)
                {
                    values[i] = columns[i].GetValue(obj);
                }
                count = cmd.ExecuteNonQuery(values);
            }
        }
        catch (SQLiteException ex) when (ex.ExtendedResult == ExtendedResult.ConstraintNotNull)
        {
            throw NotNullConstraintViolationException.NewFromException(ex, mapping, obj);
        }

        // Handle auto-increment primary key (integer)
        if (mapping.AutoPk != null && mapping.AutoPk.IsAutoInc)
        {
            var id = LastInsertRowId();
            if (plan?.SetRowId != null)
                plan.SetRowId(obj, id);
            else
                mapping.SetAutoIncPK(obj, id);
        }

        if (count > 0)
            OnTableChanged(mapping, NotifyTableChangedAction.Insert);

        return count;
    }

    /// <summary>
    /// Inserts or replaces an object.
    /// </summary>
    public int InsertOrReplace(object obj)
    {
        return Insert(obj, "OR REPLACE", Orm.GetType(obj));
    }

    /// <summary>
    /// Inserts or replaces an object with explicit type.
    /// </summary>
    public int InsertOrReplace(object obj, Type objType)
    {
        return Insert(obj, "OR REPLACE", objType);
    }

    /// <summary>
    /// Gets or creates a prepared insert command.
    /// </summary>
    private PreparedInsertCommand GetInsertCommand(TableMapping mapping, string extra)
    {
        var key = (mapping.MappedType.FullName!, extra);

        lock (_insertCommandsLock)
        {
            if (_insertCommands.TryGetValue(key, out var cmd))
                return cmd;
        }

        var newCmd = CreateInsertCommand(mapping, extra);

        lock (_insertCommandsLock)
        {
            if (_insertCommands.TryGetValue(key, out var existing))
            {
                newCmd.Dispose();
                return existing;
            }

            _insertCommands[key] = newCmd;
            return newCmd;
        }
    }

    /// <summary>
    /// Creates a prepared insert command.
    /// </summary>
    private PreparedInsertCommand CreateInsertCommand(TableMapping mapping, string extra)
    {
        var columns = mapping.InsertColumns;
        var replacing = string.Equals(extra, "OR REPLACE", StringComparison.OrdinalIgnoreCase);

        if (replacing)
            columns = mapping.InsertOrReplaceColumns;

        string sql;
        if (columns.Length == 0 && mapping.Columns.Length == 1 && mapping.Columns[0].IsAutoInc)
        {
            sql = $"insert {extra} into \"{mapping.TableName}\" default values";
        }
        else
        {
            var columnNames = string.Join(",", columns.Select(c => $"\"{c.Name}\""));
            var placeholders = string.Join(",", columns.Select(_ => "?"));
            sql = $"insert {extra} into \"{mapping.TableName}\"({columnNames}) values ({placeholders})";
        }

        return new PreparedInsertCommand(this, sql);
    }

    /// <summary>
    /// Updates an object.
    /// </summary>
    public int Update(object obj)
    {
        return Update(obj, Orm.GetType(obj));
    }

    /// <summary>
    /// Updates an object with explicit type.
    /// </summary>
    public int Update(object obj, Type objType)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(obj);
        ArgumentNullException.ThrowIfNull(objType);

        var mapping = GetMappingInternal(objType);
        var pk = mapping.PK;

        if (pk == null)
            throw new NotSupportedException($"Cannot update {mapping.TableName}: it has no PK");

        var (query, columns) = GetUpdateSql(mapping, pk);

        int count;
        try
        {
            // Compiled, boxing-free binder (same machinery as inserts) when available.
            var plan = Trace || TimeExecution ? null : InsertPlan.GetForUpdate(mapping, columns, pk, this);
            if (plan != null)
            {
                count = ExecuteBoundNonQuery(query, plan, obj);
            }
            else
            {
                var values = new object?[columns.Length + 1];
                for (int i = 0; i < columns.Length; i++)
                {
                    values[i] = columns[i].GetValue(obj);
                }
                values[columns.Length] = pk.GetValue(obj);
                count = Execute(query, values);
            }
        }
        catch (SQLiteException ex) when (ex.ExtendedResult == ExtendedResult.ConstraintNotNull)
        {
            throw NotNullConstraintViolationException.NewFromException(ex, mapping, obj);
        }

        if (count > 0)
            OnTableChanged(mapping, NotifyTableChangedAction.Update);

        return count;
    }

    /// <summary>
    /// Deletes an object by primary key.
    /// </summary>
    public int Delete(object obj)
    {
        var mapping = GetMappingInternal(Orm.GetType(obj));
        var pk = mapping.PK;
        if (pk == null)
            throw new NotSupportedException($"Cannot delete {mapping.TableName}: it has no PK");

        var count = Execute(GetDeleteSql(mapping, pk), pk.GetValue(obj));

        if (count > 0)
            OnTableChanged(mapping, NotifyTableChangedAction.Delete);

        return count;
    }

    /// <summary>
    /// Deletes an object by primary key value.
    /// </summary>
    public int Delete<T>(object primaryKey)
        where T : new()
    {
        return Delete(primaryKey, GetMapping<T>());
    }

    /// <summary>
    /// Deletes an object by primary key value with explicit mapping.
    /// </summary>
    public int Delete(object primaryKey, TableMapping mapping)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var pk = mapping.PK;
        if (pk == null)
            throw new NotSupportedException($"Cannot delete {mapping.TableName}: it has no PK");

        var query = $"delete from \"{mapping.TableName}\" where \"{pk.Name}\" = ?";
        var count = Execute(query, primaryKey);

        if (count > 0)
            OnTableChanged(mapping, NotifyTableChangedAction.Delete);

        return count;
    }

    /// <summary>
    /// Deletes all objects of a type.
    /// </summary>
    public int DeleteAll<T>()
        where T : new()
    {
        return DeleteAll(GetMapping<T>());
    }

    /// <summary>
    /// Deletes all objects of a type with explicit mapping.
    /// </summary>
    public int DeleteAll(TableMapping mapping)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var query = $"delete from \"{mapping.TableName}\"";
        var count = Execute(query);

        if (count > 0)
            OnTableChanged(mapping, NotifyTableChangedAction.Delete);

        return count;
    }

    /// <summary>Gets an object by integer primary key without boxing (throws if not found).</summary>
    public T Get<T>(int pk)
        where T : new() => Get<T>((long)pk);

    /// <summary>Gets an object by 64-bit integer primary key without boxing (throws if not found).</summary>
    public T Get<T>(long pk)
        where T : new()
    {
        var mapping = GetMapping<T>();
        if (Trace)
            return Query<T>(mapping.GetByPrimaryKeySql, pk).First();
        return TryQueryFirstByInt64Core<T>(mapping, mapping.GetByPrimaryKeySql, pk, out var found)
            ? found
            : throw new InvalidOperationException("Sequence contains no elements");
    }

    /// <summary>
    /// Gets an object by primary key (throws if not found).
    /// </summary>
    public T Get<T>(object pk)
        where T : new()
    {
        var mapping = GetMapping<T>();
        if (Trace)
            return Query<T>(mapping.GetByPrimaryKeySql, pk).First();
        return TryQueryFirstCore<T>(mapping, mapping.GetByPrimaryKeySql, [pk], out var found)
            ? found
            : throw new InvalidOperationException("Sequence contains no elements");
    }

    /// <summary>
    /// Gets an object by primary key with explicit mapping (throws if not found).
    /// </summary>
    public object Get(object pk, TableMapping mapping)
    {
        return Query(mapping, mapping.GetByPrimaryKeySql, pk).First();
    }

    /// <summary>
    /// Gets an object by predicate (throws if not found).
    /// </summary>
    public T Get<T>(System.Linq.Expressions.Expression<Func<T, bool>> predicate)
        where T : new()
    {
        return Table<T>().Where(predicate).First();
    }

    /// <summary>Finds an object by integer primary key without boxing (returns null if not found).</summary>
    public T? Find<T>(int pk)
        where T : new() => Find<T>((long)pk);

    /// <summary>Finds an object by 64-bit integer primary key without boxing (returns null if not found).</summary>
    public T? Find<T>(long pk)
        where T : new()
    {
        var mapping = GetMapping<T>();
        if (Trace)
            return Query<T>(mapping.GetByPrimaryKeySql, pk).FirstOrDefault();
        return TryQueryFirstByInt64Core<T>(mapping, mapping.GetByPrimaryKeySql, pk, out var found) ? found : default;
    }

    /// <summary>
    /// Finds an object by primary key (returns null if not found).
    /// </summary>
    public T? Find<T>(object pk)
        where T : new()
    {
        var mapping = GetMapping<T>();
        if (Trace)
            return Query<T>(mapping.GetByPrimaryKeySql, pk).FirstOrDefault();
        return TryQueryFirstCore<T>(mapping, mapping.GetByPrimaryKeySql, [pk], out var found) ? found : default;
    }

    /// <summary>
    /// Finds an object by primary key with explicit mapping (returns null if not found).
    /// </summary>
    public object? Find(object pk, TableMapping mapping)
    {
        return Query(mapping, mapping.GetByPrimaryKeySql, pk).FirstOrDefault();
    }

    /// <summary>
    /// Finds an object by predicate (returns null if not found).
    /// </summary>
    public T? Find<T>(System.Linq.Expressions.Expression<Func<T, bool>> predicate)
        where T : new()
    {
        return Table<T>().Where(predicate).FirstOrDefault();
    }

    /// <summary>
    /// Finds an object by custom query (returns null if not found).
    /// </summary>
    public T? FindWithQuery<T>(string query, params object?[] args)
        where T : new()
    {
        return FindWithQuery<T>(query, (ReadOnlySpan<object?>)args);
    }

    /// <summary>
    /// Finds an object by custom query with explicit mapping (returns null if not found).
    /// </summary>
    public object? FindWithQuery(TableMapping mapping, string query, params object?[] args)
    {
        return FindWithQuery(mapping, query, (ReadOnlySpan<object?>)args);
    }

    /// <summary>
    /// Begins a transaction.
    /// </summary>
    public void BeginTransaction() => BeginTransactionCore("begin transaction");

    internal void BeginTransactionCore(string sql, bool readOnly = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (Interlocked.CompareExchange(ref _transactionDepth, 1, 0) == 0)
        {
            try
            {
                if (readOnly && ExecuteScalar<int>("PRAGMA query_only") == 0)
                {
                    Execute("PRAGMA query_only = ON");
                    _restoreQueryOnly = true;
                }
                Execute(sql);
            }
            catch
            {
                ResetTransactionOptions();
                Interlocked.Decrement(ref _transactionDepth);
                throw;
            }
        }
        else
        {
            throw new InvalidOperationException("Cannot begin a transaction while already in a transaction.");
        }
    }

    /// <summary>
    /// Commits the current transaction.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown when there is no active transaction to commit.</exception>
    public void Commit()
    {
        SQLiteMetrics.Increment(SQLiteMetrics.TransactionsCommitted);
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (Interlocked.Exchange(ref _transactionDepth, 0) == 0)
        {
            throw new InvalidOperationException("No active transaction to commit.");
        }

        try
        {
            Execute("commit");
        }
        catch
        {
            try { Execute("rollback"); } catch { }
            throw;
        }
        finally
        {
            ResetTransactionOptions();
        }
    }

    /// <summary>
    /// Rolls back the current transaction.
    /// </summary>
    public void Rollback()
    {
        RollbackTo(null, false);
    }

    /// <summary>
    /// Rolls back to a savepoint.
    /// </summary>
    public void RollbackTo(string? savepoint)
    {
        RollbackTo(savepoint, false);
    }

    private void RollbackTo(string? savepoint, bool noThrow)
    {
        SQLiteMetrics.Increment(SQLiteMetrics.TransactionsRolledBack);
        try
        {
            if (string.IsNullOrEmpty(savepoint))
            {
                if (Interlocked.Exchange(ref _transactionDepth, 0) > 0)
                {
                    try { Execute("rollback"); }
                    finally { ResetTransactionOptions(); }
                }
            }
            else
            {
                DoSavepointExecute(savepoint, "rollback to ");
            }
        }
        catch (SQLiteException)
        {
            if (!noThrow)
                throw;
        }
    }

    /// <summary>
    /// Creates a savepoint.
    /// </summary>
    public string SaveTransactionPoint() => SaveTransactionPoint($"S{_random.Next(short.MaxValue)}D{TransactionDepth}");

    internal string SaveTransactionPoint(string name)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrEmpty(name);
        Execute($"SAVEPOINT \"{name.Replace("\"", "\"\"")}\"");
        _savepoints.Add(name);
        Interlocked.Increment(ref _transactionDepth);
        return name;
    }

    private void ResetTransactionOptions()
    {
        _savepoints.Clear();
        if (_restoreQueryOnly)
        {
            Execute("PRAGMA query_only = OFF");
            _restoreQueryOnly = false;
        }
    }

    /// <summary>
    /// Releases a savepoint.
    /// </summary>
    public void Release(string savepoint)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        try
        {
            DoSavepointExecute(savepoint, "release ");
        }
        catch (SQLiteException ex) when (ex.Result == Result.Busy)
        {
            try { Execute("rollback"); } catch { }
            throw;
        }
    }

    private void DoSavepointExecute(string savepoint, string command)
    {
        var index = _savepoints.FindLastIndex(name => string.Equals(name, savepoint, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
            throw new ArgumentException("Invalid savepoint", nameof(savepoint));

        Execute($"{command}\"{savepoint.Replace("\"", "\"\"")}\"");
        var firstRemoved = command == "release " ? index : index + 1;
        var removed = _savepoints.Count - firstRemoved;
        _savepoints.RemoveRange(firstRemoved, removed);
        Interlocked.Add(ref _transactionDepth, -removed);
    }

    /// <summary>
    /// Executes an action within a transaction.
    /// </summary>
    public void RunInTransaction(Action action)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        // Outermost: BEGIN/COMMIT. A SAVEPOINT-started transaction makes SQLite also copy every first-modified page
        // into a sub-journal (~25-30% slower bulk writes). Nested: a savepoint, as before.
        if (CanBeginOuterTransaction)
        {
            BeginTransaction();
            try
            {
                action();
                Commit();
            }
            catch
            {
                Rollback();
                throw;
            }
            return;
        }

        var savepoint = SaveTransactionPoint();
        try
        {
            action();
            Release(savepoint);
        }
        catch
        {
            Rollback();
            throw;
        }
    }

    internal TResult RunInTransaction<TState, TResult>(TState state, Func<TState, TResult> func)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (CanBeginOuterTransaction)
        {
            BeginTransaction();
            try
            {
                var value = func(state);
                Commit();
                return value;
            }
            catch
            {
                Rollback();
                throw;
            }
        }

        var savepoint = SaveTransactionPoint();
        try
        {
            var result = func(state);
            Release(savepoint);
            return result;
        }
        catch
        {
            Rollback();
            throw;
        }
    }

    /// <summary>
    /// Executes an action within a transaction (async-compatible).
    /// </summary>
    public T RunInTransaction<T>(Func<T> func)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (CanBeginOuterTransaction)
        {
            BeginTransaction();
            try
            {
                var value = func();
                Commit();
                return value;
            }
            catch
            {
                Rollback();
                throw;
            }
        }

        var savepoint = SaveTransactionPoint();
        try
        {
            var result = func();
            Release(savepoint);
            return result;
        }
        catch
        {
            Rollback();
            throw;
        }
    }

    /// <summary>
    /// Backs up the database to a file.
    /// </summary>
    public void Backup(string destinationPath, string databaseName = "main")
    {
        BackupExtensions.Backup(this, destinationPath, databaseName);
    }

    /// <summary>
    /// Gets an object by primary key using the generic method.
    /// </summary>
    public T Get<T>(object pk, TableMapping mapping)
        where T : new()
    {
        return (T)Get(pk, mapping);
    }

    /// <summary>
    /// Raises the TableChanged event.
    /// </summary>
    private void OnTableChanged(TableMapping table, NotifyTableChangedAction action)
    {
        TableChanged?.Invoke(this, new NotifyTableChangedEventArgs(table, action));
    }

    /// <summary>
    /// Disposes the connection.
    /// </summary>
    public void Dispose()
    {
        if (!_disposed)
        {
            Close();
            _disposed = true;
        }
    }

    /// <summary>
    /// Closes the connection.
    /// </summary>
    public void Close()
    {
        if (_open && Handle != null)
        {
            // Dispose prepared commands
            lock (_insertCommandsLock)
            {
                foreach (var cmd in _insertCommands.Values)
                {
                    cmd.Dispose();
                }
                _insertCommands.Clear();
            }

            _lastInsert = null;
            ShutdownFastPath();

            var result = RawApi.sqlite3_close_v2(_handle);
            if (result != RawApi.SQLITE_OK)
            {
                var msg = GetErrorMessage(_handle);
                throw SQLiteException.New((Result)result, msg);
            }

            _handle = null!;
            _open = false;
            _current.Value = null!;
        }
    }

    private static unsafe string GetErrorMessage(sqlite3 handle)
    {
        return RawApi.sqlite3_errmsg(handle).utf8_to_string() ?? string.Empty;
    }
}