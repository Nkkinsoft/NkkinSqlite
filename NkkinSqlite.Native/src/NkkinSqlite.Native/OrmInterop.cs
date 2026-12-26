using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

[assembly: InternalsVisibleTo("NkkinSqlite.RawProvider")]

namespace NkkinSqlite.Native;

/// <summary>Owns a native SQLite connection.</summary>
public sealed class DatabaseHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    internal DatabaseHandle(IntPtr pointer) : base(ownsHandle: true) => SetHandle(pointer);

    protected override bool ReleaseHandle() => NativeMethods.sqlite3_close_v2(handle) == 0;
}

/// <summary>Owns a native SQLite prepared statement.</summary>
public sealed class StatementHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    internal StatementHandle(IntPtr pointer) : base(ownsHandle: true) => SetHandle(pointer);

    protected override bool ReleaseHandle()
    {
        // SQLite destroys the statement even if it reports a previous execution error.
        NativeMethods.sqlite3_finalize(handle);
        return true;
    }
}

internal sealed class BackupHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    internal BackupHandle(IntPtr pointer) : base(ownsHandle: true) => SetHandle(pointer);

    protected override bool ReleaseHandle()
    {
        NativeMethods.sqlite3_backup_finish(handle);
        return true;
    }
}

/// <summary>Adapts native calls and handle ownership for the shared ORM implementation.</summary>
internal static unsafe class OrmInterop
{
    public const int SQLITE_OK = 0;
    public const int SQLITE_ERROR = 1;
    public const int SQLITE_BUSY = 5;
    public const int SQLITE_LOCKED = 6;
    public const int SQLITE_CONSTRAINT = 19;
    public const int SQLITE_CONSTRAINT_CHECK = SQLITE_CONSTRAINT | (1 << 8);
    public const int SQLITE_CONSTRAINT_NOTNULL = SQLITE_CONSTRAINT | (5 << 8);
    public const int SQLITE_ROW = 100;
    public const int SQLITE_DONE = 101;
    public const int SQLITE_INTEGER = 1;
    public const int SQLITE_FLOAT = 2;
    public const int SQLITE_TEXT = 3;
    public const int SQLITE_BLOB = 4;
    public const int SQLITE_NULL = 5;

    private static readonly IntPtr Transient = new(-1);
    private static byte s_emptyUtf8Byte;

    public static int sqlite3_libversion_number() => NativeMethods.sqlite3_libversion_number();

    /// <summary>Address of SQLite's static version string; identifies the loaded native module.</summary>
    public static byte* sqlite3_libversion_ptr() => (byte*)NativeMethods.sqlite3_libversion();

    public static int sqlite3_open(string path, out DatabaseHandle db)
    {
        var result = NativeMethods.sqlite3_open(path, out var pointer);
        db = new DatabaseHandle(pointer);
        return result;
    }

    public static int sqlite3_open_v2(string path, out DatabaseHandle db, int flags, string? vfs)
    {
        var result = NativeMethods.sqlite3_open_v2(path, out var pointer, flags, vfs);
        db = new DatabaseHandle(pointer);
        return result;
    }

    public static int sqlite3_get_autocommit(DatabaseHandle db)
    {
        using var lease = new HandleLease(db);
        return NativeMethods.sqlite3_get_autocommit(lease.Pointer);
    }

    public static int sqlite3_close_v2(DatabaseHandle db)
    {
        db.Dispose();
        return SQLITE_OK;
    }

    public static void sqlite3_close(DatabaseHandle db) => db.Dispose();

    public static void sqlite3_finalize(StatementHandle statement) => statement.Dispose();

    public static void sqlite3_backup_finish(BackupHandle backup) => backup.Dispose();

    [SkipLocalsInit]
    public static int sqlite3_prepare_v2(DatabaseHandle db, string sql, out StatementHandle stmt)
    {
        using var lease = new HandleLease(db);
        var byteCount = Encoding.UTF8.GetByteCount(sql);
        Span<byte> buffer = byteCount < 512 ? stackalloc byte[512] : new byte[byteCount + 1];
        Encoding.UTF8.GetBytes(sql, buffer);
        buffer[byteCount] = 0;
        var result = NativeMethods.sqlite3_prepare_v2(lease.Pointer, buffer[..(byteCount + 1)], byteCount + 1, out var pointer, out _);
        stmt = pointer == IntPtr.Zero ? null! : new StatementHandle(pointer);
        return result;
    }

