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

using System.Collections;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;

namespace NkkinSqlite;

/// <summary>How a parameter value is prepared before binding.</summary>
internal enum SlotTransform : byte
{
    None,
    LikeEscape,
    /// <summary>The value is a collection, bound as one JSON array for <c>IN (SELECT value FROM json_each(?))</c>.</summary>
    JsonList,
    /// <summary>The value is a collection expanded into one parameter per element (template is not reusable).</summary>
    ExpandedList,
}

/// <summary>One <c>?</c> parameter of a query template and where its value comes from.</summary>
internal sealed class QuerySlot
{
    /// <summary>Index of the Where lambda that holds the value expression.</summary>
    public int Where;

    /// <summary>Child steps from the lambda body to the value expression (see <see cref="ExpressionPath"/>).</summary>
    public int[] Path = [];

    /// <summary>The value expression in the tree the template was translated from (compiled queries only).</summary>
    public Expression Node = null!;

    /// <summary>Enum type recovered from the compared column (C# lowers enum comparisons to integers).</summary>
    public Type? EnumType;

    public SlotTransform Transform;

    /// <summary>Prepares a raw value for binding (enum recovery, char → string, LIKE escaping, JSON lists).</summary>
    public object? Prepare(object? value, SQLiteConnection connection)
    {
        switch (Transform)
        {
            case SlotTransform.LikeEscape:
                return value == null ? null : QueryValues.EscapeLike(value.ToString()!);
            case SlotTransform.JsonList:
                return QueryValues.ToJsonArray(ExpressionPath.UnwrapCollection(value), EnumType, connection);
            default:
                return QueryValues.Normalize(value, EnumType);
        }
    }
}

/// <summary>
/// A translated LINQ query whose SQL depends only on the query's shape: every value is a parameter described by a
/// <see cref="QuerySlot"/>. Templates are cached per call site (<see cref="SQLiteQuerySite"/>), per structurally equal
/// query (<see cref="QueryTemplateCache"/>) and per compiled query, so translation happens once.
/// </summary>
internal sealed class QueryTemplate
{
    private const int MaxDirectInCount = 8;

    private SqlWithSuffix? _last;
    private readonly int _inSlotIndex;
    private readonly int _inStart;
    private readonly int _inLength;
    private readonly InVariant?[]? _inVariants;

    public QueryTemplate(
        TableMapping mapping,
        string sql,
        QuerySlot[] slots,
        bool reusable,
        bool hasSuffix,
        int inSlotIndex = -1,
        int inStart = 0,
        int inLength = 0)
    {
        Mapping = mapping;
        Sql = sql;
        Slots = slots;
        Reusable = reusable;
        HasSuffix = hasSuffix;
        _inSlotIndex = reusable && inSlotIndex >= 0 ? inSlotIndex : -1;
        _inStart = inStart;
        _inLength = inLength;
        if (_inSlotIndex >= 0)
            _inVariants = new InVariant?[MaxDirectInCount + 1];
    }

    public TableMapping Mapping { get; }

    /// <summary>SQL without the LIMIT/OFFSET suffix.</summary>
    public string Sql { get; }

    public QuerySlot[] Slots { get; }

    /// <summary>False when the SQL embeds value-dependent text (an expanded IN list); such templates are never cached.</summary>
    public bool Reusable { get; }

    /// <summary>True for SELECT templates, which accept a LIMIT/OFFSET suffix.</summary>
    public bool HasSuffix { get; }

    /// <summary>
    /// Returns the SQL for a LIMIT/OFFSET pair. LIMIT and OFFSET are integer literals rather than parameters because a
    /// bound LIMIT makes SQLite re-prepare the statement on every bind; the last combination is cached so the same
    /// string instance (and therefore the statement cache's identity slot) is reused.
    /// </summary>
    public string GetSql(int? limit, int? offset) => GetSql(Sql, ref _last, HasSuffix, limit, offset);

