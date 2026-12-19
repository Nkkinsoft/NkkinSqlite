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
using System.Collections.Immutable;

namespace NkkinSqlite;

/// <summary>
/// Compile-time generated table mapping interface for zero-reflection ORM operations.
/// Source generators implement this interface for each entity type.
/// </summary>
/// <typeparam name="T">The entity type this mapping represents.</typeparam>
public interface ISQLiteTableMapping<T> where T : new()
{
    /// <summary>
    /// Gets the table name.
    /// </summary>
    string TableName { get; }

    /// <summary>
    /// Gets whether the table is created without rowid.
    /// </summary>
    bool WithoutRowId { get; }

    /// <summary>
    /// Gets all columns in this table.
    /// </summary>
    ImmutableArray<TableMapping.Column> Columns { get; }

    /// <summary>
    /// Gets the primary key column, or null if none.
    /// </summary>
    TableMapping.Column? PK { get; }

    /// <summary>
    /// Gets the SQL for querying by primary key.
    /// </summary>
    string GetByPrimaryKeySql { get; }

    /// <summary>
    /// Gets the auto-increment primary key column, if any.
    /// </summary>
    TableMapping.Column? AutoPk { get; }

    /// <summary>
    /// Gets whether this table has an auto-increment primary key.
    /// </summary>
    bool HasAutoIncPK { get; }

    /// <summary>
    /// Gets columns for INSERT statements (excludes auto-increment PK).
    /// </summary>
    ImmutableArray<TableMapping.Column> InsertColumns { get; }

    /// <summary>
    /// Gets columns for INSERT OR REPLACE statements (includes all columns).
    /// </summary>
    ImmutableArray<TableMapping.Column> InsertOrReplaceColumns { get; }

    /// <summary>
    /// Creates a new instance of the entity.
    /// </summary>
    T CreateInstance();

    /// <summary>
    /// Sets the auto-increment primary key value on an object.
    /// </summary>
    void SetAutoIncPK(T obj, long id);

    /// <summary>
    /// Reads an entity from a SQLite statement using fast column setters.
    /// </summary>
    T ReadFromStatement(sqlite3_stmt stmt);

    /// <summary>
    /// Binds an entity's values to a SQLite statement for INSERT/UPDATE.
    /// </summary>
    void BindToStatement(sqlite3_stmt stmt, T obj);

    /// <summary>
    /// Binds an entity's values to a SQLite statement for INSERT (excludes auto-inc PK).
    /// </summary>
    void BindToInsertStatement(sqlite3_stmt stmt, T obj);

    /// <summary>
    /// Binds an entity's values to a SQLite statement for INSERT OR REPLACE.
    /// </summary>
    void BindToInsertOrReplaceStatement(sqlite3_stmt stmt, T obj);

    /// <summary>
    /// Gets the create table SQL for this entity.
    /// </summary>
    string GetCreateTableSql(bool storeDateTimeAsTicks, bool storeTimeSpanAsTicks);

    /// <summary>
    /// Creates indexes for this table.
    /// </summary>
    ImmutableArray<string> GetCreateIndexSql();
}

/// <summary>
/// Attribute to mark a type for source-generated table mapping.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, AllowMultiple = false, Inherited = false)]
public sealed class GenerateTableMappingAttribute : Attribute
{
    /// <summary>
    /// Gets or sets the create flags to use for mapping.
    /// </summary>
    public CreateFlags CreateFlags { get; set; } = CreateFlags.None;
}

/// <summary>
/// Registration interface for the source generator to discover entity types.
/// Implement this in your application to register entities for compile-time mapping.
/// </summary>
public interface ISQLiteEntityRegistration
{
    /// <summary>
    /// Gets the entity types to generate mappings for.
    /// </summary>
    Type[] EntityTypes { get; }
}
/// <summary>
/// Implemented by source-generated mappings: reflection-free metadata and typed column readers. Used by the runtime
/// when dynamic code is unavailable (NativeAOT), where it replaces boxed, delegate-based member access.
/// </summary>
public interface ISQLiteGeneratedMapping
{
    /// <summary>Gets the mapped entity type.</summary>
    Type MappedType { get; }

    /// <summary>Gets the table name.</summary>
    string TableName { get; }

    /// <summary>Gets whether the table is WITHOUT ROWID.</summary>
    bool WithoutRowId { get; }

    /// <summary>Gets all mapped columns (the index used by <see cref="ReadColumn"/>).</summary>
    ImmutableArray<TableMapping.Column> Columns { get; }

    /// <summary>Gets the primary key column.</summary>
    TableMapping.Column? PK { get; }

    /// <summary>Gets the auto-increment primary key column.</summary>
    TableMapping.Column? AutoPk { get; }

    /// <summary>Gets the columns written by INSERT.</summary>
    ImmutableArray<TableMapping.Column> InsertColumns { get; }

    /// <summary>Gets the columns written by INSERT OR REPLACE.</summary>
    ImmutableArray<TableMapping.Column> InsertOrReplaceColumns { get; }