    [SkipLocalsInit]
    public static int sqlite3_prepare_v3(DatabaseHandle db, string sql, uint flags, out StatementHandle stmt)
    {
        using var lease = new HandleLease(db);
        var byteCount = Encoding.UTF8.GetByteCount(sql);
        Span<byte> buffer = byteCount < 512 ? stackalloc byte[512] : new byte[byteCount + 1];
        Encoding.UTF8.GetBytes(sql, buffer);
        buffer[byteCount] = 0;
        var result = NativeMethods.sqlite3_prepare_v3(lease.Pointer, buffer[..(byteCount + 1)], byteCount + 1, flags, out var pointer, out _);
        stmt = pointer == IntPtr.Zero ? null! : new StatementHandle(pointer);
        return result;
    }

    [SkipLocalsInit]
    public static int sqlite3_bind_text(StatementHandle stmt, int index, string text)
    {
        using var lease = new HandleLease(stmt);
        if (text.Length == 0)
        {
            fixed (byte* emptyPtr = &s_emptyUtf8Byte)
                return NativeMethods.sqlite3_bind_text(lease.Pointer, index, emptyPtr, 0, IntPtr.Zero);
        }

        var max = Encoding.UTF8.GetMaxByteCount(text.Length);
        byte[]? rented = null;
        Span<byte> buffer = max <= 512 ? stackalloc byte[512] : (rented = System.Buffers.ArrayPool<byte>.Shared.Rent(max));
        try
        {
            var length = Encoding.UTF8.GetBytes(text, buffer);
            fixed (byte* pointer = buffer)
                return NativeMethods.sqlite3_bind_text(lease.Pointer, index, pointer, length, Transient);
        }
        finally
        {
            if (rented != null)
                System.Buffers.ArrayPool<byte>.Shared.Return(rented);
        }
    }

    public static int sqlite3_bind_blob(StatementHandle stmt, int index, ReadOnlySpan<byte> value)
    {
        using var lease = new HandleLease(stmt);
        fixed (byte* emptyPtr = &s_emptyUtf8Byte)
        fixed (byte* pointer = value)
            return NativeMethods.sqlite3_bind_blob(lease.Pointer, index, value.IsEmpty ? emptyPtr : pointer, value.Length, Transient);
    }

    [SkipLocalsInit]
    public static int sqlite3_bind_parameter_index(StatementHandle stmt, string name)
    {
        using var lease = new HandleLease(stmt);
        return NativeMethods.sqlite3_bind_parameter_index_utf8(lease.Pointer, name);
    }

    public static Utf8String sqlite3_column_text(StatementHandle stmt, int index)
    {
        using var lease = new HandleLease(stmt);
        var pointer = NativeMethods.sqlite3_column_text(lease.Pointer, index);
        var count = NativeMethods.sqlite3_column_bytes(lease.Pointer, index);
        return Utf8String.FromPtrLen((byte*)pointer, count);
    }

    public static Utf8String sqlite3_column_name(StatementHandle stmt, int index)
    {
        using var lease = new HandleLease(stmt);
        return Utf8String.FromPtr((byte*)NativeMethods.sqlite3_column_name(lease.Pointer, index));
    }

    public static ReadOnlySpan<byte> sqlite3_column_blob(StatementHandle stmt, int index)
    {
        using var lease = new HandleLease(stmt);
        var pointer = NativeMethods.sqlite3_column_blob(lease.Pointer, index);
        var count = NativeMethods.sqlite3_column_bytes(lease.Pointer, index);
        return new ReadOnlySpan<byte>((void*)pointer, count);
    }

    public static Utf8String sqlite3_errmsg(DatabaseHandle db)
    {
        using var lease = new HandleLease(db);
        return Utf8String.FromPtr((byte*)NativeMethods.sqlite3_errmsg(lease.Pointer));
    }

    public static string? utf8_to_string(this Utf8String text) => text.ToStringOrNull();

    public static BackupHandle sqlite3_backup_init(DatabaseHandle destination, string destinationName, DatabaseHandle source, string sourceName)
    {
        using var destinationLease = new HandleLease(destination);
        using var sourceLease = new HandleLease(source);
        return new BackupHandle(NativeMethods.sqlite3_backup_init_utf8(destinationLease.Pointer, destinationName, sourceLease.Pointer, sourceName));
    }

    public static int sqlite3_complete(string sql) => NativeMethods.sqlite3_complete_utf8(sql);

    public static int sqlite3_busy_timeout(DatabaseHandle db, int milliseconds)
    {
        using var lease = new HandleLease(db);
        return NativeMethods.sqlite3_busy_timeout(lease.Pointer, milliseconds);
    }

    public static int sqlite3_changes(DatabaseHandle db)
    {
        using var lease = new HandleLease(db);
        return NativeMethods.sqlite3_changes(lease.Pointer);
    }

