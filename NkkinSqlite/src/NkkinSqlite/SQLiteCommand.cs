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
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Data;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace NkkinSqlite;

/// <summary>
/// Represents a SQL command to execute against a SQLite database.
/// </summary>
public sealed class SQLiteCommand : IDisposable
{
    private readonly SQLiteConnection _connection;
    private readonly List<Binding> _bindings = [];
    private bool _disposed;

    /// <summary>
    /// Gets or sets the command text (SQL).
    /// </summary>
    public string CommandText { get; set; } = string.Empty;

    /// <summary>
    /// Initializes a new instance of the <see cref="SQLiteCommand"/> class.
    /// </summary>
    /// <param name="connection">The connection to use.</param>
    internal SQLiteCommand(SQLiteConnection connection)
    {
        _connection = connection ?? throw new ArgumentNullException(nameof(connection));
    }

    /// <summary>
    /// Binds a parameter value by name.
    /// </summary>
    /// <param name="name">The parameter name (e.g., "@param", ":param", "$param").</param>
    /// <param name="value">The value to bind.</param>
    public void Bind(string name, object? value)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _bindings.Add(new Binding(name, value));
    }

    /// <summary>
    /// Binds a parameter value by position (using ? placeholders).
    /// </summary>
    /// <param name="value">The value to bind.</param>
    public void Bind(object? value)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _bindings.Add(new Binding(null, value));
    }

    /// <summary>
    /// Binds multiple parameters at once.
    /// </summary>
    /// <param name="values">The parameter values.</param>
    public void Bind(params object?[] values)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        foreach (var value in values)
        {
            _bindings.Add(new Binding(null, value));
        }
    }

    /// <summary>
    /// Clears all bound parameters.
    /// </summary>
    public void ClearBindings()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _bindings.Clear();
    }

    /// <summary>
    /// Executes a non-query command (INSERT, UPDATE, DELETE, etc.).
    /// </summary>
    /// <returns>The number of rows affected.</returns>
    public int ExecuteNonQuery()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_connection.Trace)
        {
            _connection.Tracer?.Invoke($"Executing: {this}");
        }

        return _connection.ExecuteNonQueryCore(CommandText, default, _bindings);
    }

    /// <summary>
    /// Executes a query and returns a scalar value.
    /// </summary>
    /// <typeparam name="T">The expected return type.</typeparam>
    /// <returns>The scalar value.</returns>
    public T ExecuteScalar<T>()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_connection.Trace)
        {
            _connection.Tracer?.Invoke($"Executing Query: {this}");
        }

        return _connection.ExecuteScalarCore<T>(CommandText, default, _bindings);
    }

    /// <summary>
    /// Executes a query and returns the results as a list.
    /// </summary>
    /// <typeparam name="T">The result type.</typeparam>
    /// <returns>A list of results.</returns>
    [RequiresDynamicCode("Uses reflection to create fast setters and Activator.CreateInstance")]
    [RequiresUnreferencedCode("Uses reflection to access type members")]
    public List<T> ExecuteQuery<T>()
        where T : new()
    {
        return ExecuteQuery<T>(_connection.GetMapping<T>());
    }

    /// <summary>
    /// Executes a query and returns the results as a deferred enumerable.
    /// </summary>
    /// <typeparam name="T">The result type.</typeparam>
    /// <returns>An enumerable of results.</returns>
    [RequiresDynamicCode("Uses reflection to create fast setters and Activator.CreateInstance")]
    [RequiresUnreferencedCode("Uses reflection to access type members")]
    public IEnumerable<T> ExecuteDeferredQuery<T>()
        where T : new()
    {
        var mapping = _connection.GetMapping<T>();
        return ExecuteDeferredQuery<T>(mapping);
    }

    /// <summary>
    /// Executes a query with a specific table mapping.
    /// </summary>
    /// <typeparam name="T">The result type.</typeparam>
    /// <param name="mapping">The table mapping to use.</param>
    /// <returns>A list of results.</returns>
    [RequiresDynamicCode("Uses reflection to create fast setters and Activator.CreateInstance")]
    [RequiresUnreferencedCode("Uses reflection to access type members")]
    public List<T> ExecuteQuery<T>(TableMapping mapping)
        where T : new()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(mapping);

        if (_connection.Trace)
        {
            _connection.Tracer?.Invoke($"Executing Query: {this}");
        }

        return _connection.QueryCore<T>(mapping, CommandText, default, _bindings);
    }

    /// <summary>
    /// Executes a query with a specific table mapping and returns a deferred enumerable.
    /// </summary>
    /// <typeparam name="T">The result type.</typeparam>
    /// <param name="mapping">The table mapping to use.</param>
    /// <returns>An enumerable of results.</returns>
    [RequiresDynamicCode("Uses reflection to create fast setters and Activator.CreateInstance")]
    [RequiresUnreferencedCode("Uses reflection to access type members")]
    public IEnumerable<T> ExecuteDeferredQuery<T>(TableMapping mapping)
        where T : new()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(mapping);

        if (_connection.Trace)
        {
            _connection.Tracer?.Invoke($"Executing Query: {this}");
        }

        // Snapshot the bindings so later Bind() calls do not affect a pending enumeration.
        return _connection.DeferredQueryCore<T>(mapping, CommandText, [], [.. _bindings]);
    }

    /// <summary>
    /// Executes a query and returns scalar values from the first column.
    /// </summary>
    /// <typeparam name="T">The scalar type.</typeparam>
    /// <returns>An enumerable of scalar values.</returns>
    [RequiresDynamicCode("Uses reflection to read column values")]
    [RequiresUnreferencedCode("Uses reflection to access type members")]
    public IEnumerable<T> ExecuteQueryScalars<T>()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_connection.Trace)
        {
            _connection.Tracer?.Invoke($"Executing Query: {this}");
        }

        return _connection.QueryScalarsCore<T>(CommandText, default, _bindings);
    }

    /// <summary>
    /// Prepares the SQL statement.
    /// </summary>
    internal sqlite3_stmt Prepare()
    {
        var result = RawApi.sqlite3_prepare_v2(_connection.Handle, CommandText, out var stmt);
        if (result != RawApi.SQLITE_OK || stmt == null)
        {
            throw CreateException(RawApi.sqlite3_errcode(_connection.Handle));
        }

        BindAllParameters(stmt);
        return stmt;
    }

    /// <summary>
    /// Binds all parameters to the prepared statement.
    /// </summary>
    private void BindAllParameters(sqlite3_stmt stmt)
    {
        int nextIndex = 1;
        foreach (var binding in _bindings)
        {
            int index;
            if (binding.Name != null)
            {
                index = RawApi.sqlite3_bind_parameter_index(stmt, binding.Name);
            }
            else
            {
                index = nextIndex++;
            }

            BindParameter(stmt, index, binding.Value, _connection.StoreDateTimeAsTicks, _connection.DateTimeStringFormat, _connection.StoreTimeSpanAsTicks);
        }
    }

    /// <summary>
    /// Creates a SQLiteException from a result code.
    /// </summary>
    private SQLiteException CreateException(int resultCode)
    {
        var message = GetErrorMessage(_connection.Handle);
        return new SQLiteException((Result)resultCode, message);
    }

    private static unsafe string GetErrorMessage(sqlite3 handle)
    {
        return RawApi.sqlite3_errmsg(handle).utf8_to_string() ?? string.Empty;
    }

    /// <summary>
    /// Returns a string representation of the command with bound parameters.
    /// </summary>
    public override string ToString()
    {
        var parts = new string[_bindings.Count + 1];
        parts[0] = CommandText;
        for (int i = 0; i < _bindings.Count; i++)
        {
            parts[i + 1] = $"  {i}: {_bindings[i].Value}";
        }
        return string.Join(Environment.NewLine, parts);
    }

    /// <summary>
    /// Binds a parameter value to a statement.
    /// </summary>
    internal static void BindParameter(
        sqlite3_stmt stmt,
        int index,
        object? value,
        bool storeDateTimeAsTicks,
        string dateTimeStringFormat,
        bool storeTimeSpanAsTicks)
    {
        if (value == null)
        {
            RawApi.sqlite3_bind_null(stmt, index);
            return;
        }

        switch (value)
        {
            case int i:
                RawApi.sqlite3_bind_int(stmt, index, i);
                break;
            case long l:
                RawApi.sqlite3_bind_int64(stmt, index, l);
                break;
            case double d:
                RawApi.sqlite3_bind_double(stmt, index, d);
                break;
            case float f:
                RawApi.sqlite3_bind_double(stmt, index, f);
                break;
            case decimal dec:
                RawApi.sqlite3_bind_double(stmt, index, (double)dec);
                break;
            case string s:
                RawApi.sqlite3_bind_text(stmt, index, s);
                break;
            case bool b:
                RawApi.sqlite3_bind_int(stmt, index, b ? 1 : 0);
                break;
            case byte b:
                RawApi.sqlite3_bind_int(stmt, index, b);
                break;
            case sbyte sb:
                RawApi.sqlite3_bind_int(stmt, index, sb);
                break;
            case short sh:
                RawApi.sqlite3_bind_int(stmt, index, sh);
                break;
            case ushort ush:
                RawApi.sqlite3_bind_int(stmt, index, ush);
                break;
            case uint ui:
                RawApi.sqlite3_bind_int64(stmt, index, ui);
                break;
            case ulong ul:
                RawApi.sqlite3_bind_int64(stmt, index, (long)ul);
                break;
            case TimeSpan ts:
                if (storeTimeSpanAsTicks)
                    RawApi.sqlite3_bind_int64(stmt, index, ts.Ticks);
                else
                    RawApi.sqlite3_bind_text(stmt, index, ts.ToString());
                break;
            case DateTime dt:
                if (storeDateTimeAsTicks)
                    RawApi.sqlite3_bind_int64(stmt, index, dt.Ticks);
                else
                    RawApi.sqlite3_bind_text(stmt, index, dt.ToString(dateTimeStringFormat, CultureInfo.InvariantCulture));
                break;
            case DateTimeOffset dto:
                RawApi.sqlite3_bind_int64(stmt, index, dto.UtcTicks);
                break;
            case byte[] bytes:
                RawApi.sqlite3_bind_blob(stmt, index, bytes);
                break;
            case Guid g:
                RawApi.sqlite3_bind_text(stmt, index, g.ToString());
                break;
            case Uri u:
                RawApi.sqlite3_bind_text(stmt, index, u.ToString());
                break;
            case StringBuilder sb:
                RawApi.sqlite3_bind_text(stmt, index, sb.ToString());
                break;
            case UriBuilder ub:
                RawApi.sqlite3_bind_text(stmt, index, ub.ToString());
                break;
            default:
                // Handle enums
                var valueType = value.GetType();
                if (valueType.IsEnum)
                {
                    var enumInfo = GetEnumInfo(valueType);
                    var enumValue = Convert.ToInt32(value);
                    if (enumInfo.StoreAsText)
                        RawApi.sqlite3_bind_text(stmt, index, enumInfo.EnumValues[enumValue]);
                    else
                        RawApi.sqlite3_bind_int(stmt, index, enumValue);
                }
                else
                {
                    throw new UnsupportedTypeException(Orm.GetType(value));
                }
                break;
        }
    }

    /// <summary>
    /// Reads a column value from a statement.
    /// </summary>
    internal static object? ReadColumn(
        sqlite3_stmt stmt,
        int index,
        int colType,
        Type clrType) => ReadColumn(stmt, index, colType, clrType, SQLiteConnection.Current);

    /// <summary>
    /// Reads a column value from a statement using the date/time settings of <paramref name="connection"/>.
    /// </summary>
    internal static object? ReadColumn(
        sqlite3_stmt stmt,
        int index,
        int colType,
        Type clrType,
        SQLiteConnection? connection)
    {
        if (colType == RawApi.SQLITE_NULL)
            return null;

        var typeInfo = clrType.GetTypeInfo();
        if (typeInfo.IsGenericType && typeInfo.GetGenericTypeDefinition() == typeof(Nullable<>))
        {
            clrType = typeInfo.GenericTypeArguments[0];
            typeInfo = clrType.GetTypeInfo();
        }

        // Use if-else to avoid ref struct (utf8z) capture issues in switch expressions
        if (clrType == typeof(string))
        {
            return GetColumnText(stmt, index);
        }
        else if (clrType == typeof(int))
        {
            return RawApi.sqlite3_column_int(stmt, index);
        }
        else if (clrType == typeof(long))
        {
            return RawApi.sqlite3_column_int64(stmt, index);
        }
        else if (clrType == typeof(bool))
        {
            return RawApi.sqlite3_column_int(stmt, index) != 0;
        }
        else if (clrType == typeof(double))
        {
            return RawApi.sqlite3_column_double(stmt, index);
        }
        else if (clrType == typeof(float))
        {
            return (float)RawApi.sqlite3_column_double(stmt, index);
        }
        else if (clrType == typeof(decimal))
        {
            return (decimal)RawApi.sqlite3_column_double(stmt, index);
        }
        else if (clrType == typeof(byte))
        {
            return (byte)RawApi.sqlite3_column_int(stmt, index);
        }
        else if (clrType == typeof(sbyte))
        {
            return (sbyte)RawApi.sqlite3_column_int(stmt, index);
        }
        else if (clrType == typeof(short))
        {
            return (short)RawApi.sqlite3_column_int(stmt, index);
        }
        else if (clrType == typeof(ushort))
        {
            return (ushort)RawApi.sqlite3_column_int(stmt, index);
        }
        else if (clrType == typeof(uint))
        {
            return (uint)RawApi.sqlite3_column_int64(stmt, index);
        }
        else if (clrType == typeof(ulong))
        {
            return (ulong)RawApi.sqlite3_column_int64(stmt, index);
        }
        else if (clrType == typeof(byte[]))
        {
            return ReadBlob(stmt, index);
        }
        else if (clrType == typeof(TimeSpan))
        {
            return connection?.StoreTimeSpanAsTicks == true
                ? new TimeSpan(RawApi.sqlite3_column_int64(stmt, index))
                : GetColumnTimeSpan(stmt, index);
        }
        else if (clrType == typeof(DateTime))
        {
            return connection?.StoreDateTimeAsTicks == true
                ? new DateTime(RawApi.sqlite3_column_int64(stmt, index))
                : GetColumnDateTime(stmt, index, connection);
        }
        else if (clrType == typeof(DateTimeOffset))
        {
            return new DateTimeOffset(RawApi.sqlite3_column_int64(stmt, index), TimeSpan.Zero);
        }
        else if (clrType == typeof(Guid))
        {
            return GetColumnGuid(stmt, index);
        }
        else if (clrType == typeof(Uri))
        {
            return GetColumnUri(stmt, index);
        }
        else if (clrType == typeof(StringBuilder))
        {
            return GetColumnStringBuilder(stmt, index);
        }
        else if (clrType == typeof(UriBuilder))
        {
            return GetColumnUriBuilder(stmt, index);
        }
        else if (typeInfo.IsEnum)
        {
            return colType == RawApi.SQLITE_TEXT
                ? Enum.Parse(clrType, GetColumnText(stmt, index), true)
                : Enum.ToObject(clrType, RawApi.sqlite3_column_int(stmt, index));
        }

        throw new UnsupportedTypeException(clrType);
    }

    // Helper methods to avoid ref struct (utf8z) capture issues
    private static string GetColumnText(sqlite3_stmt stmt, int index)
    {
        // Use the utf8z.utf8_to_string() method as intended by SQLitePCL
        var utf8z = RawApi.sqlite3_column_text(stmt, index);
        return utf8z.utf8_to_string() ?? string.Empty;
    }

    private static string GetColumnName(sqlite3_stmt stmt, int index)
    {
        // Use sqlite3_column_name which returns const char* as utf8z
        var utf8z = RawApi.sqlite3_column_name(stmt, index);
        return utf8z.utf8_to_string() ?? string.Empty;
    }

    private static TimeSpan GetColumnTimeSpan(sqlite3_stmt stmt, int index)
    {
        return TimeSpan.Parse(GetColumnText(stmt, index));
    }

    private static DateTime GetColumnDateTime(sqlite3_stmt stmt, int index, SQLiteConnection? connection)
    {
        return DateTime.ParseExact(
            GetColumnText(stmt, index),
            connection?.DateTimeStringFormat ?? "yyyy'-'MM'-'dd'T'HH':'mm':'ss'.'fff",
            CultureInfo.InvariantCulture,
            connection?.DateTimeStyle ?? DateTimeStyles.None);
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
    /// Reads a BLOB column as byte array.
    /// </summary>
    private static unsafe byte[] ReadBlob(sqlite3_stmt stmt, int index)
    {
        var len = RawApi.sqlite3_column_bytes(stmt, index);
        if (len == 0)
            return [];
        var blob = RawApi.sqlite3_column_blob(stmt, index);
        var bytes = new byte[len];
        blob.CopyTo(bytes);
        return bytes;
    }

    /// <summary>
    /// Gets or creates enum cache info.
    /// </summary>
    internal static Orm.EnumCacheInfo GetEnumInfo(Type type)
    {
        return s_enumInfo.GetOrAdd(type, static t => new Orm.EnumCacheInfo(t));
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, Orm.EnumCacheInfo> s_enumInfo = new();

    /// <summary>
    /// Disposes the command.
    /// </summary>
    public void Dispose()
    {
        _disposed = true;
    }

    /// <summary>
    /// Represents a parameter binding.
    /// </summary>
    internal readonly record struct Binding(string? Name, object? Value);
}