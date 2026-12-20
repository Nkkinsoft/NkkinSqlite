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
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;

namespace NkkinSqlite;

/// <summary>
/// Pre-compiled column setter for fast row materialization.
/// </summary>
public readonly struct CompiledSetter
{
    /// <summary>
    /// Gets the column this setter applies to.
    /// </summary>
    public readonly TableMapping.Column Column;

    /// <summary>
    /// Gets the compiled fast setter delegate, or null if not available.
    /// </summary>
    public readonly Action<object, sqlite3_stmt, int>? FastSetter;

    /// <summary>
    /// Gets whether a fast setter is available for this column.
    /// </summary>
    public readonly bool HasFastSetter;

    /// <summary>
    /// Initializes a new instance of the <see cref="CompiledSetter"/> struct.
    /// </summary>
    /// <param name="column">The column mapping.</param>
    /// <param name="fastSetter">The compiled fast setter delegate.</param>
    public CompiledSetter(TableMapping.Column column, Action<object, sqlite3_stmt, int>? fastSetter)
    {
        Column = column;
        FastSetter = fastSetter;
        HasFastSetter = fastSetter != null;
    }
}

/// <summary>
/// Represents the mapping between a CLR type and a SQLite table.
/// </summary>
[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor | DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicFields)]
public sealed class TableMapping
{
    private static readonly Dictionary<(Type, CreateFlags, bool, bool), TableMapping> _cache = new();
    private static readonly ReaderWriterLockSlim _cacheLock = new();

