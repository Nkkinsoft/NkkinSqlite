using System.Text;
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
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace NkkinSqlite;

/// <summary>
/// Provides R-Tree extension support for SQLite.
/// R-Tree is a spatial index for efficient spatial/geometric queries.
/// </summary>
public static class RTreeExtensions
{
    /// <summary>
    /// Registers R-Tree extension functions with the SQLite connection.
    /// </summary>
    /// <param name="connection">The SQLite connection.</param>
    /// <exception cref="NotSupportedException">Thrown if R-Tree extension is not available.</exception>
    public static void RegisterRTreeFunctions(SQLiteConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);

        try
        {
            connection.Execute("CREATE VIRTUAL TABLE IF NOT EXISTS temp_rtree_test USING rtree(id, minX, maxX, minY, maxY)");
            connection.Execute("DROP TABLE temp_rtree_test");
        }
        catch (SQLiteException ex) when (ex.Result == Result.Error && ex.Message.Contains("no such module"))
        {
            throw new NotSupportedException(
                "SQLite R-Tree extension is not available. " +
                "Ensure SQLite is compiled with R-Tree extension (enabled by default in modern SQLite builds).",
                ex);
        }
    }

    /// <summary>
    /// Checks if R-Tree extension is available.
    /// </summary>
    public static bool IsRTreeAvailable(SQLiteConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);

        try
        {
            connection.Execute("CREATE VIRTUAL TABLE IF NOT EXISTS temp_rtree_test USING rtree(id, minX, maxX, minY, maxY)");
            connection.Execute("DROP TABLE temp_rtree_test");
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Creates an R-Tree virtual table for 2D spatial indexing.
    /// </summary>
    /// <param name="connection">The SQLite connection.</param>
    /// <param name="tableName">The name of the R-Tree table.</param>
    /// <param name="dimensions">Number of dimensions (typically 2 for 2D).</param>
    public static void CreateRTreeTable(
        SQLiteConnection connection,
        string tableName,
        int dimensions = 2)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(tableName);

        if (dimensions < 2)
            throw new ArgumentException("R-Tree requires at least 2 dimensions", nameof(dimensions));

        var sb = new StringBuilder($"CREATE VIRTUAL TABLE \"{tableName}\" USING rtree(");
        sb.Append("id");

        // Add coordinate columns: minX, maxX, minY, maxY, ...
        for (int d = 0; d < dimensions; d++)
        {
            var dimChar = (char)('X' + d);
            sb.Append($", min{dimChar}, max{dimChar}");
        }

        sb.Append(")");

        connection.Execute(sb.ToString());
    }

    /// <summary>
    /// Inserts a bounding box into the R-Tree.
    /// </summary>
    /// <param name="connection">The SQLite connection.</param>
    /// <param name="tableName">The R-Tree table name.</param>
    /// <param name="id">The ID of the item.</param>
    /// <param name="bounds">Array of bounds: [minX, maxX, minY, maxY, ...].</param>
    /// <returns>The ID of the inserted row.</returns>
    public static long InsertBoundingBox(
        this SQLiteConnection connection,
        string tableName,
        long id,
        params double[] bounds)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(tableName);

        if (bounds.Length % 2 != 0)
            throw new ArgumentException("Bounds must be provided as min/max pairs", nameof(bounds));

        var expectedCoords = 2 * (bounds.Length / 2); // This is wrong, let me fix

        // Actually bounds should be pairs: minX, maxX, minY, maxY, ...
        // So for 2D: 4 values (minX, maxX, minY, maxY)
        // For 3D: 6 values (minX, maxX, minY, maxY, minZ, maxZ)
        // Total = 2 * dimensions

        // Actually the R-Tree format is: id, minX, maxX, minY, maxY, minZ, maxZ, ...
        // So for 2D: 5 values total (id, minX, maxX, minY, maxY)

        var sb2 = new StringBuilder($"INSERT INTO \"{tableName}\" (id");
        var values = new List<object> { id };

        for (int d = 0; d < bounds.Length / 2; d++)
        {
            var dimChar = (char)('X' + d);
            sb2.Append($", min{dimChar}, max{dimChar}");
            values.Add(bounds[d * 2]);     // min
            values.Add(bounds[d * 2 + 1]); // max
        }

        sb2.Append(") VALUES (").AppendJoin(", ", Enumerable.Repeat("?", values.Count)).Append(")");
        var sql = sb2.ToString();

        var args = values.ToArray();
        connection.Execute(sql, args);
        return id;
    }

    /// <summary>
    /// Inserts a 2D bounding box into the R-Tree.
    /// </summary>
    public static long InsertBoundingBox2D(
        this SQLiteConnection connection,
        string tableName,
        long id,
        double minX, double maxX,
        double minY, double maxY)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(tableName);

        if (minX > maxX) throw new ArgumentException("minX must be <= maxX");
        if (minY > maxY) throw new ArgumentException("minY must be <= maxY");

        var sql = $"INSERT INTO \"{tableName}\" (id, minX, maxX, minY, maxY) VALUES (?, ?, ?, ?, ?)";
        connection.Execute(sql, id, minX, maxX, minY, maxY);
        return id;
    }

    /// <summary>
    /// Inserts a 3D bounding box into the R-Tree.
    /// </summary>
    public static long InsertBoundingBox3D(
        this SQLiteConnection connection,
        string tableName,
        long id,
        double minX, double maxX,
        double minY, double maxY,
        double minZ, double maxZ)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(tableName);

        if (minX > maxX) throw new ArgumentException("minX must be <= maxX");
        if (minY > maxY) throw new ArgumentException("minY must be <= maxY");
        if (minZ > maxZ) throw new ArgumentException("minZ must be <= maxZ");

        var sql = $"INSERT INTO \"{tableName}\" (id, minX, maxX, minY, maxY, minZ, maxZ) VALUES (?, ?, ?, ?, ?, ?, ?)";
        connection.Execute(sql, id, minX, maxX, minY, maxY, minZ, maxZ);
        return id;
    }

    /// <summary>
    /// Queries all bounding boxes that intersect with the given rectangle (2D).
    /// </summary>
    public static List<long> QueryIntersect2D(
        this SQLiteConnection connection,
        string tableName,
        double minX, double maxX,
        double minY, double maxY)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(tableName);

        var sql = $@"SELECT id FROM ""{tableName}""
                     WHERE maxX >= ? AND minX <= ?
                     AND maxY >= ? AND minY <= ?";

        return connection.QueryScalars<long>(sql, minX, maxX, minY, maxY).ToList();
    }

    /// <summary>
    /// Queries all bounding boxes that contain the given point (2D).
    /// </summary>
    public static List<long> QueryContainingPoint2D(
        this SQLiteConnection connection,
        string tableName,
        double x, double y)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(tableName);

        var sql = $@"SELECT id FROM ""{tableName}""
                     WHERE minX <= ? AND maxX >= ?
                     AND minY <= ? AND maxY >= ?";

        return connection.QueryScalars<long>(sql, x, x, y, y).ToList();
    }

    /// <summary>
    /// Queries all bounding boxes within distance of a point (using bounding box approximation).
    /// </summary>
    public static List<long> QueryNearPoint2D(
        this SQLiteConnection connection,
        string tableName,
        double x, double y,
        double radius)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(tableName);

        var sql = $@"SELECT id FROM ""{tableName}""
                     WHERE minX <= ? AND maxX >= ?
                     AND minY <= ? AND maxY >= ?";

        return connection.QueryScalars<long>(sql, x + radius, x - radius, y + radius, y - radius).ToList();
    }

    /// <summary>
    /// Deletes a bounding box from the R-Tree.
    /// </summary>
    public static int DeleteBoundingBox(
        this SQLiteConnection connection,
        string tableName,
        long id)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(tableName);

        return connection.Execute($"DELETE FROM \"{tableName}\" WHERE id = ?", id);
    }

    /// <summary>
    /// Updates a bounding box in the R-Tree.
    /// </summary>
    public static int UpdateBoundingBox2D(
        this SQLiteConnection connection,
        string tableName,
        long id,
        double minX, double maxX,
        double minY, double maxY)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(tableName);

        if (minX > maxX) throw new ArgumentException("minX must be <= maxX");
        if (minY > maxY) throw new ArgumentException("minY must be <= maxY");

        var sql = $"UPDATE \"{tableName}\" SET minX = ?, maxX = ?, minY = ?, maxY = ? WHERE id = ?";
        return connection.Execute(sql, minX, maxX, minY, maxY, id);
    }

    /// <summary>
    /// Gets the bounding box for a given ID.
    /// </summary>
    public static (double minX, double maxX, double minY, double maxY)? GetBoundingBox2D(
        this SQLiteConnection connection,
        string tableName,
        long id)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(tableName);

        var sql = $@"SELECT minX, maxX, minY, maxY FROM ""{tableName}"" WHERE id = ?";

        var result = connection.Query<dynamic>($@"SELECT minX, maxX, minY, maxY FROM ""{tableName}"" WHERE id = ?", id).FirstOrDefault();

        if (result == null)
            return null;

        return ((double)result.minX, (double)result.maxX, (double)result.minY, (double)result.maxY);
    }

    /// <summary>
    /// Counts the number of entries in the R-Tree.
    /// </summary>
    public static int Count(this SQLiteConnection connection, string tableName)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(tableName);

        return connection.ExecuteScalar<int>($"SELECT COUNT(*) FROM \"{tableName}\"");
    }

    /// <summary>
    /// Gets all IDs in the R-Tree.
    /// </summary>
    public static List<long> GetAllIds(this SQLiteConnection connection, string tableName)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(tableName);

        return connection.QueryScalars<long>($"SELECT id FROM \"{tableName}\"").ToList();
    }

    /// <summary>
    /// Checks if an ID exists in the R-Tree.
    /// </summary>
    public static bool Exists(this SQLiteConnection connection, string tableName, long id)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(tableName);

        return connection.ExecuteScalar<long>($"SELECT COUNT(*) FROM \"{tableName}\" WHERE id = ?", id) > 0;
    }
}