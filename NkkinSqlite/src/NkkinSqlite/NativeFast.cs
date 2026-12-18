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

using System.Buffers.Text;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace NkkinSqlite;

/// <summary>
/// Pointer-based, allocation-free calls into the e_sqlite3 native library used on the ORM hot path.
/// </summary>
/// <remarks>
/// <para>
/// The public interop layers (SQLitePCLRaw and NkkinSoft.Sqlite.Raw) take a SafeHandle on every call, which costs
/// two interlocked ref-count operations plus a full GC transition per column read. The ORM instead pins each
/// statement once (<see cref="SafeHandle.DangerousAddRef"/>) for as long as it is in use and calls these
/// entry points with the raw pointer.
/// </para>
/// <para>
/// Entry points marked <see cref="SuppressGCTransitionAttribute"/> are short, non-blocking accessors that never
/// call back into managed code (column/bind of fixed-size values, change counters), which is the documented
/// contract for that attribute.
/// </para>
/// <para>
/// The fast path is only enabled when this library resolves to the very same native module the interop layer
/// uses (verified by comparing the address of the static <c>sqlite3_libversion()</c> string). Otherwise every
/// caller falls back to the regular SafeHandle-based API.
/// </para>
/// </remarks>
internal static unsafe partial class NativeFast
{
    private const string Lib = "e_sqlite3";

    /// <summary>SQLITE_TRANSIENT: SQLite makes its own copy of bound text/blob data.</summary>
    internal static IntPtr Transient => new(-1);

    internal const int SQLITE_PREPARE_PERSISTENT = 0x01;
    internal const int SQLITE_STMTSTATUS_REPREPARE = 5;

    // 0 = not probed yet, 1 = available, 2 = unavailable. Probed lazily (never from a type initializer) because the
    // SQLitePCLRaw provider must be initialized before its API can be called.
    private static int s_state;

    /// <summary>Gets whether pointer-based native calls are available and safe for this process.</summary>
    internal static bool IsAvailable
    {
        get
        {
            var state = Volatile.Read(ref s_state);
            if (state == 0)
            {
                state = Probe() ? 1 : 2;
                Volatile.Write(ref s_state, state);
            }
            return state == 1;
        }
    }

    private static bool Probe()
    {
        try
        {
            if (AppContext.TryGetSwitch("NkkinSqlite.DisableNativeFastPath", out var disabled) && disabled)
                return false;

            var ours = sqlite3_libversion();
            if (ours == IntPtr.Zero)
                return false;

            // Same module <=> the static version string lives at the same address.
#if NKKINSOFT_RAW
            var theirs = (IntPtr)RawApi.sqlite3_libversion_ptr();
#else
            var version = RawApi.sqlite3_libversion();
            IntPtr theirs;
            fixed (byte* p = &version.GetPinnableReference())
                theirs = (IntPtr)p;
#endif
            return ours == theirs;
        }
        catch (Exception)
        {
            // Library not resolvable under that name (static linking, custom provider, ...): use the safe path.
            return false;
        }
    }

    // ------------------------------------------------------------------ module identity

