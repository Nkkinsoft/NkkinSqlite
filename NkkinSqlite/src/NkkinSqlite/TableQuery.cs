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
using System.Reflection;
using System.Text;

namespace NkkinSqlite;

/// <summary>
/// Represents a queryable table providing LINQ-like query composition.
/// </summary>
/// <remarks>
/// Predicates are translated to <b>parameterized</b> SQL: every value that does not depend on the row (constants,
/// captured variables, method results) is evaluated once and bound as a <c>?</c> parameter with the connection's
/// conversion rules (date/time storage, enums stored as text, …). The SQL text therefore depends only on the shape of
/// the query, so repeated queries reuse the connection's prepared-statement cache, and values can never alter the SQL.
/// </remarks>
/// <typeparam name="T">The entity type.</typeparam>
public sealed partial class TableQuery<T> : IEnumerable<T> where T : new()
{
    private readonly SQLiteConnection _connection;
    private readonly TableMapping _mapping;
    private readonly List<LambdaExpression> _whereExpressions = [];
    private readonly List<(string Column, bool Descending)> _orderBy = [];
    private int? _limit;
    private int? _offset;
    private string? _customSql;
    private object?[]? _customArgs;
    private SQLiteQuerySite? _site;

    internal TableQuery(SQLiteConnection connection)
    {
        _connection = connection;
        _mapping = connection.GetMapping<T>();
    }

    /// <summary>Filters rows; multiple calls are combined with AND.</summary>
    public TableQuery<T> Where(Expression<Func<T, bool>> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        _whereExpressions.Add(predicate);
        return this;
    }

    /// <summary>Sorts ascending by a column (appends to any existing ordering).</summary>
    public TableQuery<T> OrderBy<TKey>(Expression<Func<T, TKey>> keySelector)
    {
        _orderBy.Add((GetMemberExpression(keySelector.Body).Member.Name, false));
        return this;
    }

    /// <summary>Sorts descending by a column (appends to any existing ordering).</summary>
    public TableQuery<T> OrderByDescending<TKey>(Expression<Func<T, TKey>> keySelector)
    {
        _orderBy.Add((GetMemberExpression(keySelector.Body).Member.Name, true));
        return this;
    }

    /// <summary>Adds a secondary ascending sort key.</summary>
    public TableQuery<T> ThenBy<TKey>(Expression<Func<T, TKey>> keySelector) => OrderBy(keySelector);

    /// <summary>Adds a secondary descending sort key.</summary>
    public TableQuery<T> ThenByDescending<TKey>(Expression<Func<T, TKey>> keySelector) => OrderByDescending(keySelector);

    /// <summary>Limits the number of rows returned.</summary>
    public TableQuery<T> Take(int count)
    {
        _limit = count;
        return this;
    }

    /// <summary>Skips a number of rows.</summary>
    public TableQuery<T> Skip(int count)
    {
        _offset = count;
        return this;
    }

    /// <summary>Returns the first row (reads at most one row).</summary>
    public T First() => TryFirst(out var value) ? value : throw new InvalidOperationException("Sequence contains no elements");

    /// <summary>Returns the first row or <c>default</c> (reads at most one row).</summary>
    public T? FirstOrDefault() => TryFirst(out var value) ? value : default;

    /// <summary>Returns the only row; throws when there are none or more than one (reads at most two rows).</summary>
    public T Single() => Execute(limitOverride: 2).Single();

    /// <summary>Returns the only row or <c>default</c>; throws when there is more than one (reads at most two rows).</summary>
    public T? SingleOrDefault() => Execute(limitOverride: 2).SingleOrDefault();

    /// <summary>Executes the query.</summary>
    public List<T> ToList() => Execute(limitOverride: null);

    /// <summary>Counts matching rows (ignores ordering, Take and Skip).</summary>
    public int Count()
    {
        var (sql, args) = BuildForExecution(QueryKind.Count, null, allowScratch: true);
        try { return _connection.ExecuteScalar<int>(sql, (ReadOnlySpan<object?>)args); }
        finally { QueryTemplate.ReturnScratch(args); }
    }

    /// <summary>Returns whether any row matches (stops at the first match).</summary>
    public bool Any()
    {
        var (sql, args) = BuildForExecution(QueryKind.Exists, null, allowScratch: true);
        try { return _connection.ExecuteScalar<int>(sql, (ReadOnlySpan<object?>)args) != 0; }
        finally { QueryTemplate.ReturnScratch(args); }
    }

    /// <summary>Adds <paramref name="predicate"/> and returns whether any row matches.</summary>
    public bool Any(Expression<Func<T, bool>> predicate) => Where(predicate).Any();

    /// <summary>Deletes every matching row (ignores ordering, Take and Skip).</summary>
    /// <returns>The number of rows deleted.</returns>
    public int Delete()
    {
        var (sql, args) = BuildForExecution(QueryKind.Delete, null, allowScratch: true);
        try { return _connection.Execute(sql, (ReadOnlySpan<object?>)args); }
        finally { QueryTemplate.ReturnScratch(args); }
    }

    /// <summary>Adds <paramref name="predicate"/> and deletes every matching row.</summary>
    public int Delete(Expression<Func<T, bool>> predicate) => Where(predicate).Delete();

