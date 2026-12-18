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

using System.Linq.Expressions;
using System.Text;

namespace NkkinSqlite;

/// <summary>
/// A <see cref="Stream"/> over one BLOB value, read and written in place with SQLite's incremental blob I/O, so large
/// values never have to be loaded into memory as a whole. Created with <see cref="SQLiteConnection.OpenBlob(string, string, long, bool, string)"/>.
/// </summary>
/// <remarks>
/// <para>
/// The size of a blob cannot change through the stream: to store a value of known size, insert
/// <c>zeroblob(n)</c> first and then write into it:
/// <code>
/// db.Execute("INSERT INTO Files(Id, Data) VALUES (?, zeroblob(?))", id, file.Length);
/// using (var blob = db.OpenBlob("Files", "Data", id, writable: true))
///     file.CopyTo(blob);
/// </code>
/// </para>
/// <para>
/// The stream belongs to its connection's thread like any statement: dispose it before closing the connection.
/// Changing the row (UPDATE/DELETE) invalidates the stream; further reads or writes then throw.
/// </para>
/// </remarks>
public sealed unsafe class SQLiteBlobStream : Stream
{
    private readonly SQLiteConnection _connection;
    private IntPtr _blob;
    private int _length;
    private int _position;

    private SQLiteBlobStream(SQLiteConnection connection, IntPtr blob, bool writable, long rowId)
    {
        _connection = connection;
        _blob = blob;
        CanWrite = writable;
        RowId = rowId;
        _length = NativeFast.sqlite3_blob_bytes(blob);
    }

    internal static SQLiteBlobStream Open(SQLiteConnection connection, string database, string table, string column, long rowId, bool writable)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(column);
        ArgumentNullException.ThrowIfNull(database);
        var db = connection.DbPtr;
        if (db == IntPtr.Zero)
            throw new NotSupportedException("Incremental blob I/O needs the native fast path (the e_sqlite3 library used by the interop layer).");

