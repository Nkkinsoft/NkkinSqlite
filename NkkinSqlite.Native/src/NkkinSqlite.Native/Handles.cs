// Copyright 2024 Nkkin
// Licensed under the Apache License, Version 2.0

namespace NkkinSqlite.Native;

using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

/// <summary>
/// Opaque handle for SQLite database connection.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public readonly partial struct Sqlite3
{
    private readonly IntPtr _handle;

    private Sqlite3(IntPtr handle) => _handle = handle;

    public static Sqlite3 Null => default;

    public IntPtr Handle => _handle;

    public bool IsNull => _handle == IntPtr.Zero;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static implicit operator IntPtr(Sqlite3 db) => db._handle;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static explicit operator Sqlite3(IntPtr handle) => new(handle);

    public override string ToString() => IsNull ? "sqlite3:NULL" : $"sqlite3:0x{_handle.ToInt64():X}";
}

/// <summary>
/// Opaque handle for SQLite prepared statement.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public readonly partial struct Sqlite3Stmt
{
    private readonly IntPtr _handle;

    private Sqlite3Stmt(IntPtr handle) => _handle = handle;

    public static Sqlite3Stmt Null => default;

    public IntPtr Handle => _handle;

    public bool IsNull => _handle == IntPtr.Zero;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static implicit operator IntPtr(Sqlite3Stmt stmt) => stmt._handle;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static explicit operator Sqlite3Stmt(IntPtr handle) => new(handle);

    public override string ToString() => IsNull ? "sqlite3_stmt:NULL" : $"sqlite3_stmt:0x{_handle.ToInt64():X}";
}

/// <summary>
/// Opaque handle for SQLite blob.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public readonly partial struct Sqlite3Blob
{
    private readonly IntPtr _handle;

    private Sqlite3Blob(IntPtr handle) => _handle = handle;

    public static Sqlite3Blob Null => default;

    public IntPtr Handle => _handle;

    public bool IsNull => _handle == IntPtr.Zero;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static implicit operator IntPtr(Sqlite3Blob blob) => blob._handle;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static explicit operator Sqlite3Blob(IntPtr handle) => new(handle);

    public override string ToString() => IsNull ? "sqlite3_blob:NULL" : $"sqlite3_blob:0x{_handle.ToInt64():X}";
}

/// <summary>
/// Opaque handle for SQLite backup.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public readonly partial struct Sqlite3Backup
{
    private readonly IntPtr _handle;

    private Sqlite3Backup(IntPtr handle) => _handle = handle;

    public static Sqlite3Backup Null => default;

    public IntPtr Handle => _handle;

    public bool IsNull => _handle == IntPtr.Zero;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static implicit operator IntPtr(Sqlite3Backup backup) => backup._handle;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static explicit operator Sqlite3Backup(IntPtr handle) => new(handle);

    public override string ToString() => IsNull ? "sqlite3_backup:NULL" : $"sqlite3_backup:0x{_handle.ToInt64():X}";
}

/// <summary>
/// Opaque handle for SQLite snapshot.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public readonly partial struct Sqlite3Snapshot
{
    private readonly IntPtr _handle;

    private Sqlite3Snapshot(IntPtr handle) => _handle = handle;

    public static Sqlite3Snapshot Null => default;

    public IntPtr Handle => _handle;

    public bool IsNull => _handle == IntPtr.Zero;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static implicit operator IntPtr(Sqlite3Snapshot snap) => snap._handle;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static explicit operator Sqlite3Snapshot(IntPtr handle) => new(handle);

    public override string ToString() => IsNull ? "sqlite3_snapshot:NULL" : $"sqlite3_snapshot:0x{_handle.ToInt64():X}";
}

/// <summary>
/// Opaque handle for SQLite context (used in user-defined functions).
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public readonly partial struct Sqlite3Context
{
    private readonly IntPtr _handle;

    private Sqlite3Context(IntPtr handle) => _handle = handle;

    public static Sqlite3Context Null => default;

    public IntPtr Handle => _handle;

    public bool IsNull => _handle == IntPtr.Zero;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static implicit operator IntPtr(Sqlite3Context ctx) => ctx._handle;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static explicit operator Sqlite3Context(IntPtr handle) => new(handle);

    public override string ToString() => IsNull ? "sqlite3_context:NULL" : $"sqlite3_context:0x{_handle.ToInt64():X}";
}

/// <summary>
/// Opaque handle for SQLite value (used in user-defined functions).
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public readonly partial struct Sqlite3Value
{
    private readonly IntPtr _handle;

    private Sqlite3Value(IntPtr handle) => _handle = handle;

    public static Sqlite3Value Null => default;

    public IntPtr Handle => _handle;

    public bool IsNull => _handle == IntPtr.Zero;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static implicit operator IntPtr(Sqlite3Value value) => value._handle;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static explicit operator Sqlite3Value(IntPtr handle) => new(handle);

    public override string ToString() => IsNull ? "sqlite3_value:NULL" : $"sqlite3_value:0x{_handle.ToInt64():X}";
}

/// <summary>
/// Hook handle for managing native callback lifetimes.
/// </summary>
public sealed class HookHandle : IDisposable
{
    private readonly GCHandle _handle;
    private bool _disposed;

    private HookHandle(object target)
    {
        _handle = GCHandle.Alloc(target, GCHandleType.Normal);
    }

    public static HookHandle Create(object target) => new(target);

    public IntPtr GetIntPtr() => GCHandle.ToIntPtr(_handle);

    public T GetTarget<T>() where T : class => _handle.Target as T ?? throw new InvalidOperationException("Hook handle target is not of expected type");

    public void Dispose()
    {
        if (!_disposed)
        {
            _handle.Free();
            _disposed = true;
        }
    }
}