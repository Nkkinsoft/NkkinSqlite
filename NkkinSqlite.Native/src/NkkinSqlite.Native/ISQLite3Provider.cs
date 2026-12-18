// Copyright 2024 Nkkin
// Licensed under the Apache License, Version 2.0

namespace NkkinSqlite.Native;

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

/// <summary>
/// Delegate types for SQLite callbacks.
/// </summary>
public delegate int CollationDelegate(object? userData, ReadOnlySpan<byte> s1, ReadOnlySpan<byte> s2);
public delegate void UpdateDelegate(object? userData, int type, Utf8String database, Utf8String table, long rowid);
public delegate void LogDelegate(object? userData, int errorCode, Utf8String msg);
public delegate int AuthorizerDelegate(object? userData, int actionCode, Utf8String param0, Utf8String param1, Utf8String dbName, Utf8String innerMostTriggerOrView);
public delegate int ExecDelegate(object? userData, IntPtr[] values, IntPtr[] names);
public delegate int CommitDelegate(object? userData);
public delegate void RollbackDelegate(object? userData);
public delegate void TraceDelegate(object? userData, Utf8String statement);
public delegate void ProfileDelegate(object? userData, Utf8String statement, long ns);
public delegate int ProgressDelegate(object? userData);
public delegate void ScalarFunctionDelegate(Sqlite3Context ctx, object? userData, Sqlite3Value[] args);
public delegate void AggregateStepDelegate(Sqlite3Context ctx, object? userData, Sqlite3Value[] args);
public delegate void AggregateFinalDelegate(Sqlite3Context ctx, object? userData);

/// <summary>
/// Interface for SQLite3 provider implementations.
/// Modernized for .NET 11 with Span-based APIs.
/// </summary>
public interface ISQLite3Provider
{
    string GetNativeLibraryName();

    // Connection
    int Open(Utf8String filename, out Sqlite3 db);
    int OpenV2(Utf8String filename, out Sqlite3 db, int flags, Utf8String vfs);
    int CloseV2(Sqlite3 db);
    int Close(Sqlite3 db);

    // Config
    int EnableSharedCache(int enable);
    void Interrupt(Sqlite3 db);

    // VFS
    int VfsDelete(Utf8String vfs, Utf8String pathname, int syncDir);

    // Version & Status
    int Threadsafe();
    Utf8String LibVersion();
    int LibVersionNumber();
    Utf8String SourceId();
    long MemoryUsed();
    long MemoryHighwater(int resetFlag);
    long SoftHeapLimit64(long n);
    long HardHeapLimit64(long n);
    int Status(int op, out int current, out int highwater, int resetFlag);

    // Database status
    int DbReadonly(Sqlite3 db, Utf8String dbName);
    Utf8String DbFilename(Sqlite3 db, Utf8String att);
    Utf8String Errmsg(Sqlite3 db);
    long LastInsertRowid(Sqlite3 db);
    int Changes(Sqlite3 db);
    int TotalChanges(Sqlite3 db);
    int GetAutocommit(Sqlite3 db);
    int BusyTimeout(Sqlite3 db, int ms);
    int ExtendedResultCodes(Sqlite3 db, int onoff);
    int Errcode(Sqlite3 db);
    int ExtendedErrcode(Sqlite3 db);
    Utf8String Errstr(int rc);

    // Statement preparation
    int PrepareV2(Sqlite3 db, ReadOnlySpan<byte> sql, out Sqlite3Stmt stmt, out ReadOnlySpan<byte> remain);
    int PrepareV3(Sqlite3 db, ReadOnlySpan<byte> sql, uint flags, out Sqlite3Stmt stmt, out ReadOnlySpan<byte> remain);

    // Statement execution
    int Step(Sqlite3Stmt stmt);
    int Finalize(Sqlite3Stmt stmt);
    int Reset(Sqlite3Stmt stmt);
    int ClearBindings(Sqlite3Stmt stmt);
    int StmtStatus(Sqlite3Stmt stmt, int op, int resetFlg);
    Utf8String Sql(Sqlite3Stmt stmt);
    Sqlite3 DbHandle(Sqlite3Stmt stmt);
    Sqlite3Stmt NextStmt(Sqlite3 db, Sqlite3Stmt stmt);

