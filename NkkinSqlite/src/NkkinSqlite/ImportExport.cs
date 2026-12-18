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
using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace NkkinSqlite;

/// <summary>
/// Provides import/export functionality for SQLite databases.
/// </summary>
public static class ImportExportExtensions
{
    #region Export

    /// <summary>
    /// Exports the entire database to a SQL dump file.
    /// </summary>
    /// <param name="connection">The SQLite connection.</param>
    /// <param name="filePath">The output file path.</param>
    /// <param name="includeData">Whether to include data (INSERT statements).</param>
    /// <param name="tables">Optional list of tables to export (null for all).</param>
    /// <param name="batchSize">Batch size for INSERT statements.</param>
    public static void ExportToSql(
        this SQLiteConnection connection,
        string filePath,
        bool includeData = true,
        IEnumerable<string>? tables = null,
        int batchSize = 1000)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(filePath);

        var tablesToExport = tables?.ToList() ?? GetUserTables(connection);

        using var writer = new StreamWriter(filePath, false, Encoding.UTF8);
        writer.WriteLine("-- SQLite Database Dump");
        writer.WriteLine($"-- Generated: {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss} UTC");
        writer.WriteLine($"-- Database: {connection.DatabasePath}");
        writer.WriteLine();

        foreach (var tableName in tablesToExport)
        {
            var mapping = connection.GetTableInfo(tableName);
            if (mapping.Count == 0)
                continue;

            // Get CREATE TABLE statement
            var createSql = connection.ExecuteScalar<string>(
                $"SELECT sql FROM sqlite_master WHERE type='table' AND name=?",
                tableName);

            if (!string.IsNullOrEmpty(createSql))
            {
                writer.WriteLine(createSql + ";");
                writer.WriteLine();
            }

            if (includeData)
            {
                var columns = mapping.Select(c => c.Name).ToList();
                var data = ReadRows(connection, tableName);

                var rows = new List<dynamic>();
                var count = 0;

                foreach (var row in data)
                {
                    var rowDict = (IDictionary<string, object?>)row;
                    var values = columns.Select(c => FormatSqlValue(rowDict.TryGetValue(c, out var v) ? v : null));
                    writer.WriteLine($"INSERT INTO \"{tableName}\" ({string.Join(", ", columns.Select(c => $"\"{c}\""))}) VALUES ({string.Join(", ", values)});");

