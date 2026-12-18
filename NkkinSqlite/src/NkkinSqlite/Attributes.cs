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

namespace NkkinSqlite;

/// <summary>
/// Specifies the table name for a class. By default, the class name is used.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = true)]
public sealed class TableAttribute : Attribute
{
    /// <summary>
    /// Gets or sets the table name.
    /// </summary>
    public string Name { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether to create the table without rowid.
    /// See https://sqlite.org/withoutrowid.html
    /// </summary>
    public bool WithoutRowId { get; set; }

    /// <summary>
    /// Initializes a new instance of the <see cref="TableAttribute"/> class.
    /// </summary>
    /// <param name="name">The table name.</param>
    public TableAttribute(string name)
    {
        Name = name ?? throw new ArgumentNullException(nameof(name));
    }
}

/// <summary>
/// Specifies the column name for a property. By default, the property name is used.
/// </summary>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class ColumnAttribute : Attribute
{
    /// <summary>
    /// Gets or sets the column name.
    /// </summary>
    public string Name { get; set; }

    /// <summary>
    /// Initializes a new instance of the <see cref="ColumnAttribute"/> class.
    /// </summary>
    /// <param name="name">The column name.</param>
    public ColumnAttribute(string name)
    {
        Name = name ?? throw new ArgumentNullException(nameof(name));
    }
}

/// <summary>
/// Marks a property as the primary key.
/// </summary>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class PrimaryKeyAttribute : Attribute
{
}

/// <summary>
/// Marks a property as auto-incrementing.
/// </summary>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class AutoIncrementAttribute : Attribute
{
}

/// <summary>
/// Creates an index for a property.
/// </summary>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = true, Inherited = true)]
public class IndexedAttribute : Attribute
{
    /// <summary>
    /// Gets or sets the index name. If not specified, a default name is generated.
    /// </summary>
    public string? Name { get; set; }

    /// <summary>
    /// Gets or sets the column order in a multi-column index.
    /// </summary>
    public int Order { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the index is unique.
    /// </summary>
    public bool Unique { get; set; }

    /// <summary>
    /// Initializes a new instance of the <see cref="IndexedAttribute"/> class.
    /// </summary>
    public IndexedAttribute() { }

    /// <summary>
    /// Initializes a new instance of the <see cref="IndexedAttribute"/> class.
    /// </summary>
    /// <param name="name">The index name.</param>
    /// <param name="order">The column order.</param>
    public IndexedAttribute(string name, int order)
    {
        Name = name;
        Order = order;
    }
}

/// <summary>
/// Marks a property to be ignored by the ORM.
/// </summary>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class IgnoreAttribute : Attribute
{
}

/// <summary>
/// Marks a property as unique (creates a unique index).
/// </summary>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class UniqueAttribute : IndexedAttribute
{
    /// <summary>
    /// Initializes a new instance of the <see cref="UniqueAttribute"/> class.
    /// </summary>
    public UniqueAttribute()
    {
        Unique = true;
    }
}

/// <summary>
/// Specifies the maximum length for a string property.
/// </summary>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class MaxLengthAttribute : Attribute
{
    /// <summary>
    /// Gets the maximum length.
    /// </summary>
    public int Value { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="MaxLengthAttribute"/> class.
    /// </summary>
    /// <param name="length">The maximum length.</param>
    public MaxLengthAttribute(int length)
    {
        if (length <= 0)
            throw new ArgumentOutOfRangeException(nameof(length), "Length must be positive");
        Value = length;
    }
}

/// <summary>
/// Specifies the collation sequence for a column.
/// Supported values: "BINARY", "NOCASE", "RTRIM".
/// </summary>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class CollationAttribute : Attribute
{
    /// <summary>
    /// Gets the collation value.
    /// </summary>
    public string Value { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="CollationAttribute"/> class.
    /// </summary>
    /// <param name="collation">The collation sequence.</param>
    public CollationAttribute(string collation)
    {
        Value = collation ?? throw new ArgumentNullException(nameof(collation));
    }
}

/// <summary>
/// Marks a property as not nullable (adds NOT NULL constraint).
/// </summary>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class NotNullAttribute : Attribute
{
}

/// <summary>
/// Marks an enum to be stored as text instead of integer.
/// </summary>
[AttributeUsage(AttributeTargets.Enum, AllowMultiple = false, Inherited = false)]
public sealed class StoreAsTextAttribute : Attribute
{
}

/// <summary>
/// Specifies the foreign key relationship for a property.
/// </summary>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class ForeignKeyAttribute : Attribute
{
    /// <summary>
    /// Gets or sets the referenced table name.
    /// </summary>
    public string? ReferencedTable { get; set; }

    /// <summary>
    /// Gets or sets the referenced column name.
    /// </summary>
    public string? ReferencedColumn { get; set; }

    /// <summary>
    /// Gets or sets the action on delete (e.g., "CASCADE", "SET NULL", "RESTRICT").
    /// </summary>
    public string? OnDelete { get; set; }

    /// <summary>
    /// Gets or sets the action on update (e.g., "CASCADE", "SET NULL", "RESTRICT").
    /// </summary>
    public string? OnUpdate { get; set; }
}

/// <summary>
/// Specifies a check constraint for a column.
/// </summary>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = true, Inherited = true)]
public sealed class CheckAttribute : Attribute
{
    /// <summary>
    /// Gets the check constraint expression.
    /// </summary>
    public string Expression { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="CheckAttribute"/> class.
    /// </summary>
    /// <param name="expression">The check constraint SQL expression.</param>
    public CheckAttribute(string expression)
    {
        Expression = expression ?? throw new ArgumentNullException(nameof(expression));
    }
}