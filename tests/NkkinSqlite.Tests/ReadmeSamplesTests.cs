using System.Diagnostics.Metrics;
using NUnit.Framework;

namespace NkkinSqlite.Tests;

// Every code sample in README.md lives here too, so the documentation is compiled and run with the test suite.
// When you change a sample in the README, change it here (and the other way round).
[TestFixture]
public class ReadmeSamplesTests
{
    [Table("customers")]
    public class Customer
    {
        [PrimaryKey, AutoIncrement]
        public int Id { get; set; }

        [MaxLength(100), NotNull, Indexed]
        public string Name { get; set; } = "";

        [Unique, Collation("NOCASE")]
        public string? Email { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public Tier Tier { get; set; }

        [Ignore]
        public string DisplayName => $"{Name} <{Email}>";
    }

    [StoreAsText]                             // stored as 'Pro' instead of 1
    public enum Tier { Free, Pro, Enterprise }

    public class Order
    {
        [PrimaryKey, AutoIncrement]
        public int Id { get; set; }

        [Indexed, ForeignKey(ReferencedTable = "customers", ReferencedColumn = "Id", OnDelete = "CASCADE")]
        public int CustomerId { get; set; }

        [Check("Total >= 0")]
        public decimal Total { get; set; }
    }

    public class Document
    {
        [PrimaryKey, AutoIncrement]
        public int Id { get; set; }
        public string Title { get; set; } = "";
        public byte[]? Embedding { get; set; }
        public byte[]? Content { get; set; }
    }

    public record CustomerSummary(int Id, string Name);

    private string _dir = "";

    [SetUp]
    public void SetUp() => Directory.CreateDirectory(_dir = Path.Combine(Path.GetTempPath(), "readme-" + Guid.NewGuid().ToString("N")));

    [TearDown]
    public void TearDown()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [Test]
    public void QuickStart_Sync()
    {
        using var db = new SQLiteConnection(Path.Combine(_dir, "app.db"));
        db.CreateTable<Customer>();

        var ada = new Customer { Name = "Ada", Email = "ada@example.com", Tier = Tier.Pro };
        db.Insert(ada);                       // ada.Id is filled in

        var pros = db.Table<Customer>()
                     .Where(c => c.Tier == Tier.Pro && c.Name.StartsWith("A"))
                     .OrderBy(c => c.Name)
                     .ToList();

        ada.Email = "ada@lovelace.dev";
        db.Update(ada);

        var same = db.Get<Customer>(ada.Id);  // throws if missing; Find<T> returns null instead
        db.Delete(same);

        Assert.That(pros, Has.Count.EqualTo(1));
        Assert.That(db.Table<Customer>().Count(), Is.EqualTo(0));
    }

    [Test]
    public async Task QuickStart_Async()
    {
        await using var db = new SQLiteAsyncConnection(Path.Combine(_dir, "app.db"));
        await db.CreateTableAsync<Customer>();

        await db.InsertAsync(new Customer { Name = "Grace", Tier = Tier.Enterprise });

        var customer = await db.FindAsync<Customer>(c => c.Name == "Grace");
        var all = await db.Table<Customer>().Where(c => c.Tier != Tier.Free).ToListAsync(db);
        var count = await db.Table<Customer>().CountAsync(db);

        Assert.That(customer, Is.Not.Null);
        Assert.That(all, Has.Count.EqualTo(1));
        Assert.That(count, Is.EqualTo(1));
    }