    private static string GetSql(string baseSql, ref SqlWithSuffix? cache, bool hasSuffix, int? limit, int? offset)
    {
        if (!hasSuffix || (limit == null && offset == null))
            return baseSql;
        var last = Volatile.Read(ref cache);
        if (last != null && last.Limit == limit && last.Offset == offset)
            return last.Sql;

        var sb = new StringBuilder(baseSql, baseSql.Length + 32);
        sb.Append(" limit ").Append(limit ?? -1); // SQLite needs LIMIT before OFFSET; -1 means "no limit"
        if (offset.HasValue)
            sb.Append(" offset ").Append(offset.Value);
        var sql = sb.ToString();
        Volatile.Write(ref cache, new SqlWithSuffix(limit, offset, sql));
        return sql;
    }

    [ThreadStatic]
    private static object?[][]? t_scratch;
    [ThreadStatic]
    private static int t_busyMask;

    private static object?[] RentScratch(int length)
    {
        if ((uint)length is >= 1 and <= 8)
        {
            var bit = 1 << length;
            if ((t_busyMask & bit) == 0)
            {
                t_busyMask |= bit;
                var pool = t_scratch ??= new object?[9][];
                return pool[length] ??= new object?[length];
            }
        }
        return new object?[length];
    }

    internal static void ReturnScratch(object?[]? args)
    {
        if (args == null)
            return;
        var length = args.Length;
        if ((uint)length is >= 1 and <= 8 && t_scratch is { } pool && ReferenceEquals(pool[length], args))
        {
            Array.Clear(args);
            t_busyMask &= ~(1 << length);
        }
    }

    /// <summary>Evaluates every slot against the Where lambdas of a query with the same shape.</summary>
    public object?[] EvaluateArgs(List<LambdaExpression> wheres, SQLiteConnection connection, bool allowScratch = false)
    {
        if (Slots.Length == 0)
            return [];

        if (!Reusable)
        {
            var list = new List<object?>(Slots.Length + 8);
            foreach (var slot in Slots)
            {
                var value = ExpressionEvaluator.Evaluate(ExpressionPath.Navigate(wheres[slot.Where].Body, slot.Path));
                if (slot.Transform == SlotTransform.ExpandedList)
                {
                    foreach (var item in ExpressionPath.UnwrapCollection(value))
                        list.Add(QueryValues.Normalize(item, slot.EnumType));
                }
                else
                {
                    list.Add(slot.Prepare(value, connection));
                }
            }
            return [.. list];
        }

        var args = allowScratch ? RentScratch(Slots.Length) : new object?[Slots.Length];
        for (var i = 0; i < Slots.Length; i++)
        {
            var slot = Slots[i];
            var node = ExpressionPath.Navigate(wheres[slot.Where].Body, slot.Path);
            args[i] = slot.Prepare(ExpressionEvaluator.Evaluate(node), connection);
        }
        return args;
    }

