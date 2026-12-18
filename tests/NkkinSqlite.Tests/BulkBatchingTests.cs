using NUnit.Framework;

namespace NkkinSqlite.Tests;

/// <summary>Multi-row InsertAll / UpdateAll: ids, fallbacks, errors and events match row-by-row behaviour.</summary>
[TestFixture]
public class BulkBatchingTests
{
    public class Auto
    {
        [PrimaryKey, AutoIncrement]
        public int Id { get; set; }
        [NotNull]
        public string? Name { get; set; }
        public int Value { get; set; }
    }

    public class Keyed
    {
        [PrimaryKey]
        public int Id { get; set; }
        public string? Name { get; set; }
    }

    public class GuidKeyed
    {
        [PrimaryKey, AutoIncrement]
        public Guid Id { get; set; }
        public string? Name { get; set; }
    }

    private static List<Auto> Make(int n, int offset = 0) =>
        Enumerable.Range(1, n).Select(i => new Auto { Name = "a" + (i + offset), Value = i + offset }).ToList();

    [TestCase(2)]
    [TestCase(50)]
    [TestCase(123)]   // full batches + power-of-two tails + single row
    [TestCase(1000)]
    public void InsertAll_AssignsTheDatabaseIds(int n)
    {
        using var db = new SQLiteConnection(":memory:");
        db.CreateTable<Auto>();
        db.Insert(new Auto { Name = "first" });
        var rows = Make(n);
        Assert.That(db.InsertAll(rows), Is.EqualTo(n));

        var stored = db.Query<Auto>("SELECT * FROM Auto WHERE Id > 1 ORDER BY Id");
        Assert.That(stored.Select(r => (r.Id, r.Name)), Is.EqualTo(rows.Select(r => (r.Id, r.Name))));
        Assert.That(rows.Select(r => r.Id).Distinct().Count(), Is.EqualTo(n));
    }

    [Test]
    public void InsertAll_NotNullViolation_SameExceptionAndRollback()
    {
        using var db = new SQLiteConnection(":memory:");
        db.CreateTable<Auto>();
        var rows = Make(80);
        rows[63].Name = null;
        var ex = Assert.Throws<NotNullConstraintViolationException>(() => db.InsertAll(rows));
        Assert.That(ex!.Message, Does.Contain("Name"));
        Assert.That(db.ExecuteScalar<int>("SELECT count(*) FROM Auto"), Is.EqualTo(0));
    }

    [Test]
    public void InsertAll_OutsideTransaction_KeepsRowByRowAutocommit()
    {
        using var db = new SQLiteConnection(":memory:");
        db.CreateTable<Auto>();
        var rows = Make(10);
        rows[6].Name = null;
        Assert.Throws<NotNullConstraintViolationException>(() => db.InsertAll(rows, runInTransaction: false));
        Assert.That(db.ExecuteScalar<int>("SELECT count(*) FROM Auto"), Is.EqualTo(6)); // rows before the failure stay
    }

    [Test]
    public void InsertAll_TableWithoutAutoincrementKeyword_OrWithTrigger_StillCorrect()
    {
        using var db = new SQLiteConnection(":memory:");
        db.Execute("CREATE TABLE Auto(Id INTEGER PRIMARY KEY, Name TEXT NOT NULL, Value INTEGER)"); // rowid alias only
        var rows = Make(70);
        db.InsertAll(rows);
        Assert.That(db.Query<Auto>("SELECT * FROM Auto ORDER BY Id").Select(r => (r.Id, r.Name)), Is.EqualTo(rows.Select(r => (r.Id, r.Name))));

        db.Execute("CREATE TABLE Audit(n INTEGER)");
        db.Execute("CREATE TRIGGER t AFTER INSERT ON Auto BEGIN INSERT INTO Audit VALUES (new.Id); END");
        var more = Make(30, 100);
        db.InsertAll(more);
        Assert.That(db.Query<Auto>("SELECT * FROM Auto WHERE Id > 70 ORDER BY Id").Select(r => (r.Id, r.Name)), Is.EqualTo(more.Select(r => (r.Id, r.Name))));
        Assert.That(db.ExecuteScalar<int>("SELECT count(*) FROM Audit"), Is.EqualTo(30));
    }

