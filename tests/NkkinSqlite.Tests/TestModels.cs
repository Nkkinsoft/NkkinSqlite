// Test models for NkkinSqlite tests

using NkkinSqlite;

namespace NkkinSqlite.Tests.Models;

/// <summary>
/// Simple entity for basic tests
/// </summary>
[GenerateTableMapping]
public partial class SimpleEntity
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public int Age { get; set; }
    public double Score { get; set; }
    public bool IsActive { get; set; }
}

/// <summary>
/// Entity with all common types
/// </summary>
public class FullEntity
{
    [PrimaryKey, AutoIncrement]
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
public class IndexedEntity
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }

    [Indexed(Name = "idx_email", Unique = true)]
    public string Email { get; set; } = string.Empty;

    [Indexed(Name = "idx_name")]
    public string Name { get; set; } = string.Empty;

    [MaxLength(100)]
    public string Title { get; set; } = string.Empty;

    [NotNull]
    public string RequiredField { get; set; } = string.Empty;

    public int Age { get; set; }
    public bool IsActive { get; set; }
    public DateTime CreatedAt { get; set; }
}

/// <summary>
/// Entity for foreign key-like tests
/// </summary>
public class OrderEntity
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }

    [Indexed(Name = "idx_customer")]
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

/// <summary>
/// Entity with custom table name
/// </summary>
[Table("custom_table_name")]
public class CustomTableEntity
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }
    public string Value { get; set; } = string.Empty;
}

/// <summary>
/// Entity with composite primary key (not directly supported but for testing)
/// </summary>
public class CompositeKeyEntity
{
    [PrimaryKey]
    public int Key1 { get; set; }

    [PrimaryKey]
    public int Key2 { get; set; }

    public string Value { get; set; } = string.Empty;
}

/// <summary>
/// Entity with Ignore attribute
/// </summary>
public class IgnoreAttributeEntity
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;

    [Ignore]
    public string ComputedValue { get; set; } = string.Empty;

    [Ignore]
    public int CalculatedField { get; set; }
}

/// <summary>
/// Entity with StoreAsText enum
/// </summary>
public class EnumEntity
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }
    public OrderStatus Status { get; set; }
    public StoreAsTextEnum TextEnum { get; set; }
}

[StoreAsText]
public enum StoreAsTextEnum
{
    Value1 = 1,
    Value2 = 2,
    Value3 = 3
}

/// <summary>
/// Entity with Collation attribute
/// </summary>
public class CollationEntity
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }

    [Collation("NOCASE")]
    public string CaseInsensitiveName { get; set; } = string.Empty;

    [Collation("RTRIM")]
    public string RightTrimName { get; set; } = string.Empty;
}

/// <summary>
/// Entity with Check constraint
/// </summary>
public class CheckConstraintEntity
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }

    [Check("Age >= 0 AND Age <= 150")]
    public int Age { get; set; }

    [Check("Score >= 0.0 AND Score <= 100.0")]
    public double Score { get; set; }
}

/// <summary>
/// Entity for testing without rowid
/// </summary>
[Table("without_rowid_table", WithoutRowId = true)]
public class WithoutRowIdEntity
{
    [PrimaryKey]
    public string Key { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
}

/// <summary>
/// Entity with FTS (Full Text Search)
/// </summary>
[Table("fts_table")]
public class FTSEntity
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
}

/// <summary>
/// Entity for migration tests
/// </summary>
public class MigratableEntity
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public int Version { get; set; }
}

/// <summary>
/// Entity with nullable types
/// </summary>
public class NullableEntity
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }
    public string? NullableString { get; set; }
    public int? NullableInt { get; set; }
    public DateTime? NullableDateTime { get; set; }
    public bool? NullableBool { get; set; }
    public OrderStatus? NullableEnum { get; set; }
}

/// <summary>
/// Entity with byte array (blob)
/// </summary>
public class BlobEntity
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }
    public byte[] Data { get; set; } = [];
    public string Description { get; set; } = string.Empty;
}

/// <summary>
/// Entity for testing table mapping cache
/// </summary>
public class CacheTestEntity
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
}

/// <summary>
/// Entity with custom column names
/// </summary>
public class CustomColumnNamesEntity
{
    [PrimaryKey, AutoIncrement]
    [Column("custom_id")]
    public int Id { get; set; }

    [Column("custom_name")]
    public string Name { get; set; } = string.Empty;

    [Column("custom_value")]
    public int Value { get; set; }
}

/// <summary>
/// Entity with Guid primary key
/// </summary>
public class GuidPkEntity
{
    [PrimaryKey]
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
}

/// <summary>
/// Entity with auto-generated Guid
/// </summary>
public class AutoGuidEntity
{
    [PrimaryKey, AutoIncrement]
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
}