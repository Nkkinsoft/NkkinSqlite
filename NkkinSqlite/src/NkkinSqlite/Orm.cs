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
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;

namespace NkkinSqlite;

/// <summary>
/// Core ORM functionality for type mapping and SQL generation.
/// </summary>
public static class Orm
{
    /// <summary>
    /// Default maximum string length for varchar columns when not explicitly specified.
    /// </summary>
    public const int DefaultMaxStringLength = 140;

    /// <summary>
    /// Default implicit primary key property name.
    /// </summary>
    public const string ImplicitPkName = "Id";

    /// <summary>
    /// Default implicit index suffix for foreign key columns.
    /// </summary>
    public const string ImplicitIndexSuffix = "Id";

    private static readonly ImmutableDictionary<Type, SQLiteTypeInfo> _typeInfoCache = BuildTypeInfoCache();
    private static ImmutableDictionary<Type, EnumCacheInfo> _enumCache = ImmutableDictionary<Type, EnumCacheInfo>.Empty;
    private static readonly object _enumCacheLock = new();

    /// <summary>
    /// Gets the SQLite type information for a CLR type.
    /// </summary>
    public static SQLiteTypeInfo GetTypeInfo(Type type)
    {
        if (_typeInfoCache.TryGetValue(type, out var info))
            return info;

        // Handle nullable types
        var underlying = Nullable.GetUnderlyingType(type);
        if (underlying != null && _typeInfoCache.TryGetValue(underlying, out var underlyingInfo))
            return underlyingInfo;

        // Handle enums
        if (type.IsEnum)
        {
            var storeAsText = type.GetTypeInfo().IsDefined(typeof(StoreAsTextAttribute), true);
            return new SQLiteTypeInfo(
                storeAsText ? "varchar" : "integer",
                storeAsText ? SQLiteColumnType.Text : SQLiteColumnType.Integer,
                false,
                storeAsText);
        }

        throw new UnsupportedTypeException(type);
    }

    /// <summary>
    /// Gets the SQL type declaration for a column.
    /// </summary>
    public static string SqlDecl(TableMapping.Column column, bool storeDateTimeAsTicks, bool storeTimeSpanAsTicks)
    {
        var decl = $"\"{column.Name}\" {SqlType(column, storeDateTimeAsTicks, storeTimeSpanAsTicks)}";

        if (column.IsPK)
            decl += " primary key";
        if (column.IsAutoInc)
            decl += " autoincrement";
        if (!column.IsNullable)
            decl += " not null";
        if (!string.IsNullOrEmpty(column.Collation))
            decl += $" collate {column.Collation}";
        if (!string.IsNullOrEmpty(column.CheckExpression))
            decl += $" check ({column.CheckExpression})";

        return decl;
    }

    /// <summary>
    /// Gets the SQLite column type for a column.
    /// </summary>
    public static string SqlType(TableMapping.Column column, bool storeDateTimeAsTicks, bool storeTimeSpanAsTicks)
    {
        var clrType = column.ColumnType;

        // Check for explicit store-as-text on enums
        if (clrType.IsEnum)
        {
            return column.StoreAsText ? "varchar" : "integer";
        }

        // Use pattern matching for clean type mapping
        return (clrType, storeDateTimeAsTicks, storeTimeSpanAsTicks) switch
        {
            // Integer types
            (Type t, _, _) when t == typeof(bool) || t == typeof(byte) || t == typeof(sbyte) ||
                                 t == typeof(short) || t == typeof(ushort) ||
                                 t == typeof(int) || t == typeof(uint) ||
                                 t == typeof(long) || t == typeof(ulong) => "integer",

            // Floating point types
            (Type t, _, _) when t == typeof(float) || t == typeof(double) || t == typeof(decimal) => "float",

            // String types
            (Type t, _, _) when t == typeof(string) || t == typeof(StringBuilder) ||
                                 t == typeof(Uri) || t == typeof(UriBuilder) =>
                column.MaxStringLength.HasValue ? $"varchar({column.MaxStringLength.Value})" : "varchar",

            // DateTime
            (Type t, true, _) when t == typeof(DateTime) => "bigint",
            (Type t, false, _) when t == typeof(DateTime) => "datetime",

            // DateTimeOffset
            (Type t, _, _) when t == typeof(DateTimeOffset) => "bigint",

            // TimeSpan
            (Type t, _, true) when t == typeof(TimeSpan) => "bigint",
            (Type t, _, false) when t == typeof(TimeSpan) => "time",

            // Binary
            (Type t, _, _) when t == typeof(byte[]) => "blob",

            // Guid
            (Type t, _, _) when t == typeof(Guid) => "varchar(36)",

            _ => throw new UnsupportedTypeException(clrType)
        };
    }

