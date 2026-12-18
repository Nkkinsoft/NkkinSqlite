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

using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace NkkinSqlite;

/// <summary>
/// Provides fast column setters using compiled delegates to avoid reflection overhead.
/// </summary>
internal static class FastColumnSetter
{
    private static readonly ConcurrentDictionary<(Type, TableMapping.Column), Delegate> _setterCache = new();

    /// <summary>
    /// Gets a fast setter delegate for the given column and object type.
    /// </summary>
    /// <typeparam name="T">The object type.</typeparam>
    /// <param name="connection">The database connection (for settings).</param>
    /// <param name="column">The column mapping.</param>
    /// <returns>A fast setter delegate, or null if not available.</returns>
    public static Action<object, sqlite3_stmt, int>? GetFastSetter<T>(
        SQLiteConnection connection,
        TableMapping.Column column) where T : new()
    {
        var key = (typeof(T), column);

        if (_setterCache.TryGetValue(key, out var cached))
            return (Action<object, sqlite3_stmt, int>?)cached;

        var setter = CreateFastSetter<T>(connection, column);
        if (setter != null)
            _setterCache.TryAdd(key, setter);
        return setter;
    }

    /// <summary>
    /// Creates a fast setter delegate for a column.
    /// </summary>
    private static Action<object, sqlite3_stmt, int>? CreateFastSetter<T>(
        SQLiteConnection connection,
        TableMapping.Column column) where T : new()
    {
        var clrType = column.ColumnType;
        var typeInfo = clrType.GetTypeInfo();

        // Handle nullable types
        if (typeInfo.IsGenericType && typeInfo.GetGenericTypeDefinition() == typeof(Nullable<>))
        {
            clrType = typeInfo.GenericTypeArguments[0];
            typeInfo = clrType.GetTypeInfo();
        }

        // Enums not supported for fast path (complex due to StoreAsText)
        if (typeInfo.IsEnum)
            return null;

        var setMethod = column.PropertyInfo?.GetSetMethod(true);
        if (setMethod == null)
            return null;

        // Create the appropriate setter based on the CLR type using if-else to avoid switch expression type inference issues
        if (clrType == typeof(string))
        {
            return CreateSetter<T, string>(column, GetColumnText);
        }
        else if (clrType == typeof(int))
        {
            return CreateNullableSetter<T, int>(column, (stmt, i) => (int)RawApi.sqlite3_column_int(stmt, i));
        }
        else if (clrType == typeof(long))
        {
            return CreateNullableSetter<T, long>(column, (stmt, i) => RawApi.sqlite3_column_int64(stmt, i));
        }
        else if (clrType == typeof(bool))
        {
            return CreateNullableSetter<T, bool>(column, (stmt, i) => RawApi.sqlite3_column_int(stmt, i) == 1);
        }
        else if (clrType == typeof(double))
        {
            return CreateNullableSetter<T, double>(column, (stmt, i) => RawApi.sqlite3_column_double(stmt, i));
        }
        else if (clrType == typeof(float))
        {
            return CreateNullableSetter<T, float>(column, (stmt, i) => (float)RawApi.sqlite3_column_double(stmt, i));
        }
        else if (clrType == typeof(decimal))
        {
            return CreateNullableSetter<T, decimal>(column, (stmt, i) => (decimal)RawApi.sqlite3_column_double(stmt, i));
        }
        else if (clrType == typeof(byte))
        {
            return CreateNullableSetter<T, byte>(column, (stmt, i) => (byte)RawApi.sqlite3_column_int(stmt, i));
        }
        else if (clrType == typeof(sbyte))
        {
            return CreateNullableSetter<T, sbyte>(column, (stmt, i) => (sbyte)RawApi.sqlite3_column_int(stmt, i));
        }
        else if (clrType == typeof(short))
        {
            return CreateNullableSetter<T, short>(column, (stmt, i) => (short)RawApi.sqlite3_column_int(stmt, i));
        }
        else if (clrType == typeof(ushort))
        {
            return CreateNullableSetter<T, ushort>(column, (stmt, i) => (ushort)RawApi.sqlite3_column_int(stmt, i));
        }
        else if (clrType == typeof(uint))
        {
            return CreateNullableSetter<T, uint>(column, (stmt, i) => (uint)RawApi.sqlite3_column_int64(stmt, i));
        }
        else if (clrType == typeof(ulong))
        {
            return CreateNullableSetter<T, ulong>(column, (stmt, i) => (ulong)RawApi.sqlite3_column_int64(stmt, i));
        }
        else if (clrType == typeof(byte[]))
        {
            return CreateSetter<T, byte[]>(column, GetColumnBlob);
        }
        else if (clrType == typeof(TimeSpan))
        {
            return connection.StoreTimeSpanAsTicks
                ? CreateNullableSetter<T, TimeSpan>(column, (stmt, i) => new TimeSpan(RawApi.sqlite3_column_int64(stmt, i)))
                : CreateNullableSetter<T, TimeSpan>(column, GetColumnTimeSpan);
        }
        else if (clrType == typeof(DateTime))
        {
            var format = connection.DateTimeStringFormat;
            var style = connection.DateTimeStyle;
            return connection.StoreDateTimeAsTicks
                ? CreateNullableSetter<T, DateTime>(column, (stmt, i) => new DateTime(RawApi.sqlite3_column_int64(stmt, i)))
                : CreateNullableSetter<T, DateTime>(column, (stmt, i) => GetColumnDateTime(stmt, i, format, style));
        }
        else if (clrType == typeof(DateTimeOffset))
        {
            return CreateNullableSetter<T, DateTimeOffset>(column, (stmt, i) =>
                new DateTimeOffset(RawApi.sqlite3_column_int64(stmt, i), TimeSpan.Zero));
        }
        else if (clrType == typeof(Guid))
        {
            return column.IsNullable
                ? CreateNullableSetter<T, Guid>(column, GetColumnGuid)
                : CreateSetter<T, Guid>(column, GetColumnGuid);
        }
        else if (clrType == typeof(Uri))
        {
            return CreateSetter<T, Uri>(column, GetColumnUri);
        }
        else if (clrType == typeof(StringBuilder))
        {
            return CreateSetter<T, StringBuilder>(column, GetColumnStringBuilder);
        }
        else if (clrType == typeof(UriBuilder))
        {
            return CreateSetter<T, UriBuilder>(column, GetColumnUriBuilder);
        }

        return null;
    }