    /// <summary>
    /// Evaluates SQL and arguments for query execution, rewriting a single small <c>Contains</c> collection (0–8
    /// elements) to a cached <c>IN (?, …)</c> parameter list to avoid JSON serialization and <c>json_each</c>.
    /// </summary>
    public (string Sql, object?[] Args) BuildExecution(List<LambdaExpression> wheres, SQLiteConnection connection, int? limit, int? offset, bool allowScratch = false)
    {
        if (_inSlotIndex < 0)
            return (GetSql(limit, offset), EvaluateArgs(wheres, connection, allowScratch));

        var inSlot = Slots[_inSlotIndex];
        var rawValue = ExpressionEvaluator.Evaluate(ExpressionPath.Navigate(wheres[inSlot.Where].Body, inSlot.Path));
        if (rawValue is not ICollection collection || collection.Count > MaxDirectInCount)
        {
            var sql = GetSql(limit, offset);
            var fallbackArgs = allowScratch ? RentScratch(Slots.Length) : new object?[Slots.Length];
            for (var i = 0; i < Slots.Length; i++)
            {
                if (i == _inSlotIndex)
                {
                    fallbackArgs[i] = inSlot.Prepare(rawValue, connection);
                }
                else
                {
                    var slot = Slots[i];
                    var node = ExpressionPath.Navigate(wheres[slot.Where].Body, slot.Path);
                    fallbackArgs[i] = slot.Prepare(ExpressionEvaluator.Evaluate(node), connection);
                }
            }
            return (sql, fallbackArgs);
        }

        var n = collection.Count;
        var variant = GetInVariant(n);
        var execSql = GetSql(variant.BaseSql, ref variant.Last, HasSuffix, limit, offset);
        var totalArgs = Slots.Length - 1 + n;
        if (totalArgs == 0)
            return (execSql, []);

        var args = allowScratch ? RentScratch(totalArgs) : new object?[totalArgs];
        for (var i = 0; i < _inSlotIndex; i++)
        {
            var slot = Slots[i];
            var node = ExpressionPath.Navigate(wheres[slot.Where].Body, slot.Path);
            args[i] = slot.Prepare(ExpressionEvaluator.Evaluate(node), connection);
        }

        var write = _inSlotIndex;
        var enumType = inSlot.EnumType;
        if (enumType == null && collection is int[] intArray)
        {
            for (var k = 0; k < intArray.Length; k++)
                args[write++] = intArray[k];
        }
        else if (enumType == null && collection is List<int> intList)
        {
            for (var k = 0; k < intList.Count; k++)
                args[write++] = intList[k];
        }
        else if (enumType == null && collection is string?[] strArray)
        {
            for (var k = 0; k < strArray.Length; k++)
                args[write++] = strArray[k];
        }
        else
        {
            foreach (var item in collection)
                args[write++] = QueryValues.Normalize(item, enumType);
        }

        for (var i = _inSlotIndex + 1; i < Slots.Length; i++)
        {
            var slot = Slots[i];
            var node = ExpressionPath.Navigate(wheres[slot.Where].Body, slot.Path);
            args[write++] = slot.Prepare(ExpressionEvaluator.Evaluate(node), connection);
        }
        return (execSql, args);
    }

    private InVariant GetInVariant(int count)
    {
        var variants = _inVariants!;
        var variant = Volatile.Read(ref variants[count]);
        if (variant != null)
            return variant;

        var inClause = count switch
        {
            0 => " in ()",
            1 => " in (?)",
            2 => " in (?, ?)",
            3 => " in (?, ?, ?)",
            4 => " in (?, ?, ?, ?)",
            5 => " in (?, ?, ?, ?, ?)",
            6 => " in (?, ?, ?, ?, ?, ?)",
            7 => " in (?, ?, ?, ?, ?, ?, ?)",
            _ => " in (?, ?, ?, ?, ?, ?, ?, ?)",
        };
        var baseSql = string.Concat(Sql.AsSpan(0, _inStart), inClause, Sql.AsSpan(_inStart + _inLength));
        var created = new InVariant(baseSql);
        return Interlocked.CompareExchange(ref variants[count], created, null) ?? created;
    }

    private sealed class InVariant(string baseSql)
    {
        public string BaseSql { get; } = baseSql;
        public SqlWithSuffix? Last;
    }

    private sealed record SqlWithSuffix(int? Limit, int? Offset, string Sql);
}

/// <summary>
/// Per-call-site cache of translated queries, emitted by the NkkinSqlite source generator's interceptors.
/// </summary>
/// <remarks>
/// A query written inline at one call site always has the same shape, so its translation can be cached in a static
/// field next to the call. Not intended to be used directly.
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class SQLiteQuerySite
{
    private readonly QueryTemplate?[] _templates = new QueryTemplate?[4];

    internal QueryTemplate? Get(int kind, TableMapping mapping)
    {
        var template = Volatile.Read(ref _templates[kind]);
        return template != null && ReferenceEquals(template.Mapping, mapping) ? template : null;
    }

    internal void Set(int kind, QueryTemplate template)
    {
        if (template.Reusable)
            Volatile.Write(ref _templates[kind], template);
    }
}

