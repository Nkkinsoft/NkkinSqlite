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
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace NkkinSqlite;

/// <summary>
/// Compiled, boxing-free parameter binder for INSERT statements of one mapping.
/// </summary>
/// <remarks>
/// Reads each member with its real type and calls the matching native bind function directly, so inserting a row
/// allocates nothing beyond what SQLite itself needs. Types without a specialized binder go through
/// <see cref="SQLiteConnection.BindValue"/> (boxed), preserving every existing conversion rule.
/// </remarks>
internal sealed class InsertPlan
{
    /// <summary>Binds one object's columns starting after parameter <c>baseIndex</c> (0 for a single-row insert).</summary>
    internal readonly Action<object, PreparedStatement, SQLiteConnection, int> Bind;
    internal readonly Action<object, long>? SetRowId;

    private InsertPlan(Action<object, PreparedStatement, SQLiteConnection, int> bind, Action<object, long>? setRowId)
    {
        Bind = bind;
        SetRowId = setRowId;
    }

    private readonly record struct Key(TableMapping Mapping, int Kind, bool DateTimeTicks, bool TimeSpanTicks, string DateTimeFormat);

    private static readonly ConcurrentDictionary<Key, InsertPlan?> s_cache = new();

    /// <summary>Gets the compiled plan, or <c>null</c> when compiled code is unavailable (use the boxed path).</summary>
    internal static InsertPlan? Get(TableMapping mapping, bool replacing, SQLiteConnection connection) =>
        Get(mapping, replacing ? 1 : 0, connection, static (m, kind) => kind == 1 ? m.InsertOrReplaceColumns : m.InsertColumns);

    /// <summary>
    /// Gets the compiled binder for an UPDATE: the SET columns in order, then the primary key (the parameter order of
    /// <c>update … set a = ?, b = ? where pk = ?</c>).
    /// </summary>
    internal static InsertPlan? GetForUpdate(TableMapping mapping, TableMapping.Column[] setColumns, TableMapping.Column pk, SQLiteConnection connection) =>
        Get(mapping, 2, connection, (_, _) => [.. setColumns, pk]);

    private static InsertPlan? Get(TableMapping mapping, int kind, SQLiteConnection connection,
        Func<TableMapping, int, System.Collections.Immutable.ImmutableArray<TableMapping.Column>> columns)
    {
        if (!NativeFast.IsAvailable)
            return null;
        if (!RuntimeFeature.IsDynamicCodeCompiled)
        {
            if (mapping.Generated is not { SupportsGeneratedBind: true } gen)
                return null;
            Action<object, PreparedStatement, SQLiteConnection, int> bind = kind switch
            {
                0 => (o, s, c, baseIdx) => gen.BindInsert(o, new SQLiteBindTarget(s, c), baseIdx, replacing: false),
                1 => (o, s, c, baseIdx) => gen.BindInsert(o, new SQLiteBindTarget(s, c), baseIdx, replacing: true),
                _ => (o, s, c, baseIdx) => gen.BindUpdate(o, new SQLiteBindTarget(s, c), baseIdx),
            };
            Action<object, long>? setId = gen.AutoPk is { IsAutoInc: true }
                ? (o, id) => gen.TrySetAutoIncPk(o, id)
                : null;
            return new InsertPlan(bind, setId);
        }
        var key = new Key(mapping, kind, connection.StoreDateTimeAsTicks, connection.StoreTimeSpanAsTicks, connection.DateTimeStringFormat);
        if (s_cache.TryGetValue(key, out var plan))
            return plan;
        try
        {
            plan = Build(mapping, columns(mapping, kind), connection);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException)
        {
            plan = null;
        }
        return s_cache.GetOrAdd(key, plan);
    }

    // ------------------------------------------------------------------ binding helpers called by compiled code

    private static void BindString(IntPtr p, int index, string? value)
    {
        if (value == null)
            NativeFast.sqlite3_bind_null(p, index);
        else
            NativeFast.BindText(p, index, value);
    }

