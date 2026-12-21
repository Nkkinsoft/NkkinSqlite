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

    [Test]
    public void GeneratedMapping_MultipleNullableValueTypes_AutoIncPk_InsertReplaceUpdateRead()
    {
        using var db = new SQLiteConnection(":memory:");
        db.CreateTable<GenNullableEntity>();

        var when = new DateTime(2026, 12, 21, 9, 30, 0, DateTimeKind.Utc);
        var span = TimeSpan.FromMinutes(37);
        var offset = new DateTimeOffset(2026, 12, 21, 9, 30, 0, TimeSpan.Zero);
        var guid = Guid.NewGuid();

        var populated = new GenNullableEntity
        {
            Count = 12,
            Big = 987_654_321_000L,
            Score = 4.25,
            Flag = true,
            Price = 12.5m,
            When = when,
            Duration = span,
            Offset = offset,
            Key = guid,
            Kind = GenKind.Alpha,
        };
        var empty = new GenNullableEntity();

        db.Insert(populated);
        db.Insert(empty);
        Assert.That(populated.Id, Is.EqualTo(1));
        Assert.That(empty.Id, Is.EqualTo(2));

        populated.Score = 8.75;
        populated.Duration = null;
        Assert.That(db.Update(populated), Is.EqualTo(1));

        empty.Count = 99;
        empty.When = when;
        Assert.That(db.InsertOrReplace(empty), Is.EqualTo(1));

        try
        {
            AppContext.SetSwitch("NkkinSqlite.ForceGeneratedReaders", true);
            var rows = db.Query<GenNullableEntity>("SELECT * FROM GenNullableEntity ORDER BY Id");
            Assert.That(rows, Has.Count.EqualTo(2));
            Assert.That((rows[0].Count, rows[0].Big, rows[0].Score, rows[0].Flag, rows[0].Price, rows[0].When, rows[0].Duration, rows[0].Offset, rows[0].Key, rows[0].Kind),
                Is.EqualTo(((int?)12, (long?)987_654_321_000L, (double?)8.75, (bool?)true, (decimal?)12.5m, (DateTime?)when, (TimeSpan?)null, (DateTimeOffset?)offset, (Guid?)guid, (GenKind?)GenKind.Alpha)));
            Assert.That((rows[1].Count, rows[1].Big, rows[1].Score, rows[1].Flag, rows[1].When, rows[1].Duration, rows[1].Key, rows[1].Kind),
                Is.EqualTo(((int?)99, (long?)null, (double?)null, (bool?)null, (DateTime?)when, (TimeSpan?)null, (Guid?)null, (GenKind?)null)));
        }
        finally
        {
            AppContext.SetSwitch("NkkinSqlite.ForceGeneratedReaders", false);
        }
    }

    [Test]
    public void GeneratedMapping_MultipleNullableValueTypes_ManualPk_InsertReplaceUpdateRead()
    {
        using var db = new SQLiteConnection(":memory:");
        db.CreateTable<GenNullableManualPkEntity>();

        var when = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);
        var span = TimeSpan.FromSeconds(95);

        var rows = new[]
        {
            new GenNullableManualPkEntity { Id = "k1", Count = 7, Score = 1.5, When = when, Duration = span },
            new GenNullableManualPkEntity { Id = "k2", Count = null, Score = null, When = null, Duration = null },
        };
        db.InsertAll(rows);

        rows[1].Count = 42;
        rows[1].Score = 3.25;
        Assert.That(db.UpdateAll(rows), Is.EqualTo(2));

        db.InsertOrReplace(new GenNullableManualPkEntity { Id = "k1", Count = null, Score = 9.5, When = null, Duration = span });

        var k1 = db.Get<GenNullableManualPkEntity>("k1");
        var k2 = db.Get<GenNullableManualPkEntity>("k2");
        Assert.That((k1.Count, k1.Score, k1.When, k1.Duration), Is.EqualTo(((int?)null, (double?)9.5, (DateTime?)null, (TimeSpan?)span)));
        Assert.That((k2.Count, k2.Score, k2.When, k2.Duration), Is.EqualTo(((int?)42, (double?)3.25, (DateTime?)null, (TimeSpan?)null)));
    }
}

/// <summary>Regression model for CS0136: AutoIncrement PK with multiple adjacent nullable value-type columns.</summary>
[GenerateTableMapping]
public class GenNullableEntity
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }
    public int? Count { get; set; }
    public long? Big { get; set; }
    public double? Score { get; set; }
    public bool? Flag { get; set; }
    public decimal? Price { get; set; }
    public DateTime? When { get; set; }
    public TimeSpan? Duration { get; set; }
    public DateTimeOffset? Offset { get; set; }
    public Guid? Key { get; set; }
    public GenKind? Kind { get; set; }
}

/// <summary>Regression model for CS0136: non-AutoIncrement PK where Insert and InsertOrReplace share column slots.</summary>
[GenerateTableMapping]
public class GenNullableManualPkEntity
{
    [PrimaryKey]
    public string Id { get; set; } = "";
    public int? Count { get; set; }
    public double? Score { get; set; }
    public DateTime? When { get; set; }
    public TimeSpan? Duration { get; set; }
}