/// <summary>Navigation between structurally equal expression trees.</summary>
internal static class ExpressionPath
{
    /// <summary>Child of a node by index: Binary (Left, Right), Unary (Operand), Member (Expression),
    /// MethodCall (Object, Arguments…), Conditional (Test, IfTrue, IfFalse).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Expression Child(Expression node, int index) => node switch
    {
        BinaryExpression b => index == 0 ? b.Left : b.Right,
        UnaryExpression u => u.Operand,
        MemberExpression m => m.Expression!,
        MethodCallExpression c => index == 0 ? c.Object! : c.Arguments[index - 1],
        ConditionalExpression c => index switch { 0 => c.Test, 1 => c.IfTrue, _ => c.IfFalse },
        _ => throw new InvalidOperationException("Query shape changed."),
    };

    public static Expression Navigate(Expression root, int[] path)
    {
        var node = root;
        foreach (var step in path)
            node = Child(node, step);
        return node;
    }

    /// <summary>Finds the path from <paramref name="root"/> to <paramref name="target"/> (by reference).</summary>
    public static int[]? Find(Expression root, Expression target)
    {
        var steps = new List<int>();
        return Search(root, target, steps) ? [.. steps] : null;

        static bool Search(Expression node, Expression target, List<int> steps)
        {
            if (ReferenceEquals(node, target))
                return true;
            var count = node switch
            {
                BinaryExpression => 2,
                UnaryExpression => 1,
                MemberExpression m => m.Expression != null ? 1 : 0,
                MethodCallExpression c => 1 + c.Arguments.Count,
                ConditionalExpression => 3,
                _ => 0,
            };
            for (var i = 0; i < count; i++)
            {
                if (node is MethodCallExpression { Object: null } && i == 0)
                    continue;
                steps.Add(i);
                if (Search(Child(node, i), target, steps))
                    return true;
                steps.RemoveAt(steps.Count - 1);
            }
            return false;
        }
    }

    /// <summary>array → ReadOnlySpan/Span conversions introduced by C# 14 overload resolution.</summary>
    public static Expression UnwrapSpan(Expression expr)
    {
        while (true)
        {
            switch (expr)
            {
                case MethodCallExpression { Method.Name: "op_Implicit", Arguments.Count: 1 } implicitCall:
                    expr = implicitCall.Arguments[0];
                    continue;
                case MethodCallExpression { Method.Name: "AsSpan" or "AsReadOnlySpan", Object: null, Arguments.Count: 1 } asSpan
                    when IsSpan(asSpan.Type):
                    expr = asSpan.Arguments[0];
                    continue;
                case UnaryExpression { NodeType: ExpressionType.Convert } convert when IsSpan(convert.Type):
                    expr = convert.Operand;
                    continue;
                case NewExpression newSpan when IsSpan(newSpan.Type) && newSpan.Arguments.Count == 1:
                    expr = newSpan.Arguments[0];
                    continue;
                default:
                    return expr;
            }
        }

        static bool IsSpan(Type t) => t.IsGenericType &&
            (t.GetGenericTypeDefinition() == typeof(ReadOnlySpan<>) || t.GetGenericTypeDefinition() == typeof(Span<>));
    }

    public static IEnumerable UnwrapCollection(object? value) =>
        value as IEnumerable ?? throw new NotSupportedException("Contains requires a collection value.");

