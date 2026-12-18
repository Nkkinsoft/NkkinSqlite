// Copyright 2024 Nkkin
// Licensed under the Apache License, Version 2.0

namespace NkkinSqlite.Native;

using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

/// <summary>
/// Internal callback info classes for bridging managed delegates to native function pointers.
/// Uses .NET 11 function pointer calling conventions for zero-overhead callbacks.
/// </summary>
internal abstract class CallbackInfo
{
    private IntPtr _handle;

    protected CallbackInfo() => _handle = GCHandle.ToIntPtr(GCHandle.Alloc(this));

    public IntPtr Handle => _handle;

    public static T FromPtr<T>(IntPtr ptr) where T : CallbackInfo
    {
        var handle = GCHandle.FromIntPtr(ptr);
        return (T)handle.Target!;
    }

    public void Dispose()
    {
        var handle = Interlocked.Exchange(ref _handle, IntPtr.Zero);
        if (handle != IntPtr.Zero)
        {
            var h = GCHandle.FromIntPtr(handle);
            if (h.IsAllocated)
                h.Free();
        }
    }
}

/// <summary>
/// Info for commit hook callback.
/// </summary>
internal sealed class CommitHookInfo : CallbackInfo
{
    private readonly CommitDelegate _callback;
    private readonly object? _userData;

    public CommitHookInfo(CommitDelegate callback, object? userData)
    {
        _callback = callback;
        _userData = userData;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static int BridgeImpl(IntPtr ptr)
    {
        var info = FromPtr<CommitHookInfo>(ptr);
        return info._callback(info._userData);
    }
}

/// <summary>
/// Info for rollback hook callback.
/// </summary>
internal sealed class RollbackHookInfo : CallbackInfo
{
    private readonly RollbackDelegate _callback;
    private readonly object? _userData;

    public RollbackHookInfo(RollbackDelegate callback, object? userData)
    {
        _callback = callback;
        _userData = userData;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static void BridgeImpl(IntPtr ptr)
    {
        var info = FromPtr<RollbackHookInfo>(ptr);
        info._callback(info._userData);
    }
}

/// <summary>
/// Info for update hook callback.
/// </summary>
internal sealed class UpdateHookInfo : CallbackInfo
{
    private readonly UpdateDelegate _callback;
    private readonly object? _userData;

    public UpdateHookInfo(UpdateDelegate callback, object? userData)
    {
        _callback = callback;
        _userData = userData;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static void BridgeImpl(IntPtr ptr, int type, IntPtr dbName, IntPtr tableName, long rowid)
    {
        var info = FromPtr<UpdateHookInfo>(ptr);
        var db = NativeMethods.PtrToStringUtf8OrEmpty(dbName);
        var tbl = NativeMethods.PtrToStringUtf8OrEmpty(tableName);
        info._callback(info._userData, type, db, tbl, rowid);
    }
}

/// <summary>
/// Info for trace hook callback.
/// </summary>
internal sealed class TraceHookInfo : CallbackInfo
{
    private readonly TraceDelegate _callback;
    private readonly object? _userData;

    public TraceHookInfo(TraceDelegate callback, object? userData)
    {
        _callback = callback;
        _userData = userData;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static void BridgeImpl(IntPtr ptr, IntPtr sql)
    {
        var info = FromPtr<TraceHookInfo>(ptr);
        var stmt = NativeMethods.PtrToStringUtf8OrEmpty(sql);
        info._callback(info._userData, stmt);
    }
}

/// <summary>
/// Info for profile hook callback.
/// </summary>
internal sealed class ProfileHookInfo : CallbackInfo
{
    private readonly ProfileDelegate _callback;
    private readonly object? _userData;

    public ProfileHookInfo(ProfileDelegate callback, object? userData)
    {
        _callback = callback;
        _userData = userData;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static void BridgeImpl(IntPtr ptr, IntPtr sql, long elapsed)
    {
        var info = FromPtr<ProfileHookInfo>(ptr);
        var stmt = NativeMethods.PtrToStringUtf8OrEmpty(sql);
        info._callback(info._userData, stmt, elapsed);
    }
}

/// <summary>
/// Info for progress handler callback.
/// </summary>
internal sealed class ProgressHookInfo : CallbackInfo
{
    private readonly ProgressDelegate _callback;
    private readonly object? _userData;

    public ProgressHookInfo(ProgressDelegate callback, object? userData)
    {
        _callback = callback;
        _userData = userData;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static int BridgeImpl(IntPtr ptr)
    {
        var info = FromPtr<ProgressHookInfo>(ptr);
        return info._callback(info._userData);
    }
}

/// <summary>
/// Info for authorizer callback.
/// </summary>
internal sealed class AuthorizerHookInfo : CallbackInfo
{
    private readonly AuthorizerDelegate _callback;
    private readonly object? _userData;

