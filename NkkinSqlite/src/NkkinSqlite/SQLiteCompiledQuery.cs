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
using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using System.Runtime.CompilerServices;

namespace NkkinSqlite;

/// <summary>
/// Creates compiled LINQ queries: the query is translated to SQL once, and each execution only binds its arguments
/// and runs the cached prepared statement.
/// </summary>
/// <remarks>
/// <code>
/// static readonly SQLiteCompiledQuery&lt;int, Person?&gt; PersonById =
///     SQLiteCompiledQuery.Create((SQLiteConnection db, int id) =&gt; db.Table&lt;Person&gt;().Where(p =&gt; p.Id == id).FirstOrDefault());
///
/// var person = PersonById.Invoke(db, 42);              // or await PersonById.InvokeAsync(asyncDb, 42)
/// </code>
/// <para>
/// The body must be one fluent chain on <c>db.Table&lt;T&gt;()</c> made of <c>Where</c>, <c>OrderBy</c>,
/// <c>OrderByDescending</c>, <c>ThenBy</c>, <c>ThenByDescending</c>, <c>Take</c> and <c>Skip</c>, ending with
/// <c>ToList</c>, <c>First</c>, <c>FirstOrDefault</c>, <c>Single</c>, <c>SingleOrDefault</c>, <c>Count</c>,
/// <c>Any</c> or <c>Delete</c>. Arguments are bound with their real type (no boxing for common types). Compiled
/// queries are thread-safe and can be used with any connection.
/// </para>
/// </remarks>
public static class SQLiteCompiledQuery
{
    /// <summary>Compiles a query without arguments.</summary>
    public static SQLiteCompiledQuery<TResult> Create<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] TResult>(
        Expression<Func<SQLiteConnection, TResult>> query) =>
        new(new CompiledQueryCore<NoArg, NoArg, NoArg, TResult>(query));

    /// <summary>Compiles a query with one argument.</summary>
    public static SQLiteCompiledQuery<TArg, TResult> Create<TArg, [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] TResult>(
        Expression<Func<SQLiteConnection, TArg, TResult>> query) =>
        new(new CompiledQueryCore<TArg, NoArg, NoArg, TResult>(query));

    /// <summary>Compiles a query with two arguments.</summary>
    public static SQLiteCompiledQuery<TArg1, TArg2, TResult> Create<TArg1, TArg2, [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] TResult>(
        Expression<Func<SQLiteConnection, TArg1, TArg2, TResult>> query) =>
        new(new CompiledQueryCore<TArg1, TArg2, NoArg, TResult>(query));

    /// <summary>Compiles a query with three arguments.</summary>
    public static SQLiteCompiledQuery<TArg1, TArg2, TArg3, TResult> Create<TArg1, TArg2, TArg3, [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] TResult>(
        Expression<Func<SQLiteConnection, TArg1, TArg2, TArg3, TResult>> query) =>
        new(new CompiledQueryCore<TArg1, TArg2, TArg3, TResult>(query));
}

/// <summary>A compiled query without arguments; see <see cref="SQLiteCompiledQuery"/>.</summary>
public sealed class SQLiteCompiledQuery<TResult>
{
    private readonly CompiledQueryCore<NoArg, NoArg, NoArg, TResult> _core;

    internal SQLiteCompiledQuery(CompiledQueryCore<NoArg, NoArg, NoArg, TResult> core) => _core = core;

    /// <summary>Gets the SELECT/COUNT/DELETE statement this query runs (LIMIT/OFFSET excluded).</summary>
    public string Sql => _core.Sql;

    /// <summary>Runs the query.</summary>
    public TResult Invoke(SQLiteConnection connection) => _core.Run(connection, default, default, default);

    /// <summary>Runs the query on an async connection (on a pooled reader when the read pool is enabled).</summary>
    public ValueTask<TResult> InvokeAsync(SQLiteAsyncConnection connection, CancellationToken cancellationToken = default) =>
        _core.RunAsync(connection, default, default, default, cancellationToken);
}

