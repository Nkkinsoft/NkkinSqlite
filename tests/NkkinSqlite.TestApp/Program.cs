using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NkkinSqlite;
using NkkinSqlite.Tests.Models;
using SQLitePCL;

/// <summary>
/// Test application demonstrating NkkinSqlite features
/// </summary>
public class Program
{
    public static async Task Main(string[] args)
    {
        // Initialize SQLitePCL
        Batteries.Init();

        Console.WriteLine("╔══════════════════════════════════════════════════════════════╗");
        Console.WriteLine("║           NkkinSqlite - Test Application                     ║");
        Console.WriteLine("║           Modern SQLite ORM for .NET 11+                     ║");
        Console.WriteLine("╚══════════════════════════════════════════════════════════════╝");
        Console.WriteLine();

        var dbPath = Path.Combine(Path.GetTempPath(), $"nkkin_demo_{Guid.NewGuid():N}.db");

        try
        {
            await RunSyncDemo(dbPath);
            await RunAsyncDemo(dbPath);
            await RunAdvancedDemo(dbPath);
        }
        finally
        {
            if (File.Exists(dbPath))
                File.Delete(dbPath);
        }

        Console.WriteLine();
        Console.WriteLine("✓ All demos completed successfully!");
    }

    private static async Task RunSyncDemo(string dbPath)
    {
        Console.WriteLine("┌──────────────────────────────────────────────────────────────┐");
        Console.WriteLine("│  SYNCHRONOUS API DEMO                                        │");
        Console.WriteLine("└──────────────────────────────────────────────────────────────┘");

        using var conn = new SQLiteConnection(dbPath);

        // Create tables
        Console.WriteLine("\n📋 Creating tables...");
        conn.CreateTable<SimpleEntity>();
        conn.CreateTable<OrderEntity>();
        conn.CreateTable<IndexedEntity>();

        // Insert entities
        Console.WriteLine("\n📝 Inserting entities...");
        var customer = new IndexedEntity
        {
            Email = "john@example.com",
            Name = "John Doe",
            Title = "Customer",
            RequiredField = "Required",
            Age = 30,
            IsActive = true,
            CreatedAt = DateTime.UtcNow
        };
        conn.Insert(customer);
        Console.WriteLine($"   Created customer: {customer.Name} (ID: {customer.Id})");

        var order1 = new OrderEntity
        {
            CustomerId = customer.Id,
            ProductName = "Laptop",
            Quantity = 1,
            UnitPrice = 999.99m,
            OrderDate = DateTime.UtcNow,
            Status = OrderStatus.Shipped
        };
        conn.Insert(order1);
        Console.WriteLine($"   Created order: {order1.ProductName} (ID: {order1.Id})");

        // Query with LINQ
        Console.WriteLine("\n🔍 Querying with LINQ...");
        var activeCustomers = conn.Table<IndexedEntity>().Where(c => c.IsActive).ToList();
        Console.WriteLine($"   Active customers: {activeCustomers.Count}");

        var shippedOrders = conn.Table<OrderEntity>()
            .Where(o => o.Status == OrderStatus.Shipped)
            .OrderByDescending(o => o.OrderDate)
            .ToList();
        Console.WriteLine($"   Shipped orders: {shippedOrders.Count}");

        // Raw SQL query
        Console.WriteLine("\n📊 Raw SQL query with JOIN...");
        var orderDetails = conn.Query<OrderEntity>(@"
            SELECT o.*, c.Name as CustomerName, c.Email as CustomerEmail
            FROM OrderEntity o
            INNER JOIN IndexedEntity c ON o.CustomerId = c.Id
            WHERE o.Status = ?", (int)OrderStatus.Shipped);

        foreach (var order in orderDetails)
        {
            Console.WriteLine($"   Order #{order.Id}: {order.ProductName} - ${order.UnitPrice} (Customer: John Doe)");
        }

        // Transaction demo
        Console.WriteLine("\n💾 Transaction demo...");
        conn.BeginTransaction();
        try
        {
            conn.Insert(new SimpleEntity { Name = "Tx Item 1", Age = 1, Score = 10, IsActive = true });
            conn.Insert(new SimpleEntity { Name = "Tx Item 2", Age = 2, Score = 20, IsActive = true });
            conn.Commit();
            Console.WriteLine("   Transaction committed successfully");
        }
        catch
        {
            conn.Rollback();
            Console.WriteLine("   Transaction rolled back");
        }

        // Table change notifications
        Console.WriteLine("\n🔔 Table change notifications...");
        conn.TableChanged += (sender, e) =>
        {
            Console.WriteLine($"   Table '{e.Table.TableName}' changed: {e.Action}");
        };

        conn.Insert(new SimpleEntity { Name = "Notification Test", Age = 99, Score = 99, IsActive = true });
    }

    private static async Task RunAsyncDemo(string dbPath)
    {
        Console.WriteLine("\n┌──────────────────────────────────────────────────────────────┐");
        Console.WriteLine("│  ASYNCHRONOUS API DEMO                                       │");
        Console.WriteLine("└──────────────────────────────────────────────────────────────┘");

        using var conn = new SQLiteAsyncConnection(dbPath);

        Console.WriteLine("\n📋 Creating tables (async)...");
        await conn.CreateTableAsync<SimpleEntity>();
        await conn.CreateTableAsync<OrderEntity>();

        Console.WriteLine("\n📝 Inserting entities (async)...");
        var entities = new List<SimpleEntity>();
        for (int i = 0; i < 10; i++)
        {
            entities.Add(new SimpleEntity { Name = $"Async Item {i}", Age = i, Score = i * 10, IsActive = true });
        }

        await conn.RunInTransactionAsync(async () =>
        {
            foreach (var e in entities)
            {
                await conn.InsertAsync(e);
            }
        });
        Console.WriteLine($"   Inserted {entities.Count} entities in transaction");

        Console.WriteLine("\n🔍 Querying (async)...");
        var activeItems = await conn.Table<SimpleEntity>().Where(e => e.IsActive).ToListAsync(conn);
        Console.WriteLine($"   Active items: {activeItems.Count}");

        var item = await conn.FindAsync<SimpleEntity>(5);
        Console.WriteLine($"   Found item #5: {item?.Name}");

        Console.WriteLine("\n📊 Raw SQL query (async)...");
        var results = await conn.QueryAsync<SimpleEntity>(
            "SELECT * FROM SimpleEntity WHERE Score > ? ORDER BY Score DESC LIMIT 3", 50);

        foreach (var r in results)
        {
            Console.WriteLine($"   {r.Name}: Score={r.Score}");
        }

        Console.WriteLine("\n💾 Async transaction with rollback...");
        try
        {
            await conn.RunInTransactionAsync(async () =>
            {
                await conn.InsertAsync(new SimpleEntity { Name = "Will Rollback", Age = 1, Score = 1, IsActive = true });
                throw new InvalidOperationException("Simulated error");
            });
        }
        catch (InvalidOperationException)
        {
            Console.WriteLine("   Transaction rolled back due to exception");
        }

        var count = await conn.Table<SimpleEntity>().CountAsync(conn);
        Console.WriteLine($"   Final count (should be 10): {count}");
    }

    private static async Task RunAdvancedDemo(string dbPath)
    {
        Console.WriteLine("\n┌──────────────────────────────────────────────────────────────┐");
        Console.WriteLine("│  ADVANCED FEATURES DEMO                                      │");
        Console.WriteLine("└──────────────────────────────────────────────────────────────┘");

        // DateTime handling
        Console.WriteLine("\n📅 DateTime handling (stored as ticks)...");
        using (var conn = new SQLiteConnection(dbPath, storeDateTimeAsTicks: true))
        {
            conn.CreateTable<FullEntity>();

            var dt = new DateTime(2024, 12, 25, 10, 30, 0, DateTimeKind.Utc);
            var entity = new FullEntity { DateTimeValue = dt, Name = "DateTime Test" };
            conn.Insert(entity);

            var found = conn.Get<FullEntity>(entity.Id);
            Console.WriteLine($"   Original: {dt:O}");
            Console.WriteLine($"   Retrieved: {found.DateTimeValue:O}");
            Console.WriteLine($"   Match: {found.DateTimeValue == dt}");
        }

        // Enum handling
        Console.WriteLine("\n🏷️ Enum handling...");
        using (var conn = new SQLiteConnection(dbPath))
        {
            conn.CreateTable<EnumEntity>();

            var entity = new EnumEntity { Status = OrderStatus.Delivered, TextEnum = StoreAsTextEnum.Value3 };
            conn.Insert(entity);

            var found = conn.Get<EnumEntity>(entity.Id);
            Console.WriteLine($"   Integer enum: {found.Status}");
            Console.WriteLine($"   Text enum: {found.TextEnum}");
        }

        // Nullable types
        Console.WriteLine("\n❓ Nullable types...");
        using (var conn = new SQLiteConnection(dbPath))
        {
            conn.CreateTable<NullableEntity>();

            var withValues = new NullableEntity
            {
                NullableString = "Has Value",
                NullableInt = 42,
                NullableDateTime = DateTime.UtcNow,
                NullableBool = true,
                NullableEnum = OrderStatus.Processing
            };
            conn.Insert(withValues);

            var withoutValues = new NullableEntity
            {
                NullableString = null,
                NullableInt = null,
                NullableDateTime = null,
                NullableBool = null,
                NullableEnum = null
            };
            conn.Insert(withoutValues);

            Console.WriteLine($"   With values: String={withValues.NullableString}, Int={withValues.NullableInt}");
            Console.WriteLine($"   Without values: String={withoutValues.NullableString}, Int={withoutValues.NullableInt}");
        }

        // Blob handling
        Console.WriteLine("\n💾 Blob handling...");
        using (var conn = new SQLiteConnection(dbPath))
        {
            conn.CreateTable<BlobEntity>();

            var blobData = "Binary data with \0 null bytes and unicode: こんにちは"u8.ToArray();
            var entity = new BlobEntity { Data = blobData, Description = "Test blob" };
            conn.Insert(entity);

            var found = conn.Get<BlobEntity>(entity.Id);
            var match = found.Data.SequenceEqual(blobData);
            Console.WriteLine($"   Blob size: {blobData.Length} bytes");
            Console.WriteLine($"   Data matches: {match}");
        }

        // GUID primary key
        Console.WriteLine("\n🔑 GUID primary key...");
        using (var conn = new SQLiteConnection(dbPath))
        {
            conn.CreateTable<GuidPkEntity>();

            var guid = Guid.NewGuid();
            var entity = new GuidPkEntity { Id = guid, Name = "GUID PK Entity" };
            conn.Insert(entity);

            var found = conn.Get<GuidPkEntity>(guid);
            Console.WriteLine($"   GUID: {found.Id}");
            Console.WriteLine($"   Name: {found.Name}");
        }

        // Auto GUID
        Console.WriteLine("\n🎲 Auto-generated GUID...");
        using (var conn = new SQLiteConnection(dbPath))
        {
            conn.CreateTable<AutoGuidEntity>();

            var entity = new AutoGuidEntity { Name = "Auto GUID Entity" };
            conn.Insert(entity);

            Console.WriteLine($"   Generated GUID: {entity.Id}");
            Console.WriteLine($"   Not empty: {entity.Id != Guid.Empty}");
        }

        // Custom table name
        Console.WriteLine("\n📝 Custom table name...");
        using (var conn = new SQLiteConnection(dbPath))
        {
            conn.CreateTable<CustomTableEntity>();

            var entity = new CustomTableEntity { Value = "Custom table" };
            conn.Insert(entity);

            var tableInfo = conn.GetTableInfo("custom_table_name");
            Console.WriteLine($"   Table exists: {tableInfo.Count > 0}");
        }

        // WAL mode
        Console.WriteLine("\n📖 Write-Ahead Logging (WAL)...");
        using (var conn = new SQLiteConnection(dbPath))
        {
            conn.EnableWriteAheadLogging();
            var journalMode = conn.ExecuteScalar<string>("PRAGMA journal_mode");
            Console.WriteLine($"   Journal mode: {journalMode}");
        }

        // Backup
        Console.WriteLine("\n💾 Database backup...");
        var backupPath = Path.Combine(Path.GetTempPath(), $"backup_{Guid.NewGuid():N}.db");
        try
        {
            using (var conn = new SQLiteConnection(dbPath))
            {
                conn.Backup(backupPath);
            }

            using (var backupConn = new SQLiteConnection(backupPath))
            {
                var count = backupConn.Table<SimpleEntity>().Count();
                Console.WriteLine($"   Backup created, entity count: {count}");
            }
        }
        finally
        {
            if (File.Exists(backupPath))
                File.Delete(backupPath);
        }

        Console.WriteLine("\n✅ Advanced features demo completed!");
    }
}