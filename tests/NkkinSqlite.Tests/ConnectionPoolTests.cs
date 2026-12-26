using NUnit.Framework;

namespace NkkinSqlite.Tests;

[TestFixture]
public class ConnectionPoolTests
{
    [Test]
    public async Task Pool_WaitsAtCapacityAndReusesReturnedConnection()
    {
        using var pool = new SQLiteConnectionPool(":memory:", maxPoolSize: 1);
        var first = pool.Acquire();
        var waiting = pool.AcquireAsync().AsTask();
        try
        {
            Assert.That(waiting.IsCompleted, Is.False);
            Assert.That(pool.InUseCount, Is.EqualTo(1));
            Assert.That(pool.TotalCreated, Is.EqualTo(1));
        }
        finally
        {
            pool.Release(first);
        }

        var next = await waiting.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            Assert.That(next.Connection, Is.SameAs(first));
            Assert.That(pool.TotalCreated, Is.EqualTo(1));
            Assert.That(pool.InUseCount, Is.EqualTo(1));
        }
        finally
        {
            await pool.ReleaseAsync(next);
        }
        Assert.That(pool.AvailableCount, Is.EqualTo(1));
        Assert.That(pool.InUseCount, Is.Zero);
    }

    [Test]
    public async Task Pool_SynchronousAcquireWaitsAtCapacity()
    {
        using var pool = new SQLiteConnectionPool(":memory:", maxPoolSize: 1);
        var first = pool.Acquire();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var waiting = Task.Run(() =>
        {
            started.SetResult();
            return pool.Acquire();
        });
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.That(await Task.WhenAny(waiting, Task.Delay(50)), Is.Not.SameAs(waiting));
        }
        finally
        {
            pool.Release(first);
        }
        var next = await waiting.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            Assert.That(next, Is.SameAs(first));
        }
        finally
        {
            pool.Release(next);
        }
    }

    [Test]
    public async Task Pool_ConcurrentAcquisitionStaysWithinMaximum()
    {
        const int capacity = 3;
        using var pool = new SQLiteConnectionPool(":memory:", maxPoolSize: capacity);
        var workers = Enumerable.Range(0, 24).Select(async _ =>
        {
            var connection = await pool.AcquireAsync();
            try
            {
                // Hold the lease across an asynchronous operation to exercise
                // contention instead of only the uncontended queue.
                Assert.That(pool.InUseCount, Is.InRange(1, capacity));
                await Task.Delay(5);
                Assert.That(connection.Connection.ExecuteScalar<int>("SELECT 1"), Is.EqualTo(1));
            }
            finally
            {
                await pool.ReleaseAsync(connection);
            }
        });
        await Task.WhenAll(workers).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(pool.TotalCreated, Is.InRange(1, capacity));
        Assert.That(pool.InUseCount, Is.Zero);
        Assert.That(pool.AvailableCount, Is.EqualTo(pool.TotalCreated));
    }

    [Test]
    public async Task Pool_CancelledWaitDoesNotConsumeLease()
    {
        using var pool = new SQLiteConnectionPool(":memory:", maxPoolSize: 1);
        var first = pool.Acquire();
        try
        {
            using var cancellation = new CancellationTokenSource();
            var waiting = pool.AcquireAsync(cancellation.Token).AsTask();
            Assert.That(waiting.IsCompleted, Is.False);
            cancellation.Cancel();
            await Assert.CatchAsync<OperationCanceledException>(async () => await waiting.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.That(pool.InUseCount, Is.EqualTo(1));
        }
        finally
        {
            pool.Release(first);
        }

        using var alreadyCancelled = new CancellationTokenSource();
        alreadyCancelled.Cancel();
        await Assert.CatchAsync<OperationCanceledException>(async () => await pool.AcquireAsync(alreadyCancelled.Token));
        Assert.That(pool.AvailableCount, Is.EqualTo(1));
        var next = await pool.AcquireAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        await pool.ReleaseAsync(next, alreadyCancelled.Token);
        Assert.That(pool.InUseCount, Is.Zero);
        Assert.That(pool.AvailableCount, Is.EqualTo(1));
    }

    [Test]
    public void Pool_ReturnRollsBackIncompleteTransaction()
    {
        using var pool = new SQLiteConnectionPool(":memory:", maxPoolSize: 1);
        var first = pool.Acquire();
        try
        {
            first.Execute("CREATE TABLE Test(Value INTEGER)");
            first.BeginTransaction();
            first.Execute("INSERT INTO Test VALUES (1)");
            Assert.That(first.IsInTransaction, Is.True);
        }
        finally
        {
            pool.Release(first);
        }
        var next = pool.Acquire();
        try
        {
            Assert.That(next, Is.SameAs(first));
            Assert.That(next.IsInTransaction, Is.False);
            Assert.That(next.ExecuteScalar<int>("SELECT COUNT(*) FROM Test"), Is.Zero);
            next.Execute("INSERT INTO Test VALUES (2)");
            Assert.That(next.ExecuteScalar<int>("SELECT Value FROM Test"), Is.EqualTo(2));
        }
        finally
        {
            pool.Release(next);
        }
    }

    [Test]
    public void Pool_ReturnRollsBackRawSqlTransaction()
    {
        using var pool = new SQLiteConnectionPool("Data Source=:memory:", maxPoolSize: 1);
        var first = pool.Acquire();
        try
        {
            first.Execute("CREATE TABLE Test(Value INTEGER)");
            first.Execute("BEGIN");
            first.Execute("INSERT INTO Test VALUES (1)");
        }
        finally
        {
            pool.Release(first);
        }
        var next = pool.Acquire();
        try
        {
            Assert.That(next, Is.SameAs(first));
            Assert.That(next.ExecuteScalar<int>("SELECT COUNT(*) FROM Test"), Is.Zero);
        }
        finally
        {
            pool.Release(next);
        }
    }

    [Test]
    public void Pool_PreservesTypedConnectionOptions()
    {
        var options = new SQLiteConnectionString(":memory:", SQLiteOpenFlags.Create | SQLiteOpenFlags.ReadWrite, storeDateTimeAsTicks: false);
        using var pool = options.CreatePool(maxPoolSize: 1);
        var connection = pool.Acquire();
        try
        {
            Assert.That(connection.StoreDateTimeAsTicks, Is.False);
        }
        finally
        {
            pool.Release(connection);
        }
    }

    [Test]
    public void Pool_ReturnOfIdleOrForeignConnectionDoesNotDisposeIt()
    {
        using var pool = new SQLiteConnectionPool(":memory:", maxPoolSize: 1);
        using var foreign = new SQLiteConnection(":memory:");
        var first = pool.Acquire();
        pool.Release(first);
        pool.Release(first);
        pool.Release(foreign);
        Assert.That(foreign.ExecuteScalar<int>("SELECT 1"), Is.EqualTo(1));

        var next = pool.Acquire();
        try
        {
            Assert.That(next, Is.SameAs(first));
            Assert.That(pool.TotalCreated, Is.EqualTo(1));
            Assert.That(next.ExecuteScalar<int>("SELECT 1"), Is.EqualTo(1));
        }
        finally
        {
            pool.Release(next);
        }
    }

    [Test]
    public async Task Pool_DisposalWakesWaitersAndClosesReturnedLease()
    {
        using var pool = new SQLiteConnectionPool(":memory:", maxPoolSize: 1);
        var first = pool.Acquire();
        var waiting = pool.AcquireAsync().AsTask();
        try
        {
            Assert.That(waiting.IsCompleted, Is.False);
            pool.Dispose();
            await Assert.ThrowsAsync<ObjectDisposedException>(async () => await waiting.WaitAsync(TimeSpan.FromSeconds(5)));
            // Disposal does not close a database during the borrower's active lease.
            Assert.That(first.ExecuteScalar<int>("SELECT 1"), Is.EqualTo(1));
        }
        finally
        {
            pool.Release(first);
        }
        Assert.That(pool.TotalDisposed, Is.EqualTo(1));
        Assert.That(pool.AvailableCount, Is.Zero);
        Assert.That(pool.InUseCount, Is.Zero);
    }

    [Test]
    public void Pool_ReusesTheMostRecentlyReturnedConnection()
    {
        using var pool = new SQLiteConnectionPool(":memory:", maxPoolSize: 2);
        var a = pool.Acquire();
        var b = pool.Acquire();
        pool.Release(a);
        pool.Release(b);

        var next = pool.Acquire();
        try
        {
            Assert.That(next, Is.SameAs(b), "the warmest connection is reused first");
        }
        finally
        {
            pool.Release(next);
        }
    }

    [Test]
    public async Task Pool_ClosesIdleConnectionsAfterAShortIdleTimeout()
    {
        using var pool = new SQLiteConnectionPool(":memory:", maxPoolSize: 3, idleTimeout: TimeSpan.FromMilliseconds(100));
        var leases = new[] { pool.Acquire(), pool.Acquire(), pool.Acquire() };
        foreach (var lease in leases) pool.Release(lease);
        Assert.That(pool.AvailableCount, Is.EqualTo(3));

        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (pool.AvailableCount > 0 && DateTime.UtcNow < deadline)
            await Task.Delay(25);

        Assert.That(pool.AvailableCount, Is.Zero);
        Assert.That(pool.TotalDisposed, Is.EqualTo(3));
    }

    [Test]
    public async Task Pool_SurplusConnectionsFromABurstExpireUnderSteadyLightUse()
    {
        // With round-robin reuse every connection stayed "recently used" and none ever expired.
        using var pool = new SQLiteConnectionPool(":memory:", maxPoolSize: 3, idleTimeout: TimeSpan.FromMilliseconds(200));
        var burst = new[] { pool.Acquire(), pool.Acquire(), pool.Acquire() };
        foreach (var lease in burst) pool.Release(lease);

        SQLiteConnection? used = null;
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (pool.TotalDisposed < 2 && DateTime.UtcNow < deadline)
        {
            var lease = pool.Acquire();
            used ??= lease;
            Assert.That(lease, Is.SameAs(used), "light use keeps reusing one connection");
            Assert.That(lease.ExecuteScalar<int>("select 1"), Is.EqualTo(1));
            pool.Release(lease);
            await Task.Delay(20);
        }

        Assert.That(pool.TotalDisposed, Is.EqualTo(2));
        Assert.That(pool.AvailableCount, Is.EqualTo(1));
        Assert.That(used!.ExecuteScalar<int>("select 1"), Is.EqualTo(1));
    }

    [Test]
    public void Pool_ReleaseOfAConnectionItsBorrowerClosed_FreesTheLease()
    {
        using var pool = new SQLiteConnectionPool(":memory:", maxPoolSize: 1);
        var lease = pool.Acquire();
        lease.Dispose();
        pool.Release(lease);

        Assert.That(pool.InUseCount, Is.Zero);
        Assert.That(pool.AvailableCount, Is.Zero);
        Assert.That(pool.TotalDisposed, Is.EqualTo(1));

        // The only lease slot is free again, so this does not wait.
        var next = pool.Acquire();
        try
        {
            Assert.That(next, Is.Not.SameAs(lease));
            Assert.That(next.ExecuteScalar<int>("select 1"), Is.EqualTo(1));
        }
        finally
        {
            pool.Release(next);
        }
    }

    [Test]
    public async Task Pool_IdleCleanupClosesTheNativeConnections()
    {
        using var pool = new SQLiteConnectionPool(":memory:", maxPoolSize: 2, idleTimeout: TimeSpan.FromMilliseconds(50));
        var leases = new[] { pool.Acquire(), pool.Acquire() };
        foreach (var lease in leases) pool.Release(lease);

        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (pool.TotalDisposed < 2 && DateTime.UtcNow < deadline)
            await Task.Delay(25);

        Assert.That(pool.TotalDisposed, Is.EqualTo(2));
        foreach (var lease in leases)
            Assert.Throws(Is.InstanceOf<Exception>(), () => lease.ExecuteScalar<int>("select 1"));
    }

    [Test]
    public void Pool_DisposeClosesIdleConnections()
    {
        var pool = new SQLiteConnectionPool(":memory:", maxPoolSize: 2);
        var leases = new[] { pool.Acquire(), pool.Acquire() };
        foreach (var lease in leases) pool.Release(lease);

        pool.Dispose();

        Assert.That(pool.AvailableCount, Is.Zero);
        Assert.That(pool.TotalDisposed, Is.EqualTo(2));
        foreach (var lease in leases)
            Assert.Throws(Is.InstanceOf<Exception>(), () => lease.ExecuteScalar<int>("select 1"));
        Assert.Throws<ObjectDisposedException>(() => pool.Acquire());
    }

    [Test]
    public async Task Pool_ConcurrentLeasesWithLeftoverTransactions_StayConsistent()
    {
        // Leases race each other, the idle cleanup and returns that must roll back a raw BEGIN.
        // Every lease handed out is back in autocommit, at most MaxPoolSize connections are live,
        // and afterwards the counters agree with the idle list.
        var path = Path.Combine(Path.GetTempPath(), $"nkkin-pool-{Guid.NewGuid():N}.db");
        try
        {
            using (var setup = new SQLiteConnection(path))
            {
                // WAL keeps commits cheap on slow CI disks (Windows runners in particular).
                setup.ExecuteScalar<string>("PRAGMA journal_mode=WAL");
                setup.Execute("CREATE TABLE Hits(Value INTEGER)");
            }

            using var pool = new SQLiteConnectionPool(path, maxPoolSize: 3, idleTimeout: TimeSpan.FromMilliseconds(50));
            var maxLive = 0;
            var workers = Enumerable.Range(0, 8).Select(worker => Task.Run(async () =>
            {
                for (var i = 0; i < 80; i++)
                {
                    var lease = await pool.AcquireAsync();
                    try
                    {
                        // Writers queue on the database lock; the default 1 s wait is too short on a
                        // slow runner, and a busy error here would say nothing about the pool.
                        lease.Connection.BusyTimeout = TimeSpan.FromSeconds(30);
                        var live = pool.TotalCreated - pool.TotalDisposed;
                        InterlockedMax(ref maxLive, live);
                        // A rollback left behind by an earlier borrower would make this BEGIN fail.
                        lease.Connection.Execute("BEGIN IMMEDIATE");
                        lease.Connection.Execute("INSERT INTO Hits VALUES (1)");
                        if ((worker + i) % 2 == 0)
                            lease.Connection.Execute("COMMIT");
                        // Otherwise the transaction is left open for the pool to roll back.
                    }
                    finally
                    {
                        await pool.ReleaseAsync(lease);
                    }

                    if (i % 20 == 0)
                        await Task.Delay(60);
                }
            })).ToArray();
            await Task.WhenAll(workers);

            Assert.That(pool.InUseCount, Is.Zero);
            Assert.That(maxLive, Is.LessThanOrEqualTo(3));
            Assert.That(pool.TotalCreated - pool.TotalDisposed, Is.EqualTo(pool.AvailableCount));

            var check = pool.Acquire();
            try
            {
                // Only the committed half of the 8 x 80 inserts is in the table.
                Assert.That(check.ExecuteScalar<int>("SELECT COUNT(*) FROM Hits"), Is.EqualTo(320));
            }
            finally
            {
                pool.Release(check);
            }
        }
        finally
        {
            foreach (var file in new[] { path, path + "-wal", path + "-shm", path + "-journal" })
            {
                try { File.Delete(file); }
                catch (IOException) { } // A temp file; Windows can hold it a moment longer.
            }
        }

        static void InterlockedMax(ref int target, int value)
        {
            int current;
            while (value > (current = Volatile.Read(ref target))
                && Interlocked.CompareExchange(ref target, value, current) != current)
            {
            }
        }
    }
}
