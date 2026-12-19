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

using System.Numerics;
using System.Runtime.CompilerServices;

namespace NkkinSqlite;

/// <summary>
/// A statement prepared once and executed many times; created with <see cref="SQLiteConnection.Prepare"/>.
/// </summary>
/// <remarks>
/// <para>
/// Skips even the statement-cache lookup, and <see cref="Bind{TValue}(int, TValue)"/> binds values with their real
/// type (no boxing). Bindings are cleared after every execution.
/// <code>
/// using var byId = db.Prepare("SELECT Name FROM Person WHERE Id = ?");
/// foreach (var id in ids)
///     names.Add(byId.Bind(1, id).ExecuteScalar&lt;string&gt;());
/// </code>
/// </para>
/// <para>Not thread-safe: use one instance per thread (the connection's own methods remain thread-safe).</para>
/// </remarks>
public sealed class SQLitePreparedQuery : IDisposable
{
    private readonly SQLiteConnection _connection;
    private readonly PreparedStatement _statement;
    private ulong _boundMask;
    private ulong _prevBoundMask;
    private bool _hasHeapBindings;
    private bool _clearAllNeeded;
    private bool _disposed;

    internal SQLitePreparedQuery(SQLiteConnection connection, string sql)
    {
        _connection = connection;
        Sql = sql;
        _statement = connection.PrepareOwnedStatement(sql, persistent: true);
    }

    /// <summary>Gets the SQL text.</summary>
    public string Sql { get; }

