// Copyright 2024 Nkkin
// Licensed under the Apache License, Version 2.0

namespace NkkinSqlite.Native;

using System;
using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

/// <summary>
/// High-performance UTF-8 string representation for SQLite interop.
/// Zero-allocation wrapper around <see cref="ReadOnlySpan{T}"/> with null-termination guarantee.
/// Optimized for .NET 11 with Span-based APIs and function pointer support.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public readonly ref struct Utf8String
{
    private readonly ReadOnlySpan<byte> _span;

    private Utf8String(ReadOnlySpan<byte> span)
    {
        _span = span;
    }

    /// <summary>
    /// Creates a Utf8String from a managed string. Allocates UTF-8 bytes with null terminator.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Utf8String FromString(string? value)
    {
        if (value is null)
        {
            return default;
        }

        if (value.Length == 0)
        {
            return new Utf8String([0]);
        }

        var byteCount = Encoding.UTF8.GetByteCount(value);
        var bytes = new byte[byteCount + 1];
        Encoding.UTF8.GetBytes(value, bytes);
        bytes[byteCount] = 0;
        return new Utf8String(bytes);
    }

    /// <summary>
    /// Creates a Utf8String from a <see cref="ReadOnlySpan{T}"/> that is already null-terminated.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Utf8String FromNullTerminatedSpan(ReadOnlySpan<byte> span)
    {
        if (span.Length == 0 || span[^1] != 0)
        {
            ThrowArgumentException("Span must be null-terminated");
        }
        return new Utf8String(span);
    }

    /// <summary>
    /// Creates a Utf8String from a pointer to null-terminated UTF-8 data.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static unsafe Utf8String FromPtr(byte* ptr)
    {
        if (ptr == null)
        {
            return default;
        }

        var len = 0;
        while (ptr[len] != 0)
        {
            len++;
        }
        return new Utf8String(new ReadOnlySpan<byte>(ptr, len + 1));
    }

    /// <summary>
    /// Creates a Utf8String from a pointer with explicit length (not including null terminator).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static unsafe Utf8String FromPtrLen(byte* ptr, int len)
    {
        if (ptr == null)
        {
            return default;
        }

        if (ptr[len] != 0)
        {
            ThrowArgumentException("Buffer must be null-terminated at specified length");
        }
        return new Utf8String(new ReadOnlySpan<byte>(ptr, len + 1));
    }

    /// <summary>
    /// Gets a pointer to the underlying UTF-8 data (null-terminated).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public unsafe byte* GetPointer()
    {
        if (_span.Length == 0)
        {
            return null;
        }
        fixed (byte* p = _span)
        {
            return p;
        }
    }

    /// <summary>
    /// Gets the length of the string in bytes (excluding null terminator).
    /// </summary>
    public int Length => _span.Length > 0 ? _span.Length - 1 : 0;

    /// <summary>
    /// Returns true if this represents a null string.
    /// </summary>
    public bool IsNull => _span.Length == 0;

    /// <summary>
    /// Returns true if this represents an empty string (not null).
    /// </summary>
    public bool IsEmpty => _span.Length == 1;

    /// <summary>
    /// Converts to a managed string. Returns null for null strings.
    /// </summary>
    public string? ToStringOrNull()
    {
        if (_span.Length == 0)
        {
            return null;
        }

        unsafe
        {
            fixed (byte* p = _span)
            {
                return Encoding.UTF8.GetString(p, _span.Length - 1);
            }
        }
    }

    /// <summary>
    /// Converts to a managed string. Returns empty string for null strings.
    /// </summary>
    public override string ToString() => ToStringOrNull() ?? string.Empty;

    /// <summary>
    /// Gets the underlying span (including null terminator).
    /// </summary>
    public ReadOnlySpan<byte> Span => _span;

    /// <summary>
    /// Gets the span without the null terminator.
    /// </summary>
    public ReadOnlySpan<byte> ValueSpan => _span.Length > 0 ? _span[..^1] : _span;

    /// <summary>
    /// Implicit conversion from string to Utf8String.
    /// </summary>
    public static implicit operator Utf8String(string? value) => FromString(value);

    /// <summary>
    /// Implicit conversion from Utf8String to string.
    /// </summary>
    public static implicit operator string?(Utf8String value) => value.ToStringOrNull();

    /// <summary>
    /// Equality comparison.
    /// </summary>
    public static bool operator ==(Utf8String left, Utf8String right) => left._span.SequenceEqual(right._span);

    /// <summary>
    /// Inequality comparison.
    /// </summary>
    public static bool operator !=(Utf8String left, Utf8String right) => !(left == right);

    public override bool Equals(object? obj) => false;

    public override int GetHashCode() => _span.GetHashCode();

    private static void ThrowArgumentException(string message) => throw new ArgumentException(message);
}