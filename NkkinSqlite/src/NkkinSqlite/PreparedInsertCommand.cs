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
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace NkkinSqlite;

/// <summary>
/// Prepared INSERT command for fast repeated inserts.
/// </summary>
internal sealed class PreparedInsertCommand : IDisposable
{
    private readonly SQLiteConnection _connection;
    private readonly string _sql;
    private PreparedStatement? _owned;
    private bool _disposed;

    public PreparedInsertCommand(SQLiteConnection connection, string sql)
    {
        _connection = connection;
        _sql = sql;
    }

    /// <summary>Gets the INSERT statement text (the key of its cached prepared statement).</summary>
    public string Sql => _sql;

    /// <summary>
    /// Rents this command's dedicated prepared statement (kept outside the LRU cache so bulk inserts never
    /// hash the SQL text). Falls back to the connection cache when the statement is busy. Return it with
    /// <see cref="SQLiteConnection.ReleaseStatement"/>.
    /// </summary>
    internal PreparedStatement Rent()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var owned = _owned ??= _connection.PrepareOwnedStatement(_sql);
        return _connection.TryRentOwned(owned) ? owned : _connection.AcquireStatement(_sql);
    }

    public int ExecuteNonQuery(object?[] values)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_connection.Trace)
        {
            _connection.Tracer?.Invoke($"Executing: {_sql}");
        }

        // The prepared statement lives in the connection's statement cache (bind/step/reset, no re-prepare).
        return _connection.ExecuteNonQueryCore(_sql, values, null);
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            if (_owned != null)
                _connection.DisposeOwnedStatement(_owned);
        }
    }
}