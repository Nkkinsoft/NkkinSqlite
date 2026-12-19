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
using System.Linq.Expressions;
using System.Text;

namespace NkkinSqlite;

/// <summary>The statement a LINQ query is translated to.</summary>
internal enum QueryKind
{
    Select = 0,
    Count = 1,
    Exists = 2,
    Delete = 3,
}

/// <summary>
/// Translates LINQ predicates to parameterized SQL whose text depends only on the <em>shape</em> of the query.
/// </summary>
/// <remarks>
/// Every row-independent sub-expression (constants, captured variables, method results, compiled-query arguments)
/// becomes a <c>?</c> parameter described by a <see cref="QuerySlot"/>; nothing value-dependent is written into the
/// SQL, so one translation serves every execution. Null-sensitive equality uses SQLite's <c>IS</c> operator (index
/// friendly, and true for NULL = NULL like C#), collections are bound as one JSON array read by <c>json_each</c>, and
/// LIKE patterns are escaped at bind time.
/// </remarks>
internal static class QueryTranslator
{
    public static QueryTemplate Translate(
        TableMapping mapping,
        QueryKind kind,
        IReadOnlyList<LambdaExpression> wheres,
        IReadOnlyList<(string Column, bool Descending)> orderBy,
        bool computePaths = true)
    {
        var sb = new StringBuilder(96);
        var state = new State();
        var table = Quote(mapping.TableName);

        sb.Append(kind switch
        {
            QueryKind.Select => "select * from ",
            QueryKind.Count => "select count(*) from ",
            QueryKind.Exists => "select exists(select 1 from ",
            _ => "delete from ",
        });
        sb.Append(table);

        if (wheres.Count > 0)
        {
            sb.Append(" where ");
            for (var i = 0; i < wheres.Count; i++)
            {
                if (i > 0)
                    sb.Append(" and ");
                var lambda = wheres[i];
                var rowNodes = RowFinder.Collect(lambda.Body, lambda.Parameters[0]);
                new Translator(mapping, lambda.Parameters[0], rowNodes, sb, state, i).Translate(lambda.Body);
            }
        }

        if (kind == QueryKind.Exists)
        {
            sb.Append(')');
        }
        else if (kind == QueryKind.Select && orderBy.Count > 0)
        {
            sb.Append(" order by ");
            for (var i = 0; i < orderBy.Count; i++)
            {
                if (i > 0)
                    sb.Append(", ");
                var name = mapping.FindColumnWithPropertyName(orderBy[i].Column)?.Name ?? orderBy[i].Column;
                sb.Append(Quote(name));
                if (orderBy[i].Descending)
                    sb.Append(" desc");
            }
        }

        if (computePaths)
        {
            foreach (var slot in state.Slots)
            {
                slot.Path = ExpressionPath.Find(wheres[slot.Where].Body, slot.Node)
                    ?? throw new InvalidOperationException("Could not locate a query parameter in its expression.");
            }
        }

        return new QueryTemplate(mapping, sb.ToString(), [.. state.Slots], state.Reusable, kind == QueryKind.Select,
            state.JsonInSlot, state.JsonInStart, state.JsonInLength);
    }