    public AuthorizerHookInfo(AuthorizerDelegate callback, object? userData)
    {
        _callback = callback;
        _userData = userData;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static int BridgeImpl(IntPtr ptr, int actionCode, IntPtr param0, IntPtr param1, IntPtr dbName, IntPtr innerMostTriggerOrView)
    {
        var info = FromPtr<AuthorizerHookInfo>(ptr);
        var p0 = NativeMethods.PtrToStringUtf8OrEmpty(param0);
        var p1 = NativeMethods.PtrToStringUtf8OrEmpty(param1);
        var db = NativeMethods.PtrToStringUtf8OrEmpty(dbName);
        var trig = NativeMethods.PtrToStringUtf8OrEmpty(innerMostTriggerOrView);
        return info._callback(info._userData, actionCode, p0, p1, db, trig);
    }
}

/// <summary>
/// Info for exec callback.
/// </summary>
internal sealed class ExecHookInfo : CallbackInfo
{
    private readonly ExecDelegate _callback;
    private readonly object? _userData;

    public ExecHookInfo(ExecDelegate callback, object? userData)
    {
        _callback = callback;
        _userData = userData;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static int BridgeImpl(IntPtr ptr, int argc, IntPtr argv, IntPtr azColName)
    {
        var info = FromPtr<ExecHookInfo>(ptr);
        unsafe
        {
            var values = new IntPtr[argc];
            var names = new IntPtr[argc];
            var argvPtr = (IntPtr*)argv;
            var namesPtr = (IntPtr*)azColName;
            for (int i = 0; i < argc; i++)
            {
                values[i] = argvPtr[i];
                names[i] = namesPtr[i];
            }
            return info._callback(info._userData, values, names);
        }
    }
}

/// <summary>
/// Info for log callback.
/// </summary>
internal sealed class LogHookInfo : CallbackInfo
{
    private readonly LogDelegate _callback;
    private readonly object? _userData;

    public LogHookInfo(LogDelegate callback, object? userData)
    {
        _callback = callback;
        _userData = userData;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static void BridgeImpl(IntPtr ptr, int errcode, IntPtr msg)
    {
        var info = FromPtr<LogHookInfo>(ptr);
        var message = NativeMethods.PtrToStringUtf8OrEmpty(msg);
        info._callback(info._userData, errcode, message);
    }
}

/// <summary>
/// Info for scalar function callback.
/// </summary>
internal sealed class ScalarFunctionHookInfo : CallbackInfo
{
    private readonly ScalarFunctionDelegate _callback;
    private readonly object? _userData;

    public ScalarFunctionHookInfo(ScalarFunctionDelegate callback, object? userData)
    {
        _callback = callback;
        _userData = userData;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static void BridgeImpl(IntPtr context, int argc, IntPtr argv)
    {
        var info = FromPtr<ScalarFunctionHookInfo>(NativeMethods.sqlite3_user_data(context));
        unsafe
        {
            var args = new Sqlite3Value[argc];
            var argvPtr = (IntPtr*)argv;
            for (int i = 0; i < argc; i++)
            {
                args[i] = (Sqlite3Value)argvPtr[i];
            }
            info._callback((Sqlite3Context)context, info._userData, args);
        }
    }
}

/// <summary>
/// Info for aggregate function callbacks.
/// </summary>
internal sealed class AggregateFunctionHookInfo : CallbackInfo
{
    private readonly AggregateStepDelegate _stepCallback;
    private readonly AggregateFinalDelegate _finalCallback;
    private readonly object? _userData;

    public AggregateFunctionHookInfo(AggregateStepDelegate step, AggregateFinalDelegate final, object? userData)
    {
        _stepCallback = step;
        _finalCallback = final;
        _userData = userData;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static void StepBridgeImpl(IntPtr context, int argc, IntPtr argv)
    {
        var info = FromPtr<AggregateFunctionHookInfo>(NativeMethods.sqlite3_user_data(context));
        unsafe
        {
            var args = new Sqlite3Value[argc];
            var argvPtr = (IntPtr*)argv;
            for (int i = 0; i < argc; i++)
            {
                args[i] = (Sqlite3Value)argvPtr[i];
            }
            info._stepCallback((Sqlite3Context)context, info._userData, args);
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static void FinalBridgeImpl(IntPtr context)
    {
        var info = FromPtr<AggregateFunctionHookInfo>(NativeMethods.sqlite3_user_data(context));
        info._finalCallback((Sqlite3Context)context, info._userData);
    }
}

/// <summary>
/// Info for collation callback.
/// </summary>
internal sealed class CollationHookInfo : CallbackInfo
{
    private readonly CollationDelegate _callback;
    private readonly object? _userData;

    public CollationHookInfo(CollationDelegate callback, object? userData)
    {
        _callback = callback;
        _userData = userData;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    public static int BridgeImpl(IntPtr ptr, int len1, IntPtr pv1, int len2, IntPtr pv2)
    {
        var info = FromPtr<CollationHookInfo>(ptr);
        unsafe
        {
            var s1 = new ReadOnlySpan<byte>(pv1.ToPointer(), len1);
            var s2 = new ReadOnlySpan<byte>(pv2.ToPointer(), len2);
            return info._callback(info._userData, s1, s2);
        }
    }
}