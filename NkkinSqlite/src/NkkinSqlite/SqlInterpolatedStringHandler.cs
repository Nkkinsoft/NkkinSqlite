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

using System.Buffers;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace NkkinSqlite;

/// <summary>
/// Turns an interpolated string into parameterized SQL: every <c>{value}</c> hole becomes a numbered
/// parameter (<c>?1</c>, <c>?2</c>, …) bound with its real type, so user input can never change the SQL text.
/// </summary>
/// <remarks>
/// <para>
/// Used by <see cref="SQLiteConnection.ExecuteSql"/>, <see cref="SQLiteConnection.QuerySql{T}(ref SqlInterpolatedStringHandler)"/> and related methods:
/// <code>
/// var people = db.QuerySql&lt;Person&gt;($"SELECT * FROM Person WHERE Age &gt; {minAge} AND Name LIKE {pattern}");
/// </code>
/// </para>
/// <para>
/// Primitive values, strings, dates, time spans and nullable primitives are stored without boxing; the SQL text is
/// built in a pooled buffer and looked up in the statement cache without allocating a string. Other types are boxed
/// and bound with the same conversion rules as <see cref="SQLiteConnection.Execute(string, object?[])"/>.
/// </para>
/// <para>
/// Identifiers cannot be parameters. Use the <c>:id</c> format to insert a safely quoted identifier:
/// <c>$"SELECT * FROM {tableName:id}"</c> → <c>SELECT * FROM "Table""Name"</c>.
/// </para>
/// </remarks>
[InterpolatedStringHandler]
public ref struct SqlInterpolatedStringHandler
{
    private char[] _chars;
    private int _length;
    private SqlValue[] _args;
    private int _count;

    /// <summary>Creates a handler (called by the compiler).</summary>
    public SqlInterpolatedStringHandler(int literalLength, int formattedCount)
    {
        _chars = ArrayPool<char>.Shared.Rent(Math.Max(16, literalLength + (formattedCount * 4)));
        _args = formattedCount == 0 ? [] : ArrayPool<SqlValue>.Shared.Rent(formattedCount);
        _length = 0;
        _count = 0;
    }

    /// <summary>Appends literal SQL text (called by the compiler).</summary>
    public void AppendLiteral(string value) => Append(value);

    /// <summary>Appends a parameter placeholder and captures <paramref name="value"/> (called by the compiler).</summary>
    public void AppendFormatted<T>(T value)
    {
        if (_count == _args.Length)
            Grow(ref _args, _count + 1);
        _args[_count++] = SqlValue.From(value);

        // Explicitly numbered (?NNN) so that a literal '?' in the text can never shift the parameter indexes.
        Span<char> digits = stackalloc char[11];
        digits[0] = '?';
        _count.TryFormat(digits[1..], out var written, default, CultureInfo.InvariantCulture);
        Append(digits[..(written + 1)]);
    }

    /// <summary>
    /// Appends a value with a format: <c>id</c> inserts a quoted SQL identifier; any other format is ignored and
    /// the value is bound as a parameter.
    /// </summary>
    public void AppendFormatted<T>(T value, string? format)
    {
        if (string.Equals(format, "id", StringComparison.OrdinalIgnoreCase))
        {
            var name = value?.ToString() ?? throw new ArgumentNullException(nameof(value), "Identifier cannot be null.");
            Append("\"");
            Append(name.Replace("\"", "\"\"", StringComparison.Ordinal));
            Append("\"");
            return;
        }
        AppendFormatted(value);
    }

    /// <summary>Gets the parameterized SQL text.</summary>
    internal readonly ReadOnlySpan<char> Sql => _chars.AsSpan(0, _length);

    /// <summary>Gets the captured parameter values, in order.</summary>
    internal readonly ReadOnlySpan<SqlValue> Arguments => _args.AsSpan(0, _count);

    /// <summary>Returns the SQL text and boxed arguments (for tracing and the asynchronous slow path).</summary>
    internal readonly (string Sql, object?[] Args) ToCommand()
    {
        var args = new object?[_count];
        for (var i = 0; i < _count; i++)
            args[i] = _args[i].ToObject();
        return (new string(Sql), args);
    }

    /// <inheritdoc/>
    public override readonly string ToString() => new(Sql);

    /// <summary>Returns the pooled buffers. Called by the consuming method.</summary>
    internal void Dispose()
    {
        var chars = _chars;
        var args = _args;
        this = default;
        if (chars != null)
            ArrayPool<char>.Shared.Return(chars);
        if (args is { Length: > 0 })
            ArrayPool<SqlValue>.Shared.Return(args, clearArray: true);
    }

    private void Append(scoped ReadOnlySpan<char> text)
    {
        if (_length + text.Length > _chars.Length)
            Grow(ref _chars, _length + text.Length);
        text.CopyTo(_chars.AsSpan(_length));
        _length += text.Length;
    }

    private static void Grow<TItem>(ref TItem[] array, int required)
    {
        var bigger = ArrayPool<TItem>.Shared.Rent(Math.Max(required, Math.Max(4, array.Length * 2)));
        array.AsSpan().CopyTo(bigger);
        if (array.Length > 0)
            ArrayPool<TItem>.Shared.Return(array, clearArray: RuntimeHelpers.IsReferenceOrContainsReferences<TItem>());
        array = bigger;
    }
}