    /// <summary>Gets the SELECT-by-primary-key SQL.</summary>
    string GetByPrimaryKeySql { get; }

    /// <summary>Creates a new entity instance.</summary>
    object CreateInstance();

    /// <summary>
    /// Reads result column <paramref name="ordinal"/> of <paramref name="row"/> into mapped column
    /// <paramref name="column"/> (an index into <see cref="Columns"/>). SQL NULL leaves the member untouched.
    /// </summary>
    void ReadColumn(object instance, int column, SQLiteRow row, int ordinal);

    /// <summary>
    /// Reads a whole row: <paramref name="columnMap"/>[i] is the mapped column for result column i (or -1 to skip).
    /// <paramref name="inOrder"/> is true when the result columns are exactly <see cref="Columns"/> in order
    /// (<c>SELECT *</c>), which generated code reads without a per-column dispatch.
    /// </summary>
    object ReadRow(SQLiteRow row, ReadOnlySpan<int> columnMap, bool inOrder)
    {
        var obj = CreateInstance();
        for (var i = 0; i < columnMap.Length; i++)
        {
            if (columnMap[i] >= 0)
                ReadColumn(obj, columnMap[i], row, i);
        }
        return obj;
    }

    /// <summary>Gets whether this mapping provides source-generated NativeAOT insert/update binders.</summary>
    bool SupportsGeneratedBind => false;

    /// <summary>Binds columns of <paramref name="instance"/> directly without boxing or reflection.</summary>
    void BindInsert(object instance, SQLiteBindTarget target, int baseIndex, bool replacing) => throw new NotSupportedException();

    /// <summary>Binds update columns (non-PK columns, then PK) of <paramref name="instance"/> directly without boxing.</summary>
    void BindUpdate(object instance, SQLiteBindTarget target, int baseIndex) => throw new NotSupportedException();

    /// <summary>Sets the auto-increment primary key directly without reflection.</summary>
    bool TrySetAutoIncPk(object instance, long id) => false;
}

/// <summary>
/// Fast NativeAOT-compatible column binder used by source-generated mappings. Not intended to be used directly.
/// </summary>
[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
public readonly ref struct SQLiteBindTarget
{
    private readonly PreparedStatement _statement;
    private readonly SQLiteConnection _connection;
    private readonly IntPtr _ptr;

    internal SQLiteBindTarget(PreparedStatement statement, SQLiteConnection connection)
    {
        _statement = statement;
        _connection = connection;
        _ptr = statement.Ptr;
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    public void BindInt(int index, int value)
    {
        if (_ptr != IntPtr.Zero) NativeFast.sqlite3_bind_int(_ptr, index, value);
        else RawApi.sqlite3_bind_int(_statement.Handle, index, value);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    public void BindInt64(int index, long value)
    {
        if (_ptr != IntPtr.Zero) NativeFast.sqlite3_bind_int64(_ptr, index, value);
        else RawApi.sqlite3_bind_int64(_statement.Handle, index, value);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    public void BindDouble(int index, double value)
    {
        if (_ptr != IntPtr.Zero) NativeFast.sqlite3_bind_double(_ptr, index, value);
        else RawApi.sqlite3_bind_double(_statement.Handle, index, value);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    public void BindNull(int index)
    {
        if (_ptr != IntPtr.Zero) NativeFast.sqlite3_bind_null(_ptr, index);
        else RawApi.sqlite3_bind_null(_statement.Handle, index);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    public void BindString(int index, string? value)
    {
        if (value == null) BindNull(index);
        else if (_ptr != IntPtr.Zero) NativeFast.BindText(_ptr, index, value);
        else RawApi.sqlite3_bind_text(_statement.Handle, index, value);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    public void BindDateTime(int index, DateTime value)
    {
        if (_connection.StoreDateTimeAsTicks) BindInt64(index, value.Ticks);
        else BindValue(index, value);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    public void BindTimeSpan(int index, TimeSpan value)
    {
        if (_connection.StoreTimeSpanAsTicks) BindInt64(index, value.Ticks);
        else BindValue(index, value);
    }

    public void BindValue(int index, object? value) => _connection.BindValue(_statement, index, value);
}

/// <summary>
/// Registry filled by generated module initializers; lets the runtime find generated mappings without type-name
/// lookups (which NativeAOT trimming would break).
/// </summary>
[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
public static class SQLiteGeneratedMappings
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, Func<ISQLiteGeneratedMapping>> s_factories = new();

    /// <summary>Registers a generated mapping (called by generated code).</summary>
    public static void Register(Type entityType, Func<ISQLiteGeneratedMapping> factory)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        ArgumentNullException.ThrowIfNull(factory);
        s_factories[entityType] = factory;
    }

    internal static ISQLiteGeneratedMapping? TryCreate(Type entityType) =>
        s_factories.TryGetValue(entityType, out var factory) ? factory() : null;
}