    // Helper methods to avoid ref struct (utf8z) capture in lambdas
    private static string GetColumnText(sqlite3_stmt stmt, int index)
    {
        // Use the utf8z.utf8_to_string() method as intended by SQLitePCL
        var utf8z = RawApi.sqlite3_column_text(stmt, index);
        return utf8z.utf8_to_string() ?? string.Empty;
    }

    private static unsafe byte[] GetColumnBlob(sqlite3_stmt stmt, int index)
    {
        var len = RawApi.sqlite3_column_bytes(stmt, index);
        if (len == 0)
            return [];
        var blob = RawApi.sqlite3_column_blob(stmt, index);
        var bytes = new byte[len];
        blob.CopyTo(bytes);
        return bytes;
    }

    private static TimeSpan GetColumnTimeSpan(sqlite3_stmt stmt, int index)
    {
        return TimeSpan.Parse(GetColumnText(stmt, index));
    }

    private static DateTime GetColumnDateTime(sqlite3_stmt stmt, int index, string dateTimeFormat, DateTimeStyles dateTimeStyle)
    {
        return DateTime.ParseExact(
            GetColumnText(stmt, index),
            dateTimeFormat,
            System.Globalization.CultureInfo.InvariantCulture,
            dateTimeStyle);
    }

    private static Guid GetColumnGuid(sqlite3_stmt stmt, int index)
    {
        return new Guid(GetColumnText(stmt, index));
    }

    private static Uri GetColumnUri(sqlite3_stmt stmt, int index)
    {
        return new Uri(GetColumnText(stmt, index));
    }

    private static StringBuilder GetColumnStringBuilder(sqlite3_stmt stmt, int index)
    {
        return new StringBuilder(GetColumnText(stmt, index));
    }

    private static UriBuilder GetColumnUriBuilder(sqlite3_stmt stmt, int index)
    {
        return new UriBuilder(GetColumnText(stmt, index));
    }