    [Test]
    public void Linq()
    {
        using var db = new SQLiteConnection(":memory:");
        db.CreateTable<Customer>();
        db.InsertAll(new[] { new Customer { Name = "Ada", Tier = Tier.Pro }, new Customer { Name = "Linus" } });

        int[] ids = [1, 2, 3];
        var tiers = new[] { Tier.Pro, Tier.Enterprise };
        string? search = "a";

        var page = db.Table<Customer>()
            .Where(c => ids.Contains(c.Id) && tiers.Contains(c.Tier))
            .Where(c => search == null || c.Name.ToLower().Contains(search))
            .OrderByDescending(c => c.CreatedAt).ThenBy(c => c.Name)
            .Skip(0).Take(20)
            .ToList();

        var first = db.Table<Customer>().FirstOrDefault(c => c.Email == null);
        var exists = db.Table<Customer>().Any(c => c.Name.Length > 3);
        var removed = db.Table<Customer>().Delete(c => c.Tier == Tier.Free);

        var (sql, args) = db.Table<Customer>().Where(c => c.Id == 42).ToSqlWithArgs();

        Assert.That(page, Has.Count.EqualTo(1));
        Assert.That(first, Is.Not.Null);
        Assert.That(exists, Is.True);
        Assert.That(removed, Is.EqualTo(1));
        Assert.That(sql, Does.Contain("?"));
        Assert.That(args, Is.EqualTo(new object[] { 42 }));
    }

    [Test]
    public void Sql()
    {
        using var db = new SQLiteConnection(":memory:");
        db.CreateTable<Customer>();
        db.Insert(new Customer { Name = "Ada" });

        // Classic positional parameters.
        var byName = db.Query<Customer>("SELECT * FROM customers WHERE Name = ?", "Ada");
        var total = db.ExecuteScalar<int>("SELECT count(*) FROM customers");

        // Interpolated SQL: every {value} becomes a bound parameter (injection-safe, no allocations);
        // {name:id} writes a quoted identifier.
        var name = "Ada";
        var table = "customers";
        var rows = db.QuerySql<Customer>($"SELECT * FROM {table:id} WHERE Name = {name}");
        db.ExecuteSql($"UPDATE customers SET Tier = {nameof(Tier.Pro)} WHERE Name = {name}");

        // Row readers: map straight from the statement into any type, no reflection, no intermediate objects.
        var summaries = db.Query("SELECT Id, Name FROM customers WHERE Tier = ?",
            static row => new CustomerSummary(row.GetInt32(0), row.GetString(1) ?? string.Empty), "Pro");

        // Prepared statements: prepare once, bind with real types (no boxing), run many times.
        using var lookup = db.Prepare("SELECT Name FROM customers WHERE Id = ?");
        var found = lookup.Bind(1, 1).ExecuteScalar<string>();

        Assert.That(byName, Has.Count.EqualTo(1));
        Assert.That(total, Is.EqualTo(1));
        Assert.That(rows, Has.Count.EqualTo(1));
        Assert.That(summaries.Single().Name, Is.EqualTo("Ada"));
        Assert.That(found, Is.EqualTo("Ada"));
    }

    // Create compiled queries once (for example as static fields) and reuse them.
    private static readonly SQLiteCompiledQuery<int, Customer?> CustomerById =
        SQLiteCompiledQuery.Create((SQLiteConnection db, int id) =>
            db.Table<Customer>().Where(c => c.Id == id).FirstOrDefault());

    private static readonly SQLiteCompiledQuery<Tier, int, List<Customer>> TopByTier =
        SQLiteCompiledQuery.Create((SQLiteConnection db, Tier tier, int take) =>
            db.Table<Customer>().Where(c => c.Tier == tier).OrderBy(c => c.Name).Take(take).ToList());

    [Test]
    public async Task CompiledQueries()
    {
        using var db = new SQLiteConnection(Path.Combine(_dir, "app.db"));
        db.CreateTable<Customer>();
        db.Insert(new Customer { Name = "Ada", Tier = Tier.Pro });

        var ada = CustomerById.Invoke(db, 1);
        var pros = TopByTier.Invoke(db, Tier.Pro, 10);

        await using var asyncDb = new SQLiteAsyncConnection(db);
        var again = await CustomerById.InvokeAsync(asyncDb, 1);

        Assert.That(ada?.Name, Is.EqualTo("Ada"));
        Assert.That(pros, Has.Count.EqualTo(1));
        Assert.That(again?.Name, Is.EqualTo("Ada"));
    }