    /// <summary>Element type of a collection expression, or null when it cannot be determined statically.</summary>
    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Collection types referenced in Contains expressions preserve their IEnumerable<T> interface.")]
    public static Type? ElementType(Type collection)
    {
        if (collection.IsArray)
            return collection.GetElementType();
        if (collection.IsGenericType &&
            (collection.GetGenericTypeDefinition() == typeof(ReadOnlySpan<>) || collection.GetGenericTypeDefinition() == typeof(Span<>)))
            return collection.GetGenericArguments()[0];
        if (collection.IsGenericType && collection.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            return collection.GetGenericArguments()[0];
        foreach (var i in collection.GetInterfaces())
        {
            if (i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))
                return i.GetGenericArguments()[0];
        }
        return null;
    }
}

/// <summary>Evaluates value (row-independent) sub-expressions without compiling them when possible.</summary>
internal static class ExpressionEvaluator
{
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Falls back to the expression interpreter.")]
    public static object? Evaluate(Expression expr)
    {
        switch (expr)
        {
            case ConstantExpression constant:
                return constant.Value;
            case MemberExpression member:
                {
                    // Captured variables: closure field reads, no compilation.
                    var target = member.Expression == null ? null : Evaluate(member.Expression);
                    if (member.Expression != null && target == null)
                        throw new NullReferenceException($"'{member.Expression}' is null in a query expression.");
                    return member.Member switch
                    {
                        FieldInfo field => field.GetValue(target),
                        PropertyInfo property => property.GetValue(target),
                        _ => Compile(expr),
                    };
                }
            case UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } convert
                when !convert.Type.IsByRefLike:
                {
                    var value = Evaluate(convert.Operand);
                    if (value == null || convert.Type.IsInstanceOfType(value))
                        return value;
                    var target = Nullable.GetUnderlyingType(convert.Type) ?? convert.Type;
                    if (target.IsEnum)
                        return Enum.ToObject(target, value);
                    if (value is IConvertible && typeof(IConvertible).IsAssignableFrom(target))
                        return Convert.ChangeType(value, target, CultureInfo.InvariantCulture);
                    return Compile(expr);
                }
            default:
                // Collections passed through C# 14 span conversions are evaluated as the underlying collection.
                var unwrapped = ExpressionPath.UnwrapSpan(expr);
                return ReferenceEquals(unwrapped, expr) ? Compile(expr) : Evaluate(unwrapped);
        }

        static object? Compile(Expression e) =>
            Expression.Lambda<Func<object?>>(Expression.Convert(e, typeof(object))).Compile(preferInterpretation: true)();
    }
}

/// <summary>Value conversions shared by translated and compiled queries.</summary>
internal static class QueryValues
{
    public static object? Normalize(object? value, Type? enumType)
    {
        if (value == null)
            return null;
        if (enumType != null && !value.GetType().IsEnum)
            return Enum.ToObject(enumType, value);
        return value is char c ? c.ToString() : value;
    }

