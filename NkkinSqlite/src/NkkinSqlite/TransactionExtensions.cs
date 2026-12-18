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
using System.Data;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace NkkinSqlite;

/// <summary>
/// Transaction isolation levels supported by SQLite.
/// Note: SQLite only supports SERIALIZABLE isolation level for transactions.
/// </summary>
public enum IsolationLevel
{
    /// <summary>
    /// Unspecified isolation level (uses default).
    /// </summary>
    Unspecified = -1,

    /// <summary>
    /// Read Uncommitted (dirty reads allowed) - not supported by SQLite.
    /// </summary>
    ReadUncommitted = 0x10,

    /// <summary>
    /// Read Committed (default in many databases) - not directly supported by SQLite.
    /// </summary>
    ReadCommitted = 0x1000,

    /// <summary>
    /// Repeatable Read - not directly supported by SQLite.
    /// </summary>
    RepeatableRead = 0x10000,

    /// <summary>
    /// Serializable (default and only true isolation level in SQLite).
    /// </summary>
    Serializable = 0x100000,
}

/// <summary>
/// Transaction options for advanced control.
/// </summary>
[Flags]
public enum TransactionOptions
{
    /// <summary>
    /// Default behavior (IMMEDIATE transaction).
    /// </summary>
    None = 0,

    /// <summary>
    /// Deferred transaction (acquires locks on first access).
    /// </summary>
    Deferred = 0x01,

    /// <summary>
    /// Immediate transaction (acquires reserved lock immediately).
    /// </summary>
    Immediate = 0x02,

    /// <summary>
    /// Exclusive transaction (acquires exclusive lock immediately).
    /// </summary>
    Exclusive = 0x04,

    /// <summary>
    /// Read-only transaction (fails on write attempts).
    /// </summary>
    ReadOnly = 0x08,

    /// <summary>
    /// Snapshot isolation (not natively supported, uses SERIALIZABLE).
    /// </summary>
    Snapshot = 0x10,
}

/// <summary>
/// Advanced transaction management for SQLite.
/// </summary>
public static class TransactionExtensions
{
    public static void RunInTransaction(this SQLiteConnection connection, TransactionOptions options, Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        connection.RunInTransaction(options, () =>
        {
            action();
            return true;
        });
    }

    public static void RunInTransactionWithSavepoint(this SQLiteConnection connection, Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        connection.RunInTransactionWithSavepoint(() =>
        {
            action();
            return true;
        });
    }

    public static async ValueTask RunInTransactionWithSavepointAsync(this SQLiteAsyncConnection connection, Func<ValueTask> action, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        await connection.RunInTransactionWithSavepointAsync(async () =>
        {
            await action().ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Begins a transaction with the specified options.
    /// </summary>
    /// <param name="connection">The SQLite connection.</param>
    /// <param name="options">Transaction options.</param>
    /// <exception cref="InvalidOperationException">Thrown if already in a transaction.</exception>
    public static void BeginTransaction(this SQLiteConnection connection, TransactionOptions options = TransactionOptions.None)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ObjectDisposedException.ThrowIf(connection.IsDisposed, connection);

        var mode = options switch
        {
            var o when (o & TransactionOptions.Exclusive) != 0 => "EXCLUSIVE",
            var o when (o & TransactionOptions.Immediate) != 0 => "IMMEDIATE",
            var o when (o & TransactionOptions.Deferred) != 0 => "DEFERRED",
            var o when (o & TransactionOptions.ReadOnly) != 0 => "DEFERRED", // Read-only uses deferred with read-only pragma
            _ => "IMMEDIATE" // Default to IMMEDIATE for better concurrency
        };

        connection.BeginTransactionCore($"BEGIN {mode} TRANSACTION", (options & TransactionOptions.ReadOnly) != 0);

        if ((options & TransactionOptions.Snapshot) != 0)
        {
            // For snapshot-like behavior, set read-only after begin
            connection.Execute("PRAGMA read_uncommitted = FALSE");
        }
    }

    /// <summary>
    /// Begins a transaction with the specified options asynchronously.
    /// </summary>
    public static async ValueTask BeginTransactionAsync(this SQLiteAsyncConnection connection, TransactionOptions options = TransactionOptions.None, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        cancellationToken.ThrowIfCancellationRequested();

        await connection.AsyncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            connection.Connection.BeginTransaction(options);
        }
        finally
        {
            connection.AsyncLock.Release();
        }
    }

    /// <summary>
    /// Executes an action within a transaction with the specified options.
    /// </summary>
    /// <typeparam name="T">The return type.</typeparam>
    /// <param name="connection">The SQLite connection.</param>
    /// <param name="options">Transaction options.</param>
    /// <param name="action">The action to execute within the transaction.</param>
    /// <returns>The result of the action.</returns>
    public static T RunInTransaction<T>(this SQLiteConnection connection, TransactionOptions options, Func<T> action)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(action);

        connection.BeginTransaction(options);
        try
        {
            var result = action();
            connection.Commit();
            return result;
        }
        catch
        {
            connection.Rollback();
            throw;
        }
    }

