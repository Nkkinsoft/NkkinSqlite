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

using System.Linq.Expressions;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace NkkinSqlite;

/// <summary>How vector similarity is measured.</summary>
public enum SQLiteVectorMetric
{
    /// <summary>Cosine similarity (−1 to 1, higher is closer); <c>vec_cosine</c>.</summary>
    Cosine,

    /// <summary>Dot product (higher is closer; equals cosine for normalized vectors); <c>vec_dot</c>.</summary>
    DotProduct,

    /// <summary>Euclidean distance (lower is closer); <c>vec_l2</c>.</summary>
    Euclidean,
}

/// <summary>
/// Embedding / vector search on plain SQLite: vectors are stored as BLOBs of little-endian float32 values and
/// compared by SIMD SQL functions (<c>vec_cosine</c>, <c>vec_dot</c>, <c>vec_l2</c>) implemented in managed code.
/// </summary>
/// <remarks>
/// <para>
/// Search is an exact scan (no approximate index), which handles tens to hundreds of thousands of vectors in
/// milliseconds; combine it with a LINQ filter to scan fewer rows. For millions of vectors use a dedicated extension
/// such as sqlite-vec.
/// </para>
/// <code>
/// db.EnableVectorFunctions();
/// db.Insert(new Doc { Text = "…", Embedding = SQLiteVector.ToBlob(embedding) });
/// var hits = db.VectorSearch&lt;Doc&gt;(d =&gt; d.Embedding, queryEmbedding, k: 5, filter: d =&gt; d.Lang == "en");
/// </code>
/// </remarks>
public static unsafe class SQLiteVector
{
    /// <summary>Encodes a vector as a BLOB (little-endian float32).</summary>
    public static byte[] ToBlob(ReadOnlySpan<float> vector) => MemoryMarshal.AsBytes(vector).ToArray();

    /// <summary>Decodes a BLOB written by <see cref="ToBlob"/>.</summary>
    public static float[] FromBlob(ReadOnlySpan<byte> blob)
    {
        if (blob.Length % sizeof(float) != 0)
            throw new ArgumentException("A vector BLOB must hold whole float32 values.", nameof(blob));
        return MemoryMarshal.Cast<byte, float>(blob).ToArray();
    }

    /// <summary>Cosine similarity of two vectors of equal length.</summary>
    public static float Cosine(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        CheckLengths(a, b);
        float dot = 0, na = 0, nb = 0;
        var i = 0;
        if (Vector.IsHardwareAccelerated && a.Length >= Vector<float>.Count)
        {
            Vector<float> vd = default, va = default, vb = default;
            var width = Vector<float>.Count;
            for (; i <= a.Length - width; i += width)
            {
                var x = new Vector<float>(a[i..]);
                var y = new Vector<float>(b[i..]);
                vd += x * y;
                va += x * x;
                vb += y * y;
            }
            dot = Vector.Sum(vd);
            na = Vector.Sum(va);
            nb = Vector.Sum(vb);
        }
        for (; i < a.Length; i++)
        {
            dot += a[i] * b[i];
            na += a[i] * a[i];
            nb += b[i] * b[i];
        }
        var denominator = MathF.Sqrt(na) * MathF.Sqrt(nb);
        return denominator == 0 ? 0 : dot / denominator;
    }

    /// <summary>Dot product of two vectors of equal length.</summary>
    public static float Dot(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        CheckLengths(a, b);
        float dot = 0;
        var i = 0;
        if (Vector.IsHardwareAccelerated && a.Length >= Vector<float>.Count)
        {
            Vector<float> vd = default;
            var width = Vector<float>.Count;
            for (; i <= a.Length - width; i += width)
                vd += new Vector<float>(a[i..]) * new Vector<float>(b[i..]);
            dot = Vector.Sum(vd);
        }
        for (; i < a.Length; i++)
            dot += a[i] * b[i];
        return dot;
    }