    public static string EscapeLike(string value) =>
        value.AsSpan().IndexOfAny('\\', '%', '_') < 0
            ? value
            : value.Replace(@"\", @"\\", StringComparison.Ordinal)
                   .Replace("%", @"\%", StringComparison.Ordinal)
                   .Replace("_", @"\_", StringComparison.Ordinal);

    /// <summary>Whether elements of <paramref name="elementType"/> can be passed through <c>json_each</c>.</summary>
    public static bool IsJsonListElement(Type? elementType)
    {
        if (elementType == null)
            return false;
        var t = Nullable.GetUnderlyingType(elementType) ?? elementType;
        return t.IsEnum || t.IsPrimitive || t == typeof(string) || t == typeof(decimal) || t == typeof(DateTime) ||
               t == typeof(DateTimeOffset) || t == typeof(TimeSpan) || t == typeof(Guid);
    }

    /// <summary>
    /// Serializes a collection as a JSON array holding each element's stored representation, matching what binding
    /// the element as a parameter would store (dates as ticks or text, enums as numbers or names, …).
    /// </summary>
    public static string ToJsonArray(IEnumerable values, Type? enumType, SQLiteConnection connection)
    {
        var sb = new StringBuilder(64);
        sb.Append('[');
        if (enumType == null)
        {
            // Typed fast paths: no boxing (the non-generic array enumerator also boxes through a slow accessor).
            switch (values)
            {
                case int[] intArray:
                    foreach (var v in intArray)
                        sb.Append(v).Append(',');
                    return Close(sb);
                case long[] longArray:
                    foreach (var v in longArray)
                        sb.Append(v).Append(',');
                    return Close(sb);
                case IEnumerable<int> ints:
                    foreach (var v in ints)
                        sb.Append(v).Append(',');
                    return Close(sb);
                case IEnumerable<long> longs:
                    foreach (var v in longs)
                        sb.Append(v).Append(',');
                    return Close(sb);
                case IEnumerable<string?> strings:
                    foreach (var v in strings)
                    {
                        if (v == null)
                            sb.Append("null");
                        else
                            AppendString(sb, v);
                        sb.Append(',');
                    }
                    return Close(sb);
                case IEnumerable<Guid> guids:
                    foreach (var v in guids)
                        sb.Append('"').Append(v.ToString()).Append("\",");
                    return Close(sb);
            }
        }
        var first = true;
        foreach (var raw in values)
        {
            if (!first)
                sb.Append(',');
            first = false;
            AppendJson(sb, Normalize(raw, enumType), connection);
        }
        return sb.Append(']').ToString();

        static string Close(StringBuilder sb)
        {
            if (sb.Length > 1)
                sb.Length--; // trailing comma
            return sb.Append(']').ToString();
        }
    }

    private static void AppendJson(StringBuilder sb, object? value, SQLiteConnection connection)
    {
        var inv = CultureInfo.InvariantCulture;
        switch (value)
        {
            case null: sb.Append("null"); break;
            case string s: AppendString(sb, s); break;
            case bool b: sb.Append(b ? '1' : '0'); break;
            case int i: sb.Append(i); break;
            case long l: sb.Append(l); break;
            case short s: sb.Append(s); break;
            case byte b: sb.Append(b); break;
            case sbyte b: sb.Append(b); break;
            case ushort s: sb.Append(s); break;
            case uint u: sb.Append(u); break;
            case ulong u: sb.Append(unchecked((long)u)); break;
            case double d: AppendReal(sb, d); break;
            case float f: AppendReal(sb, f); break;
            case decimal m: AppendReal(sb, (double)m); break;
            case DateTime dt:
                if (connection.StoreDateTimeAsTicks)
                    sb.Append(dt.Ticks);
                else
                    AppendString(sb, dt.ToString(connection.DateTimeStringFormat, inv));
                break;
            case TimeSpan ts:
                if (connection.StoreTimeSpanAsTicks)
                    sb.Append(ts.Ticks);
                else
                    AppendString(sb, ts.ToString());
                break;
            case DateTimeOffset dto: sb.Append(dto.UtcTicks); break;
            case Guid g: sb.Append('"').Append(g.ToString()).Append('"'); break;
            default:
                var type = value.GetType();
                if (type.IsEnum)
                {
                    var info = SQLiteCommand.GetEnumInfo(type);
                    var number = Convert.ToInt32(value, inv);
                    if (info.StoreAsText)
                        AppendString(sb, info.EnumValues[number]);
                    else
                        sb.Append(number);
                    break;
                }
                throw new NotSupportedException($"Values of type {type} cannot be used in a Contains list.");
        }

        static void AppendReal(StringBuilder sb, double d)
        {
            if (double.IsFinite(d))
                sb.Append(d.ToString("R", CultureInfo.InvariantCulture));
            else
                sb.Append(double.IsNaN(d) ? "null" : d > 0 ? "9e999" : "-9e999"); // ±Infinity, as SQLite's JSON does
        }
    }

    private static void AppendString(StringBuilder sb, string s)
    {
        sb.Append('"');
        foreach (var c in s)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < 0x20)
                        sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    else
                        sb.Append(c);
                    break;
            }
        }
        sb.Append('"');
    }
}

