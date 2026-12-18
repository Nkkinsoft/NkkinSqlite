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
using System.Text;

namespace NkkinSqlite;

/// <summary>Maps the current row to a value. Used with <see cref="SQLiteConnection.Query{T}(string, SQLiteRowReader{T}, ReadOnlySpan{object?})"/>.</summary>
public delegate T SQLiteRowReader<out T>(SQLiteRow row);

/// <summary>
/// Typed, allocation-free access to the current result row, passed to a <see cref="SQLiteRowReader{T}"/>.
/// </summary>
/// <remarks>
/// Reading through <see cref="SQLiteRow"/> is the fastest way to map results: no reflection, no expression compilation
/// and no boxing, which also makes it the recommended mapping path for NativeAOT and trimmed apps.
/// A row is only valid inside the callback it was passed to; spans it returns are valid until the callback returns.
/// <code>
/// var people = db.Query("SELECT Id, Name FROM Person WHERE Age &gt; ?",
///     static row =&gt; new PersonDto(row.GetInt32(0), row.GetString(1)), 30);
/// </code>
/// </remarks>
public readonly ref struct SQLiteRow
{
    private readonly PreparedStatement _statement;
    private readonly SQLiteConnection _connection;

    internal SQLiteRow(PreparedStatement statement, SQLiteConnection connection)
    {
        _statement = statement;
        _connection = connection;
    }

    private IntPtr Ptr => _statement.Ptr;

    /// <summary>Gets the number of columns in the result.</summary>
    public int ColumnCount => Ptr != IntPtr.Zero ? NativeFast.sqlite3_column_count(Ptr) : RawApi.sqlite3_column_count(_statement.Handle);

    /// <summary>Gets the name of a column.</summary>
    public string GetName(int ordinal) => Ptr != IntPtr.Zero
        ? NativeFast.ReadColumnName(Ptr, ordinal)
        : RawApi.sqlite3_column_name(_statement.Handle, ordinal).utf8_to_string() ?? string.Empty;

    /// <summary>Gets the ordinal of a column by name (case-insensitive), or -1.</summary>
    public int GetOrdinal(string name)
    {
        var count = ColumnCount;
        for (var i = 0; i < count; i++)
        {
            if (string.Equals(GetName(i), name, StringComparison.OrdinalIgnoreCase))
                return i;
        }
        return -1;
    }

    /// <summary>Returns whether the column is SQL NULL.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsNull(int ordinal) => ColumnType(ordinal) == RawApi.SQLITE_NULL;

    /// <summary>Gets the SQLite storage class of the value (1 integer, 2 float, 3 text, 4 blob, 5 null).</summary>
    public int ColumnType(int ordinal) => Ptr != IntPtr.Zero
        ? NativeFast.sqlite3_column_type(Ptr, ordinal)
        : RawApi.sqlite3_column_type(_statement.Handle, ordinal);

    /// <summary>Gets a 32-bit integer (NULL → 0).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int GetInt32(int ordinal) => Ptr != IntPtr.Zero
        ? NativeFast.sqlite3_column_int(Ptr, ordinal)
        : RawApi.sqlite3_column_int(_statement.Handle, ordinal);

    /// <summary>Gets a 64-bit integer (NULL → 0).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public long GetInt64(int ordinal) => Ptr != IntPtr.Zero
        ? NativeFast.sqlite3_column_int64(Ptr, ordinal)
        : RawApi.sqlite3_column_int64(_statement.Handle, ordinal);

    /// <summary>Gets a double (NULL → 0).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public double GetDouble(int ordinal) => Ptr != IntPtr.Zero
        ? NativeFast.sqlite3_column_double(Ptr, ordinal)
        : RawApi.sqlite3_column_double(_statement.Handle, ordinal);

    /// <summary>Gets a boolean (non-zero → true).</summary>
    public bool GetBoolean(int ordinal) => GetInt64(ordinal) != 0;

    /// <summary>Gets text as a string, or <c>null</c> for SQL NULL.</summary>
    public string? GetString(int ordinal)
    {
        if (Ptr != IntPtr.Zero)
            return NativeFast.ReadText(Ptr, ordinal);
        if (RawApi.sqlite3_column_type(_statement.Handle, ordinal) == RawApi.SQLITE_NULL)
            return null;
        return RawApi.sqlite3_column_text(_statement.Handle, ordinal).utf8_to_string() ?? string.Empty;
    }

    /// <summary>
    /// Gets text as raw UTF-8 without allocating (empty for NULL). Valid only until the callback returns.
    /// </summary>
    public unsafe ReadOnlySpan<byte> GetUtf8(int ordinal)
    {
        if (Ptr == IntPtr.Zero)
            return Encoding.UTF8.GetBytes(GetString(ordinal) ?? string.Empty);
        var p = NativeFast.sqlite3_column_text(Ptr, ordinal);
        return p == null ? default : new ReadOnlySpan<byte>(p, NativeFast.sqlite3_column_bytes_cached(Ptr, ordinal));
    }

    /// <summary>Gets a BLOB without copying (empty for NULL). Valid only until the callback returns.</summary>
    public unsafe ReadOnlySpan<byte> GetBlob(int ordinal)
    {
        if (Ptr == IntPtr.Zero)
            return GetBytes(ordinal) ?? [];
        var p = NativeFast.sqlite3_column_blob(Ptr, ordinal);
        return p == null ? default : new ReadOnlySpan<byte>(p, NativeFast.sqlite3_column_bytes_cached(Ptr, ordinal));
    }

    /// <summary>Gets a BLOB as a new array, or <c>null</c> for SQL NULL.</summary>
    public byte[]? GetBytes(int ordinal)
    {
        if (IsNull(ordinal))
            return null;
        return Ptr != IntPtr.Zero ? NativeFast.ReadBlob(Ptr, ordinal) : RawApi.sqlite3_column_blob(_statement.Handle, ordinal).ToArray();
    }

    /// <summary>Gets a <see cref="DateTime"/> using the connection's date storage setting.</summary>
    public DateTime GetDateTime(int ordinal) =>
        Ptr != IntPtr.Zero && _connection.StoreDateTimeAsTicks
            ? new DateTime(NativeFast.sqlite3_column_int64(Ptr, ordinal)) // as the compiled readers do
            : _connection.ReadScalar<DateTime>(_statement, ordinal);

    /// <summary>Gets a <see cref="Guid"/> stored as text.</summary>
    public Guid GetGuid(int ordinal)
    {
        if (Ptr != IntPtr.Zero && !IsNull(ordinal))
            return NativeFast.ReadGuid(Ptr, ordinal);
        return Guid.Parse(GetString(ordinal) ?? throw new InvalidCastException("Column is NULL."));
    }

    /// <summary>
    /// Gets a value converted with the same rules as <c>ExecuteScalar&lt;T&gt;</c> (nullable types return <c>null</c> for NULL;
    /// common types are read without boxing).
    /// </summary>
    public T Get<T>(int ordinal) => _connection.ReadScalar<T>(_statement, ordinal);
}