    /// <summary>
    /// Executes an action within a transaction asynchronously.
    /// </summary>
    public static async ValueTask<T> RunInTransactionAsync<T>(this SQLiteAsyncConnection connection, TransactionOptions options, Func<ValueTask<T>> action, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(action);

        await connection.BeginTransactionAsync(options, cancellationToken).ConfigureAwait(false);
        try
        {
            var result = await action().ConfigureAwait(false);
            await connection.CommitAsync(cancellationToken).ConfigureAwait(false);
            return result;
        }
        catch
        {
            await connection.RollbackAsync(cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Executes an action within a transaction with savepoint support.
    /// </summary>
    public static T RunInTransactionWithSavepoint<T>(this SQLiteConnection connection, Func<T> action)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(action);

        var savepoint = connection.SaveTransactionPoint();
        try
        {
            var result = action();
            connection.Release(savepoint);
            return result;
        }
        catch
        {
            connection.RollbackTo(savepoint);
            connection.Release(savepoint);
            throw;
        }
    }

    /// <summary>
    /// Executes an action within a transaction with savepoint asynchronously.
    /// </summary>
    public static async ValueTask<T> RunInTransactionWithSavepointAsync<T>(this SQLiteAsyncConnection connection, Func<ValueTask<T>> action, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(action);

        var savepoint = await connection.SaveTransactionPointAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var result = await action().ConfigureAwait(false);
            await connection.ReleaseAsync(savepoint, cancellationToken).ConfigureAwait(false);
            return result;
        }
        catch
        {
            await connection.RollbackToAsync(savepoint).ConfigureAwait(false);
            await connection.ReleaseAsync(savepoint).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Executes multiple operations in a single transaction with retry logic.
    /// </summary>
    public static T RunWithRetry<T>(this SQLiteConnection connection, Func<T> action, int maxRetries = 3, TimeSpan? retryDelay = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(action);

        var delay = retryDelay ?? TimeSpan.FromMilliseconds(10);
        Exception? lastException = null;

        for (int attempt = 0; attempt <= maxRetries; attempt++)
        {
            try
            {
                connection.BeginTransaction();
                try
                {
                    var result = action();
                    connection.Commit();
                    return result;
                }
                catch
                {
                    connection.Rollback();
                    throw;
                }
            }
            catch (SQLiteException ex) when (ex.Result == Result.Busy || ex.Result == Result.Locked)
            {
                lastException = ex;
                if (attempt < maxRetries)
                {
                    Thread.Sleep(delay);
                    delay = TimeSpan.FromTicks(delay.Ticks * 2); // Exponential backoff
                }
                else
                {
                    throw;
                }
            }
            catch (SQLiteException ex) when (ex.ExtendedResult == ExtendedResult.BusySnapshot || ex.ExtendedResult == ExtendedResult.BusyRecovery)
            {
                lastException = ex;
                if (attempt < maxRetries)
                {
                    Thread.Sleep(delay);
                    delay = TimeSpan.FromTicks(delay.Ticks * 2);
                }
                else
                {
                    throw;
                }
            }
        }

        throw new InvalidOperationException($"Failed after {maxRetries + 1} attempts", lastException!);
    }

    /// <summary>
    /// Executes an action with retry logic asynchronously.
    /// </summary>
    public static async ValueTask<T> RunWithRetryAsync<T>(this SQLiteAsyncConnection connection, Func<ValueTask<T>> action, int maxRetries = 3, TimeSpan? retryDelay = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(action);

        var delay = retryDelay ?? TimeSpan.FromMilliseconds(10);
        Exception? lastException = null;

        for (int attempt = 0; attempt <= maxRetries; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    var result = await action().ConfigureAwait(false);
                    await connection.CommitAsync(cancellationToken).ConfigureAwait(false);
                    return result;
                }
                catch
                {
                    await connection.RollbackAsync(cancellationToken).ConfigureAwait(false);
                    throw;
                }
            }
            catch (SQLiteException ex) when (ex.Result == Result.Busy || ex.Result == Result.Locked)
            {
                lastException = ex;
                if (attempt < 3)
                {
                    await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                    delay = TimeSpan.FromTicks(delay.Ticks * 2);
                }
                else
                {
                    throw;
                }
            }
            catch (SQLiteException ex) when (ex.ExtendedResult == ExtendedResult.BusySnapshot || ex.ExtendedResult == ExtendedResult.BusyRecovery)
            {
                lastException = ex;
                if (attempt < 3)
                {
                    await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                    delay = TimeSpan.FromTicks(delay.Ticks * 2);
                }
                else
                {
                    throw;
                }
            }
        }

        throw new InvalidOperationException($"Failed after {maxRetries + 1} attempts", lastException!);
    }

    /// <summary>
    /// Creates a savepoint within the current transaction.
    /// </summary>
    public static string CreateSavepoint(this SQLiteConnection connection, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(connection);

        return connection.SaveTransactionPoint(name ?? $"sp_{Guid.NewGuid():N}");
    }

    /// <summary>
    /// Creates a savepoint asynchronously.
    /// </summary>
    public static async ValueTask<string> CreateSavepointAsync(this SQLiteAsyncConnection connection, string? name = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);

        await connection.AsyncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return connection.Connection.CreateSavepoint(name);
        }
        finally
        {
            connection.AsyncLock.Release();
        }
    }

    /// <summary>
    /// Rolls back to a savepoint.
    /// </summary>
    public static void RollbackToSavepoint(this SQLiteConnection connection, string savepointName)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentException.ThrowIfNullOrEmpty(savepointName);

        connection.RollbackTo(savepointName);
    }

    /// <summary>
    /// Rolls back to a savepoint asynchronously.
    /// </summary>
    public static async ValueTask RollbackToSavepointAsync(this SQLiteAsyncConnection connection, string savepointName, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentException.ThrowIfNullOrEmpty(savepointName);

        await connection.RollbackToAsync(savepointName, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Releases a savepoint.
    /// </summary>
    public static void ReleaseSavepoint(this SQLiteConnection connection, string savepointName)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentException.ThrowIfNullOrEmpty(savepointName);

        connection.Release(savepointName);
    }

    /// <summary>
    /// Releases a savepoint asynchronously.
    /// </summary>
    public static async ValueTask ReleaseSavepointAsync(this SQLiteAsyncConnection connection, string savepointName, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentException.ThrowIfNullOrEmpty(savepointName);

        await connection.ReleaseAsync(savepointName, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Gets the current transaction state.
    /// </summary>
    public static TransactionState GetTransactionState(this SQLiteConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);

        return new TransactionState
        {
            IsInTransaction = connection.IsInTransaction,
            TransactionDepth = connection.TransactionDepth, // Access internal field
        };
    }

    /// <summary>
    /// Checks if the connection is in a transaction.
    /// </summary>
    public static bool IsInTransaction(this SQLiteConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return connection.IsInTransaction;
    }

    /// <summary>
    /// Gets the transaction depth (number of nested savepoints).
    /// </summary>
    public static int GetTransactionDepth(this SQLiteConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return connection.TransactionDepth;
    }
}

/// <summary>
/// Represents the current transaction state.
/// </summary>
public readonly struct TransactionState
{
    /// <summary>
    /// Gets whether a transaction is in progress.
    /// </summary>
    public bool IsInTransaction { get; init; }

    /// <summary>
    /// Gets the transaction depth (nested savepoints count).
    /// </summary>
    public int TransactionDepth { get; init; }
}

/// <summary>
/// Provides a transaction scope for automatic transaction management.
/// </summary>
public sealed class TransactionScope : IDisposable, IAsyncDisposable
{
    private readonly SQLiteConnection _connection;
    private readonly TransactionOptions _options;
    private bool _completed;
    private bool _disposed;

    /// <summary>
    /// Initializes a new transaction scope.
    /// </summary>
    public TransactionScope(SQLiteConnection connection, TransactionOptions options = TransactionOptions.None) : this(connection, options, false)
    {
    }

    internal TransactionScope(SQLiteConnection connection, TransactionOptions options, bool transactionStarted)
    {
        _connection = connection ?? throw new ArgumentNullException(nameof(connection));
        _options = options;
        if (transactionStarted) return;
        connection.BeginTransaction(options);
    }

    /// <summary>
    /// Marks the transaction as complete (will commit on dispose).
    /// </summary>
    public void Complete()
    {
        _completed = true;
    }

    /// <summary>
    /// Disposes the transaction scope (commits if completed, rolls back otherwise).
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try
        {
            if (_completed)
                _connection.Commit();
            else
                _connection.Rollback();
        }
        catch
        {
            if (!_completed)
                _connection.Rollback();
            throw;
        }
    }

    /// <summary>
    /// Disposes the transaction scope asynchronously.
    /// </summary>
    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// Extension methods for creating transaction scopes.
/// </summary>
public static class TransactionScopeExtensions
{
    /// <summary>
    /// Creates a new transaction scope.
    /// </summary>
    public static TransactionScope CreateTransactionScope(this SQLiteConnection connection, TransactionOptions options = TransactionOptions.None)
    {
        return new TransactionScope(connection, options);
    }

    /// <summary>
    /// Creates an async transaction scope.
    /// </summary>
    public static async ValueTask<TransactionScope> CreateTransactionScopeAsync(this SQLiteAsyncConnection connection, TransactionOptions options = TransactionOptions.None, CancellationToken cancellationToken = default)
    {
        await connection.BeginTransactionAsync(options, cancellationToken).ConfigureAwait(false);
        return new TransactionScope(connection.Connection, options, transactionStarted: true);
    }
}