/// <summary>
/// Caches translated queries per table mapping, keyed by the <em>structure</em> of the query (node types, members,
/// methods and value positions, never the values), so a query built repeatedly from the same code is translated once
/// even without the source generator.
/// </summary>
internal sealed class QueryTemplateCache
{
    private const int MaxEntries = 512;

    private readonly ConcurrentDictionary<ShapeKey, QueryTemplate> _templates = new(ShapeKeyComparer.Instance);

    [ThreadStatic]
    private static ShapeKey? t_probe;

    public QueryTemplate? Get(int kind, List<LambdaExpression> wheres, List<(string Column, bool Descending)> orderBy, out ShapeKey? key)
    {
        var probe = t_probe ??= new ShapeKey();
        if (!probe.Build(kind, wheres, orderBy))
        {
            key = null; // contains nodes the shape walker does not model: always translate
            return null;
        }
        if (_templates.TryGetValue(probe, out var template))
        {
            key = null;
            return template;
        }
        key = probe.Freeze();
        return null;
    }

    public void Add(ShapeKey key, QueryTemplate template)
    {
        if (!template.Reusable)
            return;
        if (_templates.Count >= MaxEntries)
            _templates.Clear(); // a pathological number of distinct shapes: start over rather than grow unbounded
        _templates.TryAdd(key, template);
    }

    /// <summary>A flattened description of a query's shape.</summary>
    internal sealed class ShapeKey
    {
        private const int ValueNode = -1;
        private const int NullConstant = -2;
        private const int RowParameter = -3;
        private const int OrderMarker = -4;

        private Token[] _tokens = new Token[32];
        private int _count;
        private int _hash;
        private ParameterExpression? _row;

        public int Hash => _hash;

        public ReadOnlySpan<Token> Tokens => _tokens.AsSpan(0, _count);

        public bool Build(int kind, List<LambdaExpression> wheres, List<(string Column, bool Descending)> orderBy)
        {
            _count = 0;
            Add(kind, null);
            foreach (var lambda in wheres)
            {
                _row = lambda.Parameters[0];
                if (Walk(lambda.Body) == WalkResult.Unsupported)
                {
                    _row = null;
                    return false;
                }
            }
            _row = null;
            foreach (var (column, descending) in orderBy)
                Add(descending ? OrderMarker - 1 : OrderMarker, column);

            var hash = new HashCode();
            foreach (ref readonly var token in Tokens)
            {
                hash.Add(token.Code);
                hash.Add(token.Ref);
            }
            _hash = hash.ToHashCode();
            return true;
        }

        public ShapeKey Freeze() => new() { _tokens = Tokens.ToArray(), _count = _count, _hash = _hash };

        private enum WalkResult { Value, Row, Unsupported }