/// <summary>A compiled query with one argument; see <see cref="SQLiteCompiledQuery"/>.</summary>
public sealed class SQLiteCompiledQuery<TArg, TResult>
{
    private readonly CompiledQueryCore<TArg, NoArg, NoArg, TResult> _core;

    internal SQLiteCompiledQuery(CompiledQueryCore<TArg, NoArg, NoArg, TResult> core) => _core = core;

    /// <inheritdoc cref="SQLiteCompiledQuery{TResult}.Sql"/>
    public string Sql => _core.Sql;

    /// <summary>Runs the query.</summary>
    public TResult Invoke(SQLiteConnection connection, TArg arg) => _core.Run(connection, arg, default, default);

    /// <summary>Runs the query on an async connection (on a pooled reader when the read pool is enabled).</summary>
    public ValueTask<TResult> InvokeAsync(SQLiteAsyncConnection connection, TArg arg, CancellationToken cancellationToken = default) =>
        _core.RunAsync(connection, arg, default, default, cancellationToken);
}

/// <summary>A compiled query with two arguments; see <see cref="SQLiteCompiledQuery"/>.</summary>
public sealed class SQLiteCompiledQuery<TArg1, TArg2, TResult>
{
    private readonly CompiledQueryCore<TArg1, TArg2, NoArg, TResult> _core;

    internal SQLiteCompiledQuery(CompiledQueryCore<TArg1, TArg2, NoArg, TResult> core) => _core = core;

    /// <inheritdoc cref="SQLiteCompiledQuery{TResult}.Sql"/>
    public string Sql => _core.Sql;

    /// <summary>Runs the query.</summary>
    public TResult Invoke(SQLiteConnection connection, TArg1 arg1, TArg2 arg2) => _core.Run(connection, arg1, arg2, default);

    /// <summary>Runs the query on an async connection (on a pooled reader when the read pool is enabled).</summary>
    public ValueTask<TResult> InvokeAsync(SQLiteAsyncConnection connection, TArg1 arg1, TArg2 arg2, CancellationToken cancellationToken = default) =>
        _core.RunAsync(connection, arg1, arg2, default, cancellationToken);
}

/// <summary>A compiled query with three arguments; see <see cref="SQLiteCompiledQuery"/>.</summary>
public sealed class SQLiteCompiledQuery<TArg1, TArg2, TArg3, TResult>
{
    private readonly CompiledQueryCore<TArg1, TArg2, TArg3, TResult> _core;

    internal SQLiteCompiledQuery(CompiledQueryCore<TArg1, TArg2, TArg3, TResult> core) => _core = core;

    /// <inheritdoc cref="SQLiteCompiledQuery{TResult}.Sql"/>
    public string Sql => _core.Sql;

    /// <summary>Runs the query.</summary>
    public TResult Invoke(SQLiteConnection connection, TArg1 arg1, TArg2 arg2, TArg3 arg3) => _core.Run(connection, arg1, arg2, arg3);

    /// <summary>Runs the query on an async connection (on a pooled reader when the read pool is enabled).</summary>
    public ValueTask<TResult> InvokeAsync(SQLiteAsyncConnection connection, TArg1 arg1, TArg2 arg2, TArg3 arg3, CancellationToken cancellationToken = default) =>
        _core.RunAsync(connection, arg1, arg2, arg3, cancellationToken);
}

/// <summary>Placeholder for unused argument positions.</summary>
internal readonly struct NoArg;

internal sealed class CompiledQueryCore<TA, TB, TC, TResult>
{
    private enum Terminal { ToList, First, FirstOrDefault, Single, SingleOrDefault, Count, Any, Delete }

    private readonly Type _entityType;
    private readonly Terminal _terminal;
    private readonly QueryKind _kind;
    private readonly List<LambdaExpression> _wheres = [];
    private readonly List<(string Column, bool Descending)> _orderBy = [];
    private readonly IntValue? _take;
    private readonly IntValue? _skip;
    private readonly ParameterExpression _db;
    private readonly ParameterExpression[] _args;
    private SlotBinder[]? _binders;
    private QueryTemplate? _template;
    private string? _staticSql;

