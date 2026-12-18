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

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace NkkinSqlite;

// Entry points for incremental blob I/O, connection status and application-defined functions. Same rules as the
// rest of NativeFast: callers check IsAvailable (or a non-zero connection pointer) first.
internal static unsafe partial class NativeFast
{
    internal const int SQLITE_UTF8 = 1;
    internal const int SQLITE_DETERMINISTIC = 0x000000800;
    internal const int SQLITE_INNOCUOUS = 0x000200000;

    // ------------------------------------------------------------------ incremental blob I/O

    [LibraryImport(Lib, EntryPoint = "sqlite3_blob_open")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int sqlite3_blob_open(IntPtr db, byte* database, byte* table, byte* column, long rowid, int flags, out IntPtr blob);

    [LibraryImport(Lib, EntryPoint = "sqlite3_blob_reopen")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int sqlite3_blob_reopen(IntPtr blob, long rowid);

    [LibraryImport(Lib, EntryPoint = "sqlite3_blob_bytes")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [SuppressGCTransition]
    internal static partial int sqlite3_blob_bytes(IntPtr blob);

    [LibraryImport(Lib, EntryPoint = "sqlite3_blob_read")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int sqlite3_blob_read(IntPtr blob, byte* buffer, int count, int offset);

    [LibraryImport(Lib, EntryPoint = "sqlite3_blob_write")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int sqlite3_blob_write(IntPtr blob, byte* buffer, int count, int offset);

    [LibraryImport(Lib, EntryPoint = "sqlite3_blob_close")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int sqlite3_blob_close(IntPtr blob);

    [LibraryImport(Lib, EntryPoint = "sqlite3_errmsg")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial byte* sqlite3_errmsg(IntPtr db);

    // ------------------------------------------------------------------ status

    [LibraryImport(Lib, EntryPoint = "sqlite3_db_status")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int sqlite3_db_status(IntPtr db, int op, out int current, out int highwater, int reset);

    // ------------------------------------------------------------------ application-defined functions

    [LibraryImport(Lib, EntryPoint = "sqlite3_create_function_v2")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int sqlite3_create_function_v2(
        IntPtr db, byte* name, int argCount, int flags, IntPtr userData,
        delegate* unmanaged[Cdecl]<IntPtr, int, IntPtr*, void> func, IntPtr step, IntPtr final, IntPtr destroy);

    [LibraryImport(Lib, EntryPoint = "sqlite3_value_blob")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [SuppressGCTransition]
    internal static partial byte* sqlite3_value_blob(IntPtr value);

    [LibraryImport(Lib, EntryPoint = "sqlite3_value_bytes")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [SuppressGCTransition]
    internal static partial int sqlite3_value_bytes(IntPtr value);

    [LibraryImport(Lib, EntryPoint = "sqlite3_value_type")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [SuppressGCTransition]
    internal static partial int sqlite3_value_type(IntPtr value);

    [LibraryImport(Lib, EntryPoint = "sqlite3_result_double")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [SuppressGCTransition]
    internal static partial void sqlite3_result_double(IntPtr context, double value);

    [LibraryImport(Lib, EntryPoint = "sqlite3_result_null")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [SuppressGCTransition]
    internal static partial void sqlite3_result_null(IntPtr context);

    [LibraryImport(Lib, EntryPoint = "sqlite3_result_error")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void sqlite3_result_error(IntPtr context, byte* message, int length);

    /// <summary>Last error message of a connection.</summary>
    internal static string ErrorMessage(IntPtr db)
    {
        var message = sqlite3_errmsg(db);
        return message == null ? "unknown error" : Marshal.PtrToStringUTF8((IntPtr)message) ?? "unknown error";
    }

    /// <summary>Sets an ASCII error message as a function's result.</summary>
    internal static void ResultError(IntPtr context, ReadOnlySpan<byte> utf8Message)
    {
        fixed (byte* p = utf8Message)
            sqlite3_result_error(context, p, utf8Message.Length);
    }
}