    /// <summary>Euclidean distance between two vectors of equal length.</summary>
    public static float Euclidean(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        CheckLengths(a, b);
        float sum = 0;
        var i = 0;
        if (Vector.IsHardwareAccelerated && a.Length >= Vector<float>.Count)
        {
            Vector<float> vs = default;
            var width = Vector<float>.Count;
            for (; i <= a.Length - width; i += width)
            {
                var d = new Vector<float>(a[i..]) - new Vector<float>(b[i..]);
                vs += d * d;
            }
            sum = Vector.Sum(vs);
        }
        for (; i < a.Length; i++)
        {
            var d = a[i] - b[i];
            sum += d * d;
        }
        return MathF.Sqrt(sum);
    }

    private static void CheckLengths(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        if (a.Length != b.Length)
            throw new ArgumentException($"Vectors have different lengths ({a.Length} and {b.Length}).");
    }

    /// <summary>Registers <c>vec_cosine</c>, <c>vec_dot</c> and <c>vec_l2</c> on a connection.</summary>
    internal static void Register(SQLiteConnection connection)
    {
        var db = connection.DbPtr;
        if (db == IntPtr.Zero)
            throw new NotSupportedException("Vector functions need the native fast path (the e_sqlite3 library used by the interop layer).");
        const int flags = NativeFast.SQLITE_UTF8 | NativeFast.SQLITE_DETERMINISTIC | NativeFast.SQLITE_INNOCUOUS;
        Create(db, "vec_cosine"u8, flags, &CosineFunction);
        Create(db, "vec_dot"u8, flags, &DotFunction);
        Create(db, "vec_l2"u8, flags, &EuclideanFunction);

        static void Create(IntPtr db, ReadOnlySpan<byte> name, int flags, delegate* unmanaged[Cdecl]<IntPtr, int, IntPtr*, void> function)
        {
            Span<byte> z = stackalloc byte[name.Length + 1];
            name.CopyTo(z);
            z[^1] = 0;
            int rc;
            fixed (byte* p = z)
                rc = NativeFast.sqlite3_create_function_v2(db, p, 2, flags, IntPtr.Zero, function, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            if (rc != RawApi.SQLITE_OK)
                throw new SQLiteException((Result)rc, NativeFast.ErrorMessage(db));
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void CosineFunction(IntPtr context, int argc, IntPtr* argv) => Evaluate(context, argv, SQLiteVectorMetric.Cosine);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void DotFunction(IntPtr context, int argc, IntPtr* argv) => Evaluate(context, argv, SQLiteVectorMetric.DotProduct);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void EuclideanFunction(IntPtr context, int argc, IntPtr* argv) => Evaluate(context, argv, SQLiteVectorMetric.Euclidean);

    private const int SQLITE_NULL = 5;

    private static void Evaluate(IntPtr context, IntPtr* argv, SQLiteVectorMetric metric)
    {
        try
        {
            if (NativeFast.sqlite3_value_type(argv[0]) == SQLITE_NULL || NativeFast.sqlite3_value_type(argv[1]) == SQLITE_NULL)
            {
                NativeFast.sqlite3_result_null(context);
                return;
            }
            // sqlite3_value_blob before sqlite3_value_bytes: the documented order that avoids a conversion.
            var pa = NativeFast.sqlite3_value_blob(argv[0]);
            var la = NativeFast.sqlite3_value_bytes(argv[0]);
            var pb = NativeFast.sqlite3_value_blob(argv[1]);
            var lb = NativeFast.sqlite3_value_bytes(argv[1]);
            if (la != lb || la % sizeof(float) != 0)
            {
                NativeFast.ResultError(context, "vector BLOBs must have the same length and hold float32 values"u8);
                return;
            }
            var a = new ReadOnlySpan<float>(pa, la / sizeof(float));
            var b = new ReadOnlySpan<float>(pb, lb / sizeof(float));
            NativeFast.sqlite3_result_double(context, metric switch
            {
                SQLiteVectorMetric.Cosine => Cosine(a, b),
                SQLiteVectorMetric.DotProduct => Dot(a, b),
                _ => Euclidean(a, b),
            });
        }
        catch
        {
            NativeFast.ResultError(context, "vector function failed"u8); // exceptions must not cross into native code
        }
    }

    internal static string FunctionName(SQLiteVectorMetric metric) => metric switch
    {
        SQLiteVectorMetric.Cosine => "vec_cosine",
        SQLiteVectorMetric.DotProduct => "vec_dot",
        SQLiteVectorMetric.Euclidean => "vec_l2",
        _ => throw new ArgumentOutOfRangeException(nameof(metric)),
    };
}

public sealed partial class SQLiteConnection
{
    /// <summary>
    /// Registers the vector SQL functions <c>vec_cosine(a, b)</c>, <c>vec_dot(a, b)</c> and <c>vec_l2(a, b)</c> on
    /// this connection; see <see cref="SQLiteVector"/>.
    /// </summary>
    public void EnableVectorFunctions()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        SQLiteVector.Register(this);
    }

    /// <summary>
    /// Returns the <paramref name="k"/> rows whose vector column is closest to <paramref name="query"/>, best first,
    /// with their score (similarity for cosine/dot product, distance for Euclidean).
    /// Requires <see cref="EnableVectorFunctions"/>.
    /// </summary>
    /// <param name="vector">The BLOB property holding each row's vector.</param>
    /// <param name="query">The query vector.</param>
    /// <param name="k">How many rows to return.</param>
    /// <param name="metric">The similarity measure.</param>
    /// <param name="filter">An optional LINQ predicate that limits the rows compared.</param>
    public List<(T Item, double Score)> VectorSearch<T>(
        Expression<Func<T, byte[]?>> vector,
        ReadOnlySpan<float> query,
        int k,
        SQLiteVectorMetric metric = SQLiteVectorMetric.Cosine,
        Expression<Func<T, bool>>? filter = null)
        where T : new()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(vector);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(k);

        var mapping = GetMapping<T>();
        var member = vector.Body as MemberExpression ?? throw new ArgumentException("Select a property, e.g. x => x.Embedding.", nameof(vector));
        var column = mapping.FindColumnWithPropertyName(member.Member.Name)
            ?? throw new ArgumentException($"'{member.Member.Name}' is not a mapped column of {mapping.TableName}.", nameof(vector));

        List<LambdaExpression> wheres = filter == null ? [] : [filter];
        var template = QueryTranslator.Translate(mapping, QueryKind.Select, wheres, []);
        var function = SQLiteVector.FunctionName(metric);
        var quoted = "\"" + column.Name.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
        var sql = new StringBuilder(template.Sql.Length + 96)
            .Append("select *, ").Append(function).Append('(').Append(quoted).Append(", ?) as \"__score\"")
            .Append(template.Sql, "select *".Length, template.Sql.Length - "select *".Length)
            .Append(wheres.Count == 0 ? " where " : " and ").Append(quoted).Append(" is not null")
            .Append(" order by \"__score\"").Append(metric == SQLiteVectorMetric.Euclidean ? " asc" : " desc")
            .Append(" limit ").Append(k)
            .ToString();

        var filterArgs = template.EvaluateArgs(wheres, this);
        var statement = AcquireStatement(sql);
        try
        {
            statement.HasBindings = true;
            BindValue(statement, 1, MemoryMarshal.AsBytes(query).ToArray());
            for (var i = 0; i < filterArgs.Length; i++)
                BindValue(statement, i + 2, filterArgs[i]);

            var results = new List<(T, double)>(k);
            RowMaterializer? materializer = null;
            int scoreIndex = -1, result;
            while ((result = Step(statement)) == RawApi.SQLITE_ROW)
            {
                materializer ??= RowMaterializer.Get(mapping, statement, this);
                if (scoreIndex < 0)
                {
                    scoreIndex = (statement.Ptr != IntPtr.Zero
                        ? NativeFast.sqlite3_column_count(statement.Ptr)
                        : RawApi.sqlite3_column_count(statement.Handle)) - 1;
                }
                results.Add(((T)materializer.Read(statement, this), ReadScalar<double>(statement, scoreIndex)));
            }
            if (result != RawApi.SQLITE_DONE)
                throw CreateStepException(result);
            return results;
        }
        finally
        {
            ReleaseStatement(statement);
        }
    }
}
