// Copyright 2024 Nkkin
// Licensed under the Apache License, Version 2.0

namespace NkkinSqlite.Native;

using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

/// <summary>
/// P/Invoke declarations for SQLite C API.
/// Uses function pointers for better AOT compatibility and performance.
/// Targets .NET 11 with modern interop patterns.
/// </summary>
internal static unsafe partial class NativeMethods
{
    [LibraryImport(DllName, EntryPoint = "sqlite3_bind_parameter_index", StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_bind_parameter_index_utf8(IntPtr statement, string name);

    [LibraryImport(DllName, EntryPoint = "sqlite3_backup_init", StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial IntPtr sqlite3_backup_init_utf8(IntPtr destination, string destinationName, IntPtr source, string sourceName);

    [LibraryImport(DllName, EntryPoint = "sqlite3_complete", StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_complete_utf8(string sql);
    // Calling convention for SQLite (cdecl on all platforms)
    private const string DllName = "e_sqlite3";

    // ========================================================================
    // Core Connection Management
    // ========================================================================

    [LibraryImport(DllName, EntryPoint = "sqlite3_open", StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_open(string filename, out IntPtr db);

    [LibraryImport(DllName, EntryPoint = "sqlite3_open_v2", StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_open_v2(string filename, out IntPtr db, int flags, string? vfs);

    [LibraryImport(DllName, EntryPoint = "sqlite3_close_v2")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_close_v2(IntPtr db);

    [LibraryImport(DllName, EntryPoint = "sqlite3_close")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_close(IntPtr db);

    // ========================================================================
    // Statement Preparation & Execution
    // ========================================================================

    [LibraryImport(DllName, EntryPoint = "sqlite3_prepare_v3")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_prepare_v3(
        IntPtr db,
        ReadOnlySpan<byte> sql,
        int nBytes,
        uint flags,
        out IntPtr stmt,
        out IntPtr tail);

    [LibraryImport(DllName, EntryPoint = "sqlite3_prepare_v2")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_prepare_v2(
        IntPtr db,
        ReadOnlySpan<byte> sql,
        int nBytes,
        out IntPtr stmt,
        out IntPtr tail);

    [LibraryImport(DllName, EntryPoint = "sqlite3_step")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_step(IntPtr stmt);

    [LibraryImport(DllName, EntryPoint = "sqlite3_finalize")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_finalize(IntPtr stmt);

    [LibraryImport(DllName, EntryPoint = "sqlite3_reset")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_reset(IntPtr stmt);

    [LibraryImport(DllName, EntryPoint = "sqlite3_clear_bindings")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_clear_bindings(IntPtr stmt);

    [LibraryImport(DllName, EntryPoint = "sqlite3_stmt_status")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    [SuppressGCTransition] // trivial accessor: no blocking, no callbacks
    public static partial int sqlite3_stmt_status(IntPtr stmt, int op, int resetFlg);

    // ========================================================================
    // Parameter Binding - Optimized with function pointers where possible
    // ========================================================================

    [LibraryImport(DllName, EntryPoint = "sqlite3_bind_int")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    [SuppressGCTransition] // trivial accessor: no blocking, no callbacks
    public static partial int sqlite3_bind_int(IntPtr stmt, int index, int val);

    [LibraryImport(DllName, EntryPoint = "sqlite3_bind_int64")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    [SuppressGCTransition] // trivial accessor: no blocking, no callbacks
    public static partial int sqlite3_bind_int64(IntPtr stmt, int index, long val);

    [LibraryImport(DllName, EntryPoint = "sqlite3_bind_double")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    [SuppressGCTransition] // trivial accessor: no blocking, no callbacks
    public static partial int sqlite3_bind_double(IntPtr stmt, int index, double val);

    [LibraryImport(DllName, EntryPoint = "sqlite3_bind_null")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    [SuppressGCTransition] // trivial accessor: no blocking, no callbacks
    public static partial int sqlite3_bind_null(IntPtr stmt, int index);

    [LibraryImport(DllName, EntryPoint = "sqlite3_bind_text")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_bind_text(IntPtr stmt, int index, byte* val, int nLen, IntPtr pvReserved);

    [LibraryImport(DllName, EntryPoint = "sqlite3_bind_text16")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_bind_text16(IntPtr stmt, int index, char* val, int nLen, IntPtr pvReserved);

    [LibraryImport(DllName, EntryPoint = "sqlite3_bind_blob")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_bind_blob(IntPtr stmt, int index, byte* val, int nSize, IntPtr pvReserved);

    [LibraryImport(DllName, EntryPoint = "sqlite3_bind_zeroblob")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_bind_zeroblob(IntPtr stmt, int index, int size);

    [LibraryImport(DllName, EntryPoint = "sqlite3_bind_parameter_count")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    [SuppressGCTransition] // trivial accessor: no blocking, no callbacks
    public static partial int sqlite3_bind_parameter_count(IntPtr stmt);

    [LibraryImport(DllName, EntryPoint = "sqlite3_bind_parameter_index")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_bind_parameter_index(IntPtr stmt, byte* strName);

    [LibraryImport(DllName, EntryPoint = "sqlite3_bind_parameter_name")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial IntPtr sqlite3_bind_parameter_name(IntPtr stmt, int index);

    // ========================================================================
    // Column Access - Direct pointer access for zero-copy
    // ========================================================================

    [LibraryImport(DllName, EntryPoint = "sqlite3_column_int")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    [SuppressGCTransition] // trivial accessor: no blocking, no callbacks
    public static partial int sqlite3_column_int(IntPtr stmt, int index);

    [LibraryImport(DllName, EntryPoint = "sqlite3_column_int64")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    [SuppressGCTransition] // trivial accessor: no blocking, no callbacks
    public static partial long sqlite3_column_int64(IntPtr stmt, int index);

    [LibraryImport(DllName, EntryPoint = "sqlite3_column_double")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    [SuppressGCTransition] // trivial accessor: no blocking, no callbacks
    public static partial double sqlite3_column_double(IntPtr stmt, int index);

    [LibraryImport(DllName, EntryPoint = "sqlite3_column_text")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial IntPtr sqlite3_column_text(IntPtr stmt, int index);

    [LibraryImport(DllName, EntryPoint = "sqlite3_column_blob")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial IntPtr sqlite3_column_blob(IntPtr stmt, int index);

    [LibraryImport(DllName, EntryPoint = "sqlite3_column_bytes")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_column_bytes(IntPtr stmt, int index);

    [LibraryImport(DllName, EntryPoint = "sqlite3_column_type")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    [SuppressGCTransition] // trivial accessor: no blocking, no callbacks
    public static partial int sqlite3_column_type(IntPtr stmt, int index);

    [LibraryImport(DllName, EntryPoint = "sqlite3_column_count")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    [SuppressGCTransition] // trivial accessor: no blocking, no callbacks
    public static partial int sqlite3_column_count(IntPtr stmt);

    [LibraryImport(DllName, EntryPoint = "sqlite3_data_count")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    [SuppressGCTransition] // trivial accessor: no blocking, no callbacks
    public static partial int sqlite3_data_count(IntPtr stmt);

    [LibraryImport(DllName, EntryPoint = "sqlite3_column_name")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial IntPtr sqlite3_column_name(IntPtr stmt, int index);

    [LibraryImport(DllName, EntryPoint = "sqlite3_column_decltype")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial IntPtr sqlite3_column_decltype(IntPtr stmt, int index);

    [LibraryImport(DllName, EntryPoint = "sqlite3_column_origin_name")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial IntPtr sqlite3_column_origin_name(IntPtr stmt, int index);

    [LibraryImport(DllName, EntryPoint = "sqlite3_column_table_name")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial IntPtr sqlite3_column_table_name(IntPtr stmt, int index);

    [LibraryImport(DllName, EntryPoint = "sqlite3_column_database_name")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial IntPtr sqlite3_column_database_name(IntPtr stmt, int index);

    // ========================================================================
    // Result Values (for user-defined functions)
    // ========================================================================

    [LibraryImport(DllName, EntryPoint = "sqlite3_result_int")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    [SuppressGCTransition]
    public static partial void sqlite3_result_int(IntPtr ctx, int val);

    [LibraryImport(DllName, EntryPoint = "sqlite3_result_int64")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    [SuppressGCTransition]
    public static partial void sqlite3_result_int64(IntPtr ctx, long val);

    [LibraryImport(DllName, EntryPoint = "sqlite3_result_double")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    [SuppressGCTransition]
    public static partial void sqlite3_result_double(IntPtr ctx, double val);

    [LibraryImport(DllName, EntryPoint = "sqlite3_result_null")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    [SuppressGCTransition]
    public static partial void sqlite3_result_null(IntPtr ctx);

    [LibraryImport(DllName, EntryPoint = "sqlite3_result_text")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial void sqlite3_result_text(IntPtr ctx, byte* val, int nLen, IntPtr pvReserved);

    [LibraryImport(DllName, EntryPoint = "sqlite3_result_blob")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial void sqlite3_result_blob(IntPtr ctx, IntPtr val, int nSize, IntPtr pvReserved);

    [LibraryImport(DllName, EntryPoint = "sqlite3_result_zeroblob")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial void sqlite3_result_zeroblob(IntPtr ctx, int n);

    [LibraryImport(DllName, EntryPoint = "sqlite3_result_error")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial void sqlite3_result_error(IntPtr ctx, byte* strErr, int nLen);

    [LibraryImport(DllName, EntryPoint = "sqlite3_result_error_code")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial void sqlite3_result_error_code(IntPtr ctx, int code);

    [LibraryImport(DllName, EntryPoint = "sqlite3_result_error_toobig")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial void sqlite3_result_error_toobig(IntPtr ctx);

    [LibraryImport(DllName, EntryPoint = "sqlite3_result_error_nomem")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial void sqlite3_result_error_nomem(IntPtr ctx);

    // ========================================================================
    // Value Access (for user-defined functions)
    // ========================================================================

    [LibraryImport(DllName, EntryPoint = "sqlite3_value_int")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    [SuppressGCTransition]
    public static partial int sqlite3_value_int(IntPtr p);

    [LibraryImport(DllName, EntryPoint = "sqlite3_value_int64")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    [SuppressGCTransition]
    public static partial long sqlite3_value_int64(IntPtr p);

    [LibraryImport(DllName, EntryPoint = "sqlite3_value_double")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    [SuppressGCTransition]
    public static partial double sqlite3_value_double(IntPtr p);

    [LibraryImport(DllName, EntryPoint = "sqlite3_value_text")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial IntPtr sqlite3_value_text(IntPtr p);

    [LibraryImport(DllName, EntryPoint = "sqlite3_value_blob")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial IntPtr sqlite3_value_blob(IntPtr p);

    [LibraryImport(DllName, EntryPoint = "sqlite3_value_bytes")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_value_bytes(IntPtr p);

    [LibraryImport(DllName, EntryPoint = "sqlite3_value_type")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_value_type(IntPtr p);

    [LibraryImport(DllName, EntryPoint = "sqlite3_user_data")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial IntPtr sqlite3_user_data(IntPtr context);

    [LibraryImport(DllName, EntryPoint = "sqlite3_aggregate_context")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial IntPtr sqlite3_aggregate_context(IntPtr context, int nBytes);

    [LibraryImport(DllName, EntryPoint = "sqlite3_aggregate_count")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_aggregate_count(IntPtr context);

    // ========================================================================
    // Database Status & Metadata
    // ========================================================================

    [LibraryImport(DllName, EntryPoint = "sqlite3_db_status")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_db_status(IntPtr db, int op, out int current, out int highest, int resetFlg);

    [LibraryImport(DllName, EntryPoint = "sqlite3_extended_result_codes")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_extended_result_codes(IntPtr db, int onoff);

    [LibraryImport(DllName, EntryPoint = "sqlite3_errcode")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_errcode(IntPtr db);

    [LibraryImport(DllName, EntryPoint = "sqlite3_extended_errcode")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_extended_errcode(IntPtr db);

    [LibraryImport(DllName, EntryPoint = "sqlite3_errstr")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial IntPtr sqlite3_errstr(int rc);

    [LibraryImport(DllName, EntryPoint = "sqlite3_errmsg")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial IntPtr sqlite3_errmsg(IntPtr db);

    [LibraryImport(DllName, EntryPoint = "sqlite3_last_insert_rowid")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    [SuppressGCTransition] // trivial accessor: no blocking, no callbacks
    public static partial long sqlite3_last_insert_rowid(IntPtr db);

    [LibraryImport(DllName, EntryPoint = "sqlite3_changes")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    [SuppressGCTransition] // trivial accessor: no blocking, no callbacks
    public static partial int sqlite3_changes(IntPtr db);

    [LibraryImport(DllName, EntryPoint = "sqlite3_total_changes")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    [SuppressGCTransition] // trivial accessor: no blocking, no callbacks
    public static partial int sqlite3_total_changes(IntPtr db);

    [LibraryImport(DllName, EntryPoint = "sqlite3_get_autocommit")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_get_autocommit(IntPtr db);

    [LibraryImport(DllName, EntryPoint = "sqlite3_busy_timeout")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_busy_timeout(IntPtr db, int ms);

    [LibraryImport(DllName, EntryPoint = "sqlite3_db_readonly")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_db_readonly(IntPtr db, byte* dbName);

    [LibraryImport(DllName, EntryPoint = "sqlite3_db_filename")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial IntPtr sqlite3_db_filename(IntPtr db, byte* att);

    [LibraryImport(DllName, EntryPoint = "sqlite3_table_column_metadata")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_table_column_metadata(
        IntPtr db, byte* dbName, byte* tblName, byte* colName,
        out IntPtr dataType, out IntPtr collSeq, out int notNull, out int primaryKey, out int autoInc);

    // ========================================================================
    // Transaction & Hooks
    // ========================================================================

    [LibraryImport(DllName, EntryPoint = "sqlite3_commit_hook")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial IntPtr sqlite3_commit_hook(IntPtr db, IntPtr func, IntPtr pvUser);

    [LibraryImport(DllName, EntryPoint = "sqlite3_rollback_hook")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial IntPtr sqlite3_rollback_hook(IntPtr db, IntPtr func, IntPtr pvUser);

    [LibraryImport(DllName, EntryPoint = "sqlite3_update_hook")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial IntPtr sqlite3_update_hook(IntPtr db, IntPtr func, IntPtr pvUser);

    [LibraryImport(DllName, EntryPoint = "sqlite3_trace_v2")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_trace_v2(IntPtr db, uint mask, IntPtr func, IntPtr pvUser);

    [LibraryImport(DllName, EntryPoint = "sqlite3_profile")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial IntPtr sqlite3_profile(IntPtr db, IntPtr func, IntPtr pvUser);

    [LibraryImport(DllName, EntryPoint = "sqlite3_progress_handler")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial void sqlite3_progress_handler(IntPtr db, int instructions, IntPtr func, IntPtr pvUser);

    // ========================================================================
    // User Functions & Collations
    // ========================================================================

    [LibraryImport(DllName, EntryPoint = "sqlite3_create_function_v2")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_create_function_v2(
        IntPtr db, byte* name, int nArgs, int nType, IntPtr pvUser,
        IntPtr func, IntPtr fstep, IntPtr ffinal, IntPtr fdestroy);

    [LibraryImport(DllName, EntryPoint = "sqlite3_create_collation")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_create_collation(IntPtr db, byte* name, int nType, IntPtr pvUser, IntPtr func);

    // ========================================================================
    // Blob API
    // ========================================================================

    [LibraryImport(DllName, EntryPoint = "sqlite3_blob_open")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_blob_open(
        IntPtr db, byte* dbName, byte* table, byte* col, long rowid, int flags, out IntPtr blob);

    [LibraryImport(DllName, EntryPoint = "sqlite3_blob_bytes")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_blob_bytes(IntPtr blob);

    [LibraryImport(DllName, EntryPoint = "sqlite3_blob_read")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_blob_read(IntPtr blob, byte* b, int n, int offset);

    [LibraryImport(DllName, EntryPoint = "sqlite3_blob_write")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_blob_write(IntPtr blob, byte* b, int n, int offset);

    [LibraryImport(DllName, EntryPoint = "sqlite3_blob_reopen")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_blob_reopen(IntPtr blob, long rowid);

    [LibraryImport(DllName, EntryPoint = "sqlite3_blob_close")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_blob_close(IntPtr blob);

    // ========================================================================
    // Backup API
    // ========================================================================

    [LibraryImport(DllName, EntryPoint = "sqlite3_backup_init")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial IntPtr sqlite3_backup_init(IntPtr destDb, byte* destName, IntPtr sourceDb, byte* sourceName);

    [LibraryImport(DllName, EntryPoint = "sqlite3_backup_step")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_backup_step(IntPtr backup, int nPage);

    [LibraryImport(DllName, EntryPoint = "sqlite3_backup_remaining")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_backup_remaining(IntPtr backup);

    [LibraryImport(DllName, EntryPoint = "sqlite3_backup_pagecount")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_backup_pagecount(IntPtr backup);

    [LibraryImport(DllName, EntryPoint = "sqlite3_backup_finish")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_backup_finish(IntPtr backup);

    // ========================================================================
    // WAL & Checkpoint
    // ========================================================================

    [LibraryImport(DllName, EntryPoint = "sqlite3_wal_autocheckpoint")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_wal_autocheckpoint(IntPtr db, int n);

    [LibraryImport(DllName, EntryPoint = "sqlite3_wal_checkpoint_v2")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_wal_checkpoint_v2(IntPtr db, byte* dbName, int eMode, out int logSize, out int framesCheckPointed);

    // ========================================================================
    // Serialization
    // ========================================================================

    [LibraryImport(DllName, EntryPoint = "sqlite3_serialize")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial IntPtr sqlite3_serialize(IntPtr db, byte* schema, out long size, int flags);

    [LibraryImport(DllName, EntryPoint = "sqlite3_deserialize")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_deserialize(IntPtr db, byte* schema, IntPtr data, long szDb, long szBuf, int flags);

    // ========================================================================
    // Config & Limits
    // ========================================================================

    [LibraryImport(DllName, EntryPoint = "sqlite3_config")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_config_none(int op);

    [LibraryImport(DllName, EntryPoint = "sqlite3_config")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_config_int(int op, int val);

    [LibraryImport(DllName, EntryPoint = "sqlite3_db_config")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_db_config_charptr(IntPtr db, int op, byte* val);

    [LibraryImport(DllName, EntryPoint = "sqlite3_db_config")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_db_config_int_outint(IntPtr db, int op, int val, out int result);

    [LibraryImport(DllName, EntryPoint = "sqlite3_db_config")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_db_config_intptr_int_int(IntPtr db, int op, IntPtr ptr, int int0, int int1);

    [LibraryImport(DllName, EntryPoint = "sqlite3_limit")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_limit(IntPtr db, int id, int newVal);

    [LibraryImport(DllName, EntryPoint = "sqlite3_enable_load_extension")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_enable_load_extension(IntPtr db, int onoff);

    [LibraryImport(DllName, EntryPoint = "sqlite3_load_extension")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_load_extension(IntPtr db, byte* zFile, byte* zProc, out IntPtr pzErrMsg);

    [LibraryImport(DllName, EntryPoint = "sqlite3_initialize")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_initialize();

    [LibraryImport(DllName, EntryPoint = "sqlite3_shutdown")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_shutdown();

    [LibraryImport(DllName, EntryPoint = "sqlite3_threadsafe")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_threadsafe();

    [LibraryImport(DllName, EntryPoint = "sqlite3_libversion_number")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    [SuppressGCTransition] // trivial accessor: no blocking, no callbacks
    public static partial int sqlite3_libversion_number();

    [LibraryImport(DllName, EntryPoint = "sqlite3_libversion")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    [SuppressGCTransition] // trivial accessor: no blocking, no callbacks
    public static partial IntPtr sqlite3_libversion();

    [LibraryImport(DllName, EntryPoint = "sqlite3_sourceid")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial IntPtr sqlite3_sourceid();

    [LibraryImport(DllName, EntryPoint = "sqlite3_memory_used")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial long sqlite3_memory_used();

    [LibraryImport(DllName, EntryPoint = "sqlite3_memory_highwater")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial long sqlite3_memory_highwater(int resetFlag);

    [LibraryImport(DllName, EntryPoint = "sqlite3_soft_heap_limit64")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial long sqlite3_soft_heap_limit64(long n);

    [LibraryImport(DllName, EntryPoint = "sqlite3_hard_heap_limit64")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial long sqlite3_hard_heap_limit64(long n);

    [LibraryImport(DllName, EntryPoint = "sqlite3_status")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_status(int op, out int current, out int highwater, int resetFlag);

    [LibraryImport(DllName, EntryPoint = "sqlite3_key")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_key(IntPtr db, byte* key, int keylen);

    [LibraryImport(DllName, EntryPoint = "sqlite3_key_v2")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_key_v2(IntPtr db, byte* dbname, byte* key, int keylen);

    [LibraryImport(DllName, EntryPoint = "sqlite3_rekey")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_rekey(IntPtr db, byte* key, int keylen);

    [LibraryImport(DllName, EntryPoint = "sqlite3_rekey_v2")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_rekey_v2(IntPtr db, byte* dbname, byte* key, int keylen);

    [LibraryImport(DllName, EntryPoint = "sqlite3_complete")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_complete(byte* sql);

    [LibraryImport(DllName, EntryPoint = "sqlite3_compileoption_used")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_compileoption_used(byte* sql);

    [LibraryImport(DllName, EntryPoint = "sqlite3_compileoption_get")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial IntPtr sqlite3_compileoption_get(int n);

    [LibraryImport(DllName, EntryPoint = "sqlite3_vfs_find")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial IntPtr sqlite3_vfs_find(byte* vfs);

    [LibraryImport(DllName, EntryPoint = "sqlite3_set_authorizer")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_set_authorizer(IntPtr db, IntPtr cb, IntPtr pvUser);

    [LibraryImport(DllName, EntryPoint = "sqlite3_keyword_count")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_keyword_count();

    [LibraryImport(DllName, EntryPoint = "sqlite3_keyword_name")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_keyword_name(int i, out IntPtr name, out int length);

    [LibraryImport(DllName, EntryPoint = "sqlite3_log")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial void sqlite3_log(int errcode, byte* fmt);

    [LibraryImport(DllName, EntryPoint = "sqlite3_file_control")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_file_control(IntPtr db, byte* zDbName, int op, IntPtr pArg);

    // ========================================================================
    // Snapshot API
    // ========================================================================

    [LibraryImport(DllName, EntryPoint = "sqlite3_snapshot_get")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_snapshot_get(IntPtr db, byte* schema, out IntPtr snap);

    [LibraryImport(DllName, EntryPoint = "sqlite3_snapshot_open")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_snapshot_open(IntPtr db, byte* schema, IntPtr snap);

    [LibraryImport(DllName, EntryPoint = "sqlite3_snapshot_recover")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_snapshot_recover(IntPtr db, byte* name);

    [LibraryImport(DllName, EntryPoint = "sqlite3_snapshot_cmp")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_snapshot_cmp(IntPtr p1, IntPtr p2);

    [LibraryImport(DllName, EntryPoint = "sqlite3_snapshot_free")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial void sqlite3_snapshot_free(IntPtr snap);

    // ========================================================================
    // Memory Management
    // ========================================================================

    [LibraryImport(DllName, EntryPoint = "sqlite3_malloc")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial IntPtr sqlite3_malloc(int n);

    [LibraryImport(DllName, EntryPoint = "sqlite3_malloc64")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial IntPtr sqlite3_malloc64(long n);

    [LibraryImport(DllName, EntryPoint = "sqlite3_realloc")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial IntPtr sqlite3_realloc(IntPtr p, int n);

    [LibraryImport(DllName, EntryPoint = "sqlite3_free")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial void sqlite3_free(IntPtr p);

    // ========================================================================
    // String Comparison
    // ========================================================================

    [LibraryImport(DllName, EntryPoint = "sqlite3_stricmp")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_stricmp(IntPtr p, IntPtr q);

    [LibraryImport(DllName, EntryPoint = "sqlite3_strnicmp")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_strnicmp(IntPtr p, IntPtr q, int n);

    // ========================================================================
    // Exec
    // ========================================================================

    [LibraryImport(DllName, EntryPoint = "sqlite3_exec")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial int sqlite3_exec(IntPtr db, byte* sql, IntPtr callback, IntPtr pvParam, out IntPtr errMsg);

    // ========================================================================
    // SQL text
    // ========================================================================

    [LibraryImport(DllName, EntryPoint = "sqlite3_sql")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static partial IntPtr sqlite3_sql(IntPtr stmt);

    // ========================================================================
    // Helper methods for safe pointer handling
    // ========================================================================

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static unsafe string? PtrToStringUtf8(IntPtr ptr)
    {
        if (ptr == IntPtr.Zero)
            return null;
        return Marshal.PtrToStringUTF8(ptr);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static unsafe string PtrToStringUtf8OrEmpty(IntPtr ptr)
    {
        if (ptr == IntPtr.Zero)
            return string.Empty;
        return Marshal.PtrToStringUTF8(ptr) ?? string.Empty;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static unsafe ReadOnlySpan<byte> PtrToSpan(IntPtr ptr, int length)
    {
        if (ptr == IntPtr.Zero || length <= 0)
            return ReadOnlySpan<byte>.Empty;
        return new ReadOnlySpan<byte>(ptr.ToPointer(), length);
    }
}