    [Test]
    public void InsertAll_MixedTypes_AutoGuid_AndReplace()
    {
        using var db = new SQLiteConnection(":memory:");
        db.CreateTable<Auto>();
        db.CreateTable<Keyed>();
        db.CreateTable<GuidKeyed>();
        var mixed = new List<object>();
        for (var i = 0; i < 60; i++)
        {
            mixed.Add(new Auto { Name = "m" + i });
            if (i % 3 == 0)
                mixed.Add(new Keyed { Id = i, Name = "k" + i });
        }
        mixed.AddRange(Enumerable.Range(0, 40).Select(i => new GuidKeyed { Name = "g" + i }));
        Assert.That(db.InsertAll(mixed), Is.EqualTo(120));
        Assert.That(db.Table<GuidKeyed>().ToList().Select(g => g.Id).Distinct().Count(), Is.EqualTo(40));
        Assert.That(mixed.OfType<GuidKeyed>().All(g => g.Id != Guid.Empty), Is.True);

        var replace = Enumerable.Range(0, 70).Select(i => new Keyed { Id = i, Name = "r" + i }).ToList();
        Assert.That(db.InsertOrReplaceAll(replace), Is.EqualTo(70));
        Assert.That(db.Table<Keyed>().Count(), Is.EqualTo(70));
        Assert.That(db.Find<Keyed>(3)!.Name, Is.EqualTo("r3"));
    }

    [Test]
    public void BulkOperations_RaiseOneEventPerRow()
    {
        using var db = new SQLiteConnection(":memory:");
        db.CreateTable<Auto>();
        var events = 0;
        db.TableChanged += (_, e) => events++;
        var rows = Make(75);
        db.InsertAll(rows);
        Assert.That(events, Is.EqualTo(75));
        events = 0;
        db.UpdateAll(rows);
        Assert.That(events, Is.EqualTo(75));
    }

    [Test]
    public void UpdateAll_CountsMissingRows_AndAppliesValues()
    {
        using var db = new SQLiteConnection(":memory:");
        db.CreateTable<Auto>();
        var rows = Make(130);
        db.InsertAll(rows);
        foreach (var r in rows)
            r.Value *= 10;
        rows.Add(new Auto { Id = 99_999, Name = "missing" }); // not in the table: counts 0, as Update does
        Assert.That(db.UpdateAll(rows), Is.EqualTo(130));
        Assert.That(db.ExecuteScalar<long>("SELECT sum(Value) FROM Auto"), Is.EqualTo(Enumerable.Range(1, 130).Sum() * 10L));
    }

    [Test]
    public void UpdateAll_RepeatedKeys_LastWriteWins()
    {
        using var db = new SQLiteConnection(":memory:");
        db.CreateTable<Keyed>();
        db.InsertAll(Enumerable.Range(1, 10).Select(i => new Keyed { Id = i, Name = "x" }));
        var updates = new List<Keyed>();
        for (var round = 0; round < 6; round++)
            updates.AddRange(Enumerable.Range(1, 10).Select(i => new Keyed { Id = i, Name = $"v{round}-{i}" }));
        Assert.That(db.UpdateAll(updates), Is.EqualTo(60)); // same count as 60 single updates
        Assert.That(db.Table<Keyed>().OrderBy(k => k.Id).ToList().Select(k => k.Name),
            Is.EqualTo(Enumerable.Range(1, 10).Select(i => $"v5-{i}")));
    }

    [Test]
    public void UpdateAll_NotNullViolation_RollsBack()
    {
        using var db = new SQLiteConnection(":memory:");
        db.CreateTable<Auto>();
        var rows = Make(60);
        db.InsertAll(rows);
        foreach (var r in rows)
            r.Value = -1;
        rows[40].Name = null;
        Assert.Throws<NotNullConstraintViolationException>(() => db.UpdateAll(rows));
        Assert.That(db.ExecuteScalar<int>("SELECT count(*) FROM Auto WHERE Value = -1"), Is.EqualTo(0));
    }

    [Test]
    public void Update_CompiledBinder_AllColumnKinds()
    {
        using var db = new SQLiteConnection(":memory:");
        db.CreateTable<RowReaderPoolTests.Person>();
        var p = new RowReaderPoolTests.Person { Id = 1, Name = "a", Age = 3, Born = new DateTime(2000, 1, 2), Photo = [9] };
        db.Insert(p);
        p.Name = null;
        p.Age = 4;
        p.Born = new DateTime(2001, 3, 4);
        p.Photo = null;
        Assert.That(db.Update(p), Is.EqualTo(1));
        var back = db.Get<RowReaderPoolTests.Person>(1);
        Assert.That((back.Name, back.Age, back.Born, back.Photo), Is.EqualTo(((string?)null, 4, new DateTime(2001, 3, 4), (byte[]?)null)));
    }
}
