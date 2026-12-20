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

using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;

namespace NkkinSqlite;

/// <summary>
/// Turns the current row of a statement into an instance of a mapped type.
/// </summary>
/// <remarks>
/// A materializer is built once per (mapping, result-column layout, connection settings) and cached on the
/// <see cref="TableMapping"/>, so steady-state queries never touch reflection or the expression compiler.
/// When dynamic code is compiled (JIT) the whole row is read by a single compiled delegate that calls the native
/// column accessors directly; otherwise (NativeAOT, interpreter) a per-column loop is used.
/// </remarks>
internal sealed class RowMaterializer
{
    private readonly Func<IntPtr, sqlite3_stmt, SQLiteConnection, object>? _compiled;
    private readonly TableMapping _mapping;
    private readonly TableMapping.Column?[] _columns;
    private readonly ISQLiteGeneratedMapping? _generated;
    private readonly int[]? _generatedColumns; // result ordinal → index in the generated mapping's Columns (-1: unmapped)
    private readonly bool _generatedInOrder;    // result columns are exactly the mapping's columns, in order

    private RowMaterializer(TableMapping mapping, TableMapping.Column?[] columns, Func<IntPtr, sqlite3_stmt, SQLiteConnection, object>? compiled)
    {
        _mapping = mapping;
        _columns = columns;
        _compiled = compiled;

        // Without compiled code (NativeAOT), prefer the source-generated typed readers over boxed member access.
        if (compiled == null && mapping.Generated is { } generated)
        {
            _generated = generated;
            _generatedColumns = new int[columns.Length];
            for (var i = 0; i < columns.Length; i++)
                _generatedColumns[i] = columns[i] == null ? -1 : generated.Columns.IndexOf(columns[i]!);
            _generatedInOrder = columns.Length == generated.Columns.Length;
            for (var i = 0; i < columns.Length && _generatedInOrder; i++)
                _generatedInOrder = _generatedColumns[i] == i;
        }
    }

    /// <summary>Gets whether this materializer needs the raw statement pointer.</summary>
    internal bool UsesPointer => _compiled != null;

    internal Func<IntPtr, sqlite3_stmt, SQLiteConnection, object>? Compiled => _compiled;