    /// <summary>
    /// Gets the CLR type this mapping represents.
    /// </summary>
    [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor | DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicFields)]
    public Type MappedType { get; }

    /// <summary>
    /// Gets the table name.
    /// </summary>
    public string TableName { get; }

    /// <summary>
    /// Gets whether the table is created without rowid.
    /// </summary>
    public bool WithoutRowId { get; }

    /// <summary>
    /// Gets all columns in this table.
    /// </summary>
    public ImmutableArray<Column> Columns { get; }

    /// <summary>
    /// Gets the primary key column, or null if none.
    /// </summary>
    public Column? PK { get; }

    /// <summary>
    /// Gets the SQL for querying by primary key.
    /// </summary>
    public string GetByPrimaryKeySql { get; }

    /// <summary>
    /// Gets the create flags used for this mapping.
    /// </summary>
    public CreateFlags CreateFlags { get; }

    /// <summary>
    /// Gets the method used for mapping columns.
    /// </summary>
    public MapMethod Method { get; }

    /// <summary>The source-generated mapping, when one was registered (enables typed, reflection-free reads).</summary>
    internal ISQLiteGeneratedMapping? Generated { get; }

    /// <summary>
    /// Gets the auto-increment primary key column, if any.
    /// </summary>
    public Column? AutoPk { get; }

    /// <summary>
    /// Gets pre-compiled column setters for fast row materialization (ByPosition).
    /// </summary>
    public ImmutableArray<CompiledSetter> CompiledSetters { get; private set; }

    /// <summary>
    /// Gets whether this table has an auto-increment primary key.
    /// </summary>
    public bool HasAutoIncPK { get; private set; }

    /// <summary>
    /// Gets columns for INSERT statements (excludes auto-increment PK).
    /// </summary>
    public ImmutableArray<Column> InsertColumns { get; }

    /// <summary>
    /// Gets columns for INSERT OR REPLACE statements (includes all columns).
    /// </summary>
    public ImmutableArray<Column> InsertOrReplaceColumns { get; }

    /// <summary>
    /// Gets a cached TableMapping for the given type, or creates a new one.
    /// </summary>
    /// <param name="type">The type to map.</param>
    /// <param name="createFlags">Optional creation flags.</param>
    /// <param name="storeDateTimeAsTicks">Whether to store DateTime as ticks.</param>
    /// <param name="storeTimeSpanAsTicks">Whether to store TimeSpan as ticks.</param>
    /// <returns>The TableMapping instance.</returns>
    public static TableMapping Get(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor | DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicFields)]
        Type type,
        CreateFlags createFlags = CreateFlags.None,
        bool storeDateTimeAsTicks = true,
        bool storeTimeSpanAsTicks = true)
    {
        var key = (type, createFlags, storeDateTimeAsTicks, storeTimeSpanAsTicks);

        _cacheLock.EnterReadLock();
        try
        {
            if (_cache.TryGetValue(key, out var cached))
            {
                return cached;
            }
        }
        finally
        {
            _cacheLock.ExitReadLock();
        }

        // Check for source-generated ISQLiteTableMapping<T> implementation
        var mapping = TryGetSourceGeneratedMapping(type, createFlags, storeDateTimeAsTicks, storeTimeSpanAsTicks);
        if (mapping == null)
        {
            mapping = new TableMapping(type, createFlags, storeDateTimeAsTicks, storeTimeSpanAsTicks);
        }

        _cacheLock.EnterWriteLock();
        try
        {
            // Double-check after acquiring write lock
            if (_cache.TryGetValue(key, out var cached))
                return cached;

            _cache[key] = mapping;
        }
        finally
        {
            _cacheLock.ExitWriteLock();
        }

        return mapping;
    }

    /// <summary>
    /// Tries to get a source-generated ISQLiteTableMapping implementation.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Legacy fallback is skipped under NativeAOT where module-initializer registration is used.")]
    [UnconditionalSuppressMessage("Trimming", "IL2071", Justification = "Generated mapping types are preserved.")]
    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "Legacy fallback is skipped under NativeAOT.")]
    [UnconditionalSuppressMessage("Trimming", "IL2096", Justification = "Type lookup is for generated code only.")]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Legacy fallback is skipped under NativeAOT.")]
    private static TableMapping? TryGetSourceGeneratedMapping(Type type, CreateFlags createFlags, bool storeDateTimeAsTicks, bool storeTimeSpanAsTicks)
    {
        // Registered by the generator's module initializer: no reflection, survives trimming.
        var registered = SQLiteGeneratedMappings.TryCreate(type);
        if (registered != null)
            return new TableMapping(registered, createFlags, storeDateTimeAsTicks, storeTimeSpanAsTicks);

        if (!RuntimeFeature.IsDynamicCodeCompiled)
            return null;

        try
        {
            // Legacy discovery by type name (mappings generated by older generator versions)
            var generatedTypeName = $"{type.FullName}TableMapping";
            var generatedType = Type.GetType(generatedTypeName, false, true);
            if (generatedType == null)
            {
                // Also check without namespace
                generatedType = type.Assembly.GetType($"{type.Namespace}.{type.Name}TableMapping", false, true);
            }
            if (generatedType == null)
            {
                // Check in all loaded assemblies
                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    generatedType = asm.GetType($"{type.Namespace}.{type.Name}TableMapping", false, true);
                    if (generatedType != null) break;
                }
            }

            if (generatedType != null)
            {
                // Check if it implements ISQLiteTableMapping<T>
                var interfaceType = typeof(NkkinSqlite.ISQLiteTableMapping<>).MakeGenericType(type);
                if (interfaceType.IsAssignableFrom(generatedType))
                {
                    var instance = Activator.CreateInstance(generatedType)!;
                    return new TableMapping(instance, createFlags, storeDateTimeAsTicks, storeTimeSpanAsTicks);
                }
            }
        }
        catch
        {
            // Ignore any errors and fall back to reflection
        }
        return null;
    }

    /// <summary>
    /// Creates a TableMapping from a source-generated ISQLiteTableMapping implementation.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2074", Justification = "Generated mapping types are preserved.")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Legacy reflection path only runs for pre-ISQLiteGeneratedMapping types when dynamic code is available.")]
    internal TableMapping(
        object sourceMapping,
        CreateFlags createFlags,
        bool storeDateTimeAsTicks,
        bool storeTimeSpanAsTicks)
    {
        CreateFlags = createFlags;
        if (sourceMapping is ISQLiteGeneratedMapping generated)
        {
            Generated = generated;
            MappedType = generated.MappedType;
            TableName = generated.TableName;
            WithoutRowId = generated.WithoutRowId;
            Columns = generated.Columns;
            PK = generated.PK;
            AutoPk = generated.AutoPk;
            HasAutoIncPK = AutoPk != null;
            InsertColumns = generated.InsertColumns;
            InsertOrReplaceColumns = generated.InsertOrReplaceColumns;
            GetByPrimaryKeySql = generated.GetByPrimaryKeySql;
            Method = MapMethod.ByName;
            CompiledSetters = ImmutableArray<CompiledSetter>.Empty;

            // With a JIT, compiled (IL) readers and binders are ~2× faster than calling the generated accessors per
            // column, but they need each column's member. Under NativeAOT the generated code is used as is.
            if (RuntimeFeature.IsDynamicCodeCompiled)
                AttachGeneratedMembers(MappedType, Columns);
            return;
        }

        var type = sourceMapping.GetType();
        var instance = sourceMapping;

        MappedType = type.GetMethod("CreateInstance")!.Invoke(instance, null)!.GetType();

        TableName = (string)type.GetProperty("TableName")!.GetValue(instance)!;
        WithoutRowId = (bool)type.GetProperty("WithoutRowId")!.GetValue(instance)!;
        Columns = (ImmutableArray<Column>)type.GetProperty("Columns")!.GetValue(instance)!;
        PK = (Column?)type.GetProperty("PK")!.GetValue(instance);
        AutoPk = (Column?)type.GetProperty("AutoPk")!.GetValue(instance);
        HasAutoIncPK = AutoPk != null;
        InsertColumns = (ImmutableArray<Column>)type.GetProperty("InsertColumns")!.GetValue(instance)!;
        InsertOrReplaceColumns = (ImmutableArray<Column>)type.GetProperty("InsertOrReplaceColumns")!.GetValue(instance)!;
        GetByPrimaryKeySql = (string)type.GetProperty("GetByPrimaryKeySql")!.GetValue(instance)!;

        // Use position-based mapping by default since source generator emits in declaration order
        Method = MapMethod.ByName;

        // Pre-compile setters for ByPosition mapping (fast path)
        if (Method == MapMethod.ByPosition)
        {
            var builder = ImmutableArray.CreateBuilder<CompiledSetter>(Columns.Length);
            foreach (var column in Columns)
            {
                var setter = FastColumnSetter.CreateFastSetterDirect(
                    null!, column, MappedType,
                    storeDateTimeAsTicks, storeTimeSpanAsTicks);
                builder.Add(new CompiledSetter(column, setter));
            }
            CompiledSetters = builder.ToImmutable();
        }
        else
        {
            CompiledSetters = ImmutableArray<CompiledSetter>.Empty;
        }
    }

    /// <summary>
    /// Clears the mapping cache (mainly for testing).
    /// </summary>
    public static void ClearCache()
    {
        _cacheLock.EnterWriteLock();
        try
        {
            _cache.Clear();
        }
        finally
        {
            _cacheLock.ExitWriteLock();
        }
    }

    private TableMapping(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor | DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicFields)]
        Type type,
        CreateFlags createFlags,
        bool storeDateTimeAsTicks = true,
        bool storeTimeSpanAsTicks = true)
    {
        MappedType = type;
        CreateFlags = createFlags;

        var tableAttr = type.GetCustomAttribute<TableAttribute>();
        TableName = tableAttr?.Name ?? type.Name;
        WithoutRowId = tableAttr?.WithoutRowId ?? false;

        var members = GetPublicMembers(type);
        var columnsBuilder = ImmutableArray.CreateBuilder<Column>(members.Count);

        Column? autoPk = null;
        Column? pk = null;
        bool pkAssigned = false;

        foreach (var member in members)
        {
            if (member.IsDefined(typeof(IgnoreAttribute), true))
                continue;

            var column = new Column(member, createFlags, pkAssigned);
            columnsBuilder.Add(column);

            if (column.IsAutoInc && column.IsPK)
            {
                autoPk = column;
            }
            if (column.IsPK)
            {
                pk = column;
                pkAssigned = true;
            }
        }

        Columns = columnsBuilder.ToImmutable();
        AutoPk = autoPk;
        PK = pk;
        Method = type.Name.StartsWith("ValueTuple`", StringComparison.Ordinal) ? MapMethod.ByPosition : MapMethod.ByName;

        if (PK != null)
        {
            GetByPrimaryKeySql = $"select * from \"{TableName}\" where \"{PK.Name}\" = ?";
        }
        else
        {
            GetByPrimaryKeySql = $"select * from \"{TableName}\" limit 1";
        }

        InsertColumns = Columns.Where(c => !c.IsAutoInc).ToImmutableArray();
        InsertOrReplaceColumns = Columns;

        // Pre-compile setters for ByPosition mapping (fast path)
        if (Method == MapMethod.ByPosition)
        {
            var builder = ImmutableArray.CreateBuilder<CompiledSetter>(Columns.Length);
            foreach (var column in Columns)
            {
                var setter = FastColumnSetter.CreateFastSetterDirect(
                    null!, column, MappedType,
                    storeDateTimeAsTicks, storeTimeSpanAsTicks);
                builder.Add(new CompiledSetter(column, setter));
            }
            CompiledSetters = builder.ToImmutable();
        }
        else
        {
            CompiledSetters = ImmutableArray<CompiledSetter>.Empty;
        }
    }

    /// <summary>
    /// Gets a cached TableMapping for the given type, or creates a new one.
    /// </summary>
    /// <param name="type">The type to map.</param>
    /// <param name="createFlags">Optional creation flags.</param>
    /// <returns>The TableMapping instance.</returns>
    [Obsolete("Use the overload with storeDateTimeAsTicks and storeTimeSpanAsTicks parameters instead.")]
    public static TableMapping Get(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor | DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicFields)]
        Type type,
        CreateFlags createFlags)
    {
        return Get(type, createFlags, true, true);
    }

    private static IReadOnlyList<MemberInfo> GetPublicMembers(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicFields)]
        Type type)
    {
        if (type.Name.StartsWith("ValueTuple`"))
        {
            return GetFieldsFromValueTuple(type);
        }

        var members = new List<MemberInfo>();
        var memberNames = new HashSet<string>();

        var currentType = type;
        while (currentType != null && currentType != typeof(object))
        {
            var properties = currentType.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(p => !memberNames.Contains(p.Name) &&
                           p.CanRead && p.CanWrite &&
                           p.GetMethod != null && p.SetMethod != null &&
                           p.GetMethod.IsPublic && p.SetMethod.IsPublic)
                // Sort by MetadataToken to preserve declaration order
                .OrderBy(p => p.MetadataToken);

            foreach (var prop in properties)
            {
                members.Add(prop);
                memberNames.Add(prop.Name);
            }

            currentType = currentType.BaseType;
        }

        return members;
    }

    private static IReadOnlyList<MemberInfo> GetFieldsFromValueTuple(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields)]
        Type type)
    {
        var fields = type.GetFields(BindingFlags.Public | BindingFlags.Instance);
        if (fields.Length >= 8)
            throw new NotSupportedException("ValueTuple with more than 7 members not supported due to nesting");
        return fields;
    }

    /// <summary>
    /// Sets the auto-increment primary key value on an object.
    /// </summary>
    public void SetAutoIncPK(object obj, long id)
    {
        if (AutoPk != null)
        {
            AutoPk.SetValue(obj, Convert.ChangeType(id, AutoPk.ColumnType, null));
        }
    }

    /// <summary>
    /// Finds a column by property name.
    /// </summary>
    private QueryTemplateCache? _queryTemplates;

    /// <summary>Translated LINQ queries over this table, keyed by query shape.</summary>
    internal QueryTemplateCache QueryTemplates =>
        _queryTemplates ?? Interlocked.CompareExchange(ref _queryTemplates, new QueryTemplateCache(), null) ?? _queryTemplates!;

    public Column? FindColumnWithPropertyName(string propertyName)
    {
        return Columns.FirstOrDefault(c => c.PropertyName == propertyName);
    }

    /// <summary>
    /// Finds a column by column name (case-insensitive).
    /// </summary>
    public Column? FindColumn(string columnName)
    {
        if (Method != MapMethod.ByName)
            throw new InvalidOperationException($"This {nameof(TableMapping)} is not mapped by name, but {Method}.");

        return Columns.FirstOrDefault(c => string.Equals(c.Name, columnName, StringComparison.OrdinalIgnoreCase));
    }

    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Best effort: a trimmed member leaves the column on the generated accessors.")]
    private static void AttachGeneratedMembers(Type type, ImmutableArray<Column> columns)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        foreach (var column in columns)
        {
            if (column.Member != null || string.IsNullOrEmpty(column.PropertyName))
                continue;
            MemberInfo? member = type.GetProperty(column.PropertyName, flags) is { GetMethod: not null, SetMethod: not null } property
                ? property
                : type.GetField(column.PropertyName, flags);
            if (member != null)
                column.AttachMember(member);
        }
    }

    /// <summary>
    /// Represents a column in a table mapping.
    /// </summary>
    public sealed class Column
    {
        private MemberInfo? _member;
        private readonly Func<object, object?> _getValue;
        private readonly Action<object, object?> _setValue;

        /// <summary>
        /// Gets the column name in the database.
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// Gets the PropertyInfo if this column maps to a property.
        /// </summary>
        public PropertyInfo? PropertyInfo => _member as PropertyInfo;

        /// <summary>
        /// Gets the reflected member (property or field). <c>null</c> for generated mappings under NativeAOT, where
        /// the generated accessors are used instead.
        /// </summary>
        internal MemberInfo? Member => _member;

        /// <summary>Links a generated column to its member so compiled readers and binders can use it (JIT only).</summary>
        internal void AttachMember(MemberInfo member) => _member ??= member;

        /// <summary>
        /// Gets the property/field name in the CLR type.
        /// </summary>
        public string PropertyName { get; }

        /// <summary>
        /// Gets the CLR type of the column.
        /// </summary>
        public Type ColumnType { get; }

        /// <summary>
        /// Gets the collation sequence.
        /// </summary>
        public string Collation { get; }

        /// <summary>
        /// Gets whether this column is auto-incrementing.
        /// </summary>
        public bool IsAutoInc { get; }

        /// <summary>
        /// Gets whether this column is an auto-generated GUID.
        /// </summary>
        public bool IsAutoGuid { get; }

        /// <summary>
        /// Gets whether this column is the primary key.
        /// </summary>
        public bool IsPK { get; }

        /// <summary>
        /// Gets the indices for this column.
        /// </summary>
        public ImmutableArray<IndexedAttribute> Indices { get; }

        /// <summary>
        /// Gets whether this column allows null values.
        /// </summary>
        public bool IsNullable { get; }

        /// <summary>
        /// Gets the maximum string length, if specified.
        /// </summary>
        public int? MaxStringLength { get; }

        /// <summary>
        /// Gets whether this column stores enums as text.
        /// </summary>
        public bool StoreAsText { get; }

        /// <summary>
        /// Gets the check constraint expression, if specified.
        /// </summary>
        public string? CheckExpression { get; }

        /// <summary>Initializes a column with metadata and accessors supplied by generated code.</summary>
        public Column(string name, Type columnType, string collation, bool isAutoInc, bool isAutoGuid,
            bool isPrimaryKey, ImmutableArray<IndexedAttribute> indices, bool isNullable, int? maxStringLength,
            bool storeAsText, string propertyName, Func<object, object?> getValue, Action<object, object?> setValue)
        {
            Name = name;
            ColumnType = columnType;
            Collation = collation;
            IsAutoInc = isAutoInc;
            IsAutoGuid = isAutoGuid;
            IsPK = isPrimaryKey;
            Indices = indices;
            IsNullable = isNullable;
            MaxStringLength = maxStringLength;
            StoreAsText = storeAsText;
            PropertyName = propertyName;
            _getValue = getValue;
            _setValue = setValue;
        }

        internal Column(MemberInfo member, CreateFlags createFlags, bool pkAlreadyAssigned = false)
        {
            _member = member;
            PropertyName = member.Name;
            var memberType = GetMemberType(member);

            var colAttr = member.GetCustomAttribute<ColumnAttribute>();
            Name = colAttr?.Name ?? member.Name;

            ColumnType = Nullable.GetUnderlyingType(memberType) ?? memberType;
            Collation = Orm.GetCollation(member);

            var isPkAttr = member.IsDefined(typeof(PrimaryKeyAttribute), true);
            var isImplicitPk = (createFlags & CreateFlags.ImplicitPK) != 0 &&
                               string.Equals(member.Name, Orm.ImplicitPkName, StringComparison.OrdinalIgnoreCase);
            // AutoIncPK implies ImplicitPK for the "Id" column
            var autoIncImpliesPk = (createFlags & CreateFlags.AutoIncPK) != 0 &&
                                   string.Equals(member.Name, Orm.ImplicitPkName, StringComparison.OrdinalIgnoreCase);

            // Only the first PrimaryKey attribute becomes the actual PK
            // Subsequent ones get a unique index instead
            var isPk = isPkAttr || isImplicitPk || autoIncImpliesPk;
            if (isPk && pkAlreadyAssigned)
            {
                isPk = false;
                // Add unique index for additional primary keys
                var indices = member.GetCustomAttributes<IndexedAttribute>(true).ToArray();
                var newIndices = new List<IndexedAttribute>(indices)
                {
                    new IndexedAttribute { Unique = true }
                };
                Indices = newIndices.ToImmutableArray();
            }
            else
            {
                var indices = member.GetCustomAttributes<IndexedAttribute>(true).ToArray();
                if (indices.Length == 0 && !isPk &&
                    (createFlags & CreateFlags.ImplicitIndex) != 0 &&
                    Name.EndsWith(Orm.ImplicitIndexSuffix, StringComparison.OrdinalIgnoreCase))
                {
                    indices = [new IndexedAttribute()];
                }
                Indices = [.. indices];
            }
            IsPK = isPk;

            var isAutoAttr = member.IsDefined(typeof(AutoIncrementAttribute), true);
            // Only apply implicit AutoIncPK to integer primary keys (not strings, Guids, etc.)
            var isIntegerType = ColumnType == typeof(int) || ColumnType == typeof(long) ||
                                ColumnType == typeof(short) || ColumnType == typeof(byte) ||
                                ColumnType == typeof(uint) || ColumnType == typeof(ulong) ||
                                ColumnType == typeof(ushort) || ColumnType == typeof(sbyte);
            var isImplicitAuto = IsPK && isIntegerType && ((createFlags & CreateFlags.AutoIncPK) != 0 || isAutoAttr);
            var isAuto = isAutoAttr || isImplicitAuto;

            IsAutoGuid = isAuto && ColumnType == typeof(Guid);
            IsAutoInc = isAuto && !IsAutoGuid;

            IsNullable = !(IsPK || member.IsDefined(typeof(NotNullAttribute), true));

            var maxLenAttr = member.GetCustomAttribute<MaxLengthAttribute>(true);
            MaxStringLength = maxLenAttr?.Value;

            StoreAsText = memberType.GetTypeInfo().IsDefined(typeof(StoreAsTextAttribute), true);

            var checkAttr = member.GetCustomAttribute<CheckAttribute>(true);
            CheckExpression = checkAttr?.Expression;

            // Compile fast get/set delegates
            (_getValue, _setValue) = CreateAccessors(member);
        }

        private static (Func<object, object?>, Action<object, object?>) CreateAccessors(MemberInfo member)
        {
            if (member is PropertyInfo prop)
            {
                var getMethod = prop.GetGetMethod(true)!;
                var setMethod = prop.GetSetMethod(true)!;

                // Use expression trees to create properly typed delegates that handle boxing/unboxing
                var getDelegate = CreateGetterDelegate(getMethod);
                var setDelegate = CreateSetterDelegate(setMethod);

                return (getDelegate, setDelegate);
            }
            else if (member is FieldInfo field)
            {
                var getDelegate = (Func<object, object?>)(obj => field.GetValue(obj));
                var setDelegate = (Action<object, object?>)( (obj, val) => field.SetValue(obj, val) );
                return (getDelegate, setDelegate);
            }

            throw new InvalidProgramException("TableMapping only supports properties and fields");
        }

        private static Func<object, object?> CreateGetterDelegate(MethodInfo getMethod)
        {
            var instanceType = getMethod.DeclaringType!;
            var returnType = getMethod.ReturnType;

            // Parameter: object instance
            var instanceParam = Expression.Parameter(typeof(object), "instance");

            // Cast instance to the declaring type
            var instanceCast = Expression.Convert(instanceParam, instanceType);

            // Call the getter
            var call = Expression.Call(instanceCast, getMethod);

            // Box the result if it's a value type
            Expression boxed;
            if (returnType.IsValueType)
            {
                boxed = Expression.Convert(call, typeof(object));
            }
            else
            {
                boxed = call;
            }

            // Lambda: object => object
            var lambda = Expression.Lambda<Func<object, object?>>(boxed, instanceParam);
            return lambda.Compile();
        }

        private static Action<object, object?> CreateSetterDelegate(MethodInfo setMethod)
        {
            var instanceType = setMethod.DeclaringType!;
            var parameters = setMethod.GetParameters();

            if (parameters.Length < 2)
            {
                // Fallback to reflection
                return (obj, val) => setMethod.Invoke(obj, [val]);
            }

            var valueType = parameters[1].ParameterType;

            // Parameters: object instance, object value
            var instanceParam = Expression.Parameter(typeof(object), "instance");
            var valueParam = Expression.Parameter(typeof(object), "value");

            // Cast instance to the declaring type
            var instanceCast = Expression.Convert(instanceParam, instanceType);

            // Unbox/cast the value
            Expression valueCast;
            if (valueType == typeof(object))
            {
                valueCast = valueParam;
            }
            else if (valueType.IsValueType)
            {
                // For value types, unbox (handles nullable via Convert)
                valueCast = Expression.Unbox(valueParam, valueType);
            }
            else
            {
                // For reference types, cast
                valueCast = Expression.Convert(valueParam, valueType);
            }

            // Call the setter
            var call = Expression.Call(instanceCast, setMethod, valueCast);

            // Lambda: (object, object) => void
            var lambda = Expression.Lambda<Action<object, object?>>(call, instanceParam, valueParam);
            return lambda.Compile();
        }

        /// <summary>
        /// Gets the value of this column from an object.
        /// </summary>
        public object? GetValue(object obj) => _getValue(obj);

        /// <summary>
        /// Sets the value of this column on an object.
        /// </summary>
        public void SetValue(object obj, object? val)
        {
            if (val != null && ColumnType.GetTypeInfo().IsEnum)
            {
                // Only convert if val is not already the enum type (avoid double conversion)
                var valType = val.GetType();
                if (!valType.IsEnum || valType != ColumnType)
                {
                    val = Enum.ToObject(ColumnType, val);
                }
            }
            _setValue(obj, val);
        }

        private static Type GetMemberType(MemberInfo m) => m switch
        {
            PropertyInfo p => p.PropertyType,
            FieldInfo f => f.FieldType,
            _ => throw new InvalidProgramException("TableMapping supports properties or fields only")
        };
    }
}