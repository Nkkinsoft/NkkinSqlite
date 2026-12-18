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

using System.Collections.Concurrent;

namespace NkkinSqlite;

/// <summary>
/// Read-only connections to a WAL database that serve reads in parallel with the single writer connection.
/// </summary>
internal sealed class ReadConnectionPool : IDisposable
{
    private readonly ConcurrentBag<SQLiteConnection> _idle = [];
    private readonly SQLiteConnectionString _connectionString;
    private readonly TimeSpan _busyTimeout;
    private readonly int _maxReaders;
    private int _created;
    private volatile bool _disposed;

    internal ReadConnectionPool(SQLiteConnectionString writer, int maxReaders, TimeSpan busyTimeout)
    {
        const SQLiteOpenFlags removed = SQLiteOpenFlags.ReadWrite | SQLiteOpenFlags.Create | SQLiteOpenFlags.FullMutex;
        var flags = (writer.OpenFlags & ~removed) | SQLiteOpenFlags.ReadOnly | SQLiteOpenFlags.NoMutex;
        _connectionString = new SQLiteConnectionString(
            writer.DatabasePath, flags, writer.StoreDateTimeAsTicks, writer.Key, writer.PreKeyAction, writer.PostKeyAction,
            writer.VfsName, writer.DateTimeStringFormat, writer.StoreTimeSpanAsTicks);
        _maxReaders = maxReaders;
        _busyTimeout = busyTimeout;
    }

    internal int MaxReaders => _maxReaders;

    internal int Created => Volatile.Read(ref _created);

    /// <summary>Rents an idle reader, opening a new one while under the limit; never waits.</summary>
    internal bool TryRent(out SQLiteConnection reader)
    {
        if (!_disposed)
        {
            if (_idle.TryTake(out reader!))
                return true;
            if (Interlocked.Increment(ref _created) <= _maxReaders)
            {
                try
                {
                    reader = new SQLiteConnection(_connectionString) { BusyTimeout = _busyTimeout, RejectWrites = true };
                    return true;
                }
                catch
                {
                    Interlocked.Decrement(ref _created);
                    throw;
                }
            }
            Interlocked.Decrement(ref _created);
        }
        reader = null!;
        return false;
    }

    internal void Return(SQLiteConnection reader)
    {
        if (_disposed)
            reader.Dispose();
        else
            _idle.Add(reader);
    }

    public void Dispose()
    {
        _disposed = true;
        while (_idle.TryTake(out var reader))
            reader.Dispose();
    }
}

/// <summary>Raised by a pool reader when a statement would write; the call is re-run on the writer.</summary>
internal sealed class ReadPoolWriteException : Exception
{
    internal static readonly ReadPoolWriteException Instance = new();

    private ReadPoolWriteException()
        : base("Statement is not read-only.")
    {
    }
}