    /// <summary>
    /// Gets the SQLite column type enum for a column (used for binding).
    /// </summary>
    public static SQLiteColumnType GetColumnType(TableMapping.Column column, bool storeDateTimeAsTicks, bool storeTimeSpanAsTicks)
    {
        var clrType = column.ColumnType;

        if (clrType.IsEnum)
            return column.StoreAsText ? SQLiteColumnType.Text : SQLiteColumnType.Integer;

        return (clrType, storeDateTimeAsTicks, storeTimeSpanAsTicks) switch
        {
            (Type t, _, _) when t == typeof(bool) || t == typeof(byte) || t == typeof(sbyte) ||
                                 t == typeof(short) || t == typeof(ushort) ||
                                 t == typeof(int) || t == typeof(uint) =>
                SQLiteColumnType.Integer,

            (Type t, _, _) when t == typeof(long) || t == typeof(ulong) ||
                                 t == typeof(DateTimeOffset) ||
                                 (t == typeof(DateTime) && storeDateTimeAsTicks) ||
                                 (t == typeof(TimeSpan) && storeTimeSpanAsTicks) =>
                SQLiteColumnType.Integer64,

            (Type t, _, _) when t == typeof(float) || t == typeof(double) || t == typeof(decimal) =>
                SQLiteColumnType.Float,

            (Type t, _, _) when t == typeof(string) || t == typeof(StringBuilder) ||
                                 t == typeof(Uri) || t == typeof(UriBuilder) ||
                                 (t == typeof(DateTime) && !storeDateTimeAsTicks) ||
                                 (t == typeof(TimeSpan) && !storeTimeSpanAsTicks) ||
                                 t == typeof(Guid) =>
                SQLiteColumnType.Text,

            (Type t, _, _) when t == typeof(byte[]) => SQLiteColumnType.Blob,

            _ => SQLiteColumnType.Null
        };
    }

    /// <summary>
    /// Checks if a member has the PrimaryKey attribute.
    /// </summary>
    public static bool IsPK(MemberInfo member) =>
        member.IsDefined(typeof(PrimaryKeyAttribute), true);

    /// <summary>
    /// Checks if a member has the AutoIncrement attribute.
    /// </summary>
    public static bool IsAutoInc(MemberInfo member) =>
        member.IsDefined(typeof(AutoIncrementAttribute), true);

    /// <summary>
    /// Gets the collation sequence for a member.
    /// </summary>
    public static string GetCollation(MemberInfo member)
    {
        var attr = member.GetCustomAttribute<CollationAttribute>(true);
        return attr?.Value ?? string.Empty;
    }

    /// <summary>
    /// Gets the Indexed attributes for a member.
    /// </summary>
    public static ImmutableArray<IndexedAttribute> GetIndices(MemberInfo member)
    {
        return [.. member.GetCustomAttributes<IndexedAttribute>(true)];
    }

    /// <summary>
    /// Gets the MaxLength attribute value for a member.
    /// </summary>
    public static int? GetMaxStringLength(MemberInfo member) =>
        member.GetCustomAttribute<MaxLengthAttribute>(true)?.Value;

    /// <summary>
    /// Checks if a member has the NotNull attribute.
    /// </summary>
    public static bool IsMarkedNotNull(MemberInfo member) =>
        member.IsDefined(typeof(NotNullAttribute), true);

    /// <summary>
    /// Gets the runtime type of an object.
    /// </summary>
    public static Type GetType(object obj)
    {
        if (obj == null)
            return typeof(object);

        if (obj is IReflectableType rt)
            return rt.GetTypeInfo().AsType();

        return obj.GetType();
    }

    /// <summary>
    /// Gets or creates the enum cache info for a type.
    /// </summary>
    internal static EnumCacheInfo GetEnumInfo(Type type)
    {
        // Fast path: try to get from cache without lock
        if (_enumCache.TryGetValue(type, out var cached))
            return cached;

        lock (_enumCacheLock)
        {
            // Double-check after acquiring lock
            if (_enumCache.TryGetValue(type, out var existing))
                return existing;

            var newInfo = new EnumCacheInfo(type);
            _enumCache = _enumCache.Add(type, newInfo);
            return newInfo;
        }
    }