                    count++;
                    if (count % batchSize == 0)
                    {
                        writer.Flush();
                    }
                }
                writer.WriteLine();
            }
        }
    }

    /// <summary>
    /// Exports the database schema only (no data).
    /// </summary>
    public static void ExportSchema(this SQLiteConnection connection, string filePath)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(filePath);

        using var writer = new StreamWriter(filePath, false, Encoding.UTF8);
        writer.WriteLine("-- SQLite Schema Dump");
        writer.WriteLine($"-- Generated: {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss} UTC");
        writer.WriteLine();

        var schemas = connection.QueryScalars<string>("SELECT sql FROM sqlite_master WHERE type IN ('table', 'index', 'trigger', 'view') AND sql IS NOT NULL ORDER BY type, name");
        foreach (var sql in schemas)
        {
            writer.WriteLine(sql + ";");
            writer.WriteLine();
        }
    }

    /// <summary>
    /// Exports database to JSON format.
    /// </summary>
    public static void ExportToJson(
        this SQLiteConnection connection,
        string filePath,
        IEnumerable<string>? tables = null,
        bool prettyPrint = true)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(filePath);

        var tablesToExport = tables?.ToList() ?? GetUserTables(connection);
        var json = new JsonObject();

        foreach (var tableName in tablesToExport)
        {
            var mapping = connection.GetTableInfo(tableName);
            if (mapping.Count == 0)
                continue;

            var data = ReadRows(connection, tableName);
            var rows = new JsonArray();

            foreach (var row in data)
            {
                var obj = new JsonObject();
                foreach (var kvp in row)
                {
                    obj[kvp.Key] = JsonSerializer.SerializeToNode(SerializeValue(kvp.Value));
                }
                rows.Add(obj);
            }

            json[tableName] = rows;
        }

        var options = new JsonSerializerOptions
        {
            WriteIndented = prettyPrint,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        File.WriteAllText(filePath, JsonSerializer.Serialize(json, options));
    }

    /// <summary>
    /// Exports a specific table to CSV.
    /// </summary>
    public static void ExportTableToCsv(
        this SQLiteConnection connection,
        string tableName,
        string filePath,
        bool includeHeader = true,
        char delimiter = ',',
        Encoding? encoding = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(tableName);
        ArgumentNullException.ThrowIfNull(filePath);

        var mapping = connection.GetTableInfo(tableName);
        if (mapping.Count == 0)
            throw new InvalidOperationException($"Table '{tableName}' not found");

        var columns = mapping.Select(c => c.Name).ToList();
        var data = ReadRows(connection, tableName);

        var encodingUsed = encoding ?? Encoding.UTF8;
        using var writer = new StreamWriter(filePath, false, Encoding.UTF8);

        if (includeHeader)
        {
            writer.WriteLine(string.Join(delimiter, columns.Select(c => FormatCsvValue(c, delimiter))));
        }

        foreach (var row in data)
        {
            var rowDict = (IDictionary<string, object?>)row;
            var values = columns.Select(c => FormatCsvValue(rowDict.TryGetValue(c, out var v) ? v : null, delimiter));
            writer.WriteLine(string.Join(delimiter, values));
        }
    }

    /// <summary>
    /// Exports all tables to separate CSV files in a directory.
    /// </summary>
    public static void ExportAllToCsv(
        this SQLiteConnection connection,
        string directoryPath,
        bool includeHeader = true,
        char delimiter = ',')
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(directoryPath);

        Directory.CreateDirectory(directoryPath);

        foreach (var tableName in GetUserTables(connection))
        {
            var filePath = Path.Combine(directoryPath, $"{tableName}.csv");
            ExportTableToCsv(connection, tableName, filePath, includeHeader, delimiter);
        }
    }

    private static List<string> GetUserTables(SQLiteConnection connection) =>
        connection.QueryScalars<string>("SELECT name FROM sqlite_schema WHERE type = 'table' AND name NOT GLOB 'sqlite_*' ORDER BY name");

    private static IEnumerable<Dictionary<string, object?>> ReadRows(SQLiteConnection connection, string tableName)
    {
        var quotedName = tableName.Replace("\"", "\"\"");
        using var command = connection.CreateCommand($"SELECT * FROM \"{quotedName}\"");
        var statement = command.Prepare();
        try
        {
            var columnCount = RawApi.sqlite3_column_count(statement);
            var names = Enumerable.Range(0, columnCount)
                .Select(i => RawApi.sqlite3_column_name(statement, i).utf8_to_string()!)
                .ToArray();
            int result;
            while ((result = RawApi.sqlite3_step(statement)) == RawApi.SQLITE_ROW)
            {
                var row = new Dictionary<string, object?>(columnCount);
                for (var i = 0; i < columnCount; i++)
                {
                    row[names[i]] = RawApi.sqlite3_column_type(statement, i) switch
                    {
                        RawApi.SQLITE_INTEGER => RawApi.sqlite3_column_int64(statement, i),
                        RawApi.SQLITE_FLOAT => RawApi.sqlite3_column_double(statement, i),
                        RawApi.SQLITE_TEXT => RawApi.sqlite3_column_text(statement, i).utf8_to_string(),
                        RawApi.SQLITE_BLOB => RawApi.sqlite3_column_blob(statement, i).ToArray(),
                        _ => null
                    };
                }
                yield return row;
            }
            if (result != RawApi.SQLITE_DONE)
                throw new SQLiteException((Result)result, RawApi.sqlite3_errmsg(connection.Handle).utf8_to_string() ?? "SQLite query failed.");
        }
        finally
        {
            RawApi.sqlite3_finalize(statement);
        }
    }

    private static string FormatCsvValue(object? value, char delimiter)
    {
        var text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
        return text.Contains(delimiter) || text.Contains('"') || text.Contains('\n') || text.Contains('\r')
            ? "\"" + text.Replace("\"", "\"\"") + "\""
            : text;
    }

    private static string FormatSqlValue(object? value) => value switch
    {
        null => "NULL",
        byte[] bytes => $"X'{Convert.ToHexString(bytes)}'",
        bool b => b ? "1" : "0",
        sbyte or byte or short or ushort or int or uint or long or ulong => Convert.ToString(value, CultureInfo.InvariantCulture)!,
        double d => d.ToString("R", CultureInfo.InvariantCulture),
        float f => f.ToString("R", CultureInfo.InvariantCulture),
        decimal m => m.ToString(CultureInfo.InvariantCulture),
        // SQL literals must not depend on the machine's regional settings ("1,5" would split into two values).
        IFormattable formattable => "'" + formattable.ToString(null, CultureInfo.InvariantCulture).Replace("'", "''") + "'",
        _ => "'" + value.ToString()!.Replace("'", "''") + "'"
    };
    private static object? SerializeValue(object? value)
    {
        if (value == null) return null!;

        return value switch
        {
            string s => s,
            char c => c.ToString(),
            bool b => b,
            byte b => b,
            sbyte sb => sb,
            short s => s,
            ushort us => us,
            int i => i,
            uint ui => ui,
            long l => l,
            ulong ul => ul,
            float f => f,
            double d => d,
            decimal dec => dec,
            DateTime dt => dt.ToString("o"),
            DateTimeOffset dto => dto.ToString("o"),
            TimeSpan ts => ts.ToString(),
            Guid g => g.ToString(),
            byte[] bytes => Convert.ToBase64String(bytes),
            Enum e => e.ToString(),
            _ => value.ToString() ?? ""
        };
    }

    #endregion

    #region Import

    /// <summary>
    /// Imports a SQL dump file.
    /// </summary>
    public static void ImportFromSql(
        this SQLiteConnection connection,
        string filePath,
        int batchSize = 1000,
        bool continueOnError = false)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(filePath);

        if (!File.Exists(filePath))
            throw new FileNotFoundException($"SQL file not found: {filePath}", filePath);

        var sql = File.ReadAllText(filePath);
        var statements = SplitSqlStatements(sql);

        var executed = 0;
        foreach (var stmt in statements)
        {
            if (string.IsNullOrWhiteSpace(stmt))
                continue;

            try
            {
                connection.Execute(stmt);
                executed++;
            }
            catch (Exception ex)
            {
                if (!continueOnError)
                    throw new InvalidOperationException($"Failed to execute statement: {stmt}", ex);
            }

            if (executed % batchSize == 0)
            {
                // Optional: flush or checkpoint
            }
        }
    }

    /// <summary>
    /// Imports data from a JSON file.
    /// </summary>
    public static void ImportFromJson(
        this SQLiteConnection connection,
        string filePath,
        bool createTables = true,
        bool clearExisting = false)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(filePath);

        if (!File.Exists(filePath))
            throw new FileNotFoundException($"JSON file not found: {filePath}", filePath);

        var json = File.ReadAllText(filePath);
        var doc = JsonDocument.Parse(json);

        foreach (var property in doc.RootElement.EnumerateObject())
        {
            var tableName = property.Name;
            var rows = property.Value.EnumerateArray().ToList();

            if (rows.Count == 0)
                continue;

            if (createTables)
            {
                // Infer schema from first row
                var schemaRow = rows[0];
                var schemaColumns = schemaRow.EnumerateObject().Select(p => new
                {
                    Name = p.Name,
                    Type = InferSqlType(p.Value)
                }).ToList();

                var createSql = $"CREATE TABLE IF NOT EXISTS \"{tableName}\" ({string.Join(", ", schemaColumns.Select(c => $"\"{c.Name}\" {c.Type}"))})";
                connection.Execute(createSql);
            }

            if (clearExisting)
            {
                connection.Execute($"DELETE FROM \"{tableName}\"");
            }

            // Insert data
            var firstRow = rows[0];
            var columns = firstRow.EnumerateObject().Select(p => p.Name).ToList();
            var placeholders = string.Join(", ", columns.Select((_, i) => "@v" + i));
            var insertSql = $"INSERT INTO \"{tableName}\" ({string.Join(", ", columns.Select(c => $"\"{c}\""))}) VALUES ({string.Join(", ", columns.Select((_, i) => "@v" + i))})";

            connection.BeginTransaction();
            {
                try
                {
                    foreach (var row in rows)
                    {
                        var values = columns.Select(c => row.TryGetProperty(c, out var val) ? SerializeJsonValue(val) : null).ToArray();
                        connection.Execute($"INSERT INTO \"{tableName}\" ({string.Join(", ", columns.Select(c => $"\"{c}\""))}) VALUES ({placeholders})", values);
                    }
                    connection.Commit();
                }
                catch
                {
                    connection.Rollback();
                    throw;
                }
            }
        }
    }

    /// <summary>
    /// Imports from CSV with options.
    /// </summary>
    public static int ImportCsv(
        this SQLiteConnection connection,
        string tableName,
        string filePath,
        bool hasHeader = true,
        char delimiter = ',',
        char quoteChar = '"',
        char escapeChar = '"',
        Encoding? encoding = null,
        bool createTable = true,
        int batchSize = 1000)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(tableName);
        ArgumentNullException.ThrowIfNull(filePath);

        if (!File.Exists(filePath))
            throw new FileNotFoundException($"CSV file not found: {filePath}", filePath);

        var encodingUsed = encoding ?? Encoding.UTF8;
        var lines = File.ReadAllLines(filePath, encodingUsed);

        if (lines.Length == 0)
            return 0;

        var headerLine = hasHeader ? lines[0] : null;
        var dataLines = hasHeader ? lines.Skip(1).ToArray() : lines;

        if (dataLines.Length == 0)
            return 0;

        var columns = ParseCsvLine(headerLine ?? dataLines[0], delimiter, quoteChar);

        if (createTable)
        {
            var columnDefs = columns.Select(c => $"\"{c}\" TEXT").ToArray();
            connection.Execute($"CREATE TABLE IF NOT EXISTS \"{tableName}\" ({string.Join(", ", columnDefs)})");
        }

        var inserted = 0;
        var sb = new StringBuilder($"INSERT INTO \"{tableName}\" ({string.Join(", ", columns.Select(c => $"\"{c}\""))}) VALUES ({string.Join(", ", columns.Select((_, i) => "@v" + i))})");
        var insertSql = sb.ToString();

        connection.BeginTransaction();
        {
            try
            {
                foreach (var line in dataLines)
                {
                    var values = ParseCsvLine(line, delimiter, quoteChar);
                    if (values.Length != columns.Length)
                        Array.Resize(ref values, columns.Length);

                    connection.Execute(insertSql, values.Cast<object?>().ToArray());
                    inserted++;

                    if (inserted % batchSize == 0)
                    {
                        connection.Commit();
                        connection.BeginTransaction();
                    }
                }

                connection.Commit();
            }
            catch
            {
                connection.Rollback();
                throw;
            }
        }

        return inserted;
    }

    #endregion

    #region Helper Methods

    private static string[] ParseCsvLine(string line, char delimiter, char quoteChar)
    {
        var result = new List<string>();
        var sb = new StringBuilder();
        bool inQuotes = false;

        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];

            if (c == quoteChar)
            {
                if (inQuotes && i + 1 < line.Length && line[i + 1] == quoteChar)
                {
                    sb.Append(quoteChar);
                    i++;
                }
                else
                {
                    inQuotes = !inQuotes;
                }
            }
            else if (c == delimiter && !inQuotes)
            {
                result.Add(sb.ToString());
                sb.Clear();
            }
            else
            {
                sb.Append(c);
            }
        }

        result.Add(sb.ToString());
        return result.ToArray();
    }

    private static IEnumerable<string> SplitSqlStatements(string sql)
    {
        var start = 0;
        for (var i = 0; i < sql.Length; i++)
        {
            if (sql[i] != ';') continue;
            var candidate = sql[start..(i + 1)];
            if (RawApi.sqlite3_complete(candidate) == 0) continue;
            yield return candidate;
            start = i + 1;
        }

        var remaining = sql[start..].Trim();
        if (remaining.Length > 0 && RawApi.sqlite3_complete(remaining + "\n;") != 0)
            yield return remaining;
    }

    private static string InferSqlType(JsonElement element)
    {
        return element.ValueKind switch
        {
            JsonValueKind.String => "TEXT",
            JsonValueKind.Number => element.TryGetInt64(out _) ? "INTEGER" : "REAL",
            JsonValueKind.True or JsonValueKind.False => "INTEGER",
            JsonValueKind.Null => "TEXT",
            JsonValueKind.Array => "TEXT", // JSON array stored as JSON text
            JsonValueKind.Object => "TEXT", // JSON object stored as JSON text
            _ => "TEXT"
        };
    }

    private static object? SerializeJsonValue(JsonElement element)
    {
        return element.ValueKind switch
        {
            JsonValueKind.String => element.GetString(),
            JsonValueKind.Number => element.TryGetInt64(out var l) ? l : element.GetDouble(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Null => null,
            _ => element.GetRawText()
        };
    }

    #endregion
}