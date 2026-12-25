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

using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

namespace NkkinSqlite;

public sealed partial class SQLiteConnection
{
    // ------------------------------------------------------------------ statement cache

    private const int DefaultStatementCacheSize = 128;
    private const int IdentitySlotCount = 64; // power of two
    private readonly Dictionary<string, PreparedStatement> _statementCache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PreparedStatement>.AlternateLookup<ReadOnlySpan<char>> _statementCacheBySpan;
    private readonly PreparedStatement?[] _identitySlots = new PreparedStatement?[IdentitySlotCount];
    private readonly Lock _cacheLock = new();
    private readonly HashSet<PreparedStatement> _ownedStatements = [];
    private int _statementCacheSize = DefaultStatementCacheSize;
    private long _statementClock;
    private IntPtr _dbPtr;

    /// <summary>Raw connection pointer when the native fast path is active, otherwise zero.</summary>
    internal IntPtr DbPtr => _dbPtr;
    internal bool IsDisposedInternal => _disposed;
    private bool _dbRefAdded;

    /// <summary>
    /// Gets or sets the maximum number of prepared statements kept per connection (LRU). Re-executing the same
    /// SQL text then skips parsing and planning. Set to 0 to disable caching. Default: 128.
    /// </summary>
    public int StatementCacheSize
    {
        get => _statementCacheSize;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            lock (_cacheLock)
            {
                _statementCacheSize = value;
                TrimStatementCache(value);
            }
        }
    }

    /// <summary>Finalizes all idle cached statements.</summary>
    public void ClearStatementCache()
    {
        lock (_cacheLock)
            TrimStatementCache(0);
    }

    private void TrimStatementCache(int target)
    {
        while (_statementCache.Count > target)
        {
            PreparedStatement? victim = null;
            foreach (var candidate in _statementCache.Values)
            {
                if (victim == null || candidate.LastUsed < victim.LastUsed)
                    victim = candidate;
            }
            _statementCache.Remove(victim!.Sql);
            ref var slot = ref _identitySlots[RuntimeHelpers.GetHashCode(victim.Sql) & (IdentitySlotCount - 1)];
            if (ReferenceEquals(slot, victim))
                slot = null;
            if (victim.InUse)
                victim.Detached = true; // finalized by its current user on release
            else
                victim.FinalizeStatement();
        }
    }

    private void InitializeFastPath()
    {
        if (NativeFast.IsAvailable)
        {
            _handle.DangerousAddRef(ref _dbRefAdded);
            _dbPtr = _handle.DangerousGetHandle();
        }
    }

    private void ShutdownFastPath()
    {
        lock (_cacheLock)
        {
            foreach (var statement in _statementCache.Values)
            {
                if (statement.InUse)
                    statement.Detached = true;
                else
                    statement.FinalizeStatement();
            }
            _statementCache.Clear();
            Array.Clear(_identitySlots);

            // Prepared queries/insert commands the caller did not dispose: finalize so the database closes cleanly.
            foreach (var owned in _ownedStatements)
            {
                owned.Detached = true;
                if (!owned.IsInUse)
                    owned.FinalizeStatement();
            }
            _ownedStatements.Clear();
        }

        if (_dbRefAdded)
        {
            _dbRefAdded = false;
            _dbPtr = IntPtr.Zero;
            _handle.DangerousRelease();
        }
    }

    /// <summary>The connection string this connection was opened with.</summary>
    internal SQLiteConnectionString ConnectionStringSource { get; }

    /// <summary>Set on read-pool connections: statements that would write are rejected before they run.</summary>
    internal bool RejectWrites { get; init; }

    private PreparedStatement CheckReadOnly(PreparedStatement statement)
    {
        if (RejectWrites && (statement.Ptr == IntPtr.Zero || NativeFast.sqlite3_stmt_readonly(statement.Ptr) == 0))
        {
            ReleaseStatement(statement);
            throw ReadPoolWriteException.Instance;
        }
        return statement;
    }

    /// <summary>
    /// Gets a ready-to-bind statement for <paramref name="sql"/>, from the cache when possible.
    /// Every successful call must be paired with <see cref="ReleaseStatement"/>.
    /// </summary>
    internal PreparedStatement AcquireStatement(string sql, bool allowCache = true)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var cacheable = allowCache && _statementCacheSize > 0;
        if (cacheable)
        {
            lock (_cacheLock)
            {
                // 1) Same string instance as a recent call (string literals are interned): no hashing at all.
                ref var slot = ref _identitySlots[RuntimeHelpers.GetHashCode(sql) & (IdentitySlotCount - 1)];
                var cached = slot;
                if (cached == null || !ReferenceEquals(cached.Sql, sql) || cached.Detached)
                {
                    // 2) Equal text: ordinal dictionary lookup.
                    if (!_statementCache.TryGetValue(sql, out cached))
                        cached = null;
                    else if (ReferenceEquals(cached.Sql, sql))
                        slot = cached;
                }

                if (cached != null)
                {
                    if (!cached.InUse)
                    {
                        cached.InUse = true;
                        cached.LastUsed = ++_statementClock;
                        _statementCacheHitCount++;
                        SQLiteMetrics.Increment(SQLiteMetrics.StatementCacheHits);
                        return RejectWrites ? CheckReadOnly(cached) : cached;
                    }
                    cacheable = false; // busy (re-entrant/overlapping use): hand out a private statement
                }
            }
        }

        var fresh = PrepareNew(sql, cacheable);
        return RejectWrites ? CheckReadOnly(fresh) : fresh;
    }

    /// <summary>Span-keyed variant used by the interpolated-SQL API; allocates the key only on a cache miss.</summary>
    internal PreparedStatement AcquireStatement(ReadOnlySpan<char> sql)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_statementCacheSize > 0)
        {
            lock (_cacheLock)
            {
                if (_statementCacheBySpan.TryGetValue(sql, out var cached))
                {
                    if (!cached.InUse)
                    {
                        cached.InUse = true;
                        cached.LastUsed = ++_statementClock;
                        _statementCacheHitCount++;
                        SQLiteMetrics.Increment(SQLiteMetrics.StatementCacheHits);
                        return RejectWrites ? CheckReadOnly(cached) : cached;
                    }
                    var busy = PrepareNew(new string(sql), cacheable: false);
                    return RejectWrites ? CheckReadOnly(busy) : busy;
                }
            }
        }
        return AcquireStatement(new string(sql));
    }

    private PreparedStatement PrepareNew(string sql, bool cacheable, bool persistent = false)
    {
        Interlocked.Increment(ref _statementsPreparedCount);
        SQLiteMetrics.Increment(SQLiteMetrics.StatementsPrepared);
#if NKKINSOFT_RAW
        var result = persistent || cacheable
            ? RawApi.sqlite3_prepare_v3(Handle, sql, 0x01 /* SQLITE_PREPARE_PERSISTENT */, out var handle)
            : RawApi.sqlite3_prepare_v2(Handle, sql, out handle);
#else
        var result = RawApi.sqlite3_prepare_v2(Handle, sql, out var handle);
#endif
        if (result != RawApi.SQLITE_OK || handle == null)
        {
            var code = RawApi.sqlite3_errcode(Handle);
            var message = GetErrorMessage(Handle);
            if (handle != null)
                RawApi.sqlite3_finalize(handle);
            throw new SQLiteException((Result)code, message);
        }

        var statement = new PreparedStatement(handle, sql, cacheable) { InUse = true };
        if (cacheable)
        {
            lock (_cacheLock)
            {
                if (_statementCache.TryAdd(sql, statement))
                {
                    statement.LastUsed = ++_statementClock;
                    if (_statementCache.Count > _statementCacheSize)
                        TrimStatementCache(_statementCacheSize);
                }
                else
                {
                    statement.Detached = true; // lost a race with another thread: keep ours private
                }
            }
        }
        return statement;
    }

    /// <summary>Prepares a statement owned by a single helper (reset/reused like a cached one, never evicted).</summary>
    internal PreparedStatement PrepareOwnedStatement(string sql, bool persistent = false)
    {
        var statement = AcquireStatement(sql, allowCache: false, persistent: persistent);
        var owned = new PreparedStatement(statement.Handle, sql, cached: true, alreadyReferenced: statement);
        lock (_cacheLock)
            _ownedStatements.Add(owned);
        return owned;
    }

    internal PreparedStatement AcquireStatement(string sql, bool allowCache, bool persistent)
    {
        if (allowCache)
            return AcquireStatement(sql, allowCache: true);
        ObjectDisposedException.ThrowIf(_disposed, this);
        var fresh = PrepareNew(sql, cacheable: false, persistent: persistent);
        return RejectWrites ? CheckReadOnly(fresh) : fresh;
    }

    internal bool TryRentOwned(PreparedStatement owned)
    {
        lock (_cacheLock)
        {
            if (owned.IsInUse || owned.Detached)
                return false;
            owned.InUse = true;
            return true;
        }
    }

    internal void DisposeOwnedStatement(PreparedStatement owned)
    {
        lock (_cacheLock)
        {
            _ownedStatements.Remove(owned);
            owned.Detached = true;
            if (!owned.IsInUse)
                owned.FinalizeStatement();
        }
    }

    internal void FinalizeDetachedStatement(PreparedStatement owned)
    {
        lock (_cacheLock)
        {
            _ownedStatements.Remove(owned);
            if (!owned.IsInUse)
                owned.FinalizeStatement();
        }
    }

    /// <summary>Returns a statement obtained from <see cref="AcquireStatement(string, bool)"/>.</summary>
    internal void ReleaseStatement(PreparedStatement statement)
    {
        if (!statement.Cached)
        {
            statement.FinalizeStatement();
            return;
        }

        statement.Reset();
        lock (_cacheLock)
        {
            statement.InUse = false;
            if (statement.Detached)
                statement.FinalizeStatement();
        }
    }

    // ------------------------------------------------------------------ binding

    internal void BindArguments(PreparedStatement statement, ReadOnlySpan<object?> args)
    {
        if (args.Length == 0)
            return;
        statement.HasBindings = true;
        for (var i = 0; i < args.Length; i++)
            BindValue(statement, i + 1, args[i]);
    }

    internal void BindArguments(PreparedStatement statement, List<SQLiteCommand.Binding> bindings)
    {
        if (bindings.Count == 0)
            return;
        statement.HasBindings = true;
        var next = 1;
        foreach (var binding in bindings)
        {
            int index;
            if (binding.Name != null)
            {
                index = statement.Ptr != IntPtr.Zero
                    ? NativeFast.BindParameterIndex(statement.Ptr, binding.Name)
                    : RawApi.sqlite3_bind_parameter_index(statement.Handle, binding.Name);
            }
            else
            {
                index = next++;
            }
            BindValue(statement, index, binding.Value);
        }
    }

    internal void BindValue(PreparedStatement statement, int index, object? value)
    {
        var p = statement.Ptr;
        if (p == IntPtr.Zero)
        {
            SQLiteCommand.BindParameter(statement.Handle, index, value, StoreDateTimeAsTicks, DateTimeStringFormat, StoreTimeSpanAsTicks);
            return;
        }

        switch (value)
        {
            case null: NativeFast.sqlite3_bind_null(p, index); break;
            case int i: NativeFast.sqlite3_bind_int(p, index, i); break;
            case long l: NativeFast.sqlite3_bind_int64(p, index, l); break;
            case string s: NativeFast.BindText(p, index, s); break;
            case double d: NativeFast.sqlite3_bind_double(p, index, d); break;
            case bool b: NativeFast.sqlite3_bind_int(p, index, b ? 1 : 0); break;
            case float f: NativeFast.sqlite3_bind_double(p, index, f); break;
            case decimal dec: NativeFast.sqlite3_bind_double(p, index, (double)dec); break;
            case byte b: NativeFast.sqlite3_bind_int(p, index, b); break;
            case sbyte sb: NativeFast.sqlite3_bind_int(p, index, sb); break;
            case short sh: NativeFast.sqlite3_bind_int(p, index, sh); break;
            case ushort ush: NativeFast.sqlite3_bind_int(p, index, ush); break;
            case uint ui: NativeFast.sqlite3_bind_int64(p, index, ui); break;
            case ulong ul: NativeFast.sqlite3_bind_int64(p, index, (long)ul); break;
            case DateTime dt:
                if (StoreDateTimeAsTicks)
                    NativeFast.sqlite3_bind_int64(p, index, dt.Ticks);
                else
                    BindFormatted(p, index, dt, DateTimeStringFormat);
                break;
            case TimeSpan ts:
                if (StoreTimeSpanAsTicks)
                    NativeFast.sqlite3_bind_int64(p, index, ts.Ticks);
                else
                    BindFormatted(p, index, ts, null);
                break;
            case DateTimeOffset dto: NativeFast.sqlite3_bind_int64(p, index, dto.UtcTicks); break;
            case byte[] bytes: NativeFast.BindBlob(p, index, bytes); break;
            case Guid g:
                {
                    Span<char> chars = stackalloc char[36];
                    g.TryFormat(chars, out var written);
                    NativeFast.BindText(p, index, chars[..written]);
                    break;
                }
            default:
                SQLiteCommand.BindParameter(statement.Handle, index, value, StoreDateTimeAsTicks, DateTimeStringFormat, StoreTimeSpanAsTicks);
                break;
        }
    }

    private static void BindFormatted<T>(IntPtr p, int index, T value, string? format) where T : ISpanFormattable
    {
        Span<char> chars = stackalloc char[128];
        if (value.TryFormat(chars, out var written, format, CultureInfo.InvariantCulture))
            NativeFast.BindText(p, index, chars[..written]);
        else
            NativeFast.BindText(p, index, value.ToString(format, CultureInfo.InvariantCulture));
    }

    // ------------------------------------------------------------------ stepping & errors

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int Step(PreparedStatement statement) =>
        statement.Ptr != IntPtr.Zero ? NativeFast.sqlite3_step(statement.Ptr) : RawApi.sqlite3_step(statement.Handle);

    /// <summary>
    /// True when no transaction is open, neither through this API nor through raw SQL (<c>sqlite3_get_autocommit</c>).
    /// Unknown (no pointer fast path) counts as "maybe open", which selects the always-safe savepoint path.
    /// </summary>
    private bool CanBeginOuterTransaction =>
        !IsInTransaction && _dbPtr != IntPtr.Zero && NativeFast.sqlite3_get_autocommit(_dbPtr) != 0;

    /// <summary>
    /// Whether <see cref="ResetPoolTransaction"/> has work to do: a wrapper or raw-SQL transaction is open.
    /// A cheap check (no I/O), so the pool can return a clean connection without leaving its lock.
    /// </summary>
    internal bool NeedsPoolReset =>
        IsInTransaction
        || (_dbPtr != IntPtr.Zero ? NativeFast.sqlite3_get_autocommit(_dbPtr) : RawApi.sqlite3_get_autocommit(Handle)) == 0;

    /// <summary>Returns a pool lease to autocommit, including transactions started through raw SQL.</summary>
    internal void ResetPoolTransaction()
    {
        ObjectDisposedException.ThrowIf(_disposed || !_open, this);
        if (IsInTransaction)
            Rollback();

        // Raw SQL ("BEGIN") can leave a transaction the wrapper doesn't know about. The direct pointer path is
        // used when available (every release goes through here); the SafeHandle API covers the rest.
        var autocommit = _dbPtr != IntPtr.Zero
            ? NativeFast.sqlite3_get_autocommit(_dbPtr)
            : RawApi.sqlite3_get_autocommit(Handle);
        if (autocommit == 0)
            Execute("rollback");
    }

    internal int Changes() => _dbPtr != IntPtr.Zero ? NativeFast.sqlite3_changes(_dbPtr) : RawApi.sqlite3_changes(Handle);

    internal long LastInsertRowId() => _dbPtr != IntPtr.Zero ? NativeFast.sqlite3_last_insert_rowid(_dbPtr) : RawApi.sqlite3_last_insert_rowid(Handle);

    /// <summary>Builds the exception for a failed <c>sqlite3_step</c>; call before the statement is reset.</summary>
    internal SQLiteException CreateStepException(int result)
    {
        var message = GetErrorMessage(Handle);
        if (result != RawApi.SQLITE_CONSTRAINT)
            return new SQLiteException((Result)result, message);

        var extended = RawApi.sqlite3_extended_errcode(Handle);
        if (extended == RawApi.SQLITE_CONSTRAINT_NOTNULL)
            return NotNullConstraintViolationException.New((Result)RawApi.SQLITE_CONSTRAINT, message);
        if (extended == RawApi.SQLITE_CONSTRAINT_CHECK)
            return new SQLiteException((Result)RawApi.SQLITE_CONSTRAINT, ExtendedResult.ConstraintCheck, message);
        return new SQLiteException((Result)RawApi.SQLITE_CONSTRAINT, (ExtendedResult)extended, message);
    }

    // ------------------------------------------------------------------ execution core

    internal int ExecuteNonQueryCore(string sql, ReadOnlySpan<object?> args, List<SQLiteCommand.Binding>? bindings)
    {
        var statement = AcquireStatement(sql);
        try
        {
            if (bindings != null)
                BindArguments(statement, bindings);
            else
                BindArguments(statement, args);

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

    internal int ExecuteInsertCore(PreparedInsertCommand command, InsertPlan plan, object obj)
    {
        var statement = command.Rent();
        try
        {
            statement.HasBindings = true;
            plan.Bind(obj, statement, this, 0);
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

    /// <summary>Runs a cached statement whose parameters a compiled plan binds from one object.</summary>
    internal int ExecuteBoundNonQuery(string sql, InsertPlan plan, object obj)
    {
        var statement = AcquireStatement(sql);
        try
        {
            statement.HasBindings = true;
            plan.Bind(obj, statement, this, 0);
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

    internal T ExecuteScalarCore<T>(string sql, ReadOnlySpan<object?> args, List<SQLiteCommand.Binding>? bindings)
    {
        var statement = AcquireStatement(sql);
        try
        {
            if (bindings != null)
                BindArguments(statement, bindings);
            else
                BindArguments(statement, args);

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

    /// <summary>Reads column <paramref name="index"/> as <typeparamref name="T"/> without boxing common types.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal T ReadScalar<T>(PreparedStatement statement, int index)
    {
        var p = statement.Ptr;
        if (p != IntPtr.Zero)
        {
            if (typeof(T) == typeof(int) || typeof(T) == typeof(int?))
            {
                var v = NativeFast.sqlite3_column_int(p, index);
                if (v == 0 && NativeFast.sqlite3_column_type(p, index) == RawApi.SQLITE_NULL) return default!;
                return typeof(T) == typeof(int) ? (T)(object)v : (T)(object)(int?)v;
            }
            if (typeof(T) == typeof(long) || typeof(T) == typeof(long?))
            {
                var v = NativeFast.sqlite3_column_int64(p, index);
                if (v == 0 && NativeFast.sqlite3_column_type(p, index) == RawApi.SQLITE_NULL) return default!;
                return typeof(T) == typeof(long) ? (T)(object)v : (T)(object)(long?)v;
            }
            if (typeof(T) == typeof(double) || typeof(T) == typeof(double?))
            {
                var v = NativeFast.sqlite3_column_double(p, index);
                if (v == 0 && NativeFast.sqlite3_column_type(p, index) == RawApi.SQLITE_NULL) return default!;
                return typeof(T) == typeof(double) ? (T)(object)v : (T)(object)(double?)v;
            }
            if (typeof(T) == typeof(bool) || typeof(T) == typeof(bool?))
            {
                var v = NativeFast.sqlite3_column_int(p, index);
                if (v == 0 && NativeFast.sqlite3_column_type(p, index) == RawApi.SQLITE_NULL) return default!;
                return typeof(T) == typeof(bool) ? (T)(object)(v != 0) : (T)(object)(bool?)(v != 0);
            }
            if (typeof(T) == typeof(string))
                return (T)(object)NativeFast.ReadText(p, index)!;
            if (typeof(T) == typeof(Guid))
                return (T)(object)NativeFast.ReadGuid(p, index);
            if (typeof(T) == typeof(DateTime) && StoreDateTimeAsTicks)
            {
                var ticks = NativeFast.sqlite3_column_int64(p, index);
                if (ticks == 0 && NativeFast.sqlite3_column_type(p, index) == RawApi.SQLITE_NULL) return default!;
                return (T)(object)new DateTime(ticks);
            }
            if (typeof(T) == typeof(DateTimeOffset))
            {
                var ticks = NativeFast.sqlite3_column_int64(p, index);
                if (ticks == 0 && NativeFast.sqlite3_column_type(p, index) == RawApi.SQLITE_NULL) return default!;
                return (T)(object)new DateTimeOffset(ticks, TimeSpan.Zero);
            }
            if (typeof(T) == typeof(TimeSpan) && StoreTimeSpanAsTicks)
            {
                var ticks = NativeFast.sqlite3_column_int64(p, index);
                if (ticks == 0 && NativeFast.sqlite3_column_type(p, index) == RawApi.SQLITE_NULL) return default!;
                return (T)(object)new TimeSpan(ticks);
            }
            if (typeof(T) == typeof(byte[]))
                return NativeFast.sqlite3_column_type(p, index) == RawApi.SQLITE_NULL ? default! : (T)(object)NativeFast.ReadBlob(p, index);
        }

        var colType = RawApi.sqlite3_column_type(statement.Handle, index);
        var value = SQLiteCommand.ReadColumn(statement.Handle, index, colType, typeof(T), this);
        return (T?)value ?? default!;
    }

    internal int ExecuteNonQueryInt64(string sql, long arg)
    {
        var statement = AcquireStatement(sql);
        try
        {
            statement.HasBindings = true;
            if (statement.Ptr != IntPtr.Zero)
                NativeFast.sqlite3_bind_int64(statement.Ptr, 1, arg);
            else
                RawApi.sqlite3_bind_int64(statement.Handle, 1, arg);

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

    internal T ExecuteScalarInt64<T>(string sql, long arg)
    {
        var statement = AcquireStatement(sql);
        try
        {
            statement.HasBindings = true;
            if (statement.Ptr != IntPtr.Zero)
                NativeFast.sqlite3_bind_int64(statement.Ptr, 1, arg);
            else
                RawApi.sqlite3_bind_int64(statement.Handle, 1, arg);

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

    internal bool TryQueryFirstByInt64Core<T>(TableMapping mapping, string sql, long pk, out T value)
    {
        var statement = AcquireStatement(sql);
        try
        {
            statement.HasBindings = true;
            if (statement.Ptr != IntPtr.Zero)
                NativeFast.sqlite3_bind_int64(statement.Ptr, 1, pk);
            else
                RawApi.sqlite3_bind_int64(statement.Handle, 1, pk);

            var result = Step(statement);
            if (result == RawApi.SQLITE_ROW)
            {
                value = (T)RowMaterializer.Get(mapping, statement, this).Read(statement, this);
                return true;
            }
            value = default!;
            if (result == RawApi.SQLITE_DONE)
                return false;
            throw CreateStepException(result);
        }
        finally
        {
            ReleaseStatement(statement);
        }
    }

    internal List<T> QueryCore<T>(TableMapping mapping, string sql, ReadOnlySpan<object?> args, List<SQLiteCommand.Binding>? bindings)
    {
        var statement = AcquireStatement(sql);
        try
        {
            if (bindings != null)
                BindArguments(statement, bindings);
            else
                BindArguments(statement, args);

            var result = Step(statement);
            if (result == RawApi.SQLITE_DONE)
                return [];
            if (result != RawApi.SQLITE_ROW)
                throw CreateStepException(result);

            var ptr = statement.Ptr;
            var list = new List<T>(16);
            var materializer = RowMaterializer.Get(mapping, statement, this);
            if (materializer.Compiled is { } compiled && ptr != IntPtr.Zero)
            {
                var handle = statement.Handle;
                list.Add((T)compiled(ptr, handle, this));
                while ((result = NativeFast.sqlite3_step(ptr)) == RawApi.SQLITE_ROW)
                    list.Add((T)compiled(ptr, handle, this));
            }
            else
            {
                list.Add((T)materializer.Read(statement, this));
                while ((result = Step(statement)) == RawApi.SQLITE_ROW)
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

    internal bool TryQueryFirstCore<T>(TableMapping mapping, string sql, ReadOnlySpan<object?> args, out T value)
    {
        var statement = AcquireStatement(sql);
        try
        {
            BindArguments(statement, args);
            var result = Step(statement);
            if (result == RawApi.SQLITE_ROW)
            {
                value = (T)RowMaterializer.Get(mapping, statement, this).Read(statement, this);
                return true;
            }
            value = default!;
            if (result == RawApi.SQLITE_DONE)
                return false;
            throw CreateStepException(result);
        }
        finally
        {
            ReleaseStatement(statement);
        }
    }

    internal List<T> QueryScalarsCore<T>(string sql, ReadOnlySpan<object?> args, List<SQLiteCommand.Binding>? bindings)
    {
        var statement = AcquireStatement(sql);
        try
        {
            if (bindings != null)
                BindArguments(statement, bindings);
            else
                BindArguments(statement, args);

            var columnCount = statement.Ptr != IntPtr.Zero
                ? NativeFast.sqlite3_column_count(statement.Ptr)
                : RawApi.sqlite3_column_count(statement.Handle);
            if (columnCount < 1)
                throw new InvalidOperationException("QueryScalars should return at least one column");

            var result = Step(statement);
            if (result == RawApi.SQLITE_DONE)
                return [];
            if (result != RawApi.SQLITE_ROW)
                throw CreateStepException(result);

            var list = new List<T>(16);
            list.Add(ReadScalar<T>(statement, 0));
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

    /// <summary>Deferred (streaming) query; uses a private statement because enumeration may be abandoned.</summary>
    internal IEnumerable<T> DeferredQueryCore<T>(TableMapping mapping, string sql, object?[] args, List<SQLiteCommand.Binding>? bindings)
    {
        var statement = AcquireStatement(sql, allowCache: false);
        try
        {
            if (bindings != null)
                BindArguments(statement, bindings);
            else
                BindArguments(statement, args);

            int result;
            RowMaterializer? materializer = null;
            while ((result = Step(statement)) == RawApi.SQLITE_ROW)
            {
                materializer ??= RowMaterializer.Get(mapping, statement, this);
                yield return (T)materializer.Read(statement, this);
            }
            if (result != RawApi.SQLITE_DONE)
                throw CreateStepException(result);
        }
        finally
        {
            ReleaseStatement(statement);
        }
    }

    // ------------------------------------------------------------------ SQL text caches for CRUD helpers

    private readonly ConcurrentDictionary<TableMapping, (string Sql, TableMapping.Column[] Columns)> _updateSql = new();
    private readonly ConcurrentDictionary<TableMapping, string> _deleteSql = new();

    private (string Sql, TableMapping.Column[] Columns) GetUpdateSql(TableMapping mapping, TableMapping.Column pk) =>
        _updateSql.GetOrAdd(mapping, static (m, key) =>
        {
            var columns = m.Columns.Where(c => c != key).ToArray();
            if (columns.Length == 0)
                columns = [.. m.Columns];
            var set = string.Join(",", columns.Select(c => $"\"{c.Name}\" = ?"));
            return ($"update \"{m.TableName}\" set {set} where \"{key.Name}\" = ?", columns);
        }, pk);

    private string GetDeleteSql(TableMapping mapping, TableMapping.Column pk) =>
        _deleteSql.GetOrAdd(mapping, static (m, key) => $"delete from \"{m.TableName}\" where \"{key.Name}\" = ?", pk);
}