    private static ImmutableDictionary<Type, SQLiteTypeInfo> BuildTypeInfoCache()
    {
        var builder = ImmutableDictionary.CreateBuilder<Type, SQLiteTypeInfo>();

        // Integer types
        Add(builder, typeof(bool), "integer", SQLiteColumnType.Integer);
        Add(builder, typeof(byte), "integer", SQLiteColumnType.Integer);
        Add(builder, typeof(sbyte), "integer", SQLiteColumnType.Integer);
        Add(builder, typeof(short), "integer", SQLiteColumnType.Integer);
        Add(builder, typeof(ushort), "integer", SQLiteColumnType.Integer);
        Add(builder, typeof(int), "integer", SQLiteColumnType.Integer);
        Add(builder, typeof(uint), "integer", SQLiteColumnType.Integer);
        Add(builder, typeof(long), "integer", SQLiteColumnType.Integer64);
        Add(builder, typeof(ulong), "integer", SQLiteColumnType.Integer64);

        // Floating point
        Add(builder, typeof(float), "float", SQLiteColumnType.Float);
        Add(builder, typeof(double), "float", SQLiteColumnType.Float);
        Add(builder, typeof(decimal), "float", SQLiteColumnType.Float);

        // String types
        Add(builder, typeof(string), "varchar", SQLiteColumnType.Text);
        Add(builder, typeof(StringBuilder), "varchar", SQLiteColumnType.Text);
        Add(builder, typeof(Uri), "varchar", SQLiteColumnType.Text);
        Add(builder, typeof(UriBuilder), "varchar", SQLiteColumnType.Text);

        // Date/Time - handled dynamically based on settings
        // DateTime: bigint (ticks) or datetime (string)
        // DateTimeOffset: bigint (ticks)
        // TimeSpan: bigint (ticks) or time (string)

        // Binary
        Add(builder, typeof(byte[]), "blob", SQLiteColumnType.Blob);

        // Guid
        Add(builder, typeof(Guid), "varchar(36)", SQLiteColumnType.Text);

        return builder.ToImmutable();
    }

    private static void Add(ImmutableDictionary<Type, SQLiteTypeInfo>.Builder builder, Type type, string sqlType, SQLiteColumnType columnType)
    {
        builder.Add(type, new SQLiteTypeInfo(sqlType, columnType, false, false));
    }

    /// <summary>
    /// Information about a SQLite type mapping.
    /// </summary>
    public readonly struct SQLiteTypeInfo
    {
        /// <summary>
        /// The SQL type name (e.g., "integer", "varchar(255)", "blob").
        /// </summary>
        public readonly string SqlType;

        /// <summary>
        /// The SQLite column type enum for parameter binding.
        /// </summary>
        public readonly SQLiteColumnType ColumnType;

        /// <summary>
        /// Whether this type represents a DateTime/DateTimeOffset.
        /// </summary>
        public readonly bool IsDateTime;

        /// <summary>
        /// Whether enum values should be stored as text instead of integers.
        /// </summary>
        public readonly bool StoreAsText;

        /// <summary>
        /// Initializes a new instance of the <see cref="SQLiteTypeInfo"/> struct.
        /// </summary>
        /// <param name="sqlType">The SQL type name (e.g., "integer", "varchar(255)", "blob").</param>
        /// <param name="columnType">The SQLite column type enum for parameter binding.</param>
        /// <param name="isDateTime">Whether this type represents a DateTime/DateTimeOffset.</param>
        /// <param name="storeAsText">Whether enum values should be stored as text instead of integers.</param>
        public SQLiteTypeInfo(string sqlType, SQLiteColumnType columnType, bool isDateTime, bool storeAsText)
        {
            SqlType = sqlType;
            ColumnType = columnType;
            IsDateTime = isDateTime;
            StoreAsText = storeAsText;
        }
    }

    /// <summary>
    /// SQLite column types for parameter binding.
    /// </summary>
    public enum SQLiteColumnType
    {
        /// <summary>Null value.</summary>
        Null,
        /// <summary>32-bit integer (int, short, byte, bool).</summary>
        Integer,
        /// <summary>64-bit integer (long, ulong, DateTime ticks).</summary>
        Integer64,
        /// <summary>Floating point (float, double, decimal).</summary>
        Float,
        /// <summary>Text (string, DateTime, TimeSpan, Guid).</summary>
        Text,
        /// <summary>Binary blob (byte[]).</summary>
        Blob
    }

    /// <summary>
    /// Cached information about an enum type.
    /// </summary>
    internal sealed class EnumCacheInfo
    {
        public bool IsEnum { get; }
        public bool StoreAsText { get; }
        public ImmutableDictionary<int, string> EnumValues { get; }

        public EnumCacheInfo(Type type)
        {
            var typeInfo = type.GetTypeInfo();
            IsEnum = typeInfo.IsEnum;

            if (IsEnum)
            {
                StoreAsText = typeInfo.IsDefined(typeof(StoreAsTextAttribute), true);

                if (StoreAsText)
                {
                    var values = ImmutableDictionary.CreateBuilder<int, string>();
#if NET7_0_OR_GREATER
                    foreach (var e in Enum.GetValuesAsUnderlyingType(type))
                    {
                        values.Add(Convert.ToInt32(e), Enum.ToObject(type, e).ToString()!);
                    }
#else
                    foreach (var e in Enum.GetValues(type))
                    {
                        values.Add(Convert.ToInt32(e), e.ToString()!);
                    }
#endif
                    EnumValues = values.ToImmutable();
                }
                else
                {
                    EnumValues = ImmutableDictionary<int, string>.Empty;
                }
            }
            else
            {
                StoreAsText = false;
                EnumValues = ImmutableDictionary<int, string>.Empty;
            }
        }
    }
}