    /// <summary>
    /// Creates a setter delegate for a non-nullable value type.
    /// </summary>
    private static Action<object, sqlite3_stmt, int> CreateNullableSetter<T, TValue>(
        TableMapping.Column column,
        Func<sqlite3_stmt, int, TValue> getValue)
        where TValue : struct
    {
        var setMethod = column.PropertyInfo!.GetSetMethod(true)!;
        var setter = (Action<T, TValue?>)Delegate.CreateDelegate(typeof(Action<T, TValue?>), setMethod);

        return (obj, stmt, index) =>
        {
            var colType = RawApi.sqlite3_column_type(stmt, index);
            if (colType != RawApi.SQLITE_NULL)
            {
                setter((T)obj, getValue(stmt, index));
            }
        };
    }

    /// <summary>
    /// Creates a setter delegate for a reference type or non-nullable value type without null check.
    /// </summary>
    private static Action<object, sqlite3_stmt, int> CreateSetter<T, TValue>(
        TableMapping.Column column,
        Func<sqlite3_stmt, int, TValue> getValue)
    {
        var setMethod = column.PropertyInfo!.GetSetMethod(true)!;
        var setter = (Action<T, TValue>)Delegate.CreateDelegate(typeof(Action<T, TValue>), setMethod);

        return (obj, stmt, index) =>
        {
            var colType = RawApi.sqlite3_column_type(stmt, index);
            if (colType != RawApi.SQLITE_NULL)
            {
                setter((T)obj, getValue(stmt, index));
            }
        };
    }

