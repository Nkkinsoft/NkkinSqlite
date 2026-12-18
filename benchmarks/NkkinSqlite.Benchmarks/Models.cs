// Shared models for benchmarks

using NkkinSqlite;

namespace NkkinSqlite.Benchmarks.Models;

/// <summary>
/// Simple entity with basic types
/// </summary>
[GenerateTableMapping]
public partial class SimpleEntity
{
    // NkkinSqlite attributes for NkkinSqlite, SQLite.* for sqlite-net, so both build the same schema.
    [PrimaryKey, AutoIncrement, SQLite.PrimaryKey, SQLite.AutoIncrement]
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public int Age { get; set; }
    public double Score { get; set; }
    public bool IsActive { get; set; }
}

/// <summary>
/// Entity with all common types
/// </summary>
[GenerateTableMapping]
public partial class FullEntity
{
    public long Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public int IntValue { get; set; }
    public long LongValue { get; set; }
    public float FloatValue { get; set; }
    public double DoubleValue { get; set; }
    public decimal DecimalValue { get; set; }
    public bool BoolValue { get; set; }
    public DateTime DateTimeValue { get; set; }
    public DateTimeOffset DateTimeOffsetValue { get; set; }
    public TimeSpan TimeSpanValue { get; set; }
    public Guid GuidValue { get; set; }
    public byte[]? BlobValue { get; set; }
    public short ShortValue { get; set; }
    public ushort UShortValue { get; set; }
    public uint UIntValue { get; set; }
    public ulong ULongValue { get; set; }
    public sbyte SByteValue { get; set; }
    public byte ByteValue { get; set; }
    public Uri? UriValue { get; set; }
}

/// <summary>
/// Entity with indexes and constraints
/// </summary>
[GenerateTableMapping]
public partial class IndexedEntity
{
    [NkkinSqlite.PrimaryKey, NkkinSqlite.AutoIncrement, SQLite.PrimaryKey, SQLite.AutoIncrement]
    public int Id { get; set; }

    [NkkinSqlite.Indexed(Name = "idx_email", Unique = true), SQLite.Indexed(Name = "idx_email", Unique = true)]
    public string Email { get; set; } = string.Empty;

    [NkkinSqlite.Indexed(Name = "idx_name"), SQLite.Indexed(Name = "idx_name")]
    public string Name { get; set; } = string.Empty;

    [NkkinSqlite.MaxLength(100), SQLite.MaxLength(100)]
    public string Title { get; set; } = string.Empty;

    [NkkinSqlite.NotNull, SQLite.NotNull]
    public string RequiredField { get; set; } = string.Empty;

    public int Age { get; set; }
    public bool IsActive { get; set; }
    public DateTime CreatedAt { get; set; }
}

/// <summary>
/// Entity with foreign key-like relationships
/// </summary>
[GenerateTableMapping]
public partial class OrderEntity
{
    [NkkinSqlite.PrimaryKey, NkkinSqlite.AutoIncrement, SQLite.PrimaryKey, SQLite.AutoIncrement]
    public int Id { get; set; }

    [NkkinSqlite.Indexed(Name = "idx_customer"), SQLite.Indexed(Name = "idx_customer")]
    public int CustomerId { get; set; }

    public string ProductName { get; set; } = string.Empty;
    public int Quantity { get; set; }
    public decimal UnitPrice { get; set; }
    public DateTime OrderDate { get; set; }
    public OrderStatus Status { get; set; }
}

public enum OrderStatus
{
    Pending = 0,
    Processing = 1,
    Shipped = 2,
    Delivered = 3,
    Cancelled = 4
}