    /// <summary>Creates an object from the current row.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal object Read(PreparedStatement statement, SQLiteConnection connection)
    {
        if (_compiled != null)
            return _compiled(statement.Ptr, statement.Handle, connection);
        if (_generated != null)
            return ReadGenerated(statement, connection);
        return ReadSlow(statement.Handle, connection);
    }

    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "Mapped types are rooted by the caller's generic instantiation.")]
    private object ReadSlow(sqlite3_stmt stmt, SQLiteConnection connection)
    {
        var obj = Activator.CreateInstance(_mapping.MappedType, nonPublic: true)!;
        var columns = _columns;
        for (var i = 0; i < columns.Length; i++)
        {
            var column = columns[i];
            if (column != null)
                SetFromColumn(obj, stmt, i, column, connection);
        }
        return obj;
    }

    private object ReadGenerated(PreparedStatement statement, SQLiteConnection connection) =>
        _generated!.ReadRow(new SQLiteRow(statement, connection), _generatedColumns!, _generatedInOrder);

    /// <summary>
    /// AppContext switch <c>NkkinSqlite.ForceGeneratedReaders</c>: use source-generated readers even when dynamic code is
    /// available (diagnostics/tests; under NativeAOT they are used automatically).
    /// </summary>
    private static bool ForceGeneratedReaders =>
        AppContext.TryGetSwitch("NkkinSqlite.ForceGeneratedReaders", out var force) && force;

    /// <summary>Generic (boxed) column assignment used for types without a specialized fast reader.</summary>
    internal static void SetFromColumn(object obj, sqlite3_stmt stmt, int index, TableMapping.Column column, SQLiteConnection connection)
    {
        var colType = RawApi.sqlite3_column_type(stmt, index);
        if (colType != RawApi.SQLITE_NULL)
            column.SetValue(obj, SQLiteCommand.ReadColumn(stmt, index, colType, column.ColumnType, connection));
    }

    // ------------------------------------------------------------------ building & caching

    private readonly record struct Key(string Layout, bool DateTimeTicks, bool TimeSpanTicks, string DateTimeFormat, DateTimeStyles DateTimeStyle, bool Pointer);

    private static readonly ConditionalWeakTable<TableMapping, ConcurrentDictionary<Key, RowMaterializer>> s_cache = new();

    /// <summary>Gets (or builds) the materializer for the statement's current result layout.</summary>
    internal static RowMaterializer Get(TableMapping mapping, PreparedStatement statement, SQLiteConnection connection)
    {
        // Fast path: same statement + mapping as last time and the statement has not been re-prepared.
        var reprepare = statement.ReprepareCount;
        if (statement.Plan != null && ReferenceEquals(statement.PlanMapping, mapping) && reprepare >= 0 && statement.PlanReprepareCount == reprepare)
            return statement.Plan;

        var columnCount = statement.Ptr != IntPtr.Zero
            ? NativeFast.sqlite3_column_count(statement.Ptr)
            : RawApi.sqlite3_column_count(statement.Handle);

        string[] names;
        string layout;
        if (mapping.Method == MapMethod.ByName)
        {
            names = new string[columnCount];
            for (var i = 0; i < columnCount; i++)
            {
                names[i] = statement.Ptr != IntPtr.Zero
                    ? NativeFast.ReadColumnName(statement.Ptr, i)
                    : RawApi.sqlite3_column_name(statement.Handle, i).utf8_to_string() ?? string.Empty;
            }
            layout = string.Join('\u0001', names);
        }
        else
        {
            names = [];
            layout = "#" + columnCount.ToString(CultureInfo.InvariantCulture);
        }

        var usePointer = statement.Ptr != IntPtr.Zero && RuntimeFeature.IsDynamicCodeCompiled
            && !(ForceGeneratedReaders && mapping.Generated != null);
        var key = new Key(layout, connection.StoreDateTimeAsTicks, connection.StoreTimeSpanAsTicks, connection.DateTimeStringFormat, connection.DateTimeStyle, usePointer);
        var perMapping = s_cache.GetValue(mapping, static _ => new ConcurrentDictionary<Key, RowMaterializer>());
        if (!perMapping.TryGetValue(key, out var materializer))
        {
            materializer = Build(mapping, names, columnCount, connection, usePointer);
            materializer = perMapping.GetOrAdd(key, materializer);
        }

        statement.PlanMapping = mapping;
        statement.Plan = materializer;
        statement.PlanReprepareCount = reprepare;
        return materializer;
    }

    private static RowMaterializer Build(TableMapping mapping, string[] names, int columnCount, SQLiteConnection connection, bool usePointer)
    {
        var columns = new TableMapping.Column?[columnCount];
        if (mapping.Method == MapMethod.ByName)
        {
            for (var i = 0; i < columnCount; i++)
                columns[i] = mapping.FindColumn(names[i]) ?? mapping.FindColumnWithPropertyName(names[i]);
        }
        else
        {
            var copy = Math.Min(columnCount, mapping.Columns.Length);
            for (var i = 0; i < copy; i++)
                columns[i] = mapping.Columns[i];
        }

        Func<IntPtr, sqlite3_stmt, SQLiteConnection, object>? compiled = null;
        if (usePointer)
        {
            try
            {
                compiled = Compile(mapping, columns, connection);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException or MissingMethodException)
            {
                compiled = null; // exotic member shapes: use the generic path
            }
        }
        return new RowMaterializer(mapping, columns, compiled);
    }

    // ------------------------------------------------------------------ expression compilation

    private static readonly MethodInfo s_columnInt = typeof(NativeFast).GetMethod(nameof(NativeFast.sqlite3_column_int), BindingFlags.Static | BindingFlags.NonPublic)!;
    private static readonly MethodInfo s_columnInt64 = typeof(NativeFast).GetMethod(nameof(NativeFast.sqlite3_column_int64), BindingFlags.Static | BindingFlags.NonPublic)!;
    private static readonly MethodInfo s_columnDouble = typeof(NativeFast).GetMethod(nameof(NativeFast.sqlite3_column_double), BindingFlags.Static | BindingFlags.NonPublic)!;
    private static readonly MethodInfo s_columnType = typeof(NativeFast).GetMethod(nameof(NativeFast.sqlite3_column_type), BindingFlags.Static | BindingFlags.NonPublic)!;
    private static readonly MethodInfo s_readText = typeof(NativeFast).GetMethod(nameof(NativeFast.ReadText), BindingFlags.Static | BindingFlags.NonPublic)!;
    private static readonly MethodInfo s_readGuid = typeof(NativeFast).GetMethod(nameof(NativeFast.ReadGuid), BindingFlags.Static | BindingFlags.NonPublic)!;
    private static readonly MethodInfo s_readBlob = typeof(NativeFast).GetMethod(nameof(NativeFast.ReadBlob), BindingFlags.Static | BindingFlags.NonPublic)!;
    private static readonly MethodInfo s_setFromColumn = typeof(RowMaterializer).GetMethod(nameof(SetFromColumn), BindingFlags.Static | BindingFlags.NonPublic)!;
    private static readonly MethodInfo s_parseDateTime = typeof(RowMaterializer).GetMethod(nameof(ParseDateTime), BindingFlags.Static | BindingFlags.NonPublic)!;
    private static readonly MethodInfo s_parseTimeSpan = typeof(TimeSpan).GetMethod(nameof(TimeSpan.Parse), [typeof(string)])!;
    private static readonly MethodInfo s_enumFromText = typeof(RowMaterializer).GetMethod(nameof(EnumFromText), BindingFlags.Static | BindingFlags.NonPublic)!;

    private static DateTime ParseDateTime(string text, string format, DateTimeStyles style) =>
        DateTime.ParseExact(text, format, CultureInfo.InvariantCulture, style);

    private static object EnumFromText(Type enumType, string text) => Enum.Parse(enumType, text, true);

    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Only used when RuntimeFeature.IsDynamicCodeCompiled is true.")]
    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "Mapped types are rooted by the caller's generic instantiation.")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "JIT-only materializer; NativeAOT uses ISQLiteGeneratedMapping.ReadRow.")]
    [UnconditionalSuppressMessage("Trimming", "IL2077", Justification = "Mapped types are rooted by the caller's generic instantiation.")]
    private static Func<IntPtr, sqlite3_stmt, SQLiteConnection, object> Compile(TableMapping mapping, TableMapping.Column?[] columns, SQLiteConnection connection)
    {
        var type = mapping.MappedType;
        var ptr = Expression.Parameter(typeof(IntPtr), "p");
        var handle = Expression.Parameter(typeof(sqlite3_stmt), "h");
        var conn = Expression.Parameter(typeof(SQLiteConnection), "c");

        var body = new List<Expression>();
        var variables = new List<ParameterExpression>();

        // Value types are filled through a box so that the generic per-column setters mutate the returned instance.
        var isValueType = type.IsValueType;
        var obj = Expression.Variable(isValueType ? typeof(object) : type, "obj");
        variables.Add(obj);

        var ctor = type.GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, Type.EmptyTypes);
        Expression create = isValueType
            ? Expression.Convert(Expression.New(type), typeof(object))
            : ctor != null
                ? Expression.New(ctor)
                // No parameterless constructor at all (Activator.CreateInstance would throw the same exception).
                : Expression.Throw(
                    Expression.Constant(new MissingMethodException($"{type} needs a parameterless constructor to be read from a query.")),
                    type);
        body.Add(Expression.Assign(obj, create));

        var nullConst = Expression.Constant(RawApi.SQLITE_NULL);
        for (var i = 0; i < columns.Length; i++)
        {
            var column = columns[i];
            if (column == null)
                continue;
            var index = Expression.Constant(i);
            var member = isValueType ? null : column.Member;
            var memberType = member switch
            {
                PropertyInfo p when p.SetMethod != null && p.GetIndexParameters().Length == 0 => p.PropertyType,
                FieldInfo f when !f.IsInitOnly && !f.IsLiteral => f.FieldType,
                _ => null,
            };

            if (member == null || memberType == null)
            {
                body.Add(Expression.Call(s_setFromColumn, Expression.Convert(obj, typeof(object)), handle, index, Expression.Constant(column), conn));
                continue;
            }

            var target = member is PropertyInfo prop ? Expression.Property(obj, prop) : Expression.Field(obj, (FieldInfo)member);
            var underlying = Nullable.GetUnderlyingType(memberType);
            var valueType = underlying ?? memberType;

            Expression Wrap(Expression value) => underlying != null ? Expression.Convert(value, memberType) : value;
            Expression NotNull() => Expression.NotEqual(Expression.Call(s_columnType, ptr, index), nullConst);

            // Numeric: read the value first and only ask for the column type when the value is zero (the only
            // ambiguous case), which keeps exact "NULL leaves the member untouched" semantics with one native call.
            Expression NumericAssign(MethodInfo reader, Type rawType, Func<Expression, Expression> convert)
            {
                var v = Expression.Variable(rawType, "v" + i);
                var zero = Expression.Default(rawType);
                return Expression.Block([v],
                    Expression.Assign(v, Expression.Call(reader, ptr, index)),
                    Expression.IfThen(
                        Expression.OrElse(Expression.NotEqual(v, zero), NotNull()),
                        Expression.Assign(target, Wrap(convert(v)))));
            }

            Expression TextAssign(Func<Expression, Expression> convert)
            {
                var t = Expression.Variable(typeof(string), "t" + i);
                return Expression.Block([t],
                    Expression.Assign(t, Expression.Call(s_readText, ptr, index)),
                    Expression.IfThen(Expression.NotEqual(t, Expression.Constant(null, typeof(string))),
                        Expression.Assign(target, Wrap(convert(t)))));
            }

            Expression? assign = null;
            if (valueType == typeof(string))
                assign = TextAssign(t => t);
            else if (valueType == typeof(int))
                assign = NumericAssign(s_columnInt, typeof(int), v => v);
            else if (valueType == typeof(long))
                assign = NumericAssign(s_columnInt64, typeof(long), v => v);
            else if (valueType == typeof(double))
                assign = NumericAssign(s_columnDouble, typeof(double), v => v);
            else if (valueType == typeof(bool))
                assign = NumericAssign(s_columnInt, typeof(int), v => Expression.Equal(v, Expression.Constant(1)));
            else if (valueType == typeof(float) || valueType == typeof(decimal))
                assign = NumericAssign(s_columnDouble, typeof(double), v => Expression.Convert(v, valueType));
            else if (valueType == typeof(byte) || valueType == typeof(sbyte) || valueType == typeof(short) || valueType == typeof(ushort))
                assign = NumericAssign(s_columnInt, typeof(int), v => Expression.Convert(v, valueType));
            else if (valueType == typeof(uint) || valueType == typeof(ulong))
                assign = NumericAssign(s_columnInt64, typeof(long), v => Expression.Convert(v, valueType));
            else if (valueType == typeof(DateTime))
            {
                assign = connection.StoreDateTimeAsTicks
                    ? NumericAssign(s_columnInt64, typeof(long), v => Expression.New(typeof(DateTime).GetConstructor([typeof(long)])!, v))
                    : TextAssign(t => Expression.Call(s_parseDateTime, t, Expression.Constant(connection.DateTimeStringFormat), Expression.Constant(connection.DateTimeStyle)));
            }
            else if (valueType == typeof(TimeSpan))
            {
                assign = connection.StoreTimeSpanAsTicks
                    ? NumericAssign(s_columnInt64, typeof(long), v => Expression.New(typeof(TimeSpan).GetConstructor([typeof(long)])!, v))
                    : TextAssign(t => Expression.Call(s_parseTimeSpan, t));
            }
            else if (valueType == typeof(DateTimeOffset))
                assign = NumericAssign(s_columnInt64, typeof(long), v => Expression.New(typeof(DateTimeOffset).GetConstructor([typeof(long), typeof(TimeSpan)])!, v, Expression.Constant(TimeSpan.Zero)));
            else if (valueType == typeof(Guid))
                assign = Expression.IfThen(NotNull(), Expression.Assign(target, Wrap(Expression.Call(s_readGuid, ptr, index))));
            else if (valueType == typeof(Uri))
                assign = TextAssign(t => Expression.New(typeof(Uri).GetConstructor([typeof(string)])!, t));
            else if (valueType == typeof(StringBuilder))
                assign = TextAssign(t => Expression.New(typeof(StringBuilder).GetConstructor([typeof(string)])!, t));
            else if (valueType == typeof(UriBuilder))
                assign = TextAssign(t => Expression.New(typeof(UriBuilder).GetConstructor([typeof(string)])!, t));
            else if (valueType == typeof(byte[]))
                assign = Expression.IfThen(NotNull(), Expression.Assign(target, Expression.Call(s_readBlob, ptr, index)));
            else if (valueType.IsEnum)
            {
                // INTEGER → numeric conversion; TEXT → case-insensitive parse; NULL → untouched.
                var ty = Expression.Variable(typeof(int), "ty" + i);
                var enumUnderlying = Enum.GetUnderlyingType(valueType);
                var fromInt = Expression.Convert(Expression.Convert(Expression.Call(s_columnInt, ptr, index), enumUnderlying), valueType);
                var fromText = Expression.Convert(Expression.Call(s_enumFromText, Expression.Constant(valueType), Expression.Call(s_readText, ptr, index)), valueType);
                assign = Expression.Block([ty],
                    Expression.Assign(ty, Expression.Call(s_columnType, ptr, index)),
                    Expression.IfThen(Expression.NotEqual(ty, nullConst),
                        Expression.Assign(target, Wrap(Expression.Condition(
                            Expression.Equal(ty, Expression.Constant(RawApi.SQLITE_TEXT)), fromText, fromInt)))));
            }

            body.Add(assign ?? Expression.Call(s_setFromColumn, Expression.Convert(obj, typeof(object)), handle, index, Expression.Constant(column), conn));
        }

        body.Add(Expression.Convert(obj, typeof(object)));
        var lambda = Expression.Lambda<Func<IntPtr, sqlite3_stmt, SQLiteConnection, object>>(Expression.Block(variables, body), ptr, handle, conn);
        return lambda.Compile();
    }
}