/// <summary>Kinds of values captured by <see cref="SqlInterpolatedStringHandler"/>.</summary>
internal enum SqlValueKind : byte
{
    Null,
    Integer,
    Real,
    Text,
    DateTimeTicks,
    TimeSpanTicks,
    Boxed,
}

/// <summary>A captured SQL parameter value; primitives are stored without boxing.</summary>
internal struct SqlValue
{
    public SqlValueKind Kind;
    public long Integer;
    public double Real;
    public object? Reference;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SqlValue From<T>(T value)
    {
        // typeof(T) checks are constant-folded per instantiation, and Unsafe.As avoids boxing.
        if (typeof(T) == typeof(int)) return Int(Unsafe.As<T, int>(ref value));
        if (typeof(T) == typeof(long)) return Int(Unsafe.As<T, long>(ref value));
        if (typeof(T) == typeof(string)) return value is null ? default : new() { Kind = SqlValueKind.Text, Reference = value };
        if (typeof(T) == typeof(double)) return Dbl(Unsafe.As<T, double>(ref value));
        if (typeof(T) == typeof(bool)) return Int(Unsafe.As<T, bool>(ref value) ? 1 : 0);
        if (typeof(T) == typeof(short)) return Int(Unsafe.As<T, short>(ref value));
        if (typeof(T) == typeof(byte)) return Int(Unsafe.As<T, byte>(ref value));
        if (typeof(T) == typeof(sbyte)) return Int(Unsafe.As<T, sbyte>(ref value));
        if (typeof(T) == typeof(ushort)) return Int(Unsafe.As<T, ushort>(ref value));
        if (typeof(T) == typeof(uint)) return Int(Unsafe.As<T, uint>(ref value));
        if (typeof(T) == typeof(ulong)) return Int(unchecked((long)Unsafe.As<T, ulong>(ref value)));
        if (typeof(T) == typeof(float)) return Dbl(Unsafe.As<T, float>(ref value));
        if (typeof(T) == typeof(decimal)) return Dbl((double)Unsafe.As<T, decimal>(ref value));
        if (typeof(T) == typeof(DateTime)) return Date(Unsafe.As<T, DateTime>(ref value));
        if (typeof(T) == typeof(TimeSpan)) return new() { Kind = SqlValueKind.TimeSpanTicks, Integer = Unsafe.As<T, TimeSpan>(ref value).Ticks };
        if (typeof(T) == typeof(DateTimeOffset)) return Int(Unsafe.As<T, DateTimeOffset>(ref value).UtcTicks);
        if (typeof(T) == typeof(int?)) { var n = Unsafe.As<T, int?>(ref value); return n.HasValue ? Int(n.Value) : default; }
        if (typeof(T) == typeof(long?)) { var n = Unsafe.As<T, long?>(ref value); return n.HasValue ? Int(n.Value) : default; }
        if (typeof(T) == typeof(double?)) { var n = Unsafe.As<T, double?>(ref value); return n.HasValue ? Dbl(n.Value) : default; }
        if (typeof(T) == typeof(bool?)) { var n = Unsafe.As<T, bool?>(ref value); return n.HasValue ? Int(n.Value ? 1 : 0) : default; }
        if (typeof(T) == typeof(DateTime?)) { var n = Unsafe.As<T, DateTime?>(ref value); return n.HasValue ? Date(n.Value) : default; }
        return value is null ? default : new() { Kind = SqlValueKind.Boxed, Reference = value };
    }

    // DateTimeKind is kept in Real so text formats containing K/zzz render exactly as the boxed API would.
    private static SqlValue Date(DateTime v) => new() { Kind = SqlValueKind.DateTimeTicks, Integer = v.Ticks, Real = (int)v.Kind };

    /// <summary>Reconstructs a captured <see cref="DateTime"/>.</summary>
    public readonly DateTime AsDateTime() => new(Integer, (DateTimeKind)(int)Real);

    private static SqlValue Int(long v) => new() { Kind = SqlValueKind.Integer, Integer = v };
    private static SqlValue Dbl(double v) => new() { Kind = SqlValueKind.Real, Real = v };

    /// <summary>Boxes the value the way the classic <c>params object[]</c> API would receive it.</summary>
    public readonly object? ToObject() => Kind switch
    {
        SqlValueKind.Null => null,
        SqlValueKind.Integer => Integer,
        SqlValueKind.Real => Real,
        SqlValueKind.DateTimeTicks => AsDateTime(),
        SqlValueKind.TimeSpanTicks => new TimeSpan(Integer),
        _ => Reference,
    };
}