    /// <summary>Executes the query asynchronously.</summary>
    public ValueTask<List<T>> ToListAsync(SQLiteAsyncConnection asyncConnection, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(asyncConnection);
        if (_customSql != null)
            return asyncConnection.QueryAsync<T>(_customSql, cancellationToken, _customArgs ?? []);
        var (sql, args) = BuildForExecution(QueryKind.Select, null);
        return asyncConnection.QueryAsync<T>(sql, cancellationToken, args);
    }

    /// <summary>Counts matching rows asynchronously.</summary>
    public ValueTask<int> CountAsync(SQLiteAsyncConnection asyncConnection, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(asyncConnection);
        var (sql, args) = BuildForExecution(QueryKind.Count, null);
        return asyncConnection.ExecuteScalarAsync<int>(sql, cancellationToken, args);
    }

    /// <summary>Returns whether any row matches, asynchronously.</summary>
    public async ValueTask<bool> AnyAsync(SQLiteAsyncConnection asyncConnection, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(asyncConnection);
        var (sql, args) = BuildForExecution(QueryKind.Exists, null);
        return await asyncConnection.ExecuteScalarAsync<int>(sql, cancellationToken, args).ConfigureAwait(false) != 0;
    }

    /// <summary>Streams the results (rows are read as they are enumerated).</summary>
    public IEnumerable<T> AsEnumerable()
    {
        if (_customSql != null)
            return _connection.DeferredQuery<T>(_customSql, _customArgs ?? []);
        var (sql, args) = BuildForExecution(QueryKind.Select, null);
        return _connection.DeferredQuery<T>(sql, args);
    }

    /// <summary>Returns the SQL that would be executed; values appear as <c>?</c> parameters.</summary>
    public string ToSql() => Build(QueryKind.Select, null).Sql;

    /// <summary>Returns the SQL that would be executed together with its parameter values.</summary>
    public (string Sql, object?[] Args) ToSqlWithArgs() => Build(QueryKind.Select, null);

    /// <summary>Replaces the generated SQL with custom SQL.</summary>
    public TableQuery<T> WithSql(string sql, params object?[] args)
    {
        _customSql = sql;
        _customArgs = args;
        return this;
    }

    IEnumerator<T> IEnumerable<T>.GetEnumerator() => ToList().GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => ToList().GetEnumerator();

    private List<T> Execute(int? limitOverride)
    {
        if (_customSql != null)
            return _connection.Query<T>(_customSql, _customArgs ?? []);
        var (sql, args) = BuildForExecution(QueryKind.Select, limitOverride, allowScratch: true);
        try { return _connection.QueryCore<T>(_mapping, sql, args, null); }
        finally { QueryTemplate.ReturnScratch(args); }
    }

    private bool TryFirst(out T value)
    {
        if (_customSql != null)
        {
            var list = _connection.Query<T>(_customSql, _customArgs ?? []);
            value = list.Count > 0 ? list[0] : default!;
            return list.Count > 0;
        }
        var (sql, args) = BuildForExecution(QueryKind.Select, 1, allowScratch: true);
        try { return _connection.TryQueryFirstCore(_mapping, sql, args, out value); }
        finally { QueryTemplate.ReturnScratch(args); }
    }

    // ------------------------------------------------------------------ SQL generation

    /// <summary>
    /// Uses this query's call site as the translation cache (emitted by the source generator's interceptors).
    /// </summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public TableQuery<T> WithQuerySite(SQLiteQuerySite site)
    {
        _site = site;
        return this;
    }

    private (string Sql, object?[] Args) Build(QueryKind kind, int? limitOverride)
    {
        var template = GetTemplate(kind);
        var limit = ResolveLimit(limitOverride);
        var sql = kind == QueryKind.Select ? template.GetSql(limit, _offset) : template.Sql;
        return (sql, template.EvaluateArgs(_whereExpressions, _connection));
    }

    private (string Sql, object?[] Args) BuildForExecution(QueryKind kind, int? limitOverride, bool allowScratch = false)
    {
        var template = GetTemplate(kind);
        var limit = ResolveLimit(limitOverride);
        return template.BuildExecution(_whereExpressions, _connection, kind == QueryKind.Select ? limit : null, kind == QueryKind.Select ? _offset : null, allowScratch);
    }

    private int? ResolveLimit(int? limitOverride) => (_limit, limitOverride) switch
    {
        (int l, int o) => Math.Min(l, o),
        (int l, null) => l,
        (null, int o) => o,
        _ => (int?)null,
    };

    private QueryTemplate GetTemplate(QueryKind kind)
    {
        var k = (int)kind;
        if (_site?.Get(k, _mapping) is { } fromSite)
        {
            SQLiteMetrics.Increment(SQLiteMetrics.QueryTemplateHits);
            return fromSite;
        }

        var cache = _mapping.QueryTemplates;
        var template = cache.Get(k, _whereExpressions, _orderBy, out var key);
        if (template == null)
        {
            SQLiteMetrics.Increment(SQLiteMetrics.QueriesTranslated);
            template = QueryTranslator.Translate(_mapping, kind, _whereExpressions, _orderBy);
            if (key != null)
                cache.Add(key, template);
        }
        else
        {
            SQLiteMetrics.Increment(SQLiteMetrics.QueryTemplateHits);
        }
        _site?.Set(k, template);
        return template;
    }

    private static MemberExpression GetMemberExpression(Expression expr) => expr switch
    {
        MemberExpression member => member,
        UnaryExpression { Operand: MemberExpression member } => member,
        _ => throw new ArgumentException("Expression must be a member access", nameof(expr)),
    };
}
