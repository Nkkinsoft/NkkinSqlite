using NUnit.Framework;

namespace NkkinSqlite.Tests;

/// <summary>
/// LINQ translation: parameterization, captured variables (previously translated as column names, so
/// <c>Where(x =&gt; x.Id == id)</c> matched every row), collections, nulls, enums, dates and string operators.
/// </summary>
[TestFixture]
public class LinqTranslationTests
{
    public class Item
    {
        [PrimaryKey]
        public int Id { get; set; }
        public string? Name { get; set; }
        public int Qty { get; set; }
        public Kind Kind { get; set; }
        public Shade Shade { get; set; }
        public DateTime When { get; set; }
        public double? Price { get; set; }
    }

    public enum Kind { A = 1, B = 2, C = 3 }

    [StoreAsText]
    public enum Shade { Red, Green, Blue }

    private sealed class Filter
    {
        public int MinQty { get; init; }
        public string Prefix { get; init; } = "";
    }

    private static SQLiteConnection Open(bool ticks = true)
    {
        var db = new SQLiteConnection(new SQLiteConnectionString(":memory:", SQLiteOpenFlags.ReadWrite | SQLiteOpenFlags.Create, storeDateTimeAsTicks: ticks));
        db.CreateTable<Item>();
        db.InsertAll(new[]
        {
            new Item { Id = 1, Name = "apple", Qty = 5, Kind = Kind.A, Shade = Shade.Red, When = new DateTime(2024, 1, 1), Price = 1.5 },
            new Item { Id = 2, Name = "banana", Qty = 10, Kind = Kind.B, Shade = Shade.Green, When = new DateTime(2024, 2, 1), Price = null },
            new Item { Id = 3, Name = "cherry_pie", Qty = 15, Kind = Kind.C, Shade = Shade.Blue, When = new DateTime(2024, 3, 1), Price = 3.0 },
            new Item { Id = 4, Name = null, Qty = 20, Kind = Kind.A, Shade = Shade.Red, When = new DateTime(2024, 4, 1), Price = 4.0 },
            new Item { Id = 5, Name = "100%", Qty = 25, Kind = Kind.B, Shade = Shade.Green, When = new DateTime(2024, 5, 1), Price = null },
        });
        return db;
    }

    private static int[] Ids(IEnumerable<Item> items) => items.Select(i => i.Id).OrderBy(i => i).ToArray();

    [Test]
    public void CapturedVariables_AreParameters_NotColumnNames()
    {
        using var db = Open();
        var id = 3;
        Assert.That(Ids(db.Table<Item>().Where(x => x.Id == id).ToList()), Is.EqualTo(new[] { 3 }));

        var name = "banana";
        Assert.That(db.Table<Item>().Where(x => x.Name == name).Single().Id, Is.EqualTo(2));

        var filter = new Filter { MinQty = 15, Prefix = "c" };
        Assert.That(Ids(db.Table<Item>().Where(x => x.Qty >= filter.MinQty).ToList()), Is.EqualTo(new[] { 3, 4, 5 }));
        Assert.That(Ids(db.Table<Item>().Where(x => x.Name!.StartsWith(filter.Prefix)).ToList()), Is.EqualTo(new[] { 3 }));

        var (sql, args) = db.Table<Item>().Where(x => x.Id == id).ToSqlWithArgs();
        Assert.That(sql, Does.Contain("\"Id\" = ?"));
        Assert.That(args, Is.EqualTo(new object[] { 3 }));
    }

    [Test]
    public void SameQueryShape_ReusesOnePreparedStatement()
    {
        using var db = Open();
        db.ClearStatementCache();
        var before = db.CachedStatementCount;
        for (var id = 1; id <= 5; id++)
            Assert.That(db.Table<Item>().Where(x => x.Id == id).First().Id, Is.EqualTo(id));
        Assert.That(db.CachedStatementCount - before, Is.EqualTo(1));
    }