    [UnconditionalSuppressMessage("Trimming", "IL2077", Justification = "The entity type is TableQuery<T>'s T, written in the query expression, so the trimmer keeps the members its mapping needs.")]
    public CompiledQueryCore(LambdaExpression query)
    {
        ArgumentNullException.ThrowIfNull(query);
        _db = query.Parameters[0];
        _args = [.. query.Parameters.Skip(1)];

        var body = query.Body;
        while (body is UnaryExpression { NodeType: ExpressionType.Convert } convert)
            body = convert.Operand;
        if (body is not MethodCallExpression terminal || !IsTableQueryMethod(terminal.Method))
            throw Unsupported("the body must end with a TableQuery<T> operator such as First() or ToList()");

        (_terminal, _kind) = terminal.Method.Name switch
        {
            nameof(TableQuery<object>.ToList) => (Terminal.ToList, QueryKind.Select),
            nameof(TableQuery<object>.First) => (Terminal.First, QueryKind.Select),
            nameof(TableQuery<object>.FirstOrDefault) => (Terminal.FirstOrDefault, QueryKind.Select),
            nameof(TableQuery<object>.Single) => (Terminal.Single, QueryKind.Select),
            nameof(TableQuery<object>.SingleOrDefault) => (Terminal.SingleOrDefault, QueryKind.Select),
            nameof(TableQuery<object>.Count) => (Terminal.Count, QueryKind.Count),
            nameof(TableQuery<object>.Any) => (Terminal.Any, QueryKind.Exists),
            nameof(TableQuery<object>.Delete) => (Terminal.Delete, QueryKind.Delete),
            _ => throw Unsupported($"'{terminal.Method.Name}' cannot end a compiled query"),
        };
        if (terminal.Arguments.Count == 1)
            _wheres.Add(Lambda(terminal.Arguments[0])); // Any(predicate) / Delete(predicate)

        _entityType = terminal.Method.DeclaringType!.GetGenericArguments()[0];

        // Walk the chain backwards to db.Table<T>().
        var node = terminal.Object;
        while (true)
        {
            if (node is MethodCallExpression { Method.Name: nameof(SQLiteConnection.Table) } root &&
                root.Method.DeclaringType == typeof(SQLiteConnection) && root.Arguments.Count == 0)
            {
                if (root.Object != _db)
                    throw Unsupported("the chain must start with Table<T>() on the connection parameter");
                break;
            }
            if (node is not MethodCallExpression call || !IsTableQueryMethod(call.Method))
                throw Unsupported($"'{node}' is not a supported query operator");

            switch (call.Method.Name)
            {
                case "Where":
                    _wheres.Insert(0, Lambda(call.Arguments[0]));
                    break;
                case "OrderBy" or "ThenBy":
                    _orderBy.Insert(0, (MemberName(Lambda(call.Arguments[0])), false));
                    break;
                case "OrderByDescending" or "ThenByDescending":
                    _orderBy.Insert(0, (MemberName(Lambda(call.Arguments[0])), true));
                    break;
                case "Take":
                    _take ??= new IntValue(call.Arguments[0], _db, _args); // the last call wins, as in TableQuery
                    break;
                case "Skip":
                    _skip ??= new IntValue(call.Arguments[0], _db, _args);
                    break;
                default:
                    throw Unsupported($"'{call.Method.Name}' is not supported in compiled queries");
            }
            node = call.Object;
        }

        // Translate once now so unsupported predicates fail at creation rather than at first use.
        Sql = Translate(TableMapping.Get(_entityType)).Sql;
    }

    public string Sql { get; }

    private static bool IsTableQueryMethod(System.Reflection.MethodInfo method) =>
        method.DeclaringType is { IsGenericType: true } t && t.GetGenericTypeDefinition() == typeof(TableQuery<>);

    private static LambdaExpression Lambda(Expression e)
    {
        while (e is UnaryExpression { NodeType: ExpressionType.Quote } quote)
            e = quote.Operand;
        return e as LambdaExpression ?? throw Unsupported("query operators must be passed lambda expressions");
    }