        private WalkResult Walk(Expression node)
        {
            var start = _count;
            WalkResult result;
            switch (node)
            {
                case ParameterExpression p:
                    if (p != _row)
                    {
                        result = WalkResult.Value;
                        break;
                    }
                    Add(RowParameter, null);
                    return WalkResult.Row;

                case ConstantExpression:
                    result = WalkResult.Value;
                    break;

                case MemberExpression m:
                    result = m.Expression == null ? WalkResult.Value : Walk(m.Expression);
                    if (result == WalkResult.Row)
                        Add((int)node.NodeType, m.Member);
                    break;

                case UnaryExpression u:
                    result = Walk(u.Operand);
                    if (result == WalkResult.Row)
                    {
                        Add((int)node.NodeType, u.Type);
                        if (u.Method != null)
                            Add(0, u.Method);
                    }
                    break;

                case BinaryExpression b:
                    result = Combine(Walk(b.Left), Walk(b.Right));
                    if (result == WalkResult.Row)
                    {
                        Add((int)node.NodeType, b.Method);
                        // A value operand compared for (in)equality translates differently when it is a null
                        // constant or of a nullable type; record both so templates never mix such shapes.
                        Add(Marker(b.Left), b.Left.Type);
                        Add(Marker(b.Right), b.Right.Type);
                    }
                    break;

                case MethodCallExpression c:
                    result = c.Object == null ? WalkResult.Value : Walk(c.Object);
                    foreach (var argument in c.Arguments)
                    {
                        result = Combine(result, Walk(argument));
                        if (result == WalkResult.Unsupported)
                            break;
                    }
                    if (result == WalkResult.Row)
                    {
                        Add((int)node.NodeType, c.Method);
                        Add(c.Object == null ? 0 : 1, null);
                        foreach (var argument in c.Arguments)
                            Add(Marker(argument), argument.Type);
                    }
                    break;

                case ConditionalExpression c:
                    result = Combine(Combine(Walk(c.Test), Walk(c.IfTrue)), Walk(c.IfFalse));
                    if (result == WalkResult.Row)
                        Add((int)node.NodeType, c.Type);
                    break;

                case LambdaExpression or NewExpression or NewArrayExpression or InvocationExpression or
                     TypeBinaryExpression or IndexExpression or ListInitExpression or MemberInitExpression:
                    // Value-producing nodes the translator never treats as row-dependent: only check for row use.
                    result = RowFinder.References(node, _row!) ? WalkResult.Unsupported : WalkResult.Value;
                    break;

                default:
                    result = WalkResult.Unsupported;
                    break;
            }

            if (result == WalkResult.Value)
            {
                // A value subtree is summarized by its type alone: its contents become a parameter.
                _count = start;
                Add(ValueNode, node.Type);
            }
            return result;
        }

        // Must agree with the translator's decisions (QueryTranslator.IsNullConstant / IsNonNullConstant).
        private static int Marker(Expression e) =>
            QueryTranslator.IsNullConstant(e) ? NullConstant :
            QueryTranslator.IsNonNullConstant(e) ? ValueNode - 10 :
            0;

        private static WalkResult Combine(WalkResult a, WalkResult b) =>
            a == WalkResult.Unsupported || b == WalkResult.Unsupported ? WalkResult.Unsupported :
            a == WalkResult.Row || b == WalkResult.Row ? WalkResult.Row : WalkResult.Value;

        private void Add(int code, object? reference)
        {
            if (_count == _tokens.Length)
                Array.Resize(ref _tokens, _tokens.Length * 2);
            _tokens[_count++] = new Token(code, reference);
        }
    }

    internal readonly record struct Token(int Code, object? Ref);

    private sealed class ShapeKeyComparer : IEqualityComparer<ShapeKey>
    {
        public static readonly ShapeKeyComparer Instance = new();

        public bool Equals(ShapeKey? x, ShapeKey? y)
        {
            if (ReferenceEquals(x, y))
                return true;
            if (x == null || y == null || x.Hash != y.Hash)
                return false;
            var a = x.Tokens;
            var b = y.Tokens;
            if (a.Length != b.Length)
                return false;
            for (var i = 0; i < a.Length; i++)
            {
                if (a[i].Code != b[i].Code || !Equals(a[i].Ref, b[i].Ref))
                    return false;
            }
            return true;
        }

        public int GetHashCode(ShapeKey obj) => obj.Hash;
    }

    /// <summary>Checks whether a subtree references a parameter.</summary>
    private sealed class RowFinder(ParameterExpression row) : ExpressionVisitor
    {
        private bool _found;

        public static bool References(Expression node, ParameterExpression row)
        {
            var finder = new RowFinder(row);
            finder.Visit(node);
            return finder._found;
        }

        public override Expression? Visit(Expression? node) => _found ? node : base.Visit(node);

        protected override Expression VisitParameter(ParameterExpression node)
        {
            if (node == row)
                _found = true;
            return node;
        }
    }
}