    /// <summary>
    /// Creates a fast setter delegate directly without generic method invocation.
    /// Uses expression trees for optimal performance (no DynamicInvoke).
    /// </summary>
    public static Action<object, sqlite3_stmt, int>? CreateFastSetterDirect(
        SQLiteConnection? connection,
        TableMapping.Column column,
        Type mappedType,
        bool storeDateTimeAsTicks = true,
        bool storeTimeSpanAsTicks = true)
    {
        var propertyType = column.PropertyInfo?.PropertyType ?? column.ColumnType;
        var clrType = column.ColumnType;
        var typeInfo = clrType.GetTypeInfo();

        // Check if the property type is nullable (e.g., int? vs int)
        var isNullableProperty = propertyType != clrType &&
            propertyType.GetTypeInfo().IsGenericType &&
            propertyType.GetTypeInfo().GetGenericTypeDefinition() == typeof(Nullable<>);

        // Handle nullable types in ColumnType
        if (typeInfo.IsGenericType && typeInfo.GetGenericTypeDefinition() == typeof(Nullable<>))
        {
            clrType = typeInfo.GenericTypeArguments[0];
            typeInfo = clrType.GetTypeInfo();
        }

        // Enums not supported for fast path (complex due to StoreAsText)
        if (typeInfo.IsEnum)
            return null;

        var setMethod = column.PropertyInfo?.GetSetMethod(true);
        if (setMethod == null)
            return null;

        // Use connection settings if provided, otherwise use explicit parameters
        if (connection != null)
        {
            storeDateTimeAsTicks = connection.StoreDateTimeAsTicks;
            storeTimeSpanAsTicks = connection.StoreTimeSpanAsTicks;
        }
        var dateTimeFormat = connection?.DateTimeStringFormat ?? "yyyy'-'MM'-'dd'T'HH':'mm':'ss'.'fff";
        var dateTimeStyle = connection?.DateTimeStyle ?? DateTimeStyles.None;

        // Build expression tree for the setter
        var instanceParam = Expression.Parameter(typeof(object), "instance");
        var stmtParam = Expression.Parameter(typeof(sqlite3_stmt), "stmt");
        var indexParam = Expression.Parameter(typeof(int), "index");

        var instanceCast = Expression.Convert(instanceParam, mappedType);

        // Get column type (SQLITE_NULL check)
        var colTypeCall = Expression.Call(
            null,
            typeof(RawApi).GetMethod(nameof(RawApi.sqlite3_column_type), new[] { typeof(sqlite3_stmt), typeof(int) })!,
            stmtParam, indexParam);

        var notNullCheck = Expression.NotEqual(colTypeCall, Expression.Constant(RawApi.SQLITE_NULL));

        Expression? valueExpr = null;

        // Create the appropriate getter expression based on the CLR type
        if (clrType == typeof(string))
        {
            valueExpr = Expression.Call(
                null,
                typeof(FastColumnSetter).GetMethod(nameof(GetColumnText), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!,
                stmtParam, indexParam);
        }
        else if (clrType == typeof(int))
        {
            valueExpr = Expression.Call(
                null,
                typeof(RawApi).GetMethod(nameof(RawApi.sqlite3_column_int), new[] { typeof(sqlite3_stmt), typeof(int) })!,
                stmtParam, indexParam);
        }
        else if (clrType == typeof(long))
        {
            valueExpr = Expression.Call(
                null,
                typeof(RawApi).GetMethod(nameof(RawApi.sqlite3_column_int64), new[] { typeof(sqlite3_stmt), typeof(int) })!,
                stmtParam, indexParam);
        }
        else if (clrType == typeof(bool))
        {
            valueExpr = Expression.Equal(
                Expression.Call(
                    null,
                    typeof(RawApi).GetMethod(nameof(RawApi.sqlite3_column_int), new[] { typeof(sqlite3_stmt), typeof(int) })!,
                    stmtParam, indexParam),
                Expression.Constant(1));
        }
        else if (clrType == typeof(double))
        {
            valueExpr = Expression.Call(
                null,
                typeof(RawApi).GetMethod(nameof(RawApi.sqlite3_column_double), new[] { typeof(sqlite3_stmt), typeof(int) })!,
                stmtParam, indexParam);
        }
        else if (clrType == typeof(float))
        {
            valueExpr = Expression.Convert(
                Expression.Call(
                    null,
                    typeof(RawApi).GetMethod(nameof(RawApi.sqlite3_column_double), new[] { typeof(sqlite3_stmt), typeof(int) })!,
                    stmtParam, indexParam),
                typeof(float));
        }
        else if (clrType == typeof(decimal))
        {
            valueExpr = Expression.Convert(
                Expression.Call(
                    null,
                    typeof(RawApi).GetMethod(nameof(RawApi.sqlite3_column_double), new[] { typeof(sqlite3_stmt), typeof(int) })!,
                    stmtParam, indexParam),
                typeof(decimal));
        }
        else if (clrType == typeof(byte))
        {
            valueExpr = Expression.Convert(
                Expression.Call(
                    null,
                    typeof(RawApi).GetMethod(nameof(RawApi.sqlite3_column_int), new[] { typeof(sqlite3_stmt), typeof(int) })!,
                    stmtParam, indexParam),
                typeof(byte));
        }
        else if (clrType == typeof(sbyte))
        {
            valueExpr = Expression.Convert(
                Expression.Call(
                    null,
                    typeof(RawApi).GetMethod(nameof(RawApi.sqlite3_column_int), new[] { typeof(sqlite3_stmt), typeof(int) })!,
                    stmtParam, indexParam),
                typeof(sbyte));
        }
        else if (clrType == typeof(short))
        {
            valueExpr = Expression.Convert(
                Expression.Call(
                    null,
                    typeof(RawApi).GetMethod(nameof(RawApi.sqlite3_column_int), new[] { typeof(sqlite3_stmt), typeof(int) })!,
                    stmtParam, indexParam),
                typeof(short));
        }
        else if (clrType == typeof(ushort))
        {
            valueExpr = Expression.Convert(
                Expression.Call(
                    null,
                    typeof(RawApi).GetMethod(nameof(RawApi.sqlite3_column_int), new[] { typeof(sqlite3_stmt), typeof(int) })!,
                    stmtParam, indexParam),
                typeof(ushort));
        }
        else if (clrType == typeof(uint))
        {
            valueExpr = Expression.Convert(
                Expression.Call(
                    null,
                    typeof(RawApi).GetMethod(nameof(RawApi.sqlite3_column_int64), new[] { typeof(sqlite3_stmt), typeof(int) })!,
                    stmtParam, indexParam),
                typeof(uint));
        }
        else if (clrType == typeof(ulong))
        {
            valueExpr = Expression.Convert(
                Expression.Call(
                    null,
                    typeof(RawApi).GetMethod(nameof(RawApi.sqlite3_column_int64), new[] { typeof(sqlite3_stmt), typeof(int) })!,
                    stmtParam, indexParam),
                typeof(ulong));
        }
        else if (clrType == typeof(byte[]))
        {
            valueExpr = Expression.Call(
                null,
                typeof(FastColumnSetter).GetMethod(nameof(GetColumnBlob), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!,
                stmtParam, indexParam);
        }
        else if (clrType == typeof(TimeSpan))
        {
            if (storeTimeSpanAsTicks)
            {
                valueExpr = Expression.New(
                    typeof(TimeSpan).GetConstructor(new[] { typeof(long) })!,
                    Expression.Call(
                        null,
                        typeof(RawApi).GetMethod(nameof(RawApi.sqlite3_column_int64), new[] { typeof(sqlite3_stmt), typeof(int) })!,
                        stmtParam, indexParam));
            }
            else
            {
                valueExpr = Expression.Call(
                    null,
                    typeof(FastColumnSetter).GetMethod(nameof(GetColumnTimeSpan), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!,
                    stmtParam, indexParam);
            }
        }
        else if (clrType == typeof(DateTime))
        {
            if (storeDateTimeAsTicks)
            {
                valueExpr = Expression.New(
                    typeof(DateTime).GetConstructor(new[] { typeof(long) })!,
                    Expression.Call(
                        null,
                        typeof(RawApi).GetMethod(nameof(RawApi.sqlite3_column_int64), new[] { typeof(sqlite3_stmt), typeof(int) })!,
                        stmtParam, indexParam));
            }
            else
            {
                valueExpr = Expression.Call(
                    null,
                    typeof(FastColumnSetter).GetMethod(nameof(GetColumnDateTime), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!,
                    stmtParam, indexParam,
                    Expression.Constant(dateTimeFormat),
                    Expression.Constant(dateTimeStyle));
            }
        }
        else if (clrType == typeof(DateTimeOffset))
        {
            valueExpr = Expression.New(
                typeof(DateTimeOffset).GetConstructor(new[] { typeof(long), typeof(TimeSpan) })!,
                Expression.Call(
                    null,
                    typeof(RawApi).GetMethod(nameof(RawApi.sqlite3_column_int64), new[] { typeof(sqlite3_stmt), typeof(int) })!,
                    stmtParam, indexParam),
                Expression.Constant(TimeSpan.Zero));
        }
        else if (clrType == typeof(Guid))
        {
            // GetColumnGuid returns Guid directly, so just use it
            valueExpr = Expression.Call(
                null,
                typeof(FastColumnSetter).GetMethod(nameof(GetColumnGuid), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!,
                stmtParam, indexParam);
        }
        else if (clrType == typeof(Uri))
        {
            // GetColumnUri returns Uri directly
            valueExpr = Expression.Call(
                null,
                typeof(FastColumnSetter).GetMethod(nameof(GetColumnUri), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!,
                stmtParam, indexParam);
        }
        else if (clrType == typeof(StringBuilder))
        {
            // GetColumnStringBuilder returns StringBuilder directly
            valueExpr = Expression.Call(
                null,
                typeof(FastColumnSetter).GetMethod(nameof(GetColumnStringBuilder), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!,
                stmtParam, indexParam);
        }
        else if (clrType == typeof(UriBuilder))
        {
            // GetColumnUriBuilder returns UriBuilder directly
            valueExpr = Expression.Call(
                null,
                typeof(FastColumnSetter).GetMethod(nameof(GetColumnUriBuilder), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!,
                stmtParam, indexParam);
        }
        else
        {
            return null;
        }

        // Build: if (colType != SQLITE_NULL) { setter(instance, value); }
        Expression setCall;
        if (isNullableProperty)
        {
            // Wrap the value in Nullable<T> constructor
            var nullableCtor = propertyType.GetConstructor(new[] { clrType })!;
            var wrappedValue = Expression.New(nullableCtor, valueExpr);
            setCall = Expression.Call(instanceCast, setMethod, wrappedValue);
        }
        else
        {
            setCall = Expression.Call(instanceCast, setMethod, valueExpr);
        }
        var ifBody = Expression.IfThen(notNullCheck, setCall);

        var lambda = Expression.Lambda<Action<object, sqlite3_stmt, int>>(ifBody, instanceParam, stmtParam, indexParam);
        return lambda.Compile();
    }

    /// <summary>
    /// Clears the setter cache (mainly for testing).
    /// </summary>
    internal static void ClearCache()
    {
        _setterCache.Clear();
    }
}