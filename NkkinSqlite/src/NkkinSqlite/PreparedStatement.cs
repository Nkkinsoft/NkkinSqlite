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

namespace NkkinSqlite;

/// <summary>
/// A prepared statement owned by a connection, optionally kept in the connection's statement cache.
/// </summary>
/// <remarks>
/// While alive the SafeHandle is ref-counted once (instead of once per native call), and <see cref="Ptr"/> holds
/// the raw native pointer used by <see cref="NativeFast"/>. <see cref="Ptr"/> is <see cref="IntPtr.Zero"/> when the
/// pointer fast path is unavailable; callers must then use the SafeHandle-based API.
/// </remarks>
internal sealed class PreparedStatement
{
    internal readonly sqlite3_stmt Handle;
    internal readonly IntPtr Ptr;
    internal readonly string Sql;
    internal readonly bool Cached;

    /// <summary>Set while a caller is executing the statement; a busy cached statement is never handed out twice.</summary>
    internal bool InUse;

    /// <summary>Set when the owning cache let go of the statement while it was busy; finalize on release.</summary>
    internal volatile bool Detached;

    private int _exclusiveInUse;

    /// <summary>True once parameters have been bound (so release must clear them).</summary>
    internal bool HasBindings;

    /// <summary>LRU clock value of the last acquisition.</summary>
    internal long LastUsed;

    // Last row materializer used with this statement, valid while the statement has not been re-prepared.
    internal TableMapping? PlanMapping;
    internal RowMaterializer? Plan;
    internal int PlanReprepareCount;

    private bool _refAdded;
    private bool _finalized;

    internal PreparedStatement(sqlite3_stmt handle, string sql, bool cached)
    {
        Handle = handle;
        Sql = sql;
        Cached = cached;
        if (NativeFast.IsAvailable)
        {
            handle.DangerousAddRef(ref _refAdded);
            Ptr = handle.DangerousGetHandle();
        }
    }

    /// <summary>Re-wraps a freshly prepared statement, taking over its handle reference.</summary>
    internal PreparedStatement(sqlite3_stmt handle, string sql, bool cached, PreparedStatement alreadyReferenced)
    {
        Handle = handle;
        Sql = sql;
        Cached = cached;
        Ptr = alreadyReferenced.Ptr;
        _refAdded = alreadyReferenced._refAdded;
        alreadyReferenced._refAdded = false;
        alreadyReferenced._finalized = true; // ownership transferred
    }

    /// <summary>Gets the SQLite re-prepare counter (schema changes invalidate cached result layouts).</summary>
    internal int ReprepareCount => Ptr != IntPtr.Zero
        ? NativeFast.sqlite3_stmt_status(Ptr, NativeFast.SQLITE_STMTSTATUS_REPREPARE, 0)
        : -1;

    internal bool IsInUse => InUse || Volatile.Read(ref _exclusiveInUse) != 0;

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    internal bool TryAcquireExclusive() => Interlocked.CompareExchange(ref _exclusiveInUse, 1, 0) == 0;

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    internal void ReleaseExclusive() => Volatile.Write(ref _exclusiveInUse, 0);

    /// <summary>Resets the statement so it no longer holds a read transaction and clears bound values.</summary>
    internal void Reset(bool clearBindings = true)
    {
        if (Ptr != IntPtr.Zero)
        {
            NativeFast.sqlite3_reset(Ptr);
            if (clearBindings && HasBindings)
                NativeFast.sqlite3_clear_bindings(Ptr);
        }
        else
        {
            RawApi.sqlite3_reset(Handle);
            if (clearBindings && HasBindings)
                RawApi.sqlite3_clear_bindings(Handle);
        }
        HasBindings = false;
    }

    /// <summary>Finalizes the native statement.</summary>
    internal void FinalizeStatement()
    {
        if (_finalized)
            return;
        _finalized = true;
        if (_refAdded)
        {
            _refAdded = false;
            Handle.DangerousRelease();
        }
        RawApi.sqlite3_finalize(Handle);
    }
}
