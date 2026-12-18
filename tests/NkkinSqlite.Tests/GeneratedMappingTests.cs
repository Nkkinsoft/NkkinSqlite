using NUnit.Framework;

namespace NkkinSqlite.Tests;

public enum GenKind { None, Alpha, Beta }

/// <summary>Entity mapped by the source generator ([GenerateTableMapping]).</summary>
[GenerateTableMapping]
public class GenEntity
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }
    public string? Name { get; set; }
    public int? Maybe { get; set; }
    public long Big { get; set; }
    public double Score { get; set; }
    public bool Flag { get; set; }
    public DateTime When { get; set; }
    public TimeSpan Span { get; set; }
    public GenKind Kind { get; set; }
    public Guid Key { get; set; }
    public byte[]? Data { get; set; }
    public decimal Price { get; set; }
    public int Initialized { get; set; } = 7;
}

/// <summary>Source generator: registration via module initializer and typed (AOT) column readers.</summary>
[TestFixture]
[NonParallelizable]
public class GeneratedMappingTests
{
    [Test]
    public void GeneratedMapping_IsRegisteredAndImplementsTheTypedReader()
    {
        var generated = typeof(GenEntity).Assembly.GetType("NkkinSqlite.Tests.GenEntityTableMapping");
        Assert.That(generated, Is.Not.Null, "the generator ran");
        Assert.That(typeof(ISQLiteGeneratedMapping).IsAssignableFrom(generated), Is.True);
        var registration = typeof(GenEntity).Assembly.GetType("NkkinSqlite.Generated.NkkinSqliteGeneratedMappingRegistration");
        Assert.That(registration, Is.Not.Null, "module-initializer registration emitted");
    }

    [Test]
    public void GeneratedReaders_ColumnsOutOfOrderAndUnmapped()
    {
        using var db = new SQLiteConnection(":memory:");
        db.CreateTable<GenEntity>();
        db.Insert(new GenEntity { Name = "x", Big = 42, When = new DateTime(2020, 5, 6), Maybe = 3 });
        try
        {
            AppContext.SetSwitch("NkkinSqlite.ForceGeneratedReaders", true);
            var row = db.Query<GenEntity>("SELECT 'extra' AS Unmapped, \"When\", Big, Name, Maybe FROM GenEntity").Single();
            Assert.That((row.Name, row.Big, row.When, row.Maybe, row.Id, row.Initialized),
                Is.EqualTo(("x", 42L, new DateTime(2020, 5, 6), (int?)3, 0, 7)));
        }
        finally
        {
            AppContext.SetSwitch("NkkinSqlite.ForceGeneratedReaders", false);
        }
    }

    [Test]
    public void GeneratedMapping_UsesCompiledPathsUnderJit_InsertUpdateRead()
    {
        using var db = new SQLiteConnection(":memory:");
        db.CreateTable<GenEntity>();
        var rows = Enumerable.Range(0, 120).Select(i => new GenEntity { Name = "n" + i, Big = i, Kind = GenKind.Beta }).ToList();
        db.InsertAll(rows);
        Assert.That(rows.Select(r => r.Id), Is.EqualTo(Enumerable.Range(1, 120)));
        foreach (var r in rows)
            r.Big *= 2;
        Assert.That(db.UpdateAll(rows), Is.EqualTo(120));
        Assert.That(db.Table<GenEntity>().Where(x => x.Big == 238).Single().Name, Is.EqualTo("n119"));
        Assert.That(db.Find<GenEntity>(5)!.Kind, Is.EqualTo(GenKind.Beta));
    }

    [Test]
    public void GeneratedReaders_ProduceTheSameObjectsAsCompiledReaders()
    {
        using var db = new SQLiteConnection(":memory:");
        db.CreateTable<GenEntity>();
        var key = Guid.NewGuid();
        db.InsertAll(new[]
        {
            new GenEntity { Name = "a", Maybe = 5, Big = long.MaxValue, Score = 1.5, Flag = true, When = new DateTime(2024, 1, 2, 3, 4, 5),
                            Span = TimeSpan.FromMinutes(90), Kind = GenKind.Beta, Key = key, Data = [1, 2], Price = 9.5m },
            new GenEntity { Name = null, Maybe = null, Flag = false },
        });
        db.Execute("UPDATE GenEntity SET Initialized = NULL WHERE Id = 2");

        List<GenEntity> compiled, generated;
        try
        {
            compiled = db.Query<GenEntity>("SELECT * FROM GenEntity ORDER BY Id");
            AppContext.SetSwitch("NkkinSqlite.ForceGeneratedReaders", true);
            generated = db.Query<GenEntity>("SELECT * FROM GenEntity ORDER BY Id /* generated */");
        }
        finally
        {
            AppContext.SetSwitch("NkkinSqlite.ForceGeneratedReaders", false);
        }

        for (var i = 0; i < 2; i++)
        {
            var c = compiled[i];
            var g = generated[i];
            Assert.That(
                (g.Id, g.Name, g.Maybe, g.Big, g.Score, g.Flag, g.When, g.Span, g.Kind, g.Key, g.Price, g.Initialized),
                Is.EqualTo((c.Id, c.Name, c.Maybe, c.Big, c.Score, c.Flag, c.When, c.Span, c.Kind, c.Key, c.Price, c.Initialized)));
            Assert.That(g.Data, Is.EqualTo(c.Data));
        }
        Assert.That(generated[0].Key, Is.EqualTo(key));
        Assert.That(generated[0].Kind, Is.EqualTo(GenKind.Beta));
        Assert.That(generated[1].Initialized, Is.EqualTo(7), "NULL leaves initializers untouched");
        Assert.That(generated[1].Name, Is.Null);
    }
}