    /// <summary>Gets the number of parameters in the statement.</summary>
    public int ParameterCount
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _statement.Ptr != IntPtr.Zero
                ? NativeFast.sqlite3_bind_parameter_count(_statement.Ptr)
                : RawApi.sqlite3_bind_parameter_count(_statement.Handle);
        }
    }

    /// <summary>Binds a value to a 1-based parameter index without boxing common types.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public SQLitePreparedQuery Bind<TValue>(int index, TValue value)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_statement.IsInUse)
            throw new InvalidOperationException("The prepared query is executing on another thread.");
        var sqlValue = SqlValue.From(value);
        RecordBoundParameter(index, in sqlValue);
        _connection.BindArguments(_statement, index, in sqlValue);
        return this;
    }

    /// <summary>Binds a 32-bit integer directly without constructing an intermediate union.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public SQLitePreparedQuery Bind(int index, int value)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_statement.IsInUse)
            throw new InvalidOperationException("The prepared query is executing on another thread.");
        if ((uint)(index - 1) < 64)
            _boundMask |= 1UL << (index - 1);
        else
            _clearAllNeeded = true;
        if (_statement.Ptr != IntPtr.Zero)
            NativeFast.sqlite3_bind_int(_statement.Ptr, index, value);
        else
            RawApi.sqlite3_bind_int(_statement.Handle, index, value);
        return this;
    }

    /// <summary>Binds a 64-bit integer directly without constructing an intermediate union.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public SQLitePreparedQuery Bind(int index, long value)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_statement.IsInUse)
            throw new InvalidOperationException("The prepared query is executing on another thread.");
        if ((uint)(index - 1) < 64)
            _boundMask |= 1UL << (index - 1);
        else
            _clearAllNeeded = true;
        if (_statement.Ptr != IntPtr.Zero)
            NativeFast.sqlite3_bind_int64(_statement.Ptr, index, value);
        else
            RawApi.sqlite3_bind_int64(_statement.Handle, index, value);
        return this;
    }

    /// <summary>Binds a double directly without constructing an intermediate union.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public SQLitePreparedQuery Bind(int index, double value)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_statement.IsInUse)
            throw new InvalidOperationException("The prepared query is executing on another thread.");
        if ((uint)(index - 1) < 64)
            _boundMask |= 1UL << (index - 1);
        else
            _clearAllNeeded = true;
        if (_statement.Ptr != IntPtr.Zero)
            NativeFast.sqlite3_bind_double(_statement.Ptr, index, value);
        else
            RawApi.sqlite3_bind_double(_statement.Handle, index, value);
        return this;
    }

    /// <summary>Binds a string directly without constructing an intermediate union.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public SQLitePreparedQuery Bind(int index, string? value)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_statement.IsInUse)
            throw new InvalidOperationException("The prepared query is executing on another thread.");
        if ((uint)(index - 1) < 64)
            _boundMask |= 1UL << (index - 1);
        else
            _clearAllNeeded = true;
        if (value == null)
        {
            if (_statement.Ptr != IntPtr.Zero) NativeFast.sqlite3_bind_null(_statement.Ptr, index);
            else RawApi.sqlite3_bind_null(_statement.Handle, index);
        }
        else
        {
            _hasHeapBindings = true;
            if (_statement.Ptr != IntPtr.Zero) NativeFast.BindText(_statement.Ptr, index, value);
            else RawApi.sqlite3_bind_text(_statement.Handle, index, value);
        }
        return this;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void RecordBoundParameter(int index, in SqlValue sqlValue)
    {
        if ((uint)(index - 1) < 64)
            _boundMask |= 1UL << (index - 1);
        else
            _clearAllNeeded = true;

        if (!IsCheapScalar(in sqlValue))
            _hasHeapBindings = true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool IsCheapScalar(in SqlValue sqlValue) => sqlValue.Kind switch
    {
        SqlValueKind.Null or SqlValueKind.Integer or SqlValueKind.Real => true,
        SqlValueKind.DateTimeTicks => _connection.StoreDateTimeAsTicks,
        SqlValueKind.TimeSpanTicks => _connection.StoreTimeSpanAsTicks,
        _ => false,
    };

    /// <summary>Binds a value to a named parameter (<c>:name</c>, <c>@name</c> or <c>$name</c>, prefix included).</summary>
    public SQLitePreparedQuery Bind<TValue>(string name, TValue value)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(name);
        var index = _statement.Ptr != IntPtr.Zero
            ? NativeFast.BindParameterIndex(_statement.Ptr, name)
            : RawApi.sqlite3_bind_parameter_index(_statement.Handle, name);
        if (index <= 0)
            throw new ArgumentException($"No parameter named '{name}'.", nameof(name));
        return Bind(index, value);
    }

    /// <summary>Executes the statement with parameters already bound via <see cref="Bind{TValue}(int, TValue)"/>.</summary>
    /// <returns>The number of rows changed.</returns>
    public int Execute()
    {
        EnterNoArgs();
        try
        {
            var result = SQLiteConnection.Step(_statement);
            if (result == RawApi.SQLITE_DONE)
                return _connection.Changes();
            throw _connection.CreateStepException(result);
        }
        finally
        {
            Exit();
        }
    }

    /// <summary>Executes the statement; any arguments are bound to parameters 1..n first.</summary>
    /// <returns>The number of rows changed.</returns>
    public int Execute(params ReadOnlySpan<object?> args)
    {
        Enter(args);
        try
        {
            var result = SQLiteConnection.Step(_statement);
            if (result == RawApi.SQLITE_DONE)
                return _connection.Changes();
            throw _connection.CreateStepException(result);
        }
        finally
        {
            Exit();
        }
    }

    /// <summary>Executes the statement with parameters already bound and returns the first column of the first row.</summary>
    public T ExecuteScalar<T>()
    {
        EnterNoArgs();
        try
        {
            var result = SQLiteConnection.Step(_statement);
            if (result == RawApi.SQLITE_ROW)
                return _connection.ReadScalar<T>(_statement, 0);
            if (result == RawApi.SQLITE_DONE)
                return default!;
            throw _connection.CreateStepException(result);
        }
        finally
        {
            Exit();
        }
    }

    /// <summary>Executes the statement and returns the first column of the first row.</summary>
    public T ExecuteScalar<T>(params ReadOnlySpan<object?> args)
    {
        Enter(args);
        try
        {
            var result = SQLiteConnection.Step(_statement);
            if (result == RawApi.SQLITE_ROW)
                return _connection.ReadScalar<T>(_statement, 0);
            if (result == RawApi.SQLITE_DONE)
                return default!;
            throw _connection.CreateStepException(result);
        }
        finally
        {
            Exit();
        }
    }

    /// <summary>Executes the statement and maps every row to <typeparamref name="T"/> by column name.</summary>
    public List<T> Query<T>(params ReadOnlySpan<object?> args)
        where T : new()
    {
        var mapping = _connection.GetMapping<T>();
        Enter(args);
        try
        {
            var result = SQLiteConnection.Step(_statement);
            if (result == RawApi.SQLITE_DONE)
                return [];
            if (result != RawApi.SQLITE_ROW)
                throw _connection.CreateStepException(result);

            var ptr = _statement.Ptr;
            var list = new List<T>(16);
            var materializer = RowMaterializer.Get(mapping, _statement, _connection);
            if (materializer.Compiled is { } compiled && ptr != IntPtr.Zero)
            {
                var handle = _statement.Handle;
                list.Add((T)compiled(ptr, handle, _connection));
                while ((result = NativeFast.sqlite3_step(ptr)) == RawApi.SQLITE_ROW)
                    list.Add((T)compiled(ptr, handle, _connection));
            }
            else
            {
                list.Add((T)materializer.Read(_statement, _connection));
                while ((result = SQLiteConnection.Step(_statement)) == RawApi.SQLITE_ROW)
                    list.Add((T)materializer.Read(_statement, _connection));
            }
            if (result != RawApi.SQLITE_DONE)
                throw _connection.CreateStepException(result);
            return list;
        }
        finally
        {
            Exit();
        }
    }

    /// <summary>Executes the statement and maps every row with <paramref name="reader"/>.</summary>
    public List<T> Query<T>(SQLiteRowReader<T> reader, params ReadOnlySpan<object?> args)
    {
        ArgumentNullException.ThrowIfNull(reader);
        Enter(args);
        try
        {
            return _connection.ReadAll(_statement, reader);
        }
        finally
        {
            Exit();
        }
    }

    /// <summary>Executes the statement and returns the first row mapped by name, or <c>default</c>.</summary>
    public T? FirstOrDefault<T>(params ReadOnlySpan<object?> args)
        where T : new()
    {
        var mapping = _connection.GetMapping<T>();
        Enter(args);
        try
        {
            var result = SQLiteConnection.Step(_statement);
            if (result == RawApi.SQLITE_ROW)
                return (T)RowMaterializer.Get(mapping, _statement, _connection).Read(_statement, _connection);
            if (result == RawApi.SQLITE_DONE)
                return default;
            throw _connection.CreateStepException(result);
        }
        finally
        {
            Exit();
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void EnterNoArgs()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_statement.TryAcquireExclusive())
            throw new InvalidOperationException("The prepared query is already executing (it is not thread-safe or re-entrant).");
        if (_statement.Detached || _connection.IsDisposedInternal)
        {
            _statement.ReleaseExclusive();
            throw new ObjectDisposedException(nameof(SQLiteConnection));
        }

        var staleMask = _prevBoundMask & ~_boundMask;
        if (staleMask != 0)
            ClearStaleBindings(staleMask);
    }

    private void Enter(ReadOnlySpan<object?> args)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_statement.TryAcquireExclusive())
            throw new InvalidOperationException("The prepared query is already executing (it is not thread-safe or re-entrant).");
        if (_statement.Detached || _connection.IsDisposedInternal)
        {
            _statement.ReleaseExclusive();
            throw new ObjectDisposedException(nameof(SQLiteConnection));
        }

        try
        {
            if (args.Length > 0)
            {
                _statement.HasBindings = true;
                for (var i = 0; i < args.Length; i++)
                {
                    var val = args[i];
                    if ((uint)i < 64)
                        _boundMask |= 1UL << i;
                    else
                        _clearAllNeeded = true;
                    if (val is string or byte[])
                        _hasHeapBindings = true;
                    _connection.BindValue(_statement, i + 1, val);
                }
            }

            var staleMask = _prevBoundMask & ~_boundMask;
            if (staleMask != 0)
                ClearStaleBindings(staleMask);
        }
        catch
        {
            Exit();
            throw;
        }
    }

    private void ClearStaleBindings(ulong staleMask)
    {
        var p = _statement.Ptr;
        while (staleMask != 0)
        {
            var bit = BitOperations.TrailingZeroCount(staleMask);
            staleMask &= staleMask - 1;
            if (p != IntPtr.Zero)
                NativeFast.sqlite3_bind_null(p, bit + 1);
            else
                RawApi.sqlite3_bind_null(_statement.Handle, bit + 1);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Exit()
    {
        var clearAll = _clearAllNeeded || _hasHeapBindings || _statement.Ptr == IntPtr.Zero;
        _statement.Reset(clearBindings: clearAll);
        _prevBoundMask = clearAll ? 0 : _boundMask;
        _boundMask = 0;
        _hasHeapBindings = false;
        _clearAllNeeded = false;

        var detached = _statement.Detached;
        _statement.ReleaseExclusive();
        if (detached)
            _connection.FinalizeDetachedStatement(_statement);
    }

    /// <summary>Finalizes the statement.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _connection.DisposeOwnedStatement(_statement);
    }
}