    [Test]
    public void NullComparisons_ConstantAndCaptured()
    {
        using var db = Open();
        string? none = null;
        Assert.That(Ids(db.Table<Item>().Where(x => x.Name == null).ToList()), Is.EqualTo(new[] { 4 }));
        Assert.That(Ids(db.Table<Item>().Where(x => x.Name == none).ToList()), Is.EqualTo(new[] { 4 }));
        Assert.That(db.Table<Item>().Where(x => x.Name != none).Count(), Is.EqualTo(4));
        Assert.That(Ids(db.Table<Item>().Where(x => x.Price.HasValue).ToList()), Is.EqualTo(new[] { 1, 3, 4 }));
        Assert.That(Ids(db.Table<Item>().Where(x => (x.Price ?? 0) > 2).ToList()), Is.EqualTo(new[] { 3, 4 }));
    }

    [Test]
    public void Collections_ListArrayHashSetAndEmpty()
    {
        using var db = Open();
        var list = new List<int> { 1, 3 };
        int[] array = [2, 5];
        var set = new HashSet<string> { "apple", "cherry_pie" };
        var empty = new List<int>();

        Assert.That(Ids(db.Table<Item>().Where(x => list.Contains(x.Id)).ToList()), Is.EqualTo(new[] { 1, 3 }));
        Assert.That(Ids(db.Table<Item>().Where(x => array.Contains(x.Id)).ToList()), Is.EqualTo(new[] { 2, 5 }));
        Assert.That(Ids(db.Table<Item>().Where(x => set.Contains(x.Name!)).ToList()), Is.EqualTo(new[] { 1, 3 }));
        Assert.That(db.Table<Item>().Where(x => empty.Contains(x.Id)).Count(), Is.EqualTo(0));
        Assert.That(db.Table<Item>().Where(x => !list.Contains(x.Id)).Count(), Is.EqualTo(3));
    }