    // Parameter binding
    int BindZeroblob(Sqlite3Stmt stmt, int index, int size);
    Utf8String BindParameterName(Sqlite3Stmt stmt, int index);
    int BindBlob(Sqlite3Stmt stmt, int index, ReadOnlySpan<byte> blob);
    int BindDouble(Sqlite3Stmt stmt, int index, double val);
    int BindInt(Sqlite3Stmt stmt, int index, int val);
    int BindInt64(Sqlite3Stmt stmt, int index, long val);
    int BindNull(Sqlite3Stmt stmt, int index);
    int BindText(Sqlite3Stmt stmt, int index, ReadOnlySpan<byte> text);
    int BindText16(Sqlite3Stmt stmt, int index, ReadOnlySpan<char> text);
    int BindText(Sqlite3Stmt stmt, int index, Utf8String text);
    int BindParameterCount(Sqlite3Stmt stmt);
    int BindParameterIndex(Sqlite3Stmt stmt, Utf8String strName);

    // Column access
    Utf8String ColumnDatabaseName(Sqlite3Stmt stmt, int index);
    Utf8String ColumnName(Sqlite3Stmt stmt, int index);
    Utf8String ColumnOriginName(Sqlite3Stmt stmt, int index);
    Utf8String ColumnTableName(Sqlite3Stmt stmt, int index);
    Utf8String ColumnText(Sqlite3Stmt stmt, int index);
    int DataCount(Sqlite3Stmt stmt);
    int ColumnCount(Sqlite3Stmt stmt);
    double ColumnDouble(Sqlite3Stmt stmt, int index);
    int ColumnInt(Sqlite3Stmt stmt, int index);
    long ColumnInt64(Sqlite3Stmt stmt, int index);
    ReadOnlySpan<byte> ColumnBlob(Sqlite3Stmt stmt, int index);
    int ColumnBytes(Sqlite3Stmt stmt, int index);
    int ColumnType(Sqlite3Stmt stmt, int index);
    Utf8String ColumnDecltype(Sqlite3Stmt stmt, int index);

    // Snapshots
    int SnapshotGet(Sqlite3 db, Utf8String schema, out Sqlite3Snapshot snap);
    int SnapshotCmp(Sqlite3Snapshot p1, Sqlite3Snapshot p2);
    int SnapshotOpen(Sqlite3 db, Utf8String schema, Sqlite3Snapshot snap);
    int SnapshotRecover(Sqlite3 db, Utf8String name);
    void SnapshotFree(Sqlite3Snapshot snap);

    // Backup
    Sqlite3Backup BackupInit(Sqlite3 destDb, Utf8String destName, Sqlite3 sourceDb, Utf8String sourceName);
    int BackupStep(Sqlite3Backup backup, int nPage);
    int BackupRemaining(Sqlite3Backup backup);
    int BackupPagecount(Sqlite3Backup backup);
    int BackupFinish(Sqlite3Backup backup);

    // Blob
    int BlobOpen(Sqlite3 db, Utf8String dbName, Utf8String table, Utf8String col, long rowid, int flags, out Sqlite3Blob blob);
    int BlobBytes(Sqlite3Blob blob);
    int BlobRead(Sqlite3Blob blob, Span<byte> buffer, int offset);
    int BlobWrite(Sqlite3Blob blob, ReadOnlySpan<byte> buffer, int offset);
    int BlobReopen(Sqlite3Blob blob, long rowid);
    int BlobClose(Sqlite3Blob blob);

    // Config & Log
    int ConfigLog(LogDelegate func, object? v);
    void Log(int errcode, Utf8String s);

    // Hooks
    void CommitHook(Sqlite3 db, CommitDelegate func, object? v);
    void RollbackHook(Sqlite3 db, RollbackDelegate func, object? v);
    void Trace(Sqlite3 db, TraceDelegate func, object? v);
    void Profile(Sqlite3 db, ProfileDelegate func, object? v);
    void ProgressHandler(Sqlite3 db, int instructions, ProgressDelegate func, object? v);
    void UpdateHook(Sqlite3 db, UpdateDelegate func, object? v);

    // User functions & collations
    int CreateCollation(Sqlite3 db, byte[] name, object? v, CollationDelegate func);
    int CreateFunction(Sqlite3 db, byte[] name, int nArg, int flags, object? v, ScalarFunctionDelegate func);
    int CreateFunction(Sqlite3 db, byte[] name, int nArg, int flags, object? v, AggregateStepDelegate funcStep, AggregateFinalDelegate funcFinal);

