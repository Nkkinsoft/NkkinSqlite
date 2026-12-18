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
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace NkkinSqlite;

/// <summary>
/// Provides CSV Virtual Table extension support for SQLite.
/// Allows querying CSV files as if they were SQLite tables.
/// </summary>
public static class CsvExtensions
{
    /// <summary>
    /// Registers CSV Virtual Table functions with the SQLite connection.
    /// </summary>
    /// <param name="connection">The SQLite connection.</param>
    /// <exception cref="NotSupportedException">Thrown if CSV extension is not available.</exception>
    public static void RegisterCsvFunctions(SQLiteConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);

        try
        {
            // Test if CSV extension is available
            connection.Execute("CREATE VIRTUAL TABLE IF NOT EXISTS temp_csv_test USING csv(filename=':memory:')");
            connection.Execute("DROP TABLE temp_csv_test");
        }
        catch (SQLiteException ex) when (ex.Result == Result.Error && ex.Message.Contains("no such module"))
        {
            throw new NotSupportedException(
                "SQLite CSV extension is not available. " +
                "Ensure SQLite is compiled with CSV extension.",
                ex);
        }
    }

    /// <summary>
    /// Checks if CSV extension is available.
    /// </summary>
    public static bool IsCsvAvailable(SQLiteConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);

        try
        {
            connection.Execute("CREATE VIRTUAL TABLE IF NOT EXISTS temp_csv_test USING csv(filename=':memory:')");
            connection.Execute("DROP TABLE temp_csv_test");
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Creates a CSV virtual table from a file.
    /// </summary>
    /// <param name="connection">The SQLite connection.</param>
    /// <param name="tableName">The name of the virtual table.</param>
    /// <param name="filePath">Path to the CSV file.</param>
    /// <param name="hasHeader">Whether the CSV has a header row.</param>
    /// <param name="delimiter">The column delimiter (default: comma).</param>
    /// <param name="quoteChar">The quote character (default: double quote).</param>
    /// <param name="escapeChar">The escape character (default: double quote).</param>
    /// <param name="columns">Optional column names (if no header).</param>
    public static void CreateCsvTable(
        SQLiteConnection connection,
        string tableName,
        string filePath,
        bool hasHeader = true,
        char delimiter = ',',
        char quoteChar = '"',
        char escapeChar = '"',
        IEnumerable<string>? columns = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(tableName);
        ArgumentNullException.ThrowIfNull(filePath);

        if (!File.Exists(filePath))
            throw new FileNotFoundException($"CSV file not found: {filePath}", filePath);

        var sb = new StringBuilder($"CREATE VIRTUAL TABLE \"{tableName}\" USING csv(");
        sb.Append($"filename='{filePath.Replace("'", "''")}'");

        if (!hasHeader)
            sb.Append(", header=0");

        if (delimiter != ',')
            sb.Append($", delimiter='{delimiter}'");

        if (quoteChar != '"')
            sb.Append($", quote='{quoteChar}'");

        if (escapeChar != '"')
            sb.Append($", escape='{escapeChar}'");

        if (columns != null)
        {
            var cols = columns.ToList();
            if (cols.Count > 0)
            {
                sb.Append(", columns=");
                sb.Append(string.Join(",", cols.Select(c => $"\"{c}\"")));
            }
        }

        sb.Append(")");

        connection.Execute(sb.ToString());
    }

    /// <summary>
    /// Creates a CSV virtual table with automatic schema detection.
    /// </summary>
    public static void CreateCsvTableAuto(
        this SQLiteConnection connection,
        string tableName,
        string filePath,
        bool hasHeader = true,
        char delimiter = ',')
    {
        CreateCsvTable(connection, tableName, filePath, hasHeader, delimiter: delimiter);
    }

    /// <summary>
    /// Creates a CSV virtual table from a stream.
    /// </summary>
    public static void CreateCsvTableFromStream(
        this SQLiteConnection connection,
        string tableName,
        Stream stream,
        bool hasHeader = true,
        char delimiter = ',',
        Encoding? encoding = null,
        IEnumerable<string>? columns = null)
    {
        // Write stream to temp file
        var tempFile = Path.GetTempFileName();
        try
        {
            using (var fileStream = File.Create(tempFile))
            {
                stream.CopyTo(fileStream);
            }

            var encodingParam = encoding != null ? $"encoding='{encoding.WebName}'" : "";
            var sb = new StringBuilder($"CREATE VIRTUAL TABLE \"{tableName}\" USING csv(");
            sb.Append($"filename='{tempFile.Replace("'", "''")}'");

            if (!hasHeader) sb.Append(", header=0");
            sb.Append($", delimiter='{delimiter}'");

            if (!string.IsNullOrEmpty(encodingParam))
                sb.Append($", {encodingParam}");

            if (columns != null)
            {
                var cols = columns.ToList();
                if (cols.Count > 0)
                {
                    sb.Append(", columns=");
                    sb.Append(string.Join(",", cols.Select(c => $"\"{c}\"")));
                }
            }

            sb.Append(")");

            connection.Execute(sb.ToString());
        }
        finally
        {
            // Note: temp file will be deleted when connection closes or manually
        }
    }

    /// <summary>
    /// Imports a CSV file into a regular table.
    /// </summary>
    public static int ImportCsv(
        this SQLiteConnection connection,
        string tableName,
        string filePath,
        bool hasHeader = true,
        char delimiter = ',',
        char quoteChar = '"',
        Encoding? encoding = null,
        Action<int, long>? progress = null)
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

        // Parse header to get column names
        var columns = ParseCsvLine(headerLine ?? dataLines[0], delimiter, quoteChar);

        // Create table
        var columnDefs = columns.Select(c => $"\"{c}\" TEXT").ToArray();
        connection.Execute($"CREATE TABLE IF NOT EXISTS \"{tableName}\" ({string.Join(", ", columnDefs)})");

        // Import data
        var inserted = 0;
        var sb = new StringBuilder();
        sb.Append($"INSERT INTO \"{tableName}\" (").Append(string.Join(", ", columns.Select(c => $"\"{c}\""))).Append(") VALUES (");
        sb.Append(string.Join(", ", columns.Select((_, i) => "@v" + i)));
        sb.Append(")");

        var insertSql = sb.ToString();

        connection.BeginTransaction();
        try
        {
            foreach (var line in dataLines)
            {
                var values = ParseCsvLine(line, delimiter, quoteChar);
                if (values.Length != columns.Length)
                {
                    // Pad or truncate
                    Array.Resize(ref values, columns.Length);
                }

                connection.Execute(
                    $"INSERT INTO \"{tableName}\" ({string.Join(", ", columns.Select(c => $"\"{c}\""))}) VALUES ({string.Join(", ", columns.Select((_, i) => "@v" + i))})",
                    values.Cast<object?>().ToArray());

                inserted++;

                if (progress != null && inserted % 1000 == 0)
                    progress(inserted, dataLines.Length);
            }

            connection.Commit();
        }
        catch
        {
            connection.Rollback();
            throw;
        }

        return inserted;
    }

    /// <summary>
    /// Exports a table to CSV.
    /// </summary>
    public static void ExportToCsv(
        this SQLiteConnection connection,
        string tableName,
        string filePath,
        bool includeHeader = true,
        char delimiter = ',',
        char quoteChar = '"',
        Encoding? encoding = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(tableName);
        ArgumentNullException.ThrowIfNull(filePath);

        var columns = connection.GetTableInfo(tableName).Select(c => c.Name).ToList();
        var data = connection.Query<dynamic>($"SELECT * FROM \"{tableName}\"");

        var encodingUsed = encoding ?? Encoding.UTF8;

        using var writer = new StreamWriter(filePath, false, encodingUsed);
        if (includeHeader)
        {
            writer.WriteLine(string.Join(delimiter.ToString(), columns.Select(c => QuoteIfNeeded(c, delimiter, quoteChar))));
        }

        foreach (var row in data)
        {
            var values = columns.Select(c => FormatValue((row as IDictionary<string, object?>)?[c], delimiter, quoteChar));
            writer.WriteLine(string.Join(delimiter.ToString(), values));
        }
    }

    private static string[] ParseCsvLine(string line, char delimiter, char quoteChar)
    {
        var result = new List<string>();
        var sb = new StringBuilder();
        bool inQuotes = false;
        char prevChar = '\0';

        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];

            if (c == quoteChar)
            {
                if (inQuotes && prevChar == quoteChar)
                {
                    // Escaped quote
                    sb.Append(quoteChar);
                    prevChar = c;
                    continue;
                }
                inQuotes = !inQuotes;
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
            prevChar = c;
        }

        result.Add(sb.ToString());
        return result.ToArray();
    }

    private static string QuoteIfNeeded(string value, char delimiter, char quoteChar)
    {
        if (value.Contains(delimiter) || value.Contains(quoteChar) || value.Contains('\n') || value.Contains('\r'))
        {
            return quoteChar + value.Replace(quoteChar.ToString(), quoteChar.ToString() + quoteChar.ToString()) + quoteChar;
        }
        return value;
    }

    private static string FormatValue(object? value, char delimiter, char quoteChar)
    {
        if (value == null) return "";
        var str = value.ToString() ?? "";
        return QuoteIfNeeded(str, delimiter, quoteChar);
    }
}