    [Test]
    public void BulkAndTransactions()
    {
        using var db = new SQLiteConnection(":memory:");
        db.CreateTable<Customer>();

        var customers = Enumerable.Range(1, 1000).Select(i => new Customer { Name = $"c{i}" }).ToList();
        db.InsertAll(customers);              // one transaction, up to 50 rows per statement, ids written back
        foreach (var c in customers) c.Tier = Tier.Pro;
        db.UpdateAll(customers);

        db.RunInTransaction(() =>
        {
            db.Insert(new Customer { Name = "inside" });
            db.Execute("UPDATE customers SET Tier = ? WHERE Name = ?", "Enterprise", "inside");
        });                                   // committed; rolled back if the delegate throws

        var savepoint = db.CreateSavepoint();
        db.Insert(new Customer { Name = "maybe" });
        db.RollbackToSavepoint(savepoint);
        db.ReleaseSavepoint(savepoint);

        Assert.That(customers[^1].Id, Is.EqualTo(1000));
        Assert.That(db.Table<Customer>().Count(), Is.EqualTo(1001));
    }

    [Test]
    public async Task ReadPoolAndStreaming()
    {
        var path = Path.Combine(_dir, "app.db");
        await using var db = new SQLiteAsyncConnection(path);
        await db.ApplyPerformanceProfileAsync(SQLitePerformanceProfile.Balanced);   // WAL, synchronous=NORMAL, ...
        await db.EnableReadPoolAsync(maxReaders: 4);                                 // reads run beside writes
        await db.CreateTableAsync<Customer>();
        await db.InsertAllAsync(Enumerable.Range(1, 100).Select(i => new Customer { Name = $"c{i}" }));

        var seen = 0;
        await foreach (var customer in db.QueryStreamAsync<Customer>("SELECT * FROM customers ORDER BY Id"))
            seen++;                                                                  // rows are read as you go

        await foreach (var c in db.Table<Customer>().Where(c => c.Id > 90).ToAsyncEnumerable(db))
            seen++;

        Assert.That(seen, Is.EqualTo(110));
    }

    [Test]
    public void BlobsAndVectors()
    {
        using var db = new SQLiteConnection(":memory:");
        db.CreateTable<Document>();

        var doc = new Document { Title = "intro", Content = new byte[64 * 1024], Embedding = SQLiteVector.ToBlob([0.1f, 0.9f, 0.0f]) };
        db.Insert(doc);
        db.Insert(new Document { Title = "other", Embedding = SQLiteVector.ToBlob([0.9f, 0.1f, 0.0f]) });

        // Stream a BLOB without loading it into memory.
        using (var blob = db.OpenBlob<Document>(d => d.Content, doc.Id, writable: true))
        {
            blob.Write("hello"u8);
            blob.Position = 0;
            var buffer = new byte[5];
            blob.ReadExactly(buffer);
        }

        // Nearest neighbours over float32 BLOBs (SIMD cosine / dot / L2), optionally filtered with LINQ.
        db.EnableVectorFunctions();
        var nearest = db.VectorSearch<Document>(d => d.Embedding, [0.0f, 1.0f, 0.0f], k: 5,
            metric: SQLiteVectorMetric.Cosine, filter: d => d.Title != "draft");

        Assert.That(nearest[0].Item.Title, Is.EqualTo("intro"));
    }

    [Test]
    public void ToolsAndDiagnostics()
    {
        var path = Path.Combine(_dir, "app.db");
        using var db = new SQLiteConnection(path);
        db.ApplyPerformanceProfile(SQLitePerformanceProfile.Balanced);
        db.CreateTable<Customer>();
        db.Insert(new Customer { Name = "Ada" });

        db.Backup(Path.Combine(_dir, "backup.db"));
        db.ExportToJson(Path.Combine(_dir, "dump.json"));
        db.ExportTableToCsv("customers", Path.Combine(_dir, "customers.csv"));

        var migrations = new MigrationManager(db)
            .AddMigration(1, "add notes", "ALTER TABLE customers ADD COLUMN Notes TEXT", "ALTER TABLE customers DROP COLUMN Notes");
        var results = migrations.Migrate();

        var stats = db.GetStatistics();
        db.Optimize();                        // run before closing long-lived connections

        Assert.That(results, Has.Count.EqualTo(1));
        Assert.That(stats.StatementsPrepared, Is.GreaterThan(0));
        Assert.That(SQLiteMetrics.MeterName, Is.EqualTo("NkkinSqlite"));
    }
}