    // Database status
    int DbStatus(Sqlite3 db, int op, out int current, out int highest, int resetFlg);

    // Result values
    void ResultBlob(IntPtr context, ReadOnlySpan<byte> val);
    void ResultDouble(IntPtr context, double val);
    void ResultError(IntPtr context, ReadOnlySpan<byte> strErr);
    void ResultError(IntPtr context, Utf8String strErr);
    void ResultInt(IntPtr context, int val);
    void ResultInt64(IntPtr context, long val);
    void ResultNull(IntPtr context);
    void ResultText(IntPtr context, ReadOnlySpan<byte> val);
    void ResultText(IntPtr context, Utf8String val);
    void ResultZeroblob(IntPtr context, int n);
    void ResultErrorToobig(IntPtr context);
    void ResultErrorNomem(IntPtr context);
    void ResultErrorCode(IntPtr context, int code);

    // Value access
    ReadOnlySpan<byte> ValueBlob(IntPtr p);
    int ValueBytes(IntPtr p);
    double ValueDouble(IntPtr p);
    int ValueInt(IntPtr p);
    long ValueInt64(IntPtr p);
    int ValueType(IntPtr p);
    Utf8String ValueText(IntPtr p);

    // Statement properties
    int StmtIsExplain(Sqlite3Stmt stmt);
    int StmtBusy(Sqlite3Stmt stmt);
    int StmtReadonly(Sqlite3Stmt stmt);

    // Exec
    int Exec(Sqlite3 db, Utf8String sql, ExecDelegate callback, object? userData, out IntPtr errMsg);

    // Complete
    int Complete(Utf8String sql);

    // Compile options
    int CompileOptionUsed(Utf8String sql);
    Utf8String CompileOptionGet(int n);

    // WAL
    int WalAutocheckpoint(Sqlite3 db, int n);
    int WalCheckpoint(Sqlite3 db, Utf8String dbName);
    int WalCheckpointV2(Sqlite3 db, Utf8String dbName, int eMode, out int logSize, out int framesCheckPointed);

    // Table metadata
    int TableColumnMetadata(Sqlite3 db, Utf8String dbName, Utf8String tblName, Utf8String colName, out Utf8String dataType, out Utf8String collSeq, out int notNull, out int primaryKey, out int autoInc);

    // Authorizer
    int SetAuthorizer(Sqlite3 db, AuthorizerDelegate authorizer, object? userData);

    // String comparison
    int Stricmp(IntPtr p, IntPtr q);
    int Strnicmp(IntPtr p, IntPtr q, int n);

    // Memory
    IntPtr Malloc(int n);
    IntPtr Malloc64(long n);
    void Free(IntPtr p);

    // Encryption
    int Key(Sqlite3 db, ReadOnlySpan<byte> key);
    int KeyV2(Sqlite3 db, Utf8String dbname, ReadOnlySpan<byte> key);
    int Rekey(Sqlite3 db, ReadOnlySpan<byte> key);
    int RekeyV2(Sqlite3 db, Utf8String dbname, ReadOnlySpan<byte> key);

    // Extensions
    int LoadExtension(Sqlite3 db, Utf8String zFile, Utf8String zProc, out Utf8String pzErrMsg);
    int EnableLoadExtension(Sqlite3 db, int enable);

    // Lifecycle
    int Initialize();
    int Shutdown();

    // Limits
    int Limit(Sqlite3 db, int id, int newVal);

    // Config
    int Config(int op);
    int Config(int op, int val);
    int DbConfig(Sqlite3 db, int op, Utf8String val);
    int DbConfig(Sqlite3 db, int op, int val, out int result);
    int DbConfig(Sqlite3 db, int op, IntPtr ptr, int int0, int int1);

    // Win32
    int Win32SetDirectory(int typ, Utf8String path);

    // Keywords
    int KeywordCount();
    int KeywordName(int i, out string name);

    // Serialization
    IntPtr Serialize(Sqlite3 db, Utf8String schema, out long size, int flags);
    int Deserialize(Sqlite3 db, Utf8String schema, IntPtr data, long szDb, long szBuf, int flags);
}