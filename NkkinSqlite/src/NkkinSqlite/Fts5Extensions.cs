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
using System.Linq.Expressions;
using System.Text;
using System.Threading.Tasks;

namespace NkkinSqlite;

/// <summary>
/// Provides FTS5 (Full Text Search 5) extension support for SQLite.
/// FTS5 is a powerful full-text search extension with advanced features like ranking,
/// tokenization, and prefix search.
/// </summary>
public static class Fts5Extensions
{
    /// <summary>
    /// Registers FTS5 extension functions with the SQLite connection.
    /// Call this after opening a connection to enable FTS5 functions.
    /// </summary>
    /// <param name="connection">The SQLite connection.</param>
    /// <exception cref="NotSupportedException">Thrown if FTS5 extension is not available.</exception>
    public static void RegisterFts5Functions(SQLiteConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);

        // Test if FTS5 extension is available
        try
        {
            connection.ExecuteScalar<string>("SELECT fts5('test')");
        }
        catch (SQLiteException ex) when (ex.Result == Result.Error && ex.Message.Contains("no such function"))
        {
            throw new NotSupportedException(
                "SQLite FTS5 extension is not available. " +
                "Ensure SQLite is compiled with FTS5 extension (enabled by default in modern SQLite builds).",
                ex);
        }
    }

    /// <summary>
    /// Checks if FTS5 extension is available on the current SQLite build.
    /// </summary>
    /// <param name="connection">The SQLite connection.</param>
    /// <returns>True if FTS5 extension is available.</returns>
    public static bool IsFts5Available(SQLiteConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);

        try
        {
            connection.ExecuteScalar<string>("SELECT fts5('test')");
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Creates an FTS5 virtual table.
    /// </summary>
    /// <param name="connection">The SQLite connection.</param>
    /// <param name="tableName">The name of the virtual table.</param>
    /// <param name="columns">The columns to include in the FTS index.</param>
    /// <param name="tokenizer">The tokenizer to use (e.g., "unicode61", "porter", "ascii").</param>
    /// <param name="prefix">Prefix index lengths for prefix searches.</param>
    /// <param name="contentTable">The external content table (for contentless FTS5).</param>
    /// <param name="contentRowid">The rowid column in the content table.</param>
    public static void CreateFts5Table(
        SQLiteConnection connection,
        string tableName,
        IEnumerable<string> columns,
        string? tokenizer = null,
        IEnumerable<int>? prefix = null,
        string? contentTable = null,
        string? contentRowid = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(tableName);
        ArgumentNullException.ThrowIfNull(columns);

        var columnsList = columns.ToList();
        if (columnsList.Count == 0)
            throw new ArgumentException("At least one column is required", nameof(columns));

        var sb = new StringBuilder($"CREATE VIRTUAL TABLE \"{tableName}\" USING fts5(");
        sb.Append(string.Join(", ", columnsList.Select(c => $"\"{c}\"")));

        var options = new List<string>();

        if (!string.IsNullOrEmpty(tokenizer))
            options.Add($"tokenize = {tokenizer}");

        if (prefix != null)
        {
            var prefixList = prefix.ToList();
            if (prefixList.Count > 0)
                options.Add($"prefix = {string.Join(" ", prefixList)}");
        }

        if (!string.IsNullOrEmpty(contentTable))
            options.Add($"content = \"{contentTable}\"");

        if (!string.IsNullOrEmpty(contentRowid))
            options.Add($"content_rowid = \"{contentRowid}\"");

        if (options.Count > 0)
        {
            sb.Append(", ");
            sb.Append(string.Join(", ", options));
        }

        sb.Append(")");

        connection.Execute(sb.ToString());
    }

    /// <summary>
    /// Creates an FTS5 table with default unicode61 tokenizer and prefix indexes 1-3.
    /// </summary>
    public static void CreateFts5Table(
        SQLiteConnection connection,
        string tableName,
        IEnumerable<string> columns,
        string? contentTable = null)
    {
        CreateFts5Table(connection, tableName, columns, "unicode61", new[] { 1, 2, 3 }, contentTable);
    }

    /// <summary>
    /// Performs a full-text search on an FTS5 table.
    /// </summary>
    /// <typeparam name="T">The entity type to return.</typeparam>
    /// <param name="connection">The SQLite connection.</param>
    /// <param name="tableName">The FTS5 table name.</param>
    /// <param name="query">The search query (FTS5 query syntax).</param>
    /// <param name="rankColumn">Optional column name to store the rank (bm25).</param>
    /// <returns>Matching entities ordered by relevance.</returns>
    public static List<T> Fts5Search<T>(
        this SQLiteConnection connection,
        string tableName,
        string query,
        string? rankColumn = null)
        where T : new()
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(tableName);
        ArgumentNullException.ThrowIfNull(query);

        var sb = new StringBuilder($"SELECT * FROM \"{tableName}\" WHERE \"{tableName}\" MATCH ?");

        if (!string.IsNullOrEmpty(rankColumn))
        {
            sb.Append($", bm25(\"{tableName}\") AS \"{rankColumn}\" ORDER BY {rankColumn} ASC");
        }

        return connection.Query<T>(sb.ToString(), query);
    }

    /// <summary>
    /// Performs a full-text search with BM25 ranking.
    /// </summary>
    /// <typeparam name="T">The entity type to return.</typeparam>
    /// <param name="connection">The SQLite connection.</param>
    /// <param name="tableName">The FTS5 table name.</param>
    /// <param name="query">The search query (FTS5 query syntax).</param>
    /// <returns>Matching entities with BM25 rank, ordered by relevance.</returns>
    public static List<(T Entity, double Rank)> Fts5SearchWithRank<T>(
        this SQLiteConnection connection,
        string tableName,
        string query)
        where T : new()
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(tableName);
        ArgumentNullException.ThrowIfNull(query);

        var sql = $@"SELECT *, bm25(""{tableName}"") AS rank FROM ""{tableName}"" WHERE ""{tableName}"" MATCH ? ORDER BY rank ASC";

        var results = new List<(T Entity, double Rank)>();
        using var cmd = connection.CreateCommand(sql, query);
        var mapping = connection.GetMapping<T>();

        var stmt = cmd.Prepare();
        var prevCurrent = SQLiteConnection.Current;
        SQLiteConnection.Current = connection;

        try
        {
            var columnCount = RawApi.sqlite3_column_count(stmt);

            while (RawApi.sqlite3_step(stmt) == RawApi.SQLITE_ROW)
            {


                // Use fast path for ByPosition mapping
                if (mapping.Method == MapMethod.ByPosition && mapping.CompiledSetters.Length > 0)
                {
                    var compiledSetters = mapping.CompiledSetters;
                    var copyCount = Math.Min(columnCount, compiledSetters.Length);

                    var obj = Activator.CreateInstance<T>()!;
                    for (int i = 0; i < copyCount; i++)
                    {
                        var setter = compiledSetters[i];
                        if (setter.HasFastSetter && setter.FastSetter != null)
                        {
                            setter.FastSetter(obj, stmt, i);
                        }
                    }

                    // Get rank from last column
                    var rank = RawApi.sqlite3_column_double(stmt, columnCount - 1);
                    results.Add((obj, rank));
                }
                else
                {
                    // Slower path - use mapping
                    var obj = Activator.CreateInstance<T>()!;


                    for (int i = 0; i < columnCount; i++)
                    {
                        var colName = RawApi.sqlite3_column_name(stmt, i);
                        var col = mapping.FindColumn(colName.utf8_to_string() ?? "");
                        if (col != null)
                        {
                            var colType = RawApi.sqlite3_column_type(stmt, i);
                            if (colType != RawApi.SQLITE_NULL)
                            {
                                var val = SQLiteCommand.ReadColumn(stmt, i, colType, col.ColumnType);
                                col.SetValue(obj, val);
                            }
                        }
                    }

                    var rank = RawApi.sqlite3_column_double(stmt, columnCount - 1);
                    results.Add((obj, rank));
                }
            }

            return results;
        }
        finally
        {
            SQLiteConnection.Current = prevCurrent;
            RawApi.sqlite3_finalize(stmt);
        }
    }

    /// <summary>
    /// Highlights matched terms in search results.
    /// </summary>
    /// <param name="connection">The SQLite connection.</param>
    /// <param name="tableName">The FTS5 table name.</param>
    /// <param name="columnName">The column to highlight.</param>
    /// <param name="query">The search query.</param>
    /// <param name="startTag">The start tag for highlighting (default: <c>&lt;mark&gt;</c>).</param>
    /// <param name="endTag">The end tag for highlighting (default: <c>&lt;/mark&gt;</c>).</param>
    /// <returns>Highlighted text.</returns>
    public static string Highlight(
        SQLiteConnection connection,
        string tableName,
        string columnName,
        string query,
        string startTag = "<mark>",
        string endTag = "</mark>")
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(tableName);
        ArgumentNullException.ThrowIfNull(columnName);
        ArgumentNullException.ThrowIfNull(query);

        return connection.ExecuteScalar<string>(
            $"SELECT highlight(\"{tableName}\", \"{columnName}\", ?, ?)",
            startTag, endTag, query);
    }

    /// <summary>
    /// Gets snippet of text around matched terms.
    /// </summary>
    /// <param name="connection">The SQLite connection.</param>
    /// <param name="tableName">The FTS5 table name.</param>
    /// <param name="columnName">The column to snippet.</param>
    /// <param name="query">The search query.</param>
    /// <param name="startTag">The start tag (default: <c>&lt;b&gt;</c>).</param>
    /// <param name="endTag">The end tag (default: <c>&lt;/b&gt;</c>).</param>
    /// <param name="ellipsis">The ellipsis string (default: ...).</param>
    /// <returns>Text snippet with highlighted matches.</returns>
    public static string Snippet(
        SQLiteConnection connection,
        string tableName,
        string columnName,
        string query,
        string startTag = "<b>",
        string endTag = "</b>",
        string ellipsis = "...")
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(tableName);
        ArgumentNullException.ThrowIfNull(columnName);
        ArgumentNullException.ThrowIfNull(query);

        return connection.ExecuteScalar<string>(
            $"SELECT snippet(\"{tableName}\", \"{columnName}\", ?, ?, ?, ?)",
            startTag, endTag, ellipsis, query);
    }

    /// <summary>
    /// Inserts or updates a document in an FTS5 table.
    /// </summary>
    /// <param name="connection">The SQLite connection.</param>
    /// <param name="tableName">The FTS5 table name.</param>
    /// <param name="rowId">The rowid (null for auto-assign).</param>
    /// <param name="keyValuePairs">Column values as key-value pairs.</param>
    /// <returns>The rowid of the inserted/updated row.</returns>
    public static long Fts5Insert(
        this SQLiteConnection connection,
        string tableName,
        long? rowId,
        params object?[] keyValuePairs)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(tableName);

        if (keyValuePairs.Length % 2 != 0)
            throw new ArgumentException("Key-value pairs must be provided in pairs");

        var sb = new StringBuilder($"INSERT ");
        if (rowId.HasValue)
            sb.Append($"INTO \"{tableName}\" (rowid, ");
        else
            sb.Append($"INTO \"{tableName}\" (");

        var columns = new List<string>();
        var values = new List<object?>();

        for (int i = 0; i < keyValuePairs.Length; i += 2)
        {
            columns.Add(keyValuePairs[i]?.ToString() ?? throw new ArgumentException("Column names cannot be null.", nameof(keyValuePairs)));
            values.Add(keyValuePairs[i + 1]);
        }

        if (rowId.HasValue)
        {
            columns.Insert(0, "rowid");
            values.Insert(0, rowId.Value);
        }

        sb.Append(string.Join(", ", columns.Select(c => $"\"{c}\"")));
        sb.Append(") VALUES (");
        sb.Append(string.Join(", ", values.Select((_, i) => "@v" + i)));
        sb.Append(")");

        var args = values.ToArray();
        var sql = sb.ToString();

        connection.Execute(sql, args);
        return RawApi.sqlite3_last_insert_rowid(connection.Handle);
    }

    /// <summary>
    /// Deletes a document from an FTS5 table.
    /// </summary>
    public static int Fts5Delete(
        this SQLiteConnection connection,
        string tableName,
        long rowId)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(tableName);

        return connection.Execute($"DELETE FROM \"{tableName}\" WHERE rowid = ?", rowId);
    }

    /// <summary>
    /// Rebuilds an FTS5 index.
    /// </summary>
    public static void Fts5Rebuild(this SQLiteConnection connection, string tableName)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(tableName);

        connection.Execute($"INSERT INTO \"{tableName}\"(\"{tableName}\", rank) VALUES('rebuild', 0)");
    }

    /// <summary>
    /// Optimizes an FTS5 index (merges segments).
    /// </summary>
    public static void Fts5Optimize(this SQLiteConnection connection, string tableName, int? mergeLimit = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(tableName);

        var sql = mergeLimit.HasValue
            ? $"INSERT INTO \"{tableName}\"(\"{tableName}\", rank) VALUES('optimize', {mergeLimit.Value})"
            : $"INSERT INTO \"{tableName}\"(\"{tableName}\", rank) VALUES('optimize', 0)";

        connection.Execute(sql);
    }

    /// <summary>
    /// Gets FTS5 vocabulary (terms and their statistics).
    /// </summary>
    public static List<(string Term, long DocCount, long OccurrenceCount)> Fts5Vocabulary(
        this SQLiteConnection connection,
        string tableName,
        string column = "*")
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(tableName);

        var sql = $"SELECT term, doc, cnt FROM \"{tableName}\"_vocab WHERE col = ?";
        return connection.Query<(string Term, long DocCount, long OccurrenceCount)>(sql, column);
    }
}