    private static string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    private static Expression StripConvert(Expression e)
    {
        while (e is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } u)
            e = u.Operand;
        return e;
    }

    /// <summary>A null literal (possibly converted), e.g. <c>x.Name == null</c>.</summary>
    internal static bool IsNullConstant(Expression e) => StripConvert(e) is ConstantExpression { Value: null };

    /// <summary>A non-null literal (possibly converted), e.g. <c>x.Maybe == 5</c>.</summary>
    internal static bool IsNonNullConstant(Expression e) => StripConvert(e) is ConstantExpression { Value: not null };

    private sealed class State
    {
        public readonly List<QuerySlot> Slots = [];
        public bool Reusable = true;
        public int JsonInSlot = -1;
        public int JsonInStart;
        public int JsonInLength;
        public int JsonInCount;
    }

    private readonly struct Translator(
        TableMapping mapping, ParameterExpression row, HashSet<Expression> rowNodes, StringBuilder sb, State state, int whereIndex)
    {
        public void Translate(Expression expr)
        {
            // Anything that does not read the row is a parameter.
            if (!DependsOnRow(expr))
            {
                AppendValue(expr, enumType: null);
                return;
            }

            switch (expr)
            {
                case BinaryExpression binary:
                    TranslateBinary(binary);
                    break;
                case UnaryExpression { NodeType: ExpressionType.Not } not:
                    sb.Append("not (");
                    Translate(not.Operand);
                    sb.Append(')');
                    break;
                case UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked or ExpressionType.Quote } convert:
                    Translate(convert.Operand);
                    break;
                case UnaryExpression { NodeType: ExpressionType.Negate } negate:
                    sb.Append("-(");
                    Translate(negate.Operand);
                    sb.Append(')');
                    break;
                case MemberExpression member:
                    TranslateMember(member);
                    break;
                case MethodCallExpression call:
                    TranslateCall(call);
                    break;
                case ConditionalExpression conditional:
                    sb.Append("(case when ");
                    Translate(conditional.Test);
                    sb.Append(" then ");
                    Translate(conditional.IfTrue);
                    sb.Append(" else ");
                    Translate(conditional.IfFalse);
                    sb.Append(" end)");
                    break;
                default:
                    throw new NotSupportedException($"Expression type {expr.NodeType} is not supported in queries.");
            }
        }

        private void TranslateBinary(BinaryExpression expr)
        {
            if (expr.NodeType == ExpressionType.Coalesce)
            {
                sb.Append("coalesce(");
                Translate(expr.Left);
                sb.Append(", ");
                Translate(expr.Right);
                sb.Append(')');
                return;
            }

            var op = expr.NodeType switch
            {
                ExpressionType.Equal => "=",
                ExpressionType.NotEqual => "!=",
                ExpressionType.GreaterThan => ">",
                ExpressionType.GreaterThanOrEqual => ">=",
                ExpressionType.LessThan => "<",
                ExpressionType.LessThanOrEqual => "<=",
                ExpressionType.AndAlso => "and",
                ExpressionType.OrElse => "or",
                ExpressionType.And => "&",
                ExpressionType.Or => "|",
                ExpressionType.Add => expr.Type == typeof(string) ? "||" : "+",
                ExpressionType.Subtract => "-",
                ExpressionType.Multiply => "*",
                ExpressionType.Divide => "/",
                ExpressionType.Modulo => "%",
                _ => throw new NotSupportedException($"Binary operator {expr.NodeType} is not supported in queries."),
            };

            var leftIsValue = !DependsOnRow(expr.Left);
            var rightIsValue = !DependsOnRow(expr.Right);

            // C# lowers enum comparisons to their underlying integer; recover the enum so that enums stored as text
            // are bound with their name.
            var enumType = EnumColumnType(expr.Left) ?? EnumColumnType(expr.Right);

            if (expr.NodeType is ExpressionType.Equal or ExpressionType.NotEqual && leftIsValue != rightIsValue)
            {
                var (column, value) = leftIsValue ? (expr.Right, expr.Left) : (expr.Left, expr.Right);
                var equal = expr.NodeType == ExpressionType.Equal;

                if (IsNullConstant(value))
                {
                    sb.Append('(');
                    Translate(column);
                    sb.Append(equal ? " is null)" : " is not null)");
                    return;
                }

                if (!IsNonNullConstant(value) && CanBeNull(value.Type))
                {
                    // The value may be null at run time: IS / IS NOT give C# semantics for both cases with one SQL text
                    // (and SQLite uses indexes for IS exactly as for =).
                    sb.Append('(');
                    Translate(column);
                    sb.Append(equal ? " is " : " is not ");
                    AppendValue(value, enumType);
                    if (!equal)
                    {
                        sb.Append(" and ");
                        Translate(column);
                        sb.Append(" is not null"); // x != v excludes NULL rows when v is not null, as SQL "!=" does
                    }
                    sb.Append(')');
                    return;
                }
            }

            sb.Append('(');
            if (leftIsValue)
                AppendValue(expr.Left, enumType);
            else
                Translate(expr.Left);
            sb.Append(' ').Append(op).Append(' ');
            if (rightIsValue)
                AppendValue(expr.Right, enumType);
            else
                Translate(expr.Right);
            sb.Append(')');
        }

        private static bool CanBeNull(Type t) => !t.IsValueType || Nullable.GetUnderlyingType(t) != null;

        private Type? EnumColumnType(Expression expr)
        {
            expr = StripConvert(expr);
            if (expr is MemberExpression m && IsRowMember(m))
            {
                var t = Nullable.GetUnderlyingType(m.Type) ?? m.Type;
                return t.IsEnum ? t : null;
            }
            return null;
        }

        private void TranslateMember(MemberExpression expr)
        {
            if (IsRowMember(expr))
            {
                var column = mapping.FindColumnWithPropertyName(expr.Member.Name)
                    ?? throw new NotSupportedException($"Member '{expr.Member.Name}' is not a mapped column of {mapping.TableName}.");
                sb.Append(Quote(column.Name));
                return;
            }

            if (expr.Expression != null && expr.Member.Name == nameof(string.Length) && expr.Expression.Type == typeof(string))
            {
                Function("length", expr.Expression);
                return;
            }

            if (expr.Member.Name is "HasValue" or "Value" && expr.Expression != null && Nullable.GetUnderlyingType(expr.Expression.Type) != null)
            {
                if (expr.Member.Name == "Value")
                {
                    Translate(expr.Expression);
                }
                else
                {
                    sb.Append('(');
                    Translate(expr.Expression);
                    sb.Append(" is not null)");
                }
                return;
            }

            throw new NotSupportedException($"Member access '{expr}' is not supported in queries.");
        }

        private void TranslateCall(MethodCallExpression call)
        {
            var method = call.Method;

            if (method.DeclaringType == typeof(string))
            {
                switch (method.Name)
                {
                    case nameof(string.Contains) when call.Object != null && call.Arguments.Count >= 1:
                        TranslateLike(call.Object, call.Arguments[0], prefix: true, suffix: true);
                        return;
                    case nameof(string.StartsWith) when call.Object != null && call.Arguments.Count >= 1:
                        TranslateLike(call.Object, call.Arguments[0], prefix: false, suffix: true);
                        return;
                    case nameof(string.EndsWith) when call.Object != null && call.Arguments.Count >= 1:
                        TranslateLike(call.Object, call.Arguments[0], prefix: true, suffix: false);
                        return;
                    case nameof(string.Equals) when call.Object != null && call.Arguments.Count >= 1:
                        sb.Append('(');
                        Translate(call.Object);
                        sb.Append(" = ");
                        Translate(call.Arguments[0]);
                        sb.Append(')');
                        return;
                    case nameof(string.ToLower) or nameof(string.ToLowerInvariant) when call.Object != null:
                        Function("lower", call.Object);
                        return;
                    case nameof(string.ToUpper) or nameof(string.ToUpperInvariant) when call.Object != null:
                        Function("upper", call.Object);
                        return;
                    case nameof(string.Trim) when call.Object != null && call.Arguments.Count == 0:
                        Function("trim", call.Object);
                        return;
                    case nameof(string.TrimStart) when call.Object != null && call.Arguments.Count == 0:
                        Function("ltrim", call.Object);
                        return;
                    case nameof(string.TrimEnd) when call.Object != null && call.Arguments.Count == 0:
                        Function("rtrim", call.Object);
                        return;
                    case nameof(string.IsNullOrEmpty) when call.Object == null:
                        sb.Append('(');
                        Translate(call.Arguments[0]);
                        sb.Append(" is null or ");
                        Translate(call.Arguments[0]);
                        sb.Append(" = '')");
                        return;
                    case nameof(string.IsNullOrWhiteSpace) when call.Object == null:
                        sb.Append('(');
                        Translate(call.Arguments[0]);
                        sb.Append(" is null or trim(");
                        Translate(call.Arguments[0]);
                        sb.Append(") = '')");
                        return;
                }
            }

            if (method.Name == "Contains")
            {
                // Enumerable.Contains(source, item), MemoryExtensions.Contains(span, item) (C# 14 binds array.Contains
                // to spans), or instance collection.Contains(item) on List<T>/HashSet<T>/ICollection<T>.
                // .NET 10 adds MemoryExtensions.Contains(span, value, IEqualityComparer? comparer = null), which C# 14
                // picks for element types that are not IEquatable<T> (enums): expression trees carry the null comparer.
                Expression? source = null;
                Expression? item = null;
                if (call.Object == null &&
                    (call.Arguments.Count == 2 || (call.Arguments.Count == 3 && IsNullConstant(call.Arguments[2]))))
                    (source, item) = (call.Arguments[0], call.Arguments[1]);
                else if (call.Object != null && call.Arguments.Count == 1 && call.Object.Type != typeof(string))
                    (source, item) = (call.Object, call.Arguments[0]);

                if (source != null && item != null && !DependsOnRow(source) && DependsOnRow(item))
                {
                    TranslateIn(source, item);
                    return;
                }
            }

            if (method.DeclaringType == typeof(Math) && call.Arguments.Count == 1 && method.Name == nameof(Math.Abs))
            {
                Function("abs", call.Arguments[0]);
                return;
            }

            throw new NotSupportedException($"Method '{method.DeclaringType?.Name}.{method.Name}' is not supported in queries.");
        }

        private void Function(string name, Expression argument)
        {
            sb.Append(name).Append('(');
            Translate(argument);
            sb.Append(')');
        }

        private void TranslateLike(Expression column, Expression pattern, bool prefix, bool suffix)
        {
            // LIKE keeps the existing case-insensitive (ASCII) behaviour; wildcards in the value are escaped so that
            // "_" and "%" match literally, as they do in string.Contains.
            sb.Append('(');
            Translate(column);
            sb.Append(" like ");
            if (prefix)
                sb.Append("'%' || ");
            if (!DependsOnRow(pattern))
            {
                AddSlot(pattern, null, SlotTransform.LikeEscape);
            }
            else
            {
                sb.Append("replace(replace(replace(");
                Translate(pattern);
                sb.Append(@", '\', '\\'), '%', '\%'), '_', '\_')");
            }
            if (suffix)
                sb.Append(" || '%'");
            sb.Append(@" escape '\')");
        }

        private void TranslateIn(Expression source, Expression item)
        {
            var enumType = EnumColumnType(item);
            var elementType = ExpressionPath.ElementType(ExpressionPath.UnwrapSpan(source).Type);

            sb.Append('(');
            Translate(item);
            if (QueryValues.IsJsonListElement(elementType))
            {
                // Keep json_each(?) in the canonical template SQL, and record its span so small ICollection values
                // (0..8 items) can execute with a cached IN (?, ...) statement without JSON serialization overhead.
                var slotIndex = state.Slots.Count;
                var inStart = sb.Length;
                sb.Append(" in (select value from json_each(");
                AddSlot(source, enumType, SlotTransform.JsonList);
                sb.Append(")))");
                var inLength = (sb.Length - 1) - inStart;
                if (state.JsonInCount == 0)
                {
                    state.JsonInSlot = slotIndex;
                    state.JsonInStart = inStart;
                    state.JsonInLength = inLength;
                }
                else
                {
                    state.JsonInSlot = -1;
                }
                state.JsonInCount++;
                return;
            }

            // Element types without a JSON form (byte[], custom types): one parameter per element.
            state.Reusable = false;
            var values = ExpressionPath.UnwrapCollection(ExpressionEvaluator.Evaluate(source));
            sb.Append(" in (");
            var first = true;
            foreach (var _ in values)
            {
                if (!first)
                    sb.Append(", ");
                first = false;
                sb.Append('?');
            }
            state.Slots.Add(new QuerySlot { Where = whereIndex, Node = source, EnumType = enumType, Transform = SlotTransform.ExpandedList });
            sb.Append("))");
        }

        private void AppendValue(Expression value, Type? enumType)
        {
            if (IsNullConstant(value))
            {
                sb.Append("null");
                return;
            }
            AddSlot(value, enumType, SlotTransform.None);
        }

        private void AddSlot(Expression node, Type? enumType, SlotTransform transform)
        {
            sb.Append('?');
            state.Slots.Add(new QuerySlot { Where = whereIndex, Node = node, EnumType = enumType, Transform = transform });
        }

        private bool IsRowMember(MemberExpression m)
        {
            var target = m.Expression;
            while (target is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.TypeAs } u)
                target = u.Operand;
            return target == row;
        }

        private bool DependsOnRow(Expression expr) => rowNodes.Contains(expr);
    }

    /// <summary>
    /// Single pass over a predicate that collects every node which (transitively) reads the row parameter, so the
    /// translator can classify any sub-expression in O(1) instead of re-walking it.
    /// </summary>
    private sealed class RowFinder : ExpressionVisitor
    {
        private readonly ParameterExpression _row;
        private readonly HashSet<Expression> _nodes = new(ReferenceEqualityComparer.Instance);
        private bool _found;

        private RowFinder(ParameterExpression row) => _row = row;

        public static HashSet<Expression> Collect(Expression body, ParameterExpression row)
        {
            var finder = new RowFinder(row);
            finder.Visit(body);
            return finder._nodes;
        }

        public override Expression? Visit(Expression? node)
        {
            if (node == null)
                return null;
            var outer = _found;
            _found = false;
            base.Visit(node);
            if (_found)
                _nodes.Add(node);
            _found |= outer;
            return node;
        }

        protected override Expression VisitParameter(ParameterExpression node)
        {
            if (node == _row)
                _found = true;
            return node;
        }

        protected override Expression VisitLambda<TDelegate>(Expression<TDelegate> node)
        {
            Visit(node.Body); // nested lambdas: only the body matters for row dependence
            return node;
        }
    }
}