    private static readonly MethodInfo s_bindInt = typeof(NativeFast).GetMethod(nameof(NativeFast.sqlite3_bind_int), BindingFlags.Static | BindingFlags.NonPublic)!;
    private static readonly MethodInfo s_bindInt64 = typeof(NativeFast).GetMethod(nameof(NativeFast.sqlite3_bind_int64), BindingFlags.Static | BindingFlags.NonPublic)!;
    private static readonly MethodInfo s_bindDouble = typeof(NativeFast).GetMethod(nameof(NativeFast.sqlite3_bind_double), BindingFlags.Static | BindingFlags.NonPublic)!;
    private static readonly MethodInfo s_bindNull = typeof(NativeFast).GetMethod(nameof(NativeFast.sqlite3_bind_null), BindingFlags.Static | BindingFlags.NonPublic)!;
    private static readonly MethodInfo s_bindString = typeof(InsertPlan).GetMethod(nameof(BindString), BindingFlags.Static | BindingFlags.NonPublic)!;
    private static readonly MethodInfo s_bindBoxed = typeof(SQLiteConnection).GetMethod(nameof(SQLiteConnection.BindValue), BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static readonly FieldInfo s_ptrField = typeof(PreparedStatement).GetField(nameof(PreparedStatement.Ptr), BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static readonly MethodInfo s_getValue = typeof(TableMapping.Column).GetMethod(nameof(TableMapping.Column.GetValue))!;

    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Only used when RuntimeFeature.IsDynamicCodeCompiled is true.")]
    private static InsertPlan Build(TableMapping mapping, System.Collections.Immutable.ImmutableArray<TableMapping.Column> columns, SQLiteConnection connection)
    {
        var type = mapping.MappedType;
        if (type.IsValueType)
            throw new NotSupportedException();

        var objParam = Expression.Parameter(typeof(object), "o");
        var stmtParam = Expression.Parameter(typeof(PreparedStatement), "s");
        var connParam = Expression.Parameter(typeof(SQLiteConnection), "c");
        var baseParam = Expression.Parameter(typeof(int), "baseIndex");
        var obj = Expression.Variable(type, "obj");
        var ptr = Expression.Variable(typeof(IntPtr), "p");
        var body = new List<Expression>
        {
            Expression.Assign(obj, Expression.Convert(objParam, type)),
            Expression.Assign(ptr, Expression.Field(stmtParam, s_ptrField)),
        };

        for (var i = 0; i < columns.Length; i++)
        {
            var column = columns[i];
            Expression index = Expression.Add(baseParam, Expression.Constant(i + 1));
            Expression? read = column.Member switch
            {
                PropertyInfo prop when prop.GetMethod != null => Expression.Property(obj, prop),
                FieldInfo field => Expression.Field(obj, field),
                _ => null,
            };

            Expression BindBoxed(Expression value) =>
                Expression.Call(connParam, s_bindBoxed, stmtParam, index, Expression.Convert(value, typeof(object)));

            if (read == null)
            {
                body.Add(BindBoxed(Expression.Call(Expression.Constant(column), s_getValue, objParam)));
                continue;
            }

            var memberType = read.Type;
            var underlying = Nullable.GetUnderlyingType(memberType);
            var valueType = underlying ?? memberType;
            var value = Expression.Variable(memberType, "v" + i);
            Expression raw = underlying != null ? Expression.Property(value, "Value") : value;

            Expression? bind = null;
            if (valueType == typeof(int) || valueType == typeof(short) || valueType == typeof(byte) || valueType == typeof(sbyte) || valueType == typeof(ushort))
                bind = Expression.Call(s_bindInt, ptr, index, Expression.Convert(raw, typeof(int)));
            else if (valueType == typeof(bool))
                bind = Expression.Call(s_bindInt, ptr, index, Expression.Condition(raw, Expression.Constant(1), Expression.Constant(0)));
            else if (valueType == typeof(long) || valueType == typeof(uint))
                bind = Expression.Call(s_bindInt64, ptr, index, Expression.Convert(raw, typeof(long)));
            else if (valueType == typeof(ulong))
                bind = Expression.Call(s_bindInt64, ptr, index, Expression.Convert(raw, typeof(long))); // unchecked, as before
            else if (valueType == typeof(double) || valueType == typeof(float) || valueType == typeof(decimal))
                bind = Expression.Call(s_bindDouble, ptr, index, Expression.Convert(raw, typeof(double)));
            else if (valueType == typeof(string))
                bind = Expression.Call(s_bindString, ptr, index, raw);
            else if (valueType == typeof(DateTime) && connection.StoreDateTimeAsTicks)
                bind = Expression.Call(s_bindInt64, ptr, index, Expression.Property(raw, nameof(DateTime.Ticks)));
            else if (valueType == typeof(TimeSpan) && connection.StoreTimeSpanAsTicks)
                bind = Expression.Call(s_bindInt64, ptr, index, Expression.Property(raw, nameof(TimeSpan.Ticks)));
            else if (valueType == typeof(DateTimeOffset))
                bind = Expression.Call(s_bindInt64, ptr, index, Expression.Property(raw, nameof(DateTimeOffset.UtcTicks)));

            if (bind == null)
            {
                body.Add(BindBoxed(read)); // enums, Guid, byte[], text dates, ...: existing conversion rules
                continue;
            }

            if (underlying != null)
            {
                bind = Expression.IfThenElse(Expression.Property(value, "HasValue"), bind, Expression.Call(s_bindNull, ptr, index));
            }
            body.Add(Expression.Block([value], Expression.Assign(value, read), bind));
        }

        var bindLambda = Expression.Lambda<Action<object, PreparedStatement, SQLiteConnection, int>>(
            Expression.Block([obj, ptr], body), objParam, stmtParam, connParam, baseParam).Compile();

        return new InsertPlan(bindLambda, BuildRowIdSetter(mapping));
    }

    private static Action<object, long>? BuildRowIdSetter(TableMapping mapping)
    {
        var pk = mapping.AutoPk;
        if (pk == null || !pk.IsAutoInc)
            return null;
        if (pk.Member is not PropertyInfo { SetMethod: not null } prop)
            return null;
        var t = Nullable.GetUnderlyingType(prop.PropertyType) ?? prop.PropertyType;
        if (t != typeof(int) && t != typeof(long) && t != typeof(short) && t != typeof(uint) && t != typeof(ulong) && t != typeof(ushort) && t != typeof(byte) && t != typeof(sbyte))
            return null;

        var objParam = Expression.Parameter(typeof(object), "o");
        var idParam = Expression.Parameter(typeof(long), "id");
        // Checked conversion mirrors Convert.ChangeType's overflow behaviour.
        Expression value = Expression.ConvertChecked(idParam, t);
        if (t != prop.PropertyType)
            value = Expression.Convert(value, prop.PropertyType);
        var assign = Expression.Assign(Expression.Property(Expression.Convert(objParam, mapping.MappedType), prop), value);
        return Expression.Lambda<Action<object, long>>(assign, objParam, idParam).Compile();
    }
}
