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

/// <summary>Tuning presets applied with <see cref="SQLiteConnection.ApplyPerformanceProfile"/>.</summary>
public enum SQLitePerformanceProfile
{
    /// <summary>SQLite defaults (rollback journal, <c>synchronous=FULL</c>).</summary>
    Default,

    /// <summary>
    /// WAL journal, <c>synchronous=NORMAL</c>, in-memory temp storage, 16 MB page cache and (64-bit) 256 MB memory-mapped I/O.
    /// Durable across application crashes; a power loss can lose only the most recent transactions, never corrupt the file.
    /// This is the setting SQLite recommends for most applications.
    /// </summary>
    Balanced,

    /// <summary>
    /// <see cref="Balanced"/> plus <c>synchronous=OFF</c>. Fastest writes; an OS crash or power loss may lose recent
    /// transactions (the database stays consistent in WAL mode). Suitable for caches and re-creatable data.
    /// </summary>
    HighThroughput,
}

public sealed partial class SQLiteConnection
{
    // ================================================================== params ReadOnlySpan overloads (C# 13+)
    // The compiler prefers these over the params object[] overloads, so ordinary calls such as
    // db.Execute(sql, a, b) no longer allocate an argument array. The array overloads stay for binary compatibility.

    /// <inheritdoc cref="Execute(string, object?[])"/>
    public int Execute(string query, int arg)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(query);
        if (Trace || TimeExecution)
            return Execute(query, new object?[] { arg });
        return ExecuteNonQueryInt64(query, arg);
    }

    /// <inheritdoc cref="Execute(string, object?[])"/>
    public int Execute(string query, long arg)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(query);
        if (Trace || TimeExecution)
            return Execute(query, new object?[] { arg });
        return ExecuteNonQueryInt64(query, arg);
    }

    /// <inheritdoc cref="Execute(string, object?[])"/>
    public int Execute(string query, params ReadOnlySpan<object?> args)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(query);
        if (Trace || TimeExecution)
            return Execute(query, args.ToArray());
        return ExecuteNonQueryCore(query, args, null);
    }

    /// <inheritdoc cref="ExecuteScalar{T}(string, object?[])"/>
    public T ExecuteScalar<T>(string query, int arg)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(query);
        if (Trace || TimeExecution)
            return ExecuteScalar<T>(query, new object?[] { arg });
        return ExecuteScalarInt64<T>(query, arg);
    }

    /// <inheritdoc cref="ExecuteScalar{T}(string, object?[])"/>
    public T ExecuteScalar<T>(string query, long arg)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(query);
        if (Trace || TimeExecution)
            return ExecuteScalar<T>(query, new object?[] { arg });
        return ExecuteScalarInt64<T>(query, arg);
    }

    /// <inheritdoc cref="ExecuteScalar{T}(string, object?[])"/>
    public T ExecuteScalar<T>(string query, params ReadOnlySpan<object?> args)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(query);
        if (Trace || TimeExecution)
            return ExecuteScalar<T>(query, args.ToArray());
        return ExecuteScalarCore<T>(query, args, null);
    }

    /// <inheritdoc cref="Query{T}(string, object?[])"/>
    public List<T> Query<T>(string query, params ReadOnlySpan<object?> args)
        where T : new()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(query);
        if (Trace)
            return Query<T>(query, args.ToArray());
        return QueryCore<T>(GetMapping<T>(), query, args, null);
    }

    /// <inheritdoc cref="Query(TableMapping, string, object?[])"/>
    public List<object> Query(TableMapping mapping, string query, params ReadOnlySpan<object?> args)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(mapping);
        ArgumentNullException.ThrowIfNull(query);
        if (Trace)
            return Query(mapping, query, args.ToArray());
        return QueryCore<object>(mapping, query, args, null);
    }

    /// <inheritdoc cref="QueryScalars{T}(string, object?[])"/>
    public List<T> QueryScalars<T>(string query, params ReadOnlySpan<object?> args)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(query);
        if (Trace)
            return QueryScalars<T>(query, args.ToArray());
        return QueryScalarsCore<T>(query, args, null);
    }

    /// <inheritdoc cref="FindWithQuery{T}(string, object?[])"/>
    public T? FindWithQuery<T>(string query, params ReadOnlySpan<object?> args)
        where T : new()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(query);
        if (Trace)
            return Query<T>(query, args.ToArray()).FirstOrDefault();
        return TryQueryFirstCore<T>(GetMapping<T>(), query, args, out var found) ? found : default;
    }

    /// <inheritdoc cref="FindWithQuery(TableMapping, string, object?[])"/>
    public object? FindWithQuery(TableMapping mapping, string query, params ReadOnlySpan<object?> args)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(mapping);
        if (Trace)
            return Query(mapping, query, args.ToArray()).FirstOrDefault();
        return TryQueryFirstCore<object>(mapping, query, args, out var found) ? found : null;
    }

    // ================================================================== interpolated SQL (injection-safe, boxing-free)

    /// <summary>
    /// Executes a parameterized command written as an interpolated string; each <c>{value}</c> becomes a bound
    /// parameter. Example: <c>db.ExecuteSql($"UPDATE Item SET Name = {name} WHERE Id = {id}")</c>.
    /// </summary>
    /// <returns>The number of rows changed.</returns>
    public int ExecuteSql(ref SqlInterpolatedStringHandler sql)
    {
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (Trace || TimeExecution)
            {
                var (text, args) = sql.ToCommand();
                return Execute(text, args);
            }

            var statement = AcquireStatement(sql.Sql);
            try
            {
                BindArguments(statement, sql.Arguments);
                var result = Step(statement);
                if (result == RawApi.SQLITE_DONE)
                    return Changes();
                throw CreateStepException(result);
            }
            finally
            {
                ReleaseStatement(statement);
            }
        }
        finally
        {
            sql.Dispose();
        }
    }

    /// <summary>Executes a parameterized interpolated query and returns the first column of the first row.</summary>
    public T ExecuteScalarSql<T>(ref SqlInterpolatedStringHandler sql)
    {
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (Trace || TimeExecution)
            {
                var (text, args) = sql.ToCommand();
                return ExecuteScalar<T>(text, args);
            }

            var statement = AcquireStatement(sql.Sql);
            try
            {
                BindArguments(statement, sql.Arguments);
                var result = Step(statement);
                if (result == RawApi.SQLITE_ROW)
                    return ReadScalar<T>(statement, 0);
                if (result == RawApi.SQLITE_DONE)
                    return default!;
                throw CreateStepException(result);
            }
            finally
            {
                ReleaseStatement(statement);
            }
        }
        finally
        {
            sql.Dispose();
        }
    }

    /// <summary>
    /// Executes a parameterized interpolated query and maps every row to <typeparamref name="T"/>.
    /// Example: <c>db.QuerySql&lt;Person&gt;($"SELECT * FROM Person WHERE Age &gt; {minAge}")</c>.
    /// </summary>
    public List<T> QuerySql<T>(ref SqlInterpolatedStringHandler sql)
        where T : new()
    {
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (Trace)
            {
                var (text, args) = sql.ToCommand();
                return Query<T>(text, args);
            }

            var mapping = GetMapping<T>();
            var statement = AcquireStatement(sql.Sql);
            try
            {
                BindArguments(statement, sql.Arguments);
                var list = new List<T>();
                int result;
                RowMaterializer? materializer = null;
                while ((result = Step(statement)) == RawApi.SQLITE_ROW)
                {
                    materializer ??= RowMaterializer.Get(mapping, statement, this);
                    list.Add((T)materializer.Read(statement, this));
                }
                if (result != RawApi.SQLITE_DONE)
                    throw CreateStepException(result);
                return list;
            }
            finally
            {
                ReleaseStatement(statement);
            }
        }
        finally
        {
            sql.Dispose();
        }
    }

    /// <summary>Executes a parameterized interpolated query and returns the first row, or <c>default</c>.</summary>
    public T? FindWithQuerySql<T>(ref SqlInterpolatedStringHandler sql)
        where T : new()
    {
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (Trace)
            {
                var (text, args) = sql.ToCommand();
                return Query<T>(text, args).FirstOrDefault();
            }

            var mapping = GetMapping<T>();
            var statement = AcquireStatement(sql.Sql);
            try
            {
                BindArguments(statement, sql.Arguments);
                var result = Step(statement);
                if (result == RawApi.SQLITE_ROW)
                    return (T)RowMaterializer.Get(mapping, statement, this).Read(statement, this);
                if (result == RawApi.SQLITE_DONE)
                    return default;
                throw CreateStepException(result);
            }
            finally
            {
                ReleaseStatement(statement);
            }
        }
        finally
        {
            sql.Dispose();
        }
    }

    /// <summary>Executes a parameterized interpolated query and returns the first column of every row.</summary>
    public List<T> QueryScalarsSql<T>(ref SqlInterpolatedStringHandler sql)
    {
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (Trace)
            {
                var (text, args) = sql.ToCommand();
                return QueryScalars<T>(text, args);
            }

            var statement = AcquireStatement(sql.Sql);
            try
            {
                BindArguments(statement, sql.Arguments);
                var list = new List<T>();
                int result;
                while ((result = Step(statement)) == RawApi.SQLITE_ROW)
                    list.Add(ReadScalar<T>(statement, 0));
                if (result != RawApi.SQLITE_DONE)
                    throw CreateStepException(result);
                return list;
            }
            finally
            {
                ReleaseStatement(statement);
            }
        }
        finally
        {
            sql.Dispose();
        }
    }

    internal void BindArguments(PreparedStatement statement, ReadOnlySpan<SqlValue> args)
    {
        for (var i = 0; i < args.Length; i++)
            BindArguments(statement, i + 1, args[i]);
    }

    internal void BindArguments(PreparedStatement statement, int index, in SqlValue value)
    {
        statement.HasBindings = true;
        var p = statement.Ptr;
        {
            if (p == IntPtr.Zero)
            {
                BindValue(statement, index, value.ToObject());
                return;
            }
            switch (value.Kind)
            {
                case SqlValueKind.Null: NativeFast.sqlite3_bind_null(p, index); break;
                case SqlValueKind.Integer: NativeFast.sqlite3_bind_int64(p, index, value.Integer); break;
                case SqlValueKind.Real: NativeFast.sqlite3_bind_double(p, index, value.Real); break;
                case SqlValueKind.Text: NativeFast.BindText(p, index, (string)value.Reference!); break;
                case SqlValueKind.DateTimeTicks:
                    if (StoreDateTimeAsTicks)
                        NativeFast.sqlite3_bind_int64(p, index, value.Integer);
                    else
                        BindValue(statement, index, value.AsDateTime());
                    break;
                case SqlValueKind.TimeSpanTicks:
                    if (StoreTimeSpanAsTicks)
                        NativeFast.sqlite3_bind_int64(p, index, value.Integer);
                    else
                        BindValue(statement, index, new TimeSpan(value.Integer));
                    break;
                default: BindValue(statement, index, value.Reference); break;
            }
        }
    }

    // ================================================================== row readers & prepared queries

    /// <summary>
    /// Executes a query and maps each row with <paramref name="reader"/>: the fastest, reflection-free mapping path
    /// (recommended for NativeAOT). Example:
    /// <c>db.Query("SELECT Id, Name FROM Person", static r =&gt; (r.GetInt32(0), r.GetString(1)))</c>.
    /// </summary>
    public List<T> Query<T>(string query, SQLiteRowReader<T> reader, params ReadOnlySpan<object?> args)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(reader);
        if (Trace)
            Tracer?.Invoke($"Executing Query: {query}");

        var statement = AcquireStatement(query);
        try
        {
            BindArguments(statement, args);
            return ReadAll(statement, reader);
        }
        finally
        {
            ReleaseStatement(statement);
        }
    }

    /// <summary>Interpolated, parameterized variant of <see cref="Query{T}(string, SQLiteRowReader{T}, ReadOnlySpan{object?})"/>.</summary>
    public List<T> QuerySql<T>(ref SqlInterpolatedStringHandler sql, SQLiteRowReader<T> reader)
    {
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ArgumentNullException.ThrowIfNull(reader);
            var statement = AcquireStatement(sql.Sql);
            try
            {
                BindArguments(statement, sql.Arguments);
                return ReadAll(statement, reader);
            }
            finally
            {
                ReleaseStatement(statement);
            }
        }
        finally
        {
            sql.Dispose();
        }
    }

    internal List<T> ReadAll<T>(PreparedStatement statement, SQLiteRowReader<T> reader)
    {
        var result = Step(statement);
        if (result == RawApi.SQLITE_DONE)
            return [];
        if (result != RawApi.SQLITE_ROW)
            throw CreateStepException(result);

        var list = new List<T>(16);
        list.Add(reader(new SQLiteRow(statement, this)));
        while ((result = Step(statement)) == RawApi.SQLITE_ROW)
            list.Add(reader(new SQLiteRow(statement, this)));
        if (result != RawApi.SQLITE_DONE)
            throw CreateStepException(result);
        return list;
    }

    /// <summary>
    /// Prepares <paramref name="sql"/> once for repeated execution with <see cref="SQLitePreparedQuery"/>.
    /// Dispose the returned object when done (closing the connection also finalizes it).
    /// </summary>
    public SQLitePreparedQuery Prepare(string sql)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(sql);
        return new SQLitePreparedQuery(this, sql);
    }

    // ================================================================== bulk operations

    /// <summary>Inserts all objects, by default inside one transaction (a savepoint when one is already open).</summary>
    /// <returns>The number of rows inserted.</returns>
    public int InsertAll(IEnumerable objects, bool runInTransaction = true) => InsertAllCore(objects, string.Empty, null, runInTransaction);

    /// <summary>Inserts all objects with an INSERT modifier such as <c>"OR IGNORE"</c>.</summary>
    public int InsertAll(IEnumerable objects, string extra, bool runInTransaction = true) => InsertAllCore(objects, extra, null, runInTransaction);

    /// <summary>Inserts all objects using the mapping of <paramref name="objType"/>.</summary>
    public int InsertAll(IEnumerable objects, Type objType, bool runInTransaction = true) => InsertAllCore(objects, string.Empty, objType, runInTransaction);

    /// <summary>Inserts or replaces all objects (upsert by primary key).</summary>
    public int InsertOrReplaceAll(IEnumerable objects, bool runInTransaction = true) => InsertAllCore(objects, "OR REPLACE", null, runInTransaction);

    // ================================================================== tuning

    /// <summary>
    /// Applies a set of PRAGMAs tuned for speed. Call once right after opening the connection.
    /// WAL-related settings are skipped for in-memory databases.
    /// </summary>
    public void ApplyPerformanceProfile(SQLitePerformanceProfile profile)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (profile == SQLitePerformanceProfile.Default)
            return;

        var inMemory = DatabasePath == ":memory:" || DatabasePath.Length == 0
            || DatabasePath.Contains("mode=memory", StringComparison.OrdinalIgnoreCase);
        if (!inMemory)
            ExecuteScalar<string>("PRAGMA journal_mode=WAL");

        Execute(profile == SQLitePerformanceProfile.HighThroughput ? "PRAGMA synchronous=OFF" : "PRAGMA synchronous=NORMAL");
        Execute("PRAGMA temp_store=MEMORY");
        Execute("PRAGMA cache_size=-16384");
        if (!inMemory && Environment.Is64BitProcess)
            ExecuteScalar<long>("PRAGMA mmap_size=268435456");
    }

    /// <summary>
    /// Runs <c>PRAGMA optimize</c>, which refreshes query-planner statistics where useful. SQLite recommends running it
    /// periodically and before closing long-lived connections. Cheap when nothing needs to be done.
    /// </summary>
    public void Optimize()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ExecuteScalar<string>("PRAGMA optimize");
    }

    /// <summary>Gets the number of prepared statements currently held in this connection's statement cache.</summary>
    public int CachedStatementCount
    {
        get
        {
            lock (_cacheLock)
                return _statementCache.Count;
        }
    }
}