    private static string MemberName(LambdaExpression selector) => selector.Body switch
    {
        MemberExpression m => m.Member.Name,
        UnaryExpression { Operand: MemberExpression m } => m.Member.Name,
        _ => throw Unsupported("ordering must select a member"),
    };

    private static NotSupportedException Unsupported(string reason) => new($"Unsupported compiled query: {reason}.");

    private QueryTemplate Translate(TableMapping mapping)
    {
        var template = QueryTranslator.Translate(mapping, _kind, _wheres, _orderBy, computePaths: false);
        if (!template.Reusable)
            throw Unsupported("Contains over this element type has no single-statement form");
        _binders ??= [.. template.Slots.Select(s => SlotBinder.Create(s, _db, _args))];
        if (_take == null && _skip == null)
        {
            var cap = _kind == QueryKind.Select
                ? _terminal switch
                {
                    Terminal.First or Terminal.FirstOrDefault => (int?)1,
                    Terminal.Single or Terminal.SingleOrDefault => 2,
                    _ => null,
                }
                : null;
            _staticSql = _kind == QueryKind.Select ? template.GetSql(cap, null) : template.Sql;
        }
        _template = template;
        return template;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private QueryTemplate GetTemplate(TableMapping mapping)
    {
        var template = _template;
        return template != null && ReferenceEquals(template.Mapping, mapping) ? template : Translate(mapping);
    }

    [UnconditionalSuppressMessage("Trimming", "IL2077", Justification = "The entity type is TableQuery<T>'s T, written in the query expression, so the trimmer keeps the members its mapping needs.")]
    public TResult Run(SQLiteConnection db, TA a, TB b, TC c)
    {
        ArgumentNullException.ThrowIfNull(db);
        var mapping = db.GetMapping(_entityType);
        var template = GetTemplate(mapping);
        var binders = _binders!;

        var sql = _staticSql;
        if (sql == null)
        {
            if (_kind == QueryKind.Select)
            {
                var limit = _take?.Get(db, a, b, c);
                var cap = _terminal switch
                {
                    Terminal.First or Terminal.FirstOrDefault => 1,
                    Terminal.Single or Terminal.SingleOrDefault => 2,
                    _ => int.MaxValue,
                };
                if (cap != int.MaxValue)
                    limit = limit.HasValue ? Math.Min(limit.Value, cap) : cap;
                sql = template.GetSql(limit, _skip?.Get(db, a, b, c));
            }
            else
            {
                sql = template.Sql;
            }
        }

        var statement = db.AcquireStatement(sql);
        try
        {
            if (binders.Length > 0)
            {
                statement.HasBindings = true;
                for (var i = 0; i < binders.Length; i++)
                    binders[i].Bind(db, statement, i + 1, a, b, c);
            }

            switch (_terminal)
            {
                case Terminal.Count:
                case Terminal.Any:
                    {
                        var result = SQLiteConnection.Step(statement);
                        if (result != RawApi.SQLITE_ROW)
                            throw db.CreateStepException(result);
                        var count = db.ReadScalar<int>(statement, 0);
                        return _terminal == Terminal.Count ? (TResult)(object)count : (TResult)(object)(count != 0);
                    }
                case Terminal.Delete:
                    {
                        var result = SQLiteConnection.Step(statement);
                        if (result != RawApi.SQLITE_DONE)
                            throw db.CreateStepException(result);
                        return (TResult)(object)db.Changes();
                    }
                case Terminal.ToList:
                    return ReadList(db, mapping, statement);
                default:
                    return ReadSingle(db, mapping, statement);
            }
        }
        finally
        {
            db.ReleaseStatement(statement);
        }
    }

    [UnconditionalSuppressMessage("Trimming", "IL2087", Justification = "TResult is annotated on the public factory methods.")]
    private static TResult ReadList(SQLiteConnection db, TableMapping mapping, PreparedStatement statement)
    {
        var list = (IList)Activator.CreateInstance(typeof(TResult))!;
        RowMaterializer? materializer = null;
        int result;
        while ((result = SQLiteConnection.Step(statement)) == RawApi.SQLITE_ROW)
        {
            materializer ??= RowMaterializer.Get(mapping, statement, db);
            list.Add(materializer.Read(statement, db));
        }
        if (result != RawApi.SQLITE_DONE)
            throw db.CreateStepException(result);
        return (TResult)list;
    }

    private TResult ReadSingle(SQLiteConnection db, TableMapping mapping, PreparedStatement statement)
    {
        var result = SQLiteConnection.Step(statement);
        if (result == RawApi.SQLITE_DONE)
        {
            return _terminal is Terminal.FirstOrDefault or Terminal.SingleOrDefault
                ? default!
                : throw new InvalidOperationException("Sequence contains no elements");
        }
        if (result != RawApi.SQLITE_ROW)
            throw db.CreateStepException(result);

        var value = (TResult)RowMaterializer.Get(mapping, statement, db).Read(statement, db);
        if (_terminal is Terminal.Single or Terminal.SingleOrDefault)
        {
            result = SQLiteConnection.Step(statement);
            if (result == RawApi.SQLITE_ROW)
                throw new InvalidOperationException("Sequence contains more than one element");
            if (result != RawApi.SQLITE_DONE)
                throw db.CreateStepException(result);
        }
        return value;
    }

    public ValueTask<TResult> RunAsync(SQLiteAsyncConnection db, TA a, TB b, TC c, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var state = (this, a, b, c);
        if (_kind != QueryKind.Delete &&
            db.TryReadPooled(static (conn, s) => s.Item1.Run(conn, s.a, s.b, s.c), state, cancellationToken, out var pooled))
        {
            return pooled;
        }
        return db.RunOnConnection(static (conn, s) => s.Item1.Run(conn, s.a, s.b, s.c), state, cancellationToken);
    }

    /// <summary>Binds one parameter of the template.</summary>
    private abstract class SlotBinder
    {
        public abstract void Bind(SQLiteConnection db, PreparedStatement statement, int index, TA a, TB b, TC c);

        public static SlotBinder Create(QuerySlot slot, ParameterExpression db, ParameterExpression[] args)
        {
            // C# 14 passes arrays to MemoryExtensions.Contains as spans; a span cannot be boxed, so bind the array.
            var node = ExpressionPath.UnwrapSpan(slot.Node);
            var plain = slot.Transform == SlotTransform.None && slot.EnumType == null;

            // A compiled-query argument used directly: typed binding, no boxing for common types.
            var stripped = node;
            while (stripped is UnaryExpression { NodeType: ExpressionType.Convert } u &&
                   (Nullable.GetUnderlyingType(u.Type) == u.Operand.Type || u.Operand.Type.IsEnum ||
                    Nullable.GetUnderlyingType(u.Operand.Type)?.IsEnum == true))
            {
                stripped = u.Operand;
            }
            var position = Array.IndexOf(args, stripped as ParameterExpression);
            if (position >= 0 && (plain || ReferenceEquals(stripped, node) || slot.EnumType != null))
            {
                return position switch
                {
                    0 => new ArgA(slot, plain && ReferenceEquals(stripped, node)),
                    1 => new ArgB(slot, plain && ReferenceEquals(stripped, node)),
                    _ => new ArgC(slot, plain && ReferenceEquals(stripped, node)),
                };
            }

            // Values that do not use the arguments (constants, captured variables) are read on every execution.
            if (!References(node, db, args))
                return node is ConstantExpression constant ? new Fixed(slot, constant.Value) : new Captured(slot);

            return new Computed(slot, CompileValue(node, db, args));
        }

        private static bool References(Expression node, ParameterExpression db, ParameterExpression[] args)
        {
            var finder = new ParameterFinder([db, .. args]);
            finder.Visit(node);
            return finder.Found;
        }

        protected static void BindPrepared(SQLiteConnection db, PreparedStatement statement, int index, QuerySlot slot, object? value) =>
            db.BindValue(statement, index, slot.Prepare(value, db));
    }

    private sealed class ArgA(QuerySlot slot, bool typed) : SlotBinder
    {
        public override void Bind(SQLiteConnection db, PreparedStatement statement, int index, TA a, TB b, TC c)
        {
            if (typed)
                db.BindArguments(statement, index, SqlValue.From(a));
            else
                BindPrepared(db, statement, index, slot, a);
        }
    }

    private sealed class ArgB(QuerySlot slot, bool typed) : SlotBinder
    {
        public override void Bind(SQLiteConnection db, PreparedStatement statement, int index, TA a, TB b, TC c)
        {
            if (typed)
                db.BindArguments(statement, index, SqlValue.From(b));
            else
                BindPrepared(db, statement, index, slot, b);
        }
    }

    private sealed class ArgC(QuerySlot slot, bool typed) : SlotBinder
    {
        public override void Bind(SQLiteConnection db, PreparedStatement statement, int index, TA a, TB b, TC c)
        {
            if (typed)
                db.BindArguments(statement, index, SqlValue.From(c));
            else
                BindPrepared(db, statement, index, slot, c);
        }
    }

    private sealed class Fixed(QuerySlot slot, object? value) : SlotBinder
    {
        public override void Bind(SQLiteConnection db, PreparedStatement statement, int index, TA a, TB b, TC c) =>
            BindPrepared(db, statement, index, slot, value);
    }

    private sealed class Captured(QuerySlot slot) : SlotBinder
    {
        public override void Bind(SQLiteConnection db, PreparedStatement statement, int index, TA a, TB b, TC c) =>
            BindPrepared(db, statement, index, slot, ExpressionEvaluator.Evaluate(slot.Node));
    }

    private sealed class Computed(QuerySlot slot, Func<SQLiteConnection, TA, TB, TC, object?> value) : SlotBinder
    {
        public override void Bind(SQLiteConnection db, PreparedStatement statement, int index, TA a, TB b, TC c) =>
            BindPrepared(db, statement, index, slot, value(db, a, b, c));
    }

    /// <summary>An int argument of Take/Skip.</summary>
    private sealed class IntValue
    {
        private readonly int _position = -1;
        private readonly int? _constant;
        private readonly Func<SQLiteConnection, TA, TB, TC, object?>? _compute;

        public IntValue(Expression node, ParameterExpression db, ParameterExpression[] args)
        {
            if (node is ConstantExpression { Value: int constant })
                _constant = constant;
            else if (node is ParameterExpression p && p.Type == typeof(int) && Array.IndexOf(args, p) is >= 0 and var position)
                _position = position;
            else
                _compute = CompileValue(node, db, args);
        }

        public int Get(SQLiteConnection db, TA a, TB b, TC c) => _position switch
        {
            0 => Unsafe.As<TA, int>(ref a),
            1 => Unsafe.As<TB, int>(ref b),
            2 => Unsafe.As<TC, int>(ref c),
            _ => _constant ?? (int)_compute!(db, a, b, c)!,
        };
    }

    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Uses the interpreter when dynamic code is unavailable.")]
    private static Func<SQLiteConnection, TA, TB, TC, object?> CompileValue(Expression node, ParameterExpression db, ParameterExpression[] args)
    {
        ParameterExpression[] parameters =
        [
            db,
            args.Length > 0 ? args[0] : Expression.Parameter(typeof(TA)),
            args.Length > 1 ? args[1] : Expression.Parameter(typeof(TB)),
            args.Length > 2 ? args[2] : Expression.Parameter(typeof(TC)),
        ];
        var lambda = Expression.Lambda<Func<SQLiteConnection, TA, TB, TC, object?>>(Expression.Convert(node, typeof(object)), parameters);
        return lambda.Compile(preferInterpretation: !RuntimeFeature.IsDynamicCodeCompiled);
    }

    private sealed class ParameterFinder(ParameterExpression[] parameters) : ExpressionVisitor
    {
        public bool Found;

        protected override Expression VisitParameter(ParameterExpression node)
        {
            if (Array.IndexOf(parameters, node) >= 0)
                Found = true;
            return node;
        }
    }
}
