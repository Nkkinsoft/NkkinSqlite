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

namespace NkkinSqlite;

/// <summary>
/// Base exception for all SQLite-related errors.
/// </summary>
public class SQLiteException : Exception
{
    /// <summary>
    /// Gets the SQLite result code.
    /// </summary>
    public Result Result { get; }

    /// <summary>
    /// Gets the extended SQLite result code.
    /// </summary>
    public ExtendedResult ExtendedResult { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="SQLiteException"/> class.
    /// </summary>
    /// <param name="result">The SQLite result code.</param>
    /// <param name="message">The error message.</param>
    public SQLiteException(Result result, string message)
        : base(message)
    {
        Result = result;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="SQLiteException"/> class.
    /// </summary>
    /// <param name="result">The SQLite result code.</param>
    /// <param name="extendedResult">The extended SQLite result code.</param>
    /// <param name="message">The error message.</param>
    public SQLiteException(Result result, ExtendedResult extendedResult, string message)
        : base(message)
    {
        Result = result;
        ExtendedResult = extendedResult;
    }

    /// <summary>
    /// Creates a new <see cref="SQLiteException"/> from a result code and message.
    /// </summary>
    public static SQLiteException New(Result result, string message)
        => new(result, message);

    /// <summary>
    /// Creates a new <see cref="SQLiteException"/> from a result code, extended result code, and message.
    /// </summary>
    public static SQLiteException New(Result result, ExtendedResult extendedResult, string message)
        => new(result, extendedResult, message);
}

/// <summary>
/// Exception thrown when a NOT NULL constraint is violated.
/// </summary>
public class NotNullConstraintViolationException : SQLiteException
{
    /// <summary>
    /// Gets the columns that violated the NOT NULL constraint.
    /// </summary>
    public IReadOnlyList<TableMapping.Column> Columns { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="NotNullConstraintViolationException"/> class.
    /// </summary>
    internal NotNullConstraintViolationException(Result result, ExtendedResult extendedResult, string message, IReadOnlyList<TableMapping.Column> columns)
        : base(result, extendedResult, message)
    {
        Columns = columns;
    }

    /// <summary>
    /// Creates a new <see cref="NotNullConstraintViolationException"/>.
    /// </summary>
    public static new NotNullConstraintViolationException New(Result result, string message)
        => new(result, ExtendedResult.ConstraintNotNull, message, Array.Empty<TableMapping.Column>());

    /// <summary>
    /// Creates a new <see cref="NotNullConstraintViolationException"/> with column information.
    /// </summary>
    internal static NotNullConstraintViolationException NewWithColumns(Result result, ExtendedResult extendedResult, string message, TableMapping mapping, object obj)
    {
        var columns = mapping.Columns
            .Where(c => !c.IsNullable && c.GetValue(obj) == null)
            .ToArray();
        return new(result, extendedResult, message, columns);
    }

    /// <summary>
    /// Creates a new <see cref="NotNullConstraintViolationException"/> from an existing exception.
    /// </summary>
    internal static NotNullConstraintViolationException NewFromException(SQLiteException exception, TableMapping mapping, object obj)
    {
        var columns = mapping.Columns
            .Where(c => !c.IsNullable && c.GetValue(obj) == null)
            .ToArray();
        return new(exception.Result, exception.ExtendedResult, exception.Message, columns);
    }
}

/// <summary>
/// Exception thrown when a UNIQUE constraint is violated.
/// </summary>
public class UniqueConstraintViolationException : SQLiteException
{
    /// <summary>
    /// Gets the index name that caused the violation, if available.
    /// </summary>
    public string? IndexName { get; }

    /// <summary>
    /// Gets the table name that caused the violation.
    /// </summary>
    public string TableName { get; }

    /// <summary>
    /// Gets the column names involved in the unique constraint.
    /// </summary>
    public IReadOnlyList<string> ColumnNames { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="UniqueConstraintViolationException"/> class.
    /// </summary>
    internal UniqueConstraintViolationException(Result result, ExtendedResult extendedResult, string message, string tableName, string? indexName, IReadOnlyList<string> columnNames)
        : base(result, extendedResult, message)
    {
        TableName = tableName;
        IndexName = indexName;
        ColumnNames = columnNames;
    }

    /// <summary>
    /// Creates a new <see cref="UniqueConstraintViolationException"/>.
    /// </summary>
    internal static UniqueConstraintViolationException New(Result result, ExtendedResult extendedResult, string message, string tableName, string? indexName = null, IEnumerable<string>? columnNames = null)
        => new(result, extendedResult, message, tableName, indexName, columnNames?.ToArray() ?? Array.Empty<string>());
}

/// <summary>
/// Exception thrown when a FOREIGN KEY constraint is violated.
/// </summary>
public class ForeignKeyConstraintViolationException : SQLiteException
{
    /// <summary>
    /// Gets the foreign key constraint name.
    /// </summary>
    public string? ConstraintName { get; }

    /// <summary>
    /// Gets the table name that caused the violation.
    /// </summary>
    public string TableName { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="ForeignKeyConstraintViolationException"/> class.
    /// </summary>
    internal ForeignKeyConstraintViolationException(Result result, ExtendedResult extendedResult, string message, string tableName, string? constraintName)
        : base(result, extendedResult, message)
    {
        TableName = tableName;
        ConstraintName = constraintName;
    }

    /// <summary>
    /// Creates a new <see cref="ForeignKeyConstraintViolationException"/>.
    /// </summary>
    internal static ForeignKeyConstraintViolationException New(Result result, ExtendedResult extendedResult, string message, string tableName, string? constraintName = null)
        => new(result, extendedResult, message, tableName, constraintName);
}

/// <summary>
/// Exception thrown when the database is locked or busy.
/// </summary>
public class DatabaseLockedException : SQLiteException
{
    /// <summary>
    /// Initializes a new instance of the <see cref="DatabaseLockedException"/> class.
    /// </summary>
    public DatabaseLockedException(string message)
        : base(Result.Busy, ExtendedResult.None, message)
    {
    }

    /// <summary>
    /// Creates a new <see cref="DatabaseLockedException"/>.
    /// </summary>
    internal static DatabaseLockedException New(string message)
        => new(message);
}

/// <summary>
/// Exception thrown when the database schema doesn't match expectations.
/// </summary>
public class SchemaMismatchException : SQLiteException
{
    /// <summary>
    /// Gets the expected schema information.
    /// </summary>
    public string ExpectedSchema { get; }

    /// <summary>
    /// Gets the actual schema information.
    /// </summary>
    public string ActualSchema { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="SchemaMismatchException"/> class.
    /// </summary>
    public SchemaMismatchException(string message, string expectedSchema, string actualSchema)
        : base(Result.Error, message)
    {
        ExpectedSchema = expectedSchema;
        ActualSchema = actualSchema;
    }
}

/// <summary>
/// Exception thrown when a type cannot be mapped to a SQLite column type.
/// </summary>
public class UnsupportedTypeException : SQLiteException
{
    /// <summary>
    /// Gets the unsupported CLR type.
    /// </summary>
    public Type Type { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="UnsupportedTypeException"/> class.
    /// </summary>
    public UnsupportedTypeException(Type type)
        : base(Result.Error, $"Don't know how to store type: {type.FullName}")
    {
        Type = type;
    }
}

/// <summary>
/// Exception thrown when a table mapping operation fails.
/// </summary>
public class TableMappingException : SQLiteException
{
    /// <summary>
    /// Initializes a new instance of the <see cref="TableMappingException"/> class.
    /// </summary>
    public TableMappingException(string message)
        : base(Result.Error, message)
    {
    }

    /// <summary>
    /// Creates a new <see cref="TableMappingException"/>.
    /// </summary>
    public static TableMappingException New(string message)
        => new(message);
}