    [Test]
    public void Enums_IntegerAndStoredAsText()
    {
        using var db = Open();
        var kind = Kind.B;
        Assert.That(Ids(db.Table<Item>().Where(x => x.Kind == kind).ToList()), Is.EqualTo(new[] { 2, 5 }));
        Assert.That(Ids(db.Table<Item>().Where(x => x.Kind == Kind.A).ToList()), Is.EqualTo(new[] { 1, 4 }));

        Assert.That(db.ExecuteScalar<string>("SELECT Shade FROM Item WHERE Id = 1"), Is.EqualTo("Red"));
        var shade = Shade.Green;
        Assert.That(Ids(db.Table<Item>().Where(x => x.Shade == shade).ToList()), Is.EqualTo(new[] { 2, 5 }));
        var shades = new[] { Shade.Red, Shade.Blue };
        Assert.That(Ids(db.Table<Item>().Where(x => shades.Contains(x.Shade)).ToList()), Is.EqualTo(new[] { 1, 3, 4 }));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void Dates_FollowTheConnectionStorageSetting(bool ticks)
    {
        using var db = Open(ticks);
        var cutoff = new DateTime(2024, 3, 1);
        Assert.That(Ids(db.Table<Item>().Where(x => x.When >= cutoff).ToList()), Is.EqualTo(new[] { 3, 4, 5 }));
        Assert.That(Ids(db.Table<Item>().Where(x => x.When < cutoff.AddDays(-1)).ToList()), Is.EqualTo(new[] { 1, 2 }));
    }

    [Test]
    public void StringOperators_AndWildcardEscaping()
    {
        using var db = Open();
        Assert.That(Ids(db.Table<Item>().Where(x => x.Name!.Contains("an")).ToList()), Is.EqualTo(new[] { 2 }));
        Assert.That(Ids(db.Table<Item>().Where(x => x.Name!.Contains("_")).ToList()), Is.EqualTo(new[] { 3 }));
        Assert.That(Ids(db.Table<Item>().Where(x => x.Name!.EndsWith("%")).ToList()), Is.EqualTo(new[] { 5 }));
        Assert.That(Ids(db.Table<Item>().Where(x => x.Name!.ToUpper() == "APPLE").ToList()), Is.EqualTo(new[] { 1 }));
        Assert.That(Ids(db.Table<Item>().Where(x => x.Name!.Length == 6).ToList()), Is.EqualTo(new[] { 2 }));
        Assert.That(Ids(db.Table<Item>().Where(x => string.IsNullOrEmpty(x.Name)).ToList()), Is.EqualTo(new[] { 4 }));
        var hostile = "' OR 1=1 --";
        Assert.That(db.Table<Item>().Where(x => x.Name == hostile).Count(), Is.EqualTo(0));
    }

    [Test]
    public void Arithmetic_Boolean_AndMethodValues()
    {
        using var db = Open();
        Assert.That(Ids(db.Table<Item>().Where(x => x.Qty * 2 > 30).ToList()), Is.EqualTo(new[] { 4, 5 }));
        Assert.That(Ids(db.Table<Item>().Where(x => x.Qty % 10 == 0 || x.Id == 1).ToList()), Is.EqualTo(new[] { 1, 2, 4 }));
        Assert.That(Ids(db.Table<Item>().Where(x => x.Qty > Math.Max(10, 12)).ToList()), Is.EqualTo(new[] { 3, 4, 5 }));
    }

    [Test]
    public void Paging_Ordering_FirstSingleAny()
    {
        using var db = Open();
        var page = db.Table<Item>().OrderBy(x => x.Kind).ThenByDescending(x => x.Qty).Skip(1).Take(2).ToList();
        Assert.That(page.Select(p => p.Id), Is.EqualTo(new[] { 1, 5 }));
        Assert.That(db.Table<Item>().OrderByDescending(x => x.Qty).Skip(4).ToList().Single().Id, Is.EqualTo(1));

        Assert.That(db.Table<Item>().OrderBy(x => x.Qty).First().Id, Is.EqualTo(1));
        Assert.That(db.Table<Item>().Where(x => x.Id > 99).FirstOrDefault(), Is.Null);
        Assert.Throws<InvalidOperationException>(() => db.Table<Item>().Where(x => x.Kind == Kind.A).Single());
        Assert.Throws<InvalidOperationException>(() => db.Table<Item>().Where(x => x.Id > 99).First());
        Assert.That(db.Table<Item>().Any(x => x.Qty == 25), Is.True);
        Assert.That(db.Table<Item>().Where(x => x.Qty == 26).Any(), Is.False);
    }

    [Test]
    public void Delete_WithPredicate()
    {
        using var db = Open();
        var kind = Kind.A;
        Assert.That(db.Table<Item>().Delete(x => x.Kind == kind), Is.EqualTo(2));
        Assert.That(db.Table<Item>().Count(), Is.EqualTo(3));
    }

    [Test]
    public async Task AsyncOperators_UseParameters()
    {
        await using var adb = new SQLiteAsyncConnection(":memory:");
        await adb.CreateTableAsync<Item>();
        await adb.InsertAllAsync(new[] { new Item { Id = 1, Qty = 1 }, new Item { Id = 2, Qty = 2 } });
        var min = 2;
        Assert.That((await adb.Table<Item>().Where(x => x.Qty >= min).ToListAsync(adb)).Single().Id, Is.EqualTo(2));
        Assert.That(await adb.Table<Item>().Where(x => x.Qty >= min).CountAsync(adb), Is.EqualTo(1));
        Assert.That(await adb.Table<Item>().Where(x => x.Qty > min).AnyAsync(adb), Is.False);
    }

    [Test]
    public void UnsupportedExpressions_ThrowNotSupported()
    {
        using var db = Open();
        Assert.Throws<NotSupportedException>(() => db.Table<Item>().Where(x => x.Name!.GetHashCode() == 1).ToList());
    }
}
