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
using System.Buffers;
using System.Buffers.Text;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace NkkinSqlite;

/// <summary>
/// Provides JSON/JSON1 extension functions for SQLite.
/// Requires SQLite compiled with JSON1 extension (enabled by default in modern SQLite builds).
/// </summary>
public static class JsonExtensions
{
    /// <summary>
    /// Registers JSON1 extension functions with the SQLite connection.
    /// Call this after opening a connection to enable JSON functions.
    /// </summary>
    /// <param name="connection">The SQLite connection.</param>
    /// <exception cref="NotSupportedException">Thrown if JSON1 extension is not available.</exception>
    public static void RegisterJsonFunctions(SQLiteConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);

        // Test if JSON1 extension is available
        try
        {
            connection.ExecuteScalar<string>("SELECT json('{}')");
        }
        catch (SQLiteException ex) when (ex.Result == Result.Error && ex.Message.Contains("no such function"))
        {
            throw new NotSupportedException(
                "SQLite JSON1 extension is not available. " +
                "Ensure SQLite is compiled with JSON1 extension (enabled by default in SQLite 3.38.0+).",
                ex);
        }
    }

    /// <summary>
    /// Checks if JSON1 extension is available on the current SQLite build.
    /// </summary>
    /// <param name="connection">The SQLite connection.</param>
    /// <returns>True if JSON1 extension is available.</returns>
    public static bool IsJson1Available(SQLiteConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);

        try
        {
            connection.ExecuteScalar<string>("SELECT json('{}')");
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Creates a JSON object from key-value pairs.
    /// </summary>
    /// <param name="connection">The SQLite connection.</param>
    /// <param name="keyValuePairs">Key-value pairs as alternating key, value arguments.</param>
    /// <returns>JSON object string.</returns>
    public static string JsonObject(SQLiteConnection connection, params object?[] keyValuePairs)
    {
        ArgumentNullException.ThrowIfNull(connection);

        if (keyValuePairs.Length % 2 != 0)
            throw new ArgumentException("Key-value pairs must be provided in pairs", nameof(keyValuePairs));

        var sb = new StringBuilder("SELECT json_object(");
        for (int i = 0; i < keyValuePairs.Length; i += 2)
        {
            if (i > 0) sb.Append(", ");
            sb.Append("@k").Append(i / 2).Append(", @v").Append(i / 2);
        }
        sb.Append(")");

        var args = new object[keyValuePairs.Length];
        keyValuePairs.CopyTo(args, 0);
        return connection.ExecuteScalar<string>(sb.ToString(), args);
    }

    /// <summary>
    /// Creates a JSON array from values.
    /// </summary>
    /// <param name="connection">The SQLite connection.</param>
    /// <param name="values">Values to include in the array.</param>
    /// <returns>JSON array string.</returns>
    public static string JsonArray(SQLiteConnection connection, params object?[] values)
    {
        ArgumentNullException.ThrowIfNull(connection);

        var sb = new StringBuilder("SELECT json_array(");
        for (int i = 0; i < values.Length; i++)
        {
            if (i > 0) sb.Append(", ");
            sb.Append("@v").Append(i);
        }
        sb.Append(")");

        return connection.ExecuteScalar<string>(sb.ToString(), values);
    }

    /// <summary>
    /// Extracts a value from JSON using a path.
    /// </summary>
    /// <param name="connection">The SQLite connection.</param>
    /// <param name="json">The JSON string.</param>
    /// <param name="path">The JSON path (e.g., '$.store.book[0].author').</param>
    /// <returns>The extracted value as JSON.</returns>
    public static string JsonExtract(SQLiteConnection connection, string json, string path)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(path);

        return connection.ExecuteScalar<string>("SELECT json_extract(@json, @path)", json, path);
    }

    /// <summary>
    /// Extracts a scalar value from JSON using a path.
    /// </summary>
    /// <typeparam name="T">The type to extract.</typeparam>
    /// <param name="connection">The SQLite connection.</param>
    /// <param name="json">The JSON string.</param>
    /// <param name="path">The JSON path.</param>
    /// <returns>The extracted value.</returns>
    public static T? JsonExtract<T>(SQLiteConnection connection, string json, string path)
        where T : struct
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(path);

        return connection.ExecuteScalar<T>("SELECT json_extract(@json, @path)", json, path);
    }

    /// <summary>
    /// Extracts a string value from JSON using a path.
    /// </summary>
    /// <param name="connection">The SQLite connection.</param>
    /// <param name="json">The JSON string.</param>
    /// <param name="path">The JSON path.</param>
    /// <returns>The extracted string value, or null if not found or not a string.</returns>
    public static string? JsonExtractString(SQLiteConnection connection, string json, string path)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(path);

        return connection.ExecuteScalar<string>("SELECT json_extract(@json, @path)", json, path);
    }

    /// <summary>
    /// Sets a value in JSON at the specified path.
    /// </summary>
    /// <param name="connection">The SQLite connection.</param>
    /// <param name="json">The JSON string.</param>
    /// <param name="path">The JSON path.</param>
    /// <param name="value">The value to set.</param>
    /// <returns>Modified JSON string.</returns>
    public static string JsonSet(SQLiteConnection connection, string json, string path, object? value)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(path);

        return connection.ExecuteScalar<string>("SELECT json_set(@json, @path, @value)", json, path, value);
    }

    /// <summary>
    /// Inserts a value into JSON at the specified path.
    /// </summary>
    /// <param name="connection">The SQLite connection.</param>
    /// <param name="json">The JSON string.</param>
    /// <param name="path">The JSON path.</param>
    /// <param name="value">The value to insert.</param>
    /// <returns>Modified JSON string.</returns>
    public static string JsonInsert(SQLiteConnection connection, string json, string path, object? value)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(path);

        return connection.ExecuteScalar<string>("SELECT json_insert(@json, @path, @value)", json, path, value);
    }

    /// <summary>
    /// Replaces a value in JSON at the specified path.
    /// </summary>
    /// <param name="connection">The SQLite connection.</param>
    /// <param name="json">The JSON string.</param>
    /// <param name="path">The JSON path.</param>
    /// <param name="value">The value to replace with.</param>
    /// <returns>Modified JSON string.</returns>
    public static string JsonReplace(SQLiteConnection connection, string json, string path, object? value)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(path);

        return connection.ExecuteScalar<string>("SELECT json_replace(@json, @path, @value)", json, path, value);
    }

    /// <summary>
    /// Removes a value from JSON at the specified path.
    /// </summary>
    /// <param name="connection">The SQLite connection.</param>
    /// <param name="json">The JSON string.</param>
    /// <param name="path">The JSON path.</param>
    /// <returns>Modified JSON string.</returns>
    public static string JsonRemove(SQLiteConnection connection, string json, string path)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(path);

        return connection.ExecuteScalar<string>("SELECT json_remove(@json, @path)", json, path);
    }

    /// <summary>
    /// Gets the type of a JSON value at the specified path.
    /// </summary>
    /// <param name="connection">The SQLite connection.</param>
    /// <param name="json">The JSON string.</param>
    /// <param name="path">The JSON path.</param>
    /// <returns>The type name: 'null', 'integer', 'real', 'text', 'array', 'object'.</returns>
    public static string JsonType(SQLiteConnection connection, string json, string path)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(path);

        return connection.ExecuteScalar<string>("SELECT json_type(@json, @path)", json, path);
    }

    /// <summary>
    /// Gets the length of a JSON array or object.
    /// </summary>
    /// <param name="connection">The SQLite connection.</param>
    /// <param name="json">The JSON string.</param>
    /// <param name="path">The JSON path (optional, defaults to root).</param>
    /// <returns>The length, or 0 if not an array/object.</returns>
    public static long JsonArrayLength(SQLiteConnection connection, string json, string path = "$")
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(path);

        return connection.ExecuteScalar<long>("SELECT json_array_length(@json, @path)", json, path);
    }

    /// <summary>
    /// Checks if a JSON path exists.
    /// </summary>
    /// <param name="connection">The SQLite connection.</param>
    /// <param name="json">The JSON string.</param>
    /// <param name="path">The JSON path.</param>
    /// <returns>True if the path exists.</returns>
    public static bool JsonExists(SQLiteConnection connection, string json, string path)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(path);

        return connection.ExecuteScalar<long>("SELECT json_valid(@json) AND json_type(@json, @path) IS NOT NULL", json, path) == 1;
    }

    /// <summary>
    /// Validates a JSON string.
    /// </summary>
    /// <param name="connection">The SQLite connection.</param>
    /// <param name="json">The JSON string to validate.</param>
    /// <returns>True if valid JSON.</returns>
    public static bool JsonValid(SQLiteConnection connection, string json)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(json);

        return connection.ExecuteScalar<long>("SELECT json_valid(@json)", json) == 1;
    }

    /// <summary>
    /// Pretty-prints a JSON string.
    /// </summary>
    /// <param name="connection">The SQLite connection.</param>
    /// <param name="json">The JSON string.</param>
    /// <returns>Pretty-printed JSON string.</returns>
    public static string JsonPretty(SQLiteConnection connection, string json)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(json);

        return connection.ExecuteScalar<string>("SELECT json_pretty(@json)", json);
    }

    /// <summary>
    /// Compacts a JSON string (removes whitespace).
    /// </summary>
    /// <param name="connection">The SQLite connection.</param>
    /// <param name="json">The JSON string.</param>
    /// <returns>Compacted JSON string.</returns>
    public static string JsonCompact(SQLiteConnection connection, string json)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(json);

        return connection.ExecuteScalar<string>("SELECT json_compact(@json)", json);
    }

    /// <summary>
    /// Groups values into a JSON object.
    /// </summary>
    /// <param name="connection">The SQLite connection.</param>
    /// <param name="keys">Keys to group by.</param>
    /// <param name="values">Values to group.</param>
    /// <returns>JSON object string.</returns>
    public static string JsonGroupObject(SQLiteConnection connection, IEnumerable<string> keys, IEnumerable<object?> values)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(values);

        var keysList = keys.ToList();
        var valuesList = values.ToList();

        if (keysList.Count != valuesList.Count)
            throw new ArgumentException("Keys and values must have the same count");

        var sb = new StringBuilder("SELECT json_group_object(");
        for (int i = 0; i < keysList.Count; i++)
        {
            if (i > 0) sb.Append(", ");
            sb.Append("@k").Append(i).Append(", @v").Append(i);
        }
        sb.Append(")");

        var args = new object?[keysList.Count * 2];
        for (int i = 0; i < keysList.Count; i++)
        {
            args[i * 2] = keysList[i];
            args[i * 2 + 1] = valuesList[i];
        }

        return connection.ExecuteScalar<string>(sb.ToString(), args);
    }

    /// <summary>
    /// Groups values into a JSON array.
    /// </summary>
    /// <param name="connection">The SQLite connection.</param>
    /// <param name="values">Values to group.</param>
    /// <returns>JSON array string.</returns>
    public static string JsonGroupArray(SQLiteConnection connection, IEnumerable<object?> values)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(values);

        var valuesList = values.ToList();
        var sb = new StringBuilder("SELECT json_group_array(");
        for (int i = 0; i < valuesList.Count; i++)
        {
            if (i > 0) sb.Append(", ");
            sb.Append("@v").Append(i);
        }
        sb.Append(")");

        return connection.ExecuteScalar<string>(sb.ToString(), valuesList.ToArray());
    }

    /// <summary>
    /// Patches a JSON document with another JSON document (RFC 7396).
    /// </summary>
    /// <param name="connection">The SQLite connection.</param>
    /// <param name="target">The target JSON document.</param>
    /// <param name="patch">The patch document.</param>
    /// <returns>Patched JSON document.</returns>
    public static string JsonPatch(SQLiteConnection connection, string target, string patch)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(patch);

        return connection.ExecuteScalar<string>("SELECT json_patch(@target, @patch)", target, patch);
    }
}

/// <summary>
/// JSON path helpers for building JSON paths.
/// </summary>
public static class JsonPath
{
    /// <summary>
    /// Creates a path for an object property.
    /// </summary>
    public static string Property(string path, string propertyName)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(propertyName);

        if (path == "$")
            return "$." + propertyName;
        return path + "." + propertyName;
    }

    /// <summary>
    /// Creates a path for an array element.
    /// </summary>
    public static string Element(string path, int index)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (index < 0)
            throw new ArgumentOutOfRangeException(nameof(index));

        return path + "[" + index + "]";
    }

    /// <summary>
    /// Creates a path for the last element of an array.
    /// </summary>
    public static string LastElement(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return path + "[-1]";
    }

    /// <summary>
    /// Creates a path for appending to an array.
    /// </summary>
    public static string AppendElement(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return path + "[#]";
    }
}