    public static int sqlite3_errcode(DatabaseHandle db)
    {
        using var lease = new HandleLease(db);
        return NativeMethods.sqlite3_errcode(lease.Pointer);
    }

    public static int sqlite3_extended_errcode(DatabaseHandle db)
    {
        using var lease = new HandleLease(db);
        return NativeMethods.sqlite3_extended_errcode(lease.Pointer);
    }

    public static long sqlite3_last_insert_rowid(DatabaseHandle db)
    {
        using var lease = new HandleLease(db);
        return NativeMethods.sqlite3_last_insert_rowid(lease.Pointer);
    }

    public static int sqlite3_enable_load_extension(DatabaseHandle db, int enabled)
    {
        using var lease = new HandleLease(db);
        return NativeMethods.sqlite3_enable_load_extension(lease.Pointer, enabled);
    }

    public static int sqlite3_step(StatementHandle stmt)
    {
        using var lease = new HandleLease(stmt);
        return NativeMethods.sqlite3_step(lease.Pointer);
    }

    public static int sqlite3_reset(StatementHandle stmt)
    {
        using var lease = new HandleLease(stmt);
        return NativeMethods.sqlite3_reset(lease.Pointer);
    }

    public static int sqlite3_clear_bindings(StatementHandle stmt)
    {
        using var lease = new HandleLease(stmt);
        return NativeMethods.sqlite3_clear_bindings(lease.Pointer);
    }

    public static int sqlite3_bind_int(StatementHandle stmt, int index, int value)
    {
        using var lease = new HandleLease(stmt);
        return NativeMethods.sqlite3_bind_int(lease.Pointer, index, value);
    }

    public static int sqlite3_bind_int64(StatementHandle stmt, int index, long value)
    {
        using var lease = new HandleLease(stmt);
        return NativeMethods.sqlite3_bind_int64(lease.Pointer, index, value);
    }

    public static int sqlite3_bind_double(StatementHandle stmt, int index, double value)
    {
        using var lease = new HandleLease(stmt);
        return NativeMethods.sqlite3_bind_double(lease.Pointer, index, value);
    }

    public static int sqlite3_bind_null(StatementHandle stmt, int index)
    {
        using var lease = new HandleLease(stmt);
        return NativeMethods.sqlite3_bind_null(lease.Pointer, index);
    }

    public static int sqlite3_column_count(StatementHandle stmt)
    {
        using var lease = new HandleLease(stmt);
        return NativeMethods.sqlite3_column_count(lease.Pointer);
    }

    public static int sqlite3_bind_parameter_count(StatementHandle stmt)
    {
        using var lease = new HandleLease(stmt);
        return NativeMethods.sqlite3_bind_parameter_count(lease.Pointer);
    }

    public static int sqlite3_column_bytes(StatementHandle stmt, int index)
    {
        using var lease = new HandleLease(stmt);
        return NativeMethods.sqlite3_column_bytes(lease.Pointer, index);
    }

    public static int sqlite3_column_type(StatementHandle stmt, int index)
    {
        using var lease = new HandleLease(stmt);
        return NativeMethods.sqlite3_column_type(lease.Pointer, index);
    }

    public static int sqlite3_column_int(StatementHandle stmt, int index)
    {
        using var lease = new HandleLease(stmt);
        return NativeMethods.sqlite3_column_int(lease.Pointer, index);
    }

    public static long sqlite3_column_int64(StatementHandle stmt, int index)
    {
        using var lease = new HandleLease(stmt);
        return NativeMethods.sqlite3_column_int64(lease.Pointer, index);
    }

    public static double sqlite3_column_double(StatementHandle stmt, int index)
    {
        using var lease = new HandleLease(stmt);
        return NativeMethods.sqlite3_column_double(lease.Pointer, index);
    }

    public static int sqlite3_backup_step(BackupHandle backup, int pages)
    {
        using var lease = new HandleLease(backup);
        return NativeMethods.sqlite3_backup_step(lease.Pointer, pages);
    }

    public static int sqlite3_backup_remaining(BackupHandle backup)
    {
        using var lease = new HandleLease(backup);
        return NativeMethods.sqlite3_backup_remaining(lease.Pointer);
    }

    private readonly ref struct HandleLease
    {
        private readonly SafeHandle _handle;

        public HandleLease(SafeHandle handle)
        {
            _handle = handle;
            var added = false;
            handle.DangerousAddRef(ref added);
            Pointer = handle.DangerousGetHandle();
        }

        public IntPtr Pointer { get; }

        public void Dispose() => _handle.DangerousRelease();
    }
}
