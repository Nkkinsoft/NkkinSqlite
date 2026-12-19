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

namespace NkkinSqlite;

public sealed partial class SQLiteAsyncConnection
{
    /// <summary>
    /// Streams the rows of a query one at a time, without building a list.
    /// </summary>
    /// <remarks>
    /// With the read pool enabled (<see cref="EnableReadPoolAsync"/>) the stream runs on a pooled read-only
    /// connection, so the writer stays free while it is consumed. Otherwise it holds this connection's lock until the
    /// enumeration ends: do not run other operations on this connection from inside the loop.
    /// </remarks>
    public IAsyncEnumerable<T> QueryStreamAsync<T>(string query, params object?[] args) where T : new() =>
        QueryStreamAsync<T>(query, CancellationToken.None, args);

    /// <inheritdoc cref="QueryStreamAsync{T}(string, object?[])"/>
    public IAsyncEnumerable<T> QueryStreamAsync<T>(string query, CancellationToken cancellationToken, params object?[] args) where T : new()
    {
        ArgumentNullException.ThrowIfNull(query);
        return StreamCore<T>(query, args, reader: null, _connection.GetMapping<T>(), cancellationToken);
    }

    /// <summary>
    /// Streams the rows of a query through a row reader (no reflection, no intermediate list); see
    /// <see cref="QueryStreamAsync{T}(string, object?[])"/>.
    /// </summary>
    public IAsyncEnumerable<T> QueryStreamAsync<T>(string query, SQLiteRowReader<T> reader, params object?[] args) =>
        QueryStreamAsync(query, reader, CancellationToken.None, args);

    /// <inheritdoc cref="QueryStreamAsync{T}(string, SQLiteRowReader{T}, object?[])"/>
    public IAsyncEnumerable<T> QueryStreamAsync<T>(string query, SQLiteRowReader<T> reader, CancellationToken cancellationToken, params object?[] args)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(reader);
        return StreamCore(query, args, reader, mapping: null, cancellationToken);
    }

    internal async IAsyncEnumerable<T> StreamCore<T>(
        string sql, object?[] args, SQLiteRowReader<T>? reader, TableMapping? mapping,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        SQLiteConnection connection;
        PreparedStatement? statement = null;
        var pool = _readPool;
        var pooled = false;

        if (pool != null && !_connection.IsInTransaction && pool.TryRent(out var candidate))
        {
            try
            {
                statement = candidate.AcquireStatement(sql);
                pooled = true;
                SQLiteMetrics.Increment(SQLiteMetrics.ReadPoolReads);
            }
            catch (Exception ex) when (ex is ReadPoolWriteException ||
                                       ex is SQLiteException { Result: Result.Error or Result.ReadOnly })
            {
                pool.Return(candidate);
                SQLiteMetrics.Increment(SQLiteMetrics.ReadPoolFallbacks);
            }
            connection = candidate;
        }
        else
        {
            connection = _connection;
        }

        if (!pooled)
        {
            await _asyncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            connection = _connection;
            try
            {
                statement = connection.AcquireStatement(sql);
            }
            catch
            {
                _asyncLock.Release();
                throw;
            }
        }

        try
        {
            connection.BindArguments(statement!, args);
            RowMaterializer? materializer = null;
            int result;
            while ((result = SQLiteConnection.Step(statement!)) == RawApi.SQLITE_ROW)
            {
                cancellationToken.ThrowIfCancellationRequested();
                T item;
                if (reader != null)
                {
                    item = reader(new SQLiteRow(statement!, connection));
                }
                else
                {
                    materializer ??= RowMaterializer.Get(mapping!, statement!, connection);
                    item = (T)materializer.Read(statement!, connection);
                }
                yield return item;
            }
            if (result != RawApi.SQLITE_DONE)
                throw connection.CreateStepException(result);
        }
        finally
        {
            connection.ReleaseStatement(statement!);
            if (pooled)
                pool!.Return(connection);
            else
                _asyncLock.Release();
        }
    }
}

public sealed partial class TableQuery<T>
{
    /// <summary>
    /// Streams the query's rows from an async connection one at a time (on a pooled reader when the read pool is
    /// enabled); see <see cref="SQLiteAsyncConnection.QueryStreamAsync{T}(string, object?[])"/>.
    /// </summary>
    public IAsyncEnumerable<T> ToAsyncEnumerable(SQLiteAsyncConnection asyncConnection, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(asyncConnection);
        if (_customSql != null)
            return asyncConnection.StreamCore<T>(_customSql, _customArgs ?? [], reader: null, _mapping, cancellationToken);
        var (sql, args) = BuildForExecution(QueryKind.Select, null);
        return asyncConnection.StreamCore<T>(sql, args, reader: null, _mapping, cancellationToken);
    }
}