    [LibraryImport(Lib, EntryPoint = "sqlite3_libversion")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial IntPtr sqlite3_libversion();

    // ------------------------------------------------------------------ statement lifecycle (may block: no suppression)

    [LibraryImport(Lib, EntryPoint = "sqlite3_step")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int sqlite3_step(IntPtr stmt);

    [LibraryImport(Lib, EntryPoint = "sqlite3_reset")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int sqlite3_reset(IntPtr stmt);

    [LibraryImport(Lib, EntryPoint = "sqlite3_clear_bindings")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int sqlite3_clear_bindings(IntPtr stmt);

    [LibraryImport(Lib, EntryPoint = "sqlite3_bind_text")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int sqlite3_bind_text(IntPtr stmt, int index, byte* value, int length, IntPtr destructor);

    [LibraryImport(Lib, EntryPoint = "sqlite3_bind_blob")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int sqlite3_bind_blob(IntPtr stmt, int index, byte* value, int length, IntPtr destructor);

    [LibraryImport(Lib, EntryPoint = "sqlite3_bind_parameter_index")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int sqlite3_bind_parameter_index(IntPtr stmt, byte* name);

    // Text accessors can trigger a type conversion (and therefore an allocation inside SQLite); keep the transition.
    [LibraryImport(Lib, EntryPoint = "sqlite3_column_text")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial byte* sqlite3_column_text(IntPtr stmt, int index);

    [LibraryImport(Lib, EntryPoint = "sqlite3_column_blob")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial byte* sqlite3_column_blob(IntPtr stmt, int index);

    [LibraryImport(Lib, EntryPoint = "sqlite3_column_bytes")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int sqlite3_column_bytes(IntPtr stmt, int index);

    // Safe only immediately after sqlite3_column_text / sqlite3_column_blob (conversion already completed).
    [LibraryImport(Lib, EntryPoint = "sqlite3_column_bytes")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [SuppressGCTransition]
    internal static partial int sqlite3_column_bytes_cached(IntPtr stmt, int index);

    [LibraryImport(Lib, EntryPoint = "sqlite3_column_name")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial byte* sqlite3_column_name(IntPtr stmt, int index);

    // ------------------------------------------------------------------ trivial accessors (GC transition suppressed)

    [LibraryImport(Lib, EntryPoint = "sqlite3_column_type")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [SuppressGCTransition]
    internal static partial int sqlite3_column_type(IntPtr stmt, int index);

    [LibraryImport(Lib, EntryPoint = "sqlite3_column_count")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [SuppressGCTransition]
    internal static partial int sqlite3_column_count(IntPtr stmt);

    [LibraryImport(Lib, EntryPoint = "sqlite3_column_int")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [SuppressGCTransition]
    internal static partial int sqlite3_column_int(IntPtr stmt, int index);

    [LibraryImport(Lib, EntryPoint = "sqlite3_column_int64")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [SuppressGCTransition]
    internal static partial long sqlite3_column_int64(IntPtr stmt, int index);

    [LibraryImport(Lib, EntryPoint = "sqlite3_column_double")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [SuppressGCTransition]
    internal static partial double sqlite3_column_double(IntPtr stmt, int index);

    [LibraryImport(Lib, EntryPoint = "sqlite3_bind_int")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [SuppressGCTransition]
    internal static partial int sqlite3_bind_int(IntPtr stmt, int index, int value);

    [LibraryImport(Lib, EntryPoint = "sqlite3_bind_int64")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [SuppressGCTransition]
    internal static partial int sqlite3_bind_int64(IntPtr stmt, int index, long value);

    [LibraryImport(Lib, EntryPoint = "sqlite3_bind_double")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [SuppressGCTransition]
    internal static partial int sqlite3_bind_double(IntPtr stmt, int index, double value);

    [LibraryImport(Lib, EntryPoint = "sqlite3_bind_null")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [SuppressGCTransition]
    internal static partial int sqlite3_bind_null(IntPtr stmt, int index);

    [LibraryImport(Lib, EntryPoint = "sqlite3_bind_parameter_count")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [SuppressGCTransition]
    internal static partial int sqlite3_bind_parameter_count(IntPtr stmt);

    [LibraryImport(Lib, EntryPoint = "sqlite3_stmt_status")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [SuppressGCTransition]
    internal static partial int sqlite3_stmt_status(IntPtr stmt, int op, int reset);

    [LibraryImport(Lib, EntryPoint = "sqlite3_changes")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [SuppressGCTransition]
    internal static partial int sqlite3_changes(IntPtr db);

    [LibraryImport(Lib, EntryPoint = "sqlite3_stmt_readonly")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [SuppressGCTransition]
    internal static partial int sqlite3_stmt_readonly(IntPtr stmt);

    [LibraryImport(Lib, EntryPoint = "sqlite3_get_autocommit")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [SuppressGCTransition]
    internal static partial int sqlite3_get_autocommit(IntPtr db);

    [LibraryImport(Lib, EntryPoint = "sqlite3_last_insert_rowid")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [SuppressGCTransition]
    internal static partial long sqlite3_last_insert_rowid(IntPtr db);

    // ------------------------------------------------------------------ managed helpers

    /// <summary>Reads a TEXT column, returning <c>null</c> for SQL NULL.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static string? ReadText(IntPtr stmt, int index)
    {
        var p = sqlite3_column_text(stmt, index);
        if (p == null)
            return null;
        var length = sqlite3_column_bytes_cached(stmt, index);
        return length == 0 ? string.Empty : Encoding.UTF8.GetString(p, length);
    }

    /// <summary>Reads a Guid directly from UTF-8 column bytes without allocating a string in the common format.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Guid ReadGuid(IntPtr stmt, int index)
    {
        var p = sqlite3_column_text(stmt, index);
        if (p == null)
            return default;
        var length = sqlite3_column_bytes_cached(stmt, index);
        var span = new ReadOnlySpan<byte>(p, length);
        if (Utf8Parser.TryParse(span, out Guid guid, out var consumed) && consumed == length)
            return guid;
        return Guid.Parse(Encoding.UTF8.GetString(p, length));
    }

    /// <summary>Reads a TEXT column as a non-null string (SQL NULL → empty string).</summary>
    internal static string ReadTextOrEmpty(IntPtr stmt, int index) => ReadText(stmt, index) ?? string.Empty;

    /// <summary>Reads a BLOB column as a new byte array (zero-length → empty array).</summary>
    internal static byte[] ReadBlob(IntPtr stmt, int index)
    {
        var p = sqlite3_column_blob(stmt, index);
        var length = sqlite3_column_bytes_cached(stmt, index);
        if (p == null || length == 0)
            return [];
        return new ReadOnlySpan<byte>(p, length).ToArray();
    }

    /// <summary>Reads a column name as a managed string.</summary>
    internal static string ReadColumnName(IntPtr stmt, int index)
    {
        var p = sqlite3_column_name(stmt, index);
        return p == null ? string.Empty : Marshal.PtrToStringUTF8((IntPtr)p) ?? string.Empty;
    }

    private static byte s_emptyUtf8Byte;

    /// <summary>Binds UTF-16 text by transcoding to UTF-8 on the stack when small (no heap allocation).</summary>
    /// <remarks>
    /// <see cref="SkipLocalsInitAttribute"/>: the buffer is fully overwritten by the transcoder, and zero-filling 512
    /// bytes per bound string was a measurable share of bulk-insert time.
    /// </remarks>
    [SkipLocalsInit]
    internal static int BindText(IntPtr stmt, int index, ReadOnlySpan<char> text)
    {
        if (text.IsEmpty)
        {
            fixed (byte* emptyPtr = &s_emptyUtf8Byte)
                return sqlite3_bind_text(stmt, index, emptyPtr, 0, IntPtr.Zero);
        }

        var max = Encoding.UTF8.GetMaxByteCount(text.Length);
        byte[]? rented = null;
        Span<byte> buffer = max <= 512 ? stackalloc byte[512] : (rented = System.Buffers.ArrayPool<byte>.Shared.Rent(max));
        try
        {
            var length = Encoding.UTF8.GetBytes(text, buffer);
            fixed (byte* p = buffer)
                return sqlite3_bind_text(stmt, index, p, length, Transient); // p is never null, even for ""
        }
        finally
        {
            if (rented != null)
                System.Buffers.ArrayPool<byte>.Shared.Return(rented);
        }
    }

    /// <summary>Binds a BLOB (SQLite copies the data).</summary>
    internal static int BindBlob(IntPtr stmt, int index, ReadOnlySpan<byte> value)
    {
        byte empty = 0;
        fixed (byte* p = value)
            return sqlite3_bind_blob(stmt, index, value.IsEmpty ? &empty : p, value.Length, Transient);
    }

    /// <summary>Resolves a named parameter index without allocating.</summary>
    [SkipLocalsInit]
    internal static int BindParameterIndex(IntPtr stmt, string name)
    {
        var max = Encoding.UTF8.GetMaxByteCount(name.Length) + 1;
        Span<byte> buffer = max <= 256 ? stackalloc byte[256] : new byte[max];
        var length = Encoding.UTF8.GetBytes(name, buffer);
        buffer[length] = 0;
        fixed (byte* p = buffer)
            return sqlite3_bind_parameter_index(stmt, p);
    }
}