        int rc;
        IntPtr blob;
        fixed (byte* d = Utf8(database))
        fixed (byte* t = Utf8(table))
        fixed (byte* c = Utf8(column))
            rc = NativeFast.sqlite3_blob_open(db, d, t, c, rowId, writable ? 1 : 0, out blob);
        if (rc != RawApi.SQLITE_OK)
        {
            var message = NativeFast.ErrorMessage(db);
            if (blob != IntPtr.Zero)
                NativeFast.sqlite3_blob_close(blob);
            throw new SQLiteException((Result)rc, message);
        }
        return new SQLiteBlobStream(connection, blob, writable, rowId);
    }

    private static byte[] Utf8(string value) => Encoding.UTF8.GetBytes(value + "\0");

    /// <summary>Gets the rowid of the row the stream is positioned on.</summary>
    public long RowId { get; private set; }

    /// <inheritdoc/>
    public override bool CanRead => _blob != IntPtr.Zero;

    /// <inheritdoc/>
    public override bool CanSeek => _blob != IntPtr.Zero;

    /// <inheritdoc/>
    public override bool CanWrite { get; }

    /// <inheritdoc/>
    public override long Length
    {
        get
        {
            ThrowIfDisposed();
            return _length;
        }
    }

    /// <inheritdoc/>
    public override long Position
    {
        get
        {
            ThrowIfDisposed();
            return _position;
        }
        set
        {
            ThrowIfDisposed();
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _position = (int)Math.Min(value, _length);
        }
    }

    /// <summary>
    /// Moves the stream to the same column of another row (faster than opening a new stream), and rewinds it.
    /// </summary>
    public void Reopen(long rowId)
    {
        ThrowIfDisposed();
        var rc = NativeFast.sqlite3_blob_reopen(_blob, rowId);
        if (rc != RawApi.SQLITE_OK)
            throw new SQLiteException((Result)rc, NativeFast.ErrorMessage(_connection.DbPtr));
        RowId = rowId;
        _length = NativeFast.sqlite3_blob_bytes(_blob);
        _position = 0;
    }

    /// <inheritdoc/>
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    /// <inheritdoc/>
    public override int Read(Span<byte> buffer)
    {
        ThrowIfDisposed();
        var count = Math.Min(buffer.Length, _length - _position);
        if (count <= 0)
            return 0;
        int rc;
        fixed (byte* p = buffer)
            rc = NativeFast.sqlite3_blob_read(_blob, p, count, _position);
        Check(rc);
        _position += count;
        return count;
    }

    /// <inheritdoc/>
    public override int ReadByte()
    {
        Span<byte> one = stackalloc byte[1];
        return Read(one) == 1 ? one[0] : -1;
    }

    /// <inheritdoc/>
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        // Blob I/O works on pages SQLite caches: completing synchronously is cheaper than a thread hop.
        if (cancellationToken.IsCancellationRequested)
            return ValueTask.FromCanceled<int>(cancellationToken);
        try
        {
            return new ValueTask<int>(Read(buffer.Span));
        }
        catch (Exception ex)
        {
            return ValueTask.FromException<int>(ex);
        }
    }

    /// <inheritdoc/>
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    /// <inheritdoc/>
    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    /// <inheritdoc/>
    public override void Write(ReadOnlySpan<byte> buffer)
    {
        ThrowIfDisposed();
        if (!CanWrite)
            throw new NotSupportedException("The blob was opened read-only.");
        if (buffer.Length > _length - _position)
            throw new NotSupportedException("A blob cannot grow through its stream; store zeroblob(n) of the final size first.");
        if (buffer.IsEmpty)
            return;
        int rc;
        fixed (byte* p = buffer)
            rc = NativeFast.sqlite3_blob_write(_blob, p, buffer.Length, _position);
        Check(rc);
        _position += buffer.Length;
    }

    /// <inheritdoc/>
    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
            return ValueTask.FromCanceled(cancellationToken);
        try
        {
            Write(buffer.Span);
            return ValueTask.CompletedTask;
        }
        catch (Exception ex)
        {
            return ValueTask.FromException(ex);
        }
    }

    /// <inheritdoc/>
    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    /// <inheritdoc/>
    public override long Seek(long offset, SeekOrigin origin)
    {
        ThrowIfDisposed();
        var target = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            SeekOrigin.End => _length + offset,
            _ => throw new ArgumentOutOfRangeException(nameof(origin)),
        };
        if (target < 0)
            throw new IOException("Cannot seek before the start of the blob.");
        _position = (int)Math.Min(target, _length);
        return _position;
    }

    /// <inheritdoc/>
    public override void SetLength(long value) =>
        throw new NotSupportedException("A blob's size is fixed; store zeroblob(n) of the new size instead.");

    /// <inheritdoc/>
    public override void Flush()
    {
    }

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        var blob = _blob;
        _blob = IntPtr.Zero;
        if (blob != IntPtr.Zero)
            NativeFast.sqlite3_blob_close(blob);
        base.Dispose(disposing);
    }

    private void Check(int rc)
    {
        if (rc == RawApi.SQLITE_OK)
            return;
        if (rc == 4) // SQLITE_ABORT
            throw new SQLiteException(Result.Abort, "The row changed or was deleted while the blob stream was open.");
        throw new SQLiteException((Result)rc, NativeFast.ErrorMessage(_connection.DbPtr));
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_blob == IntPtr.Zero, this);
}

public sealed partial class SQLiteConnection
{
    /// <summary>
    /// Opens a stream over the BLOB stored in <paramref name="column"/> of the row with the given rowid
    /// (for tables with an <c>INTEGER PRIMARY KEY</c>, the rowid is that key).
    /// </summary>
    /// <param name="table">The table name.</param>
    /// <param name="column">The column name.</param>
    /// <param name="rowId">The rowid of the row.</param>
    /// <param name="writable">Whether the stream can write (the blob's size stays fixed).</param>
    /// <param name="database">The schema name: <c>main</c>, <c>temp</c> or an attached database.</param>
    public SQLiteBlobStream OpenBlob(string table, string column, long rowId, bool writable = false, string database = "main")
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return SQLiteBlobStream.Open(this, database, table, column, rowId, writable);
    }

    /// <summary>Opens a stream over a mapped BLOB property of the row with the given rowid.</summary>
    /// <example><code>using var data = db.OpenBlob&lt;Document&gt;(d =&gt; d.Content, doc.Id);</code></example>
    public SQLiteBlobStream OpenBlob<T>(Expression<Func<T, byte[]?>> column, long rowId, bool writable = false)
        where T : new()
    {
        ArgumentNullException.ThrowIfNull(column);
        var member = column.Body as MemberExpression ?? throw new ArgumentException("Select a property, e.g. x => x.Data.", nameof(column));
        var mapping = GetMapping<T>();
        var mapped = mapping.FindColumnWithPropertyName(member.Member.Name)
            ?? throw new ArgumentException($"'{member.Member.Name}' is not a mapped column of {mapping.TableName}.", nameof(column));
        return OpenBlob(mapping.TableName, mapped.Name, rowId, writable